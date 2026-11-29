using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;

namespace SmartLost.ListingsService.Application.Queries.GetOwnedFocusPhoto;

[Authorize]
public sealed record GetOwnedFocusPhotoQuery(DraftPhotoTarget Photo) : IRequest<Result<DraftPhotoTarget>>;
