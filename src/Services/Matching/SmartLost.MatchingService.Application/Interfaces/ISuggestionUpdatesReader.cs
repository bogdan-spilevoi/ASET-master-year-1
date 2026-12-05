using SmartLost.MatchingService.Application.Contracts;

namespace SmartLost.MatchingService.Application.Interfaces;

public interface ISuggestionUpdatesReader
{
    Task<SuggestionUpdateProjection?> ReadAsync(Guid listingId, CancellationToken cancellationToken);
}
