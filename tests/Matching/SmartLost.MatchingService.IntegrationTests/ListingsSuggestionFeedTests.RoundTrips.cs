using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.BuildingBlocks.Infrastructure.Outbox;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Outbox;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public async Task AuditBackfillAndOutboxCommands(int count)
    {
        const int BatchSize = 3;
        var metrics = new SearchCommandTiming();
        await using var system = new SuggestionHosts(metrics: metrics);
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        for (int i = 0; i < count; i++)
        {
            Add(db, ListingType.Found, category, "Audit item " + i);
        }
        await db.SaveChangesAsync();
        await db.OutboxMessages.ExecuteDeleteAsync();

        var backfill = new ListingSnapshotBackfill(db, TimeProvider.System);
        metrics.Commands.Clear();
        long started = Stopwatch.GetTimestamp();
        Assert.Equal(new ListingSnapshotBackfillResult(count, count), await backfill.RunAsync(BatchSize, CancellationToken.None));
        ReportCommands($"backfill {count}", started, metrics);
        int batches = (count + BatchSize - 1) / BatchSize;
        Assert.Equal(batches, metrics.Commands.Count(item => item.Kind == "nonquery"));
        Assert.Equal(batches + (count % BatchSize == 0 ? 1 : 0), metrics.Commands.Count(item => item.Kind == "reader"));
        metrics.Commands.Clear();
        started = Stopwatch.GetTimestamp();
        Assert.Equal(new ListingSnapshotBackfillResult(count, 0), await backfill.RunAsync(BatchSize, CancellationToken.None));
        ReportCommands($"backfill-rerun {count}", started, metrics);
        Assert.Equal(batches, metrics.Commands.Count(item => item.Kind == "nonquery"));

        var publisher = new AuditPublisher();
        var outbox = new OutboxProcessor<ListingsDbContext>(db, publisher, Options.Create(new OutboxOptions
        {
            BatchSize = BatchSize
        }), TimeProvider.System, NullLogger<OutboxProcessor<ListingsDbContext>>.Instance);
        metrics.Commands.Clear();
        started = Stopwatch.GetTimestamp();
        for (int i = 0; i < batches; i++)
        {
            Assert.Equal(Math.Min(BatchSize, count - (i * BatchSize)), await outbox.ProcessBatchAsync(CancellationToken.None));
        }
        ReportCommands($"outbox {count}", started, metrics);
        Assert.Equal(count, publisher.Messages.Distinct().Count());
        Assert.Equal(count + batches, metrics.Commands.Count(item => item.Kind == "reader"));
        Assert.Equal(count + batches, metrics.Commands.Count(item => item.Kind == "nonquery"));
        Assert.Equal(count, metrics.Commands.Count(item => item.Sql.Contains("RETURNING *", StringComparison.Ordinal)));
        Assert.DoesNotContain(metrics.Commands, item => item.Kind == "reader" &&
            item.Sql.StartsWith("SELECT", StringComparison.Ordinal) && item.Sql.Contains("LeaseId", StringComparison.Ordinal));
        metrics.Commands.Clear();
        started = Stopwatch.GetTimestamp();
        Assert.Equal(0, await outbox.ProcessBatchAsync(CancellationToken.None));
        ReportCommands($"outbox-idle {count}", started, metrics);
        Assert.Equal(2, metrics.Commands.Count);
    }

    [Fact]
    public async Task AuditThumbnailColdAndWarmCommands()
    {
        var metrics = new SearchCommandTiming();
        await using var system = new SuggestionHosts(metrics: metrics);
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(db, ListingType.Lost, category, "Source");
        Listing[] candidates = [.. Enumerable.Range(0, 10).Select(i => Add(db, ListingType.Found, category, "Thumbnail " + i))];
        await db.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        foreach (Listing candidate in candidates)
        {
            await system.ProjectAsync(candidate, [1f, 0f]);
        }

        using HttpClient owner = system.Client(source.AuthorId);
        await ReadAsync(owner, source.Id);
        metrics.Commands.Clear();
        long start = Stopwatch.GetTimestamp();
        SuggestionFeedDto page = await ReadAsync(owner, source.Id);
        Assert.Equal(10, page.Items.Count);
        ReportCommands("thumbnail-feed", start, metrics);
        foreach (string phase in new[] { "cold", "warm" })
        {
            List<double> times = [];
            metrics.Commands.Clear();
            foreach (SuggestedListingDto item in page.Items)
            {
                long request = Stopwatch.GetTimestamp();
                using HttpResponseMessage response = await owner.GetAsync(item.ThumbnailUrl);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
                times.Add(Stopwatch.GetElapsedTime(request).TotalMilliseconds);
            }

            int access = metrics.Commands.Count(command => command.Sql.Contains("SuggestionThumbnailAccess", StringComparison.Ordinal));
            int originals = metrics.Commands.Count(command => command.Sql.Contains("\"Bytes\"", StringComparison.Ordinal));
            Assert.Equal(10, access);
            Assert.Equal(phase == "cold" ? 10 : 0, originals);
            Console.WriteLine(FormattableString.Invariant(
                $"AUDIT thumbnails {phase} | requests {times.Count} | HTTP p50/p95 {Stats(times)} | access {access} | original {originals} | DB {metrics.Commands.Sum(command => command.Milliseconds):F2}ms"));
        }
    }

    [Fact]
    public async Task ConcurrentThumbnailRequestsShareOneOriginalRead()
    {
        var metrics = new SearchCommandTiming();
        await using var system = new SuggestionHosts(metrics: metrics);
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(db, ListingType.Lost, category, "Source");
        Listing candidate = Add(db, ListingType.Found, category, "Candidate");
        await db.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        await system.ProjectAsync(candidate, [1f, 0f]);

        using HttpClient owner = system.Client(source.AuthorId);
        SuggestedListingDto item = Assert.Single((await ReadAsync(owner, source.Id)).Items);
        metrics.Commands.Clear();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => AssertThumbnailAsync(owner, item)));
        Assert.Equal(6, metrics.Commands.Count(command => command.Sql.Contains("SuggestionThumbnailAccess", StringComparison.Ordinal)));
        Assert.Single(metrics.Commands, command => command.Sql.Contains("\"Bytes\"", StringComparison.Ordinal));
    }

    private static void ReportCommands(string scenario, long start, SearchCommandTiming metrics)
    {
        DatabaseCommandSample[] commands = [.. metrics.Commands];
        Console.WriteLine(FormattableString.Invariant(
            $"AUDIT {scenario} | reader {commands.Count(item => item.Kind == "reader")} nonquery {commands.Count(item => item.Kind == "nonquery")} scalar {commands.Count(item => item.Kind == "scalar")} | DB {commands.Sum(item => item.Milliseconds):F2}ms | elapsed {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}ms"));
    }

    private sealed class AuditPublisher : IOutboxMessagePublisher
    {
        public List<Guid> Messages
        {
            get;
        } = [];

        public Task PublishAsync(OutboxEnvelope message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Messages.Add(message.Id);
            return Task.CompletedTask;
        }
    }
}
