using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ImageMagick;
using ImageMagick.Drawing;
using Yuehua.Models;

namespace Yuehua.Services;

/// <summary>
/// AI 涂抹删除的蒙版生成：把可见图层里的「画笔」笔画渲染成白线黑底的 PNG（原图分辨率）。
/// 约定白色 = 要删除 / 修复的区域，与 LaMa 等 inpainting 插件的通用输入一致。
/// </summary>
public static class MaskService
{
    /// <summary>生成蒙版文件；没有有效画笔笔画时返回 null。</summary>
    public static string? CreateFreehandMask(LoadedImage loaded, IEnumerable<AnnotationLayer> layers, string outPath)
    {
        var strokes = layers
            .Where(l => l.Visible)
            .SelectMany(l => l.Items)
            .OfType<FreehandAnnotation>()
            .Where(p => p.Points.Count > 1)
            .ToList();
        if (strokes.Count == 0) return null;

        var dispW = loaded.Display.Size.Width;
        if (dispW <= 0) return null;
        var scale = loaded.OriginalWidth / dispW;

        using var mask = new MagickImage(MagickColors.Black, (uint)loaded.OriginalWidth, (uint)loaded.OriginalHeight);
        var draw = new Drawables();
        draw.StrokeColor(MagickColors.White);
        foreach (var stroke in strokes)
        {
            draw.StrokeWidth(Math.Max(1.0, stroke.StrokeWidth * scale));
            draw.Polyline(stroke.Points.Select(p => new PointD(p.X * scale, p.Y * scale)));
        }
        draw.Draw(mask);

        // 膨胀：LaMa 靠 mask 周边的像素推测被删区域，mask 必须完整盖住目标物体且边缘落到背景上，
        // 否则残留的物体颜色会被当成「上下文」插回去 → 结果像「涂了一团模糊的同色」。
        // 扩 4px 足以覆盖小图标（约 14×14px）边缘，又不会吞掉太多周边。
        var morphology = new MorphologySettings
        {
            Method = MorphologyMethod.Dilate,
            Kernel = Kernel.Disk,
            KernelArguments = "4x4+0+0",
            Iterations = 1,
        };
        mask.Morphology(morphology);

        mask.Quality = 100;
        mask.Write(outPath, MagickFormat.Png);
        return outPath;
    }
}
