using MediatR;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Errors;

namespace SmartLost.MatchingService.Application.Queries.GetVisualSuggestions;

public sealed class GetVisualSuggestionsQueryHandler(IVisualSuggestionSearch search, MatchingOptions options, ITextSuggestionSearch? textSearch = null)
    : IRequestHandler<GetVisualSuggestionsQuery, Result<VisualSuggestionsResponse>>
{
    public async Task<Result<VisualSuggestionsResponse>> Handle(GetVisualSuggestionsQuery request, CancellationToken cancellationToken)
    {
        if (options.UseTextFirstSuggestions)
        {
            return await (textSearch ?? throw new InvalidOperationException("Configure the text suggestion search."))
                .SearchAsync(request.ListingId, request.ExpectedSourceRevision, request.PageSize, request.Cursor, cancellationToken);
        }

        if (request.Cursor is string continuation &&
            (TextSuggestionCursor.TryDecode(continuation, out _) || TextSuggestionCursor.IsRetired(continuation)))
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.VisualCursorExpired);
        }

        VisualSearchCursor? cursor = null;
        if (request.Cursor is not null && !VisualSearchCursor.TryDecode(request.Cursor, out cursor))
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.InvalidVisualCursor);
        }

        if (cursor is not null && (cursor.RankingVersion != VisualSearchCursor.CurrentRankingVersion ||
            cursor.CategoryStamp is null || cursor.LabelMaximumBonus != options.VisualLabelMaximumBonus))
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.VisualCursorExpired);
        }

        VisualSearchPage page = await search.SearchAsync(request.ListingId, request.ExpectedSourceRevision,
            request.PageSize, cursor, cancellationToken);
        if (page.SourceRevision > request.ExpectedSourceRevision)
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.SourceRevisionNewer);
        }

        if (cursor is not null && (page.SourceEmbeddingId != cursor.SourceEmbeddingId || page.CategoryStamp != cursor.CategoryStamp ||
            request.ExpectedSourceRevision != cursor.SourceRevision || page.SourceRevision != cursor.SourceRevision || !page.Eligible))
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.VisualCursorExpired);
        }

        VisualSuggestionStatus status = page switch
        {
            { SourceRevision: null } => VisualSuggestionStatus.Pending,
            _ when page.SourceRevision < request.ExpectedSourceRevision => VisualSuggestionStatus.Pending,
            { Eligible: false } or { SourcePhotoId: null } => VisualSuggestionStatus.Unavailable,
            { SourceEmbeddingId: null, PreparationFailed: true } => VisualSuggestionStatus.Failed,
            { SourceEmbeddingId: null } => VisualSuggestionStatus.Pending,
            _ => VisualSuggestionStatus.Ready
        };

        VisualSuggestion[] suggestions = status == VisualSuggestionStatus.Ready
            ? [.. page.Hits.Take(request.PageSize).Select(hit =>
                new VisualSuggestion(hit.ListingId, hit.ListingRevision, hit.PhotoId, hit.PhotoRevision, 1d - hit.Distance,
                    new VisualSearchCursor(page.SourceEmbeddingId!.Value, request.ExpectedSourceRevision, hit.RankDistance, hit.ListingId,
                        options.VisualLabelMaximumBonus, page.CategoryStamp).Encode()))]
            : [];
        string? nextCursor = status == VisualSuggestionStatus.Ready && page.Hits.Count > request.PageSize ? suggestions[^1].Cursor : null;

        return Result<VisualSuggestionsResponse>.Success(new VisualSuggestionsResponse(status, request.ListingId,
            page.SourceRevision, page.SourcePhotoId, page.SourcePhotoRevision, suggestions, nextCursor));
    }
}
