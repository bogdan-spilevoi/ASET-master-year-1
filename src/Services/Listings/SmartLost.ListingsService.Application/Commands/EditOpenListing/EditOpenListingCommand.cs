using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Application.Transactions;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Commands.EditOpenListing;

[Authorize]
public sealed record EditOpenListingCommand(Guid ListingId, EditOpenListingDto Edit) : IRequest<Result>, ITransactionalCommand;
