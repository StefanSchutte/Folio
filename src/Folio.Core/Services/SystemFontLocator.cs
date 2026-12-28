using System.Collections.Concurrent;

namespace Folio.Core.Services;

public enum FolioFontFamily
{
    Sans,
    Serif,
    Mono
}

/// <summary>
/// Cross-platform TrueType font locator shared by all PDF-generating modules so
/// PDFsharp never crashes on non-Debian Linux distros (Fedora, Arch, openSUSE, Alpine)
/// and never races on <c>GlobalFontSettings.FontResolver</c>.
/// </summary>
public static class SystemFontLocator
{
    public static readonly object GlobalResolverLock = new();

    private static readonly ConcurrentDictionary<string, byte[]> ByteCache = new(StringComparer.Ordinal);
    private static readonly Lazy<List<string>> LinuxFontIndex = new(ScanLinuxFonts);
    private static readonly Lazy<List<string>> MacFontIndex = new(ScanMacFonts);

    private static readonly string[] WindowsSansRegular = ["segoeui.ttf", "arial.ttf", "calibri.ttf", "tahoma.ttf"];
    private static readonly string[] WindowsSansBold = ["segoeuib.ttf", "arialbd.ttf", "calibrib.ttf", "tahomabd.ttf"];
    private static readonly string[] WindowsSansItalic = ["segoeuii.ttf", "ariali.ttf", "calibrii.ttf"];
    private static readonly string[] WindowsSansBoldItalic = ["segoeuiz.ttf", "arialbi.ttf", "calibriz.ttf"];

    private static readonly string[] WindowsSerifRegular = ["georgia.ttf", "times.ttf", "cambria.ttc"];
    private static readonly string[] WindowsSerifBold = ["georgiab.ttf", "timesbd.ttf"];
    private static readonly string[] WindowsSerifItalic = ["georgiai.ttf", "timesi.ttf"];
    private static readonly string[] WindowsSerifBoldItalic = ["georgiaz.ttf", "timesbi.ttf"];

    private static readonly string[] WindowsMonoRegular = ["consola.ttf", "lucon.ttf", "cour.ttf"];
    private static readonly string[] WindowsMonoBold = ["consolab.ttf", "courbd.ttf"];
    private static readonly string[] WindowsMonoItalic = ["consolai.ttf", "couri.ttf"];
    private static readonly string[] WindowsMonoBoldItalic = ["consolaz.ttf", "courbi.ttf"];

    private static readonly string[] MacSansRegular = ["/System/Library/Fonts/Supplemental/Arial.ttf", "/System/Library/Fonts/SFNS.ttf", "/Library/Fonts/Arial.ttf"];
    private static readonly string[] MacSansBold = ["/System/Library/Fonts/Supplemental/Arial Bold.ttf", "/Library/Fonts/Arial Bold.ttf"];
    private static readonly string[] MacSansItalic = ["/System/Library/Fonts/Supplemental/Arial Italic.ttf", "/Library/Fonts/Arial Italic.ttf"];
    private static readonly string[] MacSansBoldItalic = ["/System/Library/Fonts/Supplemental/Arial Bold Italic.ttf", "/Library/Fonts/Arial Bold Italic.ttf"];

    private static readonly string[] MacSerifRegular = ["/System/Library/Fonts/Supplemental/Georgia.ttf", "/System/Library/Fonts/Supplemental/Times New Roman.ttf"];
    private static readonly string[] MacSerifBold = ["/System/Library/Fonts/Supplemental/Georgia Bold.ttf", "/System/Library/Fonts/Supplemental/Times New Roman Bold.ttf"];
    private static readonly string[] MacSerifItalic = ["/System/Library/Fonts/Supplemental/Georgia Italic.ttf", "/System/Library/Fonts/Supplemental/Times New Roman Italic.ttf"];
    private static readonly string[] MacSerifBoldItalic = ["/System/Library/Fonts/Supplemental/Georgia Bold Italic.ttf", "/System/Library/Fonts/Supplemental/Times New Roman Bold Italic.ttf"];

    private static readonly string[] MacMonoRegular = ["/System/Library/Fonts/Supplemental/Courier New.ttf", "/System/Library/Fonts/Supplemental/Andale Mono.ttf"];
    private static readonly string[] MacMonoBold = ["/System/Library/Fonts/Supplemental/Courier New Bold.ttf"];
    private static readonly string[] MacMonoItalic = ["/System/Library/Fonts/Supplemental/Courier New Italic.ttf"];
    private static readonly string[] MacMonoBoldItalic = ["/System/Library/Fonts/Supplemental/Courier New Bold Italic.ttf"];

    public static FolioFontFamily ClassifyFamily(string? familyName)
    {
        if (string.IsNullOrWhiteSpace(familyName))
            return FolioFontFamily.Sans;

        var lower = familyName.ToLowerInvariant();
        if (lower.Contains("mono", StringComparison.Ordinal) ||
            lower.Contains("consola", StringComparison.Ordinal) ||
            lower.Contains("courier", StringComparison.Ordinal) ||
            lower.Contains("code", StringComparison.Ordinal) ||
            lower.Contains("menlo", StringComparison.Ordinal))
        {
            return FolioFontFamily.Mono;
        }

        if (lower.Contains("serif", StringComparison.Ordinal) &&
            !lower.Contains("sans", StringComparison.Ordinal) ||
            lower.Contains("georgia", StringComparison.Ordinal) ||
            lower.Contains("times", StringComparison.Ordinal) ||
            lower.Contains("cambria", StringComparison.Ordinal) ||
            lower.Contains("garamond", StringComparison.Ordinal))
        {
            return FolioFontFamily.Serif;
        }

        return FolioFontFamily.Sans;
    }

    public static string BuildFaceKey(FolioFontFamily family, bool bold, bool italic)
    {
        var fam = family switch
        {
            FolioFontFamily.Serif => "FolioSerif",
            FolioFontFamily.Mono => "FolioMono",
            _ => "FolioSans"
        };
        var suffix = (bold, italic) switch
        {
            (true, true) => "#BI",
            (true, false) => "#B",
            (false, true) => "#I",
            _ => "#R"
        };
        return fam + suffix;
    }

    public static (string FaceKey, bool SimulateBold, bool SimulateItalic) ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var family = ClassifyFamily(familyName);
        var exactPath = FindFontPath(family, bold, italic, exactVariantOnly: true);
        if (exactPath is not null)
            return (BuildFaceKey(family, bold, italic), false, false);

        if (bold && italic)
        {
            if (FindFontPath(family, true, false, exactVariantOnly: true) is not null)
                return (BuildFaceKey(family, true, false), false, true);
            if (FindFontPath(family, false, true, exactVariantOnly: true) is not null)
                return (BuildFaceKey(family, false, true), true, false);
        }

        return (BuildFaceKey(family, false, false), bold, italic);
    }

    public static byte[] GetFontBytes(string faceKey)
    {
        return ByteCache.GetOrAdd(faceKey, static key =>
        {
            var family = key.StartsWith("FolioMono", StringComparison.OrdinalIgnoreCase)
                ? FolioFontFamily.Mono
                : key.StartsWith("FolioSerif", StringComparison.OrdinalIgnoreCase)
                    ? FolioFontFamily.Serif
                    : FolioFontFamily.Sans;

            var bold = key.EndsWith("#B", StringComparison.Ordinal) || key.EndsWith("#BI", StringComparison.Ordinal) ||
                       key.Contains("Bold", StringComparison.OrdinalIgnoreCase);
            var italic = key.EndsWith("#I", StringComparison.Ordinal) || key.EndsWith("#BI", StringComparison.Ordinal) ||
                         key.Contains("Italic", StringComparison.OrdinalIgnoreCase);

            var path = FindFontPath(family, bold, italic, exactVariantOnly: false)
                       ?? FindFontPath(FolioFontFamily.Sans, false, false, exactVariantOnly: false);

            if (path is not null && File.Exists(path))
                return File.ReadAllBytes(path);

            throw new FileNotFoundException(
                $"No TrueType (.ttf) system font found for '{key}'. Install a TrueType font package (e.g. fonts-dejavu-core or liberation-fonts).");
        });
    }

    private static string? FindFontPath(FolioFontFamily family, bool bold, bool italic, bool exactVariantOnly)
    {
        if (OperatingSystem.IsWindows())
            return FindWindowsFont(family, bold, italic, exactVariantOnly);
        if (OperatingSystem.IsMacOS())
            return FindMacFont(family, bold, italic, exactVariantOnly);
        return FindLinuxFont(family, bold, italic, exactVariantOnly);
    }

    private static string? FindWindowsFont(FolioFontFamily family, bool bold, bool italic, bool exactVariantOnly)
    {
        var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (string.IsNullOrEmpty(fontsDir))
            fontsDir = @"C:\Windows\Fonts";

        var candidates = (family, bold, italic) switch
        {
            (FolioFontFamily.Serif, true, true) => WindowsSerifBoldItalic,
            (FolioFontFamily.Serif, true, false) => WindowsSerifBold,
            (FolioFontFamily.Serif, false, true) => WindowsSerifItalic,
            (FolioFontFamily.Serif, false, false) => WindowsSerifRegular,
            (FolioFontFamily.Mono, true, true) => WindowsMonoBoldItalic,
            (FolioFontFamily.Mono, true, false) => WindowsMonoBold,
            (FolioFontFamily.Mono, false, true) => WindowsMonoItalic,
            (FolioFontFamily.Mono, false, false) => WindowsMonoRegular,
            (_, true, true) => WindowsSansBoldItalic,
            (_, true, false) => WindowsSansBold,
            (_, false, true) => WindowsSansItalic,
            _ => WindowsSansRegular
        };

        foreach (var file in candidates)
        {
            var full = Path.Combine(fontsDir, file);
            if (File.Exists(full))
                return full;
        }

        if (exactVariantOnly)
            return null;

        var fallback = family switch
        {
            FolioFontFamily.Serif => WindowsSerifRegular,
            FolioFontFamily.Mono => WindowsMonoRegular,
            _ => WindowsSansRegular
        };
        foreach (var file in fallback)
        {
            var full = Path.Combine(fontsDir, file);
            if (File.Exists(full))
                return full;
        }

        return null;
    }

    private static string? FindMacFont(FolioFontFamily family, bool bold, bool italic, bool exactVariantOnly)
    {
        var candidates = (family, bold, italic) switch
        {
            (FolioFontFamily.Serif, true, true) => MacSerifBoldItalic,
            (FolioFontFamily.Serif, true, false) => MacSerifBold,
            (FolioFontFamily.Serif, false, true) => MacSerifItalic,
            (FolioFontFamily.Serif, false, false) => MacSerifRegular,
            (FolioFontFamily.Mono, true, true) => MacMonoBoldItalic,
            (FolioFontFamily.Mono, true, false) => MacMonoBold,
            (FolioFontFamily.Mono, false, true) => MacMonoItalic,
            (FolioFontFamily.Mono, false, false) => MacMonoRegular,
            (_, true, true) => MacSansBoldItalic,
            (_, true, false) => MacSansBold,
            (_, false, true) => MacSansItalic,
            _ => MacSansRegular
        };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        if (exactVariantOnly)
            return null;

        // Fall back to regular weight of the requested family first (preserving Serif/Mono on macOS)
        var familyFallback = family switch
        {
            FolioFontFamily.Serif => MacSerifRegular,
            FolioFontFamily.Mono => MacMonoRegular,
            _ => MacSansRegular
        };
        foreach (var path in familyFallback)
        {
            if (File.Exists(path))
                return path;
        }

        foreach (var path in MacSansRegular)
        {
            if (File.Exists(path))
                return path;
        }

        // Dynamic scan of macOS Supplemental / Library / User font directories
        var scanned = MacFontIndex.Value;
        return scanned.Count > 0 ? scanned[0] : null;
    }

    private static List<string> ScanMacFonts()
    {
        var results = new List<string>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>
        {
            "/System/Library/Fonts/Supplemental",
            "/Library/Fonts",
            "/System/Library/Fonts"
        };
        if (!string.IsNullOrEmpty(home))
            roots.Add(Path.Combine(home, "Library", "Fonts"));

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                results.AddRange(Directory.EnumerateFiles(root, "*.ttf", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true
                }));
            }
            catch { /* ignore inaccessible font dirs */ }
        }
        results.Sort(StringComparer.Ordinal);
        return results;
    }

    private static string? FindLinuxFont(FolioFontFamily family, bool bold, bool italic, bool exactVariantOnly)
    {
        var allTtf = LinuxFontIndex.Value;
        if (allTtf.Count == 0)
            return null;

        string[] preferredNames = (family, bold, italic) switch
        {
            (FolioFontFamily.Mono, true, true) => ["DejaVuSansMono-BoldOblique.ttf", "LiberationMono-BoldItalic.ttf", "NotoSansMono-Bold.ttf"],
            (FolioFontFamily.Mono, true, false) => ["DejaVuSansMono-Bold.ttf", "LiberationMono-Bold.ttf", "NotoSansMono-Bold.ttf", "UbuntuMono-B.ttf"],
            (FolioFontFamily.Mono, false, true) => ["DejaVuSansMono-Oblique.ttf", "LiberationMono-Italic.ttf", "UbuntuMono-RI.ttf"],
            (FolioFontFamily.Mono, false, false) => ["DejaVuSansMono.ttf", "LiberationMono-Regular.ttf", "NotoSansMono-Regular.ttf", "UbuntuMono-R.ttf", "FreeMono.ttf"],

            (FolioFontFamily.Serif, true, true) => ["LiberationSerif-BoldItalic.ttf", "DejaVuSerif-BoldItalic.ttf", "NotoSerif-BoldItalic.ttf"],
            (FolioFontFamily.Serif, true, false) => ["LiberationSerif-Bold.ttf", "DejaVuSerif-Bold.ttf", "NotoSerif-Bold.ttf"],
            (FolioFontFamily.Serif, false, true) => ["LiberationSerif-Italic.ttf", "DejaVuSerif-Italic.ttf", "NotoSerif-Italic.ttf"],
            (FolioFontFamily.Serif, false, false) => ["LiberationSerif-Regular.ttf", "DejaVuSerif.ttf", "NotoSerif-Regular.ttf", "FreeSerif.ttf"],

            (_, true, true) => ["DejaVuSans-BoldOblique.ttf", "LiberationSans-BoldItalic.ttf", "NotoSans-BoldItalic.ttf", "Ubuntu-BI.ttf"],
            (_, true, false) => ["DejaVuSans-Bold.ttf", "LiberationSans-Bold.ttf", "NotoSans-Bold.ttf", "Inter-Bold.ttf", "Ubuntu-B.ttf", "FreeSansBold.ttf"],
            (_, false, true) => ["DejaVuSans-Oblique.ttf", "LiberationSans-Italic.ttf", "NotoSans-Italic.ttf", "Inter-Italic.ttf", "Ubuntu-RI.ttf"],
            _ => ["DejaVuSans.ttf", "LiberationSans-Regular.ttf", "NotoSans-Regular.ttf", "Inter-Regular.ttf", "Ubuntu-R.ttf", "Cantarell-Regular.ttf", "FreeSans.ttf"]
        };

        foreach (var targetName in preferredNames)
        {
            var match = allTtf.FirstOrDefault(p =>
                string.Equals(Path.GetFileName(p), targetName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }

        if (exactVariantOnly)
            return null;

        // Broader substring match for any distro font naming convention
        var keyword = family switch
        {
            FolioFontFamily.Mono => "mono",
            FolioFontFamily.Serif => "serif",
            _ => "sans"
        };

        var fuzzy = allTtf.FirstOrDefault(p =>
        {
            var name = Path.GetFileName(p);
            if (!name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return false;
            if (family == FolioFontFamily.Serif && name.Contains("sans", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        });

        return fuzzy ?? allTtf[0];
    }

    private static List<string> ScanLinuxFonts()
    {
        var results = new List<string>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>
        {
            "/usr/share/fonts",
            "/usr/local/share/fonts"
        };
        if (!string.IsNullOrEmpty(home))
        {
            roots.Add(Path.Combine(home, ".local", "share", "fonts"));
            roots.Add(Path.Combine(home, ".fonts"));
        }

        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
                continue;
            try
            {
                results.AddRange(Directory.EnumerateFiles(root, "*.ttf", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true
                }));
            }
            catch
            {
                // Ignore permission or symlink errors in font directories
            }
        }

        results.Sort(StringComparer.Ordinal);
        return results;
    }
}
