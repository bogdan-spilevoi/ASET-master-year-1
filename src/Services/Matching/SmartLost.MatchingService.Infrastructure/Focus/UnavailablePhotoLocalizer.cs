using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Exceptions;
using SmartLost.MatchingService.Application.Interfaces;

namespace SmartLost.MatchingService.Infrastructure.Focus;

public sealed class UnavailablePhotoLocalizer : IPhotoLocalizer
{
    public Task<FocusProposals> LocateAsync(PhotoContent photo, string hint, CancellationToken token)
    {
        return Task.FromException<FocusProposals>(new AiInferenceException("Photo localization requires an online Qwen runtime."));
    }
}
