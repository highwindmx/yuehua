using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Yuehua.Views;

/// <summary>隐私元数据查看 / 去元数据另存。读取与清除都在后台线程执行。</summary>
public partial class MetadataDialog : Window
{
    private readonly Services.LoadedImage? _loaded;
    private readonly string _path;
    private Services.MetadataReport? _report;

    /// <summary>仅用于 XAML 资源可达性（Avalonia 加载器）。</summary>
    public MetadataDialog()
    {
        InitializeComponent();
        _path = "";
        Opened += (_, _) => Services.UiAccessibility.ApplyNames(this);
    }

    public MetadataDialog(Services.LoadedImage loaded, string path) : this()
    {
        _loaded = loaded;
        _path = path;
        Title = $"隐私信息 — {Path.GetFileName(path)}";
        Opened += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_loaded == null) return;
        FileText.Text = Path.GetFileName(_path);
        SummaryText.Text = "正在读取元数据…";
        try
        {
            _report = await Task.Run(() => Services.MetadataService.Read(_loaded, _path));
            SummaryText.Text = _report.Summary;
            SensitiveList.ItemsSource = _report.SensitiveItems;
            OtherList.ItemsSource = _report.OtherItems;
            SensitiveSection.IsVisible = _report.SensitiveItems.Count > 0;
            SensitiveHeader.Text = $"可识别信息（{_report.SensitiveItems.Count} 项）";
            var gps = 0;
            foreach (var item in _report.SensitiveItems)
                if (item.Key.StartsWith("GPS", StringComparison.OrdinalIgnoreCase)) gps++;
            StatusText.Text = gps > 0
                ? $"其中 {gps} 项与 GPS 位置有关。建议清除后再分享图片。"
                : _report.HasConcerns ? "建议在分享 / 上传前清除这些信息。" : "";
        }
        catch (Exception ex)
        {
            SummaryText.Text = "读取失败";
            StatusText.Text = ex.Message;
        }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
        => Services.TitleBarHelper.OnPointerPressed(this, sender, e);

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (_report == null) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        await clipboard.SetTextAsync(_report.PlainText);
        StatusText.Text = "已复制全部元数据";
    }

    private async void OnStripClick(object? sender, RoutedEventArgs e)
    {
        if (_report == null) return;

        var ext = Path.GetExtension(_path).ToLowerInvariant();
        var writable = ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".tif" or ".tiff" or ".avif";
        if (!writable) ext = ".png";

        var def = Path.GetFileNameWithoutExtension(_path) + "_clean" + ext;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "另存为去元数据副本",
            SuggestedFileName = def,
            DefaultExtension = ext,
            FileTypeChoices = new[]
            {
                new FilePickerFileType("图片（不含元数据）")
                {
                    Patterns = new[] { "*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp", "*.tif", "*.tiff", "*.avif" },
                },
            },
        });
        if (file == null) return;

        try
        {
            var keepIcc = KeepIccCheck.IsChecked == true;
            StatusText.Text = "正在写出副本…";
            await Task.Run(() => Services.MetadataService.StripTo(_path, file.Path.LocalPath, keepIcc));
            StatusText.Text = $"已生成去元数据副本：{Path.GetFileName(file.Path.LocalPath)}（原文件未改动）";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"另存失败：{ex.Message}";
        }
    }
}
