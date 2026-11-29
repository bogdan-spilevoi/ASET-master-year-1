using SmartLost.Contracts.Listings;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface IMatchingVisualReader
{
    Task<VisualSuggestionsResponse> ReadAsync(Guid listingId, int sourceRevision, int pageSize, string? cursor, CancellationToken token);
}
