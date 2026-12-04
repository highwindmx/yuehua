using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Yuehua.Services;

/// <summary>
/// OCR 插件调用：主程序不内置 ONNX / OpenCv（保持 NativeAOT 干净发布），
/// 而是启动一个独立可执行插件，约定「插件接收图片路径作为唯一参数，把识别文本写到 stdout」。
/// 插件可以是 RapidOCR / PaddleOCR 的任意语言封装（Python 打包 exe / C# 独立进程均可）。
/// </summary>
public static class OcrPluginService
{
    /// <summary>
    /// 查找随项目附带的默认 OCR 插件（tools/OcrPlugin/publish/yuehua-ocr.exe）。
    /// 从 exe 所在目录逐级向上找仓库根目录，兼容从源码目录直接运行与发布目录运行。
    /// </summary>
    public static string? FindDefaultPlugin()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "tools", "OcrPlugin", "publish", "yuehua-ocr.exe");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
        }
        catch { }
        return null;
    }

    /// <summary>调用插件识别图片，返回识别文本。抛异常表示插件未配置或运行失败。</summary>
    public static async Task<string> RecognizeAsync(string pluginPath, string imagePath)
    {
        if (string.IsNullOrWhiteSpace(pluginPath) || !File.Exists(pluginPath))
            throw new FileNotFoundException("OCR 插件未配置或文件不存在", pluginPath);
        if (string.IsNullOrEmpty(imagePath) || !File.Exists(imagePath))
            throw new FileNotFoundException("当前图片不存在", imagePath);

        var psi = new ProcessStartInfo
        {
            FileName = pluginPath,
            Arguments = $"\"{imagePath}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 OCR 插件");

        var outputTask = proc.StandardOutput.ReadToEndAsync();
        var errorTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"OCR 插件退出码 {proc.ExitCode}：{error.Trim()}");

        return output.Trim();
    }
}
