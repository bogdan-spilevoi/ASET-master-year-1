using System.Globalization;
using SmartLost.MatchingService.Application.Services;

namespace SmartLost.MatchingService.Application.Contracts;

public sealed record VisualSearchCursor(Guid SourceEmbeddingId, int SourceRevision, double Distance, Guid CandidateId,
    double LabelMaximumBonus = 0)
{
    public const int MaximumLength = 140;

    public string Encode()
    {
        // Version 1 continues to use the exact visual-only key. Version 2 also binds the label rule and bonus.
        return LabelMaximumBonus == 0
            ? FormattableString.Invariant($"1:{SourceEmbeddingId:N}:{SourceRevision}:{Distance:R}:{CandidateId:N}")
            : FormattableString.Invariant($"2:{SourceEmbeddingId:N}:{SourceRevision}:{Distance:R}:{CandidateId:N}:{LabelMaximumBonus:R}");
    }

    public static bool TryDecode(string value, out VisualSearchCursor? cursor)
    {
        cursor = null;
        if (value.Length > MaximumLength)
        {
            return false;
        }

        string[] fields = value.Split(':');
        double bonus = 0;
        if (fields is ["2", _, _, _, _, var maximum])
        {
            if (!double.TryParse(maximum, NumberStyles.Float, CultureInfo.InvariantCulture, out bonus) ||
                !double.IsFinite(bonus) || bonus is <= 0 or > MatchingOptions.VisualLabelBonusLimit)
            {
                return false;
            }
        }
        else if (fields is not ["1", _, _, _, _])
        {
            return false;
        }

        if (!Guid.TryParseExact(fields[1], "N", out Guid sourceId) || sourceId == Guid.Empty ||
            !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int revision) || revision <= 0 ||
            !double.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double distance) ||
            !double.IsFinite(distance) || distance < -bonus || distance > 2 ||
            !Guid.TryParseExact(fields[4], "N", out Guid candidateId) || candidateId == Guid.Empty)
        {
            return false;
        }

        cursor = new VisualSearchCursor(sourceId, revision, distance, candidateId, bonus);
        return true;
    }
}
