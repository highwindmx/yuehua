using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Yuehua.Views;

/// <summary>
/// 紧凑调色盘：色域方块（饱和度 × 明度）+ 竖直色相条 + 水平 Alpha 条。
///
/// 自绘而非用 Avalonia.Controls.ColorPicker，是因为官方 ColorView 的布局最小宽度约 310，
/// 收不下去（实测 &lt;310 时色相条 / Alpha 条会被色域挤掉）。这里按控件尺寸自适应排布，
/// 190×196 即可完整呈现，面积约为原来的 1/3。
///
/// 颜色以 <see cref="Color"/> 双向绑定（含 Alpha），内部用 HsvColor 保存工作值：
/// 直接把 RGB 反推 HSV 的话，拖到 S=0 / V=0 时色相会丢失，标记会跳回红色。
/// </summary>
public class ColorPad : Control
{
    public static readonly StyledProperty<Color> ColorProperty =
        AvaloniaProperty.Register<ColorPad, Color>(nameof(Color), Colors.Red);

    private const double HueWidth = 14;
    private const double AlphaHeight = 12;
    private const double GapX = 6;
    private const double GapY = 8;
    private const double Corner = 4;

    private enum Zone { None, Sv, Hue, Alpha }

    private HsvColor _hsv = HsvColor.FromAhsv(1, 0, 1, 1);
    private Zone _zone = Zone.None;
    private bool _pushing;

    public ColorPad()
    {
        ClipToBounds = true;
        _hsv = new HsvColor(Color);
    }

    public Color Color
    {
        get => GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    private static readonly IBrush SvWhite = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Colors.White, 0),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
        },
    };

    private static readonly IBrush SvBlack = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
            new GradientStop(Colors.Black, 1),
        },
    };

    private static readonly IBrush HueBrush = BuildHueBrush();
    private static readonly IPen EdgePen = new Pen(new SolidColorBrush(Color.FromArgb(90, 120, 120, 128)), 1);

    private static IBrush BuildHueBrush()
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
        };
        for (var i = 0; i <= 6; i++)
            g.GradientStops.Add(new GradientStop(HsvColor.FromAhsv(1, i * 60, 1, 1).ToRgb(), i / 6.0));
        return g;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ColorProperty && !_pushing)
        {
            _hsv = new HsvColor(Color);
            InvalidateVisual();
        }
    }

    // ==================== 布局：三段按控件尺寸自适应 ====================

    private Rect SvRect()
    {
        var w = Math.Max(24, Bounds.Width - HueWidth - GapX);
        var h = Math.Max(24, Bounds.Height - AlphaHeight - GapY);
        return new Rect(0, 0, w, h);
    }

    private Rect HueRect()
    {
        var sv = SvRect();
        return new Rect(sv.Right + GapX, 0, HueWidth, sv.Height);
    }

    private Rect AlphaRect()
    {
        var sv = SvRect();
        return new Rect(0, sv.Bottom + GapY, sv.Width, AlphaHeight);
    }

    // ==================== 绘制 ====================

    public override void Render(DrawingContext context)
    {
        var sv = SvRect();
        var hue = HueRect();
        var alpha = AlphaRect();
        if (sv.Width < 8 || sv.Height < 8) return;

        // 色域：底色 = 当前色相（S=V=1），再叠「白 → 透明」「透明 → 黑」
        context.DrawRectangle(new SolidColorBrush(HsvColor.FromAhsv(1, _hsv.H, 1, 1).ToRgb()), null, sv, Corner, Corner);
        context.DrawRectangle(SvWhite, null, sv, Corner, Corner);
        context.DrawRectangle(SvBlack, null, sv, Corner, Corner);

        // 色相条
        context.DrawRectangle(HueBrush, null, hue, 3, 3);

        // Alpha 条：棋盘格打底 + 当前颜色的透明→不透明渐变
        DrawChecker(context, alpha);
        var opaque = HsvColor.FromAhsv(1, _hsv.H, _hsv.S, _hsv.V).ToRgb();
        var fade = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, opaque.R, opaque.G, opaque.B), 0),
                new GradientStop(Color.FromArgb(255, opaque.R, opaque.G, opaque.B), 1),
            },
        };
        context.DrawRectangle(fade, null, alpha, 3, 3);

        context.DrawRectangle(null, EdgePen, sv, Corner, Corner);
        context.DrawRectangle(null, EdgePen, hue, 3, 3);
        context.DrawRectangle(null, EdgePen, alpha, 3, 3);

        // 三个标记（SV 标记按半径内缩，避免贴边时被裁成半个圆）
        var svR = 5.2;
        DrawDot(context,
            new Point(
                Math.Clamp(sv.X + _hsv.S * sv.Width, sv.X + svR, sv.Right - svR),
                Math.Clamp(sv.Y + (1 - _hsv.V) * sv.Height, sv.Y + svR, sv.Bottom - svR)),
            svR);
        DrawDot(context, new Point(hue.X + hue.Width / 2, hue.Y + _hsv.H / 360.0 * hue.Height), 4.2);
        DrawDot(context, new Point(alpha.X + _hsv.A * alpha.Width, alpha.Y + alpha.Height / 2), 4.2);
    }

    /// <summary>Alpha 条底的棋盘格：用两种透明度交替的小方块表示「这里本来是透明的」。</summary>
    private static void DrawChecker(DrawingContext context, Rect r)
    {
        const double cell = 5;
        var light = new SolidColorBrush(Color.FromArgb(255, 220, 220, 226));
        var dark = new SolidColorBrush(Color.FromArgb(255, 176, 176, 184));
        context.DrawRectangle(light, null, r, 3, 3);
        using (context.PushClip(new RoundedRect(r, 3, 3)))
        {
            var rows = (int)Math.Ceiling(r.Height / cell);
            var cols = (int)Math.Ceiling(r.Width / cell);
            for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    if ((x + y) % 2 == 0) continue;
                    var cw = Math.Min(cell, r.Right - (r.X + x * cell));
                    var ch = Math.Min(cell, r.Bottom - (r.Y + y * cell));
                    context.FillRectangle(dark, new Rect(r.X + x * cell, r.Y + y * cell, cw, ch));
                }
        }
    }

    private static void DrawDot(DrawingContext context, Point p, double radius)
    {
        context.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)), 2.4), p, radius, radius);
        context.DrawEllipse(null, new Pen(Brushes.White, 1.6), p, radius, radius);
    }

    // ==================== 交互 ====================

    private Zone HitZone(Point p)
    {
        if (HueRect().Inflate(3).Contains(p)) return Zone.Hue;
        if (AlphaRect().Inflate(3).Contains(p)) return Zone.Alpha;
        if (SvRect().Contains(p)) return Zone.Sv;
        return Zone.None;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        _zone = HitZone(p);
        if (_zone == Zone.None) return;
        e.Pointer.Capture(this);
        Apply(p);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_zone == Zone.None) return;
        Apply(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_zone == Zone.None) return;
        _zone = Zone.None;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

    private void Apply(Point p)
    {
        var sv = SvRect();
        var hue = HueRect();
        var alpha = AlphaRect();

        switch (_zone)
        {
            case Zone.Sv:
            {
                var s = Clamp01((p.X - sv.X) / sv.Width);
                var v = 1 - Clamp01((p.Y - sv.Y) / sv.Height);
                _hsv = HsvColor.FromAhsv(_hsv.A, _hsv.H, s, v);
                break;
            }
            case Zone.Hue:
            {
                var h = Clamp01((p.Y - hue.Y) / hue.Height) * 360;
                _hsv = HsvColor.FromAhsv(_hsv.A, h, _hsv.S, _hsv.V);
                break;
            }
            case Zone.Alpha:
            {
                var a = Clamp01((p.X - alpha.X) / alpha.Width);
                _hsv = HsvColor.FromAhsv(a, _hsv.H, _hsv.S, _hsv.V);
                break;
            }
            default:
                return;
        }

        _pushing = true;
        try { SetCurrentValue(ColorProperty, _hsv.ToRgb()); }
        finally { _pushing = false; }
        InvalidateVisual();
    }
}
