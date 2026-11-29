using Microsoft.EntityFrameworkCore;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Domain.Entities;

namespace SmartLost.MatchingService.Infrastructure.Persistence.Repositories;

public sealed class SearchListingRepository(MatchingDbContext context) : ISearchListingRepository
{
    public Task<SearchListing?> GetAsync(Guid listingId, CancellationToken cancellationToken)
    {
        return context.SearchListings.SingleOrDefaultAsync(listing => listing.Id == listingId, cancellationToken);
    }

    public async Task<IReadOnlyList<SearchListing>> GetCandidatePoolAsync(SearchListing source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Coarse database filter; CandidatePolicy reapplies category and date rules.
        return await context.SearchListings.AsNoTracking()
            .Where(listing => listing.Eligible && listing.Type != source.Type && listing.Id != source.Id &&
                listing.AuthorId != source.AuthorId)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> UpsertIfNewerAsync(SearchListing listing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listing);
        // One statement: concurrent deliveries for the same listing serialize on the row, and the WHERE clause
        // keeps the newest change sequence regardless of arrival order.
        // A bounded set of advisory lock keys covers traits completion racing the first projection,
        // including transactions that import many ready traits at once.
        string[] categories = [.. listing.CategoryKeys.Order(StringComparer.Ordinal)];
        string[] traits = [.. listing.Traits.Order(StringComparer.Ordinal)];
        int rows = await context.Database.ExecuteSqlInterpolatedAsync($"""
            WITH category_lock AS MATERIALIZED (
                SELECT pg_advisory_xact_lock(641807, (hashtextextended(CAST({listing.Id} AS text), 0) & 1023)::integer)
            )
            INSERT INTO "SearchListings" ("Id", "SourceRevision", "ChangeSequence", "Type", "AuthorId", "CurrentPhotoId",
                "CurrentPhotoRevision", "CategoryKeys", "Colour", "Traits", "OccurredOn", "Location", "Eligible", "BroadClasses", "BroadClass", "Latitude", "Longitude")
            SELECT {listing.Id}, {listing.SourceRevision}, {listing.ChangeSequence}, {listing.Type.ToString()}, {listing.AuthorId},
                CAST({listing.CurrentPhotoId} AS uuid), CAST({listing.CurrentPhotoRevision} AS integer), {categories},
                CAST({listing.Colour} AS text), {traits},
                {listing.OccurredOn}, {listing.Location}, {listing.Eligible}, {listing.BroadClasses},
                CAST({listing.BroadClass} AS text), CAST({listing.Latitude} AS double precision), CAST({listing.Longitude} AS double precision)
            FROM category_lock WHERE TRUE
            ON CONFLICT ("Id") DO UPDATE SET
                "SourceRevision" = EXCLUDED."SourceRevision", "ChangeSequence" = EXCLUDED."ChangeSequence",
                "Type" = EXCLUDED."Type", "AuthorId" = EXCLUDED."AuthorId", "CurrentPhotoId" = EXCLUDED."CurrentPhotoId",
                "CurrentPhotoRevision" = EXCLUDED."CurrentPhotoRevision", "CategoryKeys" = EXCLUDED."CategoryKeys",
                "Colour" = EXCLUDED."Colour", "Traits" = EXCLUDED."Traits", "OccurredOn" = EXCLUDED."OccurredOn",
                "BroadClasses" = EXCLUDED."BroadClasses", "BroadClass" = EXCLUDED."BroadClass",
                "Latitude" = EXCLUDED."Latitude", "Longitude" = EXCLUDED."Longitude",
                "Location" = EXCLUDED."Location", "Eligible" = EXCLUDED."Eligible"
            WHERE "SearchListings"."ChangeSequence" < EXCLUDED."ChangeSequence"
            """, cancellationToken);
        return rows == 1;
    }

    public async Task<bool> SuppressIfNewerAsync(Guid listingId, ListingType type, Guid authorId, int sourceRevision,
        long changeSequence, DateOnly occurredOn, CancellationToken cancellationToken)
    {
        string[] none = [];
        int rows = await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SearchListings" ("Id", "SourceRevision", "ChangeSequence", "Type", "AuthorId", "CurrentPhotoId",
                "CurrentPhotoRevision", "CategoryKeys", "Colour", "Traits", "OccurredOn", "Location", "Eligible")
            VALUES ({listingId}, {sourceRevision}, {changeSequence}, {type.ToString()}, {authorId}, NULL, NULL, {none}, NULL,
                {none}, {occurredOn}, '', FALSE)
            ON CONFLICT ("Id") DO UPDATE SET
                "SourceRevision" = EXCLUDED."SourceRevision", "ChangeSequence" = EXCLUDED."ChangeSequence", "Eligible" = FALSE
            WHERE "SearchListings"."ChangeSequence" < EXCLUDED."ChangeSequence"
            """, cancellationToken);
        return rows == 1;
    }
}
