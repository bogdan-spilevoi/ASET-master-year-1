using System.Globalization;
using SmartLost.MatchingService.Application.Services;

namespace SmartLost.MatchingService.Application.Contracts;

public sealed record VisualSearchCursor(Guid SourceEmbeddingId, int SourceRevision, double Distance, Guid CandidateId,
    double LabelMaximumBonus = 0, Guid? CategoryStamp = null, int RankingVersion = VisualSearchCursor.CurrentRankingVersion)
{
    public const int MaximumLength = 180;
    public const int CurrentRankingVersion = 4;

    public string Encode()
    {
        if (CategoryStamp is Guid stamp)
        {
            return FormattableString.Invariant($"{RankingVersion}:{SourceEmbeddingId:N}:{SourceRevision}:{Distance:R}:{CandidateId:N}:{LabelMaximumBonus:R}:{stamp:N}");
        }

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
        Guid? categoryStamp = null;
        if (fields is ["3" or "4", _, _, _, _, _, var category])
        {
            if (!Guid.TryParseExact(category, "N", out Guid stamp) || stamp == Guid.Empty)
            {
                return false;
            }
            categoryStamp = stamp;
        }

        if (categoryStamp.HasValue || fields is ["2", _, _, _, _, _])
        {
            if (!double.TryParse(fields[5], NumberStyles.Float, CultureInfo.InvariantCulture, out bonus) ||
                !double.IsFinite(bonus) || bonus is < 0 or > MatchingOptions.VisualLabelBonusLimit ||
                (bonus == 0 && categoryStamp is null))
            {
                return false;
            }
        }
        else if (fields is not ["1", _, _, _, _])
        {
            return false;
        }

        int rankingVersion = fields[0][0] - '0';
        double categoryBonus = rankingVersion == CurrentRankingVersion ? MatchingOptions.VisualCategoryBonus : 0;
        if (!Guid.TryParseExact(fields[1], "N", out Guid sourceId) || sourceId == Guid.Empty ||
            !int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out int revision) || revision <= 0 ||
            !double.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double distance) ||
            !double.IsFinite(distance) || distance < -categoryBonus - bonus || distance > 2 ||
            !Guid.TryParseExact(fields[4], "N", out Guid candidateId) || candidateId == Guid.Empty)
        {
            return false;
        }

        cursor = new VisualSearchCursor(sourceId, revision, distance, candidateId, bonus, categoryStamp, rankingVersion);
        return true;
    }
}
