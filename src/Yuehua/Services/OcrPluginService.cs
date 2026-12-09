using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Yuehua.Services;

/// <summary>
/// 旧式外部 OCR 插件调用（兼容用户在设置里手动指定的第三方 exe）：
/// 约定「接收图片路径为唯一参数，把识别文本写到 stdout」。
/// 随项目附带的 OCR 已并入统一视觉插件，走 VisionClient 行协议；此类仅服务自定义插件。
/// </summary>
public static class OcrPluginService
{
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
