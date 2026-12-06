using System.Net;
using MediatR;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Exceptions;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Profiling;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Domain.Enums;
using SmartLost.MatchingService.Domain.Errors;

namespace SmartLost.MatchingService.Application.Commands.PrepareImageEmbedding;

public sealed class PrepareImageEmbeddingCommandHandler(
    IEmbeddingPreparationTaskRepository tasks,
    ISearchListingRepository listings,
    IImageEmbeddingRepository embeddings,
    IListingPhotoReader photos,
    IImageEmbeddingGenerator generator,
    IUnitOfWork unitOfWork,
    MatchingOptions options,
    TimeProvider timeProvider,
    IPublishedEmbeddingWork? publication = null,
    Func<IPublishedListingPhotoReader>? publishedPhotos = null,
    IEmbeddingTargetLock? targetLock = null) : IRequestHandler<PrepareImageEmbeddingCommand, Result<EmbeddingPreparationState>>
{
    public async Task<Result<EmbeddingPreparationState>> Handle(PrepareImageEmbeddingCommand request, CancellationToken cancellationToken)
    {
        EmbeddingPreparationTask? task = await tasks.GetAsync(request.TaskId, cancellationToken);
        if (task is null)
        {
            return Result<EmbeddingPreparationState>.Failure(MatchingErrors.PreparationTaskNotFound);
        }

        if (task.State is EmbeddingPreparationState.Ready or EmbeddingPreparationState.Failed or EmbeddingPreparationState.Obsolete)
        {
            return Result<EmbeddingPreparationState>.Success(task.State);
        }

        SearchListing? listing = await listings.GetAsync(task.ListingId, cancellationToken);
        if (listing is null || listing.CurrentPhoto != task.Photo || (task.IsPublicationWork && !listing.Eligible) || task.Version != options.EmbeddingVersion)
        {
            await using ITransaction? transaction = task.IsPublicationWork ? await unitOfWork.BeginTransactionAsync(cancellationToken) : null;
            if (transaction is null || task.Version != options.EmbeddingVersion ||
                !await PublicationWork.LockCurrentPhotoAsync(task.ListingId, task.Photo, cancellationToken))
            {
                task.MarkObsolete();
                await unitOfWork.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
                return Result<EmbeddingPreparationState>.Success(task.State);
            }
        }

        if (!task.IsDue(UtcNow()))
        {
            return Result<EmbeddingPreparationState>.Failure(MatchingErrors.TaskNotDue);
        }

        if (task.FailIfAttemptsExhausted(UtcNow(), options.MaximumAttempts))
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<EmbeddingPreparationState>.Success(task.State);
        }

        // Commit the claim before inference so competing workers observe the lease.
        var leaseId = Guid.NewGuid();
        task.Claim(leaseId, UtcNow(), options.LeaseDuration, options.MaximumAttempts);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        await using IAsyncDisposable? target = targetLock is null ? null :
            await targetLock.TryAcquireAsync(task.ListingId, task.Photo, task.Version, cancellationToken);
        if (targetLock is not null && target is null)
        {
            return await DeferAsync(task, leaseId, "matching.embedding_target_busy", cancellationToken);
        }

        IReadOnlyList<ImageEmbedding> cached = await embeddings.GetAsync([task.Photo], task.Version, cancellationToken);
        if (cached.Any(item => item.ListingId == task.ListingId))
        {
            return await CompleteAsync(task, leaseId, null, cancellationToken);
        }

        GeneratedEmbedding generated;
        try
        {
            IListingPhotoReader reader = task.IsPublicationWork
                ? publishedPhotos?.Invoke() ?? throw new InvalidOperationException("The published photo reader is missing.")
                : photos;
            PhotoContent? photo = await reader.ReadAsync(task.ListingId, task.Photo, cancellationToken);
            if (photo is null)
            {
                return await FailAsync(task, leaseId, MatchingErrors.PhotoUnavailable, cancellationToken);
            }

            generated = await generator.GenerateAsync(photo, cancellationToken);
        }
        catch (TimeoutException)
        {
            return await FailAsync(task, leaseId, MatchingErrors.InferenceTimedOut, cancellationToken);
        }
        catch (AiInferenceException error) when (error.InnerException is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests })
        {
            return await DeferAsync(task, leaseId, "ai.busy", cancellationToken);
        }
        catch (Exception error) when (error is AiInferenceException or HttpRequestException or IOException)
        {
            return await FailAsync(task, leaseId, MatchingErrors.InferenceUnavailable, cancellationToken);
        }

        if (generated.Version != task.Version)
        {
            return await FailAsync(task, leaseId, MatchingErrors.EmbeddingVersionMismatch, cancellationToken);
        }

        ImageEmbedding embedding;
        try
        {
            embedding = ImageEmbedding.Create(task.ListingId, task.Photo, generated.Version, generated.Vector);
        }
        catch (DomainException exception)
        {
            return await FailAsync(task, leaseId, exception.Error, cancellationToken);
        }

        return await CompleteAsync(task, leaseId, embedding, cancellationToken);
    }

    private async Task<Result<EmbeddingPreparationState>> CompleteAsync(
        EmbeddingPreparationTask task, Guid leaseId, ImageEmbedding? embedding, CancellationToken cancellationToken)
    {
        await using ITransaction? transaction = task.IsPublicationWork ? await unitOfWork.BeginTransactionAsync(cancellationToken) : null;
        if (task.IsPublicationWork && !await PublicationWork.LockCurrentPhotoAsync(task.ListingId, task.Photo, cancellationToken))
        {
            task.MarkObsolete();
        }
        else
        {
            task.Complete(leaseId, UtcNow());
            if (embedding is not null)
            {
                await embeddings.UpsertAsync(embedding, cancellationToken);
            }
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            if (task.State == EmbeddingPreparationState.Ready && task.PublicationStartedAtUtc is DateTime publishedAtUtc)
            {
                MatchingMetrics.RecordPublicationSearchable(publishedAtUtc, UtcNow());
            }
        }

        return Result<EmbeddingPreparationState>.Success(task.State);
    }

    private IPublishedEmbeddingWork PublicationWork =>
        publication ?? throw new InvalidOperationException("Publication work is not configured.");

    private async Task<Result<EmbeddingPreparationState>> DeferAsync(
        EmbeddingPreparationTask task, Guid leaseId, string reason, CancellationToken cancellationToken)
    {
        task.Defer(leaseId, reason, UtcNow(), options.RetryDelay);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmbeddingPreparationState>.Success(task.State);
    }

    private async Task<Result<EmbeddingPreparationState>> FailAsync(
        EmbeddingPreparationTask task, Guid leaseId, Error error, CancellationToken cancellationToken)
    {
        task.Fail(leaseId, error.Code, UtcNow(), options.RetryDelay, options.MaximumAttempts);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmbeddingPreparationState>.Failure(error);
    }

    private DateTime UtcNow()
    {
        return timeProvider.GetUtcNow().UtcDateTime;
    }
}
