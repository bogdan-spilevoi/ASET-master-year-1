using MediatR;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Exceptions;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Profiling;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Application.Commands.ApplyListingSnapshot;

public sealed class ApplyListingSnapshotCommandHandler(ISearchListingRepository listings, IUnitOfWork unitOfWork,
    IPublishedEmbeddingWork work, IPublishedTraitsWork traits, MatchingOptions options, TimeProvider clock)
    : IRequestHandler<ApplyListingSnapshotCommand, Result<ListingSnapshotOutcome>>
{
    public async Task<Result<ListingSnapshotOutcome>> Handle(ApplyListingSnapshotCommand request, CancellationToken cancellationToken)
    {
        ListingSearchSnapshot snapshot = request.Snapshot;
        await using ITransaction transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        SearchListing projection;
        try
        {
            PhotoReference? photo = snapshot switch
            {
                { CurrentPhotoId: null, CurrentPhotoRevision: null } => null,
                { CurrentPhotoId: Guid id, CurrentPhotoRevision: int revision } => new PhotoReference(id, revision),
                _ => throw new DomainException(Domain.Errors.MatchingErrors.PhotoIdRequired)
            };
            projection = SearchListing.Create(snapshot.ListingId, snapshot.SourceRevision, snapshot.ChangeSequence, snapshot.Type,
                snapshot.OwnerId, photo, snapshot.CategoryKeys ?? [], snapshot.Colour, snapshot.Traits ?? [], snapshot.OccurredOn,
                snapshot.Location, snapshot.Eligible, latitude: snapshot.Latitude, longitude: snapshot.Longitude, broadClasses: snapshot.BroadClasses);
        }
        catch (DomainException)
        {
            bool suppressed = await listings.SuppressIfNewerAsync(snapshot.ListingId, snapshot.Type, snapshot.OwnerId,
                snapshot.SourceRevision, snapshot.ChangeSequence, snapshot.OccurredOn, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Result<ListingSnapshotOutcome>.Success(suppressed ? ListingSnapshotOutcome.Suppressed : ListingSnapshotOutcome.Stale);
        }

        bool applied = await listings.UpsertIfNewerAsync(projection, cancellationToken);
        DateTime now = clock.GetUtcNow().UtcDateTime;
        DateTime? publicationStartedAtUtc = applied ? request.PublicationStartedAtUtc : null;
        bool alreadyEmbedded = await work.ScheduleAsync(snapshot.ListingId, options.EmbeddingVersion, now,
            publicationStartedAtUtc, cancellationToken);
        if (!options.UseTextFirstSuggestions)
        {
            await traits.StageCurrentAsync(snapshot.ListingId, now, cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        if (alreadyEmbedded && publicationStartedAtUtc is DateTime publishedAtUtc)
        {
            MatchingMetrics.RecordPublicationSearchable(publishedAtUtc, clock.GetUtcNow().UtcDateTime);
        }

        return Result<ListingSnapshotOutcome>.Success(applied ? ListingSnapshotOutcome.Applied : ListingSnapshotOutcome.Stale);
    }
}
