using HomeCompanion.Abstractions;
using HomeCompanion.Events;
using HomeCompanion.Extensions;
using HomeCompanion.Values;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HomeCompanion.Integrations.ModbusDevices;

/// <summary>Registers one HomeCompanion connectivity provider for each configured Modbus route.</summary>
public sealed class ModbusExtensionRegistration : IExtensionRegistration
{
    /// <inheritdoc />
    public void RegisterServices(IExtensionRegistrationContext context)
    {
        var services = context.Builder.Services;
        var configuration = context.Builder.Configuration;

        services.AddOptions<ModbusIntegrationOptions>()
            .BindConfiguration(ModbusIntegrationOptions.SectionName)
            .ValidateOnStart();

        var routeSection = configuration.GetSection($"{ModbusIntegrationOptions.SectionName}:Routes");
        foreach (var route in routeSection.GetChildren())
        {
            var routeName = route.Key;
            if (string.IsNullOrWhiteSpace(routeName))
                continue;

            var routeOptions = route.Get<ModbusRouteOptions>() ?? new ModbusRouteOptions();

            services.AddKeyedSingleton<IModbusConnection>(routeName, (sp, _) =>
                new FluentModbusTcpConnection(
                    routeOptions.Host,
                    routeOptions.Port,
                    routeOptions.Transport));

            services.AddKeyedSingleton<ModbusConnectivityProvider>(routeName, (sp, _) =>
                new ModbusConnectivityProvider(
                    routeName,
                    routeOptions,
                    sp.GetRequiredKeyedService<IModbusConnection>(routeName),
                    sp.GetRequiredService<IEventPublisher>(),
                    sp.GetRequiredService<IEventSubscriber>(),
                    sp.GetServices<IValuesContainer>().ToList(),
                    sp.GetRequiredService<IHomeCompanionLifeCycleSynchronization>(),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<ModbusConnectivityProvider>>()));

            services.AddSingleton<IConnectivityProvider>(sp =>
                sp.GetRequiredKeyedService<ModbusConnectivityProvider>(routeName));

            services.AddSingleton<IHostedService>(sp =>
                sp.GetRequiredKeyedService<ModbusConnectivityProvider>(routeName));
        }
    }
}
