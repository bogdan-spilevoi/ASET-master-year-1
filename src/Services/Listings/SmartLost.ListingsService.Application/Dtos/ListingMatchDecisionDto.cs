namespace SmartLost.ListingsService.Application.Dtos;

public sealed record ListingMatchDecisionDto(Guid DecisionId, Guid OtherListingId, string OtherTitle, string State);
