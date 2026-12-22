namespace Folio.Photos.Core.Models;

/// <summary>
/// Non-destructive color & filter adjustments applied to a photo bitmap.
/// </summary>
public sealed record PhotoAdjustments(
    float Brightness = 0f,   // -1.0 .. +1.0
    float Contrast = 0f,     // -1.0 .. +1.0
    float Saturation = 0f,   // -1.0 .. +1.0
    float Temperature = 0f,  // -1.0 (cool) .. +1.0 (warm)
    float BlurSigma = 0f,    // 0.0 .. 12.0
    bool Grayscale = false,
    bool Sepia = false,
    bool Invert = false,
    float Vignette = 0f,     // 0.0 .. 1.0
    float Sharpen = 0f)      // 0.0 .. 1.0
{
    public static readonly PhotoAdjustments Identity = new();

    public bool IsIdentity =>
        MathF.Abs(Brightness) < 0.001f &&
        MathF.Abs(Contrast) < 0.001f &&
        MathF.Abs(Saturation) < 0.001f &&
        MathF.Abs(Temperature) < 0.001f &&
        BlurSigma < 0.05f &&
        Vignette < 0.01f &&
        Sharpen < 0.01f &&
        !Grayscale &&
        !Sepia &&
        !Invert;

    public static PhotoAdjustments Preset(string name) => name.ToLowerInvariant() switch
    {
        "vivid" => new PhotoAdjustments(Contrast: 0.18f, Saturation: 0.38f, Brightness: 0.03f),
        "warm" => new PhotoAdjustments(Temperature: 0.35f, Saturation: 0.12f, Contrast: 0.08f),
        "cool" => new PhotoAdjustments(Temperature: -0.35f, Contrast: 0.10f),
        "bw" => new PhotoAdjustments(Contrast: 0.22f, Grayscale: true),
        "sepia" => new PhotoAdjustments(Contrast: 0.08f, Sepia: true),
        "dramatic" => new PhotoAdjustments(Brightness: -0.08f, Contrast: 0.42f, Saturation: -0.18f),
        _ => Identity
    };
}

/// <summary>
/// Normalized crop rectangle in [0..1] x [0..1] image space.
/// </summary>
public readonly record struct PhotoCropRect(double X, double Y, double Width, double Height)
{
    public bool IsValid => Width >= 0.02 && Height >= 0.02;

    public static PhotoCropRect FromPoints(double x1, double y1, double x2, double y2)
    {
        var left = Math.Clamp(Math.Min(x1, x2), 0, 1);
        var top = Math.Clamp(Math.Min(y1, y2), 0, 1);
        var right = Math.Clamp(Math.Max(x1, x2), 0, 1);
        var bottom = Math.Clamp(Math.Max(y1, y2), 0, 1);
        return new PhotoCropRect(left, top, right - left, bottom - top);
    }
}

public sealed record PhotoMetadata(
    int Width,
    int Height,
    string Format,
    long FileSizeBytes,
    string ColorType,
    bool HasAlpha,
    string AspectRatioLabel,
    IReadOnlyDictionary<string, string> Exif);

public sealed record PhotoHistogram(
    float[] Red,
    float[] Green,
    float[] Blue,
    float[] Luminance);

public sealed record PhotoFrame(
    byte[] BgraPixels,
    int Width,
    int Height,
    int Stride);
