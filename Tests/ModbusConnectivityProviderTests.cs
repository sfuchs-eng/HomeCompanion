using System.Collections.Concurrent;
using System.Reflection;
using HomeCompanion.Abstractions;
using HomeCompanion.Core.Events;
using HomeCompanion.Events;
using HomeCompanion.Integrations.ModbusDevices;
using HomeCompanion.Tests.TestUtilities;
using HomeCompanion.Values;
using Microsoft.Extensions.Logging.Abstractions;
using UnitsNet;
using UnitsNet.Units;

namespace HomeCompanion.Tests;

[TestFixture]
public class ModbusConnectivityProviderTests
{
    private const string RouteName = "ctcEcoHeat400";

    [Test]
    public async Task Polling_ReadMapping_PublishesValueUpdateReceived_AndUpdatesMappedValue()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var connection = new StubModbusConnection([0x00, 0x17]); // Int16: 23
        var container = new TestContainer(BusCommunication.Receive | BusCommunication.Transmit);
        var provider = CreateProvider(bus, connection, container);

        var updateObserved = new TaskCompletionSource<ValueUpdateReceived>(TaskCreationOptions.RunContinuationsAsynchronously);
        bus.Subscribe(new LambdaHandler<ValueUpdateReceived>(e =>
        {
            if (ReferenceEquals(e.Target, container.SupplyTemperature))
                updateObserved.TrySetResult(e);
        }));

        await RunWithBusAsync(bus, async () =>
        {
            await provider.StartAsync(CancellationToken.None);
            var update = await updateObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await provider.StopAsync(CancellationToken.None);

            Assert.That(update.Target, Is.SameAs(container.SupplyTemperature));
            Assert.That(update.Value, Is.TypeOf<short>());
            Assert.That(update.Value, Is.EqualTo((short)23));
            Assert.That(container.SupplyTemperature.Value, Is.EqualTo((short)23));
        });
    }

    [Test]
    public async Task Polling_TransmitOnlyMapping_DoesNotReadOrPublishValueUpdateReceived()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var connection = new StubModbusConnection([0x00, 0x17]);
        var container = new TestContainer(BusCommunication.Transmit);
        var provider = CreateProvider(bus, connection, container);

        var updateObserved = new TaskCompletionSource<ValueUpdateReceived>(TaskCreationOptions.RunContinuationsAsynchronously);
        bus.Subscribe(new LambdaHandler<ValueUpdateReceived>(e =>
        {
            if (ReferenceEquals(e.Target, container.SupplyTemperature))
                updateObserved.TrySetResult(e);
        }));

        await RunWithBusAsync(bus, async () =>
        {
            await provider.StartAsync(CancellationToken.None);
            var completed = await Task.WhenAny(updateObserved.Task, Task.Delay(250));
            await provider.StopAsync(CancellationToken.None);

            Assert.That(completed, Is.Not.SameAs(updateObserved.Task));
            Assert.That(connection.HoldingReadCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task IValue_RoundTripsQuantityAndScalarRegisters_ThroughTheProvider()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var connection = new StubModbusConnection();
        var container = new QuantityTestContainer();
        var provider = CreateProvider(bus, connection, container);

        await RunWithBusAsync(bus, async () =>
        {
            await provider.StartAsync(CancellationToken.None);

            await Task.Delay(100);

            Assert.Multiple(() =>
            {
                Assert.That(container.Temperature.Value.DegreesCelsius, Is.EqualTo(22.1).Within(0.001));
                Assert.That(container.Duration.Value.Days, Is.EqualTo(1).Within(0.001));
                Assert.That(container.Coil.Value, Is.True);
                Assert.That(container.ShortFactorOne.Value, Is.EqualTo((short)-123));
                Assert.That(container.UShortFactorOneTenths.Value, Is.EqualTo(43.1).Within(0.001));
            });

            container.Temperature.Write(Temperature.FromDegreesCelsius(22.1));
            container.Duration.Write(Duration.FromDays(1));
            container.Coil.Write(false);
            container.ShortFactorOne.Write(-123);
            container.UShortFactorOneTenths.Write(43.1);

            await Task.Delay(100);
            await provider.StopAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(connection.HoldingWrites[4001], Is.EqualTo(new byte[] { 0, 221 }));
                Assert.That(connection.HoldingWrites[4002], Is.EqualTo(new byte[] { 0, 1 }));
                Assert.That(connection.HoldingWrites[4004], Is.EqualTo(new byte[] { 0xFF, 0x85 }));
                Assert.That(connection.HoldingWrites[4005], Is.EqualTo(new byte[] { 1, 175 }));
                Assert.That(connection.CoilWrites[4003], Is.False);
            });
        });
    }

    [Test]
    public async Task StopAsync_WithCanceledHostToken_StillDisconnects()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var connection = new StubModbusConnection([0x00, 0x17]);
        var container = new TestContainer(BusCommunication.Receive | BusCommunication.Transmit);
        var provider = CreateProvider(bus, connection, container);

        await RunWithBusAsync(bus, async () =>
        {
            await provider.StartAsync(CancellationToken.None);
            using var canceled = new CancellationTokenSource();
            await canceled.CancelAsync();

            Assert.DoesNotThrowAsync(async () => await provider.StopAsync(canceled.Token));
            Assert.That(connection.DisconnectCount, Is.EqualTo(1));
            Assert.That(connection.IsConnected, Is.False);
            Assert.That(provider.IsConnected, Is.False);
        });
    }

    private static ModbusConnectivityProvider CreateProvider(
        EventBus bus,
        StubModbusConnection connection,
        IValuesContainer container)
    {
        var lifecycle = new StubLifeCycleManager();
        var valuesManager = new TestValuesManager((IEventSubscriber)bus);
        InitializeValues([container], bus, valuesManager);

        return new ModbusConnectivityProvider(
            RouteName,
            new ModbusRouteOptions
            {
                Enable = true,
                Host = "127.0.0.1",
                Port = 502,
                PollingIntervalMilliseconds = 20,
                RetryDelayMilliseconds = 20,
                CommandQueueCapacity = 8,
            },
            connection,
            bus,
            bus,
            [container],
            lifecycle,
            TimeProvider.System,
            NullLogger<ModbusConnectivityProvider>.Instance);
    }

    private static async Task RunWithBusAsync(EventBus bus, Func<Task> action, int drainMs = 100)
    {
        using var cts = new CancellationTokenSource();
        await bus.StartAsync(cts.Token);
        await action();
        await Task.Delay(drainMs);
        await cts.CancelAsync();
        try { await bus.StopAsync(CancellationToken.None); } catch (OperationCanceledException) { }
    }

    private static void InitializeValues(IEnumerable<IValuesContainer> containers, IEventPublisher publisher, IValuesManager manager)
    {
        foreach (var container in containers)
        {
            var properties = container.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(p => p.CanRead && typeof(IValue).IsAssignableFrom(p.PropertyType));

            foreach (var property in properties)
            {
                if (property.GetValue(container) is IValue value)
                    value.Initialize(publisher, manager);
            }
        }
    }

    private sealed class TestValuesManager : IValuesManager
    {
        private readonly ConcurrentDictionary<IValue, bool> _values = [];

        public TestValuesManager(IEventSubscriber subscriber)
        {
            subscriber.Subscribe(new ValueUpdateHandler(this));
            subscriber.Subscribe(new ValueWriteHandler(this));
        }

        public void RegisterValue(IValue value) => _values.TryAdd(value, true);
        public void UnregisterValue(IValue value) => _values.TryRemove(value, out _);

        private void Route(ValueUpdateReceived @event)
        {
            if (@event.Target is IValueEventReceiver receiver && _values.ContainsKey(@event.Target))
                receiver.ReceiveUpdate(@event.Value);
        }

        private void Route(ValueWriteReceived @event)
        {
            if (@event.Target is IValueEventReceiver receiver && _values.ContainsKey(@event.Target))
                receiver.ReceiveWrite(@event.Value);
        }

        private sealed class ValueUpdateHandler(TestValuesManager owner) : IEventHandler<ValueUpdateReceived>
        {
            public ValueTask HandleAsync(ValueUpdateReceived @event, CancellationToken cancellationToken = default)
            {
                owner.Route(@event);
                return ValueTask.CompletedTask;
            }
        }

        private sealed class ValueWriteHandler(TestValuesManager owner) : IEventHandler<ValueWriteReceived>
        {
            public ValueTask HandleAsync(ValueWriteReceived @event, CancellationToken cancellationToken = default)
            {
                owner.Route(@event);
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class TestContainer(BusCommunication communication) : IValuesContainer
    {
        public ValueBase<short> SupplyTemperature { get; } = new(NullLogger<ValueBase<short>>.Instance)
        {
            Name = "SupplyTemperature",
            BusMappings = new()
            {
                [ModbusBusEndpointMapping.GetBusId(RouteName)] = new ModbusBusEndpointMapping(
                    RouteName,
                    new ModbusEndpointAddress(
                        1,
                        ModbusDataArea.HoldingRegister,
                        62011,
                        1,
                        ModbusAccessMode.ReadWrite,
                        0),
                    new ModbusBusMappingConfiguration
                    {
                        ElementType = ModbusElementType.Int16,
                        Factor = 1,
                        Offset = 0,
                    })
                {
                    Communication = communication,
                },
            },
        };

        public IEnumerable<IValue> GetValues() => [SupplyTemperature];
    }

    private sealed class StubModbusConnection : IModbusConnection
    {
        private readonly byte[] _defaultHoldingRegisterValue;

        public StubModbusConnection()
            : this([0x00, 0x17])
        {
        }

        public StubModbusConnection(byte[] holdingRegisterValue)
        {
            _defaultHoldingRegisterValue = holdingRegisterValue;
        }

        public bool IsConnected { get; private set; }
        public int HoldingReadCount { get; private set; }
        public int DisconnectCount { get; private set; }
        public Dictionary<ushort, byte[]> HoldingWrites { get; } = [];
        public Dictionary<ushort, bool> CoilWrites { get; } = [];

        public Task ConnectAsync(CancellationToken cancellationToken)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken)
        {
            DisconnectCount++;
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task<byte[]> ReadHoldingRegistersAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
        {
            HoldingReadCount++;
            return Task.FromResult(startAddress switch
            {
                4001 => [0x00, 0xDD],
                4002 => [0x00, 0x01],
                4004 => [0xFF, 0x85],
                4005 => [0x01, 0xAF],
                _ => _defaultHoldingRegisterValue,
            });
        }

        public Task<byte[]> ReadInputRegistersAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<bool[]> ReadCoilsAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
            => Task.FromResult(new[] { startAddress == 4003 });

        public Task<bool[]> ReadDiscreteInputsAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task WriteMultipleRegistersAsync(byte unitId, ushort startAddress, byte[] data, CancellationToken cancellationToken)
        {
            HoldingWrites[startAddress] = data;
            return Task.CompletedTask;
        }

        public Task WriteMultipleCoilsAsync(byte unitId, ushort startAddress, bool[] values, CancellationToken cancellationToken)
        {
            CoilWrites[startAddress] = values.Length > 0 && values[0];
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class QuantityTestContainer : IValuesContainer
    {
        private static ModbusBusEndpointMapping Mapping(
            ushort address,
            ModbusDataArea area,
            ModbusElementType elementType,
            double factor,
            BusCommunication communication)
            => new(
                RouteName,
                new ModbusEndpointAddress(1, area, address, 1, ModbusAccessMode.ReadWrite, 0),
                new ModbusBusMappingConfiguration
                {
                    ElementType = elementType,
                    Factor = factor,
                    Offset = 0,
                })
            {
                Communication = communication,
            };

        public ValueBase<Temperature> Temperature { get; } = new(NullLogger<ValueBase<Temperature>>.Instance)
        {
            Name = "Temperature",
            Unit = new ValueUnitInfo("Temperature", "DegreeCelsius", "°C"),
            BusMappings = new()
            {
                [ModbusBusEndpointMapping.GetBusId(RouteName)] = Mapping(4001, ModbusDataArea.HoldingRegister, ModbusElementType.Int16, 0.1, BusCommunication.Receive | BusCommunication.Transmit),
            },
        };

        public ValueBase<Duration> Duration { get; } = new(NullLogger<ValueBase<Duration>>.Instance)
        {
            Name = "Duration",
            Unit = new ValueUnitInfo("Duration", "Day", "d"),
            BusMappings = new()
            {
                [ModbusBusEndpointMapping.GetBusId(RouteName)] = Mapping(4002, ModbusDataArea.HoldingRegister, ModbusElementType.Int16, 1, BusCommunication.Receive | BusCommunication.Transmit),
            },
        };

        public ValueBase<bool> Coil { get; } = new(NullLogger<ValueBase<bool>>.Instance)
        {
            Name = "Coil",
            BusMappings = new()
            {
                [ModbusBusEndpointMapping.GetBusId(RouteName)] = Mapping(4003, ModbusDataArea.Coil, ModbusElementType.Boolean, 1, BusCommunication.Receive | BusCommunication.Transmit),
            },
        };

        public ValueBase<short> ShortFactorOne { get; } = new(NullLogger<ValueBase<short>>.Instance)
        {
            Name = "ShortFactorOne",
            BusMappings = new()
            {
                [ModbusBusEndpointMapping.GetBusId(RouteName)] = Mapping(4004, ModbusDataArea.HoldingRegister, ModbusElementType.Int16, 1, BusCommunication.Receive | BusCommunication.Transmit),
            },
        };

        public ValueBase<double> UShortFactorOneTenths { get; } = new(NullLogger<ValueBase<double>>.Instance)
        {
            Name = "UShortFactorOneTenths",
            BusMappings = new()
            {
                [ModbusBusEndpointMapping.GetBusId(RouteName)] = Mapping(4005, ModbusDataArea.HoldingRegister, ModbusElementType.UInt16, 0.1, BusCommunication.Receive | BusCommunication.Transmit),
            },
        };

        public IEnumerable<IValue> GetValues() => [Temperature, Duration, Coil, ShortFactorOne, UShortFactorOneTenths];
    }
}