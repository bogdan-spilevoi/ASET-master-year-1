namespace SmartLost.ListingsService.Infrastructure.Outbox;

public sealed class ListingSnapshotBackfillOptions
{
    public const string SectionName = "SnapshotBackfill";

    public int BatchSize { get; set; } = 100;
}
