using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.UI.ViewModels;
using Xunit;

namespace Folio.Core.Tests;

public sealed class ShellV7SuperpowersTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_v7_shell_{Guid.NewGuid():N}");

    [Fact]
    public void JsonUserSettingsService_RoundTripsSettingsTemplatesAndRecovery()
    {
        Directory.CreateDirectory(_tempDir);
        var svc = new JsonUserSettingsService(_tempDir);

        var defaults = svc.Load();
        Assert.True(defaults.IsDarkTheme);
        Assert.True(defaults.RestoreSessionOnStartup);
        Assert.Equal(60, defaults.AutosaveIntervalSeconds);

        svc.Update(s => s with
        {
            IsDarkTheme = false,
            RestoreSessionOnStartup = false,
            AutosaveIntervalSeconds = 120,
            OpenFilePaths = ["/a.docx", "/b.xlsx"],
            RecentCommandIds = ["file.print", "view.split"]
        });

        var reloaded = new JsonUserSettingsService(_tempDir).Load();
        Assert.False(reloaded.IsDarkTheme);
        Assert.False(reloaded.RestoreSessionOnStartup);
        Assert.Equal(120, reloaded.AutosaveIntervalSeconds);
        Assert.Equal(["/a.docx", "/b.xlsx"], reloaded.OpenFilePaths);
        Assert.Equal(["file.print", "view.split"], reloaded.RecentCommandIds);

        // Save, list, and delete user template
        var sourceDoc = Path.Combine(_tempDir, "Proposal.md");
        File.WriteAllText(sourceDoc, "# Proposal");
        var tplPath = svc.SaveAsTemplate(sourceDoc, "Quarterly Proposal");
        Assert.True(File.Exists(tplPath));
        var templates = svc.GetUserTemplates();
        var tpl = Assert.Single(templates);
        Assert.Equal("Quarterly Proposal", tpl.Name);
        Assert.Equal("MD", tpl.TypeBadge);

        svc.DeleteTemplate(tplPath);
        Assert.Empty(svc.GetUserTemplates());

        // Recovery manifest
        svc.WriteRecoveryManifest([sourceDoc, Path.Combine(_tempDir, "missing.pdf")]);
        var recovered = svc.ReadRecoveryManifest();
        Assert.Single(recovered);
        Assert.Equal(sourceDoc, recovered[0]);

        svc.ClearRecoveryManifest();
        Assert.Empty(svc.ReadRecoveryManifest());
    }

    [Fact]
    public void ConversionRegistry_GetAllReturnsOrderedConverters()
    {
        var registry = new ConversionRegistry([
            new StubConverter(".pptx", ".pdf", "Slides to PDF"),
            new StubConverter(".docx", ".pdf", "Writer to PDF"),
            new StubConverter(".docx", ".md", "Writer to Markdown"),
            new StubConverter(".md", ".docx", "Markdown to Writer")
        ]);

        var all = registry.GetAll();
        Assert.Equal(4, all.Count);
        Assert.Equal(".docx", all[0].SourceExtension);
        Assert.Equal(".md", all[0].TargetExtension);
        Assert.Equal(".docx", all[1].SourceExtension);
        Assert.Equal(".pdf", all[1].TargetExtension);
        Assert.Equal(".md", all[2].SourceExtension);
        Assert.Equal(".pptx", all[3].SourceExtension);
    }

    [Fact]
    public async Task CommandPalette_FuzzyScoringAndMruRanking()
    {
        Assert.True(CommandPaletteViewModel.FuzzyScore("epdf", "Export to PDF") > 0);
        Assert.True(CommandPaletteViewModel.FuzzyScore("svas", "Save As...") > 0);
        Assert.Equal(0, CommandPaletteViewModel.FuzzyScore("zzz", "Save As..."));
        Assert.True(
            CommandPaletteViewModel.FuzzyScore("save", "Save") >
            CommandPaletteViewModel.FuzzyScore("save", "Auto-Save Settings"));

        var palette = new CommandPaletteViewModel();
        var executed = new List<string>();
        var commands = new List<SuiteCommand>
        {
            new("file.open", "Open File...", "File", "Ctrl+O", _ => { executed.Add("open"); return Task.CompletedTask; }),
            new("file.exportPdf", "Export to PDF", "File", null, _ => { executed.Add("pdf"); return Task.CompletedTask; }),
            new("view.split", "Toggle Side-by-Side Split View", "View", "Ctrl+\\", _ => { executed.Add("split"); return Task.CompletedTask; })
        };

        palette.Open(commands);
        palette.Query = "epdf";
        Assert.Single(palette.FilteredCommands);
        Assert.Equal("file.exportPdf", palette.FilteredCommands[0].Id);

        await palette.ExecuteSelectedAsync();
        Assert.Equal(["pdf"], executed);

        // Next open with empty query promotes MRU command to top
        palette.Open(commands);
        Assert.Equal("file.exportPdf", palette.FilteredCommands[0].Id);
        Assert.Equal("file.exportPdf", palette.RecentCommandIds[0]);
    }

    [Fact]
    public void V12Fixes_CrashRecoverySnapshotsPersistReadAndCleanUpSafely()
    {
        var svc = new JsonUserSettingsService(_tempDir);
        var snapDir = Path.Combine(svc.RecoveryDirectory, "snapshots");
        Directory.CreateDirectory(snapDir);
        var snapFile = Path.Combine(snapDir, "dirty_notes.md");
        File.WriteAllText(snapFile, "# Unsaved draft");

        svc.WriteRecoverySnapshots([
            new RecoverySnapshotEntry(snapFile, null, "Notes.md", "folio.docs")
        ]);

        var read = svc.ReadRecoverySnapshots();
        var entry = Assert.Single(read);
        Assert.Equal("folio.docs", entry.ModuleId);
        Assert.Equal("Notes.md", entry.DisplayTitle);
        Assert.Null(entry.OriginalFilePath);
        Assert.Equal(snapFile, entry.SnapshotPath);

        svc.ClearRecoveryManifest();
        Assert.Empty(svc.ReadRecoverySnapshots());
        Assert.False(File.Exists(snapFile));
    }

    private sealed class StubConverter(string src, string dst, string name) : IDocumentConverter
    {
        public string SourceExtension => src;
        public string TargetExtension => dst;
        public string DisplayName => name;
        public Task ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
