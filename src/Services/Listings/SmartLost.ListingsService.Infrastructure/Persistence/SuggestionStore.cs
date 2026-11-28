using Microsoft.EntityFrameworkCore;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;

namespace SmartLost.ListingsService.Infrastructure.Persistence;

public sealed class SuggestionStore(ListingsDbContext db) : ISuggestionStore
{
    public async Task<SuggestionSnapshot?> ReadAsync(Guid ownerId, Guid listingId, Guid[] candidateIds, CancellationToken token)
    {
        // The source and all checked candidates come from one database statement.
        IQueryable<ReadRow> query =
            from source in Owned(ownerId, listingId)
            join pair in EligiblePairs(ownerId, listingId, candidateIds) on source.Id equals pair.Source.Id into pairs
            from pair in pairs.DefaultIfEmpty()
            let candidate = pair.Candidate
            select new ReadRow(
                new SuggestionSource(source.Revision,
                    source.Photo == null ? null : new PhotoDto(source.Photo.Id, source.Photo.Format,
                        source.Photo.ByteSize, source.Photo.Revision),
                    source.State == ListingState.Open && source.MatchingAvailability == MatchingAvailability.Available),
                candidate == null ? null : new SuggestionCandidate(candidate.Id, candidate.Title, candidate.Revision,
                    new PhotoDto(candidate.Photo!.Id, candidate.Photo.Format, candidate.Photo.ByteSize, candidate.Photo.Revision),
                    db.Set<SuggestionDismissal>().Any(dismissal => dismissal.OwnerId == ownerId &&
                        dismissal.SourceListingId == listingId && dismissal.CandidateListingId == candidate.Id &&
                        dismissal.SourcePhotoId == source.Photo!.Id && dismissal.CandidatePhotoId == candidate.Photo.Id)));
        List<ReadRow> rows = await query.ToListAsync(token);
        return rows.Count == 0 ? null :
            new SuggestionSnapshot(rows[0].Source, [.. rows.Select(row => row.Candidate).OfType<SuggestionCandidate>()]);
    }

    public async Task DismissAsync(SuggestionDismissal dismissal, CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SuggestionDismissals" ("OwnerId", "SourceListingId", "CandidateListingId", "SourcePhotoId",
                "SourcePhotoRevision", "CandidatePhotoId", "CandidatePhotoRevision")
            VALUES ({dismissal.OwnerId}, {dismissal.SourceListingId}, {dismissal.CandidateListingId},
                {dismissal.SourcePhotoId}, {dismissal.SourcePhotoRevision}, {dismissal.CandidatePhotoId}, {dismissal.CandidatePhotoRevision})
            ON CONFLICT ("OwnerId", "SourceListingId", "CandidateListingId", "SourcePhotoId", "CandidatePhotoId") DO NOTHING
            """, token);
    }

    public Task<PrivatePhotoDto?> ReadThumbnailSourceAsync(Guid ownerId, Guid listingId, Guid candidateId,
        Guid photoId, int photoRevision, CancellationToken token)
    {
        return (from pair in EligiblePairs(ownerId, listingId, [candidateId])
                let photo = pair.Candidate.Photo!
                join payload in db.Set<PhotoPayload>() on photo.Id equals payload.PhotoId
                where photo.Id == photoId && photo.Revision == photoRevision
                select new PrivatePhotoDto(photo.Format, payload.Bytes)).SingleOrDefaultAsync(token);
    }

    private IQueryable<Listing> Owned(Guid ownerId, Guid listingId)
    {
        return db.Listings.AsNoTracking().Where(source => source.Id == listingId && source.AuthorId == ownerId);
    }

    private IQueryable<Pair> EligiblePairs(Guid ownerId, Guid listingId, Guid[] candidateIds)
    {
        return from source in Owned(ownerId, listingId)
               where source.State == ListingState.Open && source.MatchingAvailability == MatchingAvailability.Available && source.Photo != null
               from candidate in db.Listings.AsNoTracking()
               where candidateIds.Contains(candidate.Id) && candidate.AuthorId != ownerId && candidate.Type != source.Type &&
                   candidate.State == ListingState.Open && candidate.MatchingAvailability == MatchingAvailability.Available &&
                   candidate.Photo != null && db.Set<PhotoPayload>().Any(payload => payload.PhotoId == candidate.Photo.Id)
               let sourceIsLost = source.Type == ListingType.Lost
               where (sourceIsLost ? candidate.OccurredOn >= source.OccurredOn.AddDays(-1) :
                   source.OccurredOn >= candidate.OccurredOn.AddDays(-1)) &&
                   !db.MatchDecisions.Any(decision => decision.State == MatchDecisionState.Rejected &&
                       decision.LostListingId == (sourceIsLost ? source.Id : candidate.Id) &&
                       decision.FoundListingId == (sourceIsLost ? candidate.Id : source.Id) &&
                       decision.LostRevision == (sourceIsLost ? source.Revision : candidate.Revision) &&
                       decision.FoundRevision == (sourceIsLost ? candidate.Revision : source.Revision))
               select new Pair
               {
                   Source = source,
                   Candidate = candidate
               };
    }

    private sealed record ReadRow(SuggestionSource Source, SuggestionCandidate? Candidate);

    private sealed class Pair
    {
        public required Listing Source
        {
            get; init;
        }

        public required Listing Candidate
        {
            get; init;
        }
    }
}
