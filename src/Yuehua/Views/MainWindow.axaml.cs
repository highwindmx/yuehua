using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using NativeMedia.Avalonia;
using Yuehua.Models;
using Yuehua.Services;
using Yuehua.ViewModels;

namespace Yuehua.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    private static readonly StreamGeometry GeoMaximize =
        StreamGeometry.Parse("M5.5 5.5 L18.5 5.5 L18.5 18.5 L5.5 18.5 Z");
    private static readonly StreamGeometry GeoRestore =
        StreamGeometry.Parse("M8.5 5.5 L18.5 5.5 L18.5 15.5 L8.5 15.5 Z M5.5 8.5 L15.5 8.5 L15.5 18.5 L5.5 18.5 Z M8.5 5.5 L8.5 8.5 M18.5 15.5 L18.5 18.5");

    // 画布指针交互状态
    private enum DragMode { None, Pan, Draw, CompareLine, Crop, MoveAnno, Marquee }
    private DragMode _drag = DragMode.None;
    private Point _dragStartDoc;
    private Point _screenStart;
    private Point _offsetStart;
    private Point _marqueeStart;                // 框选起手点（屏幕坐标）
    private bool _panStarted;                   // 平移是否已越过起手阈值（避免单击就把图挪走）
    private FreehandAnnotation? _penAnno;
    // 元素 / 图层拖动：按「累计位移」逐帧应用，避免为每种形状各存一份原始几何
    private List<Annotation>? _dragItems;
    private double _dragAppliedDx, _dragAppliedDy;
    private bool _dragIsLayer;
    private Guid _dragCommitId;
    // 文字就地编辑
    private TextAnnotation? _textEditAnno;      // 正在编辑的文字（null = 新建）
    private Point _textEditDoc;                 // 新建文字的文档落点
    // 对比分割线手柄拖动
    private CompareHandle _compareHandle = CompareHandle.None;
    // 裁剪框拖动
    private CropHandle _cropHandle = CropHandle.None;
    private Rect _cropStartRect;
    private Point _cropStartDoc;

    // 浮动工具条：拖动状态
    private Border? _dragCard;
    private string _dragWhich = "";
    private Point _dragOrigin;
    private double _cardX, _cardY;
    private bool _dragMoved;

    // 标注属性条：右键落点算出的「理想」位置（未夹紧），布局变化后据此重新夹回可见区域
    private double _propertyBarAnchorLeft, _propertyBarAnchorTop;

    // 空闲自动淡出（只作用于可浮动的标注工具箱 / 缩略图条；顶栏已并入标题栏固定显示）
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private DateTime _lastInput = DateTime.Now;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        // 右键属性条展开时，左键点其它工具只关闭属性条、不切换工具。
        // 在隧道阶段拦截，早于按钮自身的 PointerPressed / Click 处理。
        ToolBoxCard.AddHandler(PointerPressedEvent, OnToolBoxPreviewPointerPressed, RoutingStrategies.Tunnel);

        // 纯图标按钮的可访问名称：窗口打开后从 ToolTip 统一搬运一次（无障碍 4.1.2）。
        Opened += (_, _) => Services.UiAccessibility.ApplyNames(this);

        // 默认窗口大小：取主屏工作区的较小比例并居中，避免一打开就占满屏幕。
        var golden = 0.56;
        var screen = Screens.Primary;
        if (screen != null)
        {
            var wa = screen.WorkingArea;
            Width = Math.Clamp((int)(wa.Width * golden), MinWidth, wa.Width);
            Height = Math.Clamp((int)(wa.Height * golden), MinHeight, wa.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        // A5：窗口尺寸变化时切换侧栏布局（独立列 / 覆盖式浮层）
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        ApplyResponsiveLayout(Width);
        UpdateCanvasCursor();

        // 属性条常驻监听：窗口变矮 / 变窄会挤掉可见区，属性条自身换工具后高度也会变
        Overlay.SizeChanged += (_, _) => ClampPropertyBar();
        PropertyBar.SizeChanged += (_, _) => ClampPropertyBar();

        // 关闭前：若有未保存的视图变换（旋转 / 翻转），弹「是否保存」提示
        Closing += OnClosing;

        // 标题栏内的工具条（并入顶栏）窄屏下可横向滚动，无需额外钳制。

        // 图标（任务栏 / 系统标题栏 / 左上角品牌位）：从 Avalonia 资源加载，AOT 下同样可用。
        // 用 try 包裹：资源缺失只影响观感，不应导致窗口构造失败。
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://Yuehua/Assets/yuehua.png"));
            var bmp = new Bitmap(s);
            Icon = new WindowIcon(bmp);
            BrandIcon.Source = bmp;
        }
        catch { /* 图标缺失不影响主功能 */ }

        // 需要弹文件对话框的快捷键（无法纯声明式绑定，走代码注入）
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+O"), Command = new AsyncRelayCommand(OpenFileAsync) });
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+Shift+O"), Command = new AsyncRelayCommand(OpenFolderAsync) });
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+S"), Command = new AsyncRelayCommand(ExportAsync) });
        KeyBindings.Add(new KeyBinding { Gesture = KeyGesture.Parse("Ctrl+OemComma"), Command = new RelayCommand(OpenSettings) });

        // 输入追踪：任何鼠标 / 键盘输入都算「活跃」，用于驱动浮动卡片的空闲淡出。
        // 用隧道 + handledEventsToo，保证画布吃掉事件（e.Handled=true）时也能收到。
        this.AddHandler(PointerMovedEvent, (_, _) => _lastInput = DateTime.Now,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        this.AddHandler(PointerWheelChangedEvent, (_, _) => _lastInput = DateTime.Now,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        this.AddHandler(KeyDownEvent, (_, _) => _lastInput = DateTime.Now,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        // 文字编辑框打开时，Esc 先关编辑框，不要触发 VM 的 Escape（会误退出标注模式）
        this.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (TextEditorCard?.IsVisible == true && e.Key == Key.Escape)
            {
                CloseTextEditor();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // 编辑框开了 AcceptsReturn，TextBox 类处理会先把 Enter 当换行吃掉；
        // 因此在这里的隧道阶段拦截：Enter 提交，Shift+Enter 放行给 TextBox 换行。
        this.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (TextEditorCard?.IsVisible != true || e.Key != Key.Return) return;
            if (!ReferenceEquals(e.Source, TextEditorBox)) return;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
            e.Handled = true;
            CommitTextEditor();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _idleTimer.Tick += OnIdleTick;
        // 常驻模式没有淡出逻辑，没必要让计时器每 220ms 空转一次。
        if (_vm.RevealMode != ToolbarRevealMode.Always) _idleTimer.Start();
        Closed += (_, _) =>
        {
            _idleTimer.Stop();
            _similarCts?.Cancel();
            VisionClient.Instance.Dispose();
        };

        // 拖拽打开
        DragDrop.SetAllowDrop(this, true);
        this.AddHandler(DragDrop.DropEvent, OnDrop);

        // 图层高亮跟随「当前图层」：新建图层 / 撤销 / 重做 / 打开图片后都重新选中对应行，
        // 否则 ListBox 会因 ItemsSource 重建而丢失选中态（标注时就看不到高亮）。
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.Layers) or nameof(MainViewModel.CurrentLayerId))
            {
                Dispatcher.UIThread.Post(SyncLayerSelection, DispatcherPriority.Background);
                // 撤销 / 重做 / 删图层后，原先选中的标注可能已不存在：清掉虚线框，避免画在幽灵对象上
                if (ImageView.SelectedAnnotation is { } sel &&
                    !_vm.Layers.Any(l => l.Items.Contains(sel)))
                    ImageView.SelectedAnnotation = null;
                ImageView.SelectedAnnotations = null;
            }
            else if (e.PropertyName is nameof(MainViewModel.CurrentDisplay))
            {
                ImageView.SelectedAnnotation = null;
                ImageView.SelectedAnnotations = null;
            }
            else if (e.PropertyName is nameof(MainViewModel.CurrentTool) or nameof(MainViewModel.SelectGesture))
            {
                if (_vm.CurrentTool != ToolType.Select) ClearAnnotationSelection();
                UpdateCanvasCursor();
            }
        };
        SyncLayerSelection();

        // 主动打开文件失败时弹出轻量错误提示（导航翻页失败只更新状态栏，不弹窗）
        _vm.RequestOpenError += (title, detail) =>
            Dispatcher.UIThread.Post(() =>
                new MessageDialog("无法打开文件", title, detail).ShowDialog(this));

        // 视频播放：控件事件回写 VM + 视频模式期间用轻量定时器同步进度
        Services.VideoPathBridge.CleanStaleAliases();
#if DEBUG
        // 库内部按 State / IsPlaying 决定要不要继续给合成器送帧，
        // 出问题时这两个的迁移顺序就是唯一线索（Debug 专用，Release 不编译）。
        Player.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name is "State" or "IsPlaying")
                App.WriteDiag("video-state", $"{e.Property.Name} → state={Player.State} playing={Player.IsPlaying}");
        };
#endif
        _videoSyncTimer.Tick += (_, _) => SyncVideoState();
        _videoChromeTimer.Tick += (_, _) => TickVideoChromeHover();
        Player.Opened += (_, _) => Dispatcher.UIThread.Post(MarkVideoReady);
        Player.Playing += (_, _) => Dispatcher.UIThread.Post(() => { _vm.VideoIsPlaying = true; MarkVideoReady(); });

        // 状态回落救援：打开流程收尾时会把 State 打回 Ready（覆盖掉我们抢先做的 Play）。
        // 一旦落回 Ready，就补一次启动，把帧泵重新拉起来——否则画面不来、声音照走。
        Player.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name != "State" || Player.State != MediaState.Ready) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_vm.VideoMode) return;
                MarkVideoReady();                      // 若之前因 Loading 被挡回去，这里补上
                if (_videoReady && _playbackWanted) _ = Player.PlayAsync();
            });
        };
        Player.Paused += (_, _) => Dispatcher.UIThread.Post(() => _vm.VideoIsPlaying = false);
        Player.Ended += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            _vm.VideoIsPlaying = false;
            _vm.VideoPositionSeconds = 0;
        });
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        // 隧道阶段先截获视频快捷键，避免 ← → 被「上一张/下一张」的 KeyBinding 抢走
        AddHandler(KeyDownEvent, OnVideoKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);

        // 进度条拖动：必须用 Tunnel + handledEventsToo 挂。
        // Slider 在类处理里就把 PointerPressed/Released 标成 Handled，XAML 上直接挂的回调永远收不到，
        // 于是 _videoScrubbing 一直 false → 100ms 同步定时器把播放位置写回 Value → 拖动时拇指被弹回去，
        // 松手也没有 Seek，表现出来就是"进度条拖不动"。
        VideoProgress.AddHandler(PointerPressedEvent, OnVideoScrubStart,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        VideoProgress.AddHandler(PointerReleasedEvent, OnVideoScrubRelease,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        VideoProgress.AddHandler(PointerCaptureLostEvent, OnVideoScrubCaptureLost,
            RoutingStrategies.Tunnel, handledEventsToo: true);

        // UI 线程兜底：布局 / 模板过程中抛的异常（例如 native 子窗口创建失败）默认会直接终止进程。
        // 视频模式下把它接住并降级到系统播放器，至少让人看得到画面而不是秒退。
        Dispatcher.UIThread.UnhandledException += OnUiThreadUnhandledException;
    }

    private void OnUiThreadUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        App.WriteDiag("ui-exception", e.Exception?.ToString() ?? "(null)");

        // 只在视频模式下兜底；其它异常维持原样，免得把真正的 bug 吞掉。
        if (!_vm.VideoMode) return;

        // 优先用用户原始路径：VideoSource 可能在临时 vlink 链接上（中文路径桥接产物），
        // 拿它开系统播放器会显示 v-xxxx.mp4 这种临时名，而且链接随后就会被清掉。
        string? path = _vm.VideoPendingPath;
        if (string.IsNullOrEmpty(path))
        {
            var source = _vm.VideoSource;
            try { if (!string.IsNullOrEmpty(source)) path = new Uri(source).LocalPath; } catch { }
        }

        var msg = e.Exception?.Message ?? "未知错误";
        e.Handled = true;
        _vm.AbortVideo();

        if (path != null && File.Exists(path))
            _vm.OpenVideoExternal(path, $"内嵌播放异常：{msg}");
        else
            _vm.ReportVideoError(msg);
    }

    private bool _syncingLayerSelection;

    private void SyncLayerSelection()
    {
        if (_syncingLayerSelection) return;
        if (LayerList == null) return;   // 标注页尚未构建（首次布局前）
        _syncingLayerSelection = true;
        try
        {
            var target = _vm.Layers.FirstOrDefault(l => l.Id == _vm.CurrentLayerId);
            if (target != null && !ReferenceEquals(LayerList.SelectedItem, target))
                LayerList.SelectedItem = target;
        }
        finally { _syncingLayerSelection = false; }
    }

    // ---------- 设置 ----------
    private void OnSettingsClick(object? sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings() => new SettingsDialog(_vm).ShowDialog(this);

    /// <summary>
    /// 工具条显现方式的驱动：常驻 / 空闲淡出 / 悬停上缘。
    /// 只影响浮动卡片；标签固定（贴边）时卡片本身不透明、不参与隐藏。
    /// </summary>
    private void OnIdleTick(object? sender, EventArgs e)
    {
        switch (_vm.RevealMode)
        {
            case ToolbarRevealMode.Always:
                if (_vm.IsFaded) _vm.SetFaded(false);
                break;

            case ToolbarRevealMode.IdleFade:
            case ToolbarRevealMode.EdgeHover:
            {
                // 浮现/隐藏只作用于仍可浮动的标注工具箱与缩略图条；顶栏已并入标题栏固定显示
                var overCard = ToolBoxCard.IsPointerOver || ThumbsCard.IsPointerOver;
                var idle = (DateTime.Now - _lastInput).TotalSeconds;
                _vm.SetFaded(!overCard && idle >= Math.Max(0.5, _vm.FadeDelaySeconds));
                break;
            }
        }
    }

    // ---------- A5 右侧面板：宽度拖拽 + 窄窗覆盖式浮层 ----------
    private bool _panelResizing;
    private double _panelResizeStartX;
    private double _panelResizeStartWidth;

    private void OnPanelGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || sender is not Control c) return;
        _panelResizing = true;
        _panelResizeStartX = e.GetPosition(this).X;
        _panelResizeStartWidth = SidePanel.Bounds.Width;
        e.Pointer.Capture(c);
        e.Handled = true;
    }

    private void OnPanelGripMoved(object? sender, PointerEventArgs e)
    {
        if (!_panelResizing) return;
        // 把手在面板左缘：向右拖 = 面板变窄，故取负号。
        _vm.PanelWidth = _panelResizeStartWidth - (e.GetPosition(this).X - _panelResizeStartX);
        e.Handled = true;
    }

    private void OnPanelGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_panelResizing) return;
        _panelResizing = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }
    private void OnPanelGripReleased(object? sender, PointerCaptureLostEventArgs e)
    {
        _panelResizing = false;
    }

    /// <summary>窗口 ≥700 时侧栏占独立列；&lt;700 时移到画布列做覆盖层，画布不再被挤窄。</summary>
    private void ApplyResponsiveLayout(double width)
    {
        _vm.WindowContentWidth = width;
        var narrow = width < 700;
        if (_vm.IsNarrowWindow != narrow) _vm.IsNarrowWindow = narrow;
        Grid.SetColumn(SidePanel, narrow ? 0 : 1);
        SidePanel.SetValue(ZIndexProperty, narrow ? 8 : 0);
        SidePanel.HorizontalAlignment = narrow
            ? Avalonia.Layout.HorizontalAlignment.Right
            : Avalonia.Layout.HorizontalAlignment.Stretch;
    }

    /// <summary>画布光标跟随「选择」工具形态：手型 = 平移，框选 = 十字；其它工具保持默认。</summary>
    private void UpdateCanvasCursor()
    {
        ImageView.Cursor = _vm.CurrentTool != ToolType.Select
            ? Cursor.Default
            : new Cursor(_vm.SelectGesture == SelectGesture.Pan
                ? StandardCursorType.Hand
                : StandardCursorType.Cross);
    }

    /// <summary>清掉画布上的标注选中态（单个 / 框选集合 / 橡皮筋 / 文字选中）。</summary>
    private void ClearAnnotationSelection()
    {
        ImageView.SelectedAnnotation = null;
        ImageView.SelectedAnnotations = null;
        ImageView.MarqueeRect = null;
        _vm.SelectedTextId = null;
    }

    // ---------- 标注属性条：右键工具显隐，贴到该工具右侧 ----------
    /// <summary>
    /// 属性条已展开时，左键点击「另一个」工具：只收起属性条，不切换工具。
    /// 走隧道阶段，确保按钮的 Click 不会发生。
    /// </summary>
    private void OnToolBoxPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_vm.PropertyBarVisible) return;
        if (!e.GetCurrentPoint(ToolBoxCard).Properties.IsLeftButtonPressed) return;
        if ((e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ToolButton>().FirstOrDefault() is not { } btn) return;
        if (btn.Tool == _vm.PropertyBarTool) return;   // 同一工具：保持原行为

        _vm.PropertyBarVisible = false;
        e.Handled = true;
    }

    private void OnToolPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not ToolButton btn) return;
        // 只截右键；左键仍走 Button.Command 切工具
        if (!e.GetCurrentPoint(btn).Properties.IsRightButtonPressed) return;
        e.Handled = true;

        var tool = btn.Tool;

        // 右键 = 切换工具 + 显隐属性条；同一工具再次右键收起
        if (_vm.PropertyBarVisible && _vm.PropertyBarTool == tool)
        {
            _vm.PropertyBarVisible = false;
            return;
        }

        _vm.SelectToolCommand.Execute(tool);
        _vm.PropertyBarTool = tool;
        ShowPropertyBarFor(btn);
    }

    /// <summary>按工具按钮的当前位置展开属性条（供右键与探针共用）。</summary>
    private void ShowPropertyBarFor(ToolButton btn)
    {
        // 按按钮在 Overlay 中的位置定位：优先右侧，空间不够翻到左侧
        var mat = btn.TransformToVisual(Overlay);
        if (mat is { } m)
        {
            var p = m.Transform(new Point(0, 0));
            const double barWidth = 244;   // 内容 216 + 内边距；只用于左右翻转判断，真实宽度由夹紧时实测
            var left = Math.Max(4, p.X + btn.Bounds.Width + 8);
            if (left + barWidth > Overlay.Bounds.Width)
                left = Math.Max(4, p.X - barWidth - 8);
            // 记下未夹紧的锚点：真实高度要等布局完成后才知道，届时再按需上移（见 ClampPropertyBar）
            _propertyBarAnchorLeft = left;
            _propertyBarAnchorTop = Math.Max(4, p.Y - 6);
            _vm.PropertyBarMargin = new Thickness(left, _propertyBarAnchorTop, 0, 0);
        }
        _vm.PropertyBarVisible = true;

        // IsVisible 之后当帧内 Bounds 还是 0，等一次布局完成再夹紧：
        // 文字工具的属性条约 200px，而最小窗口（240 高）的画布行只有 ~168px，
        // 越出画布行的那截会落到 Row2 底栏下面（底栏 ZIndex=20 且不透明），看着就是「下半截被遮罩」。
        Dispatcher.UIThread.Post(ClampPropertyBar, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 把属性条夹回画布行可见区域：底边不进入底栏，左右不越出画布。
    /// 触发点：右键展开、窗口尺寸变化、属性条自身高度变化（换工具 / 选中文字后行数不同）。
    /// </summary>
    private void ClampPropertyBar()
    {
        if (!_vm.PropertyBarVisible) return;
        var area = Overlay.Bounds;
        if (area.Width <= 0 || area.Height <= 0) return;

        const double gap = 8;       // 与底栏 / 画布边缘留一点呼吸，避免紧贴分割线
        // 极矮窗口下至少留出的属性条高度（放不下就内部滚动）。
        // 文字排版有 6 行，单行工具（马赛克 / 模糊 / 画笔）只需一行的位置，
        // 统一按文字的高度预留会把底部工具往上顶——所以按当前内容分档。
        var minBar = _vm.IsTextContextVisible ? 120 : 56;

        // 关键：不再用 DesiredSize 反推高度。切换工具那一帧 DesiredSize 还是上一工具的旧值
        // （实测从文字切到马赛克时旧值 442px，新内容只有 39px），据此算出的 maxTop 会把
        // 马赛克属性条从按钮旁 y=404 一路抬到 y=76，看着就是「飘到上面去了」。
        // 改为「顶边固定、高度受限」：锚点不因内容变化而上移，放不下时由 ScrollViewer 滚。
        var top = Math.Clamp(_propertyBarAnchorTop, 4, Math.Max(4, area.Height - minBar - gap));
        var maxHeight = Math.Max(minBar, area.Height - gap - top);
        if (Math.Abs(PropertyBar.MaxHeight - maxHeight) > 0.5) PropertyBar.MaxHeight = maxHeight;

        var barWidth = PropertyBar.Bounds.Width > 0 ? PropertyBar.Bounds.Width : 244;
        var left = Math.Clamp(_propertyBarAnchorLeft, 4, Math.Max(4, area.Width - barWidth - 4));

        var current = _vm.PropertyBarMargin;
        if (Math.Abs(current.Left - left) > 0.5 || Math.Abs(current.Top - top) > 0.5)
            _vm.PropertyBarMargin = new Thickness(left, top, 0, 0);
    }

    // ---------- 浮动工具条拖动 ----------
    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border b || b.Tag is not string which) return;
        _dragCard = which switch
        {
            "tools" => ToolBoxCard,
            "thumbs" => ThumbsCard,
            _ => null,
        };
        if (_dragCard == null) return;

        _dragWhich = which;
        _dragOrigin = e.GetPosition(Overlay);
        _cardX = _dragCard.Bounds.X;
        _cardY = _dragCard.Bounds.Y;
        _dragMoved = false;
        e.Pointer.Capture(b);
        e.Handled = true;
    }

    private void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (_dragCard == null) return;

        var p = e.GetPosition(Overlay);
        var maxX = Overlay.Bounds.Width - _dragCard.Bounds.Width;
        var maxY = Overlay.Bounds.Height - _dragCard.Bounds.Height;
        var nx = Math.Clamp(_cardX + (p.X - _dragOrigin.X), 0, Math.Max(0, maxX));
        var ny = Math.Clamp(_cardY + (p.Y - _dragOrigin.Y), 0, Math.Max(0, maxY));

        _vm.SetFloatPosition(_dragWhich, nx, ny);
        _dragMoved = true;
        e.Handled = true;
    }

    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragCard == null) return;
        if (_dragMoved) SettingsService.Save(_vm.Settings);   // 只在真的拖动过才落盘
        _dragCard = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    // ---------- 打开 ----------
    private async void OnOpenFile(object? sender, RoutedEventArgs e) => await OpenFileAsync();

    private async Task OpenFileAsync()
    {
        var files = await this.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开图片",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("图片")
            {
                Patterns = new[] { "*.jpg","*.jpeg","*.png","*.webp","*.bmp","*.gif","*.tif","*.tiff","*.ico",
                                   "*.heic","*.heif","*.avif","*.cr2","*.nef","*.arw","*.dng","*.raw","*.psd",
                                   "*.mp4","*.m4v","*.mov","*.avi","*.mkv","*.wmv","*.flv","*.webm","*.mpg","*.mpeg" }
            } }
        });
        var f = files.FirstOrDefault();
        if (f != null)
        {
            var path = f.Path.LocalPath;
            if (MainViewModel.IsVideoPath(path)) await OpenVideoSmartAsync(path);
            else _vm.LoadFolder(Path.GetDirectoryName(path)!, path, directOpen: true);
        }
    }

    private async void OnOpenFolder(object? sender, RoutedEventArgs e) => await OpenFolderAsync();

    private async Task OpenFolderAsync()
    {
        var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "打开文件夹",
            AllowMultiple = false,
        });
        var fo = folders.FirstOrDefault();
        if (fo != null) _vm.LoadFolder(fo.Path.LocalPath);
    }

    // ---------- 新旧图对比 ----------
    /// <summary>顶栏对比按钮：已在对比模式则退出；否则弹窗选一张旧图并进入对比。</summary>
    private async void OnCompareClick(object? sender, RoutedEventArgs e)
    {
        if (_vm.CompareActive)
        {
            _vm.ExitCompareCommand.Execute(null);
            return;
        }

        var files = await this.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要对比的旧图",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("图片")
            {
                Patterns = new[] { "*.jpg","*.jpeg","*.png","*.webp","*.bmp","*.gif","*.tif","*.tiff","*.ico",
                                   "*.heic","*.heif","*.avif","*.cr2","*.nef","*.arw","*.dng","*.raw","*.psd" }
            } }
        });
        var f = files.FirstOrDefault();
        if (f == null) return;

        try
        {
            // 对比图只用于屏幕显示，走缩略图级解码上限（2600），避免大图占内存。
            var bmp = await Task.Run(() => ImageLoader.LoadThumbnail(f.Path.LocalPath, 2600));
            _vm.EnterCompare(bmp, Path.GetFileName(f.Path.LocalPath));
        }
        catch (Exception ex)
        {
            await new MessageDialog("无法打开对比图", f.Name, ex.Message).ShowDialog(this);
        }
    }

    // ---------- 画布右键菜单 ----------
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string pvParam, uint fWinIni);
    private const uint SPI_SETDESKWALLPAPER = 0x0014;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    private void OnContextCopy(object? sender, RoutedEventArgs e)
    {
        var bmp = _vm.CurrentDisplay;
        if (bmp == null) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        _ = clipboard?.SetBitmapAsync(bmp);
    }

    private async void OnContextCopyPath(object? sender, RoutedEventArgs e)
    {
        var path = _vm.FullPath;
        if (string.IsNullOrEmpty(path)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        await clipboard.SetTextAsync(path);
        _vm.StatusText = $"已复制路径：{path}";
    }

    private async void OnContextSaveAs(object? sender, RoutedEventArgs e) => await ExportAsync();

    // ---------- 裁剪 / 证件照 ----------
    private void OnContextCrop(object? sender, RoutedEventArgs e)
        => _vm.CropActive = !_vm.CropActive;

    private void OnCropCancelClick(object? sender, RoutedEventArgs e) => _vm.CropActive = false;

    private async void OnCropApplyClick(object? sender, RoutedEventArgs e)
    {
        if (!_vm.CropActive || _vm.Current == null) return;
        var (w, h) = _vm.GetCropOutputSize();
        if (w < 1 || h < 1)
        {
            await new MessageDialog("裁剪区域无效", _vm.FileName, "请先在画布上拖出一个有效的裁剪区域。").ShowDialog(this);
            return;
        }

        var preset = _vm.SelectedCropPreset;
        var format = _vm.ExportFormat == "ico" ? "jpeg" : _vm.ExportFormat;
        var def = Path.GetFileNameWithoutExtension(_vm.FileName) + "_" + (preset?.FileTag ?? "crop") + "." + format;

        IStorageFolder? start = null;
        if (!string.IsNullOrEmpty(_vm.FolderPath) && Directory.Exists(_vm.FolderPath))
        {
            try { start = await StorageProvider.TryGetFolderFromPathAsync(_vm.FolderPath); }
            catch { start = null; }
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "裁剪并另存为",
            SuggestedFileName = def,
            DefaultExtension = "." + format,
            SuggestedStartLocation = start,
            FileTypeChoices = new[]
            {
                new FilePickerFileType(format.ToUpper()) { Patterns = new[] { "*." + format } },
            },
        });
        if (file == null) return;

        try
        {
            await _vm.ExportCropAsync(file.Path.LocalPath, w, h, format, preset?.Dpi ?? 0);
        }
        catch (Exception ex)
        {
            await new MessageDialog("裁剪导出失败", _vm.FileName, ex.Message).ShowDialog(this);
        }
    }

    // ---------- Base64 / 隐私信息 ----------
    private async void OnContextBase64(object? sender, RoutedEventArgs e)
    {
        if (_vm.Current == null) return;
        await new Base64Dialog(_vm.FullPath).ShowDialog(this);
    }

    private async void OnPanelMetadataClick(object? sender, RoutedEventArgs e)
    {
        var loaded = _vm.Current;
        if (loaded == null) return;
        await new MetadataDialog(loaded, _vm.FullPath).ShowDialog(this);
    }

    // ---------- AI 插件工具 ----------
    private async void OnPanelUpscaleClick(object? sender, RoutedEventArgs e)
        => await RunImagePluginAsync(PluginTask.Upscale, "_upscaled");

    private async void OnPanelRestoreClick(object? sender, RoutedEventArgs e)
        => await RunImagePluginAsync(PluginTask.Restore, "_restored");

    private async void OnPanelInpaintClick(object? sender, RoutedEventArgs e)
        => await BeginInpaintAsync();

    /// <summary>涂抹待命：直接切到画笔（在画布上涂），确认后才执行插件。</summary>
    private Task BeginInpaintAsync()
    {
        var loaded = _vm.Current;
        if (loaded == null) return Task.CompletedTask;
        if (_vm.InpaintPending) return Task.CompletedTask;
        if (_vm.PluginBusy) return Task.CompletedTask;

        // 对比模式下先退出，避免与标注模式抢画布
        if (_vm.CompareActive) _vm.ExitCompareCommand.Execute(null);

        // 提前校验插件，避免用户涂完才发现没装
        if (_vm.FindPlugin(PluginTask.Inpaint) == null)
        {
            _ = new MessageDialog("涂抹删除插件未安装", "涂抹删除需要外部插件",
                "请在 tools/plugins/ 下新建插件目录，放入 plugin.json 与可执行程序（tasks 包含 \"inpaint\"）。" +
                "插件从 stdin 读取 JSON 请求（含 input / output / mask），把修复结果写到 output 指定的文件。")
                .ShowDialog(this);
            return Task.CompletedTask;
        }

        _vm.AnnotateMode = true;
        _vm.BeginInpaintPending();
        return Task.CompletedTask;
    }

    /// <summary>横幅「开始 AI 删除」：确认涂抹完成，真正执行 inpainting。</summary>
    private async void OnInpaintConfirmClick(object? sender, RoutedEventArgs e)
    {
        _vm.CancelInpaintPending();
        await RunInpaintAsync();
    }

    private void OnInpaintCancelClick(object? sender, RoutedEventArgs e) => _vm.CancelInpaintPending();

    private async void OnPanelFaceMaskClick(object? sender, RoutedEventArgs e)
        => await AutoMaskAsync(PluginTask.DetectFaces, "人脸");

    private async void OnPanelPlateMaskClick(object? sender, RoutedEventArgs e)
        => await AutoMaskAsync(PluginTask.DetectPlates, "车牌");

    /// <summary>检测任务：插件把框写到临时 JSON，主程序批量加马赛克标注。</summary>
    private async Task AutoMaskAsync(PluginTask task, string label)
    {
        if (_vm.Current == null || _vm.PluginBusy) return;

        var plugin = _vm.FindPlugin(task);
        if (plugin == null)
        {
            await new MessageDialog($"{label}检测插件未安装", $"自动{label}打码需要 AI 插件",
                "需要统一视觉插件（tools/plugins/vision/）。模型用 tools/fetch-models.ps1 下载后，到设置页重新扫描插件。")
                .ShowDialog(this);
            return;
        }

        var jsonPath = Path.Combine(Path.GetTempPath(), $"yuehua_{label}_{Guid.NewGuid():N}.json");
        _vm.BeginPlugin($"正在检测{label}…（可点取消）");
        try
        {
            var result = await PluginManager.RunImageTaskAsync(plugin, task, _vm.FullPath, jsonPath,
                cancellationToken: _vm.PluginToken);
            if (!result.Ok)
            {
                _vm.StatusText = $"{label}检测失败：{result.Message}";
                await new MessageDialog($"{label}检测失败", _vm.FileName, result.Message).ShowDialog(this);
                return;
            }

            var boxes = new List<(double, double, double, double)>();
            using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath)))
            {
                if (doc.RootElement.TryGetProperty("boxes", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var b in arr.EnumerateArray())
                    {
                        var x = Num(b, "x");
                        var y = Num(b, "y");
                        var w = Num(b, "w");
                        var h = Num(b, "h");
                        if (w > 0 && h > 0) boxes.Add((x, y, w, h));
                    }
                }
            }

            var count = _vm.AddAutoMasks(boxes, label);
            _vm.StatusText = count > 0
                ? $"已添加 {count} 处{label}马赛克（标注页可继续调整）"
                : $"未检测到{label}";
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"{label}检测失败：{ex.Message}";
            await new MessageDialog($"{label}检测失败", _vm.FileName, ex.Message).ShowDialog(this);
        }
        finally
        {
            _vm.EndPlugin();
            try { File.Delete(jsonPath); } catch { }
        }
    }

    private static double Num(JsonElement obj, string name)
        => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    /// <summary>涂抹删除：用可见图层里的画笔笔画生成蒙版，交给 inpainting 插件。</summary>
    private async Task RunInpaintAsync()
    {
        var loaded = _vm.Current;
        if (loaded == null) return;
        if (_vm.PluginBusy) return;

        var hasStrokes = _vm.Layers.Any(l => l.Visible) &&
                         _vm.Layers.Where(l => l.Visible)
                             .SelectMany(l => l.Items)
                             .OfType<FreehandAnnotation>()
                             .Any(p => p.Points.Count > 1);
        if (!hasStrokes)
        {
            await new MessageDialog("还没有涂抹区域", "先用画笔涂出要删除的物体",
                "已进入标注模式的画笔工具：把要删除的物体涂满，再点画布上方「开始 AI 删除」。")
                .ShowDialog(this);
            return;
        }

        var plugin = _vm.FindPlugin(PluginTask.Inpaint);
        if (plugin == null)
        {
            await new MessageDialog("涂抹删除插件未安装", "涂抹删除需要外部插件",
                "请在 tools/plugins/ 下新建插件目录，放入 plugin.json 与可执行程序（tasks 包含 \"inpaint\"）。" +
                "插件从 stdin 读取 JSON 请求（含 input / output / mask），把修复结果写到 output 指定的文件。")
                .ShowDialog(this);
            return;
        }

        var def = Path.GetFileNameWithoutExtension(_vm.FileName) + "_inpaint.png";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "涂抹删除 — 另存为",
            SuggestedFileName = def,
            DefaultExtension = ".png",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("PNG") { Patterns = new[] { "*.png" } },
                new FilePickerFileType("JPEG") { Patterns = new[] { "*.jpg", "*.jpeg" } },
            },
        });
        if (file == null) return;

        var outPath = file.Path.LocalPath;
        var maskPath = Path.Combine(Path.GetTempPath(), $"yuehua_mask_{Guid.NewGuid():N}.png");
        // 处理前的原图位图与文件名：成功后用于「结果 ↔ 原图」对比
        var originalBitmap = _vm.CurrentDisplay;
        var originalName = _vm.FileName;
        var canceled = false;
        _vm.BeginPlugin("正在生成蒙版…");
        try
        {
            var mask = await Task.Run(() => MaskService.CreateFreehandMask(loaded, _vm.Layers, maskPath));
            if (mask == null)
            {
                _vm.StatusText = "没有可用的画笔笔画";
                return;
            }

            _vm.SetPluginStage("正在执行 AI 涂抹删除…（可点取消）");
            var result = await PluginManager.RunImageTaskAsync(
                plugin, PluginTask.Inpaint, _vm.FullPath, outPath, maskPath,
                cancellationToken: _vm.PluginToken);
            if (!result.Ok)
            {
                canceled = _vm.PluginToken.IsCancellationRequested;
                _vm.StatusText = canceled ? "已取消涂抹删除" : $"涂抹删除失败：{result.Message}";
                if (!canceled)
                    await new MessageDialog("涂抹删除失败", originalName, result.Message).ShowDialog(this);
                return;
            }

            _vm.SetPluginStage("已完成，正在打开结果对比…");
            _vm.StatusText = $"已生成：{Path.GetFileName(outPath)}";
            if (originalBitmap != null)
                await _vm.OpenResultAndCompareAsync(outPath, originalBitmap, originalName);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
            _vm.StatusText = "已取消涂抹删除";
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"涂抹删除失败：{ex.Message}";
            await new MessageDialog("涂抹删除失败", originalName, ex.Message).ShowDialog(this);
        }
        finally
        {
            _vm.EndPlugin();
            try { File.Delete(maskPath); } catch { }
        }
    }

    /// <summary>整图 AI 任务（细节放大 / 旧照修复）：选输出路径，插件写文件。</summary>
    private async Task RunImagePluginAsync(PluginTask task, string suffix)
    {
        var loaded = _vm.Current;
        if (loaded == null) return;

        var taskName = PluginManifest.TaskName(task);
        var plugin = _vm.FindPlugin(task);
        if (plugin == null)
        {
            await new MessageDialog($"{taskName}插件未安装", $"{taskName}需要外部插件",
                "请在 tools/plugins/ 下新建插件目录，放入 plugin.json 与可执行程序（tasks 里包含 \"" +
                task.ToString().ToLowerInvariant() +
                "\"）。插件从 stdin 读取 JSON 请求，把结果写到 output 指定的文件；放好后到「设置 → 图片 → 外部插件」点「重新扫描插件」。")
                .ShowDialog(this);
            return;
        }

        var def = Path.GetFileNameWithoutExtension(_vm.FileName) + suffix + ".png";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"{PluginManifest.TaskName(task)} — 另存为",
            SuggestedFileName = def,
            DefaultExtension = ".png",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("PNG") { Patterns = new[] { "*.png" } },
                new FilePickerFileType("JPEG") { Patterns = new[] { "*.jpg", "*.jpeg" } },
                new FilePickerFileType("WebP") { Patterns = new[] { "*.webp" } },
            },
        });
        if (file == null) return;

        var outPath = file.Path.LocalPath;
        var originalBitmap = _vm.CurrentDisplay;
        var originalName = _vm.FileName;
        var canceled = false;
        _vm.BeginPlugin($"正在执行{taskName}…（可点取消）");
        try
        {
            var result = await PluginManager.RunImageTaskAsync(plugin, task, _vm.FullPath, outPath,
                cancellationToken: _vm.PluginToken);
            if (!result.Ok)
            {
                canceled = _vm.PluginToken.IsCancellationRequested;
                _vm.StatusText = canceled ? $"已取消{taskName}" : $"{taskName}失败：{result.Message}";
                if (!canceled)
                    await new MessageDialog($"{taskName}失败", originalName, result.Message).ShowDialog(this);
                return;
            }

            _vm.SetPluginStage("已完成，正在打开结果对比…");
            _vm.StatusText = $"已生成：{Path.GetFileName(outPath)}";
            if (originalBitmap != null)
                await _vm.OpenResultAndCompareAsync(outPath, originalBitmap, originalName);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
            _vm.StatusText = $"已取消{taskName}";
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"{taskName}失败：{ex.Message}";
            await new MessageDialog($"{taskName}失败", originalName, ex.Message).ShowDialog(this);
        }
        finally
        {
            _vm.EndPlugin();
        }
    }

    private void OnContextSetWallpaper(object? sender, RoutedEventArgs e)
    {
        var path = _vm.FullPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            var ok = SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, path,
                SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            _vm.StatusText = ok ? $"已设为桌面背景：{Path.GetFileName(path)}" : "设为桌面背景失败（不支持的格式或系统限制）";
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"设为桌面背景失败：{ex.Message}";
        }
    }

    private void OnContextOpenLocation(object? sender, RoutedEventArgs e)
    {
        var path = _vm.FullPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            _vm.StatusText = $"打开位置失败：{ex.Message}";
        }
    }

    private async void OnPanelOcrClick(object? sender, RoutedEventArgs e)
    {
        var path = _vm.FullPath;
        if (string.IsNullOrEmpty(path)) return;

        var plugin = _vm.FindPlugin(PluginTask.Ocr);
        if (plugin == null)
        {
            await new MessageDialog("文字识别需要独立插件", "OCR 插件未配置",
                "未找到可用的 OCR 插件。需要统一视觉插件（tools/plugins/vision/）及其模型；运行 tools\\fetch-models.ps1 下载模型后，到设置页重新扫描。")
                .ShowDialog(this);
            return;
        }

        try
        {
            _vm.StatusText = "正在识别文字…";
            var text = await PluginManager.RunOcrAsync(plugin, path);
            await new TextResultDialog($"文字识别 — {Path.GetFileName(path)}",
                string.IsNullOrWhiteSpace(text) ? "（未识别到文字）" : text).ShowDialog(this);
            _vm.StatusText = $"识别完成：{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            await new MessageDialog($"OCR 识别失败：{Path.GetFileName(path)}", "识别失败", ex.Message).ShowDialog(this);
            _vm.StatusText = $"识别失败：{ex.Message}";
        }
    }

    private async void OnPanelImageSearchClick(object? sender, RoutedEventArgs e)
    {
        var path = _vm.FullPath;
        if (string.IsNullOrEmpty(path)) return;
        var engine = (ImageSearchEngine)_vm.ImageSearchEngineIndex;
        _vm.StatusText = $"正在上传到{(engine == ImageSearchEngine.Bing ? "Bing" : "Google Lens")}…";
        var msg = await ImageSearchService.SearchAsync(path, engine);
        _vm.StatusText = msg;
    }

    private async void OnContextArchive(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_vm.Settings.ArchiveFolder) || !Directory.Exists(_vm.Settings.ArchiveFolder))
        {
            var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择归档目录（之后固定用这个目录）",
                AllowMultiple = false,
            });
            var fo = folders.FirstOrDefault();
            if (fo == null) return;
            _vm.Settings.ArchiveFolder = fo.Path.LocalPath;
            SettingsService.Save(_vm.Settings);
        }
        try
        {
            _vm.ArchiveCurrent();
        }
        catch (Exception ex)
        {
            await new MessageDialog("归档失败", _vm.FileName, ex.Message).ShowDialog(this);
        }
    }

    // ---------- 信息面板：点击复制完整路径 ----------
    private async void OnCopyPathClick(object? sender, RoutedEventArgs e)
    {
        var path = _vm.FullPath;
        if (string.IsNullOrEmpty(path)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        await clipboard.SetTextAsync(path);
        _vm.StatusText = $"已复制路径：{path}";
    }

    // ---------- 缩放：输入框 / 预设下拉 ----------
    private void OnZoomBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (sender is TextBox box && _vm.TryCommitZoomInput(box.Text))
        {
            box.Text = _vm.ZoomPercentBoxText;
            e.Handled = true;
        }
    }

    private void OnZoomPresetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is double pct)
        {
            _vm.SetZoomPercentCommand.Execute(pct);
            ZoomPresetsButton.Flyout?.Hide();
        }
    }

    // ---------- 自定义标题栏：拖拽 / 窗口控制 ----------
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
        => Services.TitleBarHelper.OnPointerPressed(this, sender, e);

    /// <summary>双击标题栏最大化 / 还原，补齐自绘标题栏的 Win11 基线行为。</summary>
    private void OnTitleBarDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.FullScreen) return;   // 全屏下交给 F / Esc
        OnMaxRestore(sender, e);
    }

    private void OnMinimize(object? sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void OnMaxRestore(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        MaxIcon.Data = WindowState == WindowState.Maximized ? GeoRestore : GeoMaximize;
    }

    private void OnCloseWindow(object? sender, RoutedEventArgs e) => Close();

    /// <summary>关闭侧边栏（可由底部栏「侧边面板」开关重新唤出）。</summary>
    private void OnClosePanel(object? sender, RoutedEventArgs e) => _vm.PanelVisible = false;

    // ---------- 关闭前保存提示（旋转 / 翻转未保存时）----------
    private bool _allowClose;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;                                  // 已确认关闭（取消提示后二次触发）
        if (_vm == null || !_vm.HasUnsavedViewChanges) return;     // 无未保存改动：直接关闭

        e.Cancel = true;                                          // 先挡下，等用户决定
        var choice = await new ClosePromptDialog().ShowDialog<CloseChoice?>(this);
        if (choice is null or CloseChoice.Cancel) return;          // 取消：留在程序内

        if (choice == CloseChoice.Discard)
        {
            _allowClose = true;
            Close();
            return;
        }

        // 保存：打开「另存为」；用户若取消导出（未真正写出），保持程序打开
        var saved = await new ExportDialog(_vm).ShowDialog<bool?>(this);
        if (saved != true) return;
        _allowClose = true;
        Close();
    }

    // ---------- 缩略图条选中：切换当前图片 ----------
    private async void OnThumbSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedIndex >= 0)
            await _vm.ShowImageAsync(lb.SelectedIndex);
    }

    // ---------- 导出（另存为）----------
    private async void OnExportClick(object? sender, RoutedEventArgs e) => await ExportAsync();

    /// <summary>唤出「另存为」对话框；尺寸 / 体积 / 格式 / 质量都在对话框里设置。</summary>
    private async Task ExportAsync()
    {
        if (_vm.CurrentDisplay == null) return;
        await new ExportDialog(_vm).ShowDialog(this);
    }

    // ---------- 本地相似图检索（DINOv2 插件）----------
    private EmbedSearchService? _embed;
    private CancellationTokenSource? _similarCts;

    private void OnFolderTabClick(object? sender, RoutedEventArgs e) => _vm.SelectFolderTab();

    private void OnSimilarTabClick(object? sender, RoutedEventArgs e) => _vm.SelectSimilarTab();

    private async void OnSimilarSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox lb && lb.SelectedItem is SimilarItem item)
            await _vm.OpenSimilarAsync(item);
    }

    /// <summary>相似图右键「与当前图比较」：当前图保持主图，右键的相似图作对比图进入对比。</summary>
    private async void OnSimilarCompareClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem mi || mi.CommandParameter is not SimilarItem item) return;
        if (!File.Exists(item.Path)) return;
        try
        {
            // 对比图只用于屏幕显示，与顶栏对比一致走缩略图级解码上限（2600）
            var bmp = await Task.Run(() => ImageLoader.LoadThumbnail(item.Path, 2600));
            _vm.EnterCompare(bmp, item.Name);
        }
        catch (Exception ex)
        {
            await new MessageDialog("无法打开对比图", item.Name, ex.Message).ShowDialog(this);
        }
    }

    private async void OnSimilarCurrentFolderClick(object? sender, RoutedEventArgs e)
        => await RunSimilarAsync(_vm.FolderPath);

    private async void OnContextSimilar(object? sender, RoutedEventArgs e)
        => await RunSimilarAsync(_vm.FolderPath);

    private async void OnSimilarPickFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await this.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择要检索的文件夹（含子文件夹）",
            AllowMultiple = false,
        });
        var fo = folders.FirstOrDefault();
        if (fo != null) await RunSimilarAsync(fo.Path.LocalPath);
    }

    /// <summary>
    /// 以当前图为查询图，在 folder（含子文件夹）内按相似度倒序取回结果。
    /// 索引缓存按目录存，第二次起是毫秒级；取消旧任务后再发起（连点按钮不会叠加）。
    /// </summary>
    private async Task RunSimilarAsync(string? folder)
    {
        if (_vm.SimilarBusy) return;
        if (_vm.CurrentDisplay == null || string.IsNullOrEmpty(_vm.FullPath))
        {
            _vm.FailSimilarSearch("先打开一张图片");
            return;
        }
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            _vm.FailSimilarSearch("当前图片不在可扫描的文件夹里，请用「指定目录以图搜图…」");
            return;
        }

        _embed ??= EmbedSearchService.Create();
        if (_embed == null)
        {
            _vm.FailSimilarSearch("相似图插件或模型未就绪");
            await new MessageDialog("本地以图搜图未就绪", "需要统一视觉插件 + DINOv2 模型",
                @"1) 构建插件：
   dotnet publish tools\VisionPlugin -c Release -r win-x64 --self-contained false -o publish
2) 下载模型：
   powershell -ExecutionPolicy Bypass -File tools\fetch-models.ps1").ShowDialog(this);
            return;
        }

        _similarCts?.Cancel();
        _similarCts?.Dispose();
        _similarCts = new CancellationTokenSource();
        var ct = _similarCts.Token;

        _vm.BeginSimilarSearch(_vm.FullPath);
        var progress = new Progress<EmbedProgress>(p => _vm.ReportSimilarProgress(p));
        try
        {
            var result = await _embed.SearchAsync(
                _vm.FullPath, folder, recursive: true, EmbedSearchService.MaxResults, progress, ct);
            if (ct.IsCancellationRequested) return;
            _vm.CompleteSimilarSearch(result, folder);
        }
        catch (OperationCanceledException)
        {
            _vm.FailSimilarSearch("已取消相似图检索");
        }
        catch (Exception ex)
        {
            _vm.FailSimilarSearch("相似图检索失败：" + ex.Message);
        }
    }

    // ---------- 调色盘：HEX 输入 ----------
    private void OnColorHexKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Return || sender is not TextBox box) return;
        CommitColorHex(box);
        e.Handled = true;
    }

    private void OnColorHexLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox box) CommitColorHex(box);
    }

    /// <summary>应用 HEX 文本并规范化显示（#RGB 自动补全；非法输入回滚到当前颜色）。</summary>
    private void CommitColorHex(TextBox box)
    {
        var ok = _vm.TryApplyColorHex(box.Text);
        box.Text = _vm.CurrentColorHex;
        if (!ok) _vm.StatusText = "颜色格式不正确，已还原为当前颜色";
    }

    private void OnBaseImageRowClick(object? sender, RoutedEventArgs e)
    {
        _vm.SelectBaseImage();
        _vm.SelectGesture = SelectGesture.Pan;   // 选中「原图」= 手型平移，避免与框选形态冲突
        ClearAnnotationSelection();
        _vm.StatusText = "拖动目标：原图（拖动 = 平移画布）";
    }

    // ---------- 选择工具形态：手型平移 / 框选 ----------
    private void OnSelectPanClick(object? sender, RoutedEventArgs e)
    {
        _vm.SelectGesture = SelectGesture.Pan;
        _vm.SelectBaseImage();
    }

    private void OnSelectMarqueeClick(object? sender, RoutedEventArgs e)
    {
        _vm.SelectGesture = SelectGesture.Marquee;
        _vm.BaseImageSelected = false;           // 框选作用于标注层，取消「原图」选中
    }

    // ---------- 图层选中：把当前图层指向选中的层，新标注落入该层 ----------
    private void OnLayerSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingLayerSelection) return;
        if (sender is ListBox lb && lb.SelectedItem is AnnotationLayer l)
            _vm.SelectLayer(l.Id);
    }

    // ---------- 历史记录：跳到某一步 ----------
    private void OnHistoryClick(object? sender, RoutedEventArgs e)
    {
        if (LayerIdOf(sender) is { } index) _vm.JumpToHistoryCommand.Execute(index);
    }

    // ---------- 图层行内按钮：显示 / 烙印 / 删除 ----------
    private static int? LayerIdOf(object? sender)
        => (sender as ICommandSource)?.CommandParameter as int?;

    private void OnLayerVisibleClick(object? sender, RoutedEventArgs e)
    {
        if (LayerIdOf(sender) is { } id) _vm.ToggleLayerVisibleCommand.Execute(id);
    }

    private void OnLayerBakeClick(object? sender, RoutedEventArgs e)
    {
        if (LayerIdOf(sender) is { } id) _vm.ToggleLayerBakeCommand.Execute(id);
    }

    private void OnLayerDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (LayerIdOf(sender) is { } id) _vm.DeleteLayerCommand.Execute(id);
    }

    // ---------- 视频播放：状态同步 / 控制条 / 看门狗 ----------
    /// <summary>视频模式下 200ms 同步一次进度（比 PositionChanged 事件更省心，且能避开跨线程回写）。</summary>
    private readonly DispatcherTimer _videoSyncTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    /// <summary>内嵌打开超时（毫秒）：超过仍未 Opened 就走系统播放器。</summary>
    private const int VideoOpenTimeoutMs = 12_000;
    /// <summary>打开看门狗。注意用的是线程池定时而非 DispatcherTimer——
    /// MF 的同步 Load 会堵住 UI 线程，DispatcherTimer 那时根本没有机会触发。</summary>
    private CancellationTokenSource? _videoWatchdogCts;
    private volatile bool _videoReady;
    /// <summary>挂上视频源的时间戳（Stopwatch tick），用于记录就绪耗时；0 表示尚未挂源。</summary>
    private long _videoAttachTicks;
    /// <summary>正在拖进度条：此时不让定时器回写位置，否则滑块会被拽回去。</summary>
    private bool _videoScrubbing;
    /// <summary>
    /// 用户意图是「播放中」。State 回落救援靠它决定要不要补一次 Play——
    /// 暂停/退出播放时置 false，避免用户明明按了暂停又被自动恢复。
    /// </summary>
    private bool _playbackWanted;

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // 常驻 ↔ 淡出切换时同步启停空闲计时器，避免常驻模式下无意义的定时唤醒。
        if (e.PropertyName == nameof(MainViewModel.RevealMode))
        {
            if (_vm.RevealMode == ToolbarRevealMode.Always)
            {
                _idleTimer.Stop();
                _vm.SetFaded(false);
            }
            else
            {
                _lastInput = DateTime.Now;
                _idleTimer.Start();
            }
            return;
        }

        if (e.PropertyName != nameof(MainViewModel.VideoMode)) return;
        if (_vm.VideoMode)
        {
            // 共通：进入视频做 150ms 淡入。GPU 合成路径下 VideoLayer 是 Avalonia surface，
            // Opacity 动画生效；CPU 原生子 HWND 不参与合成，淡入不生效但也不会崩。
            VideoLayer.Opacity = 0;
            Dispatcher.UIThread.Post(() => VideoLayer.Opacity = 1, DispatcherPriority.Loaded);
            _vm.RuntimeStatusText = "";
            _vm.HasRuntimeStatus = false;
            _videoSyncTimer.Start();
            _lastChromeTouchUtc = DateTime.UtcNow;
            _videoChromeTimer.Start();
        }
        else
        {
            _videoSyncTimer.Stop();
            _videoChromeTimer.Stop();
            _vm.VideoChromePeek = false;
            _vm.VideoReady = false;
            _videoReady = false;
            _seekRecoverToken++;   // 作废还在等待的 seek 收尾
            _vm.VideoSpeedToastVisible = false;
            _speedToastTimer?.Stop();
            // Flyout 是独立 Popup，父控件 IsVisible=false 不会自动关；残留的「用系统播放器打开」
            // 会浮在已切回的看图界面上，下一次点击就可能误触并弹出系统播放器。退出时统一关掉。
            VideoSpeedButton.Flyout?.Hide();
            // 退出视频（Esc）时把窗口从全屏还原，别把人锁在全屏里。
            if (WindowState == WindowState.FullScreen) WindowState = _preFullscreenState;
            CancelVideoWatchdog();
            // 必须显式停引擎：库对 Source=null 是直接 return（MediaPlayer.OpenSourceAsync
            // 开头 string.IsNullOrWhiteSpace(source) 就返回），既不停止也不释放，
            // 于是画面层隐藏了、声音还在放。StopAsync 会走 backend.StopAsync → gpu.Stop()
            // 里的 _native.Pause() + Seek(0)，音频输出才会真正断掉。
            _ = StopVideoEngineAsync();
        }
    }

    // ---------- 视频模式的控制条自动收起 ----------
    // 视频画面是原生子 HWND，鼠标在它上面移动时 Avalonia 收不到 PointerMoved，
    // 所以 hover 判定只能用系统全局光标位置轮询（160ms，开销可忽略）。
    private readonly DispatcherTimer _videoChromeTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private DateTime _lastChromeTouchUtc;

    private void TickVideoChromeHover()
    {
        if (!_vm.VideoMode) { _videoChromeTimer.Stop(); return; }
        if (!GetCursorPos(out var pt)) return;

        // 用 Win32 拿窗口在屏幕上的物理矩形：Avalonia 的 PointToScreen 在 AOT 下有版本差异，
        // 这里只需要一个左上角 + 尺寸，GetWindowRect 最稳。
        if (!GetWindowRect(GetHwnd(), out var wr)) return;

        var w = wr.Right - wr.Left;
        var h = wr.Bottom - wr.Top;
        if (w <= 0 || h <= 0) return;

        var x = pt.X - wr.Left;
        var y = pt.Y - wr.Top;
        var inside = x >= 0 && x < w && y >= 0 && y < h;

        // 判定「鼠标动没动」：光标位置变化即视为活动。
        // 视频画面是原生子窗口，鼠标在其上移动时 Avalonia 收不到 PointerMoved，
        // 所以只能轮询全局光标位置来判断——这也顺便让「移动即升起」在全窗口范围内生效。
        var moved = pt.X != _lastCursorX || pt.Y != _lastCursorY;
        _lastCursorX = pt.X;
        _lastCursorY = pt.Y;

        if (!inside)
        {
            // 指针离开窗口：不再算活动，静置超时后收起。
            _lastOverChrome = false;
            if (_vm.VideoChromePeek && (DateTime.UtcNow - _lastChromeTouchUtc).TotalMilliseconds > ChromeIdleMs)
                _vm.VideoChromePeek = false;
            return;
        }

        // 悬在控制条上：一直显示，不管鼠标多久没动。
        // 控制条是 Avalonia 控件（不是原生子窗口），但它可能盖在视频层上，
        // 与其依赖 PointerEntered/Exited，不如用同一份光标坐标判几何，逻辑只有一处。
        if (IsCursorOverBottomChrome(pt))
        {
            _lastChromeTouchUtc = DateTime.UtcNow;
            if (!_vm.VideoChromePeek) _vm.VideoChromePeek = true;
            _lastOverChrome = true;
            return;
        }

        if (_lastOverChrome)
        {
            // 刚离开控制条：1.5s 倒计时从**离开那一刻**算起，不是从最后一次移动算起。
            _lastChromeTouchUtc = DateTime.UtcNow;
            _lastOverChrome = false;
        }

        if (moved)
        {
            // 只要在界面内动一下，控制条就升起（不要求靠近边缘）。
            _lastChromeTouchUtc = DateTime.UtcNow;
            if (!_vm.VideoChromePeek) _vm.VideoChromePeek = true;
        }
        else if (_vm.VideoChromePeek && (DateTime.UtcNow - _lastChromeTouchUtc).TotalMilliseconds > ChromeIdleMs)
        {
            // 静止超过设定时长才收起。
            _vm.VideoChromePeek = false;
        }
    }

    /// <summary>光标是否落在底部播放控制条上（用物理像素比较，和 GetCursorPos 同一坐标系）。</summary>
    private bool IsCursorOverBottomChrome(NativePoint cursor)
    {
        if (!BottomChrome.IsVisible || BottomChrome.Bounds.Width <= 0 || BottomChrome.Bounds.Height <= 0)
            return false;

        var scale = (TopLevel.GetTopLevel(this) as Window)?.RenderScaling ?? 1.0;

        // PointToScreen 出来是物理像素，Bounds 是 DIP，尺寸要乘缩放比才能对齐。
        var origin = BottomChrome.PointToScreen(new Point(0, 0));
        var w = BottomChrome.Bounds.Width * scale;
        var h = BottomChrome.Bounds.Height * scale;
        return cursor.X >= origin.X && cursor.X < origin.X + w
            && cursor.Y >= origin.Y && cursor.Y < origin.Y + h;
    }

    /// <summary>控制条收起前的静止时长。</summary>
    private const int ChromeIdleMs = 1500;

    private int _lastCursorX = int.MinValue;
    private int _lastCursorY = int.MinValue;
    /// <summary>上一帧光标是否悬在控制条上，用来识别「刚离开」这个瞬间。</summary>
    private bool _lastOverChrome;

    private IntPtr GetHwnd() => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    /// <summary>
    /// 退出视频模式时把引擎真正停下来。
    /// 不能靠 <c>VideoSource = null</c>：库的 OpenSourceAsync 对空源是直接 return，
    /// 既不停播也不释放，结果就是「画面没了、声音还在放」。这里走 StopAsync，
    /// 后端会 Pause + Seek(0)，音频输出随之断开。
    /// </summary>
    private async Task StopVideoEngineAsync()
    {
        _playbackWanted = false;
        // 第一步：同步暂停引擎。StopAsync 是异步的，而调用方紧接着就会把 VideoSource 置空，
        // 中间那段窗口里画面已隐藏但音频仍在输出——这正是「退了还在响」的根因。
        // 直接调 COM 的 Pause 是同步的，时钟一停音频立刻断。
        var paused = Services.VideoRateController.PauseEngine(Player);
        App.WriteDiag("video-stop", paused ? "已同步暂停引擎" : "同步暂停不可用（引擎未就绪），改走 StopAsync");

        // 第二步：走库的 StopAsync 释放后端（Pause + Seek(0) + 释放原生资源）。
        try
        {
            await Player.StopAsync();
            App.WriteDiag("video-stop", "退出视频：已停止引擎");
        }
        catch (Exception ex)
        {
            // 引擎已进入错误态时 Stop 也可能抛，退出流程不该因此中断。
            App.WriteDiag("video-stop", "停止引擎失败：" + ex.Message);
        }
    }

    private void MarkVideoReady()
    {
        if (_videoReady) return;   // 幂等：Opened / Playing / Duration 兜底都会调到这里

        // 必须等引擎真的打开完（State 离开 Loading）才算就绪。
        // 库换源时不会清掉 Duration，于是 SyncVideoState 里那条「Duration > 0 就算就绪」的兜底
        // 会在**第二次**打开时立刻命中（Duration 还是上一个视频的），我们就会在引擎仍处于
        // Loading 时抢跑 Play。打开流程随后把状态打回 Ready，帧泵不再被唤起——画面没了、声音还在。
        if (Player.State == MediaState.Loading) return;

        // 记录从挂源到真正就绪的耗时——这是判断「慢」还是「挂」的唯一硬证据。
        if (_videoAttachTicks != 0)
        {
            var ms = (Stopwatch.GetTimestamp() - _videoAttachTicks) * 1000.0 / Stopwatch.Frequency;
            App.WriteDiag("video-ready", $"就绪耗时 {ms:F0}ms（挂源 → Opened/Playing）");
            _videoAttachTicks = 0;
        }

        _videoReady = true;
        _vm.VideoReady = true;   // 供暂停水印判定：没就绪时不要盖着加载画面显示 ⏸
        CancelVideoWatchdog();

        // AutoPlay 已关闭：必须在这里「先设速率、再 Play」。Media Engine 会在拓扑加载完成时
        // 用 defaultPlaybackRate 覆盖当前速率，所以设置时机只能在就绪之后、首次 Play 之前。
        _ = StartVideoPlaybackAsync();
    }

    /// <summary>
    /// 就绪后统一启动播放：先设速率，再 Play。
    /// 顺序不能反——Media Engine 在拓扑加载完成时用 defaultPlaybackRate 覆盖当前速率，
    /// 所以「default + current 同设」只有落在首次 Play 之前才不会被冲掉。
    /// </summary>
    private async Task StartVideoPlaybackAsync()
    {
        if (!_vm.VideoMode) return;

        var rate = _vm.VideoSpeed;
        if (Math.Abs(rate - 1.0) > 0.001) ApplyVideoSpeed("首帧前");
        // 探一次引擎指针并落盘：AOT + 裁剪下反射若拿不到私有字段，这里能立刻看出来，
        // 不必等用户按了 C 才发现「不支持变速」。
        var probe = Services.VideoRateController.GetRate(Player);
        App.WriteDiag("video-rate", probe is { } current
            ? $"引擎可达，当前 {current:0.0}× | {Services.VideoRateController.DescribeEngine(Player)}"
            : $"引擎不可达：{Services.VideoRateController.LastError}");

        try
        {
            _playbackWanted = true;
            await Player.PlayAsync();
            App.WriteDiag("video-play", $"已开始播放 playing={Player.IsPlaying} duration={Player.Duration.TotalSeconds:F2}s 速率={rate:0.0}×");
        }
        catch (Exception ex) { App.WriteDiag("video-play", "PlayAsync 失败：" + ex.Message); }

        // 出帧统计：区分「解码在跑但合成器没消费」（画面不动、声音照走）与「根本没解码」。
        // 两种故障用户看到的都是黑屏 + 声音，只有这组计数能分开。
        _ = LogVideoStatsLaterAsync("就绪后 1.5s", 1500);

#if DEBUG
        MaybeStartVideoSelfTest();
#endif
    }

    /// <summary>延迟记录一次出帧统计（含渲染路径：GPU 合成 / CPU 抓帧兜底）。</summary>
    private async Task LogVideoStatsLaterAsync(string when, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs);
            LogVideoStats(when);
        }
        catch { /* 诊断日志失败不影响播放 */ }
    }

    private void LogVideoStats(string when)
    {
        var engine = Services.VideoRateController.DescribeEngine(Player);
        var st = Player.PlaybackStatistics;
        if (st is null)
        {
            App.WriteDiag("video-stats", $"{when}: 无统计（后端不支持或已释放） | {engine}");
            return;
        }
        App.WriteDiag("video-stats",
            $"{when}: 路径={st.RenderingPath} 提交={st.SubmittedFrames} 合成={st.CompositedFrames} " +
            $"忙等={st.PresentationBusyCount} 传输={st.LastTransferMilliseconds:F1}ms " +
            $"兜底原因={st.FallbackReason ?? "-"} state={Player.State} playing={Player.IsPlaying} | {engine}");
    }

#if DEBUG
    // ---------- 仅在 Debug 构建里存在的自测钩子 ----------
    // 用途：复现「播放 → 退出 → 再拖入同一视频」这条路径。这条路径上的故障（黑屏有声）
    // 需要人手动点两下才能触发，自动化验证时用环境变量 YUEHUA_VIDEO_SELFTEST=1 走一遍。
    // Release 构建不编译这段代码。
    private bool _selfTestRunning;

    private void MaybeStartVideoSelfTest()
    {
        if (_selfTestRunning) return;
        if (Environment.GetEnvironmentVariable("YUEHUA_VIDEO_SELFTEST") != "1") return;

        _selfTestRunning = true;
        _ = RunVideoSelfTestAsync();
    }

    private async Task RunVideoSelfTestAsync()
    {
        var path = _vm.VideoPendingPath;
        if (string.IsNullOrEmpty(path)) { App.WriteDiag("selftest", "拿不到视频路径，跳过"); return; }

        App.WriteDiag("selftest", "① 首轮播放已开始，等 3s");
        await Task.Delay(3000);
        LogVideoStats("自测·首轮");

        App.WriteDiag("selftest", "② 退出视频");
        _vm.ExitVideoCommand.Execute(null);
        await Task.Delay(2000);
        App.WriteDiag("selftest", $"③ 退出后 VideoMode={_vm.VideoMode} FileName=\"{_vm.FileName}\" state={Player.State}");

        App.WriteDiag("selftest", "④ 重新打开同一视频（走拖放同款入口）");
        await OpenVideoSmartAsync(path);
        await Task.Delay(4000);
        LogVideoStats("自测·第二轮");
        App.WriteDiag("selftest", "⑤ 结束");
    }
#endif

    private void CancelVideoWatchdog()
    {
        try { _videoWatchdogCts?.Cancel(); } catch { /* 已释放 */ }
        _videoWatchdogCts?.Dispose();
        _videoWatchdogCts = null;
    }

    /// <summary>
    /// 视频打开的统一入口：体积/设置判定 → GPU 合成能力探测 → 内嵌或系统播放器。
    /// 顺序不能颠倒：必须先把播放层显示出来让控件挂进视觉树，才拿得到 compositor；
    /// 否则库会判定 GPU 不可用，转用 1ms CPU 抓帧（1080p 必卡）。
    /// </summary>
    private async Task OpenVideoSmartAsync(string path)
    {
        var route = _vm.DecideVideoRoute(path, out var full, out var size);
        if (route == MainViewModel.VideoRoute.System)
        {
            _vm.OpenVideoExternal(full);
            return;
        }

        _vm.EnterVideoPreparing(full);
        _videoReady = false;
        _vm.VideoReady = false;
        _videoAttachTicks = 0;

        // 等播放层进视觉树并完成一次合成，再探测 GPU。
        for (var i = 0; i < 2; i++)
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(40);

        // 探测期间用户可能已经按 Esc 退出。
        if (!_vm.VideoMode) return;

        var (gpuOk, why) = await ProbeGpuCompositingAsync();
        if (!gpuOk)
        {
            _vm.AbortVideo();
            _vm.OpenVideoExternal(full, $"当前渲染模式不支持 GPU 视频合成：{why}");
            return;
        }

        if (!_vm.AttachVideoSource(out var bridgeWhy))
        {
            // 连 ASCII 桥接都失败（跨卷且短名不可用）：老实交系统播放器，别给黑屏。
            _vm.AbortVideo();
            _vm.OpenVideoExternal(full, bridgeWhy);
            return;
        }
        _videoAttachTicks = Stopwatch.GetTimestamp();
        App.WriteDiag("video-attach", "已挂源，等待 Opened/Playing");
        StartVideoWatchdog(full);
    }

    /// <summary>
    /// 探测 Avalonia 当前是否能做 D3D11 共享纹理合成。
    /// 判定条件与库内 GpuVideoSession 构造函数完全一致：
    /// 拿不到 compositor、不支持 D3D11 全局共享句柄、或缺 keyed-mutex，都只能走 CPU 抓帧。
    /// </summary>
    private async Task<(bool Ok, string Reason)> ProbeGpuCompositingAsync()
    {
        // 视觉树可能还没建好：visual 为 null 时重试，最多约 0.5 秒。
        // 注意只对「还拿不到 visual」重试——判定为软件渲染 / 不支持共享纹理时立即返回，
        // 那种情况再等也不会变。
        for (var attempt = 1; attempt <= 8; attempt++)
        {
            var visual = ElementComposition.GetElementVisual(Player);
            if (visual is null)
            {
                await Task.Delay(60);
                continue;
            }

            try
            {
                var interop = await visual.Compositor.TryGetCompositionGpuInterop();
                if (interop is null) return Fail("Avalonia 未使用 GPU 合成（可能是软件渲染）");
                if (interop.IsLost) return Fail("GPU 设备已丢失");

                var handle = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle;
                if (!interop.SupportedImageHandleTypes.Contains(handle))
                    return Fail($"GPU 后端不支持 D3D11 共享纹理导入（支持：{string.Join(",", interop.SupportedImageHandleTypes)}）");

                var caps = interop.GetSynchronizationCapabilities(handle);
                if (!caps.HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.KeyedMutex))
                    return Fail($"GPU 后端不支持 keyed-mutex 同步（能力：{caps}）");

                App.WriteDiag("gpu-probe", "OK — 内嵌播放可用");
                return (true, "");
            }
            catch (Exception ex)
            {
                return Fail("探测异常：" + ex.Message);
            }
        }

        return Fail("播放控件 0.5 秒内未挂进视觉树");

        (bool, string) Fail(string reason)
        {
            App.WriteDiag("gpu-probe", "FAIL — " + reason);
            return (false, reason);
        }
    }

    /// <summary>
    /// 内嵌播放看门狗：MFPlay 的创建与 Load 被库强制放在 UI 线程，异常容器 / 超大文件可能长期不返回。
    /// 用线程池定时：即便 UI 线程正被堵住，定时器照样会到点；降级动作通过 Post 排队，
    /// 一旦 UI 线程恢复就立刻执行——不会像 DispatcherTimer 那样彻底哑掉。
    /// </summary>
    private void StartVideoWatchdog(string full)
    {
        CancelVideoWatchdog();
        var cts = new CancellationTokenSource();
        _videoWatchdogCts = cts;

        // 大文件 MF 读索引本来就慢，别把正常加载误判成卡死。
        // 这里改成两级：软阈值只提示（不降级），硬阈值才真降级。
        // 之前的单级 12s/24s 一刀切，会把「840MB 长录屏建索引慢」误判成「死」，
        // 用户明明设了优先内嵌却被赶去系统播放器——慢 ≠ 挂。
        var big = false;
        try { big = new FileInfo(full).Length > 100L * 1024 * 1024; } catch { /* 读不到大小按小文件处理 */ }

        var softMs = big ? VideoOpenTimeoutMs * 2 : VideoOpenTimeoutMs;   // 24s / 12s
        var hardMs = big ? 180_000 : 60_000;                              // 3min / 1min

        App.WriteDiag("video-watchdog", $"start big={big} soft={softMs}ms hard={hardMs}ms");

        _ = Task.Run(async () =>
        {
            try
            {
                // ---- 第一级：软阈值，只更新状态栏，继续等 ----
                await Task.Delay(softMs, cts.Token);
                if (_videoReady) return;

                Dispatcher.UIThread.Post(() =>
                {
                    if (_videoReady || !_vm.VideoMode) return;
                    _vm.StatusText = $"正在解析视频索引…（已 {softMs / 1000}s，大文件较慢；可点「外链」图标转系统播放器）";
                });
                App.WriteDiag("video-watchdog", $"soft timeout {softMs}ms — 继续等待，未降级");

                // ---- 第二级：硬阈值，才判定失败并降级 ----
                var remain = hardMs - softMs;
                if (remain > 0) await Task.Delay(remain, cts.Token);
                if (_videoReady) return;

                Dispatcher.UIThread.Post(() =>
                {
                    if (_videoReady || !_vm.VideoMode) return;
                    App.WriteDiag("video-watchdog", $"hard timeout {hardMs}ms — 降级系统播放器");
                    _vm.AbortVideo();
                    _vm.OpenVideoExternal(full, $"内嵌播放 {hardMs / 1000} 秒仍未就绪");
                });
            }
            catch (OperationCanceledException) { /* 正常就绪或已退出 */ }
        });
    }

    private void SyncVideoState()
    {
        if (!_vm.VideoMode) return;

        // 就绪兜底：个别容器 / 编码下库不抛 Opened，但 Duration 有值就说明索引已建好。
        // 少了这条兜底，视频明明已经能播，看门狗到点照样把它踢去系统播放器。
        if (!_videoReady && Player.Duration > TimeSpan.Zero) MarkVideoReady();

        if (!_videoScrubbing)
            _vm.VideoPositionSeconds = Player.Position.TotalSeconds;

        var duration = Player.Duration.TotalSeconds;
        if (Math.Abs(_vm.VideoDurationSeconds - duration) > 0.01)
            _vm.VideoDurationSeconds = duration;

        _vm.VideoBuffering = Player.IsBuffering;
        _vm.VideoIsPlaying = Player.IsPlaying;

        // 后端降级诊断：GPU 合成失败会回退成 1ms CPU 抓帧（性能灾难），这里把原因显示出来。
        var status = Player.RuntimeStatus;
        if (!string.IsNullOrEmpty(status) && status != _vm.RuntimeStatusText)
        {
            _vm.RuntimeStatusText = status;
            _vm.HasRuntimeStatus = true;
        }
    }

    private async Task ToggleVideoPlayAsync()
    {
        try
        {
            if (Player.IsPlaying)
            {
                _playbackWanted = false;
                await Player.PauseAsync();
                return;
            }
            if (!_videoReady) return;   // 还在加载，别抢跑
            // 恢复播放前把速率重新钉一遍：Play() 会重新套用 defaultPlaybackRate，
            // 而调速只动了 current，不重设就会悄悄退回 1.0×。
            ApplyVideoSpeed(reason: "恢复播放");
            _playbackWanted = true;
            await Player.PlayAsync();
        }
        catch (Exception ex) { _vm.ReportVideoError(ex.Message); }
    }

    /// <summary>把 VM 上的速率写进引擎（default + current），供每次 Play 之前调用。</summary>
    private void ApplyVideoSpeed(string reason)
    {
        var rate = _vm.VideoSpeed;
        if (Services.VideoRateController.SetRatePersistent(Player, rate)) return;
        App.WriteDiag("video-rate", $"{reason}：{rate:0.0}× 应用失败 {Services.VideoRateController.LastError}");
    }

    private async void OnVideoPlayPause(object? sender, RoutedEventArgs e) => await ToggleVideoPlayAsync();

    private void OnVideoBackward(object? sender, RoutedEventArgs e)
        => SeekVideoTo(Player.Position - TimeSpan.FromSeconds(10));

    private void OnVideoForward(object? sender, RoutedEventArgs e)
        => SeekVideoTo(Player.Position + TimeSpan.FromSeconds(10));

    private void OnVideoMute(object? sender, RoutedEventArgs e) => _vm.VideoMuted = !_vm.VideoMuted;

    // ---------- 右键菜单 ----------

    private void OnVideoMenuPlayPause(object? sender, RoutedEventArgs e) => _ = ToggleVideoPlayAsync();

    /// <summary>
    /// 视频全屏用「窗口全屏」而不是库的 native 全屏。
    /// 库的 ToggleFullscreen 只把原生视频窗口铺满，Avalonia 那边的播放条还留在原位，
    /// 于是出现「全屏了但底下还压着一条工具栏」。窗口全屏后，顶栏 / 底栏由 hover 折叠，
    /// 视频自然独占整屏。
    /// </summary>
    private WindowState _preFullscreenState = WindowState.Normal;

    private void OnVideoFullscreen(object? sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _preFullscreenState;
        }
        else
        {
            _preFullscreenState = WindowState;
            WindowState = WindowState.FullScreen;
        }
        _lastChromeTouchUtc = DateTime.UtcNow;
    }

    /// <summary>单击画面的去抖定时器：双击时用来取消待执行的单击动作。</summary>
    private DispatcherTimer? _videoClickTimer;

    /// <summary>
    /// 单击画面 = 播放/暂停。
    /// 用 260ms 去抖：双击时第一次按下会先挂起动作，第二次按下（ClickCount=2）
    /// 立刻取消它，避免"双击全屏却先暂停了一下"。
    /// </summary>
    private void OnVideoSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (e.ClickCount >= 2)
        {
            _videoClickTimer?.Stop();
            return;
        }

        _videoClickTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        _videoClickTimer = timer;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            await ToggleVideoPlayAsync();
        };
        timer.Start();
    }

    /// <summary>双击画面 = 全屏 / 退出全屏（窗口全屏，与工具条按钮一致，否则底栏会留在画面上）。</summary>
    private void OnVideoSurfaceDoubleTapped(object? sender, TappedEventArgs e)
    {
        OnVideoFullscreen(null, new RoutedEventArgs());
        e.Handled = true;
    }

    private void OnVideoScrubStart(object? sender, PointerPressedEventArgs e)
    {
        if (!_vm.VideoMode || Player.Duration <= TimeSpan.Zero) return;
        _videoScrubbing = true;
    }

    private void OnVideoScrubRelease(object? sender, PointerReleasedEventArgs e) => CommitVideoScrub();

    private void OnVideoScrubCaptureLost(object? sender, PointerCaptureLostEventArgs e) => CommitVideoScrub();

    /// <summary>松手（或指针捕获丢失）时按滑块当前值真正跳转。</summary>
    private void CommitVideoScrub()
    {
        if (!_videoScrubbing) return;
        _videoScrubbing = false;

        var seconds = VideoProgress.Value;
        if (!double.IsFinite(seconds) || seconds < 0) return;
        SeekVideoTo(TimeSpan.FromSeconds(seconds));
    }

    /// <summary>
    /// 统一的跳转入口：所有 seek（进度条 / 快进快退 / 快捷键）都走这里。
    /// <para>
    /// 为什么要额外收尾：库的 <c>Seek</c> 会把 <c>IsBuffering</c> 置 true，只有等到「seek 之后渲染的一帧」
    /// 且距请求时间 ≥140ms 才复位。暂停状态下 MF 只出这一帧，若它来得比 140ms 早，复位逻辑就再也不触发，
    /// 于是「正在缓冲」的遮罩永久挂住（用户看到的就是快进 10s 后一直缓冲）。
    /// 库内 <c>PauseAsync</c> 会调用 <c>CancelSeekBuffering</c>，正好能把这个标志清掉且不动播放位置。
    /// </para>
    /// </summary>
    private void SeekVideoTo(TimeSpan target)
    {
        if (!_vm.VideoMode) return;

        var duration = Player.Duration;
        if (duration > TimeSpan.Zero)
        {
            if (target < TimeSpan.Zero) target = TimeSpan.Zero;
            if (target > duration) target = duration;
        }

        Player.Seek(target);

        // 立刻把界面位置反映到目标点，否则松手后要等下一帧才有反馈。
        _vm.VideoPositionSeconds = target.TotalSeconds;

        // 防抖：连续拖动会产生多次 seek，只让最后一次做收尾。
        var token = ++_seekRecoverToken;
        _ = RecoverSeekBufferingAsync(token);
    }

    private int _seekRecoverToken;

    /// <summary>
    /// seek 收尾：等库自己的 2.5s 判定窗口过去，若仍在缓冲就强制复位。
    /// 暂停 seek 是必踩的坑；播放中 seek 若因长 GOP 卡住，这条也能救回来。
    /// </summary>
    private async Task RecoverSeekBufferingAsync(int token)
    {
        try
        {
            // 第一档：暂停态 600ms 就够判定——MF 只会出一帧，库的 140ms 复位条件大概率错过。
            await Task.Delay(600);
            if (token != _seekRecoverToken || !_vm.VideoMode) return;
            if (!Player.IsPlaying && Player.IsBuffering)
            {
                await Player.PauseAsync();
                App.WriteDiag("video-seek", "暂停态 seek：缓冲标志未清除，已用 PauseAsync 复位");
                return;
            }

            // 第二档：播放态给库完整的 2.5s 判定窗口，仍未清除才算真卡住。
            await Task.Delay(2000);
            if (token != _seekRecoverToken || !_vm.VideoMode) return;
            if (!Player.IsBuffering) return;

            var playing = Player.IsPlaying;
            await Player.PauseAsync();
            if (playing)
            {
                await Task.Delay(60);
                await Player.PlayAsync();
            }
            App.WriteDiag("video-seek", $"seek 后缓冲标志超过 2.5s 未清除，已强制暂停{(playing ? "/恢复" : "")}");
        }
        catch (Exception ex)
        {
            App.WriteDiag("video-seek", "收尾失败：" + ex.Message);
        }
    }

    /// <summary>视频模式快捷键：空格播放/暂停、←→ 快退快进 10s、C/X 加减速、F 全屏、M 静音。</summary>
    private void OnVideoKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_vm.VideoMode) return;
        if (e.Source is TextBox) return; // 百分比输入框里照常打字

        // 单键快捷键必须让位给系统 / 编辑快捷键：Ctrl+C 复制、Ctrl+X 剪切、
        // Alt+← 后退等带修饰键的组合不能被吞掉，否则用户想复制却变了速。
        if (e.KeyModifiers != KeyModifiers.None) return;

        switch (e.Key)
        {
            // 全屏时 Esc 的第一层语义是「退出全屏」，不是「退出播放」。
            // 消费掉这次按键，让 Window.KeyBindings 的 EscapeCommand 收不到；
            // 再按一次 Esc 才会回到看图模式。
            case Key.Escape:
                if (WindowState == WindowState.FullScreen)
                {
                    WindowState = _preFullscreenState;
                    e.Handled = true;
                }
                break;
            case Key.Space: _ = ToggleVideoPlayAsync(); e.Handled = true; break;
            case Key.Left: SeekVideoTo(Player.Position - TimeSpan.FromSeconds(10)); e.Handled = true; break;
            case Key.Right: SeekVideoTo(Player.Position + TimeSpan.FromSeconds(10)); e.Handled = true; break;
            case Key.C: ChangeVideoSpeed(+1); e.Handled = true; break;
            case Key.X: ChangeVideoSpeed(-1); e.Handled = true; break;
            case Key.F: OnVideoFullscreen(null, new RoutedEventArgs()); e.Handled = true; break;
            case Key.M: _vm.VideoMuted = !_vm.VideoMuted; e.Handled = true; break;
        }
    }

    // ---------- 变速（C 加速 / X 减速，步进 0.2×） ----------

    /// <summary>速率步进。</summary>
    private const double VideoSpeedStep = 0.2;
    /// <summary>下限：低于 0.4× Media Engine 基本不支持。</summary>
    private const double VideoSpeedMin = 0.4;
    /// <summary>上限：再快抽帧会很厉害，4× 是录屏找重点的实用上限。</summary>
    private const double VideoSpeedMax = 4.0;

    private DispatcherTimer? _speedToastTimer;

    /// <summary>加减速。direction = +1 加速 / -1 减速；absolute 为 true 时恢复 1.0×。</summary>
    private void ChangeVideoSpeed(int direction, bool absolute = false)
    {
        var current = _vm.VideoSpeed;
        var target = absolute
            ? 1.0
            : Math.Clamp(Math.Round(current + direction * VideoSpeedStep, 1), VideoSpeedMin, VideoSpeedMax);

        if (Math.Abs(target - current) < 0.001)
        {
            ShowSpeedToast(target >= VideoSpeedMax ? "已是最快" : "已是最慢");
            return;
        }

        // 播放中途直接改速率即时生效（已实测：2.0× → 1.0× 时钟斜率同步变化），
        // 不需要暂停/播放一来回，所以不会闪屏。
        if (!Services.VideoRateController.SetRate(Player, target))
        {
            App.WriteDiag("video-rate", $"{target:0.0}× 设置失败：{Services.VideoRateController.LastError}");
            ShowSpeedToast("当前后端不支持变速");
            _vm.VideoSpeed = 1.0;
            return;
        }

        _vm.VideoSpeed = target;
        App.WriteDiag("video-rate", $"已切到 {target:0.0}×");
        ShowSpeedToast(_vm.VideoSpeedText);
    }

    /// <summary>画面顶部浮出速率提示，1.1 秒后自动消失。</summary>
    private void ShowSpeedToast(string text)
    {
        _vm.VideoSpeedToastText = text;
        _vm.VideoSpeedToastVisible = true;

        _speedToastTimer?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _speedToastTimer = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _vm.VideoSpeedToastVisible = false;
        };
        timer.Start();
    }

    private void OnVideoMenuSpeedUp(object? sender, RoutedEventArgs e) => ChangeVideoSpeed(+1);
    private void OnVideoMenuSpeedDown(object? sender, RoutedEventArgs e) => ChangeVideoSpeed(-1);
    private void OnVideoMenuSpeedReset(object? sender, RoutedEventArgs e) => ChangeVideoSpeed(0, absolute: true);

    // B2：底栏倍速按钮 —— 左键加速一档；预设走 Flyout 的绝对速率。
    private void OnVideoSpeedButton(object? sender, RoutedEventArgs e) => ChangeVideoSpeed(+1);
    private void OnSpeedPresetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        var raw = b.Tag?.ToString();
        if (string.IsNullOrEmpty(raw) || !double.TryParse(raw, out var target)) return;
        SetAbsoluteVideoSpeed(target);
    }

    /// <summary>直接设到指定倍率（供预设按钮用），复用与 C/X 相同的引擎设置路径。</summary>
    private void SetAbsoluteVideoSpeed(double target)
    {
        target = Math.Clamp(Math.Round(target, 1), VideoSpeedMin, VideoSpeedMax);
        var current = _vm.VideoSpeed;
        if (Math.Abs(target - current) < 0.001) { ShowSpeedToast(_vm.VideoSpeedText); return; }

        if (!Services.VideoRateController.SetRate(Player, target))
        {
            App.WriteDiag("video-rate", $"预设 {target:0.0}× 设置失败：{Services.VideoRateController.LastError}");
            ShowSpeedToast("当前后端不支持变速");
            _vm.VideoSpeed = 1.0;
            return;
        }
        _vm.VideoSpeed = target;
        App.WriteDiag("video-rate", $"预设切到 {target:0.0}×");
        ShowSpeedToast(_vm.VideoSpeedText);
    }

    // ---------- 视频播放错误兜底：不让底层解码异常冒泡成崩溃 ----------
    private void OnVideoError(object? sender, MediaErrorEventArgs e)
    {
        // 这条日志以前缺失：MF 立刻拒绝某个文件时，界面上只看到"跳系统播放器"，
        // 完全不知道为什么。Message + HRESULT 是判断「容器不行」还是「解码器缺失」的唯一依据。
        var ex = e.Exception;
        App.WriteDiag("video-error",
            $"msg={e.Message} | ex={ex?.GetType().Name}: {ex?.Message} | hr=0x{ex?.HResult:X8} | src={_vm.VideoSource}");

        // 事件可能来自后台线程，切回 UI 线程更新状态并退出视频模式。
        Dispatcher.UIThread.Post(() =>
        {
            if (!_vm.VideoMode) return;
            var msg = e.Exception?.Message ?? e.Message;
            var source = _vm.VideoSource;
            string? path = null;
            try { if (!string.IsNullOrEmpty(source)) path = new Uri(source).LocalPath; } catch { }

            _vm.AbortVideo();

            // 解码失败不等于看不了：先把文件交系统播放器，用户至少能看到画面。
            if (path != null && File.Exists(path) && _vm.OpenVideoExternal(path, $"内嵌播放失败：{msg}"))
                return;

            _vm.ReportVideoError(msg);
        });
    }

    // ---------- 手动转系统播放器：不用等看门狗超时 ----------
    private void OnVideoOpenExternal(object? sender, RoutedEventArgs e)
    {
        // 退出视频后 Flyout 可能残留。此时若误触这里的菜单项，
        // 就会在回到看图模式后弹出系统播放器继续播同一个视频——这正是 12-06 复现的问题。
        // 任何「交系统播放器」的入口都必须要求当前确实还在视频模式。
        if (!_vm.VideoMode)
        {
            App.WriteDiag("video-external", "忽略手动降级：已退出视频模式");
            return;
        }

        App.WriteDiag("video-external", "手动：用系统播放器打开");
        // 优先用用户原始路径：VideoSource 可能在临时 vlink 链接上（中文路径桥接产物），
        // 拿它开系统播放器会显示 v-xxxx.mp4 这种临时名，而且链接随后就会被清掉。
        string? path = _vm.VideoPendingPath;
        if (string.IsNullOrEmpty(path))
        {
            var source = _vm.VideoSource;
            try { if (!string.IsNullOrEmpty(source)) path = new Uri(source).LocalPath; } catch { }
        }
        if (path == null || !File.Exists(path)) { _vm.ReportVideoError("找不到视频文件路径"); return; }

        _vm.OpenVideoExternal(path, "已手动切换到系统播放器");
    }

    // ---------- 拖拽打开 ----------
    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var items = e.DataTransfer.TryGetFiles();
        if (items == null) return;

        // 文件夹优先于文件；多张图片一起拖入也走同一条路
        var paths = items.Select(x => x.Path.LocalPath).ToList();
        if (paths.Count == 1 && MainViewModel.IsVideoPath(paths[0]))
        {
            await OpenVideoSmartAsync(paths[0]);
            return;
        }
        if (paths.Count > 0)
        {
            _vm.OpenPaths(paths);
        }
    }

    /// <summary>
    /// 从外部打开一组路径：桌面快捷方式被拖放 / 再次双击 / 命令行参数（第二实例转发）都走这里。
    /// 若窗口最小化或不在前台，先还原激活，让用户立刻看到刚打开的图片。
    /// </summary>
    public void OpenPathsFromOutside(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return;

        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();

        // 单个视频（双击关联 / 命令行 / 第二实例转发）也要走视频流程，不能当图片加载。
        if (list.Count == 1 && MainViewModel.IsVideoPath(list[0]))
            _ = OpenVideoSmartAsync(list[0]);
        else
            _vm.OpenPaths(list);
    }

    // ---------- 画布指针交互：创建标注 / 平移画布 / 移动元素 ----------
    private Point ToDoc(Point screen)
    {
        try { return ImageView.GetDisplayMatrix().Invert().Transform(screen); }
        catch { return screen; }
    }

    /// <summary>起手平移：只记起点，等越过阈值才真正改偏移（单击绝不挪图）。</summary>
    private void BeginPan(Point screen)
    {
        _drag = DragMode.Pan;
        _panStarted = false;
        _screenStart = screen;
        _offsetStart = new Point(_vm.OffsetX, _vm.OffsetY);
    }

    /// <summary>开始拖动一组标注（单个元素 = 1 个；整层 = 该层全部）。</summary>
    private void BeginAnnotationDrag(IReadOnlyList<Annotation> items, Point doc, bool isLayer)
    {
        _dragItems = items.ToList();
        _dragStartDoc = doc;
        _dragAppliedDx = 0;
        _dragAppliedDy = 0;
        _dragIsLayer = isLayer;
        _dragCommitId = _dragItems[0].Id;
        _drag = DragMode.MoveAnno;
    }

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm.CurrentDisplay == null) return;
        var screen = e.GetPosition(ImageView);
        var props = e.GetCurrentPoint(ImageView).Properties;

        // ★ 只有左键 / 中键按下才进入拖拽状态。以前没做这层判断：右键弹菜单、
        //   或按钮已经松开却漏了 Released 时，拖动状态会残留，鼠标一动图就跟着漂。
        if (props.IsRightButtonPressed || (!props.IsLeftButtonPressed && !props.IsMiddleButtonPressed))
            return;

        // 裁剪模式：命中手柄 / 框内拖动 / 框外重新拉框；优先于标注与对比
        if (_vm.CropActive)
        {
            if (!props.IsLeftButtonPressed) return;
            var ch = ImageView.HitTestCrop(screen);
            if (ch != CropHandle.None)
            {
                _cropHandle = ch;
                _cropStartRect = _vm.CropRect;
                _cropStartDoc = ToDoc(screen);
                _drag = DragMode.Crop;
                e.Pointer.Capture(ImageView);
                e.Handled = true;
            }
            return;   // 裁剪模式下画布不接受其它操作
        }

        // 对比模式：优先命中分割线手柄（中点平移 / 两端旋转）
        if (_vm.CompareActive && props.IsLeftButtonPressed)
        {
            _compareHandle = ImageView.HitTestCompareHandle(screen);
            if (_compareHandle != CompareHandle.None)
            {
                _drag = DragMode.CompareLine;
                e.Pointer.Capture(ImageView);
                e.Handled = true;
                return;
            }
        }

        var doc = ToDoc(screen);

        // 中键：任何模式下都是平移画布（看图软件的通用手势，也是最不容易误触的一个）
        if (props.IsMiddleButtonPressed)
        {
            BeginPan(screen);
            e.Pointer.Capture(ImageView);
            e.Handled = true;
            return;
        }

        // 文字工具：点一下就地弹出输入框，回车 / 确定才生成标注
        if (_vm.CurrentTool == ToolType.Text)
        {
            OpenTextEditor(screen, doc, null);
            e.Handled = true;
            return;
        }

        if (_vm.CurrentTool == ToolType.Select)
        {
            // 手型形态 / 不在标注模式（纯看图）→ 拖动平移画布；框选形态优先拉框 / 拖标注
            if (_vm.SelectGesture == SelectGesture.Pan || !_vm.AnnotateMode)
            {
                BeginPan(screen);
                ClearAnnotationSelection();
            }
            else
            {
                // 框选形态：先找指针下的标注。命中已在框选集合内 → 整组拖动；否则只拖这一个。
                var hit = ImageView.HitTestAnnotation(screen);
                if (hit != null)
                {
                    var layer = _vm.Layers.FirstOrDefault(l => l.Items.Contains(hit));
                    if (layer != null && layer.Id != _vm.CurrentLayerId) _vm.SelectLayer(layer.Id);

                    var group = ImageView.SelectedAnnotations;
                    IReadOnlyList<Annotation> items = group != null && group.Contains(hit)
                        ? group
                        : new[] { hit };
                    if (!ReferenceEquals(items, group)) ImageView.SelectedAnnotations = null;

                    _vm.SelectedTextId = items.Count == 1 && hit is TextAnnotation t ? t.Id : null;
                    ImageView.SelectedAnnotation = hit;
                    BeginAnnotationDrag(items, doc, isLayer: false);
                }
                else
                {
                    // 空白处 → 拉橡皮筋框选（点一下即松开 = 清空选择）
                    ClearAnnotationSelection();
                    _marqueeStart = screen;
                    ImageView.MarqueeRect = new Rect(screen.X, screen.Y, 0, 0);
                    _drag = DragMode.Marquee;
                }
            }
        }
        else if (_vm.CurrentTool == ToolType.Pen)
        {
            _penAnno = _vm.NewFreehand(doc);
            _vm.InProgress = _penAnno;
            _drag = DragMode.Draw;
        }
        else
        {
            _dragStartDoc = doc;
            _vm.InProgress = _vm.NewShapeForTool(_vm.CurrentTool, doc, doc);
            _drag = DragMode.Draw;
        }

        e.Pointer.Capture(ImageView);
        e.Handled = true;
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        var screen = e.GetPosition(ImageView);

        // 画笔光标：悬停就显示落点范围，且随 StrokeWidth 绑定实时变化（无需按下鼠标）。
        var showPen = _vm.AnnotateMode && _vm.CurrentTool == ToolType.Pen
                      && !_vm.CropActive && !_vm.CompareActive && _vm.CurrentDisplay != null;
        ImageView.PenCursorPos = showPen ? ToDoc(screen) : null;
        ImageView.PenCursorVisible = showPen;

        if (_drag == DragMode.None) return;

        // 兜底：按钮已经松开了还没收到 Released（弹窗抢焦点等）——直接收尾，别让图继续跟手。
        var props = e.GetCurrentPoint(ImageView).Properties;
        if (!props.IsLeftButtonPressed && !props.IsMiddleButtonPressed)
        {
            FinishDrag(e.Pointer);
            return;
        }

        if (_drag == DragMode.CompareLine)
        {
            var (angle, offset) = ImageView.ComputeCompareFromDrag(screen, _compareHandle);
            _vm.CompareAngle = angle;
            _vm.CompareOffset = offset;
        }
        else if (_drag == DragMode.Crop)
        {
            var doc = ToDoc(screen);
            var size = ImageView.Source?.Size ?? default;
            _vm.CropRect = ImageView.UpdateCropRect(
                _cropStartRect, _cropStartDoc, doc, _cropHandle, _vm.CropAspect, size);
        }
        else if (_drag == DragMode.Pan)
        {
            var dx = screen.X - _screenStart.X;
            var dy = screen.Y - _screenStart.Y;
            // 3px 起手阈值：单击（手抖 1~2px）不再把图片挪走
            if (!_panStarted && Math.Abs(dx) + Math.Abs(dy) < 3)
            {
                e.Handled = true;
                return;
            }
            _panStarted = true;
            _vm.OffsetX = _offsetStart.X + dx;
            _vm.OffsetY = _offsetStart.Y + dy;
        }
        else if (_drag == DragMode.Marquee)
        {
            ImageView.MarqueeRect = new Rect(
                Math.Min(_marqueeStart.X, screen.X),
                Math.Min(_marqueeStart.Y, screen.Y),
                Math.Abs(screen.X - _marqueeStart.X),
                Math.Abs(screen.Y - _marqueeStart.Y));
        }
        else if (_drag == DragMode.MoveAnno && _dragItems is { Count: > 0 })
        {
            var doc = ToDoc(screen);
            var totalX = doc.X - _dragStartDoc.X;
            var totalY = doc.Y - _dragStartDoc.Y;
            var stepX = totalX - _dragAppliedDx;
            var stepY = totalY - _dragAppliedDy;
            if (Math.Abs(stepX) > 0.01 || Math.Abs(stepY) > 0.01)
            {
                foreach (var a in _dragItems) a.Translate(stepX, stepY);
                _dragAppliedDx = totalX;
                _dragAppliedDy = totalY;
                ImageView.InvalidateVisual();
            }
        }
        else if (_drag == DragMode.Draw)
        {
            var doc = ToDoc(screen);
            if (_vm.CurrentTool == ToolType.Pen && _penAnno != null)
            {
                _penAnno.Points.Add(new DPoint(doc.X, doc.Y));
                _vm.InProgress = _penAnno;
            }
            else if (_vm.InProgress != null)
            {
                _vm.InProgress = _vm.NewShapeForTool(_vm.CurrentTool, _dragStartDoc, doc);
            }
        }
        e.Handled = true;
    }

    private void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        FinishDrag(e.Pointer);
        e.Handled = true;
    }

    /// <summary>收尾：提交完成的标注 / 记一步「移动」历史，然后清空拖拽状态并释放捕获。</summary>
    private void FinishDrag(IPointer? pointer = null)
    {
        if (_drag == DragMode.Draw && _vm.InProgress != null)
            _vm.AddAnnotation(_vm.InProgress);
        else if (_drag == DragMode.MoveAnno && _dragItems is { Count: > 0 } &&
                 (Math.Abs(_dragAppliedDx) > 0.5 || Math.Abs(_dragAppliedDy) > 0.5))
        {
            _vm.CommitAnnotationEdit(_dragCommitId, _dragIsLayer ? "移动图层" : "移动标注");
            _vm.StatusText = _dragIsLayer
                ? $"图层已移动 ({_dragAppliedDx:0}, {_dragAppliedDy:0})"
                : $"标注已移动 ({_dragAppliedDx:0}, {_dragAppliedDy:0})";
        }
        else if (_drag == DragMode.Marquee)
        {
            var r = ImageView.MarqueeRect ?? default;
            ImageView.MarqueeRect = null;
            if (r.Width >= 4 && r.Height >= 4)
            {
                var found = ImageView.HitTestAnnotations(r);
                ImageView.SelectedAnnotations = found.Count > 0 ? found : null;
                ImageView.SelectedAnnotation = found.Count == 1 ? found[0] : null;
                _vm.SelectedTextId = found.Count == 1 && found[0] is TextAnnotation t ? t.Id : null;
                _vm.StatusText = found.Count > 0 ? $"已框选 {found.Count} 个标注" : "未框选到标注";
            }
        }

        _vm.InProgress = null;
        _penAnno = null;
        _dragItems = null;
        _dragAppliedDx = 0;
        _dragAppliedDy = 0;
        _compareHandle = CompareHandle.None;
        _cropHandle = CropHandle.None;
        _drag = DragMode.None;
        pointer?.Capture(null);
    }

    private void OnCanvasPointerLeave(object? sender, PointerEventArgs e)
    {
        ImageView.PenCursorVisible = false;
        ImageView.PenCursorPos = null;
    }

    /// <summary>指针捕获丢失（窗口失焦 / 弹窗 / 拖到窗口外）：放弃本次拖拽，不留「粘住的图」。</summary>
    private void OnCanvasCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_drag == DragMode.None) return;
        _vm.InProgress = null;
        _penAnno = null;
        _dragItems = null;
        _compareHandle = CompareHandle.None;
        _cropHandle = CropHandle.None;
        ImageView.MarqueeRect = null;
        _drag = DragMode.None;
    }

    // ---------- 文字标注：就地编辑框 ----------

    /// <summary>
    /// 在点击处浮出文字输入框。existing 为 null = 新建，否则为编辑已有文字。
    /// 位置取「点击点相对 Overlay 的坐标」，让输入框紧贴落点。
    /// </summary>
    private void OpenTextEditor(Point screenOnImageView, Point doc, TextAnnotation? existing)
    {
        _textEditAnno = existing;
        _textEditDoc = doc;
        TextEditorBox.Text = existing?.Text ?? _vm.CurrentText;
        // 输入框字号跟随实际字号（截到可读范围），让输入时就能感受大小
        TextEditorBox.FontSize = Math.Clamp(existing?.FontSize ?? _vm.TextFontSize, 11, 40);

        // 把 ImageView 内的屏幕点换算到 Overlay 坐标系（两者可能因 CanvasMargin 有偏移）
        var overlayPoint = ImageView.TranslatePoint(screenOnImageView, Overlay) ?? screenOnImageView;
        var left = Math.Clamp(overlayPoint.X + 6, 0, Math.Max(0, Overlay.Bounds.Width - 220));
        var top = Math.Clamp(overlayPoint.Y + 6, 0, Math.Max(0, Overlay.Bounds.Height - 150));
        TextEditorCard.Margin = new Thickness(left, top, 0, 0);
        TextEditorCard.IsVisible = true;
        _vm.StatusText = existing == null
            ? "输入文字后回车确定 · 之后可用「选择」工具拖动或双击再编辑"
            : "编辑文字：回车确定，Esc 取消";

        TextEditorBox.Focus();
        TextEditorBox.SelectAll();
    }

    private void OnTextEditorConfirm(object? sender, RoutedEventArgs e) => CommitTextEditor();

    private void OnTextEditorCancel(object? sender, RoutedEventArgs e) => CloseTextEditor();

    // ---------- 文字对齐（多行才有视觉差异）----------
    private void OnTextAlignLeftClick(object? sender, RoutedEventArgs e)
        => _vm.TextAlign = TextAlignment.Left;

    private void OnTextAlignCenterClick(object? sender, RoutedEventArgs e)
        => _vm.TextAlign = TextAlignment.Center;

    private void OnTextAlignRightClick(object? sender, RoutedEventArgs e)
        => _vm.TextAlign = TextAlignment.Right;
    private void CommitTextEditor()
    {
        if (!TextEditorCard.IsVisible) return;
        var text = (TextEditorBox.Text ?? "").Trim();
        if (string.IsNullOrEmpty(text))
        {
            CloseTextEditor();
            return;
        }

        if (_textEditAnno != null)
        {
            if (_textEditAnno.Text != text)
            {
                _textEditAnno.Text = text;
                _vm.CommitAnnotationEdit(_textEditAnno.Id, "编辑文字");
                ImageView.InvalidateVisual();
            }
        }
        else
        {
            var a = new TextAnnotation
            {
                X = _textEditDoc.X,
                Y = _textEditDoc.Y,
                Text = text,
                // 字号不再由线宽推导：用右侧「文字」卡片里的字号
                FontSize = Math.Max(6, _vm.TextFontSize),
                FontFamilyName = _vm.TextFontFamily,
                Bold = _vm.TextBold,
                Italic = _vm.TextItalic,
                LetterSpacing = _vm.TextLetterSpacing,
                LineHeightScale = _vm.TextLineHeightScale,
                Align = _vm.TextAlign,
                Color = _vm.CurrentColor,
                LayerId = _vm.CurrentLayerId,
            };
            _vm.AddAnnotation(a);
        }
        CloseTextEditor();
    }

    private void CloseTextEditor()
    {
        TextEditorCard.IsVisible = false;
        _textEditAnno = null;
    }

    // ---------- 滚轮缩放：以指针位置为锚点，保持指针下的像素不动 ----------
    private void OnCanvasPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm.CurrentDisplay == null) return;
        var step = e.Delta.Y;
        if (step == 0) return;

        var factor = step > 0 ? 1.12 : 1.0 / 1.12;
        var p = e.GetPosition(ImageView);

        // 变换链为 T(中心+偏移) · R · S(缩放)，故偏移需补偿 (1-factor)·(指针相对中心的向量)
        var vx = p.X - ImageView.Bounds.Width / 2 - _vm.OffsetX;
        var vy = p.Y - ImageView.Bounds.Height / 2 - _vm.OffsetY;
        _vm.OffsetX += (1 - factor) * vx;
        _vm.OffsetY += (1 - factor) * vy;
        _vm.Zoom = Math.Clamp(_vm.Zoom * factor, 0.02, 64);

        e.Handled = true;
    }

    // ---------- 双击：在「适应窗口」与「1:1 原始像素」之间切换 ----------
    private void OnCanvasDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (_vm.ViewScaleMode == ScaleMode.Actual) _vm.FitCommand.Execute(null);
        else _vm.ActualSizeCommand.Execute(null);
    }
}
