using PdfSharp.Fonts;

namespace Folio.Pdf.Core.IO;

/// <summary>
/// Cross-platform fallback font resolver for PDFsharp 6 Core builds
/// so watermarks and text annotations render without GDI+ dependencies.
/// </summary>
internal sealed class SystemFontResolver : IFontResolver
{
    private const string DefaultFaceName = "FolioSans";
    private const string BoldFaceName = "FolioSansBold";

    private static readonly string[] RegularCandidates =
    [
        @"C:\Windows\Fonts\segoeui.ttf",
        @"C:\Windows\Fonts\arial.ttf",
        @"C:\Windows\Fonts\calibri.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
        "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
        "/System/Library/Fonts/Supplemental/Arial.ttf",
        "/Library/Fonts/Arial.ttf"
    ];

    private static readonly string[] BoldCandidates =
    [
        @"C:\Windows\Fonts\segoeuib.ttf",
        @"C:\Windows\Fonts\arialbd.ttf",
        @"C:\Windows\Fonts\calibrib.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf",
        "/usr/share/fonts/truetype/noto/NotoSans-Bold.ttf",
        "/System/Library/Fonts/Supplemental/Arial Bold.ttf",
        "/Library/Fonts/Arial Bold.ttf"
    ];

    private static readonly object InitGate = new();
    private static bool _initialized;

    private readonly byte[] _regularBytes;
    private readonly byte[] _boldBytes;

    private SystemFontResolver()
    {
        _regularBytes = LoadFirstAvailable(RegularCandidates)
            ?? throw new FileNotFoundException("No supported TrueType sans-serif font was found on this system.");
        _boldBytes = LoadFirstAvailable(BoldCandidates) ?? _regularBytes;
    }

    public static void EnsureRegistered()
    {
        if (_initialized) return;
        lock (InitGate)
        {
            if (_initialized) return;
            GlobalFontSettings.FontResolver ??= new SystemFontResolver();
            _initialized = true;
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        => new(isBold ? BoldFaceName : DefaultFaceName, mustSimulateBold: false, mustSimulateItalic: isItalic);

    public byte[]? GetFont(string faceName)
        => string.Equals(faceName, BoldFaceName, StringComparison.Ordinal) ? _boldBytes : _regularBytes;

    private static byte[]? LoadFirstAvailable(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
                return File.ReadAllBytes(path);
        }
        return null;
    }
}
