# Razor Pages in Public Projects

## Problem

Libraries like `HomeCompanion.Local/HomeCompanion/Integrations.Sonos` contain Razor pages that need to be discoverable and routable in a local host Blazor Web App, like `HomeCompanion.Local/Server`.

How can those be dynamically discovered and routed without having to copy the `.razor` files into the local host project?

The marker interface `IHomeCompanionBlazorPages` is used to identify public projects that contain routable Razor pages. The host application can then use reflection to find all assemblies that implement this interface and register them for routing.

## Razor setup details

To make routable Razor components (`.razor` files with `@page`) from external/public projects compile, get discovered, and route properly in an Interactive Server Blazor Web App, configure four things cleanly across your project files, `Program.cs`, and `Routes.razor`.

When hosting `HomeCompanion.Server`, prefer the dedicated helpers in the executable host startup:

- `builder.AddHomeCompanionServerUi()`
- `app.MapHomeCompanionServerUi()`

These wrap the required `AddRazorComponents`/`MapStaticAssets`/`MapRazorComponents` calls and ensure extension page assemblies from `IHomeCompanionPageRegistry` are included.

The executable host project must also reference the framework asset package for the ASP.NET Core runtime it uses:

```xml
<PackageReference Include="Microsoft.AspNetCore.App.Internal.Assets"
                  Version="10.0.16"
                  PrivateAssets="all" />
```

This package supplies the Blazor framework bootstrap scripts as static web assets, including `/_framework/blazor.web.js` and `/_framework/blazor.server.js`. Match the package version to the installed ASP.NET Core runtime. Missing framework assets produce a 404 for `/_framework/blazor.web.js`; pages then render as static HTML and `@onclick` handlers, forms, modal buttons, and live event subscriptions have no active server circuit.

---

### 1. Build Public UI Projects as Razor Class Libraries (RCL)

Ensure each public project that holds `.razor` pages or components uses the Razor SDK so `.razor` files compile into component classes and static assets (`wwwroot`, scoped CSS, `.razor.js`) are packaged properly:

```xml
<Project Sdk="Microsoft.NET.Sdk.Razor">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>

```

Then add a `<ProjectReference>` from the local server host app to each public UI project. Do not rely on runtime assembly loading alone unless you also wire up assembly discovery—standard project references guarantee build order and compile-time discovery.

---

### 2. Register Assemblies for Both Static SSR and Interactive Routing

In a Blazor Web App using Interactive Server, routing happens in two places:

1. **Endpoint / Static SSR discovery** in `Program.cs` via `AddAdditionalAssemblies(...)`.
2. **Blazor `Router` component** in `Routes.razor` via `AdditionalAssemblies` (needed for interactive navigation and circuits).

In `Program.cs`:

```csharp
using System.Reflection;

var additionalAssemblies = new Assembly[]
{
    typeof(PublicModuleA.Pages.PublicDashboard).Assembly,
    typeof(PublicModuleB.Pages.PublicSettings).Assembly
};

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

app.UseStaticFiles();
app.MapStaticAssets();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(additionalAssemblies);

app.Run();

```

In `Routes.razor`:

```razor
<Router AppAssembly="typeof(Program).Assembly"
        AdditionalAssemblies="AdditionalAssemblies">
    <Found Context="routeData">
        <RouteView RouteData="routeData" DefaultLayout="typeof(Layout.MainLayout)" />
        <FocusOnNavigate RouteData="routeData" Selector="h1" />
    </Found>
</Router>

@code {
    private static readonly System.Reflection.Assembly[] AdditionalAssemblies =
    [
        typeof(PublicModuleA.Pages.PublicDashboard).Assembly,
        typeof(PublicModuleB.Pages.PublicSettings).Assembly
    ];
}

```

If you have many public UI assemblies, you can define a shared marker interface or public marker class in each public UI project and collect `typeof(TMarker).Assembly` into a shared array/list so `Program.cs` and `Routes.razor` stay in sync.

---

### 3. Configure Render Modes and Imports in Public Projects

* **Render mode:** Put `@rendermode InteractiveServer` on routable pages in the public project, or apply the render mode at the component/layout level. If a page is not marked interactive (or wrapped in an interactive boundary), it will render as static SSR without an active SignalR circuit.
* **Namespaces (`_Imports.razor`):** Add `@using` directives for shared components, models, and core services in each public project's `_Imports.razor`. Remember `_Imports.razor` only applies to `.razor` files—`.cs` files (such as code-behind partial classes) still need normal C# `using` statements.
* **Services (DI):** Register any services required by public Razor pages in the **local server app's** `Program.cs` (`builder.Services...`). If a public page injects a service that is only registered in a local project or missing from the DI container, routing to that page will throw a DI resolution error at runtime.

---

### 4. Watch Out for Route Collisions and Static Assets

* **Route conflicts:** `@page "/..."` attributes across the local server app and all public RCLs share a single route table. Duplicate route templates will fail or match unpredictably—prefix or scope public routes clearly (for example, `/public/...`).
* **Static files & CSS isolation:** Assets in a public RCL's `wwwroot` are served under `/_content/{AssemblyName}/...`. Scoped CSS (`Component.razor.css`) is bundled automatically when the RCL builds, provided the host layout includes the generated stylesheet (`{HostAssemblyName}.styles.css`).

## Additional setup notes

These are additional notes and clarifications regarding the setup and configuration of Razor pages in public projects.

### Common pitfalls

1. **Forgetting `@rendermode InteractiveServer`:** Ensure all interactive pages have this directive; otherwise, they may not function correctly in an Interactive Server Blazor Web App.
1. **Missing `_Imports.razor`:** This file is crucial for defining namespaces and Razor using directives. Without it, event handling attributes such as `@onclick` can render as literal HTML text.
1. **Missing service registration:** Register services required by public Razor pages through the extension's `IExtensionRegistration`, not ad hoc static initialization or runtime component construction.
1. **Route conflicts:** Do not declare the same `@page` template in both a public RCL and a local host wrapper. Prefer unique, extension-scoped routes.
1. **Static asset handling:** Assets in a public RCL's `wwwroot` are served under `/_content/{AssemblyName}/...`. Ensure the host layout includes generated stylesheets for scoped CSS.

### Advanced configurations

* **Customizing the Blazor router:** Customize `Routes.razor` only for host-level behavior such as `NotFoundPage`; do not add public route wrappers.
* **Multiple public projects:** Give each public RCL its own `IHomeCompanionBlazorPages` marker implementation. Discovery will collect all marked assemblies dynamically.
* **Integration with other frameworks:** Configure authentication, authorization, middleware, and framework-specific services in the executable host while keeping public component behavior and route ownership in the RCL.

By following these guidelines and being aware of the common pitfalls, you can successfully set up and manage Razor pages in public projects, ensuring they are discoverable and routable in your local host Blazor Web App.

## Public project checklist

To ensure your public project is correctly set up for routing Razor pages, follow this checklist:

1. Reference `Microsoft.AspNetCore.App.Internal.Assets` from the executable local host project, using a version matching the ASP.NET Core runtime, with `PrivateAssets="all"`. This is required to serve `/_framework/blazor.web.js` and establish interactive server circuits.
1. Keep routable components in the RCL and add `@page` directly to the public component. Do not add local host wrapper components.
1. Add `@rendermode InteractiveServer` to interactive pages.
1. Add an `_Imports.razor` file containing the Razor namespaces required by all components in the project. In particular, include `Microsoft.AspNetCore.Components` and `Microsoft.AspNetCore.Components.Web` so directives such as `@onclick` compile correctly.
1. Register navigation metadata through `IExtensionRegistration` using `HomeCompanionPageRegistrationOptions`:

```csharp
public void Register(IServiceCollection services, IConfiguration configuration)
{
    services.AddHomeCompanionBlazorPages(options =>
    {
        options.AddRoutableAssembly(typeof(PublicModuleA.Pages.PublicDashboard).Assembly);
        options.AddRoutableAssembly(typeof(PublicModuleB.Pages.PublicSettings).Assembly);
    });
}
```

### Route rules

When defining routes for your Razor pages, adhere to these rules:

* Every routable template, including host and public RCL templates, shares one ASP.NET Core route table.
* The same route template must not be declared in both a host component and a public RCL component.
* Route names should be unique and extension-scoped where practical.
* Public interactive pages must render a server circuit; `@rendermode InteractiveServer` is required unless an equivalent interactive boundary is deliberately configured at the host level.
* Razor event attributes must compile from a valid RCL `_Imports.razor`. Literal `@onclick` text in served HTML indicates that the RCL Razor source was not compiled into Blazor event handling.
* Public pages shall inject services registered through the normal extension registration flow rather than creating or caching runtime state during registration.
* Static assets from an RCL are served under `/_content/{AssemblyName}/` and scoped CSS is bundled with the RCL and host styles as defined by ASP.NET Core.