using System.Text;
using System.Text.Json;
using FluentValidation.Results;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.BuildingBlocks.Messaging.RabbitMq;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Commands.ApplyListingSnapshot;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Entities;
using SmartLost.MatchingService.Infrastructure;
using SmartLost.MatchingService.Infrastructure.Projection;
using Xunit;

namespace SmartLost.MatchingService.UnitTests.Runtime;

public sealed class ListingSnapshotProjectionTests
{
    [Fact]
    public async Task HandlerAppliesOnlyNewerSequencesAndNormalizesTheProjection()
    {
        FakeListings listings = new();
        ApplyListingSnapshotCommandHandler handler = CreateHandler(listings);
        ListingSearchSnapshot published = Snapshot(sequence: 1, categories: [" Bag "], colour: "Blue");
        Assert.Equal(ListingSnapshotOutcome.Applied, await Apply(handler, published));
        SearchListing created = Assert.Single(listings.Items);
        Assert.Equal((published.ListingId, published.OwnerId, 1L, true), (created.Id, created.AuthorId, created.ChangeSequence, created.Eligible));
        Assert.Equal(["bag"], created.CategoryKeys);
        Assert.Equal("blue", created.Colour);
        Assert.Equal(published.CurrentPhotoId, created.CurrentPhotoId);

        Assert.Equal(ListingSnapshotOutcome.Stale, await Apply(handler, published));
        ListingSearchSnapshot withdrawn = published with
        {
            ChangeSequence = 3,
            SourceRevision = 2,
            Eligible = false
        };
        Assert.Equal(ListingSnapshotOutcome.Applied, await Apply(handler, withdrawn));
        Assert.Equal(ListingSnapshotOutcome.Stale, await Apply(handler, published with
        {
            ChangeSequence = 2
        }));
        Assert.False(Assert.Single(listings.Items).Eligible);
        Assert.Equal(3, listings.Items[0].ChangeSequence);
    }

    [Fact]
    public async Task InvalidDescriptiveValuesAdvanceTheCheckpointAsIneligible()
    {
        FakeListings listings = new();
        ApplyListingSnapshotCommandHandler handler = CreateHandler(listings);
        ListingSearchSnapshot eligible = Snapshot(sequence: 1);
        await Apply(handler, eligible);
        ListingSearchSnapshot tooLong = eligible with
        {
            ChangeSequence = 2,
            Colour = new string('x', 51)
        };
        Assert.Equal(ListingSnapshotOutcome.Suppressed, await Apply(handler, tooLong));
        Assert.Empty(listings.Items);
        Assert.Equal(2, listings.Suppressed[eligible.ListingId]);
        // The older eligible snapshot cannot overwrite the suppressed checkpoint.
        Assert.Equal(ListingSnapshotOutcome.Stale, await Apply(handler, eligible));
        Assert.Equal(ListingSnapshotOutcome.Stale, await Apply(handler, tooLong));
        Assert.Equal(ListingSnapshotOutcome.Suppressed, await Apply(handler, eligible with
        {
            ChangeSequence = 3,
            CurrentPhotoRevision = null
        }));
        Assert.Equal(ListingSnapshotOutcome.Suppressed, await Apply(handler, eligible with
        {
            ChangeSequence = 4,
            Location = " "
        }));
        Assert.Equal(ListingSnapshotOutcome.Applied, await Apply(handler, eligible with
        {
            ChangeSequence = 5,
            CurrentPhotoId = null,
            CurrentPhotoRevision = null
        }));
        Assert.Null(Assert.Single(listings.Items).CurrentPhoto);
    }

    [Fact]
    public void ValidatorRequiresTheFieldsNeededForASequenceCheckpoint()
    {
        ApplyListingSnapshotCommandValidator validator = new();
        Assert.True(validator.Validate(new ApplyListingSnapshotCommand(Snapshot(sequence: 1))).IsValid);
        Assert.Equal(["matching.snapshot_required"], Codes(validator.Validate(new ApplyListingSnapshotCommand(null!))));
        ListingSearchSnapshot invalid = Snapshot(sequence: 0) with
        {
            ListingId = Guid.Empty,
            OwnerId = Guid.Empty,
            Type = (ListingType)9,
            SourceRevision = 0
        };
        Assert.Equal(["matching.listing_id_required", "matching.author_id_required", "matching.invalid_listing_type",
            "matching.invalid_source_revision", "matching.invalid_change_sequence"], Codes(validator.Validate(new ApplyListingSnapshotCommand(invalid))));
    }

    [Fact]
    public async Task InboxAcceptsOnlyVersionOneSnapshotEnvelopesAndRejectsFailedCommands()
    {
        ISender sender = Substitute.For<ISender>();
        ListingSnapshotInbox inbox = new(sender, NullLogger<ListingSnapshotInbox>.Instance);
        ListingSearchSnapshot snapshot = Snapshot(sequence: 4);
        sender.Send(Arg.Any<ApplyListingSnapshotCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result<ListingSnapshotOutcome>.Success(ListingSnapshotOutcome.Applied));
        Assert.True(await inbox.HandleAsync(Envelope(snapshot), CancellationToken.None));
        await sender.Received(1).Send(Arg.Is<ApplyListingSnapshotCommand>(command => command.Snapshot.ListingId == snapshot.ListingId &&
            command.Snapshot.ChangeSequence == 4 && command.Snapshot.CategoryKeys.SequenceEqual(snapshot.CategoryKeys)), Arg.Any<CancellationToken>());

        Assert.False(await inbox.HandleAsync(Envelope(snapshot, type: "listings.listing-changed"), CancellationToken.None));
        Assert.False(await inbox.HandleAsync(Envelope(snapshot, version: 2), CancellationToken.None));
        Assert.False(await inbox.HandleAsync("not json"u8.ToArray(), CancellationToken.None));
        Assert.False(await inbox.HandleAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new OutboxEnvelope(Guid.NewGuid(), ListingSearchSnapshot.RoutingKey, 1, "null", DateTimeOffset.UtcNow), JsonSerializerOptions.Web)), CancellationToken.None));
        Assert.False(await inbox.HandleAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new OutboxEnvelope(Guid.NewGuid(), ListingSearchSnapshot.RoutingKey, 1, "{\"type\":\"Lost\"}", DateTimeOffset.UtcNow), JsonSerializerOptions.Web)), CancellationToken.None));
        sender.Send(Arg.Any<ApplyListingSnapshotCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result<ListingSnapshotOutcome>.Failure(new Error("matching.invalid_change_sequence", "Invalid.", ErrorKind.Validation)));
        Assert.False(await inbox.HandleAsync(Envelope(snapshot), CancellationToken.None));
        await sender.Received(2).Send(Arg.Any<ApplyListingSnapshotCommand>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ConsumerIsRegisteredOnlyWhenEnabledWithTheSnapshotQueue()
    {
        Assert.DoesNotContain(Services(enabled: false).GetServices<IHostedService>(), service => service is RabbitMqQueueConsumer<ListingSnapshotInbox>);
        ServiceProvider provider = Services(enabled: true);
        Assert.Contains(provider.GetServices<IHostedService>(), service => service is RabbitMqQueueConsumer<ListingSnapshotInbox>);
        RabbitMqQueueConsumerOptions options = provider.GetRequiredService<IOptionsMonitor<RabbitMqQueueConsumerOptions>>()
            .Get(RabbitMqQueueConsumerOptions.NameFor<ListingSnapshotInbox>());
        Assert.Equal((ListingSearchSnapshot.Queue, TimeSpan.FromMilliseconds(250)), (options.Queue, options.IdleDelay));
        using IServiceScope scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ListingSnapshotInbox>());
    }

    private static ServiceProvider Services(bool enabled)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:MatchingDatabase"] = "Host=unused;Database=matching",
            ["ListingsPhotos:ApiKey"] = "test-only-key",
            ["MockAdapters:Enabled"] = "true",
            ["ListingSnapshots:ConsumerEnabled"] = enabled.ToString(),
            ["ListingSnapshots:IdleDelay"] = "00:00:00.250",
            ["RabbitMq:UserName"] = "test",
            ["RabbitMq:Password"] = "test-only-password",
            ["RabbitMq:Exchange"] = "test-events",
            ["RabbitMq:Bindings:" + ListingSearchSnapshot.Queue + ":0"] = ListingSearchSnapshot.RoutingKey
        }).Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ISender>());
        services.AddInfrastructure(configuration);
        return services.BuildServiceProvider();
    }

    private static ApplyListingSnapshotCommandHandler CreateHandler(FakeListings listings)
    {
        IUnitOfWork unitOfWork = Substitute.For<IUnitOfWork>();
        unitOfWork.BeginTransactionAsync(Arg.Any<CancellationToken>()).Returns(Substitute.For<ITransaction>());
        return new ApplyListingSnapshotCommandHandler(listings, unitOfWork, Substitute.For<IPublishedEmbeddingWork>(),
            Substitute.For<IPublishedTraitsWork>(), new MatchingOptions(), TimeProvider.System);
    }

    private static async Task<ListingSnapshotOutcome> Apply(ApplyListingSnapshotCommandHandler handler, ListingSearchSnapshot snapshot)
    {
        return (await handler.Handle(new ApplyListingSnapshotCommand(snapshot), CancellationToken.None)).Value;
    }

    private static string[] Codes(ValidationResult result)
    {
        return [.. result.Errors.Select(error => error.ErrorCode)];
    }

    private static byte[] Envelope(ListingSearchSnapshot snapshot, string type = ListingSearchSnapshot.RoutingKey, int version = 1)
    {
        OutboxEnvelope envelope = new(Guid.NewGuid(), type, version, JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web), DateTimeOffset.UtcNow);
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, JsonSerializerOptions.Web));
    }

    private static ListingSearchSnapshot Snapshot(long sequence, string[]? categories = null, string? colour = "black")
    {
        return new ListingSearchSnapshot(Guid.NewGuid(), Guid.NewGuid(), ListingType.Lost, new DateOnly(2026, 11, 20), 1, sequence,
            Guid.NewGuid(), 1, true, categories ?? ["bag"], colour, ["zip"], "Library");
    }
}
