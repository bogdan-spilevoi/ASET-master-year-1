using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Infrastructure.Focus;
using SmartLost.MatchingService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    [Fact]
    public async Task CapacityResponsesDeferAndGenuineFailuresStillExhaustTheirBudget()
    {
        var clock = new PerformanceTestClock(_now);
        await using var system = new SuggestionHosts(clock: clock, maximumAttempts: 3);
        await system.StartAsync();
        await using ListingsDbContext listings = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(listings, ListingType.Lost, category, "Focus", publish: true);
        await listings.SaveChangesAsync();
        using HttpClient owner = system.Client(source.AuthorId);
        string path = Focus(source);
        var selection = new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(0, 0, 500, 500), null);
        await ConfirmAsync(owner, path, selection);

        system.Models.Embed = (attempt, _) =>
        {
            if (attempt > 7)
            {
                return Task.FromResult<float[]>([1, 0]);
            }
            RetryConditionHeaderValue? retryAfter = attempt switch
            {
                1 => new RetryConditionHeaderValue(TimeSpan.FromSeconds(7)),
                2 => new RetryConditionHeaderValue(clock.GetUtcNow().AddSeconds(13)),
                _ => null
            };
            throw new AiInferenceException("busy", new HttpRequestException("busy", null, HttpStatusCode.TooManyRequests), retryAfter);
        };

        foreach (int delay in new[] { 7, 13, 8, 16, 32, 60, 60 })
        {
            Assert.True(await system.RunFocusAsync());
            await using MatchingDbContext matching = system.MatchingDb();
            PhotoFocusJob job = await matching.Set<PhotoFocusJob>().SingleAsync(item => item.Id == selection.OperationId);
            Assert.Equal((0, "Pending", "focus.capacity_busy"), (job.Attempt, job.State, job.ErrorCode));
            Assert.Equal(clock.GetUtcNow().AddSeconds(delay).UtcDateTime, job.DueAt);
            Assert.False(await system.RunFocusAsync());
            clock.Advance(TimeSpan.FromSeconds(delay));
        }
        Assert.True(await system.RunFocusAsync());
        Assert.Equal(selection.OperationId, (await ReadFocusAsync(owner, path, selection.OperationId)).ActiveCropId);

        var broken = new ConfirmFocusRequest(Guid.NewGuid(), new FocusBox(500, 500, 1000, 1000), selection.OperationId);
        await ConfirmAsync(owner, path, broken);
        system.Models.Embed = (_, _) => throw new AiInferenceException("runtime failed");
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            Assert.True(await system.RunFocusAsync());
            await using MatchingDbContext matching = system.MatchingDb();
            PhotoFocusJob job = await matching.Set<PhotoFocusJob>().SingleAsync(item => item.Id == broken.OperationId);
            Assert.Equal(attempt, job.Attempt);
            Assert.Equal(attempt == 3 ? "Failed" : "Pending", job.State);
            clock.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.False(await system.RunFocusAsync());
        Assert.Equal(selection.OperationId, (await ReadFocusAsync(owner, path, broken.OperationId)).ActiveCropId);
    }

    private sealed class PerformanceTestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }

        public void Advance(TimeSpan time)
        {
            now += time;
        }
    }
}
