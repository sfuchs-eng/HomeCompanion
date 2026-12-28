namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Describes the physical transport for a Modbus route.</summary>
public enum ModbusTransportKind
{
    /// <summary>Direct Modbus TCP connection to a device or gateway.</summary>
    Tcp,

    /// <summary>Direct Modbus RTU serial connection.</summary>
    Rtu,

    /// <summary>Modbus RTU serial bus reached through a Modbus TCP gateway.</summary>
    TcpGatewayRtu
}

/// <summary>Identifies a Modbus register or coil data area.</summary>
public enum ModbusDataArea
{
    Coil,
    DiscreteInput,
    InputRegister,
    HoldingRegister
}

/// <summary>Defines an access mode for a mapped endpoint.</summary>
[Flags]
public enum ModbusAccessMode
{
    Read = 1,
    Write = 2,
    ReadWrite = Read | Write
}

/// <summary>Supported generic scalar storage types.</summary>
public enum ModbusElementType
{
    Boolean,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Float32,
    Float64
}

/// <summary>Defines the 16-bit register order used by a multi-register element.</summary>
public enum ModbusWordOrder
{
    HighLow,
    LowHigh,
    ByteSwap
}
