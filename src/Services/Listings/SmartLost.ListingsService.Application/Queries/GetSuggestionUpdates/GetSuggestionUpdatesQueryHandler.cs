using System.Net;
using System.Text.Json;
using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Queries.GetSuggestionUpdates;

public sealed class GetSuggestionUpdatesQueryHandler(ICurrentUser user, ISuggestionStore store, IMatchingVisualReader matching)
    : IRequestHandler<GetSuggestionUpdatesQuery, Result<SuggestionUpdatesDto>>
{
    public async Task<Result<SuggestionUpdatesDto>> Handle(GetSuggestionUpdatesQuery request, CancellationToken cancellationToken)
    {
        Guid ownerId = user.GetRequiredUserId();
        SuggestionSnapshot? snapshot = await store.ReadAsync(ownerId, request.ListingId, [], cancellationToken);
        if (snapshot?.Source is not { Eligible: true, Photo: not null } source)
        {
            return Result<SuggestionUpdatesDto>.Failure(ListingErrors.NotFound);
        }

        SuggestionUpdatesDto updates;
        try
        {
            updates = await matching.ReadUpdatesAsync(request.ListingId, source.Revision, cancellationToken);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Conflict)
        {
            return Result<SuggestionUpdatesDto>.Failure(ListingErrors.RevisionConflict);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or JsonException or IOException or InvalidDataException)
        {
            return Result<SuggestionUpdatesDto>.Failure(ListingErrors.SuggestionsUnavailable);
        }

        SuggestionSnapshot? current = await store.ReadAsync(ownerId, request.ListingId, [], cancellationToken);
        if (current?.Source is not { Eligible: true, Photo: not null })
        {
            return Result<SuggestionUpdatesDto>.Failure(ListingErrors.NotFound);
        }

        return current.Source == source
            ? Result<SuggestionUpdatesDto>.Success(updates)
            : Result<SuggestionUpdatesDto>.Failure(ListingErrors.RevisionConflict);
    }
}
