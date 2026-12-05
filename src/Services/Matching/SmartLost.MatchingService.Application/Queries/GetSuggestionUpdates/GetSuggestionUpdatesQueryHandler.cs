using System.Globalization;
using MediatR;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Domain.Errors;

namespace SmartLost.MatchingService.Application.Queries.GetSuggestionUpdates;

public sealed class GetSuggestionUpdatesQueryHandler(ISuggestionUpdatesReader reader)
    : IRequestHandler<GetSuggestionUpdatesQuery, Result<SuggestionUpdatesResponse>>
{
    public async Task<Result<SuggestionUpdatesResponse>> Handle(GetSuggestionUpdatesQuery request, CancellationToken cancellationToken)
    {
        SuggestionUpdateProjection? source = await reader.ReadAsync(request.ListingId, cancellationToken);
        if (source?.Revision > request.Revision)
        {
            return Result<SuggestionUpdatesResponse>.Failure(MatchingErrors.SourceRevisionNewer);
        }

        long version = source is { Available: true } && source.Revision == request.Revision ? source.Version : 0;
        return Result<SuggestionUpdatesResponse>.Success(new SuggestionUpdatesResponse(version.ToString(CultureInfo.InvariantCulture)));
    }
}
