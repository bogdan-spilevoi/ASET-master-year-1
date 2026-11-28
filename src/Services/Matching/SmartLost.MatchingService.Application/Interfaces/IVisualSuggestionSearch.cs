using SmartLost.MatchingService.Application.Contracts;

namespace SmartLost.MatchingService.Application.Interfaces;

public interface IVisualSuggestionSearch
{
    Task<VisualSearchPage> SearchAsync(Guid listingId, int expectedSourceRevision,
        int pageSize, VisualSearchCursor? cursor, CancellationToken cancellationToken);
}
