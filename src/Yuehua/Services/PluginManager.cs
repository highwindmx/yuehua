using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Yuehua.Models;

namespace Yuehua.Services;

/// <summary>一次图像任务插件的执行结果。</summary>
public sealed class PluginRunResult
{
    public bool Ok { get; init; }
    public string OutputPath { get; init; } = "";
    public string Message { get; init; } = "";
}

/// <summary>
/// 通用外部插件管理器。
///
/// 目录约定：<c>tools/plugins/&lt;任意目录&gt;/plugin.json</c>，可执行程序与模型都放在同目录（相对路径）。
/// plugin.json 示例：
/// <code>
/// {
///   "id": "realesrgan",
///   "name": "Real-ESRGAN 细节放大",
///   "version": "1.0",
///   "tasks": ["upscale"],
///   "executable": "yuehua-upscale.exe",
///   "model": "models/realesrgan_x4plus.onnx",
///   "protocol": "json"
/// }
/// </code>
///
/// 协议：
/// - <c>image-to-text</c>：可执行文件接收图片路径作为唯一参数，识别文本写到 stdout（沿用现有 OCR 约定）。
/// - <c>json</c>：从 stdin 读取 <see cref="PluginRequest"/>，把结果写到 Output 指定的文件，
///   可在 stdout 输出 <c>{"ok":true,"output":"...","message":"..."}</c>；退出码非 0 视为失败。
/// </summary>
public static class PluginManager
{
    /// <summary>扫描插件目录。ocrOverride 为用户在设置里手动指定的 OCR 插件（优先级最高）。</summary>
    public static IReadOnlyList<PluginManifest> Discover(string? ocrOverride = null)
    {
        var list = new List<PluginManifest>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in FindPluginRoots())
        {
            IEnumerable<string> manifests;
            try { manifests = Directory.EnumerateFiles(root, "plugin.json", SearchOption.AllDirectories); }
            catch { continue; }

            foreach (var manifestPath in manifests)
            {
                var manifest = LoadManifest(manifestPath);
                if (manifest == null || !seenIds.Add(manifest.Id)) continue;
                list.Add(manifest);
            }
        }

        // 统一插件：OCR / 修图 / 检测 / 相似图共用一个 exe 与一条行协议连接。
        // ocrOverride 为兼容旧设置保留（用户手动指定的 exe 仍可发现），但不再走独立协议。
        if (!string.IsNullOrWhiteSpace(ocrOverride) && File.Exists(ocrOverride))
        {
            if (list.All(p => p.ExecutablePath != ocrOverride))
                list.Insert(0, new PluginManifest
                {
                    Id = "ocr-override",
                    Name = "外部 OCR 插件（自定义）",
                    Version = "manual",
                    Tasks = new[] { PluginTask.Ocr },
                    Protocol = PluginProtocol.ImageToText,
                    ExecutablePath = ocrOverride,
                });
        }

        return list;
    }

    public static PluginManifest? Find(string? ocrOverride, PluginTask task)
        => Discover(ocrOverride).FirstOrDefault(p => p.Tasks.Contains(task));

    /// <summary>统一入口：按任务找第一个真正可用的插件（清单 + 可执行文件都在）。</summary>
    public static PluginManifest? FindAvailable(string? ocrOverride, PluginTask task)
        => Discover(ocrOverride).FirstOrDefault(p => p.Tasks.Contains(task) && p.IsAvailable);

    /// <summary>
    /// 统一解析插件模型路径：优先清单里声明的 model，其次共享树形目录 tools/plugins/models/&lt;任务&gt;/，
    /// 再退到插件 exe 同级 models/（兼容尚未迁移的旧布局）。找不到返回 null，由调用方提示安装方式。
    /// </summary>
    public static string? ResolveModelPath(PluginManifest manifest, params string[] candidateNames)
    {
        if (!string.IsNullOrEmpty(manifest.ModelPath) && File.Exists(manifest.ModelPath))
            return manifest.ModelPath;

        // 新布局：共享模型树，按任务/功能分目录
        var shared = FindModelsRoot();
        if (!string.IsNullOrEmpty(shared))
        {
            foreach (var name in candidateNames)
            {
                var p = Path.Combine(shared, name);
                if (File.Exists(p)) return p;
                // 树形目录形如 .../models/inpaint/lama_fp32.onnx
                foreach (var dir in Directory.EnumerateDirectories(shared))
                {
                    var inSub = Path.Combine(dir, name);
                    if (File.Exists(inSub)) return inSub;
                }
            }
        }

        // 旧布局：插件 exe 同级 models/
        var exeDir = Path.GetDirectoryName(manifest.ExecutablePath) ?? "";
        foreach (var name in candidateNames)
        {
            var p = Path.Combine(exeDir, "models", name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>共享模型树根目录：tools/plugins/models（随 exe 向上找仓库根）。</summary>
    public static string? FindModelsRoot()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "tools", "plugins", "models");
                if (Directory.Exists(candidate)) return Path.GetFullPath(candidate);
                dir = dir.Parent;
            }
        }
        catch { }
        return null;
    }

    /// <summary>按功能模块构建列表（任务维度），供设置页「插件」展示。</summary>
    public static IReadOnlyList<PluginModule> BuildModules(string? ocrOverride, IReadOnlyList<PluginManifest> plugins)
    {
        var root = FindModelsRoot() ?? Path.Combine(AppContext.BaseDirectory, "tools", "plugins", "models");
        var list = new List<PluginModule>();
        foreach (var m in PluginCatalog.Modules)
        {
            var plugin = plugins.FirstOrDefault(p => p.Tasks.Contains(m.Task));
            var taskDir = Path.Combine(root, m.Task.ToString().ToLowerInvariant());
            var paths = m.ModelFiles.Select(f => Path.Combine(taskDir, f)).ToArray();
            list.Add(new PluginModule
            {
                Task = m.Task,
                ModelFiles = m.ModelFiles,
                ModelPath = paths.Length > 0 ? paths[0] : "",
                ModelPaths = paths,
                Plugin = plugin,
            });
        }
        return list;
    }

    /// <summary>文字识别：统一插件走行协议；用户手动指定的外部 OCR 保留旧参数式协议。</summary>
    public static Task<string> RunOcrAsync(PluginManifest plugin, string imagePath)
    {
        if (!plugin.IsAvailable)
            throw new FileNotFoundException("OCR 插件缺少可执行文件", plugin.ExecutablePath);
        return plugin.Protocol == PluginProtocol.ImageToText
            ? OcrPluginService.RecognizeAsync(plugin.ExecutablePath, imagePath)
            : VisionClient.Instance.OcrAsync(imagePath);
    }

    /// <summary>执行图像任务：统一走常驻插件的行协议，输出写到 outputPath。</summary>
    public static Task<PluginRunResult> RunImageTaskAsync(
        PluginManifest plugin, PluginTask task, string inputPath, string outputPath,
        string? maskPath = null, double strength = 0.8, CancellationToken cancellationToken = default)
    {
        if (!plugin.IsAvailable)
            return Task.FromResult(new PluginRunResult
            {
                Ok = false, Message = $"插件「{plugin.Name}」缺少可执行文件：{plugin.ExecutablePath}"
            });
        return VisionClient.Instance.RunTaskAsync(task, inputPath, outputPath, maskPath, strength, cancellationToken);
    }

    // ==================== 发现 ====================

    private static IEnumerable<string> FindPluginRoots()
    {
        var roots = new List<string>();
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "tools", "plugins");
                if (Directory.Exists(candidate)) roots.Add(Path.GetFullPath(candidate));
                dir = dir.Parent;
            }
        }
        catch { }

        var local = Path.Combine(AppContext.BaseDirectory, "plugins");
        if (Directory.Exists(local)) roots.Add(Path.GetFullPath(local));

        return roots.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static PluginManifest? LoadManifest(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var dir = Path.GetDirectoryName(path) ?? "";

            string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";

            var tasks = new List<PluginTask>();
            if (root.TryGetProperty("tasks", out var tasksEl) && tasksEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in tasksEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String &&
                        Enum.TryParse<PluginTask>(item.GetString(), true, out var task))
                        tasks.Add(task);
                }
            }
            if (tasks.Count == 0) return null;

            var exe = Str("executable");
            var model = Str("model");
            var protocolText = Str("protocol").ToLowerInvariant();
            var protocol = protocolText is "ocr-text" or "image-to-text"
                ? PluginProtocol.ImageToText
                : PluginProtocol.Json;

            return new PluginManifest
            {
                Id = Str("id") is { Length: > 0 } id ? id : Path.GetFileName(dir),
                Name = Str("name") is { Length: > 0 } name ? name : Path.GetFileName(dir),
                Version = Str("version"),
                Description = Str("description"),
                Tasks = tasks.ToArray(),
                Protocol = protocol,
                ExecutablePath = exe.Length == 0 ? "" : Path.GetFullPath(Path.Combine(dir, exe)),
                ModelPath = model.Length == 0 ? "" : Path.GetFullPath(Path.Combine(dir, model)),
            };
        }
        catch
        {
            return null;
        }
    }

}
