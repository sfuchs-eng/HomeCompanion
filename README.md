# HomeCompanion

## Under Development

## Overview

HomeCompanion is a C# application designed to run in parallel to other home/building automation solutions, in particular KNX and OpenHAB.

It's built around the idea of

- having basic functionality at the KNX layer
- use OpenHAB for different UI/mobile scenarios as well as simple automation scripting
- use HomeCompanion for more complex or parametrized automation logic that is not easily implemented in OpenHAB's scripting languages or KNX's logic blocks.

Further devices in the home automation system are integrated either via MQTT and/or using OpenHAB's large number of supported bridges. The HomeCompanion framework provides modularity for adding further connectivity options as well as for implementing the automation logic itself. This provides an integration
path not only for other devices but also for integration with other home automation solutions.

## Features

### Framework features

- **Modular automation logic**: implement your automation logic as `ILogic` modules, which are loaded at runtime and can be enabled/disabled via configuration
- **Centralized value lifecycle**: `ValuesManager` initializes all discovered `IValue` instances at startup and routes `ValueUpdateReceived` / `ValueWriteReceived` events by `Target` to the owning value instance
- **Unit-aware values**: `IValue` supports optional `ValueUnitInfo` metadata, and `ValueBase<T>` provides UnitsNet-based parsing/formatting for physical values (scalar+unit and quantity-as-type)
- **Extensions framework**: add functionality via separate assemblies, implementing `HomeCompanion.Extensions.IExtension` to get loaded at runtime with opportunity for service injection. Extensions can contain their own logic modules, values containers, connectivity providers, and other services
- **Calendar events framework**: user-configurable calendar entries persisted with EF Core, scheduled by Quartz, and published to the event bus as extension-defined, attributed `ICalendarEvent` types at start/end (including recurring schedules and metadata JSON payload)
- **KNX connectivity**: connect via KNX/net IP routing (UDP multicast) to a KNX system and receive/transmit Group Address write, read and read response telegrams
- **OpenHAB connectivity**: connect via OpenHAB REST API (item commands) and Websocket (event bus) to an OpenHAB instance and receive/transmit item state changes and commands. Inbound OpenHAB `ItemState*` events are mapped to `ValueUpdateReceived`-based events, while inbound `ItemCommandEvent` is mapped to `ValueWriteReceived`-based events.
- **MQTT connectivity**: connect to a MQTT broker and receive/transmit messages on specified topics
- **InfluxDB connectivity**: connect to an InfluxDB instance and write data points to specified measurements
- **User alerting**: send user notifications via email or channel them to an MQTT topic for using OpenHAB push notifications

### Contained logic modules

- ...

### Calendar Documentation

- Architecture specification: [docs/architecture/homecompanion-calendar-events-arch-spec.md](docs/architecture/homecompanion-calendar-events-arch-spec.md)
- Architecture decision record: [docs/adr/0004-calendar-events-framework.md](docs/adr/0004-calendar-events-framework.md)

Addition of calendar event / entry types is done via extension assemblies containing custom classes implementing `ICalendarEvent` and being attributed
with `[CalendarEventType(...)]`:

```csharp
[CalendarEventType("Gardening", Description = "Some annual gardening to be done", Category = "Garden")]
public class MyCustomEvent : ICalendarEvent
{
    public Guid CalendarEntryId { get; set; }
    public string CalendarEntryTitle { get; set; } = "Plant potatoes - user editable";
    public CalendarEventPhase Phase { get; set; }
    public string? MetadataJson { get; set; }
}
```

## Structure

The solution is organized into several projects:

- `HomeCompanion.Local.Server`: the local executable host used for development and deployment
- `HomeCompanion.Server`: reusable Blazor server library (UI components, endpoint mapping, and server hosting extension methods) intended for project/package consumption by thin host applications
- `HomeCompanion.Core`: contains the core run-time functionality of the framework. This includes for example the `LogicManager` which is responsible for loading and managing the `ILogic` modules, as well as the connectivity managers for KNX, OpenHAB, MQTT and InfluxDB
- `HomeCompanion.Base`: contains the base classes and for the framework, such as for example `LogicBase` which implements the `ILogic` interface with common basic functionality for the logic modules
- `HomeCompanion.Abstraction`: contains the abstractions for the framework, such as for example `ILogic` and `IDiagnostic` as well as the interfaces for the connectivity providers. These are used by the server application as well as the logic modules, and are implemented in the `HomeCompanion.Core` project and provisioned for use in the logic modules via dependency injection
- `HomeCompanion.Logic`: contains a selection of built-in logic modules, implementing the `ILogic` interface
- `HomeCompanion.Integrations.Alerting`: provides alert delivery paths (push-message via MQTT and e-mail via SMTP), alert routing, named-alert lifecycle management, and persistence integration
- `HomeCompanion.Tests`: contains unit tests for the framework and the logic modules, using NUnit

### Value event architecture

Canonical end-to-end documentation for provider-to-value inbound routing (including runtime and initialization paths) is available here:

- [docs/architecture/homecompanion-connectivity-value-routing-arch-spec.md](docs/architecture/homecompanion-connectivity-value-routing-arch-spec.md)

`IValue` instances are initialized once by `ValuesManager` during startup. Connectivity providers do not call `IValue.Initialize` unless they participate in the initialization scheme explicitly.
In regular operation, the `IConnectivityProvider` implementations (KNX, OpenHAB, MQTT) are responsible for discovering bus-mapped values and raising `ValueUpdateReceived` and `ValueWriteReceived` (and maybe other) events on the event bus. The `ValuesManager` subscribes to these events and routes them to the correct `IValue` instance based on the `Target` property of the event.

Responsibilities are split as follows:

- `ValuesManager`: discovers values from registered `IValuesContainer` instances, calls `IValue.Initialize`, and performs centralized target-based routing for inbound `ValueUpdateReceived` / `ValueWriteReceived`
- Connectivity providers (KNX/OpenHAB/...): discover bus-mapped values for endpoint lookup and bridge bus traffic to/from event bus events
- Values (`ValueBase<T>`): remain bus-agnostic and only process routed payloads plus publish value change/write events

Unit-aware behavior in this architecture:

- Unit semantics live on the value (`IValue.Unit`) and are independent from bus technology
- Providers may normalize inbound payloads through `IValue.TryParseValue(...)` to leverage the central unit-aware parsing path
- Provider transport encoding remains provider-specific; display formatting remains `IValue.Format(...)`

See architecture decision records:

- [docs/adr/0001-bus-values-framework.md](docs/adr/0001-bus-values-framework.md)
- [docs/adr/0005-unit-aware-values-framework.md](docs/adr/0005-unit-aware-values-framework.md)

Initialization specifics (staged startup, startup gates, and initial value acquisition behavior) are documented in the dedicated initialization chapter of:

- [docs/architecture/homecompanion-connectivity-value-routing-arch-spec.md](docs/architecture/homecompanion-connectivity-value-routing-arch-spec.md)

This avoids per-value event bus subscriptions and keeps bus-specific logic in connectivity providers.

The `IValue` extensions in `HomeCompanion.Base.SignalProcessing` provide reactive filtering and transformation of value events, e.g. for time-weighted averaging and hysteresis.
Consider those for processing environmental sensor values before they are used in automation logic.

```csharp
// Example: subscribe to a temperature value and apply a 5-minute time-weighted average with 0.5°C hysteresis before triggering logic
var temperatureValue = ...; // IValue<float> instance
var subscription = temperatureValue
    .AsFilteredObservable(TimeSpan.FromMinutes(5), 0.5f)
    .Subscribe(avgTemp => { /* trigger logic with avgTemp */ });
```

### OpenHAB-native conversion and configuration

OpenHAB conversion is intentionally provider-owned and not coupled to KNX DPT semantics. The integration uses `OpenHabTypeConversionRegistry` to normalize raw OpenHAB item states to the target `IValue<T>` before falling back to the generic `IValue.TryParseValue(...)` path.

The effective conversion order is:

1. per-value `OpenHabBusMappingConfiguration` overrides
2. shared registry entries loaded from the configured `OpenHAB:TypeMappingFile` / `MappingsFolder`
3. built-in OpenHAB boolean and numeric families
4. generic typed parsing via `IValue.TryParseValue(...)`

This enables transparent overrides without hardcoding KNX-specific conversion rules. It also means item metadata such as `itemType` and `stateType` can be used to select the correct conversion path while preserving a clean separation between bus technology and value logic.

Important numeric behavior:

- floating-point literals such as `"0.0"` and `"1.0"` are normalized for boolean targets before generic parsing, so `0.0` maps to `false` and `1.0` maps to `true`
- integer-like floating values such as `"14.0"` are accepted for integer targets when the target type is integral and the value is within range, producing `14` for `byte`, `int`, and similar integer `IValue` types
- values that are not integral or are out of range fail the numeric fast path and fall back to the normal parsing/diagnostic behavior

Outbound formatting follows the same mapping layer: value writes can use boolean literal overrides, literal mapping rules, or configured unit conversion before the message is sent back to OpenHAB.

The configuration surface is intentionally simple:

```json
{
  "OpenHAB": {
    "MappingsFolder": "./config",
    "TypeMappingFile": "OpenHabTypeMapping.json"
  }
}
```

The shared file can contain per-item-type or per-state-type overrides, while individual values can still provide a local `OpenHabBusMappingConfiguration` for exceptional cases. This gives the project a clean override hierarchy without cross-integration coupling.

Example `OpenHabTypeMapping.json` entries for generated value types:

```json
{
  "mappings": [
    {
      "itemName": "OutdoorTemperature",
      "generatedValueType": "UnitsNet.Temperature",
      "generatedUnitQuantityName": "Temperature",
      "generatedUnitName": "DegreeCelsius",
      "generatedUnitSymbol": "°C"
    },
    {
      "itemType": "Number:Pressure",
      "generatedValueType": "double"
    },
    {
      "itemNamePattern": "^Room_.*_Temp$",
      "generatedValueType": "UnitsNet.Temperature"
    },
    {
      "itemTypePattern": "Number:.*Speed",
      "generatedValueType": "UnitsNet.Speed"
    }
  ]
}
```

Resolution precedence is: exact item name, item-name pattern, exact item type, then item-type pattern.

### Model value binding (generic, hybrid)

The runtime model is generated based on its configuration counterpart.
The configuration root is `HomeCompanion.Base.Model.CfgModel`, which is loaded as part of the regular app configuration mechanisms.
The runtime model root is `HomeCompanion.Base.Model.Model`, which is built from the configuration and can be extended with additional runtime entities.
Use its polymorphic extension points to add further model entities and/or configuration-backed runtime entities.

Obtain the runtime model root via DI:

```csharp
using HomeCompanion.Base.Model;
var modelProvider = serviceProvider.GetRequiredService<IModelProvider>();
var runtimeModelRoot = modelProvider.GetModel();
```

Runtime model entities can bind `IValue` references from their corresponding `CfgEntity` configuration without hardcoded binder logic.

Binding is performed by `ModelValueBinder` during startup after values are registered and before `InitModelReady` is signaled.

The binder scans the runtime model graph via reflection and processes every entity implementing `IConfigBackedModelEntity`:

- target properties: writable instance properties assignable to `IValue`
- source property resolution:
  - explicit via `[ModelValueBinding(SourceConfigPropertyName = ...)]`
  - fallback convention: `<TargetPropertyName>Reference`
- optional validation via attribute flags:
  - `RequireNumeric = true`
  - `RequiredValueType = typeof(...)`

Fail-fast behavior:

- invalid or unresolved references throw and fail startup
- non-assignable resolved value types throw
- missing explicit source properties throw

Example in runtime model entity:

```csharp
public class Shutter : ModelEntity, IConfigBackedModelEntity
{
    public CfgShutter Configuration { get; set; }

    [ModelValueBinding(SourceConfigPropertyName = nameof(CfgShutter.PositionValueReference), RequireNumeric = true)]
    public IValue? PositionValue { get; set; }

    [ModelValueBinding(SourceConfigPropertyName = nameof(CfgShutter.AngleValueReference), RequireNumeric = true)]
    public IValue? AngleValue { get; set; }

    CfgEntity IConfigBackedModelEntity.Configuration => Configuration;
}
```

Matching config properties:

```csharp
public class CfgShutter : CfgEntity
{
    public string? PositionValueReference { get; set; }
    public string? AngleValueReference { get; set; }
}
```

The value reference resolver accepts flexible formats and normalizes internally, including:

- `ContainerType[ContainerName]:ValueName`
- `ContainerType:ValueName`
- `ContainerType.ContainerName.ValueName`
- `ContainerType.ValueName`
- `ValueName`

### Logic property value binding

`ILogic` implementations can bind properties of type `IValue` / `IValue<T>` by attribute and/or configuration.

- attribute: `[ValueBinding("...")]` on a writable logic property
- config override: `HomeCompanion:LogicValueBindings` dictionary
  - key: `FullLogicTypeName.PropertyName` or `LogicTypeName.PropertyName`
  - value: value reference string in any supported resolver format
- precedence: configuration wins over attribute, and a warning is logged when both are present

This enables flexible runtime wiring while preserving explicit defaults in code.

### Units and quantities in logic code

`HomeCompanion.Base` references `UnitsNet`, so logic authors can depend on the base project and use `UnitsNet` directly without adding a second package reference.

```csharp
using UnitsNet;

public class TemperatureGuard : LogicBase
{
    public void Evaluate(float indoorTempCelsius)
    {
        var indoorTemp = Temperature.FromDegreesCelsius(indoorTempCelsius);
        if (indoorTemp > Temperature.FromDegreesCelsius(24.0))
        {
            // trigger logic
        }
    }
}
```

This is the default choice for physical quantities such as temperature, humidity, pressure, speed, and energy inside automation logic.

### Unit-aware values in containers and integrations

The framework supports two complementary patterns:

- **Scalar + unit metadata (default)**: use `IValue<double>` / `ValueBase<double>` with `Unit` metadata
- **Quantity-as-type (optional)**: use `IValue<Temperature>` / `ValueBase<Temperature>` for strongly typed quantity semantics

Example (scalar + unit metadata):

```csharp
using HomeCompanion.Values;

public sealed class ClimateValues : IValuesContainer
{
  public ValueBase<double> IndoorTemperature { get; } = new()
  {
    Name = "IndoorTemperature",
    Label = "Indoor temperature",
    Unit = new ValueUnitInfo("Temperature", "DegreeCelsius", "°C")
  };
}
```

The same setup can be done with type-safe UnitsNet enum helpers on `ValueBase`:

```csharp
using HomeCompanion.Values;
using UnitsNet.Units;

public sealed class ClimateValues : IValuesContainer
{
  public ValueBase<double> IndoorTemperature { get; } = new()
    .WithUnit(TemperatureUnit.DegreeCelsius, "°C");
}
```

Available helper APIs:

- `WithUnit(ValueUnitInfo)`
- `WithUnit<TUnit>(TUnit unit, string? unitSymbol = null)`
- `TrySetUnit<TUnit>(TUnit unit, string? unitSymbol = null)`
- `CreateUnitInfo<TUnit>(TUnit unit, string? unitSymbol = null)`
- `TryCreateUnitInfo<TUnit>(TUnit unit, out ValueUnitInfo unitInfo, string? unitSymbol = null)`

Recommendation:

- Use enum-based helpers when writing C# code to get compile-time guidance.
- Keep serialized configuration values in `ValueUnitInfo` string form (`QuantityName`/`UnitName`) for portability.

Example (quantity-as-type):

```csharp
using HomeCompanion.Values;
using UnitsNet;

public sealed class ClimateValues : IValuesContainer
{
  public ValueBase<Temperature> IndoorTemperature { get; } = new()
  {
    Name = "IndoorTemperature",
    Label = "Indoor temperature"
  };
}
```

Parsing and formatting notes:

- `TryParseValue("21.5")` on scalar+unit values interprets the number in the configured unit
- `TryParseValue("68 °F")` on a Celsius-configured scalar value parses and converts to Celsius
- `TryParseValue("21.5 °C")` on quantity-typed values returns the corresponding UnitsNet quantity
- `Format(...)` prefers bus formatter when available; otherwise uses unit-aware formatting fallback

Integration notes:

- KNX: decoded values are normalized for target value types; quantity values are unwrapped to scalar magnitudes for DPT encoding
- OpenHAB: inbound state strings flow through `IValue.TryParseValue(...)`; outbound writes include unit suffix for unit-aware scalar values
- MQTT: inbound raw/json-scalar values flow through `IValue.TryParseValue(...)`; raw outbound payloads include unit suffix for unit-aware scalar values

### Exposing logic parameters

Logic authors can expose editable values in the Web UI by decorating public properties with `ParameterAttribute` and returning them from an `IParametersContainer` implementation.

```csharp
public sealed class MyLogic : LogicBase, IParametersContainer
{
    [Parameter("Threshold", description: "Minimum temperature before action is triggered")]
    public int Threshold { get; set; } = 20;

    public IReadOnlyCollection<IParameter> Parameters => this.GetParametersFromAttributes().ToArray();
}
```

The property must be public and writable, and the type must be convertible from a string representation. Primitive types such as `bool`, `int`, `float`, and `string` work directly; custom types should implement `IParsable<T>` and `IFormattable`.

### Logic loading by environment

`ILogic` discovery can be restricted to specific host environments.
Filtering happens during registration, so disallowed logics are not registered,
not constructed, and not initialized.

- attribute: `[LoadInEnvironments("Development", "Offline")]` on a logic class
- configuration: `HomeCompanion:LogicEnvironmentRules` dictionary
  - key: `FullLogicTypeName` or `LogicTypeName`
  - value: string array of allowed environments
- matching: case-insensitive exact environment name
- precedence: attribute and configuration are merged by union
- default: when no rule is configured (attribute nor config), logic loads in all environments

Example:

```json
{
  "HomeCompanion": {
    "LogicEnvironmentRules": {
      "HomeCompanion.Local.Logics.HeatPump.HeatPumpControl": ["Production"],
      "SomeTestLogic": ["Development", "Offline"]
    }
  }
}
```

Environment name comes from the host environment (`ASPNETCORE_ENVIRONMENT`).
When a logic is skipped due to environment rules, startup emits an informational message to stderr.

To prevent loading at all, use an empty array in the config rule or an attribute with no arguments.

### Quartz job registration

Have `IJob` implementations register themselves with the scheduler via attribute:

```csharp
[RegisterQuartzJob("MyJobName", "MyAssemblyName")]
public class MyJob : IJob
{
    public Task Execute(IJobExecutionContext context)
    {
        // job logic here
    }
}
```

Use `RegisterQuartzJobAttribute.TryGetFromType<T>(out RegisterQuartzJobAttribute attribute)` to retrieve the attribute for a given job type and read its `JobName` and `AssemblyName` values.

See example implementation in `ShutterResetExternalOverrideJob`.

### Varia

#### Flags Enums

Use `CommaSeparatedFlagsEnumJsonConverter` for JSON serialization of flags enums as comma-separated strings instead of numeric values.

### Dependencies

The application uses the following main dependencies:

- .NET 10.0 for the main application, including
  - `Microsoft.Extensions.DependencyInjection`
  - `Microsoft.Extensions.Logging`
  - `Microsoft.Extensions.Options`
- `NUnit` for unit testing
- `Quartz` for scheduling recurring jobs
- `InfluxDB.Client` for InfluxDB v2 connectivity, dependency of `HomeCompanion.Integrations.Influx`
- `MailKit` for SMTP e-mail delivery
- `MQTTnet` for MQTT connectivity, dependency of `SRF.Network.Mqtt`
- `System.Reactive` for reactive extensions and observable event processing
- ...

- `SRF.Network` for KNX, OpenHAB and MQTT connectivity
- `SRF.Knx` libraries for KNX-specific functionality, including DPT encoding/decoding and ETS GA export parsing

The internal project dependencies are as follows:

```mermaid
graph TD
  LocalServer[HomeCompanion.Local.Server] --> Server[HomeCompanion.Server]
  LocalServer --> Core[HomeCompanion.Core]

  Tests[HomeCompanion.Tests] --> Server[HomeCompanion.Server]
  Tests --> Core[HomeCompanion.Core]
  Tests --> Base[HomeCompanion.Base]
  Tests --> Logics[HomeCompanion.Logics]
  Tests --> IntegrationsKnx[HomeCompanion.Integrations.Knx]

  Core --> Base
  Core --> Logics
  Core --> IntegrationsKnx
  Core --> IntegrationsAlerting[HomeCompanion.Integrations.Alerting]
  Core --> IntegrationsOpenHab[HomeCompanion.Integrations.OpenHab]
  Core --> IntegrationsMqtt[HomeCompanion.Integrations.Mqtt]

  Logics --> Base
  Logics --> IntegrationsKnx
  Logics --> IntegrationsOpenHab

  IntegrationsKnx --> Base
  IntegrationsKnx --> IntegrationsOpenHab

  IntegrationsOpenHab --> Base
  IntegrationsOpenHab --> Abstractions[HomeCompanion.Abstractions]

  Base --> Abstractions
```

## Development approach

### Testing modes

The following maturity approach is foreseen:

1. unit testing based on NUnit tests which must run offline without access to the home automation environment
2. manual integration testing in the real environment, yet on a separate instance of the application
3. diagnostic features built into the application based on `IDiagnostic`, running in either version, real or testing
4. production operation in the real environment on a separate instance of the application

The application supports to run multiple innstances in parallel at once on the same home automation environment. This allows to have a "testing mode" instance, which can be used for testing new logic modules or changes to existing ones without affecting the "production mode" instance, which is running the stable automation logic for the home. Reason is that there's rarely a test environment for home automation and hands-on testing / pilot operation happens in the real environment. Avoiding interference between stable/production and testing instances is realized by enabling/disabling logic modules via configuration in either system.

## Getting started

### Prerequisites

- .NET 10.0 SDK
- Access to a KNX system (optional, for KNX connectivity)
- Access to an OpenHAB instance (optional, for OpenHAB connectivity)
- Access to a MQTT broker (optional, for MQTT connectivity)
- Access to an InfluxDB v2 instance (optional, for InfluxDB connectivity)

### Installation

The local executable to run everything is `HomeCompanion.Local.Server`.
`HomeCompanion.Server` is a reusable server library consumed by `HomeCompanion.Local.Server` (and by custom thin-wrapper hosts).

1. Clone the repository: ...
2. Build the application: `dotnet build HomeCompanion.Local.slnx`
3. Configure the application (see Configuration section below)
4. Run for testing: `dotnet run --project <your local solution root>/Server/HomeCompanion.Local.Server.csproj`

### Consuming HomeCompanion.Server from a thin wrapper

Custom host applications can keep their startup code minimal by referencing `HomeCompanion.Server` and delegating server wiring through extension methods.

```csharp
using HomeCompanion.Abstractions;
using HomeCompanion.Core;
using HomeCompanion.Server;

var builder = WebApplication.CreateBuilder(args);

builder.AddHomeCompanionCore();
builder.Services.AddHomeCompanionServer(builder.Configuration);
builder.AddHomeCompanionServerUi();

var app = builder.Build();

await app.Services.GetRequiredService<IHomeCompanionLifeCycleSynchronization>()
  .SignalInitializationStageCompletedAsync(AppLifeCycleStage.PreBuild);
await app.Services.GetRequiredService<IHomeCompanionLifeCycleSynchronization>()
  .SignalInitializationStageCompletedAsync(AppLifeCycleStage.PreRun);

app.MapHomeCompanionServer();
app.MapHomeCompanionServerUi();

await app.RunAsync();
```

This keeps host applications focused on environment-specific concerns (systemd integration, logging, and deployment defaults) while reusing server middleware/MCP wiring from `HomeCompanion.Server`.

Important host wiring note for library hosts:

- UI files from `HomeCompanion.Server` are served from `_content/HomeCompanion.Server/*`
- Blazor framework bootstrap files are served from `/_framework/*`
- The executable host project must reference `Microsoft.AspNetCore.App.Internal.Assets` for the installed ASP.NET Core runtime version. This package supplies `blazor.web.js` and `blazor.server.js` as static web assets. Add it to the local host `.csproj` with `PrivateAssets="all"`:

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.AspNetCore.App.Internal.Assets"
                    Version="10.0.16"
                    PrivateAssets="all" />
</ItemGroup>
```

  Use the package version that matches the host's ASP.NET Core runtime. Without this package, Razor components and `_blazor/negotiate` may appear configured, but `/_framework/blazor.web.js` will return 404 and interactive buttons and live event updates will not work.
- In a host/library split, call `builder.AddHomeCompanionServerUi()` and `app.MapHomeCompanionServerUi()` in addition to `AddHomeCompanionServer`/`MapHomeCompanionServer`, otherwise routes like `/_framework/blazor.web.js` may not be generated and interactivity will fail
- `HomeCompanion.Local.Server` includes a minimal host-side Razor component (`Server/Components/FrameworkStaticAssetProbe.razor`) to keep host Razor static-web-assets discovery active in this split architecture

### Linux systemd service

For production on Linux, HomeCompanion is foreseen to run as a systemd service.

For local development, keep using normal console startup with `dotnet run` or `dotnet watch`.
The server only enables systemd-specific host behavior when it is actually started by systemd.

1. Publish the local host to `/opt/homecompanion` using the full publish output (do not copy only the DLL; the folder must also contain the generated static web assets and runtime metadata).

1. Create the runtime user and directories:

```bash
sudo bash deploy/systemd/setup-homecompanion-user.sh
```

1. Install service files:

```bash
sudo cp deploy/systemd/homecompanion.service /etc/systemd/system/homecompanion.service
sudo cp deploy/systemd/homecompanion.env /etc/homecompanion/homecompanion.env
```

1. Reload and start service:

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now homecompanion.service
```

1. Inspect state and logs:

```bash
sudo systemctl status homecompanion.service
sudo journalctl -u homecompanion.service -f
```

### HTTPS and host binding

If the app redirects from HTTP to HTTPS but the HTTPS connection fails, the usual cause is that Kestrel is only bound for HTTP and has no certificate-backed HTTPS endpoint configured.

For this repository, put the TLS endpoint and host filtering in `/etc/HomeCompanion.json` on the server. Keep `/etc/homecompanion/homecompanion.env` for process-level environment settings such as `ASPNETCORE_URLS`.

Example `/etc/HomeCompanion.json`:

```json
{
  "AllowedHosts": "localhost;myhost.mydomain",
  "Kestrel": {
    "Endpoints": {
      "Https": {
        "Url": "https://0.0.0.0:8118",
        "Certificate": {
          "Path": "/etc/ssl/homecompanion/homecompanion.pfx",
          "Password": "change-me"
        }
      }
    }
  }
}
```

In this setup:

- `AllowedHosts` allows both local access and the public host name.
- `https://0.0.0.0:8118` makes Kestrel listen on port `8118` on all interfaces.
- The certificate file must be a PFX that the service user can read.
- If you prefer to terminate TLS in a reverse proxy, configure the certificate there instead and let HomeCompanion listen on HTTP behind it.

### Configuration

HomeCompanion reads configuration from the normal ASP.NET Core sources and additionally from these optional JSON files:

- `/etc/HomeCompanion.json` for system-wide defaults
- `/etc/homecompanion/HomeCompanion.json` as an alternative system-wide location
- `~/.config/HomeCompanion.json` (or `$XDG_CONFIG_HOME/HomeCompanion.json`) for per-user overrides on Linux
- all top-level `*.json` files in `/etc/homecompanion` (alphabetical order)
- all top-level `*.json` files in `$XDG_CONFIG_HOME/homecompanion` and `~/.config/homecompanion` (alphabetical order)
- all top-level `*.json` files in local `../Config` relative to the host content root (for `HomeCompanion.Local/Server`, this is `HomeCompanion.Local/Config`)
- all top-level `*.json` files in directories configured via `HomeCompanion:ConfigDirectory` and `HomeCompanion:ConfigDirectories`

Those files are loaded after `appsettings.json` and `appsettings.{Environment}.json`, but before environment variables. In practice this means:

- repository defaults live in the local host project's `appsettings.json` (`Server/HomeCompanion.Local.Server.csproj`)
- machine-specific settings belong in `/etc/HomeCompanion.json`
- user-specific or development overrides belong in `~/.config/HomeCompanion.json`
- workspace-local development defaults can go to `HomeCompanion.Local/Config/*.json`
- modular split configuration can be placed in `/etc/homecompanion/*.json` and `~/.config/homecompanion/*.json`
- environment variables still have the highest precedence

To switch between environments/apps without changing code, set one or more extra config directories:

```json
{
  "HomeCompanion": {
    "ConfigDirectory": "/opt/myapp/config",
    "ConfigDirectories": [
      "../Config",
      "/etc/homecompanion",
      "/etc/myapp"
    ]
  }
}
```

Relative paths in `ConfigDirectory` and `ConfigDirectories` are resolved against the host content root.

When multiple files in a config directory define the same key, alphabetical ordering is used and the lexicographically later filename wins.

For a KNX/IP Routing setup, a minimal user configuration can look like this:

```json
{
  "Knx": {
    "ConnectionString": "Type=IpRouting;KnxAddress=1.1.10;LocalIpAddress=192.168.200.0/24",
    "EtsGAExportFile": "/path/to/GroupAddresses.xml",
    "KnxMasterFolder": "/path/to/knx-master",
    "KnxDomainConfigFile": "/path/to/KnxDomainConfig.json"
  }
}
```

Notes for KNX configuration:

- `Knx:ConnectionString` uses Falcon-style `key=value` pairs separated by `;` or `,`.
- `Knx:System:KnxMasterFolder` must point to a folder containing `knx_master.xml` installed with ETS on the target system. `SRF.Knx.Config` no longer copies this file into application build outputs.
- `KnxAddress` sets the local KNX individual address used in outbound cEMI frames.
- `LocalIpAddress` selects the local network interface for KNX multicast. This is useful on hosts with multiple NICs where the default multicast route would otherwise use the wrong interface.
- `LocalIpAddress` accepts an exact host IP, a subnet base address, or CIDR notation. Examples: `192.168.200.23`, `192.168.200.0`, `192.168.200.0/24`, `fd00:1234::/64`.
- If multiple interfaces match the same subnet hint, Ethernet is preferred over Wi-Fi.
- If `LocalIpAddress` is omitted, HomeCompanion uses the operating system's default multicast interface.
- Use `SRF.Network.Cli` functionality to generate `KnxDomainConfigFile` from ETS GA export files. See command and option `kc -hc` for details.

The UDP multicast settings for KNX/IP Routing default to the standard multicast endpoint and usually do not need to be configured explicitly:

```json
{
  "Knx": {
    "Connections": {
      "default": {
        "MulticastAddress": "224.0.23.12",
        "Port": 3671
      }
    }
  }
}
```

Use `Knx:Connections` when you need to override UDP defaults per connection or connect to multiple KNX/IP Routing segments. If `Knx:Connections` is omitted, HomeCompanion registers a single connection named `default` and falls back to the library defaults for KNX/IP Routing.

### MQTT configuration

MQTT brokers are configured under `Mqtt:Brokers`. Each configured broker creates one MQTT connectivity provider instance and one keyed `IMqttBrokerConnection`.

```json
{
  "Mqtt": {
    "Brokers": {
      "main": {
        "Connection": {
          "Host": "mqtt-main.local",
          "ClientID": "homecompanion-main",
          "UseTls": true,
          "User": "hc",
          "Pass": "***"
        },
        "Subscriptions": [
          "home/+/+/state",
          "home/events/#"
        ]
      }
    }
  }
}
```

`Subscriptions` are high-level ingress filters. The value-level routing is still defined explicitly on `IValue.BusMappings` via `MqttBusEndpointMapping`.

Example mapping, which can be added to a value's `BusMappings` collection:

```csharp
BusMappings = {
  [MqttBusEndpointMapping.GetBusId("main")] = new MqttBusEndpointMapping(
      brokerName: "main",
      stateTopicFilter: "home/living/temperature/state",
      commandTopic: "home/living/temperature/cmd")
  {
      Communication = BusCommunication.Receive | BusCommunication.Transmit,
      Config = new MqttBusMappingConfiguration
      {
          PayloadFormat = MqttPayloadFormat.JsonScalar,
          Qos = 1,
          Retain = false
      }
  }
}
```

See [Integrations.Mqtt/README.md](Integrations.Mqtt/README.md) for the MQTT-specific behavior and mapping options.

### Alerting configuration

Alerting is configured under `Alerting`.

The alerting integration supports:

- fire-and-forget alerts
- named alerts with status lifecycle (`Monitoring`, `Alert`, `Acknowledged`, `Disabled`)
- severity based path routing
- push-message delivery via keyed MQTT broker connections
- e-mail delivery via SMTP (MailKit)
- warning e-mail fallback to push-message route when configured

Example configuration:

```json
{
  "Alerting": {
    "Enable": true,
    "SeverityRouting": {
      "Info": ["Email"],
      "Warning": ["Email"],
      "Critical": ["PushMessage"],
      "Emergency": ["PushMessage", "Email"]
    },
    "Fallbacks": {
      "WarningEmailToCriticalPushMessage": true
    },
    "PushMessage": {
      "Broker": "main",
      "Topic": "homecompanion/alerts/critical",
      "Qos": 1,
      "Retain": false,
      "ContentType": "application/json",
      "PublishResultTimeoutMs": 5000
    },
    "Email": {
      "WarningRecipients": [
        "ops@example.org",
        "home@example.org"
      ],
      "Smtp": {
        "Host": "smtp.example.org",
        "Port": 587,
        "UseStartTls": true,
        "User": "alerts@example.org",
        "Password": "***",
        "From": "alerts@example.org"
      },
      "Templates": {
        "WarningSubject": "[HomeCompanion] Warning: {AlertKey}",
        "InfoSubject": "[HomeCompanion] Info",
        "CriticalSubject": "[HomeCompanion] Critical: {AlertKey}",
        "Body": "Severity: {Severity}\\nAlertKey: {AlertKey}\\nMessage: {MessageShort}\\nDetails: {MessageLong}\\nCorrelationId: {CorrelationId}\\nMetadata:\\n{Metadata}"
      }
    },
    "NamedAlerts": {
      "PersistState": true,
      "DefaultReminderInterval": "00:15:00",
      "PerSeverityReminderInterval": {
        "Warning": "00:30:00",
        "Critical": "00:10:00",
        "Emergency": "00:05:00"
      }
    }
  }
}
```

See [Integrations.Alerting/README.md](Integrations.Alerting/README.md) for alerting behavior, placeholders, and named-alert details.

### Influx internal signals configuration

Internal signal persistence to InfluxDB OSS v2 is configured under `Influx`:

```json
{
  "Influx": {
    "Url": "http://influxdb.local:8086",
    "Organization": "home",
    "Token": "***",
    "DefaultBucket": "homecompanion-internal",
    "FlushIntervalSeconds": 10,
    "MaxQueueSize": 500,
    "RetryCount": 3,
    "RetryDelaySeconds": 2
  }
}
```

Behavior summary:

- Measurements are enqueued and flushed in bulk either when the flush interval elapses, when the queue reaches `MaxQueueSize`, or during shutdown drain.
- `DefaultBucket` is used unless a measurement sets `BucketOverride`.
- Writes use a singleton InfluxDB client from `InfluxDB.Client`.

Extension activation note:

- The Influx implementation is an extension assembly (`HomeCompanion.Integrations.Influx`).
- Ensure the DLL is present in the app output directory or in the configured `HomeCompanion:ExtensionsPath` so extension discovery can load and register it.

See [Integrations.Influx/README.md](Integrations.Influx/README.md) for integration-specific API and usage details.

If you have a `HomeCompanion.Local.Server` host, you can also reference the `HomeCompanion.Integrations.Influx` project directly to get the DLL in the output folder without needing to copy it manually. This is useful for local development and testing. So far there's no separate package published for the Influx integration.

### Razor pages in public and extension assemblies

Extensions and public projects may provide routable Blazor pages without copying `.razor` files into the local executable host. The mechanism is:

- build the public UI project or extension as `Microsoft.NET.Sdk.Razor`;
- add an `IHomeCompanionBlazorPages` marker implementation in the assembly;
- place `@page` components directly in the public project, with `@rendermode InteractiveServer` and a project `_Imports.razor` when needed;
- register navigation metadata through `IExtensionRegistration` and `HomeCompanionPageRegistrationOptions`;
- let `HomeCompanionPageRegistry` discover marked assemblies dynamically for both the Blazor `Router` and ASP.NET Core endpoint mapping.

The executable host remains responsible for `AddRazorComponents`, `MapStaticAssets`, and `MapRazorComponents<App>()`; public page assemblies must not duplicate route templates or provide host wrapper pages. A local host should also project-reference the public RCL so its assembly and static assets are present in the output.

See [Razor pages in public projects](docs/Razor%20pages%20in%20public%20projects.md) for the complete contract, examples, discovery behavior, route-collision rules, and local-host setup.

Important static asset note for library hosts:

- UI files from `HomeCompanion.Server` are served from `_content/HomeCompanion.Server/*`
