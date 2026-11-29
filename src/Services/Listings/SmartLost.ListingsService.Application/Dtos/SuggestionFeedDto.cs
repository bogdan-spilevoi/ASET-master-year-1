namespace SmartLost.ListingsService.Application.Dtos;

public sealed record SuggestionFeedDto(SuggestionFeedState Status, int SourceRevision, PhotoDto? SourcePhoto,
    IReadOnlyList<SuggestedListingDto> Items, string? NextCursor)
{
    public bool HasUnreviewed => Items.Count > 0;

    public bool HasMoreCandidates => NextCursor is not null;
}
