using MediatR;
using SmartLost.BuildingBlocks.Application.Authorization;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Application.Queries.GetListingSuggestions;

[Authorize]
public sealed record GetListingSuggestionsQuery(Guid ListingId, string? Cursor) : IRequest<Result<SuggestionFeedDto>>;
