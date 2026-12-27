using System.Xml.Linq;

namespace HomeCompanion.Tests;

[TestFixture]
public class ArchitectureDependencyDirectionTests
{
    [Test]
    public void CoreProject_DoesNotReferenceFeatureOrTransportModules()
    {
        var references = GetProjectReferences("Core/HomeCompanion.Core.csproj");

        Assert.That(references, Does.Not.Contain("../Integrations.Knx/HomeCompanion.Integrations.Knx.csproj"));
        Assert.That(references, Does.Not.Contain("../Integrations.OpenHab/HomeCompanion.Integrations.OpenHab.csproj"));
        Assert.That(references, Does.Not.Contain("../Integrations.Mqtt/HomeCompanion.Integrations.Mqtt.csproj"));
        Assert.That(references, Does.Not.Contain("../Integrations.Alerting/HomeCompanion.Integrations.Alerting.csproj"));
        Assert.That(references, Does.Not.Contain("../Logics/HomeCompanion.Logics.csproj"));
        Assert.That(references, Does.Not.Contain("../SRF.Network/Knx/SRF.Network.Knx.csproj"));
        Assert.That(references, Does.Not.Contain("../SRF.Network/OpenHab/SRF.Network.OpenHab.csproj"));

        Assert.That(references, Does.Contain("../Base/HomeCompanion.Base.csproj"));
    }

    [Test]
    public void LogicsProjects_DoNotReferenceIntegrationProjectsDirectly()
    {
        var logicsReferences = GetProjectReferences("Logics/HomeCompanion.Logics.csproj");
        var gardenReferences = GetProjectReferences("Logics.Garden/HomeCompanion.Logics.Garden.csproj");

        Assert.That(logicsReferences, Does.Not.Contain("../Integrations.Knx/HomeCompanion.Integrations.Knx.csproj"));
        Assert.That(logicsReferences, Does.Not.Contain("../Integrations.OpenHab/HomeCompanion.Integrations.OpenHab.csproj"));
        Assert.That(gardenReferences, Does.Not.Contain("../Integrations.Knx/HomeCompanion.Integrations.Knx.csproj"));
        Assert.That(gardenReferences, Does.Not.Contain("../Integrations.OpenHab/HomeCompanion.Integrations.OpenHab.csproj"));
    }

    [Test]
    public void SupportKnxProject_DependendsOnToolingConfigButNotRuntimeIntegration()
    {
        var references = GetProjectReferences("Support.Knx/HomeCompanion.Support.Knx.csproj");

        Assert.That(references, Does.Contain("../SRF.Network/Subs/SRF.Knx/SRF.Knx.Config.OpenHab/SRF.Knx.Config.OpenHab.csproj"));
        Assert.That(references, Does.Not.Contain("../Integrations.Knx/HomeCompanion.Integrations.Knx.csproj"));
    }

    [Test]
    public void IntegrationProjects_KeepOwningTheirTransportDependencies()
    {
        var knxReferences = GetProjectReferences("Integrations.Knx/HomeCompanion.Integrations.Knx.csproj");
        var openHabReferences = GetProjectReferences("Integrations.OpenHab/HomeCompanion.Integrations.OpenHab.csproj");

        Assert.That(knxReferences, Does.Contain("../SRF.Network/Knx/SRF.Network.Knx.csproj"));
        Assert.That(openHabReferences, Does.Contain("../SRF.Network/OpenHab/SRF.Network.OpenHab.csproj"));
    }

    private static IReadOnlyCollection<string> GetProjectReferences(string relativeProjectPath)
    {
        var root = FindHomeCompanionRoot();
        var projectPath = Path.Combine(root, relativeProjectPath.Replace('/', Path.DirectorySeparatorChar));
        var document = XDocument.Load(projectPath);

        return document
            .Descendants()
            .Where(node => node.Name.LocalName == "ProjectReference")
            .Select(node => node.Attribute("Include")?.Value)
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(NormalizeProjectReferencePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string FindHomeCompanionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HomeCompanion.slnx"))
                && Directory.Exists(Path.Combine(directory.FullName, "Core")))
                return directory.FullName;

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate HomeCompanion solution root for dependency direction tests.");
    }

    private static string NormalizeProjectReferencePath(string includePath)
        => includePath.Replace('\\', '/');
}