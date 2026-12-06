using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;

namespace SmartLost.ListingsService.Application.Queries.GetListingMatchDecisions;

public sealed class GetListingMatchDecisionsQueryHandler(IListingLifecycleStore store, ICurrentUser user)
    : IRequestHandler<GetListingMatchDecisionsQuery, Result<IReadOnlyList<ListingMatchDecisionDto>>>
{
    public async Task<Result<IReadOnlyList<ListingMatchDecisionDto>>> Handle(GetListingMatchDecisionsQuery request, CancellationToken cancellationToken)
    {
        List<MatchDecision> decisions = await store.GetDecisionsForListingAsync(request.ListingId, user.GetRequiredUserId(), cancellationToken);
        return Result<IReadOnlyList<ListingMatchDecisionDto>>.Success([.. decisions.Select(decision =>
        {
            Listing other = decision.LostListingId == request.ListingId ? decision.FoundListing : decision.LostListing;
            return new ListingMatchDecisionDto(decision.Id, other.Id, other.Title, decision.ReviewState.ToString());
        })]);
    }
}
