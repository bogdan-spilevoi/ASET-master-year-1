namespace SmartLost.ListingsService.Application.Dtos;

public sealed record MatchChatMessageDto(string Id, bool SentByMe, string Text, DateTime SentAtUtc);
