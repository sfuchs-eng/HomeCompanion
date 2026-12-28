namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>
/// Identifies an exact Modbus endpoint. The unit identifier selects a direct TCP server or a downstream RTU slave.
/// </summary>
public readonly record struct ModbusEndpointAddress(
    byte UnitId,
    ModbusDataArea DataArea,
    ushort ReferenceAddress,
    ushort RegisterSpan,
    ModbusAccessMode AccessMode,
    int AddressOffset = 0)
{
    /// <summary>Returns a compact display representation.</summary>
    public override string ToString() => $"unit={UnitId};area={DataArea};address={ReferenceAddress};span={RegisterSpan};offset={AddressOffset};access={AccessMode}";
}
