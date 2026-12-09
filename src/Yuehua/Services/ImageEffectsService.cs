using System;
using System.IO;
using ImageMagick;

namespace Yuehua.Services;

/// <summary>
/// 图像风格效果（不依赖 AI 模型）：铅笔素描。
/// 配方：灰度 → 反相 → 高斯模糊 → ColorDodge 叠回灰度图，得到「白纸 + 铅笔线」的效果。
/// 全程用 Magick.NET，主程序保持 NativeAOT 干净，不引入额外模型或运行时。
/// </summary>
public static class ImageEffectsService
{
    /// <summary>
    /// 生成铅笔素描并写入 outPath（格式由扩展名决定）。
    /// rotation / flipX / flipY 与导出保持一致：先烘焙视图变换再写文件。
    /// </summary>
    public static void PencilSketch(LoadedImage loaded, string outPath,
        int rotation = 0, bool flipX = false, bool flipY = false)
    {
        using var src = (MagickImage)loaded.Full.Clone();
        ApplyPencilSketch(src);

        if (flipX) src.Flop();
        if (flipY) src.Flip();
        if (rotation != 0) src.Rotate(rotation);

        src.Quality = 95;
        src.Format = FormatOf(outPath);
        src.Write(outPath);
    }

    /// <summary>就地应用铅笔素描效果（导出管线复用，保留裁剪 / 标注 / 视图变换的既有顺序）。</summary>
    public static void ApplyPencilSketch(MagickImage img)
    {
        using var gray = (MagickImage)img.Clone();
        gray.Grayscale();
        gray.Negate();

        // σ 随图片尺寸缩放：小图不糊、大图线条够软；12 是经验基准（约 4K 图）。
        var sigma = Math.Clamp(Math.Min(img.Width, img.Height) / 320.0, 2.0, 24.0);
        gray.GaussianBlur(0, sigma);

        // 原图与「反相模糊图」ColorDodge → 铅笔线条
        using var baseGray = (MagickImage)img.Clone();
        baseGray.Grayscale();
        baseGray.Composite(gray, CompositeOperator.ColorDodge);
        baseGray.ContrastStretch(new Percentage(0.4), new Percentage(0.4));

        img.Composite(baseGray, CompositeOperator.Copy);
    }

    private static MagickFormat FormatOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => MagickFormat.Jpeg,
        ".webp" => MagickFormat.WebP,
        ".bmp" => MagickFormat.Bmp,
        ".tif" or ".tiff" => MagickFormat.Tiff,
        _ => MagickFormat.Png,
    };
}
