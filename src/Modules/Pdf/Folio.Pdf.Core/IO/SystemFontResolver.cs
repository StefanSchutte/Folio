using Folio.Core.Services;
using PdfSharp.Fonts;

namespace Folio.Pdf.Core.IO;

/// <summary>
/// Cross-platform fallback font resolver for PDFsharp 6 Core builds backed by
/// <see cref="SystemFontLocator"/> so all suite modules share full Sans/Serif/Mono + Bold/Italic support.
/// </summary>
internal sealed class SystemFontResolver : IFontResolver
{
    public static void EnsureRegistered()
    {
        lock (SystemFontLocator.GlobalResolverLock)
        {
            GlobalFontSettings.FontResolver ??= new SystemFontResolver();
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
    {
        var (faceKey, simBold, simItalic) = SystemFontLocator.ResolveTypeface(familyName, isBold, isItalic);
        return new FontResolverInfo(faceKey, mustSimulateBold: simBold, mustSimulateItalic: simItalic);
    }

    public byte[]? GetFont(string faceName) => SystemFontLocator.GetFontBytes(faceName);
}
