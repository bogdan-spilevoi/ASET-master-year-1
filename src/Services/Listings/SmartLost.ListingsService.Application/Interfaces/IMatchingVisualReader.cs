using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface IMatchingVisualReader
{
    Task<VisualSuggestionsResponse> ReadAsync(Guid listingId, int sourceRevision, int pageSize, string? cursor, CancellationToken token);

    Task<SuggestionUpdatesDto> ReadUpdatesAsync(Guid listingId, int sourceRevision, CancellationToken token);
}
