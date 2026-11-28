using HomeCompanion.Abstractions.Extensions;
using HomeCompanion.Extensions;
using HomeCompanion.Integrations.Sonos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.IO;

namespace HomeCompanion.Integrations.Sonos.Tests;

[TestFixture]
public class SonosExtensionRegistrationTests
{
    [Test]
    public void RegisterServices_RegistersSonosServices()
    {
        var builder = Host.CreateApplicationBuilder();
        var sut = new SonosExtensionRegistration();

        sut.RegisterServices(new TestExtensionRegistrationContext { Builder = builder });

        Assert.Multiple(() =>
        {
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosTransportService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosDiscoveryService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosSystemService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosTopologyService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosPlaybackService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosQueueService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosFavoritesService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosAlarmService)), Is.True);
            Assert.That(builder.Services.Any(sd => sd.ServiceType == typeof(ISonosStateRestoreService)), Is.True);
        });
    }

    [Test]
    public void SonosPage_UsesInteractiveServerRenderMode()
    {
        var pagePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Integrations.Sonos/Pages/SonosPage.razor"));
        var source = File.ReadAllText(pagePath);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("@page \"/sonos\""));
            Assert.That(source, Does.Contain("@rendermode InteractiveServer"));
        });
    }

    [Test]
    public void HostApp_DoesNotContainSonosPageStub()
    {
        var pagePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Server/Components/Pages/Sonos.razor"));

        Assert.That(File.Exists(pagePath), Is.False);
    }

    [Test]
    public void SonosRazorProject_ProvidesComponentImports()
    {
        var importsPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Integrations.Sonos/_Imports.razor"));
        var source = File.ReadAllText(importsPath);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("@using Microsoft.AspNetCore.Components"));
            Assert.That(source, Does.Contain("@using Microsoft.AspNetCore.Components.Web"));
        });
    }

    [Test]
    public void SonosAssembly_MarksBlazorPages()
    {
        Assert.That(typeof(SonosPage).Assembly.GetTypes()
            .Any(type => typeof(IHomeCompanionBlazorPages).IsAssignableFrom(type) && type is { IsClass: true, IsAbstract: false }),
            Is.True);
    }

    private sealed class TestExtensionRegistrationContext : IExtensionRegistrationContext
    {
        public required IHostApplicationBuilder Builder { get; init; }
    }
}
