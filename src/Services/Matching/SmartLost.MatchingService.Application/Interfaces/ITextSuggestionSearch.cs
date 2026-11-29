using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;

namespace SmartLost.MatchingService.Application.Interfaces;

public interface ITextSuggestionSearch
{
    Task<Result<VisualSuggestionsResponse>> SearchAsync(Guid listingId, int revision, int limit,
        string? cursor, CancellationToken cancellationToken);
}
