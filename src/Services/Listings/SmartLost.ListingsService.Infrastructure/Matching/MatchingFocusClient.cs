using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Infrastructure.Matching;

public sealed class MatchingFocusClient(HttpClient client) : IMatchingFocusClient
{
    public Task<Result<FocusOverview>> ReadAsync(DraftPhotoTarget photo, Guid? operationId, CancellationToken token)
    {
        string path = Path(photo);
        if (operationId is Guid id)
        {
            path += $"?operationId={id:D}";
        }
        return SendAsync(() => client.GetAsync(path, token), photo, token);
    }

    public Task<Result<FocusOverview>> SubmitAsync(DraftPhotoTarget photo, FocusRequest request, CancellationToken token)
    {
        return SendAsync(() => client.PostAsJsonAsync(Path(photo), request, token), photo, token);
    }

    private static async Task<Result<FocusOverview>> SendAsync(Func<Task<HttpResponseMessage>> send,
        DraftPhotoTarget photo, CancellationToken token)
    {
        try
        {
            using HttpResponseMessage response = await send();
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                return Result<FocusOverview>.Failure(ListingErrors.FocusSelectionConflict);
            }
            response.EnsureSuccessStatusCode();
            FocusOverview? overview = await response.Content.ReadFromJsonAsync<FocusOverview>(cancellationToken: token);
            if (overview?.Photo == photo)
            {
                return Result<FocusOverview>.Success(overview);
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or JsonException or
            IOException or OperationCanceledException)
        {
            return Result<FocusOverview>.Failure(ListingErrors.SuggestionsUnavailable);
        }
        return Result<FocusOverview>.Failure(ListingErrors.SuggestionsUnavailable);
    }

    private static string Path(DraftPhotoTarget photo)
    {
        return FormattableString.Invariant(
            $"internal/matching/listings/{photo.ListingId:D}/photos/{photo.PhotoId:D}/{photo.PhotoRevision}/focus");
    }
}
