using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Yuehua.Models;

namespace Yuehua.Services;

/// <summary>
/// 马赛克 / 模糊的区域缩略图缓存：key = (块列数, 区域左/上/宽/高 的半像素量化值)。
/// 区域坐标参与 key，保证不同标注框不会串味；量化到 0.5 像素避免拖拽时每帧都生成新图。
/// </summary>
public sealed class EffectThumbnailCache
    : Dictionary<(int Cols, int X, int Y, int W, int H), Bitmap>
{
    /// <summary>缓存上限，超出后整体清空（拖拽大量标注时防止无限膨胀）。</summary>
    public const int MaxEntries = 96;
}

/// <summary>
/// 场景渲染：把「底图 + 各可见标注层」画进一个已应用坐标变换的 DrawingContext。
/// ImageView（实时预览）与 ExportService（导出烘焙）共用同一套绘制逻辑，保证所见即所得。
/// 坐标约定：所有几何均以「文档坐标」（显示位图像素空间）给出，由调用方通过 matrix 映射到目标画布。
/// </summary>
public static class SceneRenderer
{
    /// <summary>
    /// 生成「标注框所覆盖区域」的低分辨率副本，供马赛克 / 模糊使用。
    ///
    /// ★ 关键：必须用 region 作为 sourceRect 从底图裁切，而不是生成整图缩略图再铺进框里——
    /// 后者会让框内显示「整张图的缩小版」（历史 bug）。这里只取框内的那块像素，
    /// 再降采样到 cols×rows（保持框的宽高比），马赛克逐块放大、模糊平滑放大都基于它。
    ///
    /// sourceRect 使用 source.Size（逻辑尺寸）坐标系，与 ImageView / ExportService 的约定一致。
    /// </summary>
    public static Bitmap GetRegionThumb(Bitmap source, Rect region, int cols, EffectThumbnailCache? cache)
    {
        var iw = source.Size.Width;
        var ih = source.Size.Height;

        // 把区域夹进图像范围，避免画到边界外取不到像素
        var x = Math.Clamp(region.X, 0, Math.Max(0, iw - 1));
        var y = Math.Clamp(region.Y, 0, Math.Max(0, ih - 1));
        var w = Math.Min(region.Width, iw - x);
        var h = Math.Min(region.Height, ih - y);
        if (w < 1) w = 1;
        if (h < 1) h = 1;

        var cw = Math.Clamp(cols, 1, 256);
        var ch = Math.Clamp((int)Math.Round(cw * h / w), 1, 256);

        var key = (cw,
            (int)Math.Round(x * 2), (int)Math.Round(y * 2),
            (int)Math.Round(w * 2), (int)Math.Round(h * 2));
        if (cache != null && cache.TryGetValue(key, out var cached))
            return cached;

        // 96 DPI ⇒ RenderTargetBitmap.Size == PixelSize，sourceRect/目标矩形可共用像素坐标
        var rtb = new RenderTargetBitmap(new PixelSize(cw, ch), new Vector(96, 96));
        using (var dc = rtb.CreateDrawingContext(true))
        {
            dc.DrawImage(source, new Rect(x, y, w, h), new Rect(0, 0, cw, ch));
        }

        if (cache != null)
        {
            if (cache.Count >= EffectThumbnailCache.MaxEntries) cache.Clear();
            cache[key] = rtb;
        }
        return rtb;
    }

    public static void DrawScene(DrawingContext dc, Bitmap baseImage,
        IEnumerable<AnnotationLayer> layers, Matrix transform,
        EffectThumbnailCache? cache = null)
    {
        using (dc.PushTransform(transform))
        {
            var w = baseImage.Size.Width;
            var h = baseImage.Size.Height;
            dc.DrawImage(baseImage, new Rect(0, 0, w, h), new Rect(0, 0, w, h));

            foreach (var layer in layers)
            {
                if (!layer.Visible) continue;
                foreach (var ann in layer.Items)
                    ann.Draw(dc, baseImage, cache);
            }
        }
    }
}
