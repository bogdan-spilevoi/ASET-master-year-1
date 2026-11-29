using MediatR;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;

namespace SmartLost.MatchingService.Application.Queries.GetVisualSuggestions;

public sealed record GetVisualSuggestionsQuery(Guid ListingId, int ExpectedSourceRevision, int PageSize, string? Cursor)
    : IRequest<Result<VisualSuggestionsResponse>>;
