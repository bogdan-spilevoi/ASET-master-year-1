namespace SmartLost.ListingsService.Application.Dtos;

public sealed record SuggestedListingDto(Guid ListingId, string Title, int ListingRevision, PhotoDto Photo, double Similarity, string ThumbnailUrl, double? MatchScore = null);
