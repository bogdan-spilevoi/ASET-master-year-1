using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Commands.RespondToMatch;

public sealed class RespondToMatchCommandHandler(IListingLifecycleStore store, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<RespondToMatchCommand, Result<DecisionDto>>
{
    public async Task<Result<DecisionDto>> Handle(RespondToMatchCommand request, CancellationToken cancellationToken)
    {
        Guid finderId = user.GetRequiredUserId();
        MatchDecision decision = await store.GetFinderDecisionAsync(request.DecisionId, finderId, cancellationToken);
        MatchDecisionState target = request.Approve ? MatchDecisionState.Accepted : MatchDecisionState.Rejected;
        if (decision.ReviewState == target && decision.DecidedBy == finderId)
        {
            return Result<DecisionDto>.Success(new(decision.Id, target.ToString()));
        }

        if (decision.ReviewState != MatchDecisionState.Requested)
        {
            return Result<DecisionDto>.Failure(ListingErrors.InvalidState);
        }

        decision.Respond(finderId, clock.GetUtcNow().UtcDateTime, request.Approve);

        return Result<DecisionDto>.Success(new(decision.Id, decision.State.ToString()));
    }
}
