namespace SmartLost.ListingsService.Infrastructure.Outbox;

/// <summary>Published listings read, and new Outbox rows written; already-staged snapshots are not counted.</summary>
public sealed record ListingSnapshotBackfillResult(int PublishedListings, int StagedMessages);
