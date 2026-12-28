namespace Folio.Photos.Core.Models;

/// <summary>
/// 8-channel HSL Color Mixer adjustments (Red, Orange, Yellow, Green, Aqua, Blue, Purple, Magenta).
/// Each channel adjusts saturation (-1..+1) and luminance (-1..+1).
/// </summary>
public sealed record PhotoHslChannel(float Saturation = 0f, float Luminance = 0f, float Hue = 0f)
{
    public bool IsNeutral => MathF.Abs(Saturation) < 0.005f && MathF.Abs(Luminance) < 0.005f && MathF.Abs(Hue) < 0.1f;
}

public sealed record PhotoHslMixer(
    PhotoHslChannel? Red = null,
    PhotoHslChannel? Orange = null,
    PhotoHslChannel? Yellow = null,
    PhotoHslChannel? Green = null,
    PhotoHslChannel? Aqua = null,
    PhotoHslChannel? Blue = null,
    PhotoHslChannel? Purple = null,
    PhotoHslChannel? Magenta = null)
{
    public static readonly PhotoHslMixer Identity = new();

    public bool IsIdentity =>
        (Red?.IsNeutral ?? true) && (Orange?.IsNeutral ?? true) &&
        (Yellow?.IsNeutral ?? true) && (Green?.IsNeutral ?? true) &&
        (Aqua?.IsNeutral ?? true) && (Blue?.IsNeutral ?? true) &&
        (Purple?.IsNeutral ?? true) && (Magenta?.IsNeutral ?? true);

    public PhotoHslChannel GetChannel(int index) => index switch
    {
        0 => Red ?? new PhotoHslChannel(),
        1 => Orange ?? new PhotoHslChannel(),
        2 => Yellow ?? new PhotoHslChannel(),
        3 => Green ?? new PhotoHslChannel(),
        4 => Aqua ?? new PhotoHslChannel(),
        5 => Blue ?? new PhotoHslChannel(),
        6 => Purple ?? new PhotoHslChannel(),
        7 => Magenta ?? new PhotoHslChannel(),
        _ => new PhotoHslChannel()
    };

    public PhotoHslMixer WithChannel(int index, PhotoHslChannel ch) => index switch
    {
        0 => this with { Red = ch },
        1 => this with { Orange = ch },
        2 => this with { Yellow = ch },
        3 => this with { Green = ch },
        4 => this with { Aqua = ch },
        5 => this with { Blue = ch },
        6 => this with { Purple = ch },
        7 => this with { Magenta = ch },
        _ => this
    };
}

public sealed record PhotoSpotHeal(
    string Id,
    double TargetX,
    double TargetY,
    double SourceX,
    double SourceY,
    double RadiusNormalized = 0.035);

public sealed record PhotoRadialMask(
    string Id,
    double CenterX,
    double CenterY,
    double RadiusX,
    double RadiusY,
    float ExposureDelta = 0.45f,
    float SaturationDelta = 0.15f,
    float WarmthDelta = 0f,
    bool Invert = false);

/// <summary>
/// Non-destructive color, tone, geometry, crop, local mask, and filter adjustments applied to a photo bitmap.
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
    float StraightenDegrees = 0f, // -45.0 .. +45.0
    float CurveShadows = 0f,      // -0.4 .. +0.4 (25% tone point)
    float CurveMidtones = 0f,     // -0.4 .. +0.4 (50% tone point)
    float CurveHighlights = 0f,   // -0.4 .. +0.4 (75% tone point)
    float Clarity = 0f,           // -1.0 .. +1.0 (midtone micro-contrast / dehaze)
    float SplitToneStrength = 0f, // 0.0 .. 1.0
    string HighlightTintHex = "#F59E0B",
    string ShadowTintHex = "#3B82F6",
    PhotoHslMixer? HslMixer = null,
    float Vibrance = 0f,          // -1.0 .. +1.0
    float Whites = 0f,            // -1.0 .. +1.0
    float Blacks = 0f,            // -1.0 .. +1.0
    float NoiseReduction = 0f,    // 0.0 .. 1.0
    float FilmGrain = 0f,         // 0.0 .. 1.0
    PhotoCropRect? NonDestructiveCrop = null,
    IReadOnlyList<PhotoSpotHeal>? SpotHeals = null,
    IReadOnlyList<PhotoRadialMask>? RadialMasks = null)
{
    public static readonly PhotoAdjustments Identity = new();

    public bool HasToneCurve =>
        MathF.Abs(Highlights) >= 0.005f ||
        MathF.Abs(Shadows) >= 0.005f ||
        MathF.Abs(Whites) >= 0.005f ||
        MathF.Abs(Blacks) >= 0.005f ||
        MathF.Abs(CurveShadows) >= 0.005f ||
        MathF.Abs(CurveMidtones) >= 0.005f ||
        MathF.Abs(CurveHighlights) >= 0.005f ||
        MathF.Abs(Clarity) >= 0.005f ||
        LevelsBlack >= 0.005f ||
        MathF.Abs(LevelsGamma - 1.0f) >= 0.005f ||
        LevelsWhite <= 0.995f;

    public bool HasPixelPass =>
        SplitToneStrength >= 0.01f ||
        MathF.Abs(Vibrance) >= 0.01f ||
        FilmGrain >= 0.01f ||
        (HslMixer is not null && !HslMixer.IsIdentity) ||
        (SpotHeals is { Count: > 0 }) ||
        (RadialMasks is { Count: > 0 });

    public bool IsIdentity =>
        MathF.Abs(Brightness) < 0.001f &&
        MathF.Abs(Contrast) < 0.001f &&
        MathF.Abs(Saturation) < 0.001f &&
        MathF.Abs(Temperature) < 0.001f &&
        MathF.Abs(Exposure) < 0.001f &&
        MathF.Abs(Tint) < 0.001f &&
        MathF.Abs(StraightenDegrees) < 0.05f &&
        NoiseReduction < 0.01f &&
        NonDestructiveCrop is null &&
        !HasToneCurve &&
        !HasPixelPass &&
        BlurSigma < 0.05f &&
        Vignette < 0.01f &&
        Sharpen < 0.01f &&
        !Grayscale &&
        !Sepia &&
        !Invert;

    public PhotoAdjustments PreservingSpatialFrom(PhotoAdjustments source) => this with
    {
        StraightenDegrees = source.StraightenDegrees,
        NonDestructiveCrop = source.NonDestructiveCrop,
        SpotHeals = source.SpotHeals,
        RadialMasks = source.RadialMasks
    };

    public static PhotoAdjustments Preset(string name) => name.ToLowerInvariant() switch
    {
        "vivid" => new PhotoAdjustments(Contrast: 0.18f, Saturation: 0.38f, Brightness: 0.03f, Sharpen: 0.15f, Clarity: 0.22f),
        "warm" => new PhotoAdjustments(Temperature: 0.35f, Saturation: 0.12f, Contrast: 0.08f, Shadows: 0.12f),
        "cool" => new PhotoAdjustments(Temperature: -0.35f, Tint: -0.06f, Contrast: 0.10f),
        "bw" => new PhotoAdjustments(Contrast: 0.24f, Grayscale: true, Shadows: -0.08f, Highlights: 0.10f, Clarity: 0.25f),
        "sepia" => new PhotoAdjustments(Contrast: 0.08f, Sepia: true, Vignette: 0.25f),
        "dramatic" => new PhotoAdjustments(Brightness: -0.06f, Contrast: 0.42f, Saturation: -0.18f, Vignette: 0.32f, Shadows: -0.15f, SplitToneStrength: 0.28f),
        "cinematic" => new PhotoAdjustments(Contrast: 0.20f, Clarity: 0.18f, Vignette: 0.22f, SplitToneStrength: 0.35f, HighlightTintHex: "#F59E0B", ShadowTintHex: "#0EA5E9"),
        _ => Identity
    };
}

public enum PhotoMarkupKind
{
    Arrow,
    Rectangle,
    Ellipse,
    Highlighter,
    BlurBox,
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

    public (double X, double Y) ToFullSpace(double viewportX, double viewportY) =>
        (Math.Clamp(X + viewportX * Width, 0, 1), Math.Clamp(Y + viewportY * Height, 0, 1));

    public (double X, double Y) ToViewportSpace(double fullX, double fullY) =>
        (Width > 1e-6 ? (fullX - X) / Width : fullX, Height > 1e-6 ? (fullY - Y) / Height : fullY);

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
