namespace SmartLost.ListingsService.Infrastructure.Outbox;

public sealed record CatalogRefreshCursor(Guid CategoryId, Guid? AfterListingId);
