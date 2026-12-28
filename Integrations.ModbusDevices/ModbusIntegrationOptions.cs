using System.ComponentModel.DataAnnotations;

namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Configuration for all Modbus routes.</summary>
public sealed class ModbusIntegrationOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Modbus";

    /// <summary>Named routes keyed by route name.</summary>
    public Dictionary<string, ModbusRouteOptions> Routes { get; init; } = [];
}

/// <summary>One independently managed Modbus TCP or RTU route.</summary>
public sealed class ModbusRouteOptions
{
    /// <summary>Enables or disables this route.</summary>
    public bool Enable { get; init; } = true;

    /// <summary>Physical transport type.</summary>
    public ModbusTransportKind Transport { get; init; } = ModbusTransportKind.Tcp;

    [Required]
    [MinLength(1)]
    public string Host { get; init; } = string.Empty;

    [Range(1, 65535)]
    public int Port { get; init; } = 502;

    public string? SerialPort { get; init; }

    [Range(300, 115200)]
    public int BaudRate { get; init; } = 19200;

    [Range(50, 300000)]
    public int RequestTimeoutMilliseconds { get; init; } = 2000;

    [Range(0, 20)]
    public int RetryCount { get; init; } = 2;

    [Range(0, 60000)]
    public int RetryDelayMilliseconds { get; init; } = 500;

    [Range(10, 3600000)]
    public int PollingIntervalMilliseconds { get; init; } = 10000;

    [Range(1, 100)]
    public int MaximumRegistersPerRequest { get; init; } = 100;

    [Range(1, 10000)]
    public int CommandQueueCapacity { get; init; } = 100;

    /// <summary>Default unit identifier for direct TCP devices and RTU/TCP-gateway routes.</summary>
    [Range(0, 247)]
    public int DefaultUnitId { get; init; } = 1;

    /// <summary>Optional device metadata keyed by unit/slave ID.</summary>
    public Dictionary<byte, ModbusDeviceOptions> Devices { get; init; } = [];

    /// <summary>When true, polling remains active but write requests are rejected.</summary>
    public bool ReadOnly { get; init; }
}

/// <summary>Configuration metadata for one device or downstream RTU slave.</summary>
public sealed class ModbusDeviceOptions
{
    /// <summary>Human-readable device name.</summary>
    public string? Name { get; init; }

    /// <summary>Device enable state.</summary>
    public bool Enable { get; init; } = true;

    [Range(50, 300000)]
    public int RequestTimeoutMilliseconds { get; init; } = 2000;

    [Range(10, 3600000)]
    public int PollingIntervalMilliseconds { get; init; } = 1000;

    public bool ReadOnly { get; init; }
}
