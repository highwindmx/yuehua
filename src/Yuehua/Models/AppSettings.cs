namespace Yuehua.Models;

/// <summary>
/// 应用设置（工具条浮动样式 / 显示行为 / 浮动位置）。
/// 位置用可空 double：null 表示「默认位置」（顶栏居中贴顶、工具箱左中、缩略图条贴底），
/// 有值则为相对画布左上角的像素坐标。可空而非 NaN，避免 JSON 往返出现非法数值。
/// </summary>
public class AppSettings
{
    // ---------- 工具条样式 ----------
    /// <summary>右侧面板宽度（像素），可拖拽调整。窄窗口下由视图层自动改为覆盖式浮层。</summary>
    public double PanelWidth { get; set; } = 280;

    /// <summary>左侧标注工具箱浮动。</summary>
    public bool ToolboxFloating { get; set; } = true;
    /// <summary>底部缩略图条浮动。</summary>
    public bool ThumbsFloating { get; set; }

    // ---------- 显示行为 ----------
    /// <summary>主题：0=跟随系统 1=浅色 2=深色（默认）。</summary>
    public int ThemeMode { get; set; } = 2;

    /// <summary>浮动工具条的显现方式：常驻 / 空闲淡出 / 悬停上缘（默认，最不遮挡画面）。</summary>
    public ToolbarRevealMode RevealMode { get; set; } = ToolbarRevealMode.IdleFade;

    /// <summary>
    /// 旧版「空闲自动淡出」开关，仅为从旧设置文件迁移保留：
    /// 读到非 null 说明是旧文件，迁移成 <see cref="RevealMode"/> 后置回 null，之后不再参与。
    /// </summary>
    public bool? AutoFade { get; set; }

    /// <summary>空闲自动淡出的空闲阈值（秒）。</summary>
    public double FadeDelaySeconds { get; set; } = 2;

    /// <summary>
    /// 减少动画：开启后所有浮层淡入淡出时长压到 1ms（等效关闭动画）。
    /// 桌面端没有 CSS 的 prefers-reduced-motion，需自建开关（WCAG 2.3.3）。
    /// </summary>
    public bool ReduceMotion { get; set; }

    // ---------- 浮动位置 ----------
    public double? ToolboxX { get; set; }
    public double? ToolboxY { get; set; }
    public double? ThumbsX { get; set; }
    public double? ThumbsY { get; set; }

    // ---------- 文件归档 ----------
    /// <summary>「剪切到归档目录」的目标文件夹；空表示尚未设置，首次使用时弹窗选。</summary>
    public string ArchiveFolder { get; set; } = "";

    // ---------- OCR 插件 ----------
    /// <summary>独立 OCR 插件可执行文件路径。为空则未配置，点 OCR 菜单会提示去设置。</summary>
    public string OcrPluginPath { get; set; } = "";

    // ---------- 视频 ----------
    /// <summary>以图搜图引擎：0=Google Lens 1=Bing。</summary>
    public int ImageSearchEngine { get; set; }

    /// <summary>
    /// 视频打开方式：0=自动（≤80MB 且 GPU 合成可用才内嵌）1=优先内嵌（≤1GB，仍需 GPU 合成可用）
    /// 2=始终系统播放器。
    /// 内嵌播放受制于 Windows Media Foundation 把 Load 放在 UI 线程、以及必须走 D3D11 共享纹理合成，
    /// 因此体积超限或 GPU 不可用时一律降级系统播放器——设置不该能让程序把自己卡死。
    /// </summary>
    public int VideoOpenMode { get; set; }

    /// <summary>
    /// 内嵌播放质量：0=原画 1=高清(≤1920×1080@60) 2=均衡(≤1280×720@30) 3=流畅(≤960×540@24)。
    /// 默认高清：原画对 4K 录屏会把解码 + 合成压力顶满，高清档肉眼几乎无差别但稳得多。
    /// </summary>
    public int VideoQuality { get; set; } = 1;
}
