using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Queries.GetListingMatchDecisions;

[Authorize]
public sealed record GetListingMatchDecisionsQuery(Guid ListingId) : IRequest<Result<IReadOnlyList<ListingMatchDecisionDto>>>;
