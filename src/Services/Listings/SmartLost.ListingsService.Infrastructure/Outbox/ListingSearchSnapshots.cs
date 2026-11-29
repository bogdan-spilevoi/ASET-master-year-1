using System.Text.Json;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Domain.ValueObjects;

namespace SmartLost.ListingsService.Infrastructure.Outbox;

/// <summary>Maps Listings search state to the version-1 snapshot contract; lifecycle events and the backfill share it.</summary>
public static class ListingSearchSnapshots
{
    public static ListingSearchSnapshot ToContract(ListingSearchState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new ListingSearchSnapshot(state.ListingId, state.AuthorId, state.Type, state.OccurredOn, state.Revision,
            state.ChangeSequence, state.PhotoId, state.PhotoRevision, state.Eligible, state.CategoryKeys, state.Colour,
            state.Traits, state.Location, state.BroadClasses, state.Latitude, state.Longitude);
    }

    public static OutboxEnvelope ToEnvelope(Guid messageId, ListingSearchState state, DateTimeOffset occurredOn)
    {
        return new OutboxEnvelope(messageId, ListingSearchSnapshot.RoutingKey, ListingSearchSnapshot.Version,
            JsonSerializer.Serialize(ToContract(state), JsonSerializerOptions.Web), occurredOn);
    }
}
