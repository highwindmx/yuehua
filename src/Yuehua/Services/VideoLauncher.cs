using System;
using System.Diagnostics;
using System.IO;

namespace Yuehua.Services;

/// <summary>
/// 用系统关联的播放器打开视频。作为内嵌播放的稳定退路：
/// 大文件（&gt;80MB）或内嵌解码失败时走这条路，绕开 Windows Media Foundation
/// 在 UI 线程同步 Load 大文件导致的卡死 / NativeAOT 下的 COM 互操作风险。
/// </summary>
public static class VideoLauncher
{
    /// <summary>成功启动返回 true；系统无关联程序或启动失败返回 false。</summary>
    public static bool TryOpen(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        try
        {
            // UseShellExecute=true 走系统文件关联；路径含空格/中文时必须单独传 FileName + 加引号参数。
            var psi = new ProcessStartInfo
            {
                FileName = path,
                Arguments = "",
                UseShellExecute = true,
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
