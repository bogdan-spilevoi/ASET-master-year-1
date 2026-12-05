namespace SmartLost.Contracts.Listings;

public static class VisualSuggestionLimits
{
    public const int TextBatchSize = 10;
    public const int MaximumCandidatesPerCall = 100;
    public const int FoundBeforeLostToleranceDays = 30;
}
