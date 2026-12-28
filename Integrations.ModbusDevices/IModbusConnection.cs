namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Transport-neutral Modbus connection used by one route.</summary>
public interface IModbusConnection : IAsyncDisposable
{
    /// <summary>Indicates whether the underlying transport is connected.</summary>
    bool IsConnected { get; }

    /// <summary>Connects or reconnects the route.</summary>
    Task ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Disconnects the route.</summary>
    Task DisconnectAsync(CancellationToken cancellationToken);

    /// <summary>Reads raw holding registers with FC03.</summary>
    Task<byte[]> ReadHoldingRegistersAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken);

    /// <summary>Reads raw input registers with FC04.</summary>
    Task<byte[]> ReadInputRegistersAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken);

    /// <summary>Reads coils with FC01.</summary>
    Task<bool[]> ReadCoilsAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken);

    /// <summary>Reads discrete inputs with FC02.</summary>
    Task<bool[]> ReadDiscreteInputsAsync(byte unitId, ushort startAddress, ushort quantity, CancellationToken cancellationToken);

    /// <summary>Writes multiple holding registers with FC16.</summary>
    Task WriteMultipleRegistersAsync(byte unitId, ushort startAddress, byte[] data, CancellationToken cancellationToken);

    /// <summary>Writes one or multiple coils with FC15.</summary>
    Task WriteMultipleCoilsAsync(byte unitId, ushort startAddress, bool[] values, CancellationToken cancellationToken);
}
