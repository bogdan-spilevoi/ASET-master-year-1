using SmartLost.MatchingService.Application.Profiling;
using SmartLost.MatchingService.Domain.Suggestions;
using SmartLost.MatchingService.Domain.ValueObjects;

namespace SmartLost.MatchingService.Application.Services;

public sealed record MatchingOptions
{
    /// <summary>Embedding representation produced by AIModels/DINOv3-ViTL16-ONNX.</summary>
    public static readonly EmbeddingVersion Dinov3Version = new(
        "onnx-community/dinov3-vitl16-pretrain-lvd1689m-ONNX", "rgb-rescale-bilinear-antialias-f32-v2");

    // Older demo databases label synthetic vectors with Dinov3Version. Keep HTTP evidence in a distinct namespace.
    public static EmbeddingVersion FromRuntime(string model, string preprocessing)
    {
        return new EmbeddingVersion("onnx:" + model, preprocessing);
    }

    public EmbeddingVersion EmbeddingVersion { get; init; } = Dinov3Version;

    public int FoundBeforeLostToleranceDays { get; init; } = CandidatePolicy.DefaultFoundBeforeLostToleranceDays;

    public const double VisualLabelBonusLimit = 0.05;
    public const double VisualCategoryBonus = 0.005;

    public double VisualLabelMaximumBonus
    {
        get; init;
    }

    public bool UseTextFirstSuggestions
    {
        get; init;
    }

    public double TextSimilarityWeight
    {
        get; init;
    } = 0.35d;

    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(5);

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

    public int MaximumAttempts { get; init; } = 5;

    public void Validate(MatchingProfilingOptions profiling)
    {
        ArgumentNullException.ThrowIfNull(profiling);
        if (!double.IsFinite(VisualLabelMaximumBonus) || VisualLabelMaximumBonus is < 0 or > VisualLabelBonusLimit)
        {
            throw new InvalidOperationException("Matching:VisualLabelMaximumBonus must be between 0 and 0.05.");
        }

        if (!double.IsFinite(TextSimilarityWeight) || TextSimilarityWeight is < 0 or > 1)
        {
            throw new InvalidOperationException("Matching:TextSimilarityWeight must be between 0 and 1.");
        }

        if (EmbeddingVersion is null || FoundBeforeLostToleranceDays < 0 || RetryDelay <= TimeSpan.Zero || MaximumAttempts < 1 ||
            LeaseDuration <= profiling.AiCallTimeout)
        {
            throw new InvalidOperationException(
                "Matching options require an embedding version, a nonnegative date tolerance, a positive retry delay and attempts, " +
                "and a lease longer than the AI call timeout.");
        }
    }
}
