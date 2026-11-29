using SmartLost.Contracts.Listings;

namespace SmartLost.MatchingService.Application.Services;

public static class LexicalRanking
{
    public const string Version = "tfidf-v1";
    public const int BatchSize = VisualSuggestionLimits.TextBatchSize;
}
