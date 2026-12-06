namespace SmartLost.ListingsService.Api.Contracts;

public sealed record SendMatchChatMessageRequest(Guid ClientMessageId, string? Text);
