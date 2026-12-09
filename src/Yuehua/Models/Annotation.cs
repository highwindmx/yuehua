using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Yuehua.Services;

namespace Yuehua.Models;

/// <summary>
/// 标注基类。所有标注都以「文档坐标」（即当前显示位图像素空间）存储，
/// 渲染时由 ImageView / 导出器统一做坐标变换。
/// 使用 System.Text.Json 源生成（JsonContext）做多态序列化，兼容 NativeAOT。
/// </summary>
[JsonDerivedType(typeof(RectangleAnnotation), "rect")]
[JsonDerivedType(typeof(EllipseAnnotation), "ellipse")]
[JsonDerivedType(typeof(LineAnnotation), "line")]
[JsonDerivedType(typeof(ArrowAnnotation), "arrow")]
[JsonDerivedType(typeof(TextAnnotation), "text")]
[JsonDerivedType(typeof(FreehandAnnotation), "freehand")]
[JsonDerivedType(typeof(MosaicAnnotation), "mosaic")]
[JsonDerivedType(typeof(BlurAnnotation), "blur")]
public abstract class Annotation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public int LayerId { get; set; }
    public string Color { get; set; } = "#FFFF0000";
    public double StrokeWidth { get; set; } = 3;

    /// <summary>
    /// 标注的包围盒（派生量，不参与序列化）。
    /// ★ 必须 [JsonIgnore]：宽或高为 0 的退化几何（点一下不拖、水平/垂直直线）
    /// 会让 Avalonia 的 Rect 带出无穷大值，System.Text.Json 直接抛
    /// 「infinity cannot be written as valid JSON」，进而让「历史快照 / 侧车保存」失败。
    /// </summary>
    [JsonIgnore]
    public abstract Rect Bounds { get; }

    public abstract void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache);

    /// <summary>
    /// 整体平移（文档坐标）。用于「选中图层后拖动该层元素」——各类型的字段不同，
    /// 由派生类各自实现，拖动逻辑与形状种类解耦。
    /// </summary>
    public abstract void Translate(double dx, double dy);

    /// <summary>点到标注的距离（文档坐标）；用于命中检测，线/箭头按线段算，其余按包围盒。</summary>
    public virtual double HitDistance(Point doc)
    {
        var b = Bounds;
        if (b.Width <= 0 && b.Height <= 0) return Distance(doc, new Point(b.X, b.Y));
        var dx = Math.Max(0, Math.Max(b.X - doc.X, doc.X - (b.X + b.Width)));
        var dy = Math.Max(0, Math.Max(b.Y - doc.Y, doc.Y - (b.Y + b.Height)));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    protected static double Distance(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>点到线段的距离（直线 / 箭头命中用）。</summary>
    protected static double SegmentDistance(Point p, double x1, double y1, double x2, double y2)
    {
        var vx = x2 - x1;
        var vy = y2 - y1;
        var len2 = vx * vx + vy * vy;
        if (len2 < 1e-9) return Distance(p, new Point(x1, y1));
        var t = Math.Clamp(((p.X - x1) * vx + (p.Y - y1) * vy) / len2, 0, 1);
        return Distance(p, new Point(x1 + t * vx, y1 + t * vy));
    }

    protected static IBrush BrushFromColor(string c)
        => new SolidColorBrush(Avalonia.Media.Color.Parse(c));

    protected static Pen MakePen(string color, double width)
        => new(BrushFromColor(color), width)
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };

    /// <summary>将任意矩形归一化为正值宽高（拖拽方向任意都安全）。</summary>
    public static void Normalize(ref double x, ref double y, ref double w, ref double h)
    {
        if (w < 0) { x += w; w = -w; }
        if (h < 0) { y += h; h = -h; }
    }
}

/// <summary>
/// 可序列化的二维点。标注里不能直接存 Avalonia.Point：它在 NativeAOT 下没有无参构造函数，
/// System.Text.Json 源生成无法反序列化，会导致含画笔（Freehand）标注的撤销 / 重做 / 侧车读写崩溃。
/// 渲染时再按需转成 Avalonia.Point。
/// </summary>
public sealed class DPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public DPoint() { }
    public DPoint(double x, double y) { X = x; Y = y; }
}

public class RectangleAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public bool Filled { get; set; }

    public override Rect Bounds => new(X, Y, W, H);

    public override void Translate(double dx, double dy) { X += dx; Y += dy; }

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
    {
        var b = Bounds;
        dc.DrawRectangle(Filled ? BrushFromColor(Color) : null, MakePen(Color, StrokeWidth), b);
    }
}

public class EllipseAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public bool Filled { get; set; }

    public override Rect Bounds => new(X, Y, W, H);

    public override void Translate(double dx, double dy) { X += dx; Y += dy; }

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
    {
        var b = Bounds;
        dc.DrawEllipse(Filled ? BrushFromColor(Color) : null, MakePen(Color, StrokeWidth),
            new Point(b.Center.X, b.Center.Y), b.Width / 2, b.Height / 2);
    }
}

public class LineAnnotation : Annotation
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    public override Rect Bounds => new Rect(Math.Min(X1, X2), Math.Min(Y1, Y2),
        Math.Abs(X2 - X1), Math.Abs(Y2 - Y1));

    public override void Translate(double dx, double dy)
    {
        X1 += dx; Y1 += dy;
        X2 += dx; Y2 += dy;
    }

    public override double HitDistance(Point doc) => SegmentDistance(doc, X1, Y1, X2, Y2);

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
        => dc.DrawLine(MakePen(Color, StrokeWidth), new Point(X1, Y1), new Point(X2, Y2));
}

public class ArrowAnnotation : Annotation
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }

    public override Rect Bounds => new Rect(Math.Min(X1, X2), Math.Min(Y1, Y2),
        Math.Abs(X2 - X1), Math.Abs(Y2 - Y1));

    public override void Translate(double dx, double dy)
    {
        X1 += dx; Y1 += dy;
        X2 += dx; Y2 += dy;
    }

    public override double HitDistance(Point doc) => SegmentDistance(doc, X1, Y1, X2, Y2);

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
    {
        var pen = MakePen(Color, StrokeWidth);
        var p1 = new Point(X1, Y1);
        var p2 = new Point(X2, Y2);
        dc.DrawLine(pen, p1, p2);

        var angle = Math.Atan2(Y2 - Y1, X2 - X1);
        var head = 10 + StrokeWidth * 2.5;
        var spread = Math.PI * 150 / 180;
        var a1 = angle + spread;
        var a2 = angle - spread;
        dc.DrawLine(pen, p2, new Point(X2 + head * Math.Cos(a1), Y2 + head * Math.Sin(a1)));
        dc.DrawLine(pen, p2, new Point(X2 + head * Math.Cos(a2), Y2 + head * Math.Sin(a2)));
    }
}

/// <summary>
/// 文字标注。用 TextLayout 渲染（而非 FormattedText），以便支持字距（LetterSpacing）与行距；
/// 包围盒也取自 TextLayout 实测宽度，避免按字符数估算导致中文命中框偏窄。
/// </summary>
public class TextAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public string Text { get; set; } = "文字";
    public double FontSize { get; set; } = 24;

    /// <summary>字体族名；空串 = 跟随系统默认字体。</summary>
    public string FontFamilyName { get; set; } = "";
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    /// <summary>字距（像素），0 = 字体默认。</summary>
    public double LetterSpacing { get; set; }
    /// <summary>行距倍数（相对字号），0 = 字体自然行高。</summary>
    public double LineHeightScale { get; set; }
    public TextAlignment Align { get; set; } = TextAlignment.Left;

    // TextLayout 构造不便宜，按「内容 + 排版属性」缓存；X/Y 位置变化不重建。
    [JsonIgnore] private TextLayout? _layout;
    [JsonIgnore] private string _layoutKey = "";

    private TextLayout BuildLayout()
    {
        var key = string.Join('|', Text, FontFamilyName, FontSize, Bold, Italic,
            LetterSpacing, LineHeightScale, (int)Align, Color);
        if (_layout != null && _layoutKey == key) return _layout;

        var typeface = new Typeface(
            string.IsNullOrWhiteSpace(FontFamilyName) ? FontFamily.Default : new FontFamily(FontFamilyName),
            Italic ? FontStyle.Italic : FontStyle.Normal,
            Bold ? FontWeight.Bold : FontWeight.Normal);
        var brush = BrushFromColor(Color);
        var lineHeight = LineHeightScale > 0 ? FontSize * LineHeightScale : 0;

        TextLayout Make(double maxWidth, TextAlignment align) => new(
            Text, typeface, FontSize, brush, align,
            TextWrapping.NoWrap, TextTrimming.None, null, FlowDirection.LeftToRight,
            maxWidth, double.PositiveInfinity, lineHeight, LetterSpacing,
            int.MaxValue, null, null);

        // ★ maxWidth 为无穷大时段落宽度不确定，TextAlignment 不会产生任何行内偏移
        //    （实测左/中/右三组渲染完全一致）。先按左对齐量出自然宽度，
        //    再用该宽度作为段落宽度重建，多行文字的对齐才真正生效。单行时无需重建。
        _layout = Make(double.PositiveInfinity, TextAlignment.Left);
        if (Align != TextAlignment.Left)
        {
            var natural = _layout.WidthIncludingTrailingWhitespace;
            if (!double.IsNaN(natural) && !double.IsInfinity(natural) && natural > 0)
                _layout = Make(natural + 0.5, Align);
        }
        _layoutKey = key;
        return _layout;
    }

    /// <summary>文字内容或排版属性变了：丢弃缓存（属性 setter 无法逐个挂钩，改由调用方在编辑后调用）。</summary>
    public void InvalidateLayout()
    {
        _layout = null;
        _layoutKey = "";
    }

    public override Rect Bounds
    {
        get
        {
            var l = BuildLayout();
            var w = l.WidthIncludingTrailingWhitespace;
            var h = l.Height;
            if (double.IsNaN(w) || double.IsInfinity(w) || w < 1) w = Math.Max(10, FontSize);
            if (double.IsNaN(h) || double.IsInfinity(h) || h < 1) h = FontSize * 1.3;
            return new Rect(X, Y, w, h);
        }
    }

    public override void Translate(double dx, double dy) { X += dx; Y += dy; }

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
            => BuildLayout().Draw(dc, new Point(X, Y));
}

public class FreehandAnnotation : Annotation
{
    public List<DPoint> Points { get; set; } = new();

    public override Rect Bounds
    {
        get
        {
            if (Points.Count == 0) return new Rect(0, 0, 0, 0);
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in Points)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            return new Rect(minX, minY, maxX - minX, maxY - minY);
        }
    }

    public override void Translate(double dx, double dy)
    {
        foreach (var p in Points) { p.X += dx; p.Y += dy; }
    }

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
    {
        // 单点（刚按下还没移动）也要显示：起笔即见圆点，而不是等拖出第二点才出现。
        if (Points.Count == 1)
        {
            var r = Math.Max(0.5, StrokeWidth / 2);
            dc.DrawEllipse(BrushFromColor(Color), null,
                new Point(Points[0].X, Points[0].Y), r, r);
            return;
        }
        if (Points.Count < 2) return;
        var geo = new StreamGeometry();
        using (var sgc = geo.Open())
        {
            sgc.BeginFigure(new Point(Points[0].X, Points[0].Y), false);
            for (var i = 1; i < Points.Count; i++)
                sgc.LineTo(new Point(Points[i].X, Points[i].Y));
            sgc.EndFigure(false);
        }
        dc.DrawGeometry(null, MakePen(Color, StrokeWidth), geo);
    }
}

/// <summary>马赛克：只把「标注框覆盖的那块区域」降采样后逐块硬放大，得到块状像素化。</summary>
public class MosaicAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public double Strength { get; set; } = 12; // 1(轻) .. 30(重)

    public override Rect Bounds => new(X, Y, W, H);

    public override void Translate(double dx, double dy) { X += dx; Y += dy; }

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
    {
        var b = Bounds;
        if (b.Width < 1 || b.Height < 1) return;
        // 块大小 = 整图宽度 / (4×强度)：恢复旧版「整图横向约 4×Strength 块」的语义。
        // 大图(2000px)默认约 42px/块；小截图(330px)默认约 7px/块。
        // ★ 不能用固定像素（Strength×3=36）：330px 截图上 35px 宽的框只算出 1 列，
        //   缩略图变成 1×1 再放大 → 整个框一个纯色大块（实测 bug）。
        var colsTotal = Math.Clamp(Strength * 4, 8, 512);
        var blockPx = Math.Max(2.0, baseImage.Size.Width / colsTotal);
        // 至少 2 列，避免窄框退化成纯色块
        var cols = Math.Clamp((int)Math.Round(b.Width / blockPx), 2, 256);
        var small = SceneRenderer.GetRegionThumb(baseImage, b, cols, cache);
        var sw = small.PixelSize.Width;
        var sh = small.PixelSize.Height;
        if (sw <= 0 || sh <= 0) return;

        // ★ 必须一次性 DrawImage + 最近邻：逐个 1×1 源像素绘制时，默认双线性插值会在
        // 源矩形边界越界采样到 RenderTargetBitmap 的透明黑背景，导致色块发黑 / 混进远处颜色。
        // 最近邻把缩略图每个像素放大成硬色块，正是马赛克想要的效果，且无越界采样。
        using (dc.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
        {
            dc.DrawImage(small, new Rect(0, 0, sw, sh), b);
        }
    }
}

/// <summary>模糊遮挡：只把「标注框覆盖的那块区域」降采样后平滑放大回去（脱敏场景）。</summary>
public class BlurAnnotation : Annotation
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public double Strength { get; set; } = 12;

    public override Rect Bounds => new(X, Y, W, H);

    public override void Translate(double dx, double dy) { X += dx; Y += dy; }

    public override void Draw(DrawingContext dc, Bitmap baseImage, EffectThumbnailCache? cache)
    {
        var b = Bounds;
        if (b.Width < 1 || b.Height < 1) return;
        // 与马赛克同语义：块大小按整图宽度比例，避免小截图上退化成整块纯色。
        var colsTotal = Math.Clamp(Strength * 4, 8, 512);
        var blockPx = Math.Max(2.0, baseImage.Size.Width / colsTotal);
        var cols = Math.Clamp((int)Math.Round(b.Width / blockPx), 2, 256);
        var small = SceneRenderer.GetRegionThumb(baseImage, b, cols, cache);
        dc.DrawImage(small,
            new Rect(0, 0, small.PixelSize.Width, small.PixelSize.Height), b);
    }
}
