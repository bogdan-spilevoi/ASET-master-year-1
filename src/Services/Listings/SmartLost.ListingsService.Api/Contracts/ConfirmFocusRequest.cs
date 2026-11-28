using SmartLost.Contracts.Listings;

namespace SmartLost.ListingsService.Api.Contracts;

public sealed record ConfirmFocusRequest(Guid OperationId, FocusBox Box, Guid? ExpectedSelectionId);
