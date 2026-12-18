using Folio.Core.Abstractions;
using Folio.Core.Services;
using Xunit;

namespace Folio.Core.Tests;

public sealed class RegistryTests
{
    private sealed class StubModule(string id, params string[] extensions) : IDocumentModule
    {
        public string ModuleId => id;
        public string DisplayName => id;
        public string Description => id;
        public IReadOnlyList<string> SupportedExtensions => extensions;
        public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    private sealed class StubConverter(string src, string dst) : IDocumentConverter
    {
        public string SourceExtension => src;
        public string TargetExtension => dst;
        public string DisplayName => $"{src} -> {dst}";
        public Task ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    [Fact]
    public void ModuleRegistry_FindsModuleCaseInsensitively()
    {
        var registry = new ModuleRegistry([
            new StubModule("pdf", ".pdf"),
            new StubModule("sheets", ".csv", ".xlsx")
        ]);

        Assert.Equal("pdf", registry.FindForFile("report.PDF")?.ModuleId);
        Assert.Equal("sheets", registry.FindForFile("C:/data/budget.Xlsx")?.ModuleId);
        Assert.Null(registry.FindForFile("archive.zip"));
        Assert.Equal([".csv", ".pdf", ".xlsx"], registry.GetAllSupportedExtensions());
    }

    [Fact]
    public void ConversionRegistry_NormalizesExtensions()
    {
        var registry = new ConversionRegistry([
            new StubConverter("pdf", "PNG"),
            new StubConverter(".md", ".pdf")
        ]);

        Assert.NotNull(registry.Find(".PDF", "png"));
        Assert.Single(registry.GetTargetsFor("MD"));
        Assert.Null(registry.Find(".pdf", ".docx"));
    }
}
