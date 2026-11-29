using System.Net;
using System.Text.Json;
using MediatR;
using SmartLost.BuildingBlocks.Application.Authentication;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Application.Interfaces;
using SmartLost.ListingsService.Domain.Errors;

namespace SmartLost.ListingsService.Application.Queries.GetListingSuggestions;

public sealed class GetListingSuggestionsQueryHandler(ICurrentUser user, ISuggestionStore store, IMatchingVisualReader matching,
    ListingSuggestionOptions options)
    : IRequestHandler<GetListingSuggestionsQuery, Result<SuggestionFeedDto>>
{
    private const int PageSize = 3;
    private const int BatchSize = VisualSuggestionLimits.TextBatchSize;

    public async Task<Result<SuggestionFeedDto>> Handle(GetListingSuggestionsQuery request, CancellationToken cancellationToken)
    {
        Guid ownerId = user.GetRequiredUserId();
        SuggestionSnapshot? snapshot = await store.ReadAsync(ownerId, request.ListingId, [], cancellationToken);
        if (snapshot is null)
        {
            return Result<SuggestionFeedDto>.Failure(ListingErrors.NotFound);
        }

        SuggestionSource source = snapshot.Source;
        if (!source.Eligible || source.Photo is null)
        {
            return Page(SuggestionFeedState.Unavailable, source);
        }

        string? cursor = request.Cursor;
        HashSet<string> cursors = new(StringComparer.Ordinal);
        if (cursor is not null)
        {
            cursors.Add(cursor);
        }

        List<VisualSuggestion> ranked = [];
        List<SuggestedListingDto> items = [];
        int remainingBatches = options.MaxBatchesPerRequest;
        int requestedBatches = 1;
        do
        {
            int usedBatches = Math.Min(requestedBatches, remainingBatches);
            int batchSize = usedBatches * BatchSize;
            remainingBatches -= usedBatches;
            VisualSuggestionsResponse batch;
            try
            {
                batch = await matching.ReadAsync(request.ListingId, source.Revision, batchSize, cursor, cancellationToken);
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.BadRequest && request.Cursor is not null)
            {
                return Result<SuggestionFeedDto>.Failure(ListingErrors.InvalidSuggestionCursor);
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Conflict)
            {
                return Result<SuggestionFeedDto>.Failure(request.Cursor is null ? ListingErrors.RevisionConflict : ListingErrors.StaleSuggestionCursor);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
                error is HttpRequestException or OperationCanceledException or JsonException or IOException)
            {
                return Result<SuggestionFeedDto>.Failure(ListingErrors.SuggestionsUnavailable);
            }

            if (batch.ListingId != request.ListingId || batch.Suggestions.Count > batchSize ||
                (batch.NextCursor is string next && !cursors.Add(next)))
            {
                return Result<SuggestionFeedDto>.Failure(ListingErrors.SuggestionsUnavailable);
            }

            // Recheck earlier survivors too, because Listings can change during a refill.
            var batchIds = batch.Suggestions.Select(hit => hit.ListingId).ToHashSet();
            ranked.RemoveAll(hit => batchIds.Contains(hit.ListingId));
            ranked.AddRange(batch.Suggestions.DistinctBy(hit => hit.ListingId));
            snapshot = await store.ReadAsync(ownerId, request.ListingId, [.. ranked.Select(hit => hit.ListingId)], cancellationToken);
            if (snapshot is null)
            {
                return Result<SuggestionFeedDto>.Failure(ListingErrors.NotFound);
            }

            if (!snapshot.Source.Eligible || snapshot.Source.Photo is null)
            {
                return Page(SuggestionFeedState.Unavailable, snapshot.Source);
            }

            if (source != snapshot.Source)
            {
                return Result<SuggestionFeedDto>.Failure(ListingErrors.RevisionConflict);
            }

            bool current = batch.SourceRevision == source.Revision && batch.SourcePhotoId == source.Photo.Id &&
                batch.SourcePhotoRevision == source.Photo.Revision;
            if (batch.Status != VisualSuggestionStatus.Ready || !current)
            {
                SuggestionFeedState state = batch.Status == VisualSuggestionStatus.Failed && current
                    ? SuggestionFeedState.Failed : SuggestionFeedState.Pending;
                return Page(state, source);
            }

            var candidates = snapshot.Candidates.ToDictionary(candidate => candidate.ListingId);
            ranked.RemoveAll(hit => !candidates.TryGetValue(hit.ListingId, out SuggestionCandidate? candidate) || candidate.Dismissed ||
                candidate.Revision != hit.ListingRevision || candidate.Photo.Id != hit.PhotoId || candidate.Photo.Revision != hit.PhotoRevision);
            items = [.. ranked.Take(PageSize).Select(hit => ToItem(request.ListingId, candidates[hit.ListingId], hit.Similarity, hit.MatchScore))];
            cursor = batch.NextCursor;
            if (ranked.Count > PageSize)
            {
                // Matching generated this cursor from the last consumed hit's ordering key,
                // including when the fetched batch is the final one.
                cursor = ranked[PageSize - 1].Cursor;
                if (string.IsNullOrEmpty(cursor))
                {
                    return Result<SuggestionFeedDto>.Failure(ListingErrors.SuggestionsUnavailable);
                }
            }
            else if (cursor is not null && ranked.Count < PageSize)
            {
                int visibleInBatch = ranked.Count(hit => batchIds.Contains(hit.ListingId));
                int remaining = PageSize - ranked.Count;
                int maxBatchesPerCall = VisualSuggestionLimits.MaximumCandidatesPerCall / BatchSize;
                requestedBatches = visibleInBatch == 0 ? maxBatchesPerCall :
                    Math.Clamp(((remaining * usedBatches) + visibleInBatch - 1) / visibleInBatch, 1, maxBatchesPerCall);
            }
        }
        while (items.Count < PageSize && cursor is not null && remainingBatches > 0);

        if (items.Count == 0 && cursor is null)
        {
            return Page(request.Cursor is null ? SuggestionFeedState.CaughtUp : SuggestionFeedState.EndOfResults, source);
        }

        return Page(SuggestionFeedState.Ready, source, items, cursor);
    }

    private static SuggestedListingDto ToItem(Guid listingId, SuggestionCandidate candidate, double similarity, double? matchScore)
    {
        PhotoDto photo = candidate.Photo;
        string thumbnail = FormattableString.Invariant(
            $"/api/listings/{listingId:D}/suggestions/{candidate.ListingId:D}/thumbnail?photoId={photo.Id:D}&photoRevision={photo.Revision}");
        return new SuggestedListingDto(candidate.ListingId, candidate.Title, candidate.Revision, photo, similarity, thumbnail, matchScore);
    }

    private static Result<SuggestionFeedDto> Page(SuggestionFeedState state, SuggestionSource source,
        IReadOnlyList<SuggestedListingDto>? items = null, string? cursor = null)
    {
        return Result<SuggestionFeedDto>.Success(new SuggestionFeedDto(state, source.Revision, source.Photo, items ?? [], cursor));
    }
}
