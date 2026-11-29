namespace SmartLost.ListingsService.Application.Dtos;

public sealed record SuggestionCandidate(Guid ListingId, string Title, int Revision, PhotoDto Photo, bool Dismissed);
