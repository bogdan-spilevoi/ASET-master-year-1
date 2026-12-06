namespace SmartLost.ListingsService.Application.Dtos;

public sealed record MatchChatPageDto(IReadOnlyList<MatchChatMessageDto> Items, bool HasEarlier);
