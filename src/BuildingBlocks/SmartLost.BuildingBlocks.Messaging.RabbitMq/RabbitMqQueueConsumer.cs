using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace SmartLost.BuildingBlocks.Messaging.RabbitMq;

/// <summary>
/// Polls one durable queue with manual acknowledgement. Each delivery is handled in a fresh scope and acknowledged
/// only after the handler returns, so a crash or failure before then leads to redelivery.
/// </summary>
public sealed class RabbitMqQueueConsumer<THandler>(
    IConnectionFactory factory,
    IOptions<RabbitMqOptions> settings,
    IOptionsMonitor<RabbitMqQueueConsumerOptions> consumers,
    IServiceScopeFactory scopes,
    ILogger<RabbitMqQueueConsumer<THandler>> logger) : BackgroundService
    where THandler : IRabbitMqMessageHandler
{
    private static readonly Action<ILogger, string, Exception?> _retry = LoggerMessage.Define<string>(LogLevel.Warning,
        new EventId(1140, "QueueConsumerRetry"), "Consumer for queue {Queue} will reconnect; unacknowledged messages are redelivered.");
    private static readonly Action<ILogger, string, Exception?> _rejected = LoggerMessage.Define<string>(LogLevel.Warning,
        new EventId(1141, "QueueMessageRejected"), "Rejected an unprocessable message from queue {Queue} without requeue.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        RabbitMqQueueConsumerOptions options = consumers.Get(RabbitMqQueueConsumerOptions.NameFor<THandler>());
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using IConnection connection = await factory.CreateConnectionAsync(stoppingToken);
                await using IChannel channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitMqTopology.DeclareAsync(channel, settings.Value, stoppingToken);
                while (!stoppingToken.IsCancellationRequested)
                {
                    BasicGetResult? message = await channel.BasicGetAsync(options.Queue, autoAck: false, stoppingToken);
                    if (message is null)
                    {
                        await Task.Delay(options.IdleDelay, stoppingToken);
                        continue;
                    }

                    bool handled;
                    await using (AsyncServiceScope scope = scopes.CreateAsyncScope())
                    {
                        handled = await scope.ServiceProvider.GetRequiredService<THandler>().HandleAsync(message.Body, stoppingToken);
                    }

                    if (handled)
                    {
                        await channel.BasicAckAsync(message.DeliveryTag, false, stoppingToken);
                    }
                    else
                    {
                        _rejected(logger, options.Queue, null);
                        await channel.BasicRejectAsync(message.DeliveryTag, false, stoppingToken);
                    }
                }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                _retry(logger, options.Queue, error);
                await Task.Delay(options.RetryDelay, stoppingToken);
            }
        }
    }
}
