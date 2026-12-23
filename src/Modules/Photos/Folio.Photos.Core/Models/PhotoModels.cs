namespace Folio.Photos.Core.Models;

/// <summary>
/// Non-destructive color, tone, geometry, and filter adjustments applied to a photo bitmap.
/// </summary>
public sealed record PhotoAdjustments(
    float Brightness = 0f,        // -1.0 .. +1.0
    float Contrast = 0f,          // -1.0 .. +1.0
    float Saturation = 0f,        // -1.0 .. +1.0
    float Temperature = 0f,       // -1.0 (cool) .. +1.0 (warm)
    float BlurSigma = 0f,         // 0.0 .. 12.0
    bool Grayscale = false,
    bool Sepia = false,
    bool Invert = false,
    float Vignette = 0f,          // 0.0 .. 1.0
    float Sharpen = 0f,           // 0.0 .. 1.0
    float Exposure = 0f,          // -2.0 .. +2.0 EV stops
    float Highlights = 0f,        // -1.0 .. +1.0
    float Shadows = 0f,           // -1.0 .. +1.0
    float Tint = 0f,              // -1.0 (green) .. +1.0 (magenta)
    float LevelsBlack = 0f,       // 0.0 .. 0.45
    float LevelsGamma = 1.0f,     // 0.3 .. 3.0
    float LevelsWhite = 1.0f,     // 0.55 .. 1.0
    float StraightenDegrees = 0f) // -45.0 .. +45.0
{
    public static readonly PhotoAdjustments Identity = new();

    public bool HasToneCurve =>
        MathF.Abs(Highlights) >= 0.005f ||
        MathF.Abs(Shadows) >= 0.005f ||
        LevelsBlack >= 0.005f ||
        MathF.Abs(LevelsGamma - 1.0f) >= 0.005f ||
        LevelsWhite <= 0.995f;

    public bool IsIdentity =>
        MathF.Abs(Brightness) < 0.001f &&
        MathF.Abs(Contrast) < 0.001f &&
        MathF.Abs(Saturation) < 0.001f &&
        MathF.Abs(Temperature) < 0.001f &&
        MathF.Abs(Exposure) < 0.001f &&
        MathF.Abs(Tint) < 0.001f &&
        MathF.Abs(StraightenDegrees) < 0.05f &&
        !HasToneCurve &&
        BlurSigma < 0.05f &&
        Vignette < 0.01f &&
        Sharpen < 0.01f &&
        !Grayscale &&
        !Sepia &&
        !Invert;

    public static PhotoAdjustments Preset(string name) => name.ToLowerInvariant() switch
    {
        "vivid" => new PhotoAdjustments(Contrast: 0.18f, Saturation: 0.38f, Brightness: 0.03f, Sharpen: 0.15f),
        "warm" => new PhotoAdjustments(Temperature: 0.35f, Saturation: 0.12f, Contrast: 0.08f, Shadows: 0.12f),
        "cool" => new PhotoAdjustments(Temperature: -0.35f, Tint: -0.06f, Contrast: 0.10f),
        "bw" => new PhotoAdjustments(Contrast: 0.24f, Grayscale: true, Shadows: -0.08f, Highlights: 0.10f),
        "sepia" => new PhotoAdjustments(Contrast: 0.08f, Sepia: true, Vignette: 0.25f),
        "dramatic" => new PhotoAdjustments(Brightness: -0.06f, Contrast: 0.42f, Saturation: -0.18f, Vignette: 0.32f, Shadows: -0.15f),
        _ => Identity
    };
}

public enum PhotoMarkupKind
{
    Arrow,
    Rectangle,
    Text,
    StepBadge,
    Watermark
}

/// <summary>
/// Non-destructive screenshot markup overlay item in normalized [0..1] image coordinates.
/// </summary>
public sealed record PhotoMarkupItem(
    string Id,
    PhotoMarkupKind Kind,
    double X1,
    double Y1,
    double X2,
    double Y2,
    string Text = "",
    string ColorHex = "#EF4444",
    float StrokeWidth = 3.0f,
    int StepNumber = 1);

public sealed record PhotoBatchOptions(
    string TargetExt = "webp",
    int Quality = 90,
    int? MaxWidth = null,
    string? WatermarkText = null,
    PhotoAdjustments? Adjustments = null);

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
