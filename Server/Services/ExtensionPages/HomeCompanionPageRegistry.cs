using System.Reflection;
using HomeCompanion.Abstractions.Extensions;
using HomeCompanion.Extensions;
using Microsoft.Extensions.Options;

namespace HomeCompanion.Server;

public sealed class HomeCompanionPageRegistry(IOptions<HomeCompanionPageRegistrationOptions> options) : IHomeCompanionPageRegistry
{
    private readonly List<HomeCompanionPageDescriptor> _pages = [.. options.Value.Pages];
    private readonly HashSet<Assembly> _assemblies = [.. options.Value.Assemblies, .. DiscoverHomeCompanionAssemblies()];

    public IReadOnlyList<HomeCompanionPageDescriptor> Pages =>
        _pages
            .OrderBy(page => page.Order)
            .ThenBy(page => page.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<Assembly> AdditionalAssemblies => _assemblies.ToList();

    public void RegisterPage(HomeCompanionPageDescriptor page)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (_pages.Any(existing => string.Equals(existing.Route, page.Route, StringComparison.OrdinalIgnoreCase)))
            return;

        _pages.Add(page);
    }

    public void RegisterAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        _assemblies.Add(assembly);
    }

    private static IEnumerable<Assembly> DiscoverHomeCompanionAssemblies()
    {
        var discoveredAssemblies = new HashSet<Assembly>();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (ContainsBlazorPagesMarker(assembly))
                discoveredAssemblies.Add(assembly);
        }

        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
        {
            foreach (var dllPath in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll", SearchOption.TopDirectoryOnly))
            {
                Assembly? assembly = null;
                try
                {
                    assembly = Assembly.LoadFrom(dllPath);
                }
                catch (FileLoadException)
                {
                    continue;
                }
                catch (BadImageFormatException)
                {
                    continue;
                }
                catch (FileNotFoundException)
                {
                    continue;
                }

                if (ContainsBlazorPagesMarker(assembly))
                    discoveredAssemblies.Add(assembly);
            }
        }

        return discoveredAssemblies;
    }

    private static bool ContainsBlazorPagesMarker(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes().Any(type =>
                type is { IsClass: true, IsAbstract: false }
                && typeof(IHomeCompanionBlazorPages).IsAssignableFrom(type));
        }
        catch (ReflectionTypeLoadException)
        {
            return false;
        }
    }
}
