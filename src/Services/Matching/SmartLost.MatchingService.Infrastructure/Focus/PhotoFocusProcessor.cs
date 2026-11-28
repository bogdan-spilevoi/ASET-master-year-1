using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartLost.BuildingBlocks.Core.Exceptions;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Domain.ValueObjects;
using SmartLost.MatchingService.Infrastructure.Ai;
using SmartLost.MatchingService.Infrastructure.Persistence;

namespace SmartLost.MatchingService.Infrastructure.Focus;

public sealed class PhotoFocusProcessor(MatchingDbContext db, ListingsPhotoClient photos, IPhotoLocalizer localizer,
    IImageEmbeddingGenerator generator, MatchingOptions options, TimeProvider clock,
    SmartLost.MatchingService.Application.Profiling.MatchingProfiler profiler)
{
    public async Task<bool> ProcessNextAsync(CancellationToken token)
    {
        DateTime now = clock.GetUtcNow().UtcDateTime;
        PhotoFocusJob? job = await db.Set<PhotoFocusJob>().Where(row =>
                (row.State == "Pending" || row.State == "Processing") && row.DueAt <= now)
            .OrderBy(row => row.DueAt).ThenBy(row => row.Id).FirstOrDefaultAsync(token);
        if (job is null)
        {
            return false;
        }

        FocusRequest request = JsonSerializer.Deserialize<FocusRequest>(job.RequestJson, JsonSerializerOptions.Web)!;
        if (request.Box is not null && !await db.Set<PhotoFocusSelection>().AnyAsync(row => row.ListingId == job.ListingId &&
                row.PhotoId == job.PhotoId && row.PhotoRevision == job.PhotoRevision && row.SelectedCropId == job.Id, token))
        {
            job.State = "Superseded";
            await db.SaveChangesAsync(token);
            return true;
        }
        if (job.Attempt >= options.MaximumAttempts)
        {
            job.State = "Failed";
            job.ErrorCode = "focus.inference_unavailable";
            await db.SaveChangesAsync(token);
            return true;
        }

        job.Lease = Guid.NewGuid();
        job.Attempt++;
        job.State = "Processing";
        job.DueAt = now + options.LeaseDuration;
        await db.SaveChangesAsync(token);

        try
        {
            var target = new DraftPhotoTarget(job.ListingId, job.PhotoId, job.PhotoRevision);
            PhotoContent photo = await photos.ReadFocusAsync(target, request.Box, token)
                ?? throw new AiInferenceException("The original photo is no longer available.");
            if (request.Box is null)
            {
                FocusProposals proposals = await profiler.MeasureAiCallAsync("Qwen3Vl.Localization",
                    cancellation => localizer.LocateAsync(photo, request.Hint ?? string.Empty, cancellation), token);
                if (!proposals.IsValid())
                {
                    throw new AiInferenceException("Invalid localization boxes.");
                }
                job.ProposalsJson = JsonSerializer.Serialize(proposals, JsonSerializerOptions.Web);
                job.State = "Ready";
                job.ErrorCode = null;
                await db.SaveChangesAsync(token);
            }
            else
            {
                GeneratedEmbedding embedding = await generator.GenerateAsync(photo, token);
                if (embedding.Version != options.EmbeddingVersion)
                {
                    throw new AiInferenceException("The model returned an incompatible embedding.");
                }
                var checkedVector = ImageEmbedding.Create(target.ListingId, new PhotoReference(target.PhotoId, target.PhotoRevision),
                    embedding.Version, embedding.Vector);
                await ActivateAsync(job, checkedVector, token);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is
            AiInferenceException { InnerException: HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } } or
            HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests })
        {
            DateTimeOffset receivedAt = clock.GetUtcNow();
            RetryConditionHeaderValue? retryAfter = (error as AiInferenceException)?.RetryAfter;
            TimeSpan? serverDelay = retryAfter?.Delta ?? (retryAfter?.Date - receivedAt);
            job.BusyResponses = Math.Min(job.BusyResponses + 1, 6);
            TimeSpan delay = serverDelay > TimeSpan.Zero ? serverDelay.Value :
                TimeSpan.FromSeconds(Math.Min(1 << job.BusyResponses, 60));
            job.Attempt--;
            job.State = "Pending";
            job.ErrorCode = "focus.capacity_busy";
            job.DueAt = receivedAt.UtcDateTime + delay;
            await db.SaveChangesAsync(token);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is AiInferenceException or HttpRequestException or
            IOException or TimeoutException or OperationCanceledException or DomainException)
        {
            job.BusyResponses = 0;
            job.State = job.Attempt >= options.MaximumAttempts ? "Failed" : "Pending";
            job.ErrorCode = "focus.inference_unavailable";
            job.DueAt = clock.GetUtcNow().UtcDateTime + options.RetryDelay;
            await db.SaveChangesAsync(token);
        }
        return true;
    }

    private async Task ActivateAsync(PhotoFocusJob job, ImageEmbedding embedding, CancellationToken token)
    {
        // Fence against newer confirmations and expired claims. The pointer and the vector become visible together.
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(token);
        int updated = await db.Set<PhotoFocusSelection>().Where(row => row.ListingId == job.ListingId && row.PhotoId == job.PhotoId &&
            row.PhotoRevision == job.PhotoRevision && row.SelectedCropId == job.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ActiveCropId, (Guid?)job.Id), token);
        job.State = updated == 0 ? "Superseded" : "Ready";
        job.ErrorCode = null;
        if (updated != 0)
        {
            job.Vector = [.. embedding.Vector];
            job.ModelVersion = embedding.ModelVersion;
            job.PreprocessingVersion = embedding.PreprocessingVersion;
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }
}
