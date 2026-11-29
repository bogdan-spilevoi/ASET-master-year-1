using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;

namespace SmartLost.MatchingService.Application.Interfaces;

public interface IPhotoLocalizer
{
    Task<FocusProposals> LocateAsync(PhotoContent photo, string hint, CancellationToken token);
}
