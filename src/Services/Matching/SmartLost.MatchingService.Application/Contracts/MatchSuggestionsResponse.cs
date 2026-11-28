using SmartLost.MatchingService.Domain.Suggestions;

namespace SmartLost.MatchingService.Application.Contracts;

/// <summary>Ranked result from the development hybrid demo.</summary>
public sealed record MatchSuggestionsResponse(
    SuggestionStatus Status,
    Guid ListingId,
    int? SourceRevision,
    string? RankingVersion,
    IReadOnlyList<MatchSuggestion> Suggestions);
