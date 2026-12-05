namespace SmartLost.MatchingService.Application.Contracts;

public sealed record SuggestionUpdateProjection(int Revision, bool Available, long Version);
