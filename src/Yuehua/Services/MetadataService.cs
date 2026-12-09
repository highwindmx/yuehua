using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ImageMagick;

namespace Yuehua.Services;

/// <summary>一条元数据：Key = 名称，Value = 值，Sensitive = 是否可能识别个人 / 设备 / 位置。</summary>
public sealed class MetadataItem
{
    public string Key { get; init; } = "";
    public string Value { get; init; } = "";
    public bool Sensitive { get; init; }
}

/// <summary>一张图片的隐私元数据报告（文件信息 / EXIF / 其他 profile）。</summary>
public sealed class MetadataReport
{
    public string FileName { get; init; } = "";
    public string Summary { get; init; } = "";
    public bool HasConcerns => SensitiveItems.Count > 0;
    public List<MetadataItem> SensitiveItems { get; init; } = new();
    public List<MetadataItem> OtherItems { get; init; } = new();
    public string PlainText { get; init; } = "";
}

/// <summary>
/// 读取 / 清除图片隐私元数据。
/// 读取不做任何修改；清除走「另存为副本」，绝不覆盖原文件。
/// </summary>
public static class MetadataService
{
    /// <summary>可能暴露个人 / 设备 / 位置信息的 EXIF 标签。</summary>
    private static readonly HashSet<string> SensitiveTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "Make", "Model", "Software", "Artist", "Copyright", "ImageDescription",
        "DateTime", "DateTimeOriginal", "DateTimeDigitized", "OffsetTime", "OffsetTimeOriginal",
        "GPSLatitude", "GPSLatitudeRef", "GPSLongitude", "GPSLongitudeRef", "GPSAltitude",
        "GPSAltitudeRef", "GPSTimeStamp", "GPSDateStamp", "GPSProcessingMethod", "GPSAreaInformation",
        "SerialNumber", "BodySerialNumber", "CameraOwnerName", "LensMake", "LensModel", "LensSerialNumber",
        "UserComment", "XPComment", "XPAuthor", "XPKeywords", "XPSubject", "HostComputer",
        "UniqueCameraModel", "OwnerName",
    };

    public static MetadataReport Read(LoadedImage loaded, string path)
    {
        var sensitive = new List<MetadataItem>();
        var other = new List<MetadataItem>();
        var sb = new StringBuilder();

        void Add(List<MetadataItem> list, string key, string value, bool isSensitive)
        {
            var item = new MetadataItem { Key = key, Value = value, Sensitive = isSensitive };
            list.Add(item);
            sb.AppendLine($"{key}: {value}");
        }

        try
        {
            var fi = new FileInfo(path);
            Add(other, "文件名", fi.Name, false);
            Add(other, "文件大小", FormatSize(fi.Length), false);
            Add(other, "尺寸", $"{loaded.OriginalWidth} × {loaded.OriginalHeight}", false);
            Add(other, "格式", loaded.Format, false);
            Add(other, "文件修改时间", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), false);
            Add(other, "文件创建时间", fi.CreationTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), false);
            Add(other, "文件系统时间", "系统记录的时间无法通过清理图片内容去除", false);

            using var img = (MagickImage)loaded.Full.Clone();
            if (img.Density.X > 0 || img.Density.Y > 0)
                Add(other, "DPI / 密度", $"{img.Density.X:0.##} × {img.Density.Y:0.##}", false);
            Add(other, "色彩空间", img.ColorSpace.ToString(), false);
            if (img.Depth > 0) Add(other, "位深", $"{img.Depth} bit", false);

            // EXIF：逐项列出，按标签名判断敏感度（GPS / 设备 / 作者 / 时间等）
            var exif = img.GetExifProfile();
            if (exif != null)
            {
                foreach (var v in exif.Values)
                {
                    if (v == null) continue;
                    var value = v.ToString();
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    var tag = v.Tag.ToString();
                    Add(SensitiveTags.Contains(tag) ? sensitive : other, tag, value.Trim(), SensitiveTags.Contains(tag));
                }
            }

            var profiles = img.ProfileNames.ToList();
            if (profiles.Contains("xmp", StringComparer.OrdinalIgnoreCase))
                Add(sensitive, "XMP", "存在（可能包含设备、编辑历史或 GPS）", true);
            if (profiles.Contains("iptc", StringComparer.OrdinalIgnoreCase) ||
                profiles.Contains("8bim", StringComparer.OrdinalIgnoreCase))
                Add(sensitive, "IPTC / Photoshop 资源", "存在（可能包含作者、版权、地点、说明）", true);
            if (profiles.Contains("exif", StringComparer.OrdinalIgnoreCase) && exif == null)
                Add(sensitive, "EXIF", "存在原始 EXIF 数据", true);

            if (!string.IsNullOrWhiteSpace(img.Comment))
                Add(sensitive, "图片注释", img.Comment!, true);

            var icc = img.GetColorProfile();
            if (icc != null)
                Add(other, "ICC 色彩配置", "存在（用于还原颜色，通常不含隐私；清除时建议保留）", false);

            if (profiles.Count > 0)
                Add(other, "全部 profile", string.Join(", ", profiles), false);
        }
        catch (Exception ex)
        {
            Add(other, "读取失败", ex.Message, false);
        }

        var gpsCount = sensitive.Count(i =>
            i.Key.StartsWith("GPS", StringComparison.OrdinalIgnoreCase));
        var summary = sensitive.Count == 0
            ? "未发现明显的可识别信息"
            : gpsCount > 0
                ? $"发现 {sensitive.Count} 项可识别信息，其中包含 GPS 位置"
                : $"发现 {sensitive.Count} 项可识别信息";

        return new MetadataReport
        {
            FileName = Path.GetFileName(path),
            Summary = summary,
            SensitiveItems = sensitive,
            OtherItems = other,
            PlainText = sb.ToString(),
        };
    }

    /// <summary>
    /// 把图片另存为去掉元数据的副本。默认保留 ICC 色彩配置，避免颜色偏色；
    /// keepIcc=false 时连色彩配置也一并移除（通常用于彻底匿名化）。
    /// </summary>
    public static void StripTo(string sourcePath, string destPath, bool keepIcc)
    {
        using var img = new MagickImage(sourcePath);
        IColorProfile? icc = keepIcc ? img.GetColorProfile() : null;

        img.Strip();
        if (icc != null) img.SetProfile(icc);

        img.Format = FormatOf(destPath);
        img.Quality = 95;
        img.Write(destPath);
    }

    public static MagickFormat FormatOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => MagickFormat.Jpeg,
        ".png" => MagickFormat.Png,
        ".webp" => MagickFormat.WebP,
        ".bmp" => MagickFormat.Bmp,
        ".tif" or ".tiff" => MagickFormat.Tiff,
        ".avif" => MagickFormat.Avif,
        _ => MagickFormat.Png,
    };

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:0.##} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} B",
    };
}
