using MediatR;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;

namespace SmartLost.MatchingService.Application.Commands.ApplyListingSnapshot;

/// <summary>Applies one delivered Listings snapshot to the SearchListing projection if its change sequence is newer.</summary>
public sealed record ApplyListingSnapshotCommand(ListingSearchSnapshot Snapshot, DateTime? PublicationStartedAtUtc = null)
    : IRequest<Result<ListingSnapshotOutcome>>;
