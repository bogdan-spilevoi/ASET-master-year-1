using System.Globalization;
using SmartLost.MatchingService.Application.Services;

namespace SmartLost.MatchingService.Application.Contracts;

// An offset within a single final-ranked text batch is valid while the eligible pool is unchanged.
public sealed record TextSuggestionCursor(Guid EmbeddingId, int Revision, string Fingerprint, Guid RankingStamp, int Batch, int Consumed, long CorpusVersion)
{
    public string Encode()
    {
        return FormattableString.Invariant($"tfidf1:{EmbeddingId:N}:{Revision}:{Fingerprint}:{RankingStamp:N}:{Batch}:{Consumed}:{CorpusVersion}");
    }

    public static bool IsRetired(string value)
    {
        return value.Length <= VisualSearchCursor.MaximumLength && value.StartsWith("text1:", StringComparison.Ordinal);
    }

    public static bool TryDecode(string value, out TextSuggestionCursor? cursor)
    {
        cursor = null;
        if (value.Length > VisualSearchCursor.MaximumLength ||
            value.Split(':') is not ["tfidf1", var image, var revision, var fingerprint, var stamp, var batch, var consumed, var corpus] ||
            !Guid.TryParseExact(image, "N", out Guid imageId) || imageId == Guid.Empty ||
            !int.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out int r) || r <= 0 ||
            fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigitLower) ||
            !Guid.TryParseExact(stamp, "N", out Guid id) ||
            !int.TryParse(batch, NumberStyles.None, CultureInfo.InvariantCulture, out int b) || b > (int.MaxValue / LexicalRanking.BatchSize) - 1 ||
            !int.TryParse(consumed, NumberStyles.None, CultureInfo.InvariantCulture, out int offset) || offset >= LexicalRanking.BatchSize ||
            !long.TryParse(corpus, NumberStyles.None, CultureInfo.InvariantCulture, out long version))
        {
            return false;
        }

        cursor = new TextSuggestionCursor(imageId, r, fingerprint, id, b, offset, version);
        return true;
    }
}
