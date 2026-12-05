using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.Contracts.Listings;
using SmartLost.MatchingService.Application.Contracts;
using SmartLost.MatchingService.Application.Interfaces;
using SmartLost.MatchingService.Application.Services;
using SmartLost.MatchingService.Domain.Errors;
using SmartLost.MatchingService.Infrastructure.Persistence;
using SmartLost.MatchingService.Infrastructure.Persistence.Repositories;

namespace SmartLost.MatchingService.Infrastructure.TextMatching;

public sealed class TextSuggestionSearch(MatchingDbContext db, MatchingOptions options) : ITextSuggestionSearch
{
    private static readonly string _candidatesSql = VisualSuggestionSearch.RepresentationCtes + ",\n" + ReadSql("TextSuggestionCandidates.sql");
    private static readonly string _scoringSql = ReadSql("TextSuggestionScoring.sql");
    private static readonly string _searchSql = WithScoring(ReadSql("TextSuggestionPageBatch.sql")) + ReadSql("TextSuggestionSearch.sql");

    internal static string WithScoring(string batchSql)
    {
        return _candidatesSql + batchSql + _scoringSql;
    }

    internal static NpgsqlParameter[] ScoringParameters(MatchingOptions options, Guid listingId, int revision, TextSuggestionCursor? prior)
    {
        return
        [
            new NpgsqlParameter<Guid>("listing_id", listingId),
            new NpgsqlParameter<int>("source_revision", revision),
            new NpgsqlParameter<string>("model", options.EmbeddingVersion.ModelVersion),
            new NpgsqlParameter<string>("preprocessing", options.EmbeddingVersion.PreprocessingVersion),
            new NpgsqlParameter<int>("days", options.FoundBeforeLostToleranceDays),
            new NpgsqlParameter<bool>("has_cursor", prior is not null),
            new NpgsqlParameter<Guid>("cursor_embedding", prior?.EmbeddingId ?? Guid.Empty),
            new NpgsqlParameter<string>("cursor_fingerprint", prior?.Fingerprint ?? string.Empty),
            new NpgsqlParameter<long>("cursor_corpus", prior?.CorpusVersion ?? 0),
            new NpgsqlParameter<double>("text_weight", options.TextSimilarityWeight),
            new NpgsqlParameter<double>("visual_weight", 1 - options.TextSimilarityWeight)
        ];
    }

    public async Task<Result<VisualSuggestionsResponse>> SearchAsync(Guid listingId, int revision, int limit,
        string? cursor, CancellationToken cancellationToken)
    {
        TextSuggestionCursor? prior = null;
        Guid ranking = RankingStamp();
        if (cursor is not null && !TextSuggestionCursor.TryDecode(cursor, out prior))
        {
            return Result<VisualSuggestionsResponse>.Failure(VisualSearchCursor.TryDecode(cursor, out _) || TextSuggestionCursor.IsRetired(cursor)
                ? MatchingErrors.VisualCursorExpired : MatchingErrors.InvalidVisualCursor);
        }
        if (prior is not null && (prior.Revision != revision || prior.RankingStamp != ranking))
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.VisualCursorExpired);
        }

        int batch = prior?.Batch ?? 0;
        // Normal reads rank one batch. Refills may request several independently ranked batches in one round trip.
        int windowSize = (limit + LexicalRanking.BatchSize - 1) / LexicalRanking.BatchSize * LexicalRanking.BatchSize;
        List<TextSuggestionRow> rows = await db.Database.SqlQueryRaw<TextSuggestionRow>(_searchSql,
        [
            .. ScoringParameters(options, listingId, revision, prior),
            new NpgsqlParameter<int>("batch_offset", batch * LexicalRanking.BatchSize),
            new NpgsqlParameter<int>("lookahead", windowSize + 1),
            new NpgsqlParameter<int>("window_size", windowSize),
            new NpgsqlParameter<int>("batch_size", LexicalRanking.BatchSize)
        ]).ToListAsync(cancellationToken);

        TextSuggestionRow source = rows[0];
        if (source.SourceRevision > revision)
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.SourceRevisionNewer);
        }
        if (prior is not null && (source.SourceRevision != revision || source.Eligible != true ||
            source.EmbeddingId != prior.EmbeddingId || source.Fingerprint != prior.Fingerprint || source.CorpusVersion != prior.CorpusVersion))
        {
            return Result<VisualSuggestionsResponse>.Failure(MatchingErrors.VisualCursorExpired);
        }

        VisualSuggestionStatus status = source switch
        {
            { SourceRevision: null } => VisualSuggestionStatus.Pending,
            _ when source.SourceRevision < revision => VisualSuggestionStatus.Pending,
            { Eligible: false } or { CurrentPhotoId: null } => VisualSuggestionStatus.Unavailable,
            { ImageFailed: true } => VisualSuggestionStatus.Failed,
            { EmbeddingId: null } or { Fingerprint: null } => VisualSuggestionStatus.Pending,
            _ => VisualSuggestionStatus.Ready
        };

        int consumed = prior?.Consumed ?? 0;
        int total = source.ListingId.HasValue ? rows.Count : 0;
        List<VisualSuggestion> suggestions = [];
        string? next = null;
        if (status == VisualSuggestionStatus.Ready)
        {
            int end = Math.Min(consumed + limit, total);
            for (int index = consumed; index < end; index++)
            {
                TextSuggestionRow hit = rows[index];
                int after = index + 1;
                var continuation = new TextSuggestionCursor(source.EmbeddingId!.Value, revision, source.Fingerprint!, ranking,
                    batch + (after / LexicalRanking.BatchSize), after % LexicalRanking.BatchSize, source.CorpusVersion!.Value);
                string encoded = continuation.Encode();
                suggestions.Add(new VisualSuggestion(hit.ListingId!.Value, hit.ListingRevision!.Value, hit.PhotoId!.Value,
                    hit.PhotoRevision!.Value, hit.VisualSimilarity!.Value, encoded, hit.MatchScore));
                next = after < total || source.MoreText ? encoded : null;
            }
        }

        return Result<VisualSuggestionsResponse>.Success(new VisualSuggestionsResponse(status, listingId,
            source.SourceRevision, source.CurrentPhotoId, source.CurrentPhotoRevision, suggestions, next));
    }

    private static string ReadSql(string resourceName)
    {
        using Stream stream = typeof(TextSuggestionSearch).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded SQL resource '{resourceName}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private Guid RankingStamp()
    {
        string key = FormattableString.Invariant($"{LexicalRanking.Version}/{options.TextSimilarityWeight:R}/{options.FoundBeforeLostToleranceDays}");
        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
    }
}
