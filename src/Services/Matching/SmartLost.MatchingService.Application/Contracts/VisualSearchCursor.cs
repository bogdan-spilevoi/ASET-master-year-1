using System.Globalization;

namespace SmartLost.MatchingService.Application.Contracts;

public sealed record VisualSearchCursor(Guid SourceEmbeddingId, int SourceRevision, double Distance, Guid CandidateId)
{
    public const int MaximumLength = 110;

    // Keep the database distance, not the similarity returned to clients, as the continuation key.
    public string Encode()
    {
        return FormattableString.Invariant($"1:{SourceEmbeddingId:N}:{SourceRevision}:{Distance:R}:{CandidateId:N}");
    }

    public static bool TryDecode(string value, out VisualSearchCursor? cursor)
    {
        cursor = null;
        if (value.Length > MaximumLength ||
            value.Split(':') is not ["1", var source, var revision, var distance, var candidate] ||
            !Guid.TryParseExact(source, "N", out Guid sourceId) || sourceId == Guid.Empty ||
            !int.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out int sourceRevision) || sourceRevision <= 0 ||
            !double.TryParse(distance, NumberStyles.Float, CultureInfo.InvariantCulture, out double cosineDistance) ||
            !double.IsFinite(cosineDistance) || cosineDistance is < 0 or > 2 ||
            !Guid.TryParseExact(candidate, "N", out Guid candidateId) || candidateId == Guid.Empty)
        {
            return false;
        }

        cursor = new VisualSearchCursor(sourceId, sourceRevision, cosineDistance, candidateId);
        return true;
    }
}
