using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using RabbitMQ.Client;
using SmartLost.BuildingBlocks.Messaging.RabbitMq;
using Xunit;

namespace SmartLost.BuildingBlocks.UnitTests;

public sealed class RabbitMqQueueConsumerTests
{
    private const string Queue = "test.queue";

    [Fact]
    public async Task AcknowledgesHandledMessagesAndRejectsUnprocessableOnesWithoutRequeue()
    {
        Broker broker = new();
        Handler handler = new(body => body.Span[0] == (byte)'y' ? Task.FromResult(true) : Task.FromResult(false));
        broker.Channel.BasicGetAsync(Queue, false, Arg.Any<CancellationToken>()).Returns(
            Message(1, "y"), Message(2, "n"), Task.FromResult<BasicGetResult?>(null));
        await RunUntilAsync(broker, handler, () => handler.Calls == 2 && broker.Channel.ReceivedCalls()
            .Any(call => call.GetMethodInfo().Name == nameof(IChannel.BasicRejectAsync)));

        await broker.Channel.Received(1).BasicAckAsync(1, false, Arg.Any<CancellationToken>());
        await broker.Channel.Received(1).BasicRejectAsync(2, false, Arg.Any<CancellationToken>());
        await broker.Channel.DidNotReceive().BasicAckAsync(2, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await broker.Channel.Received().QueueDeclareAsync(Queue, true, false, false, null, false, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandlerFailureLeavesTheMessageUnacknowledgedAndReconnects()
    {
        Broker broker = new();
        int attempts = 0;
        Handler handler = new(_ => ++attempts == 1 ? throw new InvalidOperationException("Database unavailable.") : Task.FromResult(true));
        broker.Channel.BasicGetAsync(Queue, false, Arg.Any<CancellationToken>()).Returns(
            Message(7, "y"), Message(8, "y"), Task.FromResult<BasicGetResult?>(null));
        await RunUntilAsync(broker, handler, () => handler.Calls == 2);

        await broker.Channel.DidNotReceive().BasicAckAsync(7, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await broker.Channel.DidNotReceive().BasicRejectAsync(7, Arg.Any<bool>(), Arg.Any<CancellationToken>());
        await broker.Channel.Received(1).BasicAckAsync(8, false, Arg.Any<CancellationToken>());
        await broker.Factory.Received(2).CreateConnectionAsync(Arg.Any<CancellationToken>());
        await broker.Channel.Received(2).DisposeAsync();
    }

    [Fact]
    public void RegistrationNamesOptionsPerHandlerAndValidatesThem()
    {
        ServiceCollection services = new();
        services.AddRabbitMqQueueConsumer<Handler>(Queue, settings => settings.IdleDelay = TimeSpan.FromSeconds(1));
        using ServiceProvider provider = services.BuildServiceProvider();
        RabbitMqQueueConsumerOptions options = provider.GetRequiredService<IOptionsMonitor<RabbitMqQueueConsumerOptions>>()
            .Get(RabbitMqQueueConsumerOptions.NameFor<Handler>());
        Assert.Equal((Queue, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)), (options.Queue, options.IdleDelay, options.RetryDelay));
        Assert.Equal(typeof(Handler).FullName, RabbitMqQueueConsumerOptions.NameFor<Handler>());
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IHostedService) &&
            descriptor.ImplementationType == typeof(RabbitMqQueueConsumer<Handler>));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(Handler) && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.False(new RabbitMqQueueConsumerOptions().IsValid());
        Assert.False(new RabbitMqQueueConsumerOptions { Queue = Queue, IdleDelay = TimeSpan.Zero }.IsValid());
        Assert.False(new RabbitMqQueueConsumerOptions { Queue = Queue, RetryDelay = TimeSpan.FromMinutes(6) }.IsValid());
        Assert.Throws<ArgumentException>(() => services.AddRabbitMqQueueConsumer<Handler>(" "));

        ServiceCollection invalid = new();
        invalid.AddRabbitMqQueueConsumer<Handler>(Queue, settings => settings.IdleDelay = TimeSpan.Zero);
        using ServiceProvider invalidProvider = invalid.BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() => invalidProvider.GetRequiredService<IOptionsMonitor<RabbitMqQueueConsumerOptions>>()
            .Get(RabbitMqQueueConsumerOptions.NameFor<Handler>()));
    }

    private static async Task RunUntilAsync(Broker broker, Handler handler, Func<bool> done)
    {
        ServiceCollection services = new();
        services.AddSingleton(handler);
        await using ServiceProvider provider = services.BuildServiceProvider();
        IOptionsMonitor<RabbitMqQueueConsumerOptions> options = Substitute.For<IOptionsMonitor<RabbitMqQueueConsumerOptions>>();
        options.Get(RabbitMqQueueConsumerOptions.NameFor<Handler>()).Returns(new RabbitMqQueueConsumerOptions
        {
            Queue = Queue,
            IdleDelay = TimeSpan.FromMilliseconds(10),
            RetryDelay = TimeSpan.FromMilliseconds(10)
        });
        using RabbitMqQueueConsumer<Handler> consumer = new(broker.Factory, Options.Create(new RabbitMqOptions
        {
            Exchange = "test.events",
            Bindings = new Dictionary<string, string[]> { [Queue] = ["test.#"] }
        }), options, provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<RabbitMqQueueConsumer<Handler>>.Instance);
        await consumer.StartAsync(CancellationToken.None);
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await consumer.StopAsync(CancellationToken.None);
        Assert.True(done());
    }

    private static Task<BasicGetResult?> Message(ulong tag, string body)
    {
        return Task.FromResult<BasicGetResult?>(new BasicGetResult(tag, false, "test.events", "test.key", 0, new BasicProperties(),
            System.Text.Encoding.UTF8.GetBytes(body)));
    }

    private sealed class Broker
    {
        public Broker()
        {
            Factory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(Connection));
            Connection.CreateChannelAsync(Arg.Any<CreateChannelOptions>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(Channel));
        }

        public IConnectionFactory Factory { get; } = Substitute.For<IConnectionFactory>();

        public IConnection Connection { get; } = Substitute.For<IConnection>();

        public IChannel Channel { get; } = Substitute.For<IChannel>();
    }

    private sealed class Handler(Func<ReadOnlyMemory<byte>, Task<bool>> handle) : IRabbitMqMessageHandler
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<bool> HandleAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return handle(body);
        }
    }
}
