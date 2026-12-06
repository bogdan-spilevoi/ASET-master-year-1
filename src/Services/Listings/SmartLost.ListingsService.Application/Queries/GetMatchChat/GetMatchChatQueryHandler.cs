using System.Globalization;
using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Queries.GetMatchChat;

public sealed class GetMatchChatQueryHandler(IMatchChatStore store, ICurrentUser user)
    : IRequestHandler<GetMatchChatQuery, Result<MatchChatPageDto>>
{
    private const int PageSize = 30;

    public async Task<Result<MatchChatPageDto>> Handle(GetMatchChatQuery request, CancellationToken cancellationToken)
    {
        if (request.Before is <= 0 || request.After is <= 0 || (request.Before.HasValue && request.After.HasValue))
        {
            return Result<MatchChatPageDto>.Failure(ListingErrors.InvalidChatCursor);
        }

        Guid memberId = user.GetRequiredUserId();
        await store.RequireOpenAsync(request.DecisionId, memberId, forWrite: false, cancellationToken);
        List<MatchChatMessage> messages = await store.ReadAsync(request.DecisionId, memberId, request.Before, request.After,
            PageSize + 1, cancellationToken);
        bool hasEarlier = !request.After.HasValue && messages.Count > PageSize;
        IEnumerable<MatchChatMessage> page = messages.Take(PageSize);
        if (!request.After.HasValue)
        {
            page = page.Reverse();
        }

        return Result<MatchChatPageDto>.Success(new([.. page.Select(message => new MatchChatMessageDto(
            message.Id.ToString(CultureInfo.InvariantCulture), message.SenderId == memberId, message.Text, message.SentAtUtc))], hasEarlier));
    }
}
