namespace SmartLost.ListingsService.Application.Dtos;

public sealed record SuggestionSnapshot(SuggestionSource Source, IReadOnlyList<SuggestionCandidate> Candidates);
