using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Folio.Archive.Core.Models;
using Folio.Archive.Core.Services;
using Xunit;

namespace Folio.Archive.Tests;

public sealed class ArchiveServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_arc_t_{Guid.NewGuid():N}");

    public ArchiveServiceTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void CreateSampleZip_ListsEntriesComputesStatsAndExtractsAll()
    {
        var zipPath = Path.Combine(_tempDir, "sample.zip");
        ArchiveService.CreateSampleZip(zipPath);

        Assert.Equal(ArchiveKind.Zip, ArchiveService.DetectKind(zipPath));

        var entries = ArchiveService.ListEntries(zipPath);
        Assert.Contains(entries, e => e.FullName == "README.md" && !e.IsDirectory);
        Assert.Contains(entries, e => e.FullName == "docs/" && e.IsDirectory);
        Assert.Contains(entries, e => e.FullName == "docs/release-notes.md" && !e.IsDirectory);
        Assert.Contains(entries, e => e.FullName == "data/benchmarks.csv" && !e.IsDirectory);
        Assert.Contains(entries, e => e.FullName == "config/appsettings.json" && !e.IsDirectory);

        var stats = ArchiveService.ComputeStats(zipPath, entries);
        Assert.Equal(5, stats.FileCount);
        Assert.Equal(3, stats.FolderCount);
        Assert.True(stats.TotalSizeBytes > 0);
        Assert.True(stats.TotalCompressedBytes > 0);

        var outDir = Path.Combine(_tempDir, "extracted");
        var count = ArchiveService.ExtractAll(zipPath, outDir);
        Assert.Equal(5, count);
        Assert.True(File.Exists(Path.Combine(outDir, "docs", "release-notes.md")));

        var singleOut = Path.Combine(_tempDir, "single", "bench.csv");
        ArchiveService.ExtractEntryToFile(zipPath, "data/benchmarks.csv", singleOut);
        Assert.Contains("Myers Diff", File.ReadAllText(singleOut), StringComparison.Ordinal);
    }

    [Fact]
    public void Zip_AddAndDeleteEntry_RoundTripsAtomically()
    {
        var zipPath = Path.Combine(_tempDir, "edit.zip");
        ArchiveService.CreateSampleZip(zipPath);

        var extraFile = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(extraFile, "Extra release notes");

        ArchiveService.AddFileToZip(zipPath, extraFile, "docs");
        var afterAdd = ArchiveService.ListEntries(zipPath);
        Assert.Contains(afterAdd, e => e.FullName == "docs/notes.txt");

        ArchiveService.DeleteEntryFromZip(zipPath, "docs/notes.txt", isDirectory: false);
        var afterDelFile = ArchiveService.ListEntries(zipPath);
        Assert.DoesNotContain(afterDelFile, e => e.FullName == "docs/notes.txt");

        ArchiveService.DeleteEntryFromZip(zipPath, "docs/", isDirectory: true);
        var afterDelDir = ArchiveService.ListEntries(zipPath);
        Assert.DoesNotContain(afterDelDir, e => e.FullName.StartsWith("docs/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExtractAll_BlocksZipSlipTraversal()
    {
        var evilZip = Path.Combine(_tempDir, "evil.zip");
        using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../../escape.txt");
            using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
            sw.Write("pwned");
        }

        var outDir = Path.Combine(_tempDir, "safe", "target");
        Assert.Throws<InvalidDataException>(() => ArchiveService.ExtractAll(evilZip, outDir));
        Assert.False(File.Exists(Path.Combine(_tempDir, "escape.txt")));
    }

    [Fact]
    public void TarGz_ListsAndExtractsEntries()
    {
        var tgzPath = Path.Combine(_tempDir, "bundle.tar.gz");
        var srcDir = Path.Combine(_tempDir, "src");
        Directory.CreateDirectory(Path.Combine(srcDir, "sub"));
        File.WriteAllText(Path.Combine(srcDir, "hello.txt"), "Hello tar.gz!");
        File.WriteAllText(Path.Combine(srcDir, "sub", "data.csv"), "A,B\n1,2\n");

        using (var fs = File.Create(tgzPath))
        using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        {
            TarFile.CreateFromDirectory(srcDir, gz, includeBaseDirectory: false);
        }

        Assert.Equal(ArchiveKind.TarGz, ArchiveService.DetectKind(tgzPath));

        var entries = ArchiveService.ListEntries(tgzPath);
        Assert.Contains(entries, e => e.FullName == "hello.txt" && !e.IsDirectory);
        Assert.Contains(entries, e => e.FullName == "sub/data.csv" && !e.IsDirectory);

        var outDir = Path.Combine(_tempDir, "tgz_out");
        var extracted = ArchiveService.ExtractAll(tgzPath, outDir);
        Assert.Equal(2, extracted);
        Assert.Equal("Hello tar.gz!", File.ReadAllText(Path.Combine(outDir, "hello.txt")));
    }

    [Fact]
    public void DetectKind_RejectsPlainGzipFile()
    {
        Assert.Throws<NotSupportedException>(() => ArchiveService.DetectKind("single.txt.gz"));
    }

    [Fact]
    public async Task SampleSession_CleansUpTempArchiveAndPreviewsOnDispose()
    {
        var session = ArchiveDocumentModule.CreateSample();
        var backingPath = session.FilePath;
        Assert.True(File.Exists(backingPath));

        var readme = session.Entries.First(e => e.Name == "README.md");
        var previewPath = await session.ExtractEntryForPreviewAsync(readme);
        Assert.True(File.Exists(previewPath));

        await session.DisposeAsync();
        Assert.False(File.Exists(backingPath));
        Assert.False(File.Exists(previewPath));
    }

    [Fact]
    public void TarGz_ZeroByteFilesAndDotSlashPrefixes_ExtractCleanly()
    {
        var tgzPath = Path.Combine(_tempDir, "edge.tar.gz");
        using (var fs = File.Create(tgzPath))
        using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        using (var writer = new TarWriter(gz, TarEntryFormat.Pax))
        {
            var emptyEntry = new PaxTarEntry(TarEntryType.RegularFile, "./sub/.gitkeep");
            writer.WriteEntry(emptyEntry);
            var textEntry = new PaxTarEntry(TarEntryType.RegularFile, "./README.md")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("hello"))
            };
            writer.WriteEntry(textEntry);
        }

        var entries = ArchiveService.ListEntries(tgzPath);
        Assert.DoesNotContain(entries, e => e.Name == ".");
        Assert.Contains(entries, e => e.FullName == "sub/.gitkeep" && !e.IsDirectory);
        Assert.Contains(entries, e => e.FullName == "README.md" && !e.IsDirectory);

        var outDir = Path.Combine(_tempDir, "zero_out");
        var count = ArchiveService.ExtractAll(tgzPath, outDir);
        Assert.Equal(2, count);
        Assert.True(File.Exists(Path.Combine(outDir, "sub", ".gitkeep")));
        Assert.Equal(0, new FileInfo(Path.Combine(outDir, "sub", ".gitkeep")).Length);

        var singleZero = Path.Combine(_tempDir, "single_gitkeep");
        ArchiveService.ExtractEntryToFile(tgzPath, "sub/.gitkeep", singleZero);
        Assert.True(File.Exists(singleZero));
        Assert.Equal(0, new FileInfo(singleZero).Length);
    }

    [Fact]
    public void Zip_CaseDistinctEntries_PreservedIndependently()
    {
        var zipPath = Path.Combine(_tempDir, "case.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var sw = new StreamWriter(zip.CreateEntry("Makefile").Open(), Encoding.UTF8)) sw.Write("UPPER");
            using (var sw = new StreamWriter(zip.CreateEntry("makefile").Open(), Encoding.UTF8)) sw.Write("lower");
        }

        var entries = ArchiveService.ListEntries(zipPath);
        Assert.Equal(2, entries.Count);

        var outUpper = Path.Combine(_tempDir, "out_upper");
        var outLower = Path.Combine(_tempDir, "out_lower");
        ArchiveService.ExtractEntryToFile(zipPath, "Makefile", outUpper);
        ArchiveService.ExtractEntryToFile(zipPath, "makefile", outLower);
        Assert.Equal("UPPER", File.ReadAllText(outUpper));
        Assert.Equal("lower", File.ReadAllText(outLower));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
