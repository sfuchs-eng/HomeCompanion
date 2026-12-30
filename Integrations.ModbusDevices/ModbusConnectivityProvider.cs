using System.Threading.Channels;
using HomeCompanion.Abstractions;
using HomeCompanion.Events;
using HomeCompanion.Values;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Hosted connectivity provider for one named Modbus route.</summary>
[ManualConnectivityProviderRegistration]
public sealed class ModbusConnectivityProvider : ConnectivityProviderBase<ModbusEndpointAddress, ModbusBusEndpointMapping>
{
    private readonly string _routeName;
    private readonly ModbusRouteOptions _options;
    private readonly IModbusConnection _connection;
    private readonly IEventPublisher _publisher;
    private readonly IEventSubscriber _subscriber;
    private readonly IReadOnlyList<IValuesContainer> _containers;
    private readonly IHomeCompanionLifeCycleSynchronization _lifeCycleSynchronization;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ModbusConnectivityProvider> _logger;
    private readonly Channel<ModbusQueuedWrite> _writeQueue;
    private readonly Dictionary<ModbusEndpointAddress, (IValue Value, ModbusBusEndpointMapping Mapping)> _endpointMap = [];
    private readonly Dictionary<ModbusEndpointAddress, DateTimeOffset> _lastSuccess = [];
    private CancellationTokenSource? _workerCancellation;
    private Task? _pollingTask;
    private Task? _writeTask;
    private bool _isConnected;
    private bool _initializationFinished;

    /// <summary>Initializes a route provider.</summary>
    public ModbusConnectivityProvider(
        string routeName,
        ModbusRouteOptions options,
        IModbusConnection connection,
        IEventPublisher publisher,
        IEventSubscriber subscriber,
        IReadOnlyList<IValuesContainer> containers,
        IHomeCompanionLifeCycleSynchronization lifeCycleSynchronization,
        TimeProvider timeProvider,
        ILogger<ModbusConnectivityProvider> logger)
    {
        _routeName = routeName;
        _options = options;
        _connection = connection;
        _publisher = publisher;
        _subscriber = subscriber;
        _containers = containers;
        _lifeCycleSynchronization = lifeCycleSynchronization;
        _timeProvider = timeProvider;
        _logger = logger;
        _writeQueue = Channel.CreateBounded<ModbusQueuedWrite>(new BoundedChannelOptions(options.CommandQueueCapacity)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = false
        });
    }

    /// <summary>The route provider name.</summary>
    public string ProviderName => $"Modbus[{_routeName}]";

    /// <inheritdoc />
    public override bool IsEnabled => _options.Enable;

    /// <inheritdoc />
    public override bool IsConnected => _isConnected;

    /// <inheritdoc />
    public override bool IsInitializationFinished => _initializationFinished;

    /// <inheritdoc />
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            _initializationFinished = true;
            _logger.LogInformation("{ProviderName} is disabled.", ProviderName);
            return;
        }

        await WaitForStartupGateAsync(
            _lifeCycleSynchronization,
            _logger,
            ProviderName,
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        BuildEndpointMap();
        SubscribeValueWriteRequests(_subscriber, HandleWriteRequestAsync);

        _workerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _writeTask = RunWriteQueueAsync(_workerCancellation.Token);
        _pollingTask = RunPollingAsync(_workerCancellation.Token);
        _initializationFinished = true;

        _logger.LogInformation("{ProviderName} started with {MappedValues} mapped value(s).", ProviderName, _endpointMap.Count);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        SubscribeValueWriteRequests(_subscriber, static (_, _) => Task.CompletedTask);
        _workerCancellation?.Cancel();

        var tasks = new[] { _pollingTask, _writeTask }.Where(t => t is not null).Cast<Task>().ToArray();
        if (tasks.Length > 0)
            await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);

        await _connection.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        _isConnected = false;
        _logger.LogInformation("{ProviderName} stopped.", ProviderName);
    }

    private void BuildEndpointMap()
    {
        _endpointMap.Clear();
        foreach (var mapping in FindValueMappings(_containers)
                     .Where(m => string.Equals(m.BusId.ToString(), ModbusBusEndpointMapping.GetBusId(_routeName), StringComparison.Ordinal)))
        {
            if (_endpointMap.ContainsKey(mapping.Mapping.Endpoint))
                throw new InvalidOperationException($"Duplicate Modbus endpoint '{mapping.Mapping.Endpoint}' on route '{_routeName}'.");

            _endpointMap[mapping.Mapping.Endpoint] = (mapping.Value, mapping.Mapping);
        }
    }

    private async Task RunPollingAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(_options.RetryDelayMilliseconds), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                foreach (var (endpoint, selected) in _endpointMap)
                {
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    if (!endpoint.AccessMode.HasFlag(ModbusAccessMode.Read))
                        continue;

                    if (!IsDeviceEnabled(endpoint.UnitId))
                        continue;

                    await PollEndpointAsync(endpoint, selected.Mapping, selected.Value, cancellationToken).ConfigureAwait(false);
                }

                await StaleCheckAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(_options.PollingIntervalMilliseconds), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _isConnected = false;
                _logger.LogWarning(ex, "{ProviderName} polling failed. Reconnecting after backoff.", ProviderName);
                try
                {
                    await _connection.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception disconnectException)
                {
                    _logger.LogDebug(disconnectException, "{ProviderName} disconnect after polling failure also failed.", ProviderName);
                }
                await Task.Delay(TimeSpan.FromMilliseconds(_options.RetryDelayMilliseconds), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_connection.IsConnected)
        {
            _isConnected = true;
            return true;
        }

        try
        {
            await _connection.ConnectAsync(cancellationToken).ConfigureAwait(false);
            _isConnected = _connection.IsConnected;
            if (_isConnected)
                _logger.LogInformation("{ProviderName} connected.", ProviderName);
        }
        catch (Exception ex)
        {
            _isConnected = false;
            _logger.LogWarning(ex, "{ProviderName} connection attempt failed.", ProviderName);
        }
        return _isConnected;
    }

    private async Task PollEndpointAsync(
        ModbusEndpointAddress endpoint,
        ModbusBusEndpointMapping mapping,
        IValue value,
        CancellationToken cancellationToken)
    {
        var config = mapping.Config ?? new ModbusBusMappingConfiguration();
        var quantity = endpoint.RegisterSpan == 0 ? (ushort)1 : endpoint.RegisterSpan;
        var referenceAddress = checked((ushort)(endpoint.ReferenceAddress + endpoint.AddressOffset));

        object decoded;
        if (endpoint.DataArea is ModbusDataArea.Coil or ModbusDataArea.DiscreteInput)
        {
            var values = endpoint.DataArea == ModbusDataArea.Coil
                ? await _connection.ReadCoilsAsync(endpoint.UnitId, referenceAddress, quantity, cancellationToken).ConfigureAwait(false)
                : await _connection.ReadDiscreteInputsAsync(endpoint.UnitId, referenceAddress, quantity, cancellationToken).ConfigureAwait(false);
            decoded = values.Length > 0 && values[0];
        }
        else
        {
            var bytes = endpoint.DataArea switch
            {
                ModbusDataArea.HoldingRegister => await _connection.ReadHoldingRegistersAsync(endpoint.UnitId, referenceAddress, quantity, cancellationToken).ConfigureAwait(false),
                ModbusDataArea.InputRegister => await _connection.ReadInputRegistersAsync(endpoint.UnitId, referenceAddress, quantity, cancellationToken).ConfigureAwait(false),
                _ => throw new NotSupportedException($"Unsupported polling data area '{endpoint.DataArea}'.")
            };

            decoded = ModbusCodec.Decode(bytes.Take(expectedByteCount(config.ElementType)).ToArray(), config);
        }

        var timestamp = _timeProvider.GetUtcNow();
        _lastSuccess[endpoint] = timestamp;
        await _publisher.PublishAsync(new ValueUpdateReceived
        {
            Timestamp = timestamp,
            Target = value,
            Value = decoded
        }).ConfigureAwait(false);
    }

    private Task StaleCheckAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var (endpoint, selected) in _endpointMap)
        {
            var config = selected.Mapping.Config;
            if (config?.StaleAfter is not { } staleAfter)
                continue;

            if (_lastSuccess.TryGetValue(endpoint, out var lastSuccess)
                && now - lastSuccess > staleAfter)
            {
                _logger.LogWarning("{ProviderName} value '{ValueName}' is stale; last successful read was {LastSuccess}.",
                    ProviderName, selected.Value.Name, lastSuccess);
            }
        }
        return Task.CompletedTask;
    }

    private async Task HandleWriteRequestAsync(ValueWriteRequest request, CancellationToken cancellationToken)
    {
        if (!IsEnabled || _options.ReadOnly)
            return;

        if (!_endpointMap.TryGetValueFromIValue(request.Source, out var endpoint, out var selected))
            return;

        if (!endpoint.AccessMode.HasFlag(ModbusAccessMode.Write))
            return;

        var config = selected.Mapping.Config ?? new ModbusBusMappingConfiguration();
        if (config.Minimum is double minimum && Convert.ToDouble(request.NewValue) < minimum)
            throw new ArgumentOutOfRangeException(nameof(request.NewValue), $"Value below Modbus endpoint minimum {minimum}.");
        if (config.Maximum is double maximum && Convert.ToDouble(request.NewValue) > maximum)
            throw new ArgumentOutOfRangeException(nameof(request.NewValue), $"Value above Modbus endpoint maximum {maximum}.");

        var queued = new ModbusQueuedWrite(endpoint, config, request.NewValue);
        if (!_writeQueue.Writer.TryWrite(queued))
            _logger.LogWarning("{ProviderName} write queue is full; write to '{ValueName}' was rejected.", ProviderName, request.Source.Name);
    }

    private async Task RunWriteQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (var queued in _writeQueue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                if (!await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false))
                    continue;

                if (_options.ReadOnly)
                    continue;

                var address = checked((ushort)(queued.Endpoint.ReferenceAddress + queued.Endpoint.AddressOffset));
                var data = ModbusCodec.Encode(queued.Value!, queued.Configuration);

                if (queued.Endpoint.DataArea == ModbusDataArea.HoldingRegister)
                    await _connection.WriteMultipleRegistersAsync(queued.Endpoint.UnitId, address, data, cancellationToken).ConfigureAwait(false);
                else
                    throw new NotSupportedException($"Data area '{queued.Endpoint.DataArea}' does not support register writes in this implementation.");

                _logger.LogDebug("{ProviderName} wrote value to endpoint {Endpoint}.", ProviderName, queued.Endpoint);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "{ProviderName} write to endpoint {Endpoint} failed.", ProviderName, queued.Endpoint);
            }
        }
    }

    private bool IsDeviceEnabled(byte unitId)
    {
        if (_options.Devices.TryGetValue(unitId, out var device))
            return device.Enable;
        return true;
    }

    private static int expectedByteCount(ModbusElementType elementType) => elementType switch
    {
        ModbusElementType.Int16 or ModbusElementType.UInt16 => 2,
        ModbusElementType.Int32 or ModbusElementType.UInt32 or ModbusElementType.Float32 => 4,
        _ => throw new NotSupportedException($"Unsupported element type '{elementType}'.")
    };

    private readonly record struct ModbusQueuedWrite(
        ModbusEndpointAddress Endpoint,
        ModbusBusMappingConfiguration Configuration,
        object? Value);
}

internal static class ModbusEndpointMapExtensions
{
    public static bool TryGetValueFromIValue(
        this Dictionary<ModbusEndpointAddress, (IValue Value, ModbusBusEndpointMapping Mapping)> map,
        IValue value,
        out ModbusEndpointAddress endpoint,
        out (IValue Value, ModbusBusEndpointMapping Mapping) selected)
    {
        foreach (var (candidateEndpoint, candidate) in map)
        {
            if (ReferenceEquals(candidate.Value, value))
            {
                endpoint = candidateEndpoint;
                selected = candidate;
                return true;
            }
        }
        endpoint = default;
        selected = default;
        return false;
    }
}
