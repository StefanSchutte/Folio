using Folio.Docs.Core.Services;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsV8ParityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_docs_v8_{Guid.NewGuid():N}");

    [Fact]
    public void VaultGraphService_FindsBacklinksAndBuildsForceDirectedGraph()
    {
        Directory.CreateDirectory(_tempDir);
        var hub = Path.Combine(_tempDir, "Architecture.md");
        var pdfNote = Path.Combine(_tempDir, "PdfEngine.md");
        var designNote = Path.Combine(_tempDir, "DesignStudio.md");

        File.WriteAllText(hub, "# Architecture\nSee [[PdfEngine]] and [[DesignStudio|Design Canvas]].");
        File.WriteAllText(pdfNote, "# PDF Engine\nPart of [[Architecture]].");
        File.WriteAllText(designNote, "# Design Studio\nLinked from [[Architecture]].");

        // Backlinks pointing to Architecture
        var backlinks = VaultGraphService.FindBacklinks(_tempDir, hub);
        Assert.Equal(2, backlinks.Count);
        Assert.Contains(backlinks, b => b.SourceName == "PdfEngine");
        Assert.Contains(backlinks, b => b.SourceName == "DesignStudio");

        // Knowledge Graph
        var graph = VaultGraphService.BuildGraph(_tempDir);
        Assert.Equal(3, graph.Nodes.Count);
        Assert.Equal(4, graph.Edges.Count);
        Assert.All(graph.Nodes, n =>
        {
            Assert.InRange(n.X, 0.05, 0.95);
            Assert.InRange(n.Y, 0.05, 0.95);
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
