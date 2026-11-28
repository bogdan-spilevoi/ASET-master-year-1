namespace SmartLost.BuildingBlocks.Messaging.RabbitMq;

/// <summary>Processes one delivered message in its own dependency-injection scope.</summary>
public interface IRabbitMqMessageHandler
{
    /// <summary>
    /// Returns true after the handler's own changes are committed, so the consumer acknowledges the delivery;
    /// returns false for a message that can never succeed, which is rejected without requeue. An exception leaves the
    /// delivery unacknowledged, so the broker redelivers it after the consumer reconnects.
    /// </summary>
    Task<bool> HandleAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken);
}
