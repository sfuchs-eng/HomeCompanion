# HomeCompanion.Server

Reusable ASP.NET Core server library for HomeCompanion.

This project contains:

- Blazor components and pages
- MCP endpoint mapping
- Server-specific service registration helpers

Host applications should call:

- `services.AddHomeCompanionServer(configuration)`
- `app.MapHomeCompanionServer()`
- `builder.AddHomeCompanionServerUi()`
- `app.MapHomeCompanionServerUi()`

## Quartz integration

`HomeCompanion.Server` registers Quartz and Quartz hosted-service lifecycle when
`services.AddHomeCompanionServer(configuration)` is used.

This enables:

- `ILogic` modules to inject and use `ISchedulerFactory`
- extensions to register Quartz jobs/triggers via DI and configuration
- JSON-driven Quartz setup via standard `IConfiguration` section `Quartz`
- extension-level scheduler bootstrap via `HomeCompanion.Base.Quartz.IQuartzSchedulerConfigurator`

### Configuration sections

- `Quartz`:
	- standard Quartz properties and options (IConfiguration integration)
	- can be supplied through any loaded JSON source (for example `appsettings*.json`, `/etc/HomeCompanion.json`, user config files)
- `HomeCompanion:QuartzFileStore`:
	- HomeCompanion-specific toggle/options for SQLite file-store persistence

Example:

```json
{
	"Quartz": {
		"quartz.scheduler.instanceName": "HomeCompanionScheduler",
		"quartz.scheduler.instanceId": "AUTO"
	},
	"HomeCompanion": {
		"QuartzFileStore": {
			"EnableFileStore": true,
			"StoreFilePath": "state/quartz/quartz-store.db",
			"PerformSchemaValidation": true,
			"WaitForJobsToComplete": true
		}
	}
}
```

### Extension pattern

Extensions can use their `IExtensionRegistration` to add Quartz jobs/triggers, for example by:

- registering job types in DI,
- configuring `QuartzOptions` and/or adding jobs/triggers through Quartz DI APIs,
- relying on `HomeCompanion.Server` to host scheduler lifecycle.

For extension authors that depend on `HomeCompanion.Base`, implement
`IQuartzSchedulerConfigurator` and register it in DI. `HomeCompanion.Server`
executes all configurators on startup after Quartz is available.

Example:

```csharp
using HomeCompanion.Base.Quartz;
using Quartz;

public sealed class MyQuartzConfigurator : IQuartzSchedulerConfigurator
{
	public async ValueTask ConfigureAsync(IScheduler scheduler, CancellationToken cancellationToken = default)
	{
		var jobKey = new JobKey("example-job", "extensions");

		await scheduler.AddJob(
			JobBuilder.Create<ExampleJob>().WithIdentity(jobKey).Build(),
			replace: true,
			cancellationToken: cancellationToken);

		await scheduler.ScheduleJob(
			TriggerBuilder.Create()
				.WithIdentity("example-trigger", "extensions")
				.ForJob(jobKey)
				.WithCronSchedule("0 0/5 * * * ?")
				.Build(),
			cancellationToken);
	}
}
```

## Static asset hosting contract

`HomeCompanion.Server` is a reusable library and contains the UI static assets (including `_content/HomeCompanion.Server/*`).

The executable host must also reference the ASP.NET Core internal framework assets package matching the installed runtime. This makes `blazor.web.js` and `blazor.server.js` available below `/_framework/*`:

```xml
<PackageReference Include="Microsoft.AspNetCore.App.Internal.Assets"
                  Version="10.0.16"
                  PrivateAssets="all" />
```

Choose the package version matching the host runtime (for example, `10.0.16` for ASP.NET Core 10.0.16). The reference is build/discovery-time infrastructure and should use `PrivateAssets="all"`.

Without this package, Razor component endpoints and `_blazor/negotiate` may work while `/_framework/blazor.web.js` returns 404, leaving interactive Server pages as non-responsive static HTML.

To correctly serve all UI assets, including Blazor framework files like `/_framework/blazor.web.js`, call the dedicated helper methods from the executable host:

- `builder.AddHomeCompanionServerUi()`
- `app.MapHomeCompanionServerUi()`

Equivalent manual wiring remains valid:

- `services.AddRazorComponents().AddInteractiveServerComponents()`
- `app.MapStaticAssets()`
- `app.MapRazorComponents<App>().AddInteractiveServerRenderMode().AddAdditionalAssemblies(...)`

`app.MapHomeCompanionServer()` configures middleware and MCP endpoints, but it intentionally does not map Razor component endpoints or static web assets.

## Extension Razor pages

Public extension assemblies may contribute routable pages directly as Razor class libraries. They mark the assembly with `IHomeCompanionBlazorPages`, contribute `@page` components and `_Imports.razor`, and register page navigation metadata through `IExtensionRegistration`.

The executable host uses `IHomeCompanionPageRegistry` to add discovered assemblies to both interactive routing and ASP.NET Core endpoint mapping. A host must not create duplicate route wrapper pages for public RCL routes.

See [Razor pages in public projects](../docs/Razor%20pages%20in%20public%20projects.md) for the complete implementation contract.
