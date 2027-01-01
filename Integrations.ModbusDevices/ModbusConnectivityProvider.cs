using System.Threading.Channels;
using HomeCompanion.Abstractions;
using HomeCompanion.Events;
using HomeCompanion.Values;
using Microsoft.Extensions.Logging;
using System.Globalization;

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
    private readonly Dictionary<IValue, ModbusEndpointAddress> _writeTargets = [];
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

        _logger.LogInformation("{ProviderName} started with {MappedValues} mapped value(s).", ProviderName, _valueMap.Count);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        SubscribeValueWriteRequests(_subscriber, static (_, _) => Task.CompletedTask);
        _workerCancellation?.Cancel();
        _writeQueue.Writer.TryComplete();

        var tasks = new[] { _pollingTask, _writeTask }
            .Where(task => task is not null)
            .Cast<Task>()
            .ToArray();

        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("{ProviderName} timed out waiting for background workers to stop.", ProviderName);
            }
            catch (OperationCanceledException)
            {
                // Worker cancellation is the normal shutdown path.
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "{ProviderName} background worker cleanup encountered an error.", ProviderName);
            }
        }

        try
        {
            await _connection.DisconnectAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("{ProviderName} timed out while disconnecting.", ProviderName);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "{ProviderName} disconnect encountered an error.", ProviderName);
        }
        finally
        {
            _isConnected = false;
        }

        _logger.LogInformation("{ProviderName} stopped.", ProviderName);
    }

    private void BuildEndpointMap()
    {
        _valueMap = BuildValueMap(
            _containers,
            ModbusBusEndpointMapping.GetBusId(_routeName),
            mapping => mapping.Endpoint);

        _writeTargets.Clear();
        foreach (var (endpoint, selection) in _valueMap)
        {
            if (!_writeTargets.TryAdd(selection.Value, endpoint))
                throw new InvalidOperationException($"Value '{selection.Value.Name}' has multiple Modbus endpoints on route '{_routeName}'.");
        }

        if (_valueMap.Count == 0)
        {
            _logger.LogWarning(
                "{ProviderName} discovered no Modbus mappings for bus id '{BusId}'. Polling will not publish ValueUpdateReceived events.",
                ProviderName,
                ModbusBusEndpointMapping.GetBusId(_routeName));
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

                foreach (var (endpoint, selected) in _valueMap)
                {
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    if (!selected.Mapping.Communication.HasFlag(BusCommunication.Receive))
                        continue;

                    if (!endpoint.AccessMode.HasFlag(ModbusAccessMode.Read))
                        continue;

                    if (!IsDeviceEnabled(endpoint.UnitId))
                        continue;

                    await PollEndpointAsync(endpoint, selected, cancellationToken).ConfigureAwait(false);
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
        ValueMapping<ModbusBusEndpointMapping> target,
        CancellationToken cancellationToken)
    {
        var config = target.Mapping.Config ?? new ModbusBusMappingConfiguration();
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

            decoded = ModbusCodec.Decode(
                bytes.Take(ExpectedByteCount(config.ElementType)).ToArray(),
                config,
                target.Value.ValueType,
                target.Value.Unit);
        }

        decoded = CoerceToValueType(decoded, target.Value.ValueType);

        var timestamp = _timeProvider.GetUtcNow();
        _lastSuccess[endpoint] = timestamp;
        await _publisher.PublishAsync(new ValueUpdateReceived
        {
            Timestamp = timestamp,
            Target = target.Value,
            Value = decoded
        }).ConfigureAwait(false);
    }

    private Task StaleCheckAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var (endpoint, selected) in _valueMap)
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

    private Task HandleWriteRequestAsync(ValueWriteRequest request, CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        if (!IsEnabled || _options.ReadOnly)
            return Task.CompletedTask;

        if (!_writeTargets.TryGetValue(request.Source, out var endpoint) || !_valueMap.TryGetValue(endpoint, out var selected))
            return Task.CompletedTask;

        if (!selected.Mapping.Communication.HasFlag(BusCommunication.Transmit))
            return Task.CompletedTask;

        if (!endpoint.AccessMode.HasFlag(ModbusAccessMode.Write))
            return Task.CompletedTask;

        var config = selected.Mapping.Config ?? new ModbusBusMappingConfiguration();
        if (request.NewValue is null)
            throw new ArgumentNullException(nameof(request.NewValue));

        var physical = ModbusCodec.GetPhysicalValue(request.NewValue, selected.Value.Unit);
        if (config.Minimum is double minimum && physical < minimum)
            throw new ArgumentOutOfRangeException(nameof(request.NewValue), $"Value below Modbus endpoint minimum {minimum}.");
        if (config.Maximum is double maximum && physical > maximum)
            throw new ArgumentOutOfRangeException(nameof(request.NewValue), $"Value above Modbus endpoint maximum {maximum}.");

        var queued = new ModbusQueuedWrite(endpoint, config, selected.Value.Unit, request.NewValue);
        if (!_writeQueue.Writer.TryWrite(queued))
            _logger.LogWarning("{ProviderName} write queue is full; write to '{ValueName}' was rejected.", ProviderName, request.Source.Name);

        return Task.CompletedTask;
    }

    private async Task RunWriteQueueAsync(CancellationToken cancellationToken)
    {
        try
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

                    if (queued.Endpoint.DataArea == ModbusDataArea.Coil)
                    {
                        var coil = ModbusCodec.GetPhysicalValue(queued.Value!, queued.Unit);
                        if (coil is < 0 or > 1 && coil != 0 && coil != 1)
                            throw new ArgumentOutOfRangeException(nameof(queued.Value), "Coil values must encode to 0 or 1.");
                        await _connection.WriteMultipleCoilsAsync(
                            queued.Endpoint.UnitId,
                            address,
                            [coil != 0d],
                            cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        var data = ModbusCodec.Encode(queued.Value!, queued.Configuration, queued.Unit);

                        if (queued.Endpoint.DataArea == ModbusDataArea.HoldingRegister)
                            await _connection.WriteMultipleRegistersAsync(queued.Endpoint.UnitId, address, data, cancellationToken).ConfigureAwait(false);
                        else
                            throw new NotSupportedException($"Data area '{queued.Endpoint.DataArea}' does not support register writes in this implementation.");
                    }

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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Expected when shutdown cancels channel enumeration.
        }
    }

    private bool IsDeviceEnabled(byte unitId)
    {
        if (_options.Devices.TryGetValue(unitId, out var device))
            return device.Enable;
        return true;
    }

    private static object CoerceToValueType(object value, Type valueType)
    {
        var targetType = Nullable.GetUnderlyingType(valueType) ?? valueType;
        if (targetType.IsInstanceOfType(value))
            return value;

        try
        {
            return Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture)
                ?? throw new InvalidOperationException($"Failed to convert decoded value to target type '{targetType.Name}'.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Failed to convert decoded value type '{value.GetType().Name}' to target type '{targetType.Name}'.",
                ex);
        }
    }

    private static int ExpectedByteCount(ModbusElementType elementType) => elementType switch
    {
        ModbusElementType.Int16 or ModbusElementType.UInt16 => 2,
        ModbusElementType.Int32 or ModbusElementType.UInt32 or ModbusElementType.Float32 => 4,
        _ => throw new NotSupportedException($"Unsupported element type '{elementType}'.")
    };

    private readonly record struct ModbusQueuedWrite(
        ModbusEndpointAddress Endpoint,
        ModbusBusMappingConfiguration Configuration,
        ValueUnitInfo? Unit,
        object? Value);
}
