# Specification: Internal .NET MeteoSchweiz STAC Forecast Provider (Single-PLZ)

Spec for the extension of `HomeCompanion.Logics.MeteoSchweiz` to provide a typed internal .NET interface for retrieving the upcoming **3 days (72 hours)** of hourly **sunshine duration**, **global radiation**, **diffuse radiation**, **precipitation**, and **air temperature** for a **single configured Swiss postal code (PLZ)** directly from MeteoSchweiz Open Data (`ch.meteoschweiz.ogd-local-forecasting`).

This spec yet needs to be updated such that it matches existing code and HomeCompanion framework conventions. It is intended to be used as a reference for implementing the `IForecastProvider` and related classes. Its initial draft below was created purely based on publicly available information about MeteoSchweiz Open Data and STAC, without any knowledge of the existing codebase.

## 1. Scope & Non-Goals
- **Goal:** Provide an in-process .NET library/module exposing a typed internal C# interface for retrieving the upcoming **3 days (72 hours)** of hourly **sunshine duration**, **global radiation**, **diffuse radiation**, **precipitation**, and **air temperature** for a **single configured Swiss postal code (PLZ)** directly from MeteoSchweiz Open Data (`ch.meteoschweiz.ogd-local-forecasting`).
- **PLZ Scoping:** The ingestion pipeline filters downloaded CSV streams exclusively to the configured `Plz`. Because all downstream calls relate only to that PLZ, the public .NET interface does **not** require callers to pass a point ID or PLZ.
- **Update Triggers:**
  1. **On-demand pull** via `IForecastProvider` (with in-memory caching, cooldown, and single-flight deduplication).
  2. **Scheduled background pull** via a **Quartz.NET** job driven by a configurable cron expression.
- **Non-Goals:** No HTTP controllers, Minimal APIs, gRPC endpoints, or external authentication layers.

## 2. Upstream Data Contract (MeteoSchweiz STAC)
- **STAC Collection:** `ch.meteoschweiz.ogd-local-forecasting` (`https://data.geo.admin.ch/api/stac/v1/collections/ch.meteoschweiz.ogd-local-forecasting`)
- **Point Identity:** Match rows strictly by `point_type_id = 2` (PostalCode) **and** `point_id = {Plz}`. Filtering on `point_id` alone is unsafe because IDs can collide with weather stations (`1`) or mountain POIs (`3`).
- **Encoding & Delimiter:** CSV files are **ISO-8859-1 (`Encoding.Latin1`)**, semicolon-delimited (`;`).
- **Timestamps:** UTC in format `YYYYMMDDHHMM` (e.g., `202701010800`). Stored as `DateTimeOffset` (UTC) and optionally projected to `TimeZoneId` (`Europe/Zurich`) for display.
- **File Size & Streaming:** Hourly CSV assets can reach ~33 MB each. Responses **must** be streamed (`HttpCompletionOption.ResponseHeadersRead`) and filtered on the fly so only rows matching the configured PLZ and 72-hour window are materialized.
- **Target Hourly Parameters** *(confirm exact hourly precipitation code against `ogd-local-forecasting_meta_parameters.csv` or the live STAC asset list)*:

| Parameter Code | Description | Unit | Semantics |
| :--- | :--- | :--- | :--- |
| `sre000h0` | Sunshine duration | minutes (`min`) | Hourly total |
| `gre000h0` | Global radiation | $\text{W/m}^2$ | Hourly mean |
| `ods000h0` | Diffuse radiation | $\text{W/m}^2$ | Hourly mean |
| `rre150h0` *(verify)* | Precipitation | $\text{mm}$ | Hourly total |
| `tre200h0` | Air temperature (2 m) | $^\circ\text{C}$ | Hourly mean / instantaneous |

## 3. Public .NET Interfaces & Models

```csharp
namespace MeteoSchweiz.Forecasting;

public sealed record HourlyForecastPoint(
    DateTimeOffset TimestampUtc,
    DateTimeOffset TimestampLocal,
    double? SunshineMinutes,       // sre000h0
    double? GlobalRadiationWm2,      // gre000h0
    double? DiffuseRadiationWm2,     // ods000h0
    double? PrecipitationMm,         // rre150h0 (verify code)
    double? TemperatureCelsius       // tre200h0
);

public sealed record ForecastSnapshot(
    string Plz,
    string? StacItemId,
    DateTimeOffset RetrievedAtUtc,
    DateTimeOffset? SourceUpdatedAtUtc,
    IReadOnlyList<HourlyForecastPoint> Hours // Window: [now, now + 72h]
);

public sealed record ForecastRefreshResult(
    bool Executed,
    bool Updated,
    string TriggerSource,
    string? StacItemId,
    DateTimeOffset CompletedAtUtc,
    IReadOnlyList<string> Warnings
);

public interface IForecastProvider
{
    /// <summary>
    /// Returns the cached 72-hour hourly forecast for the configured PLZ.
    /// When forceRefresh is true (or cache is empty/stale), triggers a refresh
    /// subject to single-flight locking and MinPollInterval cooldown.
    /// </summary>
    Task<ForecastSnapshot> GetForecastAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Polls STAC and refreshes the snapshot for the configured PLZ.
    /// Safe to invoke concurrently from callers and Quartz.NET (single-flight).
    /// </summary>
    Task<ForecastRefreshResult> RefreshAsync(
        string triggerSource = "OnDemand",
        bool force = false,
        CancellationToken cancellationToken = default);
}

public interface IForecastUpdateNotifier
{
    IObservable<ForecastSnapshot> Updates { get; }
}
```

## 4. Configuration (`IOptions<MeteoSchweizForecastOptions>`)

```csharp
public sealed class MeteoSchweizForecastOptions
{
    public Uri StacCollectionUri { get; init; } =
        new("https://data.geo.admin.ch/api/stac/v1/collections/ch.meteoschweiz.ogd-local-forecasting");

    /// <summary>
    /// The single Swiss postal code (e.g., "7031") all downloaded data is filtered to.
    /// </summary>
    public required string Plz { get; init; }

    public int HorizonHours { get; init; } = 72;
    public TimeSpan CacheTtl { get; init; } = TimeSpan.FromMinutes(45);
    public TimeSpan MinPollInterval { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan HttpTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Quartz.NET cron expression, e.g. "0 15 5,11,17,23 * * ?"
    /// </summary>
    public string RefreshCronSchedule { get; init; } = "0 15 5,11,17,23 * * ?";
    public string TimeZoneId { get; init; } = "Europe/Zurich";
}
```

## 5. Ingestion, Filtering & Concurrency Rules
1. **STAC Resolution:** Query the latest STAC item via a typed `HttpClient` (with Polly / `Microsoft.Extensions.Http.Resilience` exponential backoff). Resolve asset `href`s for the required hourly parameters and track `ETag` / `Last-Modified` / item `id` per parameter to skip unchanged downloads.
2. **PLZ Streaming Filter:** Stream each CSV response via `StreamReader(stream, Encoding.Latin1)`. Discard all rows immediately unless `point_type_id == 2`, `point_id == options.Plz`, and `timestampUtc` falls within `[utcNow - 1h, utcNow + HorizonHours]`. Treat empty strings or sentinel tokens (e.g., `-`, `NaN`) as `null`.
3. **Single-Flight Refresh:** Guard `RefreshAsync` with a `SemaphoreSlim(1, 1)` so concurrent `GetForecastAsync(forceRefresh: true)` calls and Quartz.NET triggers coalesce into one download.
4. **Atomic Snapshot Swap & Partial Failures:** Merge all parameters by `TimestampUtc` into an immutable `ForecastSnapshot` and swap it atomically. If a single parameter CSV fails transiently, retain the previous valid values for that parameter and record a warning in `ForecastRefreshResult.Warnings`.
5. **Time Normalization:** Store and merge strictly in UTC (`DateTimeOffset`). Populate `TimestampLocal` using `TimeZoneInfo.FindSystemTimeZoneById(options.TimeZoneId)` so CET/CEST DST transitions remain accurate.

## 6. Quartz.NET Integration
- Implement `ForecastRefreshJob : IJob` decorated with `[DisallowConcurrentExecution]`, resolving `IForecastProvider` and calling `RefreshAsync("Quartz", force: false, context.CancellationToken)`.
- Register with `AddQuartz(...)` and `AddQuartzHostedService(o => o.WaitForJobsToComplete = true)`.
- Configure the cron trigger with `.WithCronSchedule(opts.RefreshCronSchedule, x => x.InTimeZone(TimeZoneInfo.FindSystemTimeZoneById(opts.TimeZoneId)))`.
- Optionally add a one-time startup trigger (`StartNow()`) to warm the cache immediately on host start.

## 7. DI Registration & Verification Checklist
- Expose `IServiceCollection AddMeteoSchweizForecasting(this IServiceCollection services, IConfiguration configuration)` validating `Plz` (4-digit numeric string), `RefreshCronSchedule`, and `TimeZoneId` at startup.
- **Unit & Integration Tests:**
  - Latin1 decoding, semicolon parsing, missing-value sentinels (`-`, `NaN`, empty), and `YYYYMMDDHHMM` UTC-to-local conversion.
  - Strict filtering by `(point_type_id = 2, point_id = Plz)` ensuring non-PLZ entries with the same ID are ignored.
  - Single-flight coalescing under concurrent `RefreshAsync` calls and `MinPollInterval` debouncing.
  - 72-hour window trimming and Quartz.NET cron schedule evaluation across CET/CEST DST transitions.