using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartLost.BuildingBlocks.Application.RateLimiting;
using SmartLost.BuildingBlocks.Infrastructure.Caching;

namespace SmartLost.BuildingBlocks.Infrastructure.RateLimiting;

public static class RateLimitingRegistration
{
    public static IServiceCollection AddBuildingBlocksRateLimiting(this IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        string? redis = configuration.GetConnectionString(RedisQueryCacheStore.ConnectionStringName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITokenBucketStore>(provider => string.IsNullOrWhiteSpace(redis)
            ? new LocalTokenBucketStore(provider.GetRequiredService<TimeProvider>())
            : new RedisTokenBucketStore(redis, provider.GetRequiredService<ILogger<RedisTokenBucketStore>>()));
        services.TryAddSingleton<IRateLimiter>(provider =>
        {
            string environment = provider.GetService<IHostEnvironment>()?.EnvironmentName ?? Environments.Production;
            string scope = $"smartlost:rate-limit:v1:{Uri.EscapeDataString(serviceName)}:{Uri.EscapeDataString(environment)}";
            return new NamedRateLimiter(provider.GetRequiredService<ITokenBucketStore>(),
                provider.GetRequiredService<IOptionsMonitor<TokenBucketPolicy>>(),
                provider.GetServices<RegisteredRateLimitPolicy>(), scope);
        });
        return services;
    }

    public static IServiceCollection AddTokenBucketPolicy(this IServiceCollection services, IConfiguration configuration, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        services.AddSingleton(new RegisteredRateLimitPolicy(name));
        IConfigurationSection section = configuration.GetSection("RateLimiting:Policies").GetSection(name);
        services.AddOptions<TokenBucketPolicy>(name).Configure(policy =>
        {
            if (section[nameof(policy.Capacity)] is string capacity)
            {
                policy.Capacity = int.TryParse(capacity, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
            }

            if (section[nameof(policy.RefillInterval)] is string interval)
            {
                policy.RefillInterval = TimeSpan.TryParse(interval, CultureInfo.InvariantCulture, out TimeSpan value) ? value : TimeSpan.Zero;
            }
        })
            .Validate(policy => policy.IsValid(), $"Invalid rate limit policy '{name}'. Use a positive capacity and a whole-millisecond refill interval with a full refill within 30 days.")
            .ValidateOnStart();
        return services;
    }
}
