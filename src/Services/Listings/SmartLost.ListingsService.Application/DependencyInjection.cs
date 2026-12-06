using MediatR;
using Microsoft.Extensions.DependencyInjection;
using SmartLost.BuildingBlocks.Application;
using SmartLost.BuildingBlocks.Core.Results;
using SmartLost.ListingsService.Application.Commands.PublishDraft;
using SmartLost.ListingsService.Application.Monitoring;

namespace SmartLost.ListingsService.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddListingsApplication(this IServiceCollection services)
    {
        services.AddSingleton<PublicationMonitor>();
        services.AddScoped<PublicationObservation>();
        services.AddScoped<IPipelineBehavior<PublishDraftCommand, Result>, PublicationMonitoringBehavior>();
        return services.AddBuildingBlocksApplication(typeof(DependencyInjection).Assembly,
            useTransactions: true, useAuthorization: true, useProfiling: true, useCaching: true);
    }
}
