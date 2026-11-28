using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using SmartLost.BuildingBlocks.Application.Outbox;

namespace SmartLost.BuildingBlocks.Messaging.RabbitMq;

public static class RabbitMqServiceCollectionExtensions
{
    public static IServiceCollection AddRabbitMqOutboxPublisher(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddRabbitMqTransport(configuration);
        services.AddSingleton<IOutboxMessagePublisher, RabbitMqOutboxPublisher>();
        return services;
    }

    /// <summary>Adds a polling consumer for one queue; call <see cref="AddRabbitMqTransport"/> once as well.</summary>
    public static IServiceCollection AddRabbitMqQueueConsumer<THandler>(this IServiceCollection services, string queue,
        Action<RabbitMqQueueConsumerOptions>? configure = null)
        where THandler : class, IRabbitMqMessageHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        services.AddOptions<RabbitMqQueueConsumerOptions>(RabbitMqQueueConsumerOptions.NameFor<THandler>())
            .Configure(settings =>
            {
                settings.Queue = queue;
                configure?.Invoke(settings);
            })
            .Validate(settings => settings.IsValid(), "The RabbitMQ queue consumer needs a queue and positive delays.")
            .ValidateOnStart();
        services.TryAddScoped<THandler>();
        services.AddHostedService<RabbitMqQueueConsumer<THandler>>();
        return services;
    }

    public static IServiceCollection AddRabbitMqTransport(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<RabbitMqOptions>().Bind(configuration.GetSection("RabbitMq"))
            .Validate(settings => settings.IsValid(), "RabbitMq connection, credentials, exchange or bindings are invalid.")
            .ValidateOnStart();
        services.TryAddSingleton<IConnectionFactory>(provider =>
        {
            RabbitMqOptions settings = provider.GetRequiredService<IOptions<RabbitMqOptions>>().Value;
            return new ConnectionFactory
            {
                HostName = settings.HostName,
                Port = settings.Port,
                VirtualHost = settings.VirtualHost,
                UserName = settings.UserName,
                Password = settings.Password,
                ClientProvidedName = settings.ConnectionName,
                RequestedConnectionTimeout = settings.ConnectionTimeout,
                AutomaticRecoveryEnabled = false,
                TopologyRecoveryEnabled = false,
                Ssl = new SslOption { Enabled = settings.UseTls, ServerName = settings.HostName }
            };
        });
        return services;
    }
}
