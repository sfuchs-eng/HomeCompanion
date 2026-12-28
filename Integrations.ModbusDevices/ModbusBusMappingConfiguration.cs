using HomeCompanion.Values;

namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Codec configuration for a Modbus endpoint.</summary>
public sealed class ModbusBusMappingConfiguration : IBusMappingConfiguration
{
    /// <summary>Raw storage type.</summary>
    public ModbusElementType ElementType { get; init; } = ModbusElementType.UInt16;

    /// <summary>Physical scale applied after decoding and before encoding.</summary>
    public double Factor { get; init; } = 1d;

    /// <summary>Optional zero offset applied after scaling.</summary>
    public double Offset { get; init; } = 0d;

    /// <summary>Word order for multi-register values.</summary>
    public ModbusWordOrder WordOrder { get; init; } = ModbusWordOrder.HighLow;

    /// <summary>Minimum physical value accepted for writes.</summary>
    public double? Minimum { get; init; }

    /// <summary>Maximum physical value accepted for writes.</summary>
    public double? Maximum { get; init; }

    /// <summary>Optional stale threshold for this value.</summary>
    public TimeSpan? StaleAfter { get; init; }

    /// <summary>Optional polling interval override.</summary>
    public TimeSpan? PollingInterval { get; init; }

    /// <inheritdoc />
    public string? ValueFormat { get; init; }

    /// <inheritdoc />
    public string? FormatConfiguration()
        => $"type={ElementType};factor={Factor:R};offset={Offset:R};wordOrder={WordOrder};access mapping;stale={StaleAfter?.TotalSeconds}s";
}
