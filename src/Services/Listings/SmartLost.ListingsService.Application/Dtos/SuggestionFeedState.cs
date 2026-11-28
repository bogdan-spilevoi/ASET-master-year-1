using System.Text.Json.Serialization;

namespace SmartLost.ListingsService.Application.Dtos;

[JsonConverter(typeof(JsonStringEnumConverter<SuggestionFeedState>))]
public enum SuggestionFeedState
{
    Ready,
    Pending,
    Unavailable,
    CaughtUp,
    EndOfResults,
    Failed
}
