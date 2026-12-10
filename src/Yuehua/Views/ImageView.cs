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

/// <summary>裁剪框手柄：New = 在框外按下，重新拉一个框。</summary>
public enum CropHandle { None, New, Move, N, S, E, W, NE, NW, SE, SW }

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

    // ---------- 裁剪 ----------
    public static readonly StyledProperty<bool> CropActiveProperty =
        AvaloniaProperty.Register<ImageView, bool>(nameof(CropActive));

    /// <summary>裁剪框（文档坐标）。</summary>
    public static readonly StyledProperty<Rect> CropRectProperty =
        AvaloniaProperty.Register<ImageView, Rect>(nameof(CropRect));

    /// <summary>裁剪宽高比（宽 / 高）；0 = 自由。</summary>
    public static readonly StyledProperty<double> CropAspectProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(CropAspect));

    // ---------- 画笔光标预览：起笔前就能看到落点范围，且随粗细滑条实时变化 ----------
    public static readonly StyledProperty<bool> PenCursorVisibleProperty =
        AvaloniaProperty.Register<ImageView, bool>(nameof(PenCursorVisible));

    /// <summary>画笔落点（文档坐标）；null = 不在画布上。</summary>
    public static readonly StyledProperty<Point?> PenCursorPosProperty =
        AvaloniaProperty.Register<ImageView, Point?>(nameof(PenCursorPos));

    /// <summary>当前画笔粗细（文档像素），由 VM 的 StrokeWidth 绑定，改滑条立即重绘预览圈。</summary>
    /// <summary>当前被选中（可拖动）的标注：画一圈虚线框，给出「拖的是谁」的即时反馈。</summary>
    public static readonly StyledProperty<Annotation?> SelectedAnnotationProperty =
        AvaloniaProperty.Register<ImageView, Annotation?>(nameof(SelectedAnnotation));

    /// <summary>框选出的多个标注：绘制虚线框并支持整体拖动。为空时回退到 SelectedAnnotation。</summary>
    public static readonly StyledProperty<IReadOnlyList<Annotation>?> SelectedAnnotationsProperty =
        AvaloniaProperty.Register<ImageView, IReadOnlyList<Annotation>?>(nameof(SelectedAnnotations));

    /// <summary>框选橡皮筋矩形（屏幕坐标）；null = 当前没有正在拉的选框。</summary>
    public static readonly StyledProperty<Rect?> MarqueeRectProperty =
        AvaloniaProperty.Register<ImageView, Rect?>(nameof(MarqueeRect));

    public static readonly StyledProperty<double> PenCursorStrokeWidthProperty =
        AvaloniaProperty.Register<ImageView, double>(nameof(PenCursorStrokeWidth), 3.0);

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

    public bool CropActive { get => GetValue(CropActiveProperty); set => SetValue(CropActiveProperty, value); }
    public Rect CropRect { get => GetValue(CropRectProperty); set => SetValue(CropRectProperty, value); }
    public double CropAspect { get => GetValue(CropAspectProperty); set => SetValue(CropAspectProperty, value); }

    public Annotation? SelectedAnnotation { get => GetValue(SelectedAnnotationProperty); set => SetValue(SelectedAnnotationProperty, value); }
    public IReadOnlyList<Annotation>? SelectedAnnotations { get => GetValue(SelectedAnnotationsProperty); set => SetValue(SelectedAnnotationsProperty, value); }
    public Rect? MarqueeRect { get => GetValue(MarqueeRectProperty); set => SetValue(MarqueeRectProperty, value); }
    public bool PenCursorVisible { get => GetValue(PenCursorVisibleProperty); set => SetValue(PenCursorVisibleProperty, value); }
    public Point? PenCursorPos { get => GetValue(PenCursorPosProperty); set => SetValue(PenCursorPosProperty, value); }
    public double PenCursorStrokeWidth { get => GetValue(PenCursorStrokeWidthProperty); set => SetValue(PenCursorStrokeWidthProperty, value); }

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
            || e.Property == CompareFlipProperty || e.Property == ShowCompareAnnotationsProperty
            || e.Property == CropActiveProperty || e.Property == CropRectProperty
            || e.Property == CropAspectProperty
            || e.Property == SelectedAnnotationProperty
            || e.Property == SelectedAnnotationsProperty || e.Property == MarqueeRectProperty
            || e.Property == PenCursorVisibleProperty || e.Property == PenCursorPosProperty
            || e.Property == PenCursorStrokeWidthProperty)
        {
            InvalidateVisual();
        }
    }

    private readonly EffectThumbnailCache _smallCache = new();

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
        else
        {
            DrawSelection(context, m);
            DrawMarquee(context);
        }

        // 画笔光标：只在标注模式（画笔）下由视图层置 PenCursorVisible，画在内容之上。
        // 半径用屏幕像素固定可见（不随缩放缩成一个点），但按笔宽的屏幕实际尺寸给出。
        if (PenCursorVisible && PenCursorPos is Point cp && !CropActive)
            DrawPenCursor(context, m, cp);

        if (CropActive) DrawCrop(context, m);
    }

    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.FromArgb(255, 90, 170, 255));

    /// <summary>选中标注的虚线包围框（文档空间绘制，线宽按缩放反算，屏幕观感恒定 1.5px）。</summary>
    private void DrawSelection(DrawingContext context, Matrix m)
    {
        IReadOnlyList<Annotation>? items = SelectedAnnotations is { Count: > 0 } multi
            ? multi
            : SelectedAnnotation is { } one ? new[] { one } : null;
        if (items == null) return;

        var s = Math.Max(ActualScale, 1e-4);
        var pen = new Pen(SelectionBrush, 1.4 / s)
        {
            DashStyle = new DashStyle(new double[] { 5, 4 }, 0),
        };
        using (context.PushTransform(m))
        {
            foreach (var sel in items)
            {
                var b = sel.Bounds;
                var pad = 3 / s;
                var w = Math.Max(b.Width, 4) + pad * 2;
                var h = Math.Max(b.Height, 4) + pad * 2;
                var r = new Rect(b.X - pad, b.Y - pad, w, h);
                context.DrawRectangle(null, pen, r, 3 / s, 3 / s);
            }
        }
    }

    private static readonly IBrush MarqueeFill = new SolidColorBrush(Color.FromArgb(28, 90, 170, 255));

    /// <summary>框选橡皮筋（屏幕坐标，不随图像变换）。</summary>
    private void DrawMarquee(DrawingContext context)
    {
        if (MarqueeRect is not { } r || r.Width < 0.5 || r.Height < 0.5) return;
        var pen = new Pen(SelectionBrush, 1.2)
        {
            DashStyle = new DashStyle(new double[] { 4, 3 }, 0),
        };
        context.DrawRectangle(MarqueeFill, pen, r);
    }

    private static readonly IBrush PenCursorFill = new SolidColorBrush(Color.FromArgb(35, 255, 255, 255));
    private static readonly IPen PenCursorOutline = new Pen(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), 1.2);
    private static readonly IPen PenCursorShadow = new Pen(new SolidColorBrush(Color.FromArgb(160, 20, 20, 24)), 2.6);

    /// <summary>画笔预览：白色描边 + 阴影双环，在深浅底色上都可见；直径 = 笔宽在屏幕上的实际尺寸。</summary>
    private void DrawPenCursor(DrawingContext context, Matrix m, Point docPos)
    {
        var screen = m.Transform(docPos);
        var scale = ComputeBaseScale(CanvasW, CanvasH);
        var r = Math.Max(3, PenCursorStrokeWidth * scale / 2);
        context.DrawEllipse(PenCursorFill, PenCursorShadow, screen, r, r);
        context.DrawEllipse(null, PenCursorOutline, screen, r, r);
    }

    // ==================== 裁剪框 ====================

    private static readonly IBrush CropDimBrush = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));
    private static readonly IBrush CropHandleFill = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
    private static readonly IBrush CropGridBrush = new SolidColorBrush(Color.FromArgb(85, 255, 255, 255));

    private void DrawCrop(DrawingContext context, Matrix m)
    {
        if (Source == null) return;
        var docW = Source.Size.Width;
        var docH = Source.Size.Height;
        var r = CropRect;
        if (r.Width < 1 || r.Height < 1 || docW <= 0 || docH <= 0) return;

        var s = Math.Max(ActualScale, 0.0001);
        var border = new Pen(Brushes.White, 1.5 / s);
        var shadow = new Pen(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 3.6 / s);
        var grid = new Pen(CropGridBrush, 1 / s);
        var handlePen = new Pen(new SolidColorBrush(Color.FromArgb(255, 28, 28, 34)), 1.2 / s);
        var hr = 5.2 / s;

        using (context.PushTransform(m))
        {
            // 框外压暗（四条矩形，避免 even-odd 几何在不同渲染后端上的差异）
            if (r.Y > 0) context.FillRectangle(CropDimBrush, new Rect(0, 0, docW, r.Y));
            if (r.Bottom < docH) context.FillRectangle(CropDimBrush, new Rect(0, r.Bottom, docW, docH - r.Bottom));
            if (r.X > 0) context.FillRectangle(CropDimBrush, new Rect(0, r.Y, r.X, r.Height));
            if (r.Right < docW) context.FillRectangle(CropDimBrush, new Rect(r.Right, r.Y, docW - r.Right, r.Height));

            // 三分线，帮助构图 / 证件照头部定位
            for (var i = 1; i <= 2; i++)
            {
                var x = r.X + r.Width * i / 3.0;
                var y = r.Y + r.Height * i / 3.0;
                context.DrawLine(grid, new Point(x, r.Y), new Point(x, r.Bottom));
                context.DrawLine(grid, new Point(r.X, y), new Point(r.Right, y));
            }

            context.DrawRectangle(null, shadow, r);
            context.DrawRectangle(null, border, r);

            foreach (var p in CropHandlePoints(r))
                context.DrawEllipse(CropHandleFill, handlePen, p, hr, hr);
        }
    }

    /// <summary>裁剪框 8 个手柄的文档坐标（角 → 边中点）。</summary>
    private static IEnumerable<Point> CropHandlePoints(Rect r)
    {
        var cx = r.X + r.Width / 2;
        var cy = r.Y + r.Height / 2;
        yield return new Point(r.X, r.Y);              // NW
        yield return new Point(cx, r.Y);               // N
        yield return new Point(r.Right, r.Y);          // NE
        yield return new Point(r.Right, cy);           // E
        yield return new Point(r.Right, r.Bottom);     // SE
        yield return new Point(cx, r.Bottom);          // S
        yield return new Point(r.X, r.Bottom);         // SW
        yield return new Point(r.X, cy);               // W
    }

    /// <summary>裁剪框手柄命中检测（屏幕坐标）。框内未命中手柄返回 Move，框外返回 New。</summary>
    public CropHandle HitTestCrop(Point screen)
    {
        if (!CropActive || Source == null) return CropHandle.None;
        var r = CropRect;
        if (r.Width < 1 || r.Height < 1) return CropHandle.None;

        var m = ComputeMatrix(CanvasW, CanvasH);
        var handles = new[]
        {
            CropHandle.NW, CropHandle.N, CropHandle.NE, CropHandle.E,
            CropHandle.SE, CropHandle.S, CropHandle.SW, CropHandle.W,
        };
        var pts = CropHandlePoints(r).ToArray();
        for (var i = 0; i < pts.Length; i++)
        {
            var sp = m.Transform(pts[i]);
            if (Dist(sp, screen) <= 13) return handles[i];
        }

        Point doc;
        try { doc = m.Invert().Transform(screen); }
        catch { return CropHandle.None; }

        if (r.Contains(doc)) return CropHandle.Move;
        if (doc.X >= 0 && doc.Y >= 0 && doc.X <= Source.Size.Width && doc.Y <= Source.Size.Height)
            return CropHandle.New;
        return CropHandle.None;
    }

    /// <summary>
    /// 根据拖动更新裁剪框。startRect 是按下时的框；startDoc 是按下时的文档坐标；
    /// handle = New 时从 startDoc 重新拉框。返回已约束在图片范围内、并满足 aspect 的矩形。
    /// </summary>
    public Rect UpdateCropRect(Rect startRect, Point startDoc, Point cur, CropHandle handle,
        double aspect, Size docSize)
    {
        var docW = docSize.Width;
        var docH = docSize.Height;
        if (docW <= 0 || docH <= 0) return startRect;
        if (aspect <= 0 || !double.IsFinite(aspect)) aspect = 0;

        const double minSize = 12;
        var minW = Math.Min(minSize, docW);
        var minH = Math.Min(minSize, docH);

        if (handle == CropHandle.None || handle == CropHandle.Move)
        {
            if (handle == CropHandle.None) return startRect;
            var x = Math.Clamp(startRect.X + (cur.X - startDoc.X), 0, Math.Max(0, docW - startRect.Width));
            var y = Math.Clamp(startRect.Y + (cur.Y - startDoc.Y), 0, Math.Max(0, docH - startRect.Height));
            return new Rect(x, y, startRect.Width, startRect.Height);
        }

        if (handle == CropHandle.New)
        {
            var w = Math.Max(Math.Abs(cur.X - startDoc.X), minW);
            var h = Math.Max(Math.Abs(cur.Y - startDoc.Y), minH);
            if (aspect > 0)
            {
                if (w / h > aspect) h = w / aspect;
                else w = h * aspect;
            }
            var l = cur.X >= startDoc.X ? startDoc.X : startDoc.X - w;
            var t = cur.Y >= startDoc.Y ? startDoc.Y : startDoc.Y - h;
            return FitRect(new Rect(l, t, w, h), docW, docH, aspect);
        }

        var left = startRect.X;
        var top = startRect.Y;
        var right = startRect.Right;
        var bottom = startRect.Bottom;

        switch (handle)
        {
            case CropHandle.W: left = Math.Min(cur.X, right - minW); break;
            case CropHandle.E: right = Math.Max(cur.X, left + minW); break;
            case CropHandle.N: top = Math.Min(cur.Y, bottom - minH); break;
            case CropHandle.S: bottom = Math.Max(cur.Y, top + minH); break;
            case CropHandle.NW: left = Math.Min(cur.X, right - minW); top = Math.Min(cur.Y, bottom - minH); break;
            case CropHandle.NE: right = Math.Max(cur.X, left + minW); top = Math.Min(cur.Y, bottom - minH); break;
            case CropHandle.SW: left = Math.Min(cur.X, right - minW); bottom = Math.Max(cur.Y, top + minH); break;
            case CropHandle.SE: right = Math.Max(cur.X, left + minW); bottom = Math.Max(cur.Y, top + minH); break;
        }

        var rw = right - left;
        var rh = bottom - top;

        if (aspect > 0)
        {
            // 以拖动幅度较大的一边为准，另一边按比例补齐
            if (rw / rh > aspect) rh = rw / aspect;
            else rw = rh * aspect;

            switch (handle)
            {
                case CropHandle.NW: left = right - rw; top = bottom - rh; break;
                case CropHandle.NE: top = bottom - rh; right = left + rw; break;
                case CropHandle.SW: left = right - rw; bottom = top + rh; break;
                case CropHandle.SE: right = left + rw; bottom = top + rh; break;
                case CropHandle.E: top = startRect.Y + startRect.Height / 2 - rh / 2; right = left + rw; break;
                case CropHandle.W: top = startRect.Y + startRect.Height / 2 - rh / 2; left = right - rw; break;
                case CropHandle.S: left = startRect.X + startRect.Width / 2 - rw / 2; bottom = top + rh; break;
                case CropHandle.N: left = startRect.X + startRect.Width / 2 - rw / 2; top = bottom - rh; break;
            }
        }

        return FitRect(new Rect(left, top, rw, rh), docW, docH, aspect);
    }

    /// <summary>把矩形收进图片范围；锁定比例时按比例缩到能放下为止。</summary>
    private static Rect FitRect(Rect r, double docW, double docH, double aspect)
    {
        var w = Math.Min(Math.Max(r.Width, 1), docW);
        var h = Math.Min(Math.Max(r.Height, 1), docH);
        if (aspect > 0)
        {
            if (w / h > aspect) w = h * aspect;
            else h = w / aspect;
            if (w > docW) { w = docW; h = w / aspect; }
            if (h > docH) { h = docH; w = h * aspect; }
        }
        var x = Math.Clamp(r.X, 0, Math.Max(0, docW - w));
        var y = Math.Clamp(r.Y, 0, Math.Max(0, docH - h));
        return new Rect(x, y, w, h);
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

    /// <summary>
    /// 文字命中检测：从最上层往下找，屏幕坐标落在哪个文字标注的包围盒内就返回它。
    /// 用于「选择工具下拖动文字 / 双击编辑」。包围盒按文档坐标，需先反算到文档空间。
    /// </summary>
    public TextAnnotation? HitTestText(Point screen, bool onlyVisibleLayers = true)
    {
        if (Source == null || Layers == null) return null;
        var layers = Layers.ToList();
        Point doc;
        try { doc = ComputeMatrix(CanvasW, CanvasH).Invert().Transform(screen); }
        catch { return null; }

        // 反向遍历：后画的在上层，优先命中
        for (var li = layers.Count - 1; li >= 0; li--)
        {
            var layer = layers[li];
            if (onlyVisibleLayers && !layer.Visible) continue;
            for (var i = layer.Items.Count - 1; i >= 0; i--)
            {
                if (layer.Items[i] is not TextAnnotation t) continue;
                var b = t.Bounds;
                // 给几个像素容差，便于小字也能点中（用 X+Width 避免 Right 属性/方法歧义）
                if (doc.X >= b.X - 3 && doc.X <= b.X + b.Width + 3 &&
                    doc.Y >= b.Y - 3 && doc.Y <= b.Y + b.Height + 3)
                    return t;
            }
        }
        return null;
    }

    /// <summary>
    /// 标注命中检测（屏幕坐标）：从最上层（最后一个图层 / 最后添加的标注）往下找，
    /// 返回距离指针最近、且在容差内的那个标注。layerId 传 &gt;0 时只在该图层内找。
    /// 线 / 箭头按线段距离命中，其余按包围盒膨胀命中，容差随缩放反算（屏幕恒定约 6px）。
    /// </summary>
    public Annotation? HitTestAnnotation(Point screen, int layerId = 0, bool onlyVisibleLayers = true)
    {
        if (Source == null || Layers == null) return null;
        var layers = Layers.ToList();
        if (Math.Abs(ActualScale) < 1e-6) return null;

        Point doc;
        try { doc = ComputeMatrix(CanvasW, CanvasH).Invert().Transform(screen); }
        catch { return null; }

        var tol = 6 / Math.Max(ActualScale, 1e-4);
        Annotation? best = null;
        var bestDist = double.MaxValue;

        for (var li = layers.Count - 1; li >= 0; li--)
        {
            var layer = layers[li];
            if (onlyVisibleLayers && !layer.Visible) continue;
            if (layerId > 0 && layer.Id != layerId) continue;
            for (var i = layer.Items.Count - 1; i >= 0; i--)
            {
                var a = layer.Items[i];
                var d = a.HitDistance(doc);
                var limit = tol + a.StrokeWidth / 2;
                if (d > limit) continue;
                // 后画的在上层：同一 tolerate 距离内优先取上层，故先遇到就收（除非更近但上层已命中）
                if (d < bestDist) { best = a; bestDist = d; }
                break;
            }
            if (best != null) break;
        }
        return best;
    }

    /// <summary>
    /// 框选命中：返回屏幕矩形内（包围盒相交）的全部标注，用于「选择」工具的框选形态。
    /// 包围盒先按显示矩阵投到屏幕再比较，旋转 / 翻转下同样成立。
    /// </summary>
    public IReadOnlyList<Annotation> HitTestAnnotations(Rect screenRect)
    {
        if (Source == null || Layers == null) return Array.Empty<Annotation>();
        if (screenRect.Width < 1 || screenRect.Height < 1) return Array.Empty<Annotation>();

        var m = ComputeMatrix(CanvasW, CanvasH);
        var result = new List<Annotation>();
        foreach (var layer in Layers)
        {
            if (!layer.Visible) continue;
            foreach (var a in layer.Items)
            {
                var b = a.Bounds;
                if (b.Width <= 0 && b.Height <= 0) continue;
                var p0 = m.Transform(new Point(b.X, b.Y));
                var p1 = m.Transform(new Point(b.Right, b.Y));
                var p2 = m.Transform(new Point(b.Right, b.Bottom));
                var p3 = m.Transform(new Point(b.X, b.Bottom));
                var minX = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
                var minY = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
                var maxX = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
                var maxY = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
                // 水平 / 竖直直线的包围盒宽或高为 0，外扩 3px 才能被框选命中
                const double pad = 3;
                var bounds = new Rect(minX - pad, minY - pad,
                    maxX - minX + pad * 2, maxY - minY + pad * 2);
                if (bounds.Intersects(screenRect))
                    result.Add(a);
            }
        }
        return result;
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
