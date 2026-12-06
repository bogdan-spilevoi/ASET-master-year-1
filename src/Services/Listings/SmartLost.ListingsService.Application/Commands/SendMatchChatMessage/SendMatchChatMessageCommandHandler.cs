using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Commands.SendMatchChatMessage;

public sealed class SendMatchChatMessageCommandHandler(IMatchChatStore store, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<SendMatchChatMessageCommand, Result>
{
    public async Task<Result> Handle(SendMatchChatMessageCommand request, CancellationToken cancellationToken)
    {
        if (request.ClientMessageId == Guid.Empty || string.IsNullOrWhiteSpace(request.Text) ||
            request.Text.Length > MatchChatMessage.MaximumLength)
        {
            return Result.Failure(ListingErrors.InvalidChatMessage);
        }

        Guid memberId = user.GetRequiredUserId();
        await store.RequireOpenAsync(request.DecisionId, memberId, forWrite: true, cancellationToken);
        if (!await store.HasMessageAsync(request.DecisionId, memberId, request.ClientMessageId, cancellationToken))
        {
            store.Add(new MatchChatMessage(request.DecisionId, memberId, request.ClientMessageId,
                request.Text.Trim(), clock.GetUtcNow().UtcDateTime));
        }

        return Result.Success();
    }
}
