using SmartLost.BuildingBlocks.Core.Events;
using SmartLost.ListingsService.Domain.ValueObjects;

namespace SmartLost.ListingsService.Domain.Events;

/// <summary>A published listing's content, lifecycle or matching availability changed; carries the resulting state.</summary>
public sealed record ListingChanged(ListingSearchState Snapshot) : IDomainEvent
{
    public Guid Id { get; } = Guid.NewGuid();

    public DateTimeOffset OccurredOn { get; } = DateTimeOffset.UtcNow;
}
