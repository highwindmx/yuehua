using System;
using System.IO;
using System.Linq;

namespace Yuehua.Models;

/// <summary>外部插件可承担的任务。</summary>
public enum PluginTask
{
    Ocr,
    Inpaint,
    Upscale,
    Restore,
    DetectFaces,
    DetectPlates,
    /// <summary>图像特征编码（本地相似图检索，常驻进程行协议）。</summary>
    Embed,
}

/// <summary>插件输入输出协议：image-to-text = 图片路径入参、stdout 出文本（兼容现有 OCR）；json = stdin/stdout JSON。</summary>
public enum PluginProtocol
{
    Json,
    ImageToText,
}

/// <summary>
/// 一个外部插件的运行时描述（不参与序列化）。由 tools/plugins/&lt;目录&gt;/plugin.json 发现。
/// 主程序不内置任何模型：模型、ONNX Runtime、编码器都随插件目录分发。
/// </summary>
public sealed class PluginManifest
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public PluginTask[] Tasks { get; init; } = Array.Empty<PluginTask>();
    public PluginProtocol Protocol { get; init; } = PluginProtocol.Json;
    /// <summary>可执行文件的绝对路径。</summary>
    public string ExecutablePath { get; init; } = "";
    /// <summary>插件默认模型文件的绝对路径（可空；存在时才随请求传给插件）。</summary>
    public string ModelPath { get; init; } = "";

    public bool IsAvailable => !string.IsNullOrEmpty(ExecutablePath) && File.Exists(ExecutablePath);
    public string TasksText => string.Join(" / ", Tasks.Select(TaskName));
    public string AvailabilityText => IsAvailable ? "可用" : "缺少可执行文件";

    public static string TaskName(PluginTask task) => task switch
    {
        PluginTask.Ocr => "文字识别",
        PluginTask.Inpaint => "涂抹删除",
        PluginTask.Upscale => "细节放大",
        PluginTask.Restore => "旧照修复",
        PluginTask.DetectFaces => "人脸检测",
        PluginTask.DetectPlates => "车牌检测",
        PluginTask.Embed => "相似图检索",
        _ => task.ToString(),
    };
}

/// <summary>
/// 一个功能模块（按任务而非插件拆分）：设置页「插件」里每项对应一个功能与它依赖的模型。
/// 同一插件可支撑多个模块（如 AI 插件承担 5 项），模型按功能放在 tools/plugins/models/&lt;目录&gt;/ 下。
/// </summary>
public sealed class PluginModule
{
    public PluginTask Task { get; init; }
    public string Name => PluginManifest.TaskName(Task);
    /// <summary>模型文件名列表；空 = 该模块不需要外部模型。OCR 依赖 det/rec/cls 三个模型。</summary>
    public IReadOnlyList<string> ModelFiles { get; init; } = Array.Empty<string>();
    /// <summary>首个模型文件名（兼容单模型展示）。</summary>
    public string ModelFile => ModelFiles.Count > 0 ? ModelFiles[0] : "";
    /// <summary>模型树形目录下的相对位置，如 inpaint/、ocr/。</summary>
    public string ModelRelative => ModelFiles.Count == 0 ? "" : $"{Task.ToString().ToLowerInvariant()}/";
    /// <summary>首个模型绝对路径（供设置页悬停提示）。</summary>
    public string ModelPath { get; init; } = "";
    /// <summary>全部模型绝对路径。</summary>
    public IReadOnlyList<string> ModelPaths { get; init; } = Array.Empty<string>();
    /// <summary>承担该任务的插件（可为 null = 未发现）。</summary>
    public PluginManifest? Plugin { get; init; }
    public bool HasModel => ModelFiles.Count > 0;
    public bool ModelReady => !HasModel || (ModelPaths.Count == ModelFiles.Count && ModelPaths.All(File.Exists));
    public bool IsReady => Plugin?.IsAvailable == true && ModelReady;
    public string StatusText => Plugin == null || !Plugin.IsAvailable
        ? "缺少插件"
        : ModelReady ? "就绪" : "缺少模型";
    /// <summary>一行详情：只留模型位置（统一插件无需逐行重复插件名）；完整路径在 ToolTip。</summary>
    public string DetailText => !HasModel ? "无需模型"
        : ModelFiles.Count > 1 ? $"{ModelRelative}（{ModelFiles.Count} 个）"
        : ModelRelative + ModelFile;
}

/// <summary>各功能模块的模型清单（单一事实来源；设置页与迁移脚本都按此约定）。</summary>
public static class PluginCatalog
{
    private static PluginModule M(PluginTask task, params string[] files) =>
        new() { Task = task, ModelFiles = files };

    public static readonly IReadOnlyList<PluginModule> Modules = new[]
    {
        M(PluginTask.Ocr,
          "ch_PP-OCRv5_det_mobile.onnx", "ch_PP-OCRv5_rec_mobile.onnx", "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
        M(PluginTask.Inpaint,      "lama_fp32.onnx"),
        M(PluginTask.Upscale,      "realesrgan_x4plus.onnx"),
        M(PluginTask.Restore,      "gfpgan_v1.4.onnx"),
        M(PluginTask.DetectFaces,  "yunet.onnx"),
        M(PluginTask.DetectPlates, "haarcascade_russian_plate_number.xml"),
        M(PluginTask.Embed,        "dinov2_vits14.onnx"),
    };

    public static PluginModule For(PluginTask task) => Modules.First(m => m.Task == task);
}

/// <summary>JSON 协议请求：插件从 stdin 读取，把结果写到 Output 指定的路径，并可在 stdout 返回 JSON 状态。</summary>
public sealed class PluginRequest
{
    public string Task { get; set; } = "";
    public string Input { get; set; } = "";
    public string Output { get; set; } = "";
    public string? Mask { get; set; }
    public string? Model { get; set; }
    public double Strength { get; set; } = 0.8;
}
