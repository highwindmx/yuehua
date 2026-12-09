namespace Yuehua.Models;

/// <summary>
/// 裁剪比例 / 证件照尺寸预设。
/// Aspect = 宽 / 高；0 表示自由裁剪。WidthMm / HeightMm / Dpi 仅证件照类预设使用，
/// 输出像素 = 毫米 / 25.4 × DPI（例如 35 × 45mm @300DPI = 413 × 531 px）。
/// </summary>
public sealed class CropPreset
{
    public string Label { get; init; } = "";
    /// <summary>宽高比（宽 / 高）；0 = 不锁定比例。</summary>
    public double Aspect { get; init; }
    public double WidthMm { get; init; }
    public double HeightMm { get; init; }
    public int Dpi { get; init; }
    /// <summary>短标签，用于生成默认文件名（如 35x45mm）。</summary>
    public string FileTag { get; init; } = "crop";

    public bool IsIdPhoto => WidthMm > 0 && HeightMm > 0 && Dpi > 0;
    public int PixelWidth => IsIdPhoto ? (int)Math.Round(WidthMm / 25.4 * Dpi) : 0;
    public int PixelHeight => IsIdPhoto ? (int)Math.Round(HeightMm / 25.4 * Dpi) : 0;

    public static IReadOnlyList<CropPreset> All { get; } = new[]
    {
        new CropPreset { Label = "自由裁剪", Aspect = 0, FileTag = "crop" },
        new CropPreset { Label = "1 : 1", Aspect = 1, FileTag = "1x1" },
        new CropPreset { Label = "4 : 3", Aspect = 4.0 / 3, FileTag = "4x3" },
        new CropPreset { Label = "3 : 2", Aspect = 3.0 / 2, FileTag = "3x2" },
        new CropPreset { Label = "16 : 9", Aspect = 16.0 / 9, FileTag = "16x9" },
        new CropPreset
        {
            Label = "身份证 26 × 32 mm", Aspect = 26.0 / 32, WidthMm = 26, HeightMm = 32,
            Dpi = 350, FileTag = "26x32mm",
        },
        new CropPreset
        {
            Label = "护照 / 签证 35 × 45 mm", Aspect = 35.0 / 45, WidthMm = 35, HeightMm = 45,
            Dpi = 300, FileTag = "35x45mm",
        },
        new CropPreset
        {
            Label = "中国护照 33 × 48 mm", Aspect = 33.0 / 48, WidthMm = 33, HeightMm = 48,
            Dpi = 300, FileTag = "33x48mm",
        },
        new CropPreset
        {
            Label = "美国签证 51 × 51 mm", Aspect = 1, WidthMm = 51, HeightMm = 51,
            Dpi = 300, FileTag = "51x51mm",
        },
        new CropPreset
        {
            Label = "日本签证 45 × 45 mm", Aspect = 1, WidthMm = 45, HeightMm = 45,
            Dpi = 300, FileTag = "45x45mm",
        },
    };
}
