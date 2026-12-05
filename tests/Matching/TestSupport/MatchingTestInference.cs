using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SmartLost.MatchingService.Application;
using SmartLost.MatchingService.Application.Interfaces;

namespace SmartLost.MatchingService.Tests.Support;

internal static class MatchingTestInference
{
    public static void AddSimulatedInference(this IServiceCollection services, TimeSpan? slowDelay = null)
    {
        var options = new MockAdapterOptions();
        if (slowDelay.HasValue)
        {
            options.SlowDelay = slowDelay.Value;
        }

        services.AddSingleton(Options.Create(options));
        services.AddSingleton<MockPhotoCatalog>();
        services.Replace(ServiceDescriptor.Singleton<IListingPhotoReader, MockListingPhotoReader>());
        services.Replace(ServiceDescriptor.Singleton<IImageEmbeddingGenerator, MockImageEmbeddingGenerator>());
        services.Replace(ServiceDescriptor.Singleton<IPhotoAnalyzer, MockPhotoAnalyzer>());
        services.Replace(ServiceDescriptor.Singleton<IPhotoLocalizer, UnavailablePhotoLocalizer>());
        services.AddMatchingAiProfiling();
    }
}
