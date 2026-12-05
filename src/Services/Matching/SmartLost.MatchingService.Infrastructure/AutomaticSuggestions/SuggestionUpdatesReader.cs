using Microsoft.EntityFrameworkCore;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Infrastructure.Persistence;

namespace SmartLost.MatchingService.Infrastructure.AutomaticSuggestions;

public sealed class SuggestionUpdatesReader(MatchingDbContext db) : ISuggestionUpdatesReader
{
    public Task<SuggestionUpdateProjection?> ReadAsync(Guid listingId, CancellationToken cancellationToken)
    {
        return db.Database.SqlQuery<SuggestionUpdateProjection>($"""
            SELECT s."SourceRevision" AS "Revision", (s."Eligible" AND s."CurrentPhotoId" IS NOT NULL) AS "Available",
                COALESCE(v."Version", 0) AS "Version"
            FROM "SearchListings" s
            LEFT JOIN "AutomaticSuggestionVersions" v ON v."ListingId" = s."Id"
            WHERE s."Id" = {listingId} AND s."Type" = 'Lost'
            """).SingleOrDefaultAsync(cancellationToken);
    }
}
