using Microsoft.EntityFrameworkCore;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    private static async Task BenchmarkTextFirstAsync()
    {
        const int Eligible = 10_000;
        foreach (bool textFirst in new[] { false, true })
        {
            string mode = textFirst ? "text-first" : "legacy";
            var metrics = new SearchCommandTiming();
            await using var system = new SuggestionHosts(metrics: metrics, labelBonus: 0.02d, textFirst: textFirst);
            await system.StartAsync();
            await SeedSearchBenchmarkAsync(system, Eligible * 2);

            await using MatchingDbContext matching = system.MatchingDb();
            await matching.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "SearchListings" SET "OccurredOn" = DATE '2026-11-01', "CategoryKeys" = ARRAY['outside']
                WHERE "Id" > {BenchId(Eligible, 1)};
                ANALYZE "SearchListings";
                ANALYZE "LexicalPostings";
                ANALYZE "LexicalDocumentFrequency";
                """);
            using HttpClient owner = system.Client(BenchId(0, 3));
            await MeasureAsync(owner, metrics, Eligible, mode + "-first", null, 1, 1);
            await ExplainRankingAsync(owner, system, metrics);

            await using ListingsDbContext listings = system.ListingsDb();
            await listings.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "SuggestionDismissals" ("OwnerId", "SourceListingId", "CandidateListingId", "SourcePhotoId",
                    "CandidatePhotoId", "SourcePhotoRevision", "CandidatePhotoRevision")
                SELECT {BenchId(0, 3)}, {BenchId(0, 1)}, l."Id", {BenchId(0, 2)}, p."Id", 1, 1
                FROM "Listings" l JOIN "Photos" p ON p."ListingId" = l."Id"
                WHERE l."Id" > {BenchId(0, 1)} AND l."Id" <= {BenchId(100, 1)};
                ANALYZE "SuggestionDismissals";
                """);
            string dismissedCursor = await WalkPastNinetyDismissalsAsync(owner);
            await MeasureAsync(owner, metrics, Eligible, mode + "-100-dismissals-continuation", dismissedCursor, 101, 2);
            await ExplainRankingAsync(owner, system, metrics, 2, dismissedCursor);

            if (textFirst)
            {
                // A selective real term should use the inverted index. The date-eligible population remains unchanged.
                await listings.Database.ExecuteSqlRawAsync("""DELETE FROM "SuggestionDismissals" """);
                await matching.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "SearchListings" SET "CategoryKeys" = CASE
                        WHEN "Id" <= {BenchId(100, 1)} THEN ARRAY['qzxselective']
                        ELSE ARRAY[replace("Id"::text, '-', '')] END
                    WHERE "Id" <= {BenchId(Eligible, 1)};
                    ANALYZE "SearchListings";
                    ANALYZE "LexicalPostings";
                    ANALYZE "LexicalDocumentFrequency";
                    """);
                await MeasureAsync(owner, metrics, Eligible, "tfidf-selective-first", null, 1, 1);
                await ExplainRankingAsync(owner, system, metrics);
            }
            Assert.Equal((0, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
        }
    }
}
