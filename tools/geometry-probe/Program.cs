using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;

var lifetime = new ClassicDesktopStyleApplicationLifetime();
AppBuilder.Configure<ProbeApp>().UsePlatformDetect().SetupWithLifetime(lifetime);

var icon = new Path
{
    Width = 17, Height = 17, Stretch = Stretch.Uniform,
    Stroke = new ImmutableSolidColorBrush(Colors.White), StrokeThickness = 1.55,
    Data = StreamGeometry.Parse("M4 9.5 L7 9.5 L11 6 L11 18 L7 14.5 L4 14.5 Z M14.5 9 A4 4 0 0 1 14.5 15 M17 6.5 A7.5 7.5 0 0 1 17 17.5")
};
var button = new Button
{
    Width = 32, Height = 30, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
    Content = icon
};
var slider = new Slider
{
    Width = 56, Height = 30, Minimum = 0, Maximum = 1, Value = 0.5,
    VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
    RenderTransform = new TranslateTransform { Y = -8.5 }
};
var valueText = new TextBlock
{
    Text = "50%", FontSize = 11, Width = 30, TextAlignment = TextAlignment.Right,
    VerticalAlignment = VerticalAlignment.Center, Foreground = new ImmutableSolidColorBrush(Color.Parse("#8C8C96"))
};
var row = new StackPanel
{
    Orientation = Orientation.Horizontal, Height = 34, VerticalAlignment = VerticalAlignment.Center,
    Children = { button, slider, valueText }
};
var window = new Window
{
    Width = 300, Height = 80, Position = new PixelPoint(-3000, -3000),
    Background = new ImmutableSolidColorBrush(Color.Parse("#1D1D21")), Content = row
};

var outPath = System.IO.Path.Combine(AppContext.BaseDirectory, "volume-probe.png");
window.Opened += (_, _) => DispatcherTimer.RunOnce(() =>
{
    Console.WriteLine($"Button={button.Bounds}  Slider={slider.Bounds}");
    var desc = slider.GetVisualDescendants().ToList();
    var trackBg = desc.OfType<Border>().FirstOrDefault(b => b.Name == "TrackBackground");
    var thumb = desc.OfType<Thumb>().FirstOrDefault();
    if (trackBg != null && thumb != null)
    {
        var tc = trackBg.TranslatePoint(new Point(0, 0), slider)!.Value.Y + trackBg.Bounds.Height / 2;
        var th = thumb.TranslatePoint(new Point(0, 0), slider)!.Value.Y + thumb.Bounds.Height / 2;
        var ic = icon.TranslatePoint(new Point(0, 0), slider)!.Value.Y + icon.Bounds.Height / 2;
        Console.WriteLine($"icon={ic:F2} track={tc:F2} thumb={th:F2} (track-icon={tc - ic:F2}, thumb-icon={th - ic:F2})");
    }
    var bitmap = new RenderTargetBitmap(new PixelSize(300, 80), new Vector(2, 2));
    bitmap.Render(row);
    bitmap.Save(outPath);
    Console.WriteLine($"PNG -> {outPath}");
    window.Close();
}, TimeSpan.FromMilliseconds(500));

lifetime.MainWindow = window;
lifetime.Start(Array.Empty<string>());

public class ProbeApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
}
