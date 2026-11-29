using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Queries.GetVisualSuggestions;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Errors;
using Xunit;

namespace SmartLost.MatchingService.UnitTests.Runtime;

public sealed class VisualSuggestionQueryTests
{
    private static readonly Guid _sourceId = Guid.NewGuid();
    private static readonly Guid _embeddingId = Guid.NewGuid();
    private static readonly Guid _photoId = Guid.NewGuid();

    [Theory]
    [InlineData(null, false, false, false, VisualSuggestionStatus.Pending)]
    [InlineData(1, false, true, false, VisualSuggestionStatus.Pending)]
    [InlineData(2, false, true, true, VisualSuggestionStatus.Unavailable)]
    [InlineData(2, true, false, false, VisualSuggestionStatus.Unavailable)]
    [InlineData(2, true, true, false, VisualSuggestionStatus.Pending)]
    [InlineData(2, true, true, true, VisualSuggestionStatus.Ready)]
    [InlineData(2, true, true, false, VisualSuggestionStatus.Failed, true)]
    [InlineData(2, true, true, true, VisualSuggestionStatus.Ready, true)]
    public async Task MapsSourceStateBeforeReturningAnEmptyPage(int? revision, bool eligible, bool hasPhoto,
        bool hasEmbedding, VisualSuggestionStatus expected, bool preparationFailed = false)
    {
        IVisualSuggestionSearch search = Substitute.For<IVisualSuggestionSearch>();
        search.SearchAsync(_sourceId, 2, 20, null, CancellationToken.None)
            .Returns(new VisualSearchPage(revision, eligible, hasPhoto ? _photoId : null, hasPhoto ? 3 : null,
                hasEmbedding ? _embeddingId : null, [], preparationFailed));
        var handler = new GetVisualSuggestionsQueryHandler(search, new MatchingOptions());

        VisualSuggestionsResponse result = (await handler.Handle(new(_sourceId, 2, 20, null), CancellationToken.None)).Value;

        Assert.Equal(expected, result.Status);
        Assert.Empty(result.Suggestions);
        Assert.Null(result.NextCursor);
    }

    [Fact]
    public async Task ReturnsDistanceDerivedScoresAndRoundTripsTheLastReturnedHit()
    {
        IVisualSuggestionSearch search = Substitute.For<IVisualSuggestionSearch>();
        var returned = new VisualSearchHit(Guid.NewGuid(), 5, Guid.NewGuid(), 7, 1.000000001);
        var lookahead = new VisualSearchHit(Guid.NewGuid(), 4, Guid.NewGuid(), 9, 1.01);
        var firstPage = new VisualSearchPage(2, true, _photoId, 3, _embeddingId, [returned, lookahead], CategoryStamp: _photoId);
        var cursor = new VisualSearchCursor(_embeddingId, 2, returned.Distance, returned.ListingId, CategoryStamp: _photoId);
        search.SearchAsync(_sourceId, 2, 1, null, CancellationToken.None).Returns(firstPage);
        search.SearchAsync(_sourceId, 2, 1, cursor, CancellationToken.None).Returns(firstPage with
        {
            Hits = [lookahead]
        });
        var handler = new GetVisualSuggestionsQueryHandler(search, new MatchingOptions());

        VisualSuggestionsResponse first = (await handler.Handle(new(_sourceId, 2, 1, null), CancellationToken.None)).Value;

        Assert.Equal(new VisualSuggestion(returned.ListingId, 5, returned.PhotoId, 7, 1d - returned.Distance, cursor.Encode()),
            Assert.Single(first.Suggestions));
        Assert.Equal(cursor.Encode(), first.NextCursor);
        VisualSuggestionsResponse next = (await handler.Handle(new(_sourceId, 2, 1, first.NextCursor), CancellationToken.None)).Value;
        Assert.Equal(lookahead.ListingId, Assert.Single(next.Suggestions).ListingId);
        Assert.Null(next.NextCursor);
    }

    [Fact]
    public async Task RejectsIncorrectSourceRevisionAndExpiredOrMalformedCursors()
    {
        IVisualSuggestionSearch search = Substitute.For<IVisualSuggestionSearch>();
        var projected = new VisualSearchPage(2, true, _photoId, 3, _embeddingId, []);
        var cursor = new VisualSearchCursor(_embeddingId, 2, 1d, Guid.NewGuid(), CategoryStamp: _photoId, RankingVersion: 3);
        search.SearchAsync(_sourceId, 1, 20, null, CancellationToken.None).Returns(projected);
        search.SearchAsync(_sourceId, 2, 20, cursor, CancellationToken.None).Returns(projected);
        var handler = new GetVisualSuggestionsQueryHandler(search, new MatchingOptions());

        Result<VisualSuggestionsResponse> older = await handler.Handle(new(_sourceId, 1, 20, null), CancellationToken.None);
        Result<VisualSuggestionsResponse> expired = await handler.Handle(new(_sourceId, 2, 20, cursor.Encode()), CancellationToken.None);
        Result<VisualSuggestionsResponse> malformed = await handler.Handle(new(_sourceId, 2, 20, "invalid"), CancellationToken.None);

        Assert.Equal(MatchingErrors.SourceRevisionNewer, Assert.Single(older.Errors));
        Assert.Equal(MatchingErrors.VisualCursorExpired, Assert.Single(expired.Errors));
        Assert.Equal(MatchingErrors.InvalidVisualCursor, Assert.Single(malformed.Errors));
    }

    [Theory]
    [InlineData(0, 0.02)]
    [InlineData(0.02, 0)]
    [InlineData(0.02, 0.04)]
    public async Task AContinuationFromDifferentRankingSettingsRequiresRestart(double cursorBonus, double configuredBonus)
    {
        IVisualSuggestionSearch search = Substitute.For<IVisualSuggestionSearch>();
        var cursor = new VisualSearchCursor(_embeddingId, 2, 0.00001, _photoId, cursorBonus, _photoId);
        var handler = new GetVisualSuggestionsQueryHandler(search, new MatchingOptions
        {
            VisualLabelMaximumBonus = configuredBonus
        });

        Result<VisualSuggestionsResponse> result = await handler.Handle(new(_sourceId, 2, 20, cursor.Encode()), CancellationToken.None);

        Assert.Equal(MatchingErrors.VisualCursorExpired, Assert.Single(result.Errors));
        await search.DidNotReceiveWithAnyArgs().SearchAsync(default, default, default, default, default);
    }

    [Fact]
    public async Task RequiresTheServiceKeyAndRejectsInvalidPageSizeBeforeSearching()
    {
        ITextSuggestionSearch search = Substitute.For<ITextSuggestionSearch>();
        search.SearchAsync(_sourceId, 2, 20, null, Arg.Any<CancellationToken>())
            .Returns(Result<VisualSuggestionsResponse>.Success(
                new VisualSuggestionsResponse(VisualSuggestionStatus.Pending, _sourceId, null, null, null, [], null)));
        using var factory = new MatchingApiFactory(overrides: new Dictionary<string, string?> { ["ListingsPhotos:ApiKey"] = "test-only-key" });
        using WebApplicationFactory<Program> host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton(search)));
        using HttpClient client = host.CreateClient();
        string route = $"/internal/matching/listings/{_sourceId:D}/visual-suggestions?expectedSourceRevision=2";
        using HttpResponseMessage denied = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        client.DefaultRequestHeaders.Add("X-Listings-Photo-Key", "test-only-key");
        using HttpResponseMessage invalid = await client.GetAsync(route + "&pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using HttpResponseMessage accepted = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        await search.Received(1).SearchAsync(_sourceId, 2, 20, null, Arg.Any<CancellationToken>());
        Assert.Single(search.ReceivedCalls());
    }
}
