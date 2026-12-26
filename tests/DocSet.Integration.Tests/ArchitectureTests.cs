using System.Xml.Linq;
using DocSet.Application.Objects;
using DocSet.Documents.Aosr;
using DocSet.Domain.Acts;
using DocSet.Infrastructure.Recognition;

namespace DocSet.Integration.Tests;

public sealed class ArchitectureTests
{
    [Theory]
    [InlineData("Domain")]
    [InlineData("Application", "Domain")]
    [InlineData("Infrastructure", "Application")]
    [InlineData("Documents", "Application")]
    [InlineData("Desktop", "Application", "Documents", "Infrastructure")]
    public void Product_projects_respect_layer_dependencies(string layer, params string[] allowed)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DocSet.sln"))) root = root.Parent;
        Assert.NotNull(root);
        string project = "DocSet." + layer;
        var xml = XDocument.Load(Path.Combine(root.FullName, "src", project, project + ".csproj"));
        var references = xml.Descendants("ProjectReference").Select(node =>
            Path.GetFileNameWithoutExtension(((string?)node.Attribute("Include") ?? "").Replace('\\', '/'))).ToArray();
        Assert.Equal(allowed.Select(name => "DocSet." + name).Order(), references.Order());

        if (layer is "Domain" or "Application")
        {
            Assert.Empty(xml.Descendants("PackageReference"));
            Assert.Empty(xml.Descendants("FrameworkReference"));
            Assert.Empty(xml.Descendants("Reference"));
            Assert.DoesNotContain(xml.Descendants("UseWPF"), item => item.Value.Equals("true", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Core_assemblies_do_not_reference_SQLite_OpenXml_or_WPF()
    {
        var references = typeof(Act).Assembly.GetReferencedAssemblies()
            .Concat(typeof(ObjectSession).Assembly.GetReferencedAssemblies());
        Assert.DoesNotContain(references, assembly => assembly.Name is
            "Microsoft.Data.Sqlite" or "DocumentFormat.OpenXml" or "PresentationCore" or "PresentationFramework" or "WindowsBase");
    }

    [Fact]
    public void Document_renderer_keeps_storage_and_desktop_out_of_its_runtime_dependencies()
    {
        var references = typeof(AosrDocumentRenderer).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, assembly => assembly.Name is
            "DocSet.Infrastructure" or "DocSet.Desktop" or "Microsoft.Data.Sqlite" or
            "PresentationCore" or "PresentationFramework" or "WindowsBase");
    }

    [Fact]
    public void Infrastructure_keeps_document_rendering_and_desktop_out_of_its_runtime_dependencies()
    {
        var references = typeof(CloudBudgetLedger).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, assembly => assembly.Name is
            "DocSet.Documents" or "DocSet.Desktop" or "DocumentFormat.OpenXml" or
            "PresentationCore" or "PresentationFramework" or "WindowsBase");
    }
}
