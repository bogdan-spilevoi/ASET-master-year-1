namespace SmartLost.ListingsService.Api.Contracts;

public sealed record ProposeFocusRequest(Guid OperationId, string? Hint);
