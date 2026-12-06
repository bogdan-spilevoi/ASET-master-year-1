namespace SmartLost.ListingsService.Domain.Entities;

public sealed class MatchChatMessage(Guid decisionId, Guid senderId, Guid clientMessageId, string text, DateTime sentAtUtc)
{
    public const int MaximumLength = 1000;
    public long Id
    {
        get; private set;
    }
    public Guid DecisionId { get; private set; } = decisionId;
    public Guid SenderId { get; private set; } = senderId;
    public Guid ClientMessageId { get; private set; } = clientMessageId;
    public string Text { get; private set; } = text;
    public DateTime SentAtUtc { get; private set; } = sentAtUtc;
}
