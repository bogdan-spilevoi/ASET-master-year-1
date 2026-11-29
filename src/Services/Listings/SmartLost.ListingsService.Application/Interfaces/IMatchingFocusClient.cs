using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface IMatchingFocusClient
{
    Task<Result<FocusOverview>> ReadAsync(DraftPhotoTarget photo, Guid? operationId, CancellationToken token);

    Task<Result<FocusOverview>> SubmitAsync(DraftPhotoTarget photo, FocusRequest request, CancellationToken token);
}
