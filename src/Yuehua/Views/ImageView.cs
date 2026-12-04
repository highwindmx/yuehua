using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Yuehua.Models;
using Yuehua.Services;
using Yuehua.ViewModels;

namespace Yuehua.Views;

/// <summary>对比分割线手柄：中点平移、两端旋转。</summary>
public enum CompareHandle { None, Middle, RotateA, RotateB }

/// <summary>
/// 图片画布：渲染「底图 + 各标注层 + 进行中的标注」，并把视图变换（缩放/平移/旋转/翻转）应用于坐标。
/// 所有几何以「文档坐标」（显示位图像素空间）存储，由本控件统一映射到屏幕坐标。
/// 对比模式：同一套变换矩阵下，用半平面几何裁剪把「当前图」与「对比图」画在分割线两侧。
/// </summary>
public class ImageView : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<ImageView, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<IEnumerable<AnnotationLayer>?> LayersProperty =
        AvaloniaProperty.Register<ImageView, IEnumerable<AnnotationLayer>?>(nameof(Layers));

    public static readonly StyledProperty<Annotation?> InProgressProperty =
        AvaloniaProperty.Register<ImageView, Annotation?>(nameof(InProgress));

    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(Zoom), 1.0);

    public static readonly StyledProperty<double> OffsetXProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(OffsetX));

    public static readonly StyledProperty<double> OffsetYProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(OffsetY));

    public static readonly StyledProperty<double> RotationProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(Rotation));

    public static readonly StyledProperty<bool> FlipXProperty =
        AvaloniaProperty.Register<ImageView, bool>(nameof(FlipX));

    public static readonly StyledProperty<bool> FlipYProperty =
        AvaloniaProperty.Register<ImageView, bool>(nameof(FlipY));

    public static readonly StyledProperty<ScaleMode> ViewScaleModeProperty =
        AvaloniaProperty.Register<ImageView, ScaleMode>(nameof(ViewScaleMode), ScaleMode.Uniform);

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<ImageView, IBrush?>(nameof(Background), Brushes.Black);

    /// <summary>当前「文档坐标 → 屏幕坐标」的真实缩放比（含适应窗口的 fit 系数），供状态栏显示百分比。</summary>
    public static readonly StyledProperty<double> ActualScaleProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(ActualScale), 1.0);

    // ---------- 新旧图对比 ----------
    public static readonly StyledProperty<Bitmap?> CompareSourceProperty =
        AvaloniaProperty.Register<ImageView, Bitmap?>(nameof(CompareSource));

    public static readonly StyledProperty<bool> CompareActiveProperty =
        AvaloniaProperty.Register<ImageView, bool>(nameof(CompareActive));

    /// <summary>分割线角度（度）。0 = 竖线（左右分），90 = 横线（上下分），任意角度可旋转。</summary>
    public static readonly StyledProperty<double> CompareAngleProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(CompareAngle), 0.0);

    /// <summary>分割线沿法向的偏移，按图片长边的比例（-0.5..0.5）。0 = 过图片中心。</summary>
    public static readonly StyledProperty<double> CompareOffsetProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(CompareOffset), 0.0);

    /// <summary>新旧互换：默认 false = 法向正侧显示当前图；true 则相反。</summary>
    public static readonly StyledProperty<bool> CompareFlipProperty =
        AvaloniaProperty.Register<ImageView, bool>(nameof(CompareFlip));

    /// <summary>对比时是否把当前图的标注画在「新图」一侧。</summary>
    public static readonly StyledProperty<bool> ShowCompareAnnotationsProperty =
        AvaloniaProperty.Register<ImageView, bool>(nameof(ShowCompareAnnotations), true);

    public Bitmap? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public IEnumerable<AnnotationLayer>? Layers { get => GetValue(LayersProperty); set => SetValue(LayersProperty, value); }
    public Annotation? InProgress { get => GetValue(InProgressProperty); set => SetValue(InProgressProperty, value); }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public double OffsetX { get => GetValue(OffsetXProperty); set => SetValue(OffsetXProperty, value); }
    public double OffsetY { get => GetValue(OffsetYProperty); set => SetValue(OffsetYProperty, value); }
    public double Rotation { get => GetValue(RotationProperty); set => SetValue(RotationProperty, value); }
    public bool FlipX { get => GetValue(FlipXProperty); set => SetValue(FlipXProperty, value); }
    public bool FlipY { get => GetValue(FlipYProperty); set => SetValue(FlipYProperty, value); }
    public ScaleMode ViewScaleMode { get => GetValue(ViewScaleModeProperty); set => SetValue(ViewScaleModeProperty, value); }
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public double ActualScale { get => GetValue(ActualScaleProperty); set => SetValue(ActualScaleProperty, value); }

    public Bitmap? CompareSource { get => GetValue(CompareSourceProperty); set => SetValue(CompareSourceProperty, value); }
    public bool CompareActive { get => GetValue(CompareActiveProperty); set => SetValue(CompareActiveProperty, value); }
    public double CompareAngle { get => GetValue(CompareAngleProperty); set => SetValue(CompareAngleProperty, value); }
    public double CompareOffset { get => GetValue(CompareOffsetProperty); set => SetValue(CompareOffsetProperty, value); }
    public bool CompareFlip { get => GetValue(CompareFlipProperty); set => SetValue(CompareFlipProperty, value); }
    public bool ShowCompareAnnotations { get => GetValue(ShowCompareAnnotationsProperty); set => SetValue(ShowCompareAnnotationsProperty, value); }

    // 自定义绘制控件在布局完成前就可能触发首帧渲染，此时 Bounds 往往是 (0,0) 或一个
    // 过渡尺寸，会把图像错误地钉在角落。这里缓存「最终布局尺寸」（Arrange 是布局的最后一步，
    // 其 finalSize 即为控件真实尺寸），所有居中数学都以它为准，确保图像稳定居中。
    private double _arrangedW, _arrangedH;

    // 取「已排布尺寸」为准；极端情况下（Arrange 尚未发生）回退到 Bounds，避免画到 (0,0)。
    private double CanvasW => _arrangedW > 0 ? _arrangedW : Bounds.Width;
    private double CanvasH => _arrangedH > 0 ? _arrangedH : Bounds.Height;

    /// <summary>把文档坐标映射到屏幕坐标的矩阵（供指针交互做坐标反算）。</summary>
    public Matrix GetDisplayMatrix() => ComputeMatrix(CanvasW, CanvasH);

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        if (Math.Abs(_arrangedW - finalSize.Width) > 0.5 || Math.Abs(_arrangedH - finalSize.Height) > 0.5)
        {
            _arrangedW = finalSize.Width;
            _arrangedH = finalSize.Height;
            SyncActualScale(ComputeBaseScale(_arrangedW, _arrangedH)); // 状态栏百分比先跟上
            InvalidateVisual();   // 尺寸变化后强制重绘，使用正确的画布尺寸居中
        }
        return result;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == SourceProperty || e.Property == CompareSourceProperty) _smallCache.Clear();
        if (e.Property == SourceProperty || e.Property == LayersProperty || e.Property == InProgressProperty
            || e.Property == ZoomProperty || e.Property == OffsetXProperty || e.Property == OffsetYProperty
            || e.Property == RotationProperty || e.Property == FlipXProperty || e.Property == FlipYProperty
            || e.Property == ViewScaleModeProperty || e.Property == BackgroundProperty
            || e.Property == CompareSourceProperty || e.Property == CompareActiveProperty
            || e.Property == CompareAngleProperty || e.Property == CompareOffsetProperty
            || e.Property == CompareFlipProperty || e.Property == ShowCompareAnnotationsProperty)
        {
            InvalidateVisual();
        }
    }

    private readonly Dictionary<int, Bitmap> _smallCache = new();

    /// <summary>「文档 1 像素 → 屏幕 1 点」的缩放比（适应窗口时为 fit × Zoom，1:1 时为 Zoom）。</summary>
    private double ComputeBaseScale(double cw, double ch)
    {
        if (Source == null) return Zoom;
        // 文档坐标必须用位图的「逻辑尺寸」Size，而非 PixelSize：
        // Avalonia 的 DrawImage 目标矩形是逻辑坐标，而图片元数据里的 DPI 常非 96
        // （JPEG 多为 72），若混用 PixelSize 会导致底图被放大约 1.33 倍并偏出中心。
        var iw = Source.Size.Width;
        var ih = Source.Size.Height;
        if (ViewScaleMode == ScaleMode.Actual) return Zoom;

        var fit = Math.Min(cw / iw, ch / ih);
        if (!double.IsFinite(fit) || fit <= 0) fit = 1;
        return fit * Zoom;
    }

    private void SyncActualScale(double baseScale)
    {
        // 值未变时不会触发属性变更，因此不会造成 Render 重入循环
        if (Math.Abs(ActualScale - baseScale) > 1e-6) SetValue(ActualScaleProperty, baseScale);
    }

    private Matrix ComputeMatrix(double cw, double ch)
    {
        if (Source == null) return Matrix.Identity;
        var iw = Source.Size.Width;
        var ih = Source.Size.Height;
        var baseScale = ComputeBaseScale(cw, ch);

        var sx = baseScale * (FlipX ? -1 : 1);
        var sy = baseScale * (FlipY ? -1 : 1);

        // ★ Avalonia 的矩阵是行向量约定：p * (A * B) == (p * A) * B，即「左乘先执行」。
        // 因此下面的书写顺序就是实际执行顺序：先把图像中心移到原点 → 缩放/翻转 → 旋转
        // → 最后平移到「画布中心 + 用户平移量」。
        var m = Matrix.CreateTranslation(-iw / 2, -ih / 2);
        m *= Matrix.CreateScale(sx, sy);
        m *= Matrix.CreateRotation(Rotation * Math.PI / 180);
        m *= Matrix.CreateTranslation(cw / 2 + OffsetX, ch / 2 + OffsetY);

        SyncActualScale(baseScale);
        return m;
    }

    public override void Render(DrawingContext context)
    {
        var cw = CanvasW;
        var ch = CanvasH;
        context.DrawRectangle(Background ?? Brushes.Black, null, new Rect(0, 0, cw, ch));
        if (cw <= 0 || ch <= 0) return;
        if (Source == null) return;

        var m = ComputeMatrix(cw, ch);

        if (CompareActive && CompareSource != null)
        {
            DrawCompare(context, cw, ch, m);
            return;
        }

        SceneRenderer.DrawScene(context, Source, Layers ?? Enumerable.Empty<AnnotationLayer>(), m, _smallCache);

        if (InProgress != null)
        {
            using (context.PushTransform(m))
                InProgress.Draw(context, Source, _smallCache);
        }
    }

    // ==================== 新旧图对比 ====================

    /// <summary>
    /// 分割线几何参数：角度 θ 下方向 d=(sinθ,cosθ)、法向 n=(cosθ,-sinθ)（θ=0 为竖线，n 指向右）。
    /// 线过图片中心沿法向偏移 offset×长边。两侧图共用同一个 m，缩放/平移/旋转/翻转天然同步。
    /// </summary>
    private (double dx, double dy, double nx, double ny, Point centerOnLine, double longSide) LineGeom(double w, double h)
    {
        var rad = CompareAngle * Math.PI / 180.0;
        var dx = Math.Sin(rad);
        var dy = Math.Cos(rad);
        var nx = Math.Cos(rad);
        var ny = -Math.Sin(rad);
        var longSide = Math.Max(w, h);
        var p = new Point(w / 2 + nx * CompareOffset * longSide, h / 2 + ny * CompareOffset * longSide);
        return (dx, dy, nx, ny, p, longSide);
    }

    /// <summary>构造半平面多边形（文档坐标），positive=true 取法向正侧。</summary>
    private StreamGeometry HalfPlane(double w, double h, bool positive)
    {
        var (dx, dy, nx, ny, p, _) = LineGeom(w, h);
        var big = (w + h) * 4 + 1000;
        var s = positive ? 1.0 : -1.0;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(p.X - dx * big, p.Y - dy * big), true);
            c.LineTo(new Point(p.X + dx * big, p.Y + dy * big));
            c.LineTo(new Point(p.X + dx * big + s * nx * big, p.Y + dy * big + s * ny * big));
            c.LineTo(new Point(p.X - dx * big + s * nx * big, p.Y - dy * big + s * ny * big));
            c.EndFigure(true);
        }
        return g;
    }

    private void DrawCompare(DrawingContext context, double cw, double ch, Matrix m)
    {
        var w = Source!.Size.Width;
        var h = Source.Size.Height;
        var cmp = CompareSource!;
        var cw2 = cmp.Size.Width;
        var ch2 = cmp.Size.Height;

        // 对比图按「等比居中 fit」对齐到当前图的文档矩形，保证两图叠得准。
        var fit = Math.Min(w / cw2, h / ch2);
        if (!double.IsFinite(fit) || fit <= 0) fit = 1;
        var dw = cw2 * fit;
        var dh = ch2 * fit;
        var dx0 = (w - dw) / 2;
        var dy0 = (h - dh) / 2;

        var newOnPositive = !CompareFlip;
        var layers = Layers ?? Enumerable.Empty<AnnotationLayer>();

        using (context.PushTransform(m))
        {
            // 当前图（含标注）一侧
            using (context.PushGeometryClip(HalfPlane(w, h, newOnPositive)))
            {
                context.DrawImage(Source, new Rect(0, 0, w, h), new Rect(0, 0, w, h));
                if (ShowCompareAnnotations)
                {
                    foreach (var layer in layers)
                    {
                        if (!layer.Visible) continue;
                        foreach (var ann in layer.Items)
                            ann.Draw(context, Source, _smallCache);
                    }
                    if (InProgress != null)
                        InProgress.Draw(context, Source, _smallCache);
                }
            }

            // 对比图一侧
            using (context.PushGeometryClip(HalfPlane(w, h, !newOnPositive)))
            {
                context.DrawImage(cmp, new Rect(0, 0, cw2, ch2), new Rect(dx0, dy0, dw, dh));
            }
        }

        DrawDivider(context, cw, ch, m, w, h);
    }

    /// <summary>屏幕空间的分割线几何：中点 SP、单位方向 (sdx,sdy)、两个旋转手柄 A/B 与手柄半径。</summary>
    private (Point SP, double sdx, double sdy, Point A, Point B, double R) DividerGeom(double cw, double ch, Matrix m, double w, double h)
    {
        var (dx, dy, _, _, p, _) = LineGeom(w, h);
        var sp = m.Transform(p);
        var p2 = m.Transform(new Point(p.X + dx * 100, p.Y + dy * 100));
        var vx = p2.X - sp.X;
        var vy = p2.Y - sp.Y;
        var len = Math.Sqrt(vx * vx + vy * vy);
        if (len < 1e-6) { vx = dx; vy = dy; len = 1; }
        var sdx = vx / len;
        var sdy = vy / len;
        var r = Math.Clamp(Math.Min(cw, ch) * 0.32, 46, 260);
        var a = new Point(sp.X + sdx * r, sp.Y + sdy * r);
        var b = new Point(sp.X - sdx * r, sp.Y - sdy * r);
        return (sp, sdx, sdy, a, b, r);
    }

    private static readonly Pen DividerShadowPen = new(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), 3.4);
    private static readonly Pen DividerPen = new(new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)), 1.5);
    private static readonly IBrush HandleFill = new SolidColorBrush(Color.FromArgb(225, 250, 250, 252));
    private static readonly Pen HandlePen = new(new SolidColorBrush(Color.FromArgb(255, 30, 30, 36)), 1.4);
    private static readonly IBrush HandleMark = new SolidColorBrush(Color.FromArgb(255, 30, 30, 36));

    private void DrawDivider(DrawingContext context, double cw, double ch, Matrix m, double w, double h)
    {
        var (sp, sdx, sdy, a, b, r) = DividerGeom(cw, ch, m, w, h);
        var ext = Math.Max(cw, ch) * 2;
        var l1 = new Point(sp.X - sdx * ext, sp.Y - sdy * ext);
        var l2 = new Point(sp.X + sdx * ext, sp.Y + sdy * ext);

        // 先描一圈深色底，保证在亮图 / 暗图上都能看清
        context.DrawLine(DividerShadowPen, l1, l2);
        context.DrawLine(DividerPen, l1, l2);

        // 中点手柄的双向箭头沿「法向」绘制 —— 拖动就是沿法向平移，故箭头须随分割线旋转。
        // 屏幕方向 (sdx,sdy) 的法向取 (sdy,-sdx)：angle=0 时线竖直向下，法向正好朝右。
        DrawHandle(context, sp, 10, sdy, -sdx, middle: true);
        DrawHandle(context, a, 8, 0, 0, middle: false);
        DrawHandle(context, b, 8, 0, 0, middle: false);
    }

    private void DrawHandle(DrawingContext context, Point p, double radius, double ax, double ay, bool middle)
    {
        context.DrawEllipse(HandleFill, HandlePen, p, radius, radius);
        if (middle)
        {
            // 中点：沿法向的双向箭头，提示「拖动平移」（随分割线角度旋转）
            var pen = new Pen(HandleMark, 1.3);
            var px = -ay;
            var py = ax;
            var l = radius * 0.62;
            var s = new Point(p.X - ax * l, p.Y - ay * l);
            var e = new Point(p.X + ax * l, p.Y + ay * l);
            context.DrawLine(pen, s, e);
            // 左箭头翼：从 s 沿 +a 回折，再向 ±perp 张开
            var sB = new Point(s.X + ax * 3.2, s.Y + ay * 3.2);
            context.DrawLine(pen, s, new Point(sB.X + px * 2.8, sB.Y + py * 2.8));
            context.DrawLine(pen, s, new Point(sB.X - px * 2.8, sB.Y - py * 2.8));
            // 右箭头翼
            var eB = new Point(e.X - ax * 3.2, e.Y - ay * 3.2);
            context.DrawLine(pen, e, new Point(eB.X + px * 2.8, eB.Y + py * 2.8));
            context.DrawLine(pen, e, new Point(eB.X - px * 2.8, eB.Y - py * 2.8));
        }
        else
        {
            // 端点：小圆点，提示「拖动旋转」
            context.DrawEllipse(HandleMark, null, p, 2.2, 2.2);
        }
    }

    // ---------- 手柄命中与拖动计算（供 MainWindow 的指针事件调用）----------

    private static double Dist(Point a, Point b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>命中检测：屏幕坐标下哪个手柄被按下（中点优先）。</summary>
    public CompareHandle HitTestCompareHandle(Point screen)
    {
        if (!CompareActive || CompareSource == null || Source == null) return CompareHandle.None;
        var m = ComputeMatrix(CanvasW, CanvasH);
        var (sp, _, _, a, b, _) = DividerGeom(CanvasW, CanvasH, m, Source.Size.Width, Source.Size.Height);
        if (Dist(screen, sp) <= 15) return CompareHandle.Middle;
        if (Dist(screen, a) <= 13) return CompareHandle.RotateA;
        if (Dist(screen, b) <= 13) return CompareHandle.RotateB;
        return CompareHandle.None;
    }

    /// <summary>
    /// 由屏幕拖动点算出新的 (角度, 偏移)。中点手柄改偏移；端点手柄改角度。
    /// 端点 B 与线方向相反，故角度再加 180°。
    /// </summary>
    public (double Angle, double Offset) ComputeCompareFromDrag(Point screen, CompareHandle handle)
    {
        var cw = CanvasW;
        var ch = CanvasH;
        var m = ComputeMatrix(cw, ch);
        var w = Source!.Size.Width;
        var h = Source.Size.Height;
        var rad = CompareAngle * Math.PI / 180.0;
        var nx = Math.Cos(rad);
        var ny = -Math.Sin(rad);
        var center = new Point(w / 2, h / 2);
        var longSide = Math.Max(w, h);

        Point doc;
        try { doc = m.Invert().Transform(screen); }
        catch { doc = screen; }

        if (handle == CompareHandle.Middle)
        {
            var off = ((doc.X - center.X) * nx + (doc.Y - center.Y) * ny) / longSide;
            return (CompareAngle, Math.Clamp(off, -0.5, 0.5));
        }

        // 旋转：用「图片中心 → 鼠标文档位置」的向量定方向；θ 定义为 d=(sinθ,cosθ)，故 θ=atan2(dx,dy)
        var vx = doc.X - center.X;
        var vy = doc.Y - center.Y;
        var ang = Math.Atan2(vx, vy) * 180.0 / Math.PI;
        if (handle == CompareHandle.RotateB) ang += 180;
        ang = (ang % 360 + 360) % 360;
        return (ang, CompareOffset);
    }
}
