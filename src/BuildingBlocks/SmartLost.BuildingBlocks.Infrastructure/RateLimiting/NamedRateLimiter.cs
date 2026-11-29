using Microsoft.Extensions.Options;
using SmartLost.BuildingBlocks.Application.RateLimiting;

namespace SmartLost.BuildingBlocks.Infrastructure.RateLimiting;

internal sealed class NamedRateLimiter(ITokenBucketStore store, IOptionsMonitor<TokenBucketPolicy> policies,
    IEnumerable<RegisteredRateLimitPolicy> registered, string scope) : IRateLimiter
{
    private readonly HashSet<string> _names = registered.Select(policy => policy.Name).ToHashSet(StringComparer.Ordinal);

    public ValueTask<RateLimitDecision> AcquireAsync(string policy, Guid subject, CancellationToken cancellationToken)
    {
        if (!_names.Contains(policy))
        {
            throw new InvalidOperationException($"Rate limit policy '{policy}' is not registered.");
        }

        if (subject == Guid.Empty)
        {
            throw new ArgumentException("A stable subject ID is required.", nameof(subject));
        }

        TokenBucketPolicy settings = policies.Get(policy);
        string key = FormattableString.Invariant($"{scope}:{Uri.EscapeDataString(policy)}:{subject:N}");
        return store.AcquireAsync(key, settings, cancellationToken);
    }
}
