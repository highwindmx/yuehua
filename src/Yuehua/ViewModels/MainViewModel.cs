using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yuehua.Models;
using Yuehua.Services;

namespace Yuehua.ViewModels;

public enum ToolType
{
    Select, Rectangle, Ellipse, Arrow, Line, Text, Pen, Mosaic, Blur,
}

/// <summary>选择工具手势：框选（标注编辑）/ 手型（平移画布）。</summary>
public enum SelectGesture
{
    Marquee,
    Pan,
}

public enum ScaleMode
{
    Uniform, // 适应窗口（保持比例）
    Actual,  // 原始像素 1:1
}

public class ThumbnailItem : INotifyPropertyChanged
{
    public int Index { get; set; }
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";

    private Bitmap? _image;
    public Bitmap? Image
    {
        get => _image;
        set
        {
            if (!ReferenceEquals(_image, value))
            {
                _image = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>一条相似图结果：底栏卡片显示缩略图 + 文件名 + 相似度。</summary>
public class SimilarItem : INotifyPropertyChanged
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>余弦相似度 0..1（查询图自身为 1，已被排除在结果外）。</summary>
    public double Score { get; init; }

    public string ScoreText => $"{(int)Math.Round(Score * 100)}%";

    private Bitmap? _image;
    public Bitmap? Image
    {
        get => _image;
        set
        {
            if (ReferenceEquals(_image, value)) return;
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class ExifEntry
{    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>历史记录列表项。列表每次变更整体重建，因此无需属性变更通知。</summary>
public class HistoryItem
{
    public int Index { get; init; }
    public string Text { get; init; } = "";
    /// <summary>是否就是当前所处的这一步。</summary>
    public bool IsCurrent { get; init; }
    /// <summary>位于当前步骤之后（撤销掉的“未来分支”，点它等于重做）。</summary>
    public bool IsFuture { get; init; }
    /// <summary>当前步左侧的小圆点。</summary>
    public bool ShowDot => IsCurrent;
}

public partial class MainViewModel : ObservableObject
{
    private readonly ImageCache _cache = new();
    private AnnotationEngine _engine = new();
    private List<string> _files = new();
    private LoadedImage? _current;

    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".ico",
        ".heic", ".heif", ".avif", ".cr2", ".nef", ".arw", ".dng", ".raw", ".psd",
    };

    [ObservableProperty] private string? _folderPath;
    [ObservableProperty] private int _currentIndex = -1;
    [ObservableProperty] private int _imageCount;
    [ObservableProperty] private Bitmap? _currentDisplay;
    [ObservableProperty] private string _statusText = "阅画 Yuehua — 拖入图片或点击「打开」";
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private Dictionary<string, string> _exif = new();
    [ObservableProperty] private List<ExifEntry> _exifList = new();
    [ObservableProperty] private ObservableCollection<ThumbnailItem> _thumbnails = new();

    /// <summary>缩略图是否正在后台生成（用于进度提示）。</summary>
    [ObservableProperty] private bool _thumbsLoading;
    /// <summary>缩略图生成进度文本，如「生成缩略图 12/200…」。</summary>
    [ObservableProperty] private string _thumbsProgress = "";
    /// <summary>取消上一次未完成的缩略图生成（切换文件夹时）。</summary>
    private CancellationTokenSource? _thumbsCts;
    /// <summary>当前文件夹是否已触发过缩略图生成（避免重复生成）。</summary>
    private bool _thumbsBuilt;

    [ObservableProperty] private double _zoom = 1.0;
    [ObservableProperty] private double _offsetX, _offsetY, _rotation;
    [ObservableProperty] private bool _flipX, _flipY;
    [ObservableProperty] private ScaleMode _viewScaleMode = ScaleMode.Uniform;

    /// <summary>画布真实缩放比（由 ImageView 反向写入，用于校准状态栏百分比）。</summary>
    [ObservableProperty] private double _displayScale = 1;
    /// <summary>适应窗口的基准比例 = DisplayScale / Zoom。滚轮改 Zoom 时用它即时算百分比，
    /// 不必等 ImageView 下一帧回写，避免数字滞后或看起来「不显示」。</summary>
    private double _fitBaseScale = 1;

    // ---------- 缩放百分比（权威值）----------
    /// <summary>显示缩放百分比（相对原始像素，1%~800%）。这是缩放交互的唯一权威值：
    /// 预设框、输入框、对数滑条都读写它，再映射到 Zoom / ViewScaleMode。</summary>
    [ObservableProperty] private double _zoomPercent = 100;
    /// <summary>对数滑条值（0~1000），映射 1%~800%。低端不挤，符合看图直觉。</summary>
    [ObservableProperty] private double _zoomSliderValue;
    /// <summary>百分比输入框文本（可编辑，回车 / 失焦提交）。</summary>
    [ObservableProperty] private string _zoomPercentBoxText = "100%";
    /// <summary>抑制百分比 ↔ 滑条 ↔ 输入框的循环同步。</summary>
    private bool _suppressZoomSync;
    /// <summary>13 档预设缩放比例（相对原始像素）。</summary>
    public IReadOnlyList<double> ZoomPresets { get; } = new[]
        { 10.0, 25, 50, 75, 100, 150, 200, 300, 400, 500, 600, 700, 800 };

    [ObservableProperty] private ToolType _currentTool = ToolType.Select;

    /// <summary>选择工具手势：默认手型（与「原图」默认选中一致）；框选用于标注编辑。</summary>
    [ObservableProperty] private SelectGesture _selectGesture = SelectGesture.Pan;

    public bool IsSelectTool => CurrentTool == ToolType.Select;
    public bool IsSelectPan => SelectGesture == SelectGesture.Pan;
    public bool IsSelectMarquee => SelectGesture == SelectGesture.Marquee;

    partial void OnSelectGestureChanged(SelectGesture value)
    {
        OnPropertyChanged(nameof(IsSelectPan));
        OnPropertyChanged(nameof(IsSelectMarquee));
    }

    // 选中「原图」= 拖动平移：手势跟着切到手型，避免「原图高亮却还是框选」的矛盾状态
    partial void OnBaseImageSelectedChanged(bool value)
    {
        if (value) SelectGesture = SelectGesture.Pan;
    }

    // ---------- 画布属性条：右键工具显隐，贴在对应工具右侧 ----------
    /// <summary>属性条是否展开（右键工具切换显隐；默认收起，避免常驻挡画面）。</summary>
    [ObservableProperty] private bool _propertyBarVisible;
    /// <summary>属性条当前对应哪个工具（右键不同工具时换位置；同一工具再次右键收起）。</summary>
    [ObservableProperty] private ToolType _propertyBarTool = ToolType.Select;
    /// <summary>属性条在画布 Overlay 里的位置（code-behind 按按钮位置算）。</summary>
    [ObservableProperty] private Thickness _propertyBarMargin = new(48, 0, 0, 0);

    [ObservableProperty] private string _currentColor = "#FFFF0000";
    [ObservableProperty] private double _strokeWidth = 3;
    /// <summary>上一次输入的文字。右侧面板不再提供常驻输入框，这里只作新建时的预填值（默认空）。</summary>
    [ObservableProperty] private string _currentText = "";
    [ObservableProperty] private double _effectStrength = 12;

    // ---------- 文字排版属性（右侧「文字」卡片；选中文字时实时套用，否则作为新建默认值）----------
    /// <summary>字体族名；空串 = 跟随系统默认字体（中文 Windows 通常是微软雅黑）。</summary>
    [ObservableProperty] private string _textFontFamily = "";
    [ObservableProperty] private double _textFontSize = 24;
    [ObservableProperty] private bool _textBold;
    [ObservableProperty] private bool _textItalic;
    [ObservableProperty] private double _textLetterSpacing;
    [ObservableProperty] private double _textLineHeightScale = 1.25;
    [ObservableProperty] private TextAlignment _textAlign = TextAlignment.Left;

    private Guid? _selectedTextId;
    /// <summary>当前选中的文字标注（选择工具点中文字时由视图层设置，点空白处清空）。</summary>
    public Guid? SelectedTextId
    {
        get => _selectedTextId;
        set
        {
            if (_selectedTextId == value) return;
            _selectedTextId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedText));
            OnPropertyChanged(nameof(IsTextContextVisible));
            OnPropertyChanged(nameof(IsNotTextContext));
            SyncTextPropsFromSelection();
        }
    }

    public bool HasSelectedText => _selectedTextId != null;
    public bool IsTextTool => CurrentTool == ToolType.Text;
    public bool IsTextAlignLeft => TextAlign == TextAlignment.Left;
    public bool IsTextAlignCenter => TextAlign == TextAlignment.Center;
    public bool IsTextAlignRight => TextAlign == TextAlignment.Right;
    /// <summary>右侧「文字」卡片何时显示：文字工具激活，或选中了某个文字。</summary>
    public bool IsTextContextVisible => IsTextTool || HasSelectedText;
    /// <summary>线宽对文字无效：文字工具下、或选中文字时隐藏线宽行。</summary>
    public bool IsNotTextContext => !IsTextContextVisible;
    /// <summary>线宽只对绘制类工具有意义：选择 / 马赛克 / 模糊都没有线宽。</summary>
    public bool ShowStrokeRow => CurrentTool is not (ToolType.Select or ToolType.Mosaic or ToolType.Blur) && IsNotTextContext;

    /// <summary>颜色只对会落色的工具有意义：选择 / 马赛克 / 模糊都不需要。</summary>
    public bool ShowColorRow => CurrentTool is not (ToolType.Select or ToolType.Mosaic or ToolType.Blur);

    // ---------- 字距 / 行距以「字号的百分比」呈现 ----------
    // 排版 API 的字距单位是像素，直接给 0~20 的滑条会让大字/小字的观感差异极大；
    // 这里统一换算成相对字号的百分比，间距始终跟随「字号」缩放。
    /// <summary>字距（% 字号）：-10% ~ 30%，0 = 字体默认。</summary>
    public double TextLetterSpacingPercent
    {
        get => TextFontSize > 0 ? TextLetterSpacing / TextFontSize * 100 : 0;
        set => TextLetterSpacing = Math.Round(Math.Clamp(value, -10, 30) / 100 * TextFontSize, 2);
    }

    /// <summary>行距（% 字号）：125% ≈ 单倍行距（默认值）。</summary>
    public double TextLineSpacingPercent
    {
        get => TextLineHeightScale * 100;
        set => TextLineHeightScale = Math.Round(Math.Clamp(value, 80, 200) / 100, 3);
    }

    private IReadOnlyList<string>? _systemFonts;
    /// <summary>系统字体族名列表（懒加载，避免拖慢启动）。</summary>
    public IReadOnlyList<string> SystemFontNames
    {
        get
        {
            if (_systemFonts != null) return _systemFonts;
            var names = new List<string>();
            try { names.AddRange(FontManager.Current.SystemFonts.Select(f => f.Name)); }
            catch { /* 枚举失败退回默认 */ }
            if (names.Count == 0) names.Add("Microsoft YaHei UI");
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            _systemFonts = names;
            return _systemFonts;
        }
    }

    private bool _syncingTextProps;
    private DispatcherTimer? _textCommitTimer;
    private Guid? _pendingTextCommitId;

    /// <summary>选中文字变化时把它的实际排版属性回填到面板，避免滑条显示旧值。</summary>
    private void SyncTextPropsFromSelection()
    {
        if (SelectedTextId is not { } id || FindAnnotation(id) is not TextAnnotation t) return;
        _syncingTextProps = true;
        try
        {
            TextFontFamily = t.FontFamilyName;
            TextFontSize = t.FontSize;
            TextBold = t.Bold;
            TextItalic = t.Italic;
            TextLetterSpacing = t.LetterSpacing;
            TextLineHeightScale = t.LineHeightScale > 0 ? t.LineHeightScale : 1.25;
            TextAlign = t.Align;
        }
        finally { _syncingTextProps = false; }
    }

    /// <summary>面板改属性 → 实时写到选中文字（滑条拖动时重绘即时，历史/侧车等停手再记）。</summary>
    private void ApplyTextPropsToSelection()
    {
        if (_syncingTextProps) return;
        if (SelectedTextId is not { } id || FindAnnotation(id) is not TextAnnotation t) return;
        t.FontFamilyName = TextFontFamily;
        t.FontSize = TextFontSize;
        t.Bold = TextBold;
        t.Italic = TextItalic;
        t.LetterSpacing = TextLetterSpacing;
        t.LineHeightScale = TextLineHeightScale;
        t.Align = TextAlign;
        t.InvalidateLayout();
        OnPropertyChanged(nameof(Layers));
        ScheduleTextCommit(id);
    }

    private void ScheduleTextCommit(Guid id)
    {
        if (_textCommitTimer == null)
        {
            _textCommitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _textCommitTimer.Tick += (_, _) =>
            {
                _textCommitTimer.Stop();
                if (_pendingTextCommitId is { } pid) CommitAnnotationEdit(pid, "文字排版");
                _pendingTextCommitId = null;
            };
        }
        _pendingTextCommitId = id;
        _textCommitTimer.Stop();
        _textCommitTimer.Start();
    }

    /// <summary>视图变换是否已改动且尚未保存：旋转 / 翻转会置 true，关闭图片或成功导出后清零。
    /// 关闭窗口时据此弹「是否保存」提示（仅旋转 / 翻转触发，标注本身已自动存侧车）。
    /// 非绑定字段，纯代码读取，故用普通字段而非 [ObservableProperty]（避免无谓的 INPC 与告警）。</summary>
    private bool _transformDirty;
    /// <summary>是否有未保存的视图改动（旋转 / 翻转）。供关闭窗口前的保存提示使用。</summary>
    public bool HasUnsavedViewChanges => _transformDirty;

    [ObservableProperty] private bool _isUiHidden;
    [ObservableProperty] private bool _uiVisible = true;
    [ObservableProperty] private int _currentLayerId;

    /// <summary>
    /// 画布拖动目标是否为「原图」：true = 拖动平移画布；false = 拖动移动当前标注层的元素。
    /// 标注面板顶部有一行「原图」可点选，避免「想平移却把标注拖歪 / 想移动标注却把图拖走」。
    /// </summary>
    [ObservableProperty] private bool _baseImageSelected = true;
    [ObservableProperty] private Annotation? _inProgress;

    // ---------- 面板 / 主题 ----------
    // 默认打开即「纯看图」：侧边面板与缩略图条均隐藏，打开大文件夹更轻快；需要时再点顶栏按钮唤出。
    [ObservableProperty] private bool _panelVisible = false;
    /// <summary>侧边面板整体可见性：常显时需用户开启，专注模式（UiVisible=false）下一并隐藏，避免留下空白面板。</summary>
    public bool PanelChromeVisible => PanelVisible && UiVisible && !VideoMode;
    [ObservableProperty] private bool _thumbsVisible = false;
    [ObservableProperty] private bool _isDark = true;
    /// <summary>底部工具条是否可见（关闭后可由顶栏「底部栏」按钮重新唤出）。</summary>
    [ObservableProperty] private bool _bottomBarVisible = true;

    /// <summary>
    /// 底部整条是否可见。
    /// 图片模式跟随专注模式开关；视频模式改为「鼠标靠近窗口底部才升起」——
    /// 视频是原生子窗口（airspace），任何浮层都盖不住它，只能让它占独立一行、按需折叠。
    /// </summary>
    public bool BottomChromeVisible => VideoMode ? VideoChromePeek : UiVisible;

    /// <summary>
    /// 顶部标题栏是否可见。图片模式常显（品牌 / 窗口按钮在专注模式下也要留）；
    /// 视频模式下同样按 hover 折叠，折叠后 Row 高 0，视频区域自动铺到窗口最顶端。
    /// </summary>
    public bool TopChromeVisible => !VideoMode || VideoChromePeek;

    /// <summary>标题栏中间的工具条：视频模式让位给居中片名（「用系统播放器打开」移入画面右键菜单）。</summary>
    public bool TopToolbarVisible => UiVisible && !VideoMode;

    /// <summary>视频片名在标题栏的最大宽度：给两侧品牌与窗口按钮留出空间。</summary>
    public double VideoNameMaxWidth => Math.Clamp(WindowContentWidth - 280, 120, 420);

    /// <summary>视频片名：过长时中段省略、保留扩展名，完整文件名由 ToolTip 显示。</summary>
    public string VideoNameDisplay
    {
        get
        {
            if (string.IsNullOrEmpty(VideoName)) return "";
            // 12px 字体下中文约 12px / 英文约 7px，取 9px 作为折中估算
            var budget = Math.Clamp((int)(VideoNameMaxWidth / 9), 8, 46);
            if (VideoName.Length <= budget) return VideoName;

            var ext = Path.GetExtension(VideoName);
            var stem = Path.GetFileNameWithoutExtension(VideoName);
            var keep = Math.Max(3, budget - ext.Length - 1);   // 省略号占 1 字
            var head = Math.Max(2, keep * 2 / 3);
            var tail = Math.Max(0, keep - head);
            var front = stem.Substring(0, Math.Min(head, stem.Length));
            var back = tail > 0 && stem.Length > head
                ? stem.Substring(stem.Length - Math.Min(tail, stem.Length - head))
                : "";
            return front + "…" + back + ext;
        }
    }

    /// <summary>视频模式下的「控制条临时升起」状态，由视图层的鼠标位置轮询驱动。</summary>
    [ObservableProperty] private bool _videoChromePeek;

    partial void OnVideoChromePeekChanged(bool value)
    {
        OnPropertyChanged(nameof(TopChromeVisible));
        OnPropertyChanged(nameof(BottomChromeVisible));
    }

    // ---------- 看图 / 标注 两种模式 ----------
    /// <summary>标注模式：默认关闭，产品定位是「先看图」，标注工具按需唤出。</summary>
    [ObservableProperty] private bool _annotateMode;
    /// <summary>右侧面板当前页：0=标注 1=信息 2=导出 3=工具</summary>
    [ObservableProperty] private int _panelTabIndex = 1;

    // ---------- 新旧图对比 ----------
    /// <summary>对比图（旧图）的显示位图；为 null 表示未选过对比图。</summary>
    [ObservableProperty] private Bitmap? _compareSource;
    /// <summary>是否处于对比模式（需同时有当前图与对比图才有画面）。</summary>
    [ObservableProperty] private bool _compareActive;
    /// <summary>分割线角度：0 = 竖线，90 = 横线，任意角度可旋转。</summary>
    [ObservableProperty] private double _compareAngle;
    /// <summary>分割线沿法向偏移（-0.5..0.5，按图片长边比例）。</summary>
    [ObservableProperty] private double _compareOffset;
    /// <summary>新旧左右 / 上下互换。</summary>
    [ObservableProperty] private bool _compareFlip;
    /// <summary>对比时是否显示当前图的标注（只画在新图一侧）。</summary>
    [ObservableProperty] private bool _showCompareAnnotations = true;
    /// <summary>对比图文件名（工具条上提示用户当前对比的是哪张）。</summary>
    [ObservableProperty] private string _compareName = "";

    // ---------- 裁剪 / 证件照 ----------
    [ObservableProperty] private bool _cropActive;
    /// <summary>裁剪框（文档坐标 = 显示位图逻辑坐标）。</summary>
    [ObservableProperty] private Rect _cropRect;
    [ObservableProperty] private CropPreset _selectedCropPreset = CropPreset.All[0];

    public IReadOnlyList<CropPreset> CropPresets => CropPreset.All;
    /// <summary>当前预设的宽高比（0 = 自由）。</summary>
    public double CropAspect => SelectedCropPreset?.Aspect ?? 0;
    public bool HasCrop => CropActive && CropRect.Width >= 1 && CropRect.Height >= 1;

    /// <summary>裁剪信息：证件照显示最终输出像素与 DPI，自由裁剪显示区域原像素。</summary>
    public string CropSizeText
    {
        get
        {
            if (!HasCrop) return "";
            var p = SelectedCropPreset;
            if (p is { IsIdPhoto: true })
                return $"输出 {p.PixelWidth} × {p.PixelHeight} px · {p.Dpi} DPI";
            var (w, h) = GetCropOutputSize();
            return $"区域 {w} × {h} px";
        }
    }

    partial void OnCropActiveChanged(bool value)
    {
        if (value)
        {
            if (_current == null || VideoMode || CompareActive)
            {
                CropActive = false;
                return;
            }
            AnnotateMode = false;
            if (CropRect.Width < 1 || CropRect.Height < 1) FitCropToPreset();
            StatusText = "裁剪模式：拖动框或手柄调整区域，点「应用」另存为";
        }
        else
        {
            CropRect = default;
            if (_current != null) StatusText = FileName;
        }
        OnPropertyChanged(nameof(HasCrop));
        OnPropertyChanged(nameof(CropSizeText));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    partial void OnCropRectChanged(Rect value)
    {
        OnPropertyChanged(nameof(HasCrop));
        OnPropertyChanged(nameof(CropSizeText));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    partial void OnSelectedCropPresetChanged(CropPreset value)
    {
        OnPropertyChanged(nameof(CropAspect));
        if (CropActive) FitCropToPreset();
        OnPropertyChanged(nameof(CropSizeText));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    /// <summary>按当前预设，在图片中央放一个最大可用比例框。</summary>
    public void FitCropToPreset()
    {
        var size = CurrentDisplay?.Size ?? default;
        if (size.Width <= 0 || size.Height <= 0) return;

        var aspect = CropAspect;
        double w, h;
        if (aspect > 0)
        {
            var maxW = size.Width * 0.9;
            var maxH = size.Height * 0.9;
            if (maxW / maxH > aspect) w = maxH * aspect;
            else w = maxW;
            h = w / aspect;
        }
        else
        {
            w = size.Width * 0.8;
            h = size.Height * 0.8;
        }
        CropRect = new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h);
    }

    /// <summary>裁剪结果的最终像素尺寸：证件照按 mm × DPI；其余按原图分辨率换算。</summary>
    public (int Width, int Height) GetCropOutputSize()
    {
        var p = SelectedCropPreset;
        if (p is { IsIdPhoto: true }) return (p.PixelWidth, p.PixelHeight);

        var disp = CurrentDisplay?.Size ?? default;
        if (_current == null || disp.Width <= 0 || disp.Height <= 0) return (0, 0);
        var sx = _current.OriginalWidth / disp.Width;
        var sy = _current.OriginalHeight / disp.Height;
        return ((int)Math.Round(CropRect.Width * sx), (int)Math.Round(CropRect.Height * sy));
    }

    [RelayCommand]
    private void ToggleCrop() => CropActive = !CropActive;

    /// <summary>把当前裁剪框另存为新文件（不覆盖原图）。</summary>
    public async Task ExportCropAsync(string outPath, int targetW, int targetH, string format, int dpi)
    {
        if (_current == null) return;
        var opts = new ExportOptions
        {
            Mode = ExportMode.Pixel,
            TargetWidth = targetW,
            TargetHeight = targetH,
            KeepAspect = false,
            Quality = (int)ExportQuality,
            Format = format,
            Filter = ExportFilterEnum,
            BakeAnnotations = ExportBake,
            CropRect = CropRect,
            Dpi = dpi,
            Rotation = (int)Math.Round(Rotation),
            FlipX = FlipX,
            FlipY = FlipY,
        };

        StatusText = "正在裁剪并导出…";
        try
        {
            await Task.Run(() => ExportService.Export(_current, _engine.Layers, opts, outPath));
            _transformDirty = false;
            // 先退出裁剪（其回调会把状态栏恢复成文件名），再写成功提示
            CropActive = false;
            StatusText = $"已裁剪并导出: {Path.GetFileName(outPath)}";
        }
        catch (Exception ex)
        {
            StatusText = $"裁剪导出失败: {ex.Message}";
            throw;
        }
    }

    // 导出 UI 绑定包装（类型对齐 Avalonia 控件，导出时同步进 ExportOpts）
    [ObservableProperty] private double _exportTargetWidth = 1920;
    [ObservableProperty] private double _exportTargetHeight = 1080;
    [ObservableProperty] private bool _exportKeepAspect = true;
    [ObservableProperty] private double _exportQuality = 90;
    [ObservableProperty] private double _exportTargetKb = 500;
    [ObservableProperty] private string _exportFormat = "jpeg";
    [ObservableProperty] private ExportMode _exportModeEnum = ExportMode.Pixel;
    [ObservableProperty] private InterpolationFilter _exportFilterEnum = InterpolationFilter.Lanczos;
    [ObservableProperty] private IcoBackgroundMode _exportIcoBackground = IcoBackgroundMode.Transparent;
    [ObservableProperty] private string _exportIcoBgColor = "#FFFFFF";
    /// <summary>ICO 最大边长（生成的标准帧中最大的那个）。</summary>
    [ObservableProperty] private int _exportIcoMaxSize = 256;
    [ObservableProperty] private bool _exportBake = true;
    /// <summary>导出效果：0 = 原图，1 = 铅笔素描（另存为对话框里选择）。</summary>
    [ObservableProperty] private int _exportEffectIndex;

    partial void OnExportEffectIndexChanged(int value) => OnPropertyChanged(nameof(ExportSummaryText));

    /// <summary>当前图片原始像素尺寸（导出尺寸的基准）。</summary>
    [ObservableProperty] private int _exportSourceWidth;
    [ObservableProperty] private int _exportSourceHeight;

    // 导出尺寸联动控制：翻页时自动跟随原图，直到用户手动改过宽/高；_suppressAspect 防递归
    private bool _exportSizeAutoSync = true;
    private bool _suppressAspect;

    // 导出 UI 下拉选项（枚举/格式列表，供 ComboBox ItemsSource 绑定）
    public IEnumerable<ExportMode> ExportModeOptions => Enum.GetValues<ExportMode>();
    public IEnumerable<InterpolationFilter> InterpolationFilterOptions => Enum.GetValues<InterpolationFilter>();
    public IEnumerable<string> FormatOptions => new[] { "jpeg", "png", "webp", "bmp", "tiff", "ico" };
    public IEnumerable<IcoBackgroundMode> IcoBackgroundOptions => Enum.GetValues<IcoBackgroundMode>();
    /// <summary>ICO 可选的最大边长（标准图标尺寸）。</summary>
    public IEnumerable<int> IcoMaxSizeOptions => new[] { 16, 24, 32, 48, 64, 72, 96, 128, 256 };
    /// <summary>仅 ICO 格式且背景为「自定义」时，才显示底色输入框。</summary>
    public bool IsIcoCustomBg => IsIcoFormat && ExportIcoBackground == IcoBackgroundMode.Custom;

    /// <summary>当前是否为 ICO 格式（决定隐藏无效选项、显示 ICO 专属选项）。</summary>
    public bool IsIcoFormat => ExportFormat == "ico";
    /// <summary>非 ICO 的常规位图格式（方式 / 质量 / 插值 对其有效）。</summary>
    public bool IsRasterFormat => ExportFormat != "ico";
    /// <summary>栅格格式的宽/高输入区：ICO 有专属尺寸下拉，不再显示这两项，避免两套尺寸互相干扰。</summary>
    public bool ShowPixelSizeControls => IsRasterFormat && IsPixelExportMode;
    /// <summary>按当前最大边长，列出将生成的 ICO 帧尺寸（给用户明确反馈「大小可调」）。</summary>
    public string IcoFramesHint
    {
        get
        {
            var sizes = IcoMaxSizeOptions.Where(s => s <= ExportIcoMaxSize).ToList();
            return sizes.Count == 0
                ? "无可用尺寸"
                : $"将生成 {sizes.Count} 帧：{string.Join(" / ", sizes)}（最大 {sizes[^1]} × {sizes[^1]}）";
        }
    }

    /// <summary>目标宽高相对原图的缩放百分比文本。</summary>
    public string ExportScaleText => ExportSourceWidth > 0
        ? $"{(int)Math.Round(ExportTargetWidth / ExportSourceWidth * 100)}%"
        : "—";

    /// <summary>导出设置一句话摘要（侧栏与对话框共用）。ICO 摘要反映专属尺寸与背景，不再显示栅格宽高。</summary>
    public string ExportSummaryText
    {
        get
        {
            if (HasCrop)
            {
                var (cw, ch) = GetCropOutputSize();
                var dpiPart = SelectedCropPreset is { IsIdPhoto: true } p ? $" · {p.Dpi}DPI" : "";
                return $"裁剪 {cw} × {ch}{dpiPart} · {ExportFormat.ToUpper()}{EffectSuffix}";
            }
            return IsIcoFormat
                ? $"ICO 最大 {ExportIcoMaxSize} × {ExportIcoMaxSize}  ·  {IcoBackgroundLabel}  ·  {IcoMaxSizeOptions.Count(s => s <= ExportIcoMaxSize)} 帧"
                : ExportModeEnum == ExportMode.Pixel
                    ? $"{(int)ExportTargetWidth} × {(int)ExportTargetHeight}  ·  {ExportFormat.ToUpper()}  ·  Q{(int)ExportQuality}{EffectSuffix}"
                    : $"≤ {(int)ExportTargetKb} KB  ·  {ExportFormat.ToUpper()}  ·  Q{(int)ExportQuality}{EffectSuffix}";
        }
    }

    private string EffectSuffix => ExportEffectIndex == 1 ? "  ·  铅笔素描" : "";

    private string IcoBackgroundLabel => ExportIcoBackground switch
    {
        IcoBackgroundMode.White => "白底",
        IcoBackgroundMode.Black => "黑底",
        IcoBackgroundMode.Custom => $"底色 {ExportIcoBgColor}",
        _ => "透明底",
    };

    public LoadedImage? Current => _current;
    /// <summary>当前图片的完整路径（信息面板点击复制用）。</summary>
    public string FullPath => _current?.Path ?? "";
    // 每次取一个新列表引用：撤销 / 重做会原地清空再填充 _engine.Layers（同一对象），
    // 若直接返回该引用，绑定会因「引用未变」而跳过更新，导致画布与图层列表不刷新。
    // 返回副本可保证属性变更通知后界面重新绑定。
    public IReadOnlyList<AnnotationLayer> Layers => _engine.Layers.ToList();
    public AnnotationEngine Engine => _engine;
    public bool CanUndo => _engine.CanUndo;
    public bool CanRedo => _engine.CanRedo;

    // ---------- 历史记录 ----------
    public ObservableCollection<HistoryItem> History { get; } = new();
    public string HistoryHeaderText => _engine.History.Count <= 1
        ? "历史记录"
        : $"历史记录  {_engine.Cursor} / {_engine.History.Count - 1}";
    public string UndoTip => CanUndo ? $"撤销  Ctrl+Z（还可退 {_engine.Cursor} 步）" : "撤销  Ctrl+Z";
    public string RedoTip => CanRedo ? $"重做  Ctrl+Y（还可进 {_engine.History.Count - 1 - _engine.Cursor} 步）" : "重做  Ctrl+Y";

    // ---------- 派生 UI 属性（状态栏 / 面板可见性联动）----------
    public string PositionText => ImageCount > 0 ? $"{CurrentIndex + 1} / {ImageCount}" : "—";
    public string ZoomPercentText => $"{(int)Math.Round(ZoomPercent)}%";
    /// <summary>重置 / 1:1 轮换按钮的提示：当前处于适应窗口时提示切到原始像素，反之亦然。</summary>
    public string FitToggleTip => ViewScaleMode == ScaleMode.Uniform
        ? "当前：适应画布 → 点击切到原始像素 1:1"
        : "当前：原始像素 1:1 → 点击切到适应画布";
    /// <summary>是否处于适应窗口模式（轮换按钮图标切换用）。</summary>
    public bool IsFitMode => ViewScaleMode == ScaleMode.Uniform;
    /// <summary>是否处于原始像素模式。</summary>
    public bool IsActualMode => ViewScaleMode == ScaleMode.Actual;
    public bool HasMultiple => ImageCount > 1;

    /// <summary>空画布引导层：没有任何图片、不在视频模式、也不是专注模式时显示。</summary>
    public bool EmptyCanvasVisible => ImageCount == 0 && !VideoMode && UiVisible;

    /// <summary>标题栏张数胶囊：至少两张图时才有意义。</summary>
    public bool HasPositionBadge => ImageCount > 1;

    /// <summary>右侧面板宽度（像素）；拖拽后写回设置，窄窗口下由视图层改为覆盖式浮层。</summary>
    public double PanelWidth
    {
        get => Settings.PanelWidth;
        set
        {
            var v = Math.Clamp(value, 200, 460);
            if (Math.Abs(Settings.PanelWidth - v) < 0.5) return;
            Settings.PanelWidth = v;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PanelWidthEffective));
            SettingsService.Save(Settings);
        }
    }

    /// <summary>窗口宽度是否小于 700：窄窗下侧栏浮在画布右侧，不占独立列。</summary>
    [ObservableProperty] private bool _isNarrowWindow;
    /// <summary>窗口内容宽度，由视图层在 SizeChanged 时写入。</summary>
    [ObservableProperty] private double _windowContentWidth = 1100;

    partial void OnIsNarrowWindowChanged(bool value) => OnPropertyChanged(nameof(PanelWidthEffective));
    partial void OnWindowContentWidthChanged(double value)
    {
        OnPropertyChanged(nameof(PanelWidthEffective));
        OnPropertyChanged(nameof(VideoNameMaxWidth));
        OnPropertyChanged(nameof(VideoNameDisplay));
    }

    /// <summary>窄窗下把侧栏压到「窗口宽 - 48」，至少留 220 给画布。</summary>
    public double PanelWidthEffective => IsNarrowWindow
        ? Math.Min(PanelWidth, Math.Max(220, WindowContentWidth - 48))
        : PanelWidth;

    public bool HasAnnotations => _engine.Layers.Any(l => l.Items.Count > 0);
    public bool IsEffectTool => CurrentTool is ToolType.Mosaic or ToolType.Blur;
    public bool IsPixelExportMode => ExportModeEnum == ExportMode.Pixel;
    public bool IsFileSizeExportMode => ExportModeEnum == ExportMode.FileSize;

    private SolidColorBrush _colorBrush = new(Colors.Red);
    public SolidColorBrush CurrentColorBrush => _colorBrush;

    /// <summary>调色盘（ColorView）双向绑定用的颜色值。存储仍是 #AARRGGBB 字符串，方便侧车序列化。</summary>
    public Color CurrentColorValue
    {
        get => Color.TryParse(CurrentColor, out var c) ? c : Colors.Red;
        set => CurrentColor = $"#{value.A:X2}{value.R:X2}{value.G:X2}{value.B:X2}";
    }

    /// <summary>HEX 输入框的文本（#RRGGBB，Alpha 由色条单独控制，不在框里出现）。</summary>
    public string CurrentColorHex
        => Color.TryParse(CurrentColor, out var c) ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "#FF0000";

    /// <summary>Alpha 百分比文本（HEX 框右侧的小标注，说明当前不透明度）。</summary>
    public string CurrentColorAlphaText
        => (Color.TryParse(CurrentColor, out var c) ? c.A : (byte)255) * 100 / 255 + "%";

    /// <summary>
    /// 应用 HEX 文本：支持 #RGB / #RRGGBB / #AARRGGBB，也接受不带 # 的写法。
    /// 返回 false 表示解析失败（调用方负责把输入框恢复成当前颜色）。
    /// </summary>
    public bool TryApplyColorHex(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim().TrimStart('#');
        if (t.Length == 3)
            t = string.Concat(t[0], t[0], t[1], t[1], t[2], t[2]);
        if (t.Length == 6) t = "FF" + t;
        if (t.Length != 8) return false;
        for (var i = 0; i < 8; i++)
            if (!Uri.IsHexDigit(t[i])) return false;

        CurrentColor = "#" + t.ToUpperInvariant();
        return true;
    }

    private void SyncColorBrush()
    {
        try { _colorBrush = new SolidColorBrush(Color.Parse(CurrentColor)); }
        catch { _colorBrush = new SolidColorBrush(Colors.Red); }
        OnPropertyChanged(nameof(CurrentColorBrush));
        OnPropertyChanged(nameof(CurrentColorValue));
        OnPropertyChanged(nameof(CurrentColorHex));
        OnPropertyChanged(nameof(CurrentColorAlphaText));
    }

    // ================= 设置：工具条浮动样式 =================
    /// <summary>持久化设置（读写 %LOCALAPPDATA%\Yuehua\settings.json）。</summary>
    public AppSettings Settings { get; } = SettingsService.Load();

    [ObservableProperty] private bool _toolboxFloating;
    [ObservableProperty] private bool _thumbsFloating;
    [ObservableProperty] private ToolbarRevealMode _revealMode = ToolbarRevealMode.IdleFade;
    [ObservableProperty] private double _fadeDelaySeconds = 2;
    [ObservableProperty] private bool _reduceMotion;

    /// <summary>
    /// 浮层淡入淡出时长，XAML 里所有 DoubleTransition.Duration 绑定到这里。
    /// 开启"减少动画"时压到 1ms（等效关闭，又不破坏 Transition 的存在），否则 0.18s。
    /// </summary>
    public TimeSpan FadeDuration => ReduceMotion ? TimeSpan.FromMilliseconds(1) : TimeSpan.FromMilliseconds(180);

    /// <summary>About 页展示的版本号，直接取程序集版本（与 csproj 的 Version 一致），避免两处硬编码漂移。</summary>
    public string AppVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? "未知" : $"v{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    partial void OnReduceMotionChanged(bool value)
    {
        Settings.ReduceMotion = value;
        SettingsService.Save(Settings);
        OnPropertyChanged(nameof(FadeDuration));
    }

    /// <summary>当前是否处于「空闲淡出」态（IdleFade 模式），由窗口空闲计时器驱动。</summary>
    private bool _faded;

    public MainViewModel()
    {
        SyncColorBrush();
        _toolboxFloating = Settings.ToolboxFloating;
        _thumbsFloating = Settings.ThumbsFloating;
        _revealMode = Settings.RevealMode;
        _fadeDelaySeconds = Settings.FadeDelaySeconds;
        _reduceMotion = Settings.ReduceMotion;

        // 主题：默认跟随系统；跟随模式下系统主题变化时同步顶栏的月亮/太阳图标。
        ApplyThemeMode(Settings.ThemeMode);
        if (Application.Current is { } app)
            app.ActualThemeVariantChanged += (_, _) =>
            {
                if (Settings.ThemeMode == 0)
                    IsDark = app.ActualThemeVariant == ThemeVariant.Dark;
            };

        // 旧版设置文件只有 AutoFade（bool）没有 RevealMode：迁移一次后清掉旧字段。
        if (Settings.AutoFade is { } legacyAutoFade)
        {
            _revealMode = legacyAutoFade ? ToolbarRevealMode.IdleFade : ToolbarRevealMode.Always;
            Settings.RevealMode = _revealMode;
            Settings.AutoFade = null;
            SettingsService.Save(Settings);
        }

        RefreshPlugins();
    }

    private static readonly BoxShadows CardShadow =
        new(new BoxShadow { Blur = 20, OffsetX = 0, OffsetY = 4, Color = Color.FromArgb(0x5A, 0, 0, 0) });

    /// <summary>主题模式：0=跟随系统 1=浅色 2=深色（设置对话框绑定）。</summary>
    public int ThemeModeIndex
    {
        get => Math.Clamp(Settings.ThemeMode, 0, 2);
        set
        {
            var v = Math.Clamp(value, 0, 2);
            Settings.ThemeMode = v;
            SettingsService.Save(Settings);
            ApplyThemeMode(v);
            OnPropertyChanged();
        }
    }

    /// <summary>把设置里的主题模式应用到 Application，并同步图标用的 IsDark。</summary>
    private void ApplyThemeMode(int mode)
    {
        var app = Application.Current;
        if (app == null) return;
        app.RequestedThemeVariant = mode switch
        {
            1 => ThemeVariant.Light,
            2 => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        IsDark = mode switch
        {
            1 => false,
            2 => true,
            _ => app.ActualThemeVariant == ThemeVariant.Dark,
        };
    }

    /// <summary>0=常驻 1=空闲自动淡出（供设置对话框的 ComboBox；旧版「悬停上缘」已随顶栏固定而废弃，读到该值回落为「空闲自动淡出」）。</summary>
    public int RevealModeIndex
    {
        get => (int)RevealMode > 1 ? 1 : (int)RevealMode;
        set => RevealMode = (ToolbarRevealMode)Math.Clamp(value, 0, 1);
    }

    /// <summary>设置对话框里「延时」滑块的可用条件。</summary>
    public bool IsIdleFade => RevealMode == ToolbarRevealMode.IdleFade;

    /// <summary>以图搜图引擎：0=Google Lens 1=Bing（设置对话框绑定）。</summary>
    public int ImageSearchEngineIndex
    {
        get => Math.Clamp(Settings.ImageSearchEngine, 0, 1);
        set
        {
            Settings.ImageSearchEngine = Math.Clamp(value, 0, 1);
            SettingsService.Save(Settings);
            OnPropertyChanged();
        }
    }

    /// <summary>视频打开方式：0=自动 1=始终内嵌 2=始终系统播放器（设置对话框绑定）。</summary>
    public int VideoOpenModeIndex
    {
        get => Math.Clamp(Settings.VideoOpenMode, 0, 2);
        set
        {
            Settings.VideoOpenMode = Math.Clamp(value, 0, 2);
            SettingsService.Save(Settings);
            OnPropertyChanged();
        }
    }

    /// <summary>内嵌播放质量：0=原画 1=高清 2=均衡 3=流畅（设置对话框绑定）。</summary>
    public int VideoQualityIndex
    {
        get => Math.Clamp(Settings.VideoQuality, 0, 3);
        set
        {
            var v = Math.Clamp(value, 0, 3);
            if (Settings.VideoQuality == v) return;
            Settings.VideoQuality = v;
            SettingsService.Save(Settings);
            OnPropertyChanged();
            OnPropertyChanged(nameof(VideoQuality));
        }
    }

    // ---------- 卡片外观：浮动=圆角+阴影+半透明，固定=贴边+方角 ----------
    public CornerRadius ToolboxRadius => ToolboxFloating ? new CornerRadius(10) : new CornerRadius(0);
    public CornerRadius ThumbsRadius => ThumbsFloating ? new CornerRadius(10) : new CornerRadius(0);

    public BoxShadows ToolboxShadow => ToolboxFloating ? CardShadow : default;
    public BoxShadows ThumbsShadow => ThumbsFloating ? CardShadow : default;

    public Thickness ToolboxBorderThickness => ToolboxFloating ? new Thickness(0) : new Thickness(0, 0, 1, 0);
    public Thickness ThumbsBorderThickness => ThumbsFloating ? new Thickness(0) : new Thickness(0, 1, 0, 0);

    // ---------- 卡片位置：null=默认，有值=相对画布左上角的像素 ----------
    public Thickness ToolboxMargin => ToolboxFloating
        ? new Thickness(Settings.ToolboxX ?? 12, Settings.ToolboxY ?? 0, 0, 0) : new Thickness(0);
    public Thickness ThumbsMargin => ThumbsFloating
        ? new Thickness(Settings.ThumbsX ?? 0, Settings.ThumbsY ?? 12, 0, 0) : new Thickness(0);

    public HorizontalAlignment ToolboxHAlign => HorizontalAlignment.Left;
    public VerticalAlignment ToolboxVAlign => !ToolboxFloating ? VerticalAlignment.Stretch
        : Settings.ToolboxY.HasValue ? VerticalAlignment.Top : VerticalAlignment.Center;

    public HorizontalAlignment ThumbsHAlign => !ThumbsFloating ? HorizontalAlignment.Stretch
        : Settings.ThumbsX.HasValue ? HorizontalAlignment.Left : HorizontalAlignment.Center;
    public VerticalAlignment ThumbsVAlign => !ThumbsFloating ? VerticalAlignment.Bottom
        : Settings.ThumbsY.HasValue ? VerticalAlignment.Top : VerticalAlignment.Bottom;

    /// <summary>浮动时缩略图条限制宽度，避免横跨整个画布。</summary>
    public double ThumbsMaxWidth => ThumbsFloating ? 760 : double.PositiveInfinity;

    /// <summary>
    /// 画布留白：固定模式的工具条会占用画布外围空间（与旧布局一致，图片不被遮挡）；
    /// 浮动模式下工具条浮在画面之上，画布占满整格。
    /// </summary>
    public Thickness CanvasMargin => new Thickness(
        !ToolboxFloating && AnnotateMode ? 44 : 0,
        34,
        0,
        !ThumbsFloating && ThumbsVisible ? 86 : 0);

    // ---------- 淡出 / 隐藏：只作用于浮动卡片；固定卡片恒不透明、恒可点击 ----------
    /// <summary>专注模式（F11）下浮动工具条一并隐藏，画面只留图像本身。</summary>
    public bool ToolboxVisible => UiVisible && AnnotateMode && !VideoMode;
    public bool ThumbsBarVisible => UiVisible && ThumbsVisible && !VideoMode;

    // 悬浮卡片本身的半透明由画刷（YhGlassPanel）负责，这里只管「显示 / 隐藏」，
    // 所以可见时保持 1.0：图标与文字不被整体降透明度，玻璃感来自底下的 alpha。
    public double ToolboxOpacity => !ToolboxFloating ? 1.0 : _faded ? 0.0 : 1.0;
    public double ThumbsOpacity => !ThumbsFloating ? 1.0 : _faded ? 0.0 : 1.0;

    public bool ToolboxHitTest => !ToolboxFloating || !_faded;
    public bool ThumbsHitTest => !ThumbsFloating || !_faded;
    public bool IsFaded => _faded;

    /// <summary>由窗口空闲计时器调用：切换淡出态（仅浮动卡片受影响）。</summary>
    public void SetFaded(bool faded)
    {
        if (_faded == faded) return;
        _faded = faded;
        NotifyChrome();
    }

    /// <summary>拖动浮动卡片后写入位置（which: top / tools / thumbs）。</summary>
    public void SetFloatPosition(string which, double x, double y)
    {
        switch (which)
        {
            case "tools": Settings.ToolboxX = x; Settings.ToolboxY = y; break;
            case "thumbs": Settings.ThumbsX = x; Settings.ThumbsY = y; break;
            default: return;
        }
        NotifyChrome();
    }

    /// <summary>所有浮动卡片回到默认位置。</summary>
    public void ResetFloatPositions()
    {
        Settings.ToolboxX = Settings.ToolboxY = null;
        Settings.ThumbsX = Settings.ThumbsY = null;
        NotifyChrome();
        SettingsService.Save(Settings);
    }

    private void NotifyChrome()
    {
        OnPropertyChanged(nameof(ToolboxRadius));
        OnPropertyChanged(nameof(ThumbsRadius));
        OnPropertyChanged(nameof(ToolboxShadow));
        OnPropertyChanged(nameof(ThumbsShadow));
        OnPropertyChanged(nameof(ToolboxBorderThickness));
        OnPropertyChanged(nameof(ThumbsBorderThickness));
        OnPropertyChanged(nameof(ToolboxMargin));
        OnPropertyChanged(nameof(ThumbsMargin));
        OnPropertyChanged(nameof(ToolboxHAlign));
        OnPropertyChanged(nameof(ToolboxVAlign));
        OnPropertyChanged(nameof(ThumbsHAlign));
        OnPropertyChanged(nameof(ThumbsVAlign));
        OnPropertyChanged(nameof(ThumbsMaxWidth));
        OnPropertyChanged(nameof(CanvasMargin));
        OnPropertyChanged(nameof(ToolboxVisible));
        OnPropertyChanged(nameof(ThumbsBarVisible));
        OnPropertyChanged(nameof(ToolboxOpacity));
        OnPropertyChanged(nameof(ThumbsOpacity));
        OnPropertyChanged(nameof(ToolboxHitTest));
        OnPropertyChanged(nameof(ThumbsHitTest));
        OnPropertyChanged(nameof(IsFaded));
        OnPropertyChanged(nameof(RevealModeIndex));
        OnPropertyChanged(nameof(IsIdleFade));
    }

    partial void OnToolboxFloatingChanged(bool value)
    {
        Settings.ToolboxFloating = value;
        SettingsService.Save(Settings);
        NotifyChrome();
    }

    partial void OnThumbsFloatingChanged(bool value)
    {
        Settings.ThumbsFloating = value;
        SettingsService.Save(Settings);
        NotifyChrome();
    }

    partial void OnRevealModeChanged(ToolbarRevealMode value)
    {
        Settings.RevealMode = value;
        SettingsService.Save(Settings);

        // 切换方式时复位淡出态，避免残留不可见状态
        if (_faded) SetFaded(false);
        NotifyChrome();
    }

    partial void OnFadeDelaySecondsChanged(double value)
    {
        Settings.FadeDelaySeconds = Math.Clamp(value, 0.5, 30);
        SettingsService.Save(Settings);
    }

    partial void OnCurrentIndexChanged(int value) => OnPropertyChanged(nameof(PositionText));
    partial void OnImageCountChanged(int value)
    {
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(HasMultiple));
        OnPropertyChanged(nameof(HasPositionBadge));
        OnPropertyChanged(nameof(EmptyCanvasVisible));
    }

    partial void OnAnnotateModeChanged(bool value)
    {
        OnPropertyChanged(nameof(AnnotateMode));
        OnPropertyChanged(nameof(CanvasMargin));
        OnPropertyChanged(nameof(ToolboxVisible));
        if (value)
        {
            PanelVisible = true;
            PanelTabIndex = 0;          // 标注页
        }
        else
        {
            CurrentTool = ToolType.Select;
            PropertyBarVisible = false; // 离开标注模式顺手收起属性条
            PanelTabIndex = 1;          // 信息页（看图模式默认看信息）
        }
    }

    /// <summary>切到「标注」页时一并进入标注模式，呼出左侧标注工具箱；离开该页不再强制退出，
    /// 以保留「标注模式开着、临时切到信息/导出页看一眼」的使用场景。</summary>
    partial void OnPanelTabIndexChanged(int value)
    {
        if (value == 0 && !AnnotateMode) AnnotateMode = true;
    }
    partial void OnZoomChanged(double value)
    {
        // 滚轮 / +/- 缩放立即反映到百分比，不等渲染帧。
        // 注意不能用旧的 DisplayScale 除以新 Zoom 去反推基准（会互相抵消，数字不动）；
        // 基准保持上次校准值，等 ImageView 下一帧回写 DisplayScale 时再校准。
        if (_suppressZoomSync) return;
        _suppressZoomSync = true;
        ZoomPercent = Math.Clamp(_fitBaseScale * value * 100, 1, 800);
        ZoomPercentBoxText = $"{(int)Math.Round(ZoomPercent)}%";
        ZoomSliderValue = PercentToSlider(ZoomPercent);
        _suppressZoomSync = false;
        OnPropertyChanged(nameof(ZoomPercentText));
    }
    partial void OnDisplayScaleChanged(double value)
    {
        if (Zoom > 0) _fitBaseScale = value / Zoom;
        OnPropertyChanged(nameof(ZoomPercentText));
    }

    partial void OnViewScaleModeChanged(ScaleMode value)
    {
        OnPropertyChanged(nameof(FitToggleTip));
        OnPropertyChanged(nameof(IsFitMode));
        OnPropertyChanged(nameof(IsActualMode));
    }

    partial void OnZoomPercentChanged(double value)
    {
        if (_suppressZoomSync) return;
        _suppressZoomSync = true;
        ZoomPercentBoxText = $"{(int)Math.Round(value)}%";
        ZoomSliderValue = PercentToSlider(value);
        _suppressZoomSync = false;
    }

    partial void OnZoomSliderValueChanged(double value)
    {
        if (_suppressZoomSync) return;
        var pct = SliderToPercent(value);
        _suppressZoomSync = true;
        ZoomPercent = pct;
        ZoomPercentBoxText = $"{(int)Math.Round(pct)}%";
        _suppressZoomSync = false;
        ApplyZoomPercent(pct);
    }

    private static double PercentToSlider(double percent)
        => 1000.0 * Math.Log(Math.Clamp(percent, 1, 800)) / Math.Log(800);

    private static double SliderToPercent(double slider)
        => Math.Clamp(Math.Exp(Math.Clamp(slider, 0, 1000) / 1000.0 * Math.Log(800)), 1, 800);

    /// <summary>
    /// 把目标百分比换算成 Zoom 并应用。适应窗口模式下基准是 fitBaseScale，
    /// 1:1 模式下基准是 1 —— 两种模式都要让实际显示比例等于目标百分比。
    /// </summary>
    private void ApplyZoomPercent(double percent)
    {
        var target = Math.Clamp(percent, 1, 800) / 100.0;
        var baseScale = ViewScaleMode == ScaleMode.Uniform ? _fitBaseScale : 1.0;
        if (baseScale <= 0) baseScale = 1;
        _suppressZoomSync = true;
        Zoom = target / baseScale;
        _suppressZoomSync = false;
    }

    /// <summary>设置缩放百分比（预设按钮 / 输入框 / 滑条共用）。</summary>
    [RelayCommand]
    private void SetZoomPercent(double percent)
    {
        var pct = Math.Clamp(percent, 1, 800);
        _suppressZoomSync = true;
        ZoomPercent = pct;
        ZoomPercentBoxText = $"{(int)Math.Round(pct)}%";
        ZoomSliderValue = PercentToSlider(pct);
        _suppressZoomSync = false;
        ApplyZoomPercent(pct);
    }

    /// <summary>输入框提交：接受「150」「150%」「1.5」等写法；「1.5」按倍数理解为 150%。</summary>
    public bool TryCommitZoomInput(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimEnd('%').Trim();
        if (!double.TryParse(s, out var v)) return false;
        // 纯小数（<1）视为倍数：0.5 → 50%；否则直接是百分比
        if (v > 0 && v < 1) v *= 100;
        SetZoomPercentCommand.Execute(Math.Clamp(v, 1, 800));
        return true;
    }
    partial void OnCurrentToolChanged(ToolType value)
    {
        OnPropertyChanged(nameof(IsEffectTool));
        OnPropertyChanged(nameof(IsTextTool));
        OnPropertyChanged(nameof(IsTextContextVisible));
        OnPropertyChanged(nameof(IsNotTextContext));
        OnPropertyChanged(nameof(ShowStrokeRow));
        OnPropertyChanged(nameof(ShowColorRow));
        OnPropertyChanged(nameof(IsSelectTool));
        // 切走工具就清掉文字选中，避免在别的工具下误改上一次选中的文字
        if (value != ToolType.Text) SelectedTextId = null;
    }

    partial void OnTextFontFamilyChanged(string value) => ApplyTextPropsToSelection();
    partial void OnTextFontSizeChanged(double value)
    {
        ApplyTextPropsToSelection();
        OnPropertyChanged(nameof(TextLetterSpacingPercent));
    }
    partial void OnTextBoldChanged(bool value) => ApplyTextPropsToSelection();
    partial void OnTextItalicChanged(bool value) => ApplyTextPropsToSelection();
    partial void OnTextLetterSpacingChanged(double value)
    {
        ApplyTextPropsToSelection();
        OnPropertyChanged(nameof(TextLetterSpacingPercent));
    }
    partial void OnTextLineHeightScaleChanged(double value)
    {
        ApplyTextPropsToSelection();
        OnPropertyChanged(nameof(TextLineSpacingPercent));
    }
    partial void OnTextAlignChanged(TextAlignment value)
    {
        OnPropertyChanged(nameof(IsTextAlignLeft));
        OnPropertyChanged(nameof(IsTextAlignCenter));
        OnPropertyChanged(nameof(IsTextAlignRight));
        ApplyTextPropsToSelection();
    }
    partial void OnCurrentColorChanged(string value) => SyncColorBrush();

    partial void OnThumbsVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(CanvasMargin));
        OnPropertyChanged(nameof(ThumbsBarVisible));
        // 由隐藏切到显示：若当前文件夹尚未生成缩略图，则懒加载
        if (value && !_thumbsBuilt) BuildThumbnailsAsync();
    }

    partial void OnUiVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(ToolboxVisible));
        OnPropertyChanged(nameof(ThumbsBarVisible));
        OnPropertyChanged(nameof(PanelChromeVisible));
        OnPropertyChanged(nameof(BottomChromeVisible));
        OnPropertyChanged(nameof(EmptyCanvasVisible));
        OnPropertyChanged(nameof(TopToolbarVisible));
    }

    partial void OnPanelVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(PanelChromeVisible));
    }

    partial void OnExportModeEnumChanged(ExportMode value)
    {
        OnPropertyChanged(nameof(IsPixelExportMode));
        OnPropertyChanged(nameof(IsFileSizeExportMode));
        OnPropertyChanged(nameof(ShowPixelSizeControls));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    partial void OnExportQualityChanged(double value) => OnPropertyChanged(nameof(ExportSummaryText));
    partial void OnExportFormatChanged(string value)
    {
        OnPropertyChanged(nameof(ExportSummaryText));
        OnPropertyChanged(nameof(IsIcoFormat));
        OnPropertyChanged(nameof(IsRasterFormat));
        OnPropertyChanged(nameof(ShowPixelSizeControls));
        OnPropertyChanged(nameof(IcoFramesHint));
        OnPropertyChanged(nameof(IsIcoCustomBg));
    }

    partial void OnExportIcoBackgroundChanged(IcoBackgroundMode value)
    {
        OnPropertyChanged(nameof(IsIcoCustomBg));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    partial void OnExportIcoBgColorChanged(string value) => OnPropertyChanged(nameof(ExportSummaryText));

    partial void OnExportIcoMaxSizeChanged(int value)
    {
        OnPropertyChanged(nameof(IcoFramesHint));
        OnPropertyChanged(nameof(ExportSummaryText));
    }
    partial void OnExportTargetKbChanged(double value) => OnPropertyChanged(nameof(ExportSummaryText));

    partial void OnExportTargetWidthChanged(double value)
    {
        if (_suppressAspect) return;
        _exportSizeAutoSync = false;                 // 用户手动介入后不再随翻页重置
        if (ExportKeepAspect && ExportSourceWidth > 0 && ExportSourceHeight > 0)
        {
            _suppressAspect = true;
            ExportTargetHeight = Math.Max(1, Math.Round(value * ExportSourceHeight / ExportSourceWidth));
            _suppressAspect = false;
        }
        OnPropertyChanged(nameof(ExportScaleText));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    partial void OnExportTargetHeightChanged(double value)
    {
        if (_suppressAspect) return;
        _exportSizeAutoSync = false;
        if (ExportKeepAspect && ExportSourceWidth > 0 && ExportSourceHeight > 0)
        {
            _suppressAspect = true;
            ExportTargetWidth = Math.Max(1, Math.Round(value * ExportSourceWidth / ExportSourceHeight));
            _suppressAspect = false;
        }
        OnPropertyChanged(nameof(ExportScaleText));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    partial void OnExportSourceWidthChanged(int value) => OnPropertyChanged(nameof(ExportScaleText));

    /// <summary>按原图百分比设定导出尺寸（0.5 = 原图一半）。</summary>
    public void ApplyExportScale(double percent)
    {
        if (ExportSourceWidth <= 0 || ExportSourceHeight <= 0) return;
        _suppressAspect = true;
        ExportTargetWidth = Math.Max(1, Math.Round(ExportSourceWidth * percent));
        ExportTargetHeight = Math.Max(1, Math.Round(ExportSourceHeight * percent));
        _suppressAspect = false;
        _exportSizeAutoSync = false;
        OnPropertyChanged(nameof(ExportScaleText));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    /// <summary>恢复到原图尺寸（100%），并重新开启随翻页自动同步。</summary>
    public void ResetExportSize()
    {
        if (ExportSourceWidth <= 0 || ExportSourceHeight <= 0) return;
        _suppressAspect = true;
        ExportTargetWidth = ExportSourceWidth;
        ExportTargetHeight = ExportSourceHeight;
        _suppressAspect = false;
        _exportSizeAutoSync = true;
        OnPropertyChanged(nameof(ExportScaleText));
        OnPropertyChanged(nameof(ExportSummaryText));
    }

    // ---------- 打开 / 导航 ----------
    /// <summary>自然排序（数字按数值而非字典序）：IMG_2 排在 IMG_10 之前。</summary>
    private static int NaturalCompare(string a, string b)
    {
        var cmp = StringComparer.OrdinalIgnoreCase;
        var i = 0; var j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                var si = i; var sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                // 去掉前导零后比较长度，再比较数值，避免 long 溢出
                var na = a.Substring(si, i - si).TrimStart('0');
                var nb = b.Substring(sj, j - sj).TrimStart('0');
                var r = na.Length.CompareTo(nb.Length);
                if (r != 0) return r;
                r = cmp.Compare(na, nb);
                if (r != 0) return r;
            }
            else
            {
                var r = cmp.Compare(a[i].ToString(), b[j].ToString());
                if (r != 0) return r;
                i++; j++;
            }
        }
        return a.Length.CompareTo(b.Length);
    }

    /// <summary>安全枚举目录下的图片（遇到无权限/损坏项跳过，不中断整体加载）。</summary>
    private static List<string> ScanImages(string folder) => ScanImageFiles(folder, false);

    /// <summary>单次相似图检索最多纳入的图片数（防止误选整个盘符时无限索引）。</summary>
    public const int MaxScanFiles = 4000;

    /// <summary>
    /// 枚举目录下的图片文件（recursive = 含子文件夹），供本地相似图索引使用。
    /// truncated = 命中 <see cref="MaxScanFiles"/> 上限被截断。
    /// </summary>
    public static List<string> ScanImageFiles(string folder, bool recursive, out bool truncated)
    {
        truncated = false;
        var list = new List<string>();
        if (!Directory.Exists(folder)) return list;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.System,
        };
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", options))
            {
                if (!ImageExts.Contains(Path.GetExtension(f))) continue;
                list.Add(f);
                if (list.Count >= MaxScanFiles) { truncated = true; break; }
            }
        }
        catch { /* 目录枚举中途不可访问：保留已有结果 */ }
        list.Sort(NaturalCompare);
        return list;
    }

    public static List<string> ScanImageFiles(string folder, bool recursive)
        => ScanImageFiles(folder, recursive, out _);

    /// <summary>定位文件在列表中的下标（忽略大小写与路径分隔符差异）。</summary>
    private static int IndexOfPath(List<string> files, string? path)
    {
        if (string.IsNullOrEmpty(path)) return -1;
        var target = Path.GetFullPath(path);
        for (var i = 0; i < files.Count; i++)
            if (string.Equals(Path.GetFullPath(files[i]), target, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    /// <summary>打开文件夹；initialFile 为可选的高亮文件，directOpen 表示用户「主动打开」（失败时弹错误提示）。</summary>
    public void LoadFolder(string folder, string? initialFile = null, bool directOpen = false)
    {
        if (!Directory.Exists(folder)) return;
        var files = ScanImages(folder);
        if (files.Count == 0) { StatusText = "该文件夹没有支持的图片格式"; return; }
        LoadList(files, Path.GetFullPath(folder), initialFile, directOpen);
    }

    /// <summary>加载一组文件：单文件时自动扩展到同目录全部图片（保证上下张可用）。</summary>
    public void LoadFiles(IEnumerable<string> paths, bool directOpen = false)
    {
        var list = paths.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return;

        if (list.Count == 1)
        {
            var dir = Path.GetDirectoryName(list[0]);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                LoadFolder(dir, list[0], directOpen);
                return;
            }
        }

        var sameDir = list.Select(Path.GetDirectoryName)
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count() == 1;
        if (sameDir)
        {
            list.Sort(NaturalCompare);
            LoadList(list, Path.GetDirectoryName(list[0]) ?? "", list[0], directOpen);
            return;
        }

        list.Sort(NaturalCompare);
        LoadList(list, "", list[0], directOpen);
    }

    /// <summary>
    /// 按「文件夹优先 → 单个文件 → 多个文件」打开一组路径。
    /// 拖放进窗口、拖到桌面快捷方式、命令行参数、右键「打开方式」最终都汇聚到这里。
    /// 这些都属于用户主动打开，标记 directOpen = true（失败时给出错误提示）。
    /// </summary>
    public void OpenPaths(IEnumerable<string> paths)
    {
        var dirs = new List<string>();
        var files = new List<string>();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try { full = Path.GetFullPath(raw.Trim().Trim('"')); }
            catch { continue; }                        // 非法路径：忽略
            if (Directory.Exists(full)) dirs.Add(full);
            else if (File.Exists(full)) files.Add(full);
        }

        if (dirs.Count > 0) { LoadFolder(dirs[0], null, true); return; }
        if (files.Count > 0) LoadFiles(files, true);
    }

    /// <summary>主动打开文件失败时由 ViewModel 抛出，供视图层弹出错误对话框。</summary>
    public event Action<string, string>? RequestOpenError;

    private void LoadList(List<string> files, string folder, string? initialFile, bool directOpen)
    {
        _files = files;
        FolderPath = folder;
        ImageCount = files.Count;
        BuildThumbnailsAsync();
        int idx = IndexOfPath(files, initialFile);
        if (idx < 0 && initialFile != null && File.Exists(initialFile))
        {
            // 请求的初始文件不在扫描列表里（扩展名未被收录，例如罕见格式）：
            // 直接尝试打开它本身，而不是静默跳到别的文件。
            _files = new List<string> { Path.GetFullPath(initialFile) };
            ImageCount = 1;
            idx = 0;
        }
        if (idx < 0) idx = 0;
        _ = ShowImageAsync(idx, directOpen);
    }

    /// <summary>
    /// 缩略图异步 / 懒加载：
    /// - 缩略图条隐藏时不创建任何占位项、也不解码，打开文件夹几乎瞬时（避免同目录大量图片时卡顿）；
    /// - 用户点开缩略图条后才在后台逐张生成，前台先显示文件名占位；
    /// - 切换文件夹会取消上一次未完成的生成；生成中给出「生成缩略图 n/总」进度提示。
    /// </summary>
    private void BuildThumbnailsAsync()
    {
        _thumbsCts?.Cancel();
        _thumbsCts?.Dispose();
        _thumbsCts = new CancellationTokenSource();
        var cts = _thumbsCts;
        _thumbsBuilt = false;

        // 缩略图条隐藏：不建占位、不解码，省去开销（之后展开时再构建）
        if (_files.Count == 0 || !ThumbsVisible)
        {
            ThumbsLoading = false;
            ThumbsProgress = "";
            return;
        }

        var cap = Math.Min(_files.Count, 200);
        var items = new ObservableCollection<ThumbnailItem>();
        for (var i = 0; i < cap; i++)
            items.Add(new ThumbnailItem { Index = i, Path = _files[i], Name = Path.GetFileName(_files[i]) });
        Thumbnails = items;
        _thumbsBuilt = true;

        ThumbsLoading = true;
        ThumbsProgress = $"生成缩略图 0/{cap}…";
        _ = Task.Run(() =>
        {
            var done = 0;
            foreach (var it in items)
            {
                if (cts.IsCancellationRequested) return;
                Bitmap? bmp = null;
                try { bmp = ImageLoader.LoadThumbnail(it.Path, 160); }
                catch { /* 单张失败忽略，继续后续 */ }
                var item = it; var b = bmp; var d = done + 1;
                Dispatcher.UIThread.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    item.Image = b;
                    ThumbsProgress = $"生成缩略图 {d}/{cap}…";
                    if (d >= cap) ThumbsLoading = false;
                });
                done = d;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (!cts.IsCancellationRequested) { ThumbsLoading = false; ThumbsProgress = ""; }
            });
        }, cts.Token);
    }

    private int _loadToken;

    /// <summary>
    /// 异步打开指定图片：解码放到后台线程，避免大图 / 慢盘时界面冻结；解码完成后回到 UI 线程更新显示。
    /// _loadToken 保证「最新一次请求」才生效，快速翻页 / 切换文件夹时旧请求的结果会被丢弃。
    /// directOpen = true 表示这是用户主动打开（失败弹错误提示），导航翻页则只更新状态栏。
    /// </summary>
    public async Task ShowImageAsync(int index, bool directOpen = false)
    {
        if (index < 0 || index >= _files.Count) return;
        var token = ++_loadToken;
        CropActive = false;
        CurrentIndex = index;
        var path = _files[index];
        StatusText = $"正在打开 {Path.GetFileName(path)}…";

        LoadedImage? loaded = null;
        Exception? err = null;
        try
        {
            // 注意：_current 来自 ImageCache，其 Full/Display 由缓存管理生命周期，
            // 这里不能 Dispose，否则缓存中的位图失效导致后续翻页崩溃。
            loaded = await Task.Run(() => _cache.GetOrLoad(path));
        }
        catch (Exception ex) { err = ex; }

        if (token != _loadToken) return;       // 已有更新的加载请求，丢弃本次结果

        if (err != null || loaded == null)
        {
            StatusText = $"打开失败: {err?.Message}";
            if (directOpen) RequestOpenError?.Invoke(Path.GetFileName(path), err?.Message ?? "未知错误");
            return;
        }

        _current = loaded;
        CurrentDisplay = loaded.Display;
        FileName = Path.GetFileName(path);
        OnPropertyChanged(nameof(FullPath));
        Exif = loaded.Exif;
        ExifList = loaded.Exif.Select(kv => new ExifEntry { Key = kv.Key, Value = kv.Value }).ToList();
        // ICO 等多帧容器：明确标注「显示的是最大那一帧」，避免把 256 × 256 误认为文件只有一个尺寸
        StatusText = loaded.FrameCount > 1
            ? $"{loaded.OriginalWidth} × {loaded.OriginalHeight}  ·  {loaded.Format}（共 {loaded.FrameCount} 帧，当前显示最大帧）"
            : $"{loaded.OriginalWidth} × {loaded.OriginalHeight}  ·  {loaded.Format}";

        // 导出基准尺寸；用户没手动改过时，默认导出原图尺寸（100%）
        _suppressAspect = true;
        ExportSourceWidth = loaded.OriginalWidth;
        ExportSourceHeight = loaded.OriginalHeight;
        if (_exportSizeAutoSync)
        {
            ExportTargetWidth = loaded.OriginalWidth;
            ExportTargetHeight = loaded.OriginalHeight;
        }
        _suppressAspect = false;
        OnPropertyChanged(nameof(ExportScaleText));
        OnPropertyChanged(nameof(ExportSummaryText));

        Zoom = 1; OffsetX = 0; OffsetY = 0; Rotation = 0;
        FlipX = false; FlipY = false; ViewScaleMode = ScaleMode.Uniform;
        // 换图后 fit 基准会变；先按 100% 占位，ImageView 下一帧回写 DisplayScale 后校准。
        _fitBaseScale = 1;
        _suppressZoomSync = true;
        ZoomPercent = 100;
        ZoomPercentBoxText = "100%";
        ZoomSliderValue = PercentToSlider(100);
        _suppressZoomSync = false;
        _transformDirty = false;

        LoadSidecar(path);
        BaseImageSelected = true;

        var neigh = new List<string>();
        if (index > 0) neigh.Add(_files[index - 1]);
        if (index < _files.Count - 1) neigh.Add(_files[index + 1]);
        _cache.Prefetch(neigh);
    }

    // ==================== 本地相似图检索（DINOv2 插件）====================

    /// <summary>相似图结果（底栏「相似图」标签的数据源）。</summary>
    public ObservableCollection<SimilarItem> SimilarItems { get; } = new();

    /// <summary>底栏缩略图卡当前显示「相似图」而非「本文件夹」。</summary>
    [ObservableProperty] private bool _similarTabActive;
    /// <summary>检索进行中（索引 / 比对）。</summary>
    [ObservableProperty] private bool _similarBusy;
    [ObservableProperty] private string _similarStatus = "";
    [ObservableProperty] private string _similarQueryName = "";

    public bool HasSimilarItems => SimilarItems.Count > 0;
    /// <summary>空结果提示：不在忙且没有结果时显示一行引导文字。</summary>
    public bool SimilarHintVisible => !SimilarBusy && SimilarItems.Count == 0;
    /// <summary>检索结束后的一行摘要（目录 · 张数 · 耗时）。</summary>
    public bool SimilarSummaryVisible => !SimilarBusy && SimilarStatus.Length > 0;
    /// <summary>底栏「本文件夹」标签是否激活（与「相似图」互斥）。</summary>
    public bool FolderTabActive => !SimilarTabActive;

    partial void OnSimilarTabActiveChanged(bool value)
    {
        // 切到相似图时把底栏叫出来，否则点了面板按钮却看不到结果区
        if (value && !ThumbsVisible) ThumbsVisible = true;
        OnPropertyChanged(nameof(FolderTabActive));
    }

    partial void OnSimilarBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(SimilarHintVisible));
        OnPropertyChanged(nameof(SimilarSummaryVisible));
    }

    public void SelectFolderTab() => SimilarTabActive = false;
    public void SelectSimilarTab() => SimilarTabActive = true;

    public void BeginSimilarSearch(string queryPath)
    {
        SimilarQueryName = Path.GetFileName(queryPath);
        SimilarStatus = "正在准备模型…";
        SimilarBusy = true;
        SimilarTabActive = true;
        SimilarItems.Clear();
        OnPropertyChanged(nameof(HasSimilarItems));
        OnPropertyChanged(nameof(SimilarHintVisible));
        OnPropertyChanged(nameof(SimilarSummaryVisible));
    }

    public void ReportSimilarProgress(EmbedProgress p)
        => SimilarStatus = p.Indexing ? $"索引特征 {p.Done}/{p.Total}…" : "正在比对…";

    public void CompleteSimilarSearch(SimilarSearchResult result, string folder)
    {
        SimilarBusy = false;
        SimilarItems.Clear();
        foreach (var h in result.Hits)
            SimilarItems.Add(new SimilarItem
            {
                Path = h.Path,
                Name = Path.GetFileName(h.Path),
                Score = h.Score,
            });
        OnPropertyChanged(nameof(HasSimilarItems));
        OnPropertyChanged(nameof(SimilarHintVisible));
        OnPropertyChanged(nameof(SimilarSummaryVisible));

        var name = string.IsNullOrEmpty(folder) ? "所选文件夹" : new DirectoryInfo(folder).Name;
        SimilarStatus = SimilarItems.Count == 0
            ? $"「{name}」里没有其它图片可比对"
            : $"{name} · {result.Indexed} 张 · {result.ElapsedMs / 1000.0:0.0}s"
              + (result.Truncated ? $"（仅前 {MaxScanFiles} 张）" : "");
        StatusText = SimilarStatus;
        LoadSimilarThumbnails();
    }

    public void FailSimilarSearch(string message)
    {
        SimilarBusy = false;
        SimilarStatus = message;
        StatusText = message;
        OnPropertyChanged(nameof(SimilarHintVisible));
        OnPropertyChanged(nameof(SimilarSummaryVisible));
    }

    /// <summary>结果缩略图逐张后台解码，先出文件名与相似度，图到位再补。</summary>
    private void LoadSimilarThumbnails()
    {
        var items = SimilarItems.ToList();
        _ = Task.Run(() =>
        {
            foreach (var it in items)
            {
                Bitmap? bmp = null;
                try { bmp = ImageLoader.LoadThumbnail(it.Path, 160); }
                catch { /* 单张失败留空 */ }
                var item = it;
                var b = bmp;
                Dispatcher.UIThread.Post(() => item.Image = b);
            }
        });
    }

    /// <summary>点击相似图结果：本批内直接切过去；跨目录则把那个目录（以该图为首）装进来。</summary>
    public async Task OpenSimilarAsync(SimilarItem item)
    {
        var idx = IndexOfPath(_files, item.Path);
        if (idx >= 0) { await ShowImageAsync(idx); return; }

        var dir = Path.GetDirectoryName(item.Path);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            LoadFolder(dir, item.Path);
    }

    [RelayCommand]
    private async Task Prev() { if (ImageCount > 0) await ShowImageAsync((CurrentIndex - 1 + ImageCount) % ImageCount); }
    [RelayCommand]
    private async Task Next() { if (ImageCount > 0) await ShowImageAsync((CurrentIndex + 1) % ImageCount); }

    [RelayCommand]
    private async Task GotoIndex(int index) => await ShowImageAsync(index);

    // ---------- 视图变换 ----------
    [RelayCommand]
    private void ZoomIn() => SetZoomPercentCommand.Execute(ZoomPercent * 1.2);

    [RelayCommand]
    private void ZoomOut() => SetZoomPercentCommand.Execute(ZoomPercent / 1.2);

    [RelayCommand]
    private void Fit()
    {
        Zoom = 1; OffsetX = 0; OffsetY = 0; Rotation = 0;
        ViewScaleMode = ScaleMode.Uniform;
        // 适应窗口后的百分比 = fit 基准 × 100；回写显示，等 ImageView 下一帧校准。
        SyncZoomPercentFromView();
    }

    [RelayCommand]
    private void ActualSize()
    {
        Zoom = 1; OffsetX = 0; OffsetY = 0; Rotation = 0;
        ViewScaleMode = ScaleMode.Actual;
        SyncZoomPercentFromView();
    }

    /// <summary>重置视图 / 原始像素轮换：适应窗口 ↔ 1:1。</summary>
    [RelayCommand]
    private void ToggleFitMode()
    {
        if (ViewScaleMode == ScaleMode.Uniform) ActualSizeCommand.Execute(null);
        else FitCommand.Execute(null);
    }

    /// <summary>由当前 Zoom / ViewScaleMode 反算百分比显示（不改动 Zoom）。</summary>
    private void SyncZoomPercentFromView()
    {
        var baseScale = ViewScaleMode == ScaleMode.Uniform ? _fitBaseScale : 1.0;
        var pct = Math.Clamp(baseScale * Zoom * 100, 1, 800);
        _suppressZoomSync = true;
        ZoomPercent = pct;
        ZoomPercentBoxText = $"{(int)Math.Round(pct)}%";
        ZoomSliderValue = PercentToSlider(pct);
        _suppressZoomSync = false;
    }

    [RelayCommand]
    private void RotateLeft()
    {
        Rotation -= 90;
        if (_current != null) _transformDirty = true;
    }

    [RelayCommand]
    private void RotateRight()
    {
        Rotation += 90;
        if (_current != null) _transformDirty = true;
    }

    [RelayCommand]
    private void FlipH()
    {
        FlipX = !FlipX;
        if (_current != null) _transformDirty = true;
    }

    [RelayCommand]
    private void FlipV()
    {
        FlipY = !FlipY;
        if (_current != null) _transformDirty = true;
    }

    [RelayCommand]
    private void ToggleUi()
    {
        IsUiHidden = !IsUiHidden;
        UiVisible = !IsUiHidden;
    }

    /// <summary>进入 / 退出标注模式。看图是默认形态，标注工具按需唤出。</summary>
    [RelayCommand]
    private void ToggleAnnotate() => AnnotateMode = !AnnotateMode;

    /// <summary>Esc：优先取消涂抹待命，再退出裁剪 / 对比 / 标注模式；已在看图模式则切换专注模式。</summary>
    [RelayCommand]
    private void Escape()
    {
        if (InpaintPending) CancelInpaintPending();
        else if (CropActive) CropActive = false;
        else if (VideoMode) ExitVideo();
        else if (CompareActive) ExitCompare();
        else if (AnnotateMode) AnnotateMode = false;
        else ToggleUi();
    }

    // ---------- 视频播放 ----------
    /// <summary>是否处于视频播放模式（覆盖在图片画布之上）。</summary>
    [ObservableProperty] private bool _videoMode;
    /// <summary>当前视频源路径（本地文件）。</summary>
    [ObservableProperty] private string? _videoSource;
    /// <summary>当前视频文件名。</summary>
    [ObservableProperty] private string _videoName = "";

    partial void OnVideoNameChanged(string value) => OnPropertyChanged(nameof(VideoNameDisplay));

    // ----- 播放状态（由视图层订阅播放器事件回写，驱动底部视频工具条） -----
    /// <summary>当前是否正在播放（决定按钮显示播放还是暂停图标）。</summary>
    [ObservableProperty] private bool _videoIsPlaying;
    /// <summary>当前播放位置（秒），进度条 OneWay 绑定源。</summary>
    [ObservableProperty] private double _videoPositionSeconds;
    /// <summary>总时长（秒），进度条上限。</summary>
    [ObservableProperty] private double _videoDurationSeconds;
    /// <summary>当前是否缓冲中（Loading / 首帧等待）。</summary>
    [ObservableProperty] private bool _videoBuffering;
    /// <summary>播放位置文本 mm:ss / h:mm:ss。</summary>
    [ObservableProperty] private string _videoPositionText = "00:00";
    /// <summary>总时长文本。</summary>
    [ObservableProperty] private string _videoDurationText = "00:00";
    /// <summary>音量 0~1。</summary>
    [ObservableProperty] private double _videoVolume = 1;
    /// <summary>是否静音。</summary>
    [ObservableProperty] private bool _videoMuted;
    /// <summary>是否循环播放。</summary>
    [ObservableProperty] private bool _videoLoop;
    /// <summary>播放质量（0=原画 1=高清 2=均衡 3=流畅），默认高清以免 4K 录屏过载。</summary>
    public NativeMedia.Avalonia.VideoPlaybackQuality VideoQuality
        => (NativeMedia.Avalonia.VideoPlaybackQuality)Math.Clamp(Settings.VideoQuality, 0, 3);

    /// <summary>视频是否已就绪（首帧已出 / 时长已拿到）。</summary>
    [ObservableProperty] private bool _videoReady;

    /// <summary>
    /// 暂停水印：仅在「已就绪 + 已暂停 + 未在缓冲」时压在画面正中。
    /// 少了 VideoBuffering 这一项，拖动进度条时会和水印叠在一起，看着像卡死。
    /// </summary>
    public bool VideoPauseMark => VideoReady && !VideoIsPlaying && !VideoBuffering;

    partial void OnVideoReadyChanged(bool value) => OnPropertyChanged(nameof(VideoPauseMark));
    partial void OnVideoIsPlayingChanged(bool value)
    {
        OnPropertyChanged(nameof(VideoPauseMark));
        OnPropertyChanged(nameof(VideoPlayPauseText));
    }
    partial void OnVideoBufferingChanged(bool value) => OnPropertyChanged(nameof(VideoPauseMark));

    /// <summary>右键菜单里的播放/暂停文案随状态变化。</summary>
    public string VideoPlayPauseText => VideoIsPlaying ? "暂停" : "播放";

    // ----- 变速（C 加速 / X 减速，步进 0.2×） -----
    /// <summary>当前播放速率，1.0 为正常。</summary>
    [ObservableProperty] private double _videoSpeed = 1.0;
    /// <summary>变速提示文字（画面顶部浮出）。</summary>
    [ObservableProperty] private string _videoSpeedToastText = "";
    /// <summary>变速提示是否显示。</summary>
    [ObservableProperty] private bool _videoSpeedToastVisible;

    /// <summary>速率文本，如「1.4×」。</summary>
    public string VideoSpeedText => $"{VideoSpeed:0.0}×";
    /// <summary>底栏倍速按钮提示：当前倍率 + 点击行为 + 快捷键。</summary>
    public string VideoSpeedTip => $"当前 {VideoSpeedText} · 点击加速 0.2× · C 加速 / X 减速";
    /// <summary>右键菜单：加速文案带上目标速率。</summary>
    public string VideoSpeedUpText => $"加速  C（{VideoSpeedText} → {StepSpeed(+1)}）";
    /// <summary>右键菜单：减速文案带上目标速率。</summary>
    public string VideoSpeedDownText => $"减速  X（{VideoSpeedText} → {StepSpeed(-1)}）";
    /// <summary>是否已经是正常速度（决定「恢复正常速度」是否可点）。</summary>
    public bool VideoSpeedIsNormal => Math.Abs(VideoSpeed - 1.0) < 0.001;

    /// <summary>按步进取值（不含边界判断），供菜单文案与切换共用。</summary>
    private string StepSpeed(int direction)
        => $"{Math.Clamp(Math.Round(VideoSpeed + direction * 0.2, 1), 0.4, 4.0):0.0}×";

    partial void OnVideoSpeedChanged(double value)
    {
        OnPropertyChanged(nameof(VideoSpeedText));
        OnPropertyChanged(nameof(VideoSpeedTip));
        OnPropertyChanged(nameof(VideoSpeedUpText));
        OnPropertyChanged(nameof(VideoSpeedDownText));
        OnPropertyChanged(nameof(VideoSpeedIsNormal));
    }

    /// <summary>播放后端运行状态（如 GPU 合成失败回退 CPU 抓帧时的诊断信息）。</summary>
    [ObservableProperty] private string _runtimeStatusText = "";
    /// <summary>是否有需要提示的后端状态。</summary>
    [ObservableProperty] private bool _hasRuntimeStatus;

    /// <summary>图片模式的工具条可见性（视频模式下让位给播放控制）。</summary>
    public bool IsImageMode => !VideoMode;

    partial void OnVideoModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsImageMode));
        // 视频模式下让位：图片专属的侧栏 / 标注工具箱 / 缩略图条全部收起
        OnPropertyChanged(nameof(PanelChromeVisible));
        OnPropertyChanged(nameof(ToolboxVisible));
        OnPropertyChanged(nameof(ThumbsBarVisible));
        OnPropertyChanged(nameof(BottomChromeVisible));
        OnPropertyChanged(nameof(TopChromeVisible));
        OnPropertyChanged(nameof(TopToolbarVisible));
        OnPropertyChanged(nameof(EmptyCanvasVisible));
        // 进视频先给 2 秒提示：控制条从底部升起，够用户看清快捷键与播放控制，
        // 之后随鼠标离开自动收起，进入纯画面状态。
        VideoChromePeek = value;
        if (!value)
        {
            // 退出视频时清空播放状态，避免下次进入残留上一次的进度。
            VideoIsPlaying = false;
            VideoPositionSeconds = 0;
            VideoDurationSeconds = 0;
            VideoBuffering = false;
            VideoPositionText = "00:00";
            VideoDurationText = "00:00";
        }
    }

    partial void OnVideoPositionSecondsChanged(double value)
        => VideoPositionText = FormatClock(TimeSpan.FromSeconds(Math.Max(0, value)));

    partial void OnVideoDurationSecondsChanged(double value)
        => VideoDurationText = FormatClock(TimeSpan.FromSeconds(Math.Max(0, value)));

    /// <summary>秒数格式化为 mm:ss，超过一小时用 h:mm:ss。</summary>
    public static string FormatClock(TimeSpan t)
    {
        if (t.TotalHours >= 1)
            return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
        return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
    }

    /// <summary>常见视频扩展名（用于判断打开 / 拖入的文件是否走视频模式）。</summary>
    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".avi", ".mkv", ".wmv", ".flv", ".webm",
        ".mpg", ".mpeg", ".3gp", ".ts", ".m2ts", ".vob", ".ogv",
    };

    public static bool IsVideoPath(string path)
        => VideoExts.Contains(Path.GetExtension(path));

    /// <summary>内嵌播放的体积上限（自动模式）。超过则交系统播放器，避免 MF 在 UI 线程同步 Load 卡死。</summary>
    private const long EmbeddedVideoMaxBytes = 80L * 1024 * 1024;

    /// <summary>
    /// 内嵌播放的硬上限：即便是「始终内嵌」也不会越过。
    /// 这道闸门的意义是——设置不该能让程序把自己卡死。
    /// </summary>
    private const long EmbeddedVideoHardLimitBytes = 1024L * 1024 * 1024;

    /// <summary>视频走内嵌还是系统播放器。</summary>
    public enum VideoRoute
    {
        /// <summary>阅画内嵌播放。</summary>
        Embedded,
        /// <summary>交系统关联播放器。</summary>
        System,
    }

    /// <summary>待内嵌播放的视频完整路径（进入视频模式后、挂 Source 前暂存）。</summary>
    private string? _pendingVideoFull;

    /// <summary>
    /// 按设置与文件体积决定走哪条路。只做"体积 + 设置"这一层判断，
    /// GPU 合成能力由视图层探测后追加否决（那边拿得到 compositor）。
    /// </summary>
    public VideoRoute DecideVideoRoute(string path, out string full, out long size)
    {
        full = "";
        size = 0;
        try { full = Path.GetFullPath(path); }
        catch { return VideoRoute.System; }
        if (!File.Exists(full)) return VideoRoute.System;
        try { size = new FileInfo(full).Length; } catch { size = 0; }

        var mode = Settings.VideoOpenMode; // 0=自动 1=优先内嵌 2=始终系统
        if (mode == 2) return VideoRoute.System;
        if (size > EmbeddedVideoHardLimitBytes) return VideoRoute.System;
        if (mode == 0 && size > EmbeddedVideoMaxBytes) return VideoRoute.System;
        return VideoRoute.Embedded;
    }

    /// <summary>体积超限时给用户的解释，避免"为什么没内嵌"变成黑盒。</summary>
    public string DescribeSystemRoute(long size)
        => size > EmbeddedVideoHardLimitBytes
            ? $"文件 {size / 1024 / 1024} MB 超过内嵌硬上限 1 GB"
            : $"文件 {size / 1024 / 1024} MB 超过内嵌阈值 80 MB";

    /// <summary>视频解码失败时由视图层回调，给出可读提示而不崩。</summary>
    public void ReportVideoError(string message)
    {
        StatusText = $"视频播放失败：{message}（可用右键「打开所在位置」或系统播放器查看）";
    }

    /// <summary>
    /// 用系统关联播放器打开视频，并退出内嵌模式。返回是否成功启动。
    /// <paramref name="reason"/> 用于在状态栏说明为什么会走这条路。
    /// </summary>
    public bool OpenVideoExternal(string full, string? reason = null)
    {
        // 每条「交系统播放器」的路都在这里留痕：复现时看 reason 就能一锤定音是哪条路触发的
        // （体积超限 / GPU 不支持 / 解码失败 / 看门狗超时 / 手动切换）。
        App.WriteDiag("video-external", $"调用 reason={reason ?? "(无)"} | VideoMode={VideoMode} | file={full}");
        VideoMode = false;
        VideoSource = null;
        ReleaseVideoAlias();
        _pendingVideoFull = null;
        VideoName = Path.GetFileName(full);
        FileName = VideoName;

        if (Services.VideoLauncher.TryOpen(full))
        {
            var size = 0L;
            try { size = new FileInfo(full).Length; } catch { }
            var why = string.IsNullOrEmpty(reason) ? DescribeSystemRoute(size) : reason;
            StatusText = $"已用系统播放器打开：{VideoName}（{why}）";
            return true;
        }

        StatusText = $"无法打开视频：{VideoName}（系统没有关联的播放器）";
        return false;
    }

    /// <summary>
    /// 进入视频模式但暂不挂 Source。
    /// 顺序很关键：必须先把播放层显示出来，控件才会挂进视觉树；
    /// 视觉树没建立时库拿不到 compositor，会直接掉进 CPU 抓帧分支（必卡）。
    /// 调用方随后探测 GPU，通过后再调 <see cref="AttachVideoSource"/>。
    /// </summary>
    public void EnterVideoPreparing(string full)
    {
        _pendingVideoFull = full;
        VideoName = Path.GetFileName(full);
        FileName = VideoName;
        VideoSource = null;
        VideoMode = true;
        StatusText = "正在准备播放…";
    }

    /// <summary>已进入视频模式但还没挂 Source 时的文件路径（异常兜底时需要它降级）。</summary>
    public string? VideoPendingPath => _pendingVideoFull;

    /// <summary>GPU 探测通过后挂上视频源，真正开始解码。</summary>
    /// <returns>false 表示路径无法桥接成 MF 可读形式，调用方应降级到系统播放器。</returns>
    public bool AttachVideoSource(out string failReason)
    {
        failReason = "";
        if (string.IsNullOrEmpty(_pendingVideoFull))
        {
            failReason = "没有待播放的视频";
            return false;
        }

        // MF 不会解码 file:/// 里的 %XX：中文名会被它当成名叫「%E5%AE%AB...」的文件，
        // 直接 0x80070002（找不到文件）。所以挂源前先桥接成纯 ASCII 路径。
        var playPath = Services.VideoPathBridge.TryPrepare(_pendingVideoFull, out var why);
        if (playPath == null)
        {
            failReason = $"路径含非 ASCII 字符且无法转换（{why}）";
            Yuehua.App.WriteDiag("video-bridge", $"FAIL src={_pendingVideoFull} | {why}");
            return false;
        }
        Yuehua.App.WriteDiag("video-bridge", $"OK {playPath}（源：{_pendingVideoFull}）");

        _videoAliasPath = playPath == _pendingVideoFull ? null : playPath;
        // MF 的 IMFMediaEngine.SetSource 期望 URI：传规范化 file:/// 而非裸 Windows 路径，
        // 否则含中文 / 空格的路径会让它解析失败甚至崩溃。
        VideoSource = new Uri(playPath).AbsoluteUri;
        // 文件名已经在标题栏（FileName = VideoName），底部状态栏不再重复"正在播放：xxx"。
        StatusText = "";
        return true;
    }

    /// <summary>为中文路径临时创建的 ASCII 链接路径（退出播放时清理）。</summary>
    private string? _videoAliasPath;

    private void ReleaseVideoAlias()
    {
        Services.VideoPathBridge.ReleaseAlias(_videoAliasPath);
        _videoAliasPath = null;
    }

    /// <summary>取消未完成的进入流程（GPU 不可用 / 超时），回到图片。</summary>
    public void AbortVideo()
    {
        _pendingVideoFull = null;
        VideoSource = null;
        ReleaseVideoAlias();
        VideoMode = false;
    }

    /// <summary>打开一个视频文件（兼容旧入口）：内部按新流程直接判定，不内嵌就交系统播放器。</summary>
    public void OpenVideo(string path)
    {
        var route = DecideVideoRoute(path, out var full, out var size);
        if (route == VideoRoute.System) { OpenVideoExternal(full); return; }
        EnterVideoPreparing(full);
        if (!AttachVideoSource(out var why)) OpenVideoExternal(full, why);
    }

    /// <summary>退出视频模式，回到图片查看。</summary>
    [RelayCommand]
    private void ExitVideo()
    {
        _pendingVideoFull = null;
        VideoMode = false;
        VideoSource = null;
        ReleaseVideoAlias();
        VideoName = "";

        // 标题栏绑定的是 FileName：视频期间被改成了视频文件名，退出后必须换回当前图片，
        // 否则顶栏会一直挂着那个视频名字（图片已经被换掉时更明显）。
        FileName = _current is null ? "" : Path.GetFileName(_current.Path);
        StatusText = _current is null
            ? "阅画 Yuehua — 拖入图片或点击「打开」"
            : _current.FrameCount > 1
                ? $"{_current.OriginalWidth} × {_current.OriginalHeight}  ·  {_current.Format}（共 {_current.FrameCount} 帧，当前显示最大帧）"
                : $"{_current.OriginalWidth} × {_current.OriginalHeight}  ·  {_current.Format}";

        // 速率是「这次播放」的状态，不要带到下一个视频里；引擎那边的默认速率也归位，
        // 否则下一次 Play 会沿用上一段视频设定的 defaultPlaybackRate。
        VideoSpeed = 1.0;
        VideoSpeedToastVisible = false;
    }

    // ---------- 文件归档：剪切当前图到固定目录 ----------
    /// <summary>归档目录（来自设置）。空表示尚未设置。</summary>
    public string ArchiveFolder => Settings.ArchiveFolder;

    /// <summary>设置对话框改完归档目录后调用，刷新界面绑定。</summary>
    public void RefreshArchiveFolder() => OnPropertyChanged(nameof(ArchiveFolder));

    // ---------- 外部插件 ----------
    /// <summary>已发现的插件（含不可用的，便于设置页展示缺少可执行程序的条目）。</summary>
    public ObservableCollection<PluginManifest> Plugins { get; } = new();
    /// <summary>按功能拆分的模块列表（设置页「插件」页，每项 = 一个任务 + 它的模型）。</summary>
    public ObservableCollection<PluginModule> PluginModules { get; } = new();
    /// <summary>工具面板 / 设置页显示的一行插件状态。</summary>
    public string PluginStatusText { get; private set; } = "正在扫描插件…";
    /// <summary>插件状态悬停详情（插件名 / 缺失项）。</summary>
    public string PluginStatusTip { get; private set; } = "";

    // ---------- AI 插件运行时提示 ----------
    /// <summary>是否正在执行 AI 插件（驱动画布遮罩，防重复点击）。</summary>
    [ObservableProperty] private bool _pluginBusy;
    /// <summary>插件空闲（供按钮 IsEnabled 绑定，避免 XAML 里写取反表达式）。</summary>
    public bool PluginIdle => !PluginBusy;

    partial void OnPluginBusyChanged(bool value) => OnPropertyChanged(nameof(PluginIdle));
    /// <summary>运行中的阶段文字，如「正在生成蒙版…」。</summary>
    [ObservableProperty] private string _pluginBusyText = "";
    /// <summary>已用秒数（每秒刷新，告诉用户进程没卡死）。</summary>
    [ObservableProperty] private int _pluginElapsedSeconds;
    /// <summary>计时文案（分 / 秒）。</summary>
    public string PluginElapsedText => PluginElapsedSeconds < 60
        ? $"已用 {PluginElapsedSeconds} 秒"
        : $"已用 {PluginElapsedSeconds / 60} 分 {PluginElapsedSeconds % 60} 秒";

    partial void OnPluginElapsedSecondsChanged(int value)
        => OnPropertyChanged(nameof(PluginElapsedText));

    private DispatcherTimer? _pluginTimer;
    private CancellationTokenSource? _pluginCts;

    /// <summary>插件可取消的令牌；视图层执行插件时传入。</summary>
    public CancellationToken PluginToken => _pluginCts?.Token ?? CancellationToken.None;

    /// <summary>开始一次插件执行：点亮遮罩、起计时、建取消令牌。</summary>
    public void BeginPlugin(string stageText)
    {
        if (PluginBusy) return;
        _pluginCts = new CancellationTokenSource();
        PluginBusy = true;
        PluginBusyText = stageText;
        PluginElapsedSeconds = 0;
        _pluginTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _pluginTimer.Tick += (_, _) => PluginElapsedSeconds++;
        _pluginTimer.Start();
    }

    /// <summary>更新运行阶段文字（生成蒙版 → 执行插件 → 完成）。</summary>
    public void SetPluginStage(string text) => PluginBusyText = text;

    /// <summary>结束插件执行：停计时、释放令牌、熄灭遮罩。</summary>
    public void EndPlugin()
    {
        _pluginTimer?.Stop();
        _pluginTimer = null;
        _pluginCts?.Dispose();
        _pluginCts = null;
        PluginBusy = false;
        PluginBusyText = "";
    }

    /// <summary>取消正在执行的插件（RunImageTaskAsync 收到令牌后会杀掉进程）。</summary>
    [RelayCommand]
    private void CancelPlugin() => _pluginCts?.Cancel();

    // ---------- AI 涂抹删除：待命 → 涂抹 → 确认 ----------
    /// <summary>是否处于「涂抹待命」：已切到画笔，等待用户涂完后点开始删除。</summary>
    [ObservableProperty] private bool _inpaintPending;

    public void RefreshPlugins()
    {
        var list = PluginManager.Discover(Settings.OcrPluginPath);
        Plugins.Clear();
        foreach (var p in list) Plugins.Add(p);

        PluginModules.Clear();
        foreach (var m in PluginManager.BuildModules(Settings.OcrPluginPath, list)) PluginModules.Add(m);

        var available = list.Where(p => p.IsAvailable).ToList();
        var missing = new List<string>();
        foreach (var task in new[] { PluginTask.Ocr, PluginTask.Inpaint, PluginTask.Upscale, PluginTask.Restore, PluginTask.DetectFaces, PluginTask.DetectPlates })
        {
            if (!available.Any(p => p.Tasks.Contains(task)))
                missing.Add(PluginManifest.TaskName(task));
        }

        PluginStatusText = available.Count == 0
            ? "未发现插件"
            : missing.Count == 0
                ? $"{available.Count} 个插件 · {PluginModules.Count} 项就绪"
                : $"缺少：{string.Join("、", missing)}";
        PluginStatusTip = available.Count == 0
            ? "把 plugin.json 与可执行文件放到 tools/plugins/ 下后重新扫描"
            : $"插件：{string.Join("、", available.Select(p => p.Name))}"
              + (missing.Count > 0 ? $"\n缺少：{string.Join("、", missing)}" : "");
        OnPropertyChanged(nameof(PluginStatusText));
        OnPropertyChanged(nameof(PluginStatusTip));
    }

    /// <summary>按任务查找第一个可用插件。</summary>
    public PluginManifest? FindPlugin(PluginTask task)
        => Plugins.FirstOrDefault(p => p.Tasks.Contains(task) && p.IsAvailable);

    /// <summary>
    /// 把检测结果（原图像素坐标）批量转成马赛克标注，加在当前图层并记一步历史。
    /// 返回实际添加的数量；坐标为 0 或越界的框会被丢弃。
    /// </summary>
    public int AddAutoMasks(IEnumerable<(double X, double Y, double W, double H)> boxes, string label)
    {
        var disp = CurrentDisplay?.Size ?? default;
        if (_current == null || disp.Width <= 0 || disp.Height <= 0) return 0;
        var scale = _current.OriginalWidth / disp.Width;

        var list = new List<Annotation>();
        foreach (var b in boxes)
        {
            if (b.W <= 1 || b.H <= 1) continue;
            var r = new Rect(b.X / scale, b.Y / scale, b.W / scale, b.H / scale);
            // 边缘外扩一点，保证车牌 / 人脸边缘不漏
            var pad = Math.Max(2, Math.Min(r.Width, r.Height) * 0.06);
            r = new Rect(r.X - pad, r.Y - pad, r.Width + pad * 2, r.Height + pad * 2);
            r = r.Intersect(new Rect(0, 0, disp.Width, disp.Height));
            if (r.Width <= 1 || r.Height <= 1) continue;

            list.Add(new MosaicAnnotation
            {
                X = r.X, Y = r.Y, W = r.Width, H = r.Height,
                Strength = 14,
            });
        }

        if (list.Count == 0) return 0;
        _engine.AddAnnotations(list, $"自动打码 · {label} × {list.Count}");
        NotifyLayersChanged();
        SaveSidecar();
        return list.Count;
    }

    /// <summary>
    /// 把当前图片「剪切」到归档目录：先退出对比（避免引用即将失效的位图），
    /// 再移动文件、从列表移除并跳到下一张。目标重名时自动加序号，绝不覆盖。
    /// 返回移动后的完整路径；失败抛异常由视图层提示。
    /// </summary>
    public string ArchiveCurrent()
    {
        if (_current == null || string.IsNullOrEmpty(_current.Path)) return "";
        var src = _current.Path;
        if (!File.Exists(src)) throw new FileNotFoundException("当前图片文件不存在", src);
        var dir = Settings.ArchiveFolder;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            throw new DirectoryNotFoundException("归档目录未设置或不存在");

        if (CompareActive) ExitCompare();

        var name = Path.GetFileName(src);
        var dst = Path.Combine(dir, name);
        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
            throw new IOException("当前图片已在归档目录中");

        // 重名不覆盖：追加 _1 / _2 …
        if (File.Exists(dst))
        {
            var stem = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            for (var i = 1; ; i++)
            {
                dst = Path.Combine(dir, $"{stem}_{i}{ext}");
                if (!File.Exists(dst)) break;
            }
        }

        File.Move(src, dst);
        _cache.Invalidate(src);

        // 从文件列表移除并跳到相邻一张
        var idx = _files.FindIndex(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(src), StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _files.RemoveAt(idx);
            ImageCount = _files.Count;
            if (_files.Count == 0)
            {
                _current = null;
                CurrentDisplay = null;
                CurrentIndex = -1;
                FileName = "";
                OnPropertyChanged(nameof(FullPath));
                StatusText = $"已归档：{Path.GetFileName(dst)}（文件夹已空）";
            }
            else
            {
                var next = Math.Min(idx, _files.Count - 1);
                _ = ShowImageAsync(next);
            }
            _thumbsBuilt = false;
            BuildThumbnailsAsync();
        }
        StatusText = $"已归档：{Path.GetFileName(dst)}";
        return dst;
    }

    // ---------- 新旧图对比 ----------
    /// <summary>由视图层选好对比图后调用：设置位图并进入对比模式，分割线复位为竖直居中。</summary>
    public void EnterCompare(Bitmap compareBitmap, string name)
    {
        CropActive = false;
        CompareSource = compareBitmap;
        CompareName = name;
        CompareActive = true;
        CompareAngle = 0;
        CompareOffset = 0;
        CompareFlip = false;
        StatusText = $"对比模式：当前图 ↔ {name}  ·  拖动分割线中点的手柄平移，两端手柄旋转";
    }

    /// <summary>
    /// AI 插件成功后：把结果图作为当前图打开，原图作为对比图，直接进入对比模式。
    /// 结果图另存到了别的目录，这里按单文件方式打开（不影响原文件夹列表）。
    /// </summary>
    /// <param name="resultPath">插件输出文件。</param>
    /// <param name="originalBitmap">处理前的显示位图，用作对比图。</param>
    /// <param name="originalName">处理前的文件名。</param>
    public async Task OpenResultAndCompareAsync(string resultPath, Bitmap originalBitmap, string originalName)
    {
        // 复制一份独立位图作对比图：原图仍由 ImageCache 管理，缓存淘汰会 Dispose 它的 Display，
        // 对比槽不能持有那个引用。缩略图级上限即可（对比只用于屏幕显示）。
        Bitmap compareCopy;
        using (var ms = new MemoryStream())
        {
            originalBitmap.Save(ms, new PngBitmapEncoderOptions());
            ms.Position = 0;
            compareCopy = new Bitmap(ms);
        }

        var full = Path.GetFullPath(resultPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            var files = Directory.EnumerateFiles(dir)
                .Where(f => ImageExts.Contains(Path.GetExtension(f)))
                .Select(Path.GetFullPath)
                .OrderBy(f => f, Comparer<string>.Create(NaturalCompare))
                .ToList();
            if (!files.Contains(full, StringComparer.OrdinalIgnoreCase))
                files.Add(full);
            files.Sort(NaturalCompare);
            var idx = files.FindIndex(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase));
            _files = files;
            FolderPath = dir;
            ImageCount = files.Count;
            BuildThumbnailsAsync();
            await ShowImageAsync(idx);
        }
        else
        {
            _files = new List<string> { full };
            FolderPath = "";
            ImageCount = 1;
            await ShowImageAsync(0);
        }
        EnterCompare(compareCopy, originalName);
    }

    /// <summary>进入 AI 涂抹待命：开标注模式 + 选画笔，等待用户在画布上涂抹。</summary>
    public void BeginInpaintPending()
    {
        if (_current == null || VideoMode || CompareActive) return;
        InpaintPending = true;
        AnnotateMode = true;
        CurrentTool = ToolType.Pen;
        StrokeWidth = 30; // 宽笔画涂满物体；细线 LaMa 只能插值成「涂抹」痕迹
        StatusText = "涂抹待命：画笔已调粗至 30，请涂满整个物体（不是画一条线），完成后点画布上方「开始 AI 删除」";
    }

    /// <summary>取消涂抹待命（保留已画的笔画，不强制清除）。</summary>
    public void CancelInpaintPending()
    {
        if (!InpaintPending) return;
        InpaintPending = false;
        StatusText = FileName;
    }

    /// <summary>退出对比模式（不释放位图：可能再次进入，且由 GC 回收）。</summary>
    [RelayCommand]
    private void ExitCompare()
    {
        CompareActive = false;
        StatusText = CurrentDisplay == null
            ? "阅画 Yuehua — 拖入图片或点击「打开」"
            : FileName;
    }

    /// <summary>对比开关键：有对比图时切换进出。</summary>
    [RelayCommand]
    private void ToggleCompare()
    {
        if (CompareActive) ExitCompare();
        else if (CompareSource != null) EnterCompare(CompareSource, CompareName);
    }

    /// <summary>分割线复位：竖直居中。</summary>
    [RelayCommand]
    private void ResetCompareLine()
    {
        CompareAngle = 0;
        CompareOffset = 0;
    }

    /// <summary>分割线转 90°（在竖 / 横之间切换）。</summary>
    [RelayCommand]
    private void RotateCompareLine()
    {
        CompareAngle = (CompareAngle + 90) % 360;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        // Ctrl+D 快速切换：把结果写入主题模式并落盘，避免下次启动被「跟随系统」覆盖。
        ThemeModeIndex = IsDark ? 1 : 2;
    }

    [RelayCommand]
    private void SelectTool(ToolType tool)
    {
        CurrentTool = tool;
        // 点左侧任一标注工具（非「选择」）即自动呼出右侧标注页，让粗细 / 颜色 / 强度 toolbar 立即可见。
        // 「选择」工具保持纯看图，不弹面板。
        if (tool != ToolType.Select && !VideoMode)
        {
            AnnotateMode = true;
            PanelVisible = true;
            PanelTabIndex = 0;
        }
    }

    // ---------- 标注 ----------
    public void AddAnnotation(Annotation a)
    {
        _engine.AddAnnotation(a);
        BaseImageSelected = false;
        NotifyLayersChanged();
        SaveSidecar();
    }

    /// <summary>按 Id 找标注（含隐藏图层），供画布拖动 / 编辑定位。</summary>
    public Annotation? FindAnnotation(Guid id)
        => _engine.Layers.SelectMany(l => l.Items).FirstOrDefault(a => a.Id == id);

    /// <summary>拖动结束 / 文字改完后记一步历史并保存侧车。</summary>
    public void CommitAnnotationEdit(Guid id, string label)
    {
        _engine.CommitAnnotationEdit(id, label);
        NotifyLayersChanged();
        SaveSidecar();
    }

    [RelayCommand]
    private void Undo() { _engine.Undo(); NotifyLayersChanged(); SaveSidecar(); }

    [RelayCommand]
    private void Redo() { _engine.Redo(); NotifyLayersChanged(); SaveSidecar(); }

    /// <summary>跳到历史中的某一步（历史列表点击）。</summary>
    [RelayCommand]
    private void JumpToHistory(int index) { _engine.JumpTo(index); NotifyLayersChanged(); SaveSidecar(); }

    public void SelectLayer(int id)
    {
        _engine.CurrentLayerId = id;
        CurrentLayerId = id;
        BaseImageSelected = false;
    }

    /// <summary>选中「原图」基底行：之后的拖动平移画布而不是移动标注。</summary>
    public void SelectBaseImage() => BaseImageSelected = true;

    [RelayCommand]
    private void NewLayer()
    {
        _engine.NewLayer();
        CurrentLayerId = _engine.CurrentLayerId;
        NotifyLayersChanged();
    }

    [RelayCommand]
    private void DeleteLayer(int id)
    {
        _engine.RemoveLayer(id);
        CurrentLayerId = _engine.CurrentLayerId;
        NotifyLayersChanged();
        SaveSidecar();
    }

    [RelayCommand]
    private void ToggleLayerVisible(int id)
    {
        var l = GetLayer(id);
        if (l != null) _engine.SetLayerVisible(id, !l.Visible);
        NotifyLayersChanged();
        SaveSidecar();
    }

    [RelayCommand]
    private void ToggleLayerBake(int id)
    {
        var l = GetLayer(id);
        if (l != null) _engine.SetLayerBake(id, !l.BakeIntoExport);
        NotifyLayersChanged();
        SaveSidecar();
    }

    private AnnotationLayer? GetLayer(int id) => _engine.Layers.FirstOrDefault(l => l.Id == id);

    /// <summary>为当前工具创建一个标注（矩形/椭圆/箭头/直线/文字/马赛克/模糊）。</summary>
    public Annotation NewShapeForTool(ToolType tool, Point start, Point end)
    {
        var color = CurrentColor;
        var sw = StrokeWidth;
        var layer = CurrentLayerId;
        switch (tool)
        {
            case ToolType.Rectangle:
            {
                double x = start.X, y = start.Y, w = end.X - start.X, h = end.Y - start.Y;
                Annotation.Normalize(ref x, ref y, ref w, ref h);
                return new RectangleAnnotation { X = x, Y = y, W = w, H = h, Color = color, StrokeWidth = sw, LayerId = layer };
            }
            case ToolType.Ellipse:
            {
                double x = start.X, y = start.Y, w = end.X - start.X, h = end.Y - start.Y;
                Annotation.Normalize(ref x, ref y, ref w, ref h);
                return new EllipseAnnotation { X = x, Y = y, W = w, H = h, Color = color, StrokeWidth = sw, LayerId = layer };
            }
            case ToolType.Line:
                return new LineAnnotation { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y, Color = color, StrokeWidth = sw, LayerId = layer };
            case ToolType.Arrow:
                return new ArrowAnnotation { X1 = start.X, Y1 = start.Y, X2 = end.X, Y2 = end.Y, Color = color, StrokeWidth = sw, LayerId = layer };
            case ToolType.Text:
                return new TextAnnotation { X = start.X, Y = start.Y, Text = CurrentText, FontSize = Math.Max(10, sw * 8), Color = color, LayerId = layer };
            case ToolType.Mosaic:
            {
                double x = start.X, y = start.Y, w = end.X - start.X, h = end.Y - start.Y;
                Annotation.Normalize(ref x, ref y, ref w, ref h);
                return new MosaicAnnotation { X = x, Y = y, W = w, H = h, Color = color, StrokeWidth = sw, Strength = EffectStrength, LayerId = layer };
            }
            case ToolType.Blur:
            {
                double x = start.X, y = start.Y, w = end.X - start.X, h = end.Y - start.Y;
                Annotation.Normalize(ref x, ref y, ref w, ref h);
                return new BlurAnnotation { X = x, Y = y, W = w, H = h, Color = color, StrokeWidth = sw, Strength = EffectStrength, LayerId = layer };
            }
            default:
                return new RectangleAnnotation { X = start.X, Y = start.Y, W = 1, H = 1, Color = color, LayerId = layer };
        }
    }

    public FreehandAnnotation NewFreehand(Point p)
        => new() { Points = new List<DPoint> { new(p.X, p.Y) }, Color = CurrentColor, StrokeWidth = StrokeWidth, LayerId = CurrentLayerId };

    // ---------- 侧车文件（标注持久化）----------
    private void SaveSidecar()
    {
        if (_current == null) return;
        try
        {
            var sc = new AnnotationSidecar { ImagePath = _current.Path, Layers = _engine.Layers.ToList() };
            var json = System.Text.Json.JsonSerializer.Serialize(sc, JsonContext.Default.AnnotationSidecar);
            File.WriteAllText(_current.Path + ".yuehua.json", json);
        }
        catch { /* 标注持久化失败不阻塞看图 */ }
    }

    private void LoadSidecar(string path)
    {
        var p = path + ".yuehua.json";
        if (File.Exists(p))
        {
            try
            {
                var sc = System.Text.Json.JsonSerializer.Deserialize<AnnotationSidecar>(
                    File.ReadAllText(p), JsonContext.Default.AnnotationSidecar);
                if (sc != null && sc.Layers.Count > 0)
                {
                    _engine.LoadLayers(sc.Layers);
                    CurrentLayerId = _engine.CurrentLayerId;
                    NotifyLayersChanged();
                    return;
                }
            }
            catch { /* 解析失败则用空白图层 */ }
        }
        _engine = new AnnotationEngine();
        CurrentLayerId = _engine.CurrentLayerId;
        NotifyLayersChanged();
    }

    private void NotifyLayersChanged()
    {
        OnPropertyChanged(nameof(Layers));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(HasAnnotations));
        CurrentLayerId = _engine.CurrentLayerId;
        RefreshHistory();
    }

    private void RefreshHistory()
    {
        History.Clear();
        var steps = _engine.History;
        var cur = _engine.Cursor;
        for (var i = 0; i < steps.Count; i++)
        {
            History.Add(new HistoryItem
            {
                Index = i,
                Text = i == 0 ? $"起点 · {steps[i].Label}" : $"{i} · {steps[i].Label}",
                IsCurrent = i == cur,
                IsFuture = i > cur,
            });
        }
        OnPropertyChanged(nameof(HistoryHeaderText));
        OnPropertyChanged(nameof(UndoTip));
        OnPropertyChanged(nameof(RedoTip));
    }

    // ---------- 导出 ----------
    private void SyncExport(ExportOptions o)
    {
        o.Mode = ExportModeEnum;
        o.TargetWidth = (int)ExportTargetWidth;
        o.TargetHeight = (int)ExportTargetHeight;
        o.KeepAspect = ExportKeepAspect;
        o.Quality = (int)ExportQuality;
        o.TargetBytes = (long)(ExportTargetKb * 1024);
        o.Format = ExportFormat;
        o.Filter = ExportFilterEnum;
        o.IcoBackground = ExportIcoBackground;
        o.IcoBgColor = ExportIcoBgColor;
        o.IcoMaxSize = ExportIcoMaxSize;
        o.BakeAnnotations = ExportBake;
        o.Effect = ExportEffectIndex == 1 ? ExportEffect.PencilSketch : ExportEffect.None;
        if (HasCrop)
        {
            o.CropRect = CropRect;
            var (cw, ch) = GetCropOutputSize();
            if (SelectedCropPreset is { IsIdPhoto: true } p)
            {
                o.TargetWidth = cw;
                o.TargetHeight = ch;
                o.Dpi = p.Dpi;
                o.KeepAspect = false;
            }
            else if (o.Mode == ExportMode.Pixel)
            {
                o.TargetWidth = cw;
                o.TargetHeight = ch;
            }
        }
        else
        {
            o.CropRect = null;
            o.Dpi = 0;
        }
        // 烘焙当前视图变换：导出即「把旋转 / 翻转后的图另存为新文件」，关闭保存提示才有意义
        o.Rotation = (int)Math.Round(Rotation);
        o.FlipX = FlipX;
        o.FlipY = FlipY;
    }

    public async Task ExportAsync(string outPath)
    {
        if (_current == null) return;
        var opts = new ExportOptions();
        SyncExport(opts);
        await Task.Run(() =>
        {
            try
            {
                ExportService.Export(_current, _engine.Layers, opts, outPath);
                StatusText = $"已导出: {Path.GetFileName(outPath)}";
            }
            catch (Exception ex)
            {
                StatusText = $"导出失败: {ex.Message}";
            }
        });
        // 导出成功后，视图变换已落到文件，未保存标记清除（再关闭不再提示）
        _transformDirty = false;
    }

    public void ResetView() => Fit();
}
