using System.Net;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Infrastructure.Ai;

/// <summary>Private Listings photo source for trusted service workflows.</summary>
public sealed class ListingsPhotoClient(HttpClient client) : IPublishedListingPhotoReader
{
    public Task<PhotoContent?> ReadAsync(Guid listingId, PhotoReference photo, CancellationToken cancellationToken)
    {
        return ReadPathAsync(FormattableString.Invariant($"internal/listings/{listingId:D}/photos/{photo.PhotoId:D}/revisions/{photo.Revision}"),
            cancellationToken);
    }

    public Task<PhotoContent?> ReadFocusAsync(DraftPhotoTarget photo, FocusBox? box, CancellationToken token)
    {
        string path = FormattableString.Invariant($"internal/listings/{photo.ListingId:D}/photos/{photo.PhotoId:D}/revisions/{photo.PhotoRevision}/focus");
        if (box is not null)
        {
            path += FormattableString.Invariant($"?left={box.Left}&top={box.Top}&right={box.Right}&bottom={box.Bottom}");
        }
        return ReadPathAsync(path, token);
    }

    private async Task<PhotoContent?> ReadPathAsync(string path, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not ("image/png" or "image/jpeg"))
        {
            throw new InvalidDataException("Invalid Listings photo content type.");
        }
        return new PhotoContent(await response.Content.ReadAsByteArrayAsync(cancellationToken), mediaType);
    }
}
