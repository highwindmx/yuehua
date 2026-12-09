using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Yuehua.Views;

/// <summary>
/// 把当前图片的原始文件字节转为 Base64（不做二次编码，保证与文件完全一致）。
/// 大图只预览前 20 万字符；复制 / 保存始终使用完整内容。
/// </summary>
public partial class Base64Dialog : Window
{
    private const int PreviewLimit = 200_000;

    private readonly string _path;
    private string _raw = "";
    private string _full = "";
    private string _mime = "application/octet-stream";
    private long _fileBytes;

    /// <summary>仅用于 XAML 资源可达性（Avalonia 加载器）。</summary>
    public Base64Dialog()
    {
        InitializeComponent();
        _path = "";
        Opened += (_, _) => Services.UiAccessibility.ApplyNames(this);
    }

    public Base64Dialog(string path) : this()
    {
        _path = path;
        Title = $"转为 Base64 — {Path.GetFileName(path)}";
        Opened += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var fi = new FileInfo(_path);
            _fileBytes = fi.Exists ? fi.Length : 0;
            _mime = MimeOf(_path);
            var bytes = await File.ReadAllBytesAsync(_path);
            _raw = await Task.Run(() => Convert.ToBase64String(bytes));
            Refresh();
            StatusText.Text = "编码完成";
        }
        catch (Exception ex)
        {
            InfoText.Text = "读取失败";
            StatusText.Text = ex.Message;
        }
    }

    private void Refresh()
    {
        _full = PrefixCheck.IsChecked == true ? $"data:{_mime};base64,{_raw}" : _raw;
        if (_full.Length > PreviewLimit)
        {
            Base64Box.Text = _full[..PreviewLimit] + "\n\n…（仅预览前 20 万字符；复制 / 保存均为完整内容）";
            HintText.Text = "内容较长，编辑框仅作预览，不会截断复制或保存的结果。";
        }
        else
        {
            Base64Box.Text = _full;
            HintText.Text = _raw.Length == 0 ? "" : "Base64 内容可直接复制到网页、Markdown 或代码中使用。";
        }

        InfoText.Text = $"原文件 {FormatSize(_fileBytes)}  ·  Base64 {FormatSize(_full.Length)}  ·  {_mime}";
    }

    private void OnPrefixChanged(object? sender, RoutedEventArgs e)
    {
        if (_raw.Length > 0) Refresh();
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
        => Services.TitleBarHelper.OnPointerPressed(this, sender, e);

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (_full.Length == 0) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        await clipboard.SetTextAsync(_full);
        StatusText.Text = $"已复制 {FormatSize(_full.Length)} 的 Base64 到剪贴板";
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_full.Length == 0) return;
        var def = Path.GetFileNameWithoutExtension(_path) + "_base64.txt";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存 Base64 文本",
            SuggestedFileName = def,
            DefaultExtension = ".txt",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("文本") { Patterns = new[] { "*.txt" } },
            },
        });
        if (file == null) return;

        try
        {
            await File.WriteAllTextAsync(file.Path.LocalPath, _full);
            StatusText.Text = $"已保存：{Path.GetFileName(file.Path.LocalPath)}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"保存失败：{ex.Message}";
        }
    }

    private static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        ".ico" => "image/x-icon",
        ".heic" or ".heif" => "image/heic",
        ".avif" => "image/avif",
        ".svg" => "image/svg+xml",
        _ => "application/octet-stream",
    };

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024:0.##} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} B",
    };
}
