using System.Text.Json;
using SmartLost.BuildingBlocks.Application.Outbox;
using SmartLost.BuildingBlocks.Core.Events;
using SmartLost.ListingsService.Domain.Events;

namespace SmartLost.ListingsService.Infrastructure.Outbox;

/// <summary>
/// Stages listing search snapshots for Matching and decision notification metadata in the same save as the
/// Listings change.
/// </summary>
public sealed class ListingsOutboxEventMapper : IOutboxEventMapper
{
    public OutboxEnvelope? Map(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        return domainEvent switch
        {
            ListingChanged listing => ListingSearchSnapshots.ToEnvelope(listing.Id, listing.Snapshot, listing.OccurredOn),
            MatchDecisionChanged decision => new OutboxEnvelope(decision.Id, "listings.match-decision-changed", 1,
                JsonSerializer.Serialize(new
                {
                    decision.DecisionId,
                    decision.State,
                    decision.RecoveryId
                }, JsonSerializerOptions.Web),
                decision.OccurredOn),
            _ => null
        };
    }
}
