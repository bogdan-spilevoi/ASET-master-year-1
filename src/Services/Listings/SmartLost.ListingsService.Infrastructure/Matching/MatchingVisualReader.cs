using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Interfaces;

namespace SmartLost.ListingsService.Infrastructure.Matching;

public sealed class MatchingVisualReader(HttpClient client) : IMatchingVisualReader
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerOptions.Web)
    {
        Converters = { new JsonStringEnumConverter<VisualSuggestionStatus>() }
    };

    public async Task<VisualSuggestionsResponse> ReadAsync(Guid listingId, int sourceRevision, int pageSize, string? cursor,
        CancellationToken token)
    {
        string path = FormattableString.Invariant(
            $"internal/matching/listings/{listingId:D}/visual-suggestions?expectedSourceRevision={sourceRevision}&pageSize={pageSize}");
        if (cursor is not null)
        {
            path += "&cursor=" + Uri.EscapeDataString(cursor);
        }

        return await client.GetFromJsonAsync<VisualSuggestionsResponse>(path, _json, token)
            ?? throw new InvalidDataException("Missing Matching visual suggestions.");
    }
}
