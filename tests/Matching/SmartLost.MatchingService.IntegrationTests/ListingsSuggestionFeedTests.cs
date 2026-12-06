using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using SkiaSharp;
using SmartLost.BuildingBlocks.Infrastructure.Outbox;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Contracts;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.ValueObjects;
using SmartLost.ListingsService.Infrastructure.Matching;
using SmartLost.ListingsService.Infrastructure.Persistence;
using SmartLost.MatchingService.Application.Commands.ApplyListingSnapshot;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Domain.Enums;
using SmartLost.MatchingService.Domain.ValueObjects;
using SmartLost.MatchingService.Infrastructure.Ai;
using SmartLost.MatchingService.Infrastructure.AutomaticSuggestions;
using SmartLost.MatchingService.Infrastructure.Focus;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.TextMatching;
using Testcontainers.PostgreSql;
using Xunit;
using ListingsProgram = SmartLost.ListingsService.Api.Program;

namespace SmartLost.MatchingService.IntegrationTests;

public sealed partial class ListingsSuggestionFeedTests
{
    private static readonly DateTime _now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task DismissesTwentyAcrossTwoPagesAndFindsANewLowerRankedCandidateOnFreshVisit()
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(db, ListingType.Lost, category, "Source");
        Listing[] originals = [.. Enumerable.Range(1, 20).Select(i => Add(db, ListingType.Found, category, "Candidate " + i))];
        Listing newcomer = Add(db, ListingType.Found, category, "New lower ranked candidate", publish: false);
        await db.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        foreach (Listing candidate in originals)
        {
            await system.ProjectAsync(candidate, [1f, 0f]);
        }

        using HttpClient owner = system.Client(source.AuthorId);
        SuggestionFeedDto first = await ReadAsync(owner, source.Id);
        Assert.True(first.HasUnreviewed);
        Assert.Equal(3, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.Equal(first.Items.Select(item => item.ListingId), (await ReadAsync(owner, source.Id)).Items.Select(item => item.ListingId));
        using HttpResponseMessage thumbnail = await owner.GetAsync(first.Items[0].ThumbnailUrl);
        thumbnail.EnsureSuccessStatusCode();
        Assert.Equal("image/png", thumbnail.Content.Headers.ContentType?.MediaType);
        using var bitmap = SKBitmap.Decode(await thumbnail.Content.ReadAsByteArrayAsync());
        Assert.Equal(320, bitmap.Width);
        Assert.Equal(160, bitmap.Height);

        using HttpClient stranger = system.Client(Guid.NewGuid());
        using HttpResponseMessage forbiddenRead = await stranger.GetAsync(Feed(source.Id));
        Assert.Equal(HttpStatusCode.NotFound, forbiddenRead.StatusCode);
        using HttpResponseMessage forbiddenDismiss = await DismissAsync(stranger, source.Id, first, first.Items[0]);
        Assert.Equal(HttpStatusCode.NotFound, forbiddenDismiss.StatusCode);

        SuggestedListingDto repeated = first.Items[0];
        HttpResponseMessage[] parallel = await Task.WhenAll(DismissAsync(owner, source.Id, first, repeated),
            DismissAsync(owner, source.Id, first, repeated));
        foreach (HttpResponseMessage response in parallel)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            }
        }

        await DismissPageAsync(owner, source.Id, first, start: 1);
        SuggestionFeedDto second = await ReadAsync(owner, source.Id, first.NextCursor);
        Assert.Equal(3, second.Items.Count);
        Assert.Equal(first.Items[^1].Similarity, second.Items[0].Similarity);
        Assert.True(first.Items[^1].ListingId.CompareTo(second.Items[0].ListingId) < 0);
        List<Guid> dismissed = [.. first.Items.Select(item => item.ListingId)];
        for (SuggestionFeedDto page = second; ; page = await ReadAsync(owner, source.Id, page.NextCursor))
        {
            dismissed.AddRange(page.Items.Select(item => item.ListingId));
            await DismissPageAsync(owner, source.Id, page);
            if (page.NextCursor is null)
            {
                break;
            }
        }
        Assert.Equal(originals.Select(item => item.Id).Order(), dismissed);
        SuggestionFeedDto caughtUp = await ReadAsync(owner, source.Id);
        Assert.Equal(SuggestionFeedState.CaughtUp, caughtUp.Status);
        Assert.False(caughtUp.HasUnreviewed);
        Assert.Equal(20, await db.Set<SuggestionDismissal>().CountAsync());
        Assert.Empty(await db.MatchDecisions.ToListAsync());
        Assert.Empty(await db.Recoveries.ToListAsync());

        Listing original = originals.Single(item => item.Id == repeated.ListingId);
        using HttpClient foundOwner = system.Client(original.AuthorId);
        using HttpResponseMessage foundFeed = await foundOwner.GetAsync(Feed(original.Id));
        Assert.Equal(HttpStatusCode.NotFound, foundFeed.StatusCode);

        using HttpClient publisher = system.Client(newcomer.AuthorId);
        using HttpResponseMessage published = await publisher.PostAsJsonAsync($"/api/listings/drafts/{newcomer.Id:D}/publish",
            new ListingRevisionRequest(newcomer.Revision));
        Assert.Equal(HttpStatusCode.NoContent, published.StatusCode);
        await db.Entry(newcomer).ReloadAsync();
        await system.ProjectAsync(newcomer, null);
        Assert.Equal(SuggestionFeedState.CaughtUp, (await ReadAsync(owner, source.Id)).Status);
        await system.EmbedAsync(newcomer, [-1f, 0f]);

        SuggestionFeedDto fresh = await ReadAsync(owner, source.Id);
        Assert.True(fresh.HasUnreviewed);
        Assert.Equal(SuggestionFeedState.Ready, fresh.Status);
        Assert.Equal(source.Revision, fresh.SourceRevision);
        Assert.Equal((newcomer.Id, newcomer.Title, -1d),
            (Assert.Single(fresh.Items).ListingId, fresh.Items[0].Title, fresh.Items[0].Similarity));
    }

    [Fact]
    public async Task RechecksWithdrawalsReservationsRecoveriesAndPairRejectionsThenRefillsWithoutSkipping()
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(db, ListingType.Lost, category, "Source");
        Listing withdrawn = Add(db, ListingType.Found, category, "Withdrawn during ranking");
        Listing rejected = Add(db, ListingType.Found, category, "Rejected pair");
        Listing reserved = Add(db, ListingType.Found, category, "Reserved");
        Listing recovered = Add(db, ListingType.Found, category, "Recovered");
        Listing edited = Add(db, ListingType.Found, category, "Edited");
        Listing reservingLost = Add(db, ListingType.Lost, category, "Reserving lost listing");
        Listing recoveredLost = Add(db, ListingType.Lost, category, "Recovered lost listing");
        Listing[] visible = [.. Enumerable.Range(1, 14).Select(i => Add(db, ListingType.Found, category, "Visible " + i))];
        Listing[] hidden = [.. Enumerable.Range(1, 8).Select(i => Add(db, ListingType.Found, category, "Hidden " + i))];
        await db.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        foreach (Listing blocked in new[] { withdrawn, rejected, reserved, recovered, edited }.Concat(hidden))
        {
            await system.ProjectAsync(blocked, [1f, 0f]);
        }

        foreach (Listing candidate in visible)
        {
            await system.ProjectAsync(candidate, [0f, 1f]);
        }

        foreach (Listing unavailable in hidden)
        {
            unavailable.Withdraw(unavailable.AuthorId, unavailable.Revision);
        }

        var rejection = MatchDecision.CreateSuggested(source, rejected);
        rejection.Reject(source.AuthorId, _now);
        var reservation = MatchDecision.CreateSuggested(reservingLost, reserved);
        reservation.Request(reservingLost.AuthorId, _now);
        reservation.Respond(reservation.FoundListing.AuthorId, _now, true);
        var confirmation = MatchDecision.CreateSuggested(recoveredLost, recovered);
        confirmation.Request(recoveredLost.AuthorId, _now);
        confirmation.Respond(confirmation.FoundListing.AuthorId, _now, true);
        db.AddRange(rejection, reservation, confirmation, Recovery.Confirm(confirmation, recoveredLost.AuthorId, _now));
        edited.UpdateDetails(edited.AuthorId, edited.Revision, "New title", edited.Description, edited.Location, edited.OccurredOn, _now);
        await db.SaveChangesAsync();

        using HttpClient owner = system.Client(source.AuthorId);
        Listing ignored = visible.OrderBy(item => item.Id).ElementAt(4);
        using HttpResponseMessage dismissal = await owner.PutAsJsonAsync(
            $"{Feed(source.Id)}/{ignored.Id:D}/dismissal",
            new DismissSuggestionRequest(source.Photo!.Id, source.Photo.Revision, ignored.Photo!.Id, ignored.Photo.Revision));
        Assert.Equal(HttpStatusCode.NoContent, dismissal.StatusCode);
        Guid[] ordered = [.. visible.Where(item => item.Id != ignored.Id).Select(item => item.Id).Order()];

        bool raced = false;
        system.AfterRanking = async () =>
        {
            if (raced)
            {
                return;
            }

            raced = true;
            withdrawn.Withdraw(withdrawn.AuthorId, withdrawn.Revision);
            await db.SaveChangesAsync();
        };

        SuggestionFeedDto first = await ReadAsync(owner, source.Id);
        Assert.True(raced);
        Assert.Equal(3, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        Assert.Equal(ordered, (await WalkOwnerItemsAsync(owner, source.Id, first)).Select(item => item.ListingId));

        using HttpClient foundOwner = system.Client(rejected.AuthorId);
        using HttpResponseMessage foundFeed = await foundOwner.GetAsync(Feed(rejected.Id));
        Assert.Equal(HttpStatusCode.NotFound, foundFeed.StatusCode);

        SuggestedListingDto displayed = first.Items[0];
        Listing shown = visible.Single(candidate => candidate.Id == displayed.ListingId);
        await AssertThumbnailAsync(owner, displayed);
        shown.Withdraw(shown.AuthorId, shown.Revision);
        await db.SaveChangesAsync();
        using HttpResponseMessage hiddenPhoto = await owner.GetAsync(displayed.ThumbnailUrl);
        Assert.Equal(HttpStatusCode.NotFound, hiddenPhoto.StatusCode);
    }

    [Fact]
    public async Task CropRevisionsKeepDismissalsAndAReplacementOriginalCanBeReviewed()
    {
        await using var system = new SuggestionHosts();
        await system.StartAsync();
        await using ListingsDbContext db = system.ListingsDb();
        var category = Category.Create("bag");
        Listing source = Add(db, ListingType.Lost, category, "Source");
        Listing candidate = Add(db, ListingType.Found, category, "Candidate");
        await db.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        await system.ProjectAsync(candidate, [1f, 0f]);
        using HttpClient owner = system.Client(source.AuthorId);
        SuggestionFeedDto first = await ReadAsync(owner, source.Id);
        SuggestedListingDto reviewed = Assert.Single(first.Items);
        await AssertThumbnailAsync(owner, reviewed);
        await DismissPageAsync(owner, source.Id, first);

        foreach (Listing listing in new[] { source, candidate })
        {
            db.Entry(listing.Photo!).Property(photo => photo.Revision).CurrentValue++;
            listing.UpdateDetails(listing.AuthorId, listing.Revision, listing.Title, listing.Description, listing.Location,
                listing.OccurredOn, _now);
        }
        await db.SaveChangesAsync();
        await system.ProjectAsync(source, [1f, 0f]);
        await system.ProjectAsync(candidate, [1f, 0f]);
        Assert.Equal(SuggestionFeedState.CaughtUp, (await ReadAsync(owner, source.Id)).Status);
        using HttpResponseMessage staleThumbnail = await owner.GetAsync(reviewed.ThumbnailUrl);
        Assert.Equal(HttpStatusCode.NotFound, staleThumbnail.StatusCode);

        candidate.RemovePhoto(candidate.AuthorId, candidate.Revision);
        await db.SaveChangesAsync();
        AttachPhoto(db, candidate);
        await db.SaveChangesAsync();
        await system.ProjectAsync(candidate, [1f, 0f]);

        SuggestedListingDto replacement = Assert.Single((await ReadAsync(owner, source.Id)).Items);
        Assert.Equal(candidate.Id, replacement.ListingId);
        Assert.NotEqual(reviewed.Photo.Id, replacement.Photo.Id);
        SuggestionDismissal dismissal = await db.Set<SuggestionDismissal>().SingleAsync();
        Assert.Equal((1, 1), (dismissal.SourcePhotoRevision, dismissal.CandidatePhotoRevision));
    }

    private static async Task DismissPageAsync(HttpClient client, Guid sourceId, SuggestionFeedDto feed, int start = 0)
    {
        foreach (SuggestedListingDto candidate in feed.Items.Skip(start))
        {
            using HttpResponseMessage response = await DismissAsync(client, sourceId, feed, candidate);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
    }

    private static Task<HttpResponseMessage> DismissAsync(HttpClient client, Guid sourceId, SuggestionFeedDto feed, SuggestedListingDto candidate)
    {
        return client.PutAsJsonAsync($"{Feed(sourceId)}/{candidate.ListingId:D}/dismissal",
            new DismissSuggestionRequest(feed.SourcePhoto!.Id, feed.SourcePhoto.Revision, candidate.Photo.Id, candidate.Photo.Revision));
    }

    private static async Task<SuggestionFeedDto> ReadAsync(HttpClient client, Guid listingId, string? cursor = null)
    {
        string path = cursor is null ? Feed(listingId) : Feed(listingId) + "?cursor=" + Uri.EscapeDataString(cursor);
        using HttpResponseMessage response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SuggestionFeedDto>())!;
    }

    private static async Task<IReadOnlyList<SuggestedListingDto>> WalkOwnerItemsAsync(HttpClient owner, Guid listingId,
        SuggestionFeedDto first)
    {
        List<SuggestedListingDto> all = [.. first.Items];
        string? cursor = first.NextCursor;
        while (cursor is not null)
        {
            SuggestionFeedDto next = await ReadAsync(owner, listingId, cursor);
            all.AddRange(next.Items);
            cursor = next.NextCursor;
        }
        return all;
    }

    private static string Feed(Guid listingId)
    {
        return $"/api/listings/{listingId:D}/suggestions";
    }

    private static Listing Add(ListingsDbContext db, ListingType type, Category category, string title, bool publish = true,
        DateOnly? occurredOn = null)
    {
        var listing = Listing.CreateDraft(Guid.NewGuid(), type);
        listing.UpdateDetails(listing.AuthorId, listing.Revision, title, "Description", "Campus", occurredOn ?? DateOnly.FromDateTime(_now),
            _now, latitude: 46.77, longitude: 23.59);
        listing.AddCategory(listing.AuthorId, listing.Revision, category);
        AttachPhoto(db, listing);
        if (publish)
        {
            listing.Publish(listing.AuthorId, listing.Revision, _now);
        }

        db.Add(listing);
        return listing;
    }

    private static void AttachPhoto(ListingsDbContext db, Listing listing)
    {
        using var bitmap = new SKBitmap(640, 320);
        bitmap.Erase(SKColors.Blue);
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        var photo = Photo.Create("private/" + Guid.NewGuid(), "image/png", encoded.Size);
        listing.ReplacePhoto(listing.AuthorId, listing.Revision, photo);
        db.Add(new PhotoPayload(photo.Id, encoded.ToArray()));
    }

    private sealed class SuggestionHosts(bool brokered = false, DbCommandInterceptor? metrics = null,
        TimeProvider? clock = null, int maximumAttempts = 1, double labelBonus = 0, bool textFirst = false) : IAsyncDisposable
    {
        private const string Key = "test-only-listings-matching-service-key";
        private readonly string _jwtKey = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        private readonly ListingSnapshotBroker? _broker = brokered ? new ListingSnapshotBroker() : null;
        private readonly PostgreSqlContainer? _server = brokered ? null : new PostgreSqlBuilder(MatchingPostgreSqlImages.Current)
            .WithDatabase("matching_feed_tests").WithUsername("suggestion_tests").WithPassword("test-only-database-password").Build();

        private WebApplicationFactory<Program> _matching = null!;
        private WebApplicationFactory<ListingsProgram> _listings = null!;
        private string _listingsConnection = null!;
        private string _matchingConnection = null!;

        public Func<Task>? AfterRanking
        {
            get; set;
        }

        public FocusModels Models { get; } = new();

        public async Task<bool> RunTraitsAsync()
        {
            await using AsyncServiceScope scope = _matching.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<SmartLost.MatchingService.Infrastructure.Analysis.DraftAnalysisProcessor>()
                .ProcessNextAsync(CancellationToken.None);
        }

        public async Task<int> BackfillTextAsync()
        {
            await using AsyncServiceScope scope = _matching.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<LexicalBackfill>().BackfillBatchAsync(CancellationToken.None);
        }

        public async Task<bool> RunAutomaticSuggestionsAsync()
        {
            await using AsyncServiceScope scope = _matching.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AutomaticSuggestionWork>().ProcessNextAsync(CancellationToken.None);
        }

        public async Task<string> ReadInternalSuggestionVersionAsync(Listing listing)
        {
            using HttpClient client = _matching.CreateClient();
            client.DefaultRequestHeaders.Add("X-Listings-Photo-Key", Key);
            return (await client.GetFromJsonAsync<SuggestionUpdatesResponse>(
                FormattableString.Invariant($"/internal/matching/listings/{listing.Id:D}/suggestion-updates?revision={listing.Revision}")))!.Version;
        }

        public async Task<bool> RunFocusAsync()
        {
            await using AsyncServiceScope scope = _matching.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<PhotoFocusProcessor>().ProcessNextAsync(CancellationToken.None);
        }

        public async Task StartAsync()
        {
            if (_broker is not null)
            {
                await _broker.InitializeAsync();
                _matchingConnection = _broker.Database.GetConnectionString();
            }
            else
            {
                await _server!.StartAsync();
                _matchingConnection = _server.GetConnectionString();
            }
            _listingsConnection = new NpgsqlConnectionStringBuilder(_matchingConnection)
            {
                Database = "listings_feed_tests"
            }.ConnectionString;
            Dictionary<string, string?> settings = _broker?.Settings() ?? [];
            settings["ConnectionStrings:MatchingDatabase"] = _matchingConnection;
            settings["ListingsPhotos:ApiKey"] = Key;
            settings["AiRuntime:BaseUrl"] = "";
            settings["DraftAnalysis:TraitsModelVersion"] = "mock-labels-v1";
            // Text work is stepped explicitly in these tests.
            settings["Matching:UseTextFirstSuggestions"] = "false";
            settings["PhotoFocus:WorkerEnabled"] = brokered ? "true" : "false";
            _matching = new MatchingHost(settings, Models, () => new PrivatePhotoTransport(_listings.Server), metrics, clock, maximumAttempts, labelBonus, textFirst);
            _listings = new ListingsHost(_listingsConnection, _jwtKey, () =>
                new AfterResponseHandler(_matching.Server.CreateHandler(), () => AfterRanking?.Invoke() ?? Task.CompletedTask), metrics);
            await using (ListingsDbContext context = ListingsDb())
            {
                await context.Database.MigrateAsync();
            }
            await using AsyncServiceScope scope = _matching.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<MatchingDbContext>().Database.MigrateAsync();
        }

        public ListingsDbContext ListingsDb()
        {
            DbContextOptionsBuilder<ListingsDbContext> options = new DbContextOptionsBuilder<ListingsDbContext>().UseNpgsql(_listingsConnection);
            if (metrics is not null)
            {
                options.AddInterceptors(metrics);
            }
            return new ListingsDbContext(options.Options);
        }

        public MatchingDbContext MatchingDb()
        {
            return new MatchingDbContext(new DbContextOptionsBuilder<MatchingDbContext>().UseNpgsql(_matchingConnection).Options);
        }

        public async Task PublishOutboxAsync(int expected)
        {
            await using ListingsDbContext listings = ListingsDb();
            var processor = new OutboxProcessor<ListingsDbContext>(listings, _broker!.Publisher,
                Options.Create(new OutboxOptions()), TimeProvider.System, NullLogger<OutboxProcessor<ListingsDbContext>>.Instance);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            int delivered = 0;
            int batch;
            do
            {
                batch = await processor.ProcessBatchAsync(deadline.Token);
                delivered += batch;
            }
            while (batch > 0);
            Assert.Equal(expected, delivered);
            Assert.False(await listings.OutboxMessages.AnyAsync(row => row.ProcessedOn == null));
        }

        public async Task WaitForPreparationAsync(Guid listingId, EmbeddingPreparationState state)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using MatchingDbContext db = MatchingDb();
            while (!await db.EmbeddingPreparationTasks.AnyAsync(row => row.ListingId == listingId &&
                       row.IsPublicationWork && row.State == state, deadline.Token))
            {
                await Task.Delay(50, deadline.Token);
            }
        }

        public HttpClient Client(Guid owner)
        {
            HttpClient client = _listings.CreateClient();
            var jwt = new JwtSecurityToken("AuthService", "AuthService", [new Claim("sub", owner.ToString())],
                expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtKey)), SecurityAlgorithms.HmacSha256));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(jwt));
            return client;
        }

        public async Task ProjectAsync(Listing listing, float[]? vector)
        {
            await using AsyncServiceScope scope = _matching.Services.CreateAsyncScope();
            ListingSearchState state = listing.CaptureSearchState();
            var snapshot = new ListingSearchSnapshot(state.ListingId, state.AuthorId, state.Type, state.OccurredOn, state.Revision,
                state.ChangeSequence, state.PhotoId, state.PhotoRevision, state.Eligible, state.CategoryKeys, state.Colour, state.Traits,
                state.Location, state.BroadClasses);
            Assert.True((await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ApplyListingSnapshotCommand(snapshot))).IsSuccess);
            if (vector is not null)
            {
                await EmbedAsync(listing, vector);
            }
        }

        public async Task EmbedAsync(Listing listing, float[] vector)
        {
            await using AsyncServiceScope scope = _matching.Services.CreateAsyncScope();
            MatchingDbContext db = scope.ServiceProvider.GetRequiredService<MatchingDbContext>();
            var photo = new PhotoReference(listing.Photo!.Id, listing.Photo.Revision);
            db.Add(ImageEmbedding.Create(listing.Id, photo, MatchingOptions.Dinov3Version, vector));
            await db.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_listings is not null)
            {
                await _listings.DisposeAsync();
            }

            if (_matching is not null)
            {
                await _matching.DisposeAsync();
            }

            if (_broker is not null)
            {
                await _broker.DisposeAsync();
            }
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }

        private sealed class MatchingHost(Dictionary<string, string?> settings, FocusModels models, Func<HttpMessageHandler> photos,
            DbCommandInterceptor? metrics, TimeProvider? clock, int maximumAttempts, double labelBonus, bool textFirst) : WebApplicationFactory<Program>
        {
            protected override IHost CreateHost(IHostBuilder builder)
            {
                builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(settings));
                return base.CreateHost(builder);
            }

            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                if (metrics is not null)
                {
                    builder.ConfigureLogging(logging => logging.ClearProviders());
                }
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton(new MatchingOptions
                    {
                        MaximumAttempts = maximumAttempts,
                        VisualLabelMaximumBonus = labelBonus,
                        UseTextFirstSuggestions = textFirst
                    });
                    if (metrics is not null)
                    {
                        services.ConfigureDbContext<MatchingDbContext>(options => options.AddInterceptors(metrics));
                    }
                    if (clock is not null)
                    {
                        services.AddSingleton(clock);
                    }
                    services.AddSingleton<IPhotoLocalizer>(models);
                    services.AddSingleton<IImageEmbeddingGenerator>(models);
                    services.AddSingleton<IPhotoAnalyzer>(models);
                    services.AddHttpClient(nameof(ListingsPhotoClient)).ConfigurePrimaryHttpMessageHandler(photos);
                });
            }
        }

        private sealed class ListingsHost(string connectionString, string jwtKey, Func<HttpMessageHandler> matching,
            DbCommandInterceptor? metrics) : WebApplicationFactory<ListingsProgram>
        {
            protected override IHost CreateHost(IHostBuilder builder)
            {
                builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:ListingsDatabase"] = connectionString,
                    ["Jwt:SigningKey"] = jwtKey,
                    ["ListingsPhotos:ApiKey"] = Key,
                    ["RateLimiting:Policies:listing-suggestions:Capacity"] = "10000"
                }));
                return base.CreateHost(builder);
            }

            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                if (metrics is not null)
                {
                    builder.ConfigureLogging(logging => logging.ClearProviders());
                }
                builder.ConfigureTestServices(services =>
                {
                    if (metrics is not null)
                    {
                        services.ConfigureDbContext<ListingsDbContext>(options => options.AddInterceptors(metrics));
                    }
                    services.AddHttpClient<IMatchingVisualReader, MatchingVisualReader>().ConfigurePrimaryHttpMessageHandler(matching);
                    services.AddHttpClient<IMatchingFocusClient, MatchingFocusClient>().ConfigurePrimaryHttpMessageHandler(matching);
                });
            }
        }

        private sealed class PrivatePhotoTransport(TestServer server) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                HttpContext context = await server.SendAsync(http =>
                {
                    http.Connection.LocalPort = 8082;
                    http.Request.Path = request.RequestUri!.AbsolutePath;
                    http.Request.QueryString = new QueryString(request.RequestUri.Query);
                    http.Request.Headers["X-Listings-Photo-Key"] = Assert.Single(request.Headers.GetValues("X-Listings-Photo-Key"));
                }, cancellationToken);
                var response = new HttpResponseMessage((HttpStatusCode)context.Response.StatusCode)
                {
                    Content = new StreamContent(context.Response.Body)
                };
                if (context.Response.ContentType is string type)
                {
                    response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
                }
                return response;
            }
        }

        private sealed class AfterResponseHandler(HttpMessageHandler inner, Func<Task> after) : DelegatingHandler(inner)
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
                await after();
                return response;
            }
        }
    }
}
