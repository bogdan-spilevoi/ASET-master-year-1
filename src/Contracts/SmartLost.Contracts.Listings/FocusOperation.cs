namespace SmartLost.Contracts.Listings;

public sealed record FocusOperation(Guid Id, string State, FocusBox? Box, FocusProposals? Proposals, string? ErrorCode, Guid? RepresentationId);
