using System.Data.Common;
using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [SearchBenchmark]
    public async Task BenchmarkExactSearch()
    {
        if (Environment.GetEnvironmentVariable("SMARTLOST_SEARCH_TEXT_BENCHMARK") == "1")
        {
            await BenchmarkTextFirstAsync();
            return;
        }

        if (Environment.GetEnvironmentVariable("SMARTLOST_SEARCH_LABEL_BENCHMARK") == "1")
        {
            await BenchmarkLabelRankingPlanAsync();
            return;
        }

        const int Dismissals = 100;
        foreach (int candidates in new[] { 1_000, 10_000 })
        {
            var metrics = new SearchCommandTiming();
            await using var system = new SuggestionHosts(metrics: metrics);
            await system.StartAsync();
            await SeedSearchBenchmarkAsync(system, candidates);
            using HttpClient owner = system.Client(BenchId(0, 3));
            SuggestionFeedDto first = await ReadAsync(owner, BenchId(0, 1));
            Assert.NotNull(first.NextCursor);
            await MeasureAsync(owner, metrics, candidates, "page-one", null, 1, 1);
            await MeasureAsync(owner, metrics, candidates, "page-two", first.NextCursor, 4, 1);

            await using ListingsDbContext listings = system.ListingsDb();
            await listings.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "SuggestionDismissals" ("OwnerId", "SourceListingId", "CandidateListingId", "SourcePhotoId",
                    "CandidatePhotoId", "SourcePhotoRevision", "CandidatePhotoRevision")
                SELECT {BenchId(0, 3)}, {BenchId(0, 1)}, l."Id", {BenchId(0, 2)}, p."Id", 1, 1
                FROM "Listings" l JOIN "Photos" p ON p."ListingId" = l."Id"
                WHERE l."Id" > {BenchId(0, 1)} AND l."Id" <= {BenchId(Dismissals, 1)};
                ANALYZE "SuggestionDismissals";
                """);
            string dismissedCursor = await WalkPastNinetyDismissalsAsync(owner);
            await MeasureAsync(owner, metrics, candidates, "100-dismissals-continuation", dismissedCursor, Dismissals + 1, 2);
            if (candidates == 10_000)
            {
                await ExplainRankingAsync(owner, system, metrics, 2, dismissedCursor);
            }
            Assert.Equal((0, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
        }
    }

    private static async Task BenchmarkLabelRankingPlanAsync()
    {
        const int Candidates = 10_000;
        foreach (int categoryCount in new[] { 500, Candidates })
        {
            var metrics = new SearchCommandTiming();
            await using var system = new SuggestionHosts(metrics: metrics, labelBonus: 0.02);
            await system.StartAsync();
            await SeedSearchBenchmarkAsync(system, Candidates);
            await using MatchingDbContext db = system.MatchingDb();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "SearchListings" SET "CategoryKeys" = ARRAY['wallet']::text[] WHERE "Id" > {BenchId(categoryCount, 1)};
                ANALYZE "SearchListings";
                INSERT INTO "PhotoAnalyses" ("Id", "ListingId", "PhotoId", "PhotoRevision", "Kind", "State",
                    "Attempt", "AvailableAt", "Lease", "SuggestionsJson", "ModelVersion")
                SELECT gen_random_uuid(), "Id", "CurrentPhotoId", "CurrentPhotoRevision", 0, 'Ready',
                    0, now(), gen_random_uuid(),
                    jsonb_build_object('uncertainties', '[]'::jsonb, 'objects', jsonb_build_array(
                        jsonb_build_object('visibleText', jsonb_build_array('Lab ' || "Id")))),
                    'qwen3-vl-4b-instruct:image-labels-v1'
                FROM "SearchListings";
                ANALYZE "PhotoAnalyses";
                """);
            using HttpClient owner = system.Client(BenchId(0, 3));
            await CompareRankingModesAsync(owner, system, metrics, categoryCount, "first", 1, 1);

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
            await CompareRankingModesAsync(owner, system, metrics, categoryCount, "100-dismissals-continuation", 101, 2, dismissedCursor);
            Assert.Equal((0, 0, 0), (system.Models.DinoCalls, system.Models.LocalizationCalls, system.Models.LabelCalls));
        }
    }

    private static async Task CompareRankingModesAsync(HttpClient owner, SuggestionHosts system, SearchCommandTiming metrics,
        int categoryCount, string scenario, int firstRank, int matchingQueries, string? cursor = null)
    {
        foreach (bool exhaustive in new[] { false, true })
        {
            metrics.ExhaustiveLabels = exhaustive;
            string structure = exhaustive ? "exhaustive" : "optimized";
            Console.WriteLine($"CATEGORY PLAN {categoryCount} {scenario} {structure}");
            await MeasureAsync(owner, metrics, categoryCount, $"{scenario}-{structure}", cursor, firstRank, matchingQueries);
            await ExplainRankingAsync(owner, system, metrics, matchingQueries, cursor);
        }
        metrics.ExhaustiveLabels = false;
    }

    [Fact]
    public async Task FullyDismissedPoolEndsOnlyAfterContinuationExhaustsIt()
    {
        var metrics = new SearchCommandTiming();
        await using var system = new SuggestionHosts(metrics: metrics);
        await system.StartAsync();
        await SeedSearchBenchmarkAsync(system, 35);
        await using ListingsDbContext listings = system.ListingsDb();
        await listings.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SuggestionDismissals" ("OwnerId", "SourceListingId", "CandidateListingId", "SourcePhotoId",
                "CandidatePhotoId", "SourcePhotoRevision", "CandidatePhotoRevision")
            SELECT {BenchId(0, 3)}, {BenchId(0, 1)}, l."Id", {BenchId(0, 2)}, p."Id", 1, 1
            FROM "Listings" l JOIN "Photos" p ON p."ListingId" = l."Id"
            WHERE l."Id" <> {BenchId(0, 1)}
            """);

        using HttpClient owner = system.Client(BenchId(0, 3));
        metrics.Commands.Clear();
        long started = Stopwatch.GetTimestamp();
        SuggestionFeedDto page = await ReadAsync(owner, BenchId(0, 1));
        ReportCommands("first page of 35 dismissals", started, metrics);
        Assert.Equal(SuggestionFeedState.Ready, page.Status);
        Assert.Empty(page.Items);
        Assert.NotNull(page.NextCursor);
        Assert.Equal(2, metrics.Commands.Count(command => command.Matching));
        Assert.Equal(3, metrics.Commands.Count(command => !command.Matching));
        metrics.Commands.Clear();
        SuggestionFeedDto end = await ReadAsync(owner, BenchId(0, 1), page.NextCursor);
        Assert.Equal(SuggestionFeedState.EndOfResults, end.Status);
        Assert.Empty(end.Items);
        Assert.False(end.HasMoreCandidates);
        Assert.Null(end.NextCursor);
        Assert.Single(metrics.Commands, command => command.Matching);
    }

    private static async Task ExplainRankingAsync(HttpClient owner, SuggestionHosts system, SearchCommandTiming metrics, int batches = 1, string? cursor = null)
    {
        await using MatchingDbContext db = system.MatchingDb();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync();
        List<(string Sql, NpgsqlParameter[] Parameters)> commands = [];
        void Capture(DbCommand command)
        {
            commands.Add((command.CommandText, [.. command.Parameters.Cast<NpgsqlParameter>()
                .Select(parameter => (NpgsqlParameter)((ICloneable)parameter).Clone())]));
            if (commands.Count < batches)
            {
                metrics.NextMatchingCommand = Capture;
            }
        }
        metrics.NextMatchingCommand = Capture;
        await ReadAsync(owner, BenchId(0, 1), cursor);
        Assert.Equal(batches, commands.Count);
        for (int index = 0; index < commands.Count; index++)
        {
            (string sql, NpgsqlParameter[] parameters) = commands[index];
            await using var plan = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS) " + sql, connection);
            plan.Parameters.AddRange(parameters);
            Console.WriteLine($"PLAN BATCH {index + 1}");
            await using NpgsqlDataReader reader = await plan.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                Console.WriteLine("PLAN " + reader.GetString(0));
            }
        }
    }

    private static async Task<string> WalkPastNinetyDismissalsAsync(HttpClient owner)
    {
        string? cursor = null;
        for (int page = 0; page < 3; page++)
        {
            SuggestionFeedDto batch = await ReadAsync(owner, BenchId(0, 1), cursor);
            Assert.Empty(batch.Items);
            Assert.True(batch.HasMoreCandidates);
            cursor = batch.NextCursor;
        }

        return cursor!;
    }

    private static async Task MeasureAsync(HttpClient owner, SearchCommandTiming metrics, int candidates, string scenario,
        string? cursor, int firstRank, int matchingQueries)
    {
        const int Warmups = 5;
        const int Samples = 20;
        var results = new List<SearchSample>(Samples);
        string path = Feed(BenchId(0, 1)) + (cursor is null ? string.Empty : "?cursor=" + Uri.EscapeDataString(cursor));
        for (int run = 0; run < Warmups + Samples; run++)
        {
            metrics.Commands.Clear();
            long start = Stopwatch.GetTimestamp();
            SuggestionFeedDto page = (await owner.GetFromJsonAsync<SuggestionFeedDto>(path))!;
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Assert.Equal(3, page.Items.Count);
            Assert.Equal(Enumerable.Range(firstRank, 3).Select(index => BenchId(index, 1)), page.Items.Select(item => item.ListingId));
            DatabaseCommandSample[] commands = [.. metrics.Commands];
            Assert.Equal(matchingQueries, commands.Count(command => command.Matching));
            Assert.Equal(matchingQueries + 1, commands.Count(command => !command.Matching));
            if (run >= Warmups)
            {
                results.Add(new SearchSample(elapsed, commands.Where(command => command.Matching).Sum(command => command.Milliseconds),
                    commands.Where(command => !command.Matching).Sum(command => command.Milliseconds)));
            }
        }

        Console.WriteLine(FormattableString.Invariant(
            $"BENCH {candidates} {scenario} | e2e {Stats(results.Select(row => row.Total))} | db-total {Stats(results.Select(row => row.Matching + row.Listings))} | matching {Stats(results.Select(row => row.Matching))} | listings {Stats(results.Select(row => row.Listings))} | queries {matchingQueries}+{matchingQueries + 1} | fixture IDs {BenchId(firstRank, 1):D}…{BenchId(firstRank + 2, 1):D}"));
    }

    private static string Stats(IEnumerable<double> values)
    {
        double[] ordered = [.. values.Order()];
        return FormattableString.Invariant($"{ordered[(ordered.Length - 1) / 2]:F2}/{ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1]:F2}");
    }

    private static Guid BenchId(int index, short kind)
    {
        return new Guid(index, kind, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 1);
    }

    private static async Task SeedSearchBenchmarkAsync(SuggestionHosts system, int count)
    {
        Guid[] ids = [.. Enumerable.Range(0, count + 1).Select(index => BenchId(index, 1))];
        Guid[] photos = [.. Enumerable.Range(0, count + 1).Select(index => BenchId(index, 2))];
        Guid[] authors = [.. Enumerable.Range(0, count + 1).Select(index => BenchId(index, 3))];
        await using ListingsDbContext listings = system.ListingsDb();
        await listings.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Listings" ("Id", "AuthorId", "Type", "Title", "Description", "Location", "OccurredOn",
                "Traits", "State", "Revision", "ChangeSequence", "PublishedAt", "MatchingAvailability")
            SELECT id, owner, CASE WHEN n = 1 THEN 0 ELSE 1 END, 'Benchmark item', 'Fixture', 'Campus', DATE '2026-11-20',
                ARRAY[]::text[], 1, 1, 1, now(), 0
            FROM unnest({ids}, {authors}) WITH ORDINALITY AS targets(id, owner, n);
            INSERT INTO "Photos" ("Id", "ListingId", "BlobKey", "Format", "ByteSize", "Revision")
            SELECT photo, id, 'benchmark', 'image/png', 1, 1 FROM unnest({ids}, {photos}) AS targets(id, photo);
            INSERT INTO "PhotoPayloads" ("PhotoId", "Bytes")
            SELECT photo, decode('00','hex') FROM unnest({photos}) AS targets(photo);
            ANALYZE;
            """);

        await using MatchingDbContext matching = system.MatchingDb();
        await matching.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SearchListings" ("Id", "SourceRevision", "ChangeSequence", "Type", "AuthorId", "CurrentPhotoId",
                "CurrentPhotoRevision", "CategoryKeys", "Traits", "OccurredOn", "Location", "Eligible")
            SELECT id, 1, 1, CASE WHEN n = 1 THEN 'Lost' ELSE 'Found' END, owner, photo, 1,
                ARRAY['bag'], ARRAY[]::text[], DATE '2026-11-20', 'Campus', true
            FROM unnest({ids}, {photos}, {authors}) WITH ORDINALITY AS targets(id, photo, owner, n)
            """);
        var connection = (NpgsqlConnection)matching.Database.GetDbConnection();
        await connection.OpenAsync();
        await using (NpgsqlCommand versions = new(
            "SELECT current_setting('server_version') || ' pgvector=' || extversion FROM pg_extension WHERE extname = 'vector'", connection))
        {
            Console.WriteLine("BENCH database " + (string?)await versions.ExecuteScalarAsync());
        }

        var random = new Random(461);
        const string Copy = """
            COPY "ImageEmbeddings" ("Id", "ListingId", "PhotoId", "PhotoRevision",
                "ModelVersion", "PreprocessingVersion", "Vector") FROM STDIN (FORMAT BINARY)
            """;
        await using (NpgsqlBinaryImporter importer = await connection.BeginBinaryImportAsync(Copy))
        {
            for (int index = 0; index < ids.Length; index++)
            {
                double similarity = 1d - ((double)index / (count + 1));
                await importer.StartRowAsync();
                await importer.WriteAsync(BenchId(index, 4), NpgsqlDbType.Uuid);
                await importer.WriteAsync(ids[index], NpgsqlDbType.Uuid);
                await importer.WriteAsync(photos[index], NpgsqlDbType.Uuid);
                await importer.WriteAsync(1, NpgsqlDbType.Integer);
                await importer.WriteAsync(MatchingOptions.Dinov3Version.ModelVersion, NpgsqlDbType.Varchar);
                await importer.WriteAsync(MatchingOptions.Dinov3Version.PreprocessingVersion, NpgsqlDbType.Varchar);
                await importer.WriteAsync(DenseVector(random, similarity), NpgsqlDbType.Array | NpgsqlDbType.Real);
            }
            await importer.CompleteAsync();
        }
        await using var analyze = new NpgsqlCommand("ANALYZE", connection);
        await analyze.ExecuteNonQueryAsync();
    }

    private static float[] DenseVector(Random random, double similarity)
    {
        float[] vector = new float[1024];
        vector[0] = (float)similarity;
        if (similarity == 1d)
        {
            return vector;
        }

        double normSquared = 0;
        for (int index = 1; index < vector.Length; index++)
        {
            float value = (2 * random.NextSingle()) - 1;
            vector[index] = value;
            normSquared += (double)value * value;
        }

        double scale = Math.Sqrt((1 - (similarity * similarity)) / normSquared);
        for (int index = 1; index < vector.Length; index++)
        {
            vector[index] = (float)(vector[index] * scale);
        }
        return vector;
    }

    private sealed record SearchSample(double Total, double Matching, double Listings);
}
