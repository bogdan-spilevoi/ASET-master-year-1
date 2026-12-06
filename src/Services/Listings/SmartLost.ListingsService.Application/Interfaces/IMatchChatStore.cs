using SmartLost.ListingsService.Domain.Entities;

namespace SmartLost.ListingsService.Application.Interfaces;

public interface IMatchChatStore
{
    Task RequireOpenAsync(Guid decisionId, Guid memberId, bool forWrite, CancellationToken token);

    Task<List<MatchChatMessage>> ReadAsync(Guid decisionId, Guid memberId, long? before, long? after, int limit, CancellationToken token);

    Task<bool> HasMessageAsync(Guid decisionId, Guid senderId, Guid clientMessageId, CancellationToken token);

    void Add(MatchChatMessage message);
}
