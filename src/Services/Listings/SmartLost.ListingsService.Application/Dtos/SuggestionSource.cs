namespace SmartLost.ListingsService.Application.Dtos;

public sealed record SuggestionSource(int Revision, PhotoDto? Photo, bool Eligible);
