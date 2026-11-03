using Adapter;
using CloudEventData;
using Domain.Services;
using Evento;
using Evento.Repository.Grpc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text;
using System.Text.Json;

namespace Host;

/// <summary>
/// The fleet's host: consumes the fleet's queue, one command at a time, each executed in its aggregate's handler. It keeps no
/// clock and no view: when to rent, release or reconcile is a command of the market's process manager (Windlet.ProcessManagers).
/// </summary>
public class Application : IHostedService
{
    private readonly Settings _settings;
    private readonly IConnectionFactory _connectionFactory;
    private IConnection? _connection;
    private AsyncEventingBasicConsumer? _consumer;
    private IChannel? _channel;
    private Worker? _worker;
    private readonly object _gate = new();
    /// <summary>Set on a HostFault: no prefetched message is handled after it, so none overtakes the one left queued.</summary>
    private volatile bool _faulted;
    private readonly ILogger<Application> _logger;
    private readonly ILoggerFactory _loggers;
    /// <summary>The command catalogue shipped beside the binaries: every payload is validated against it before it is mapped.</summary>
    private readonly SchemaCatalogue _schemas = SchemaCatalogue.FromDirectory();
    private CancellationTokenSource? _connectionCts;
    /// <summary>Stops the host on a HostFault: the message stays queued for the restarted host.</summary>
    private readonly IHostApplicationLifetime? _lifetime;

    public Application(IConnectionFactory connectionFactory, Settings settings, ILogger<Application> logger, ILoggerFactory loggers, IHostApplicationLifetime? lifetime = null)
    {
        _loggers = loggers;
        _lifetime = lifetime;
        _settings = settings;
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    private static string BuildSafeLog(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= 8
            ? new string('*', value.Length)
            : string.Concat(value.AsSpan(0, 4), new string('*', value.Length - 8), value.AsSpan(value.Length - 4));
    }

    /// <summary>The providers this host has credentials for: a rent of any other is refused.</summary>
    private Dictionary<string, IProvisioner> Provisioners()
    {
        var provisioners = new Dictionary<string, IProvisioner>();
        var verda = new VerdaOptions(_settings.VerdaBaseUrl, _settings.VerdaClientId, _settings.VerdaClientSecret,
            _settings.VerdaImages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), _settings.VerdaSshKeyId, _settings.MachineNamePrefix);
        if (verda.IsComplete)
            provisioners[VerdaProvisioner.ProviderName] = new VerdaProvisioner(new HttpClient { Timeout = TimeSpan.FromSeconds(60) }, verda, _loggers.CreateLogger<VerdaProvisioner>());
        _logger.LogInformation("Providers on this host: {Providers}", provisioners.Count == 0 ? "none" : string.Join(", ", provisioners.Keys));
        return provisioners;
    }

    public async Task StartAsync(CancellationToken token)
    {
        _connectionCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (string.IsNullOrWhiteSpace(_settings.QueueName))
        {
            _logger.LogCritical("Settings.QueueName is not set. The application cannot start without a valid queue name.");
            throw new InvalidOperationException("Settings.QueueName is not set. Please check your configuration.");
        }

        var client = SharedKurrentDbClient.BuildClient(_settings);
        var repository = new StoreFaults(new EventStoreDomainRepository(_settings.EventCategory, client));
        _worker = new Worker(repository, new WorkerOptions { MachineNamePrefix = _settings.MachineNamePrefix, Provisioners = Provisioners() }, _logger, _schemas);

        try
        {
            while (!_connectionCts.Token.IsCancellationRequested)
            {
                try
                {
                    _connection = await _connectionFactory.CreateConnectionAsync(token);
                    _channel = await _connection.CreateChannelAsync(cancellationToken: token);
                    _logger.LogInformation("Connected to RabbitMQ Host: '{Host}'", BuildSafeLog(_settings.BUS_LINK));
                    _logger.LogInformation("Listening to '{Queue}' queue", _settings.QueueName);
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError("RabbitMQ connection failed: {Message}. Will retry in 5 seconds.", ex.GetBaseException().Message);
                    await Task.Delay(TimeSpan.FromSeconds(5), _connectionCts.Token);
                }
            }
            if (_connectionCts.Token.IsCancellationRequested) return;
            if (_channel is null) return; // never: the loop leaves only cancelled or connected

            // The dead-letter exchange and queue are declared here too, as every sender declares them: a message the fleet
            // rejects is kept, whoever declared the queue first.
            var dlx = $"dlx-{_settings.QueueName}";
            await _channel.ExchangeDeclareAsync(dlx, ExchangeType.Direct, durable: true, cancellationToken: token);
            await _channel.QueueDeclareAsync($"{_settings.QueueName}-dlq", true, false, false, cancellationToken: token);
            await _channel.QueueBindAsync($"{_settings.QueueName}-dlq", dlx, _settings.QueueName, cancellationToken: token);
            var args = new Dictionary<string, object?>
            {
                { "x-dead-letter-exchange", dlx },
                { "x-dead-letter-routing-key", _settings.QueueName }
            };
            _logger.LogInformation("Declaring queue '{Queue}' with args: {Args}", _settings.QueueName, string.Join(", ", args.Select(kv => $"{kv.Key}={kv.Value}")));
            await _channel.QueueDeclareAsync(_settings.QueueName, true, false, false, args, cancellationToken: token);

            try
            {
                await _channel.BasicQosAsync(0, 10, false, token);
                _logger.LogInformation("Set channel prefetch count to 10");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to set prefetch count");
            }

            _consumer = new AsyncEventingBasicConsumer(_channel);
            _consumer.ReceivedAsync += async (model, ea) =>
            {
                _logger.LogInformation("Received message with delivery tag: {DeliveryTag} from queue: {Queue}", ea.DeliveryTag, _settings.QueueName);
                var message = default(CloudEventRequest);
                using var logScope = new CommandLogScope(_logger);
                try
                {
                    var body = ea.Body.ToArray();
                    message = JsonSerializer.Deserialize<CloudEventRequest>(Encoding.UTF8.GetString(body))
                        ?? throw new ArgumentException("The message is not a CloudEvent.");
                    logScope.Open(message);
                    // After a HostFault the host is stopping: a prefetched message stays unacknowledged and goes back to the queue
                    // in its place, behind the one that faulted (a release never handled before the rent it releases).
                    if (!Guarded(() => _worker.Process(message))) return;
                    _logger.LogInformation("Processed message from '{Queue}' queue: {Id}", _settings.QueueName, message.Id);

                    // Acknowledge only if processing succeeds
                    await _channel.BasicAckAsync(ea.DeliveryTag, false, token);
                }
                catch (Exception ex) when (HostFault.Is(ex))
                {
                    // The host cannot run its own code (HostFault): the message is innocent. Leave it unacknowledged and
                    // stop — the broker re-queues it when the connection closes and the restarted host handles it.
                    // Dead-lettered, it would be lost: a dead-lettered message is never replayed.
                    _logger.LogError(ex.GetBaseException(), "Host fault while processing a message — stopping the host; the message stays queued");
                    _faulted = true;
                    Environment.ExitCode = 1;
                    _lifetime?.StopApplication();
                }
                catch (Exception ex)
                {
                    await _channel.BasicRejectAsync(ea.DeliveryTag, false, token);
                    _logger.LogError(ex.GetBaseException(), "Failed to process message from '{Queue}' queue: {Id}", _settings.QueueName, message?.Id);
                }
            };

            try
            {
                var consumerTag = await _channel.BasicConsumeAsync(_settings.QueueName, false, _consumer, cancellationToken: token);
                _logger.LogInformation("Consumer registered with tag: {ConsumerTag} on queue: {Queue}", consumerTag, _settings.QueueName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to register consumer on queue: {Queue}", _settings.QueueName);
                throw;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception during RabbitMQ consumer setup.");
            throw;
        }
    }

    /// <summary>
    /// Runs one command under the gate, unless a HostFault came first; a HostFault is marked before the gate is released, so no
    /// later message is handled after it.
    /// </summary>
    private bool Guarded(Action work)
    {
        lock (_gate)
        {
            if (_faulted) return false;
            try
            {
                work();
                return true;
            }
            catch (Exception ex) when (HostFault.Is(ex))
            {
                _faulted = true;
                throw;
            }
        }
    }

    public async Task StopAsync(CancellationToken token)
    {
        if (_connectionCts != null)
        {
            await _connectionCts.CancelAsync();
            _connectionCts.Dispose();
        }
        if (_connection != null)
        {
            await _connection.CloseAsync(token);
        }
        if (_channel != null)
        {
            _channel.Dispose();
            _channel = null;
        }
    }
}
