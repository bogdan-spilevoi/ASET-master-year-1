using MediatR;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.MatchingService.Application.Contracts;

namespace SmartLost.MatchingService.Application.Queries.GetSuggestionUpdates;

public sealed record GetSuggestionUpdatesQuery(Guid ListingId, int Revision) : IRequest<Result<SuggestionUpdatesResponse>>;
