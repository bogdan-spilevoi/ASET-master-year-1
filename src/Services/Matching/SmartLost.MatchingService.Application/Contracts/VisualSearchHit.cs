namespace SmartLost.MatchingService.Application.Contracts;

public sealed record VisualSearchHit(Guid ListingId, int ListingRevision, Guid PhotoId, int PhotoRevision, double Distance)
{
    public double RankDistance
    {
        get; init;
    } = Distance;
}
