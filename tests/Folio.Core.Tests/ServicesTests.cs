using Folio.Core.Abstractions;
using Folio.Core.Services;
using Xunit;

namespace Folio.Core.Tests;

public sealed class ServicesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_core_{Guid.NewGuid():N}");

    [Fact]
    public async Task BackgroundJobService_ReportsStartProgressAndCompletion()
    {
        var svc = new BackgroundJobService();
        var events = new List<JobProgress>();
        svc.ProgressChanged += (_, p) => events.Add(p);

        var result = await svc.RunAsync("Work", (progress, _) =>
        {
            progress.Report(0.5);
            return Task.FromResult(42);
        });

        Assert.Equal(42, result);
        Assert.Contains(events, e => !e.IsCompleted && e.Title == "Work");
        Assert.Contains(events, e => e.IsCompleted && !e.IsCancelled && e.ErrorMessage is null);
    }

    [Fact]
    public async Task BackgroundJobService_ReportsCancellationAndError()
    {
        var svc = new BackgroundJobService();
        var events = new List<JobProgress>();
        svc.ProgressChanged += (_, p) => events.Add(p);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            svc.RunAsync("CancelMe", (_, ct) => Task.Delay(1000, ct), cts.Token));
        Assert.Contains(events, e => e.Title == "CancelMe" && e.IsCancelled);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.RunAsync("FailMe", (_, _) => Task.FromException(new InvalidOperationException("boom"))));
        Assert.Contains(events, e => e.Title == "FailMe" && e.ErrorMessage == "boom");
    }

    [Fact]
    public void JsonRecentFilesService_DeduplicatesCapsPersistsAndHandlesCorruptJson()
    {
        Directory.CreateDirectory(_tempDir);
        var jsonPath = Path.Combine(_tempDir, "recent.json");

        var svc = new JsonRecentFilesService(jsonPath, maxEntries: 3);
        var f1 = Path.Combine(_tempDir, "a.pdf");
        var f2 = Path.Combine(_tempDir, "b.pdf");
        var f3 = Path.Combine(_tempDir, "c.pdf");
        var f4 = Path.Combine(_tempDir, "d.pdf");

        svc.RecordOpened(f1);
        svc.RecordOpened(f2);
        svc.RecordOpened(f3);
        svc.RecordOpened(f1); // move f1 to top
        Assert.Equal(["a.pdf", "c.pdf", "b.pdf"], svc.GetRecentFiles().Select(e => e.FileName));

        svc.RecordOpened(f4); // evicts b.pdf
        Assert.Equal(["d.pdf", "a.pdf", "c.pdf"], svc.GetRecentFiles().Select(e => e.FileName));

        // Reload from disk
        var reloaded = new JsonRecentFilesService(jsonPath, maxEntries: 3);
        Assert.Equal(["d.pdf", "a.pdf", "c.pdf"], reloaded.GetRecentFiles().Select(e => e.FileName));

        // Pin moves item to top and persists
        reloaded.TogglePin(f3);
        Assert.Equal("c.pdf", reloaded.GetRecentFiles()[0].FileName);
        Assert.True(reloaded.GetRecentFiles()[0].IsPinned);
        var reloadedPin = new JsonRecentFilesService(jsonPath, maxEntries: 3);
        Assert.Equal("c.pdf", reloadedPin.GetRecentFiles()[0].FileName);
        reloaded.TogglePin(f3);

        reloaded.Remove(f1);
        Assert.Equal(2, reloaded.GetRecentFiles().Count);
        reloaded.Clear();
        Assert.Empty(reloaded.GetRecentFiles());

        // Corrupt JSON resilience
        File.WriteAllText(jsonPath, "{ not valid json !!!");
        var recovered = new JsonRecentFilesService(jsonPath);
        Assert.Empty(recovered.GetRecentFiles());
    }

    [Fact]
    public void CommandHistory_EmptyAndClearBehaveCleanly()
    {
        var history = new CommandHistory();
        var changeCount = 0;
        history.Changed += (_, _) => changeCount++;

        Assert.False(history.Undo());
        Assert.False(history.Redo());
        Assert.Null(history.UndoDescription);
        Assert.Null(history.RedoDescription);

        history.Clear(); // no-op when empty
        Assert.Equal(0, changeCount);

        history.Execute(new NoOpCommand());
        Assert.Equal(1, changeCount);
        history.Clear();
        Assert.False(history.CanUndo);
        Assert.Equal(2, changeCount);
    }

    private sealed class NoOpCommand : IUndoableCommand
    {
        public string Description => "noop";
        public void Execute() { }
        public void Undo() { }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
