namespace SmartLost.BuildingBlocks.Messaging.RabbitMq;

/// <summary>Named per handler type; the queue must also appear in <see cref="RabbitMqOptions.Bindings"/>.</summary>
public sealed class RabbitMqQueueConsumerOptions
{
    public string Queue { get; set; } = string.Empty;

    public TimeSpan IdleDelay { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The named-options key for the consumer of one handler type.</summary>
    public static string NameFor<THandler>()
    {
        return typeof(THandler).FullName!;
    }

    public bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(Queue) && IdleDelay > TimeSpan.Zero && IdleDelay <= TimeSpan.FromMinutes(1) &&
            RetryDelay > TimeSpan.Zero && RetryDelay <= TimeSpan.FromMinutes(5);
    }
}
