using HomeCompanion.Values;
using System.Globalization;

namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Maps an <see cref="IValue"/> to an exact Modbus endpoint.</summary>
/// <remarks>Add this mapping under <see cref="IValueBusEndpointMapping.BusId"/> in <see cref="IValue.BusMappings"/>.</remarks>
public sealed class ModbusBusEndpointMapping : ValueBusMapping<string, ModbusEndpointAddress>
{
    /// <summary>Creates a bus identifier for a named Modbus route.</summary>
    public static string GetBusId(string routeName) => $"modbus://{routeName}";

    /// <summary>Name of the configured route.</summary>
    public string RouteName { get; }

    /// <summary>The exact Modbus endpoint.</summary>
    public ModbusEndpointAddress Endpoint => (ModbusEndpointAddress)Address;

    /// <summary>Creates a Modbus value mapping.</summary>
    public ModbusBusEndpointMapping(
        string routeName,
        ModbusEndpointAddress endpoint,
        ModbusBusMappingConfiguration? config = null,
        BusCommunication communication = BusCommunication.RegularCommunication)
        : base(GetBusId(routeName), endpoint, config ?? new ModbusBusMappingConfiguration())
    {
        RouteName = routeName;
        Communication = communication;
    }

    /// <summary>Strongly typed endpoint configuration.</summary>
    public new ModbusBusMappingConfiguration? Config
    {
        get => base.Config as ModbusBusMappingConfiguration;
        init => base.Config = value;
    }

    /// <inheritdoc />
    public override bool CanFormatValueForDisplay => true;

    /// <inheritdoc />
    public override string? FormatValueForDisplay(object? value, CultureInfo? culture = null, IFormatProvider? formatProvider = null, string? format = null)
    {
        if (value is null)
            return null;

        culture ??= CultureInfo.CurrentCulture;
        return value is IFormattable formattable
            ? formattable.ToString(format, culture)
            : value.ToString();
    }
}
