using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Yuehua.Services;

/// <summary>
/// 把「含中文 / 空格 / 特殊字符」的视频路径桥接成 Media Foundation 能打开的纯 ASCII 路径。
///
/// 背景（实测，2026-12-04）：阅画把本地路径转成 <c>file:///C:/.../%E5%AE%AB.mp4</c> 交给
/// MFPlay，MF 不会把 <c>%XX</c> 解码回 UTF-8 —— 它直接去找名字里带 <c>%E5%AE%AB</c> 的文件，
/// 于是返回 <c>0x80070002</c>（ERROR_FILE_NOT_FOUND），表现为「一拖入就跳系统播放器」。
/// 同一个 880MB 文件改用 ASCII 名的硬链接后，213ms 就绪、正常播放，与体积完全无关。
///
/// 桥接优先级：
/// <list type="number">
/// <item>路径本来就全 ASCII → 直接用（绝大多数情况，零开销）；</item>
/// <item>同卷硬链接到 <c>%LOCALAPPDATA%\Yuehua\vlink\</c>（不复制数据，毫秒级）；</item>
/// <item>跨卷时退回 8.3 短路径（若该卷仍生成短名）；</item>
/// <item>都不可用 → 交给调用方降级到系统播放器。</item>
/// </list>
/// </summary>
public static class VideoPathBridge
{
    /// <summary>硬链接落点：LocalAppData 一定在系统盘，路径全 ASCII。</summary>
    private static readonly string LinkDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Yuehua", "vlink");

    /// <summary>返回路径是否全部为 ASCII（Media Foundation 的 URL 解析要求）。</summary>
    public static bool IsAscii(string path)
    {
        foreach (var c in path)
            if (c > 127) return false;
        return true;
    }

    /// <summary>
    /// 取一个 MF 能打开的路径。返回 null 表示桥接失败，<paramref name="reason"/> 给出原因。
    /// 返回的路径若落在 vlink 目录内，退出播放时应用 <see cref="ReleaseAlias"/> 清理。
    /// </summary>
    public static string? TryPrepare(string full, out string reason)
    {
        reason = "";
        var normalized = Path.GetFullPath(full);
        if (IsAscii(normalized)) return normalized;

        var ext = Path.GetExtension(normalized);
        if (ext.Length == 0 || !IsAscii(ext)) ext = ".mp4";
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(normalized.ToLowerInvariant())))[..12];
        var name = "v-" + hash + ext;

        // ---- 1) 硬链接：候选目录按「同卷优先」排列 ----
        // LocalAppData 那套只在源文件也在系统盘时可用；OneDrive / 数据盘上的录屏通常跨卷，
        // 必须在源文件所在卷另建一个 ASCII 目录（卷根是唯一保证整条路径纯 ASCII 的位置）。
        var sourceRoot = Path.GetPathRoot(normalized);
        var candidates = new List<string> { LinkDir };
        if (!string.IsNullOrEmpty(sourceRoot) &&
            !string.Equals(Path.GetPathRoot(LinkDir), sourceRoot, StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(Path.Combine(sourceRoot, VolumeLinkDirName));
        }

        foreach (var dir in candidates)
        {
            try
            {
                Directory.CreateDirectory(dir);
                HideDirectory(dir);

                var link = Path.Combine(dir, name);
                if (File.Exists(link)) File.Delete(link);
                if (CreateHardLink(link, normalized, IntPtr.Zero) && IsAscii(link))
                    return link;
            }
            catch (Exception ex)
            {
                reason = "创建硬链接失败：" + ex.Message;
            }
        }
        if (reason.Length == 0) reason = "无法创建硬链接（源文件可能在其它磁盘分区）";

        // ---- 2) 8.3 短路径：由文件系统提供的纯 ASCII 别名 ----
        try
        {
            var sb = new StringBuilder(1024);
            var n = GetShortPathName(normalized, sb, sb.Capacity);
            if (n > 0)
            {
                var shortPath = sb.ToString();
                if (IsAscii(shortPath) && File.Exists(shortPath))
                    return shortPath;
            }
            reason += "；8.3 短路径不可用";
        }
        catch (Exception ex)
        {
            reason += "；读取短路径失败：" + ex.Message;
        }

        return null;
    }

    /// <summary>跨卷时在源文件所在卷根建的链接目录名。</summary>
    private const string VolumeLinkDirName = ".yuehua-link";

    /// <summary>把链接目录设为隐藏，避免用户在自己的盘根看到它。</summary>
    private static void HideDirectory(string dir)
    {
        try
        {
            var attrs = File.GetAttributes(dir);
            if ((attrs & FileAttributes.Hidden) == 0)
                File.SetAttributes(dir, attrs | FileAttributes.Hidden);
        }
        catch { /* 设不上隐藏也不影响功能 */ }
    }

    /// <summary>该路径是否是我们生成的临时链接（退出播放时要删掉）。</summary>
    public static bool IsAliasPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (!Path.GetFileName(path).StartsWith("v-", StringComparison.Ordinal)) return false;

        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return false;
        var leaf = Path.GetFileName(dir);
        return string.Equals(leaf, "vlink", StringComparison.OrdinalIgnoreCase)
            || string.Equals(leaf, VolumeLinkDirName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>退出播放 / 切换文件时删掉临时链接（只删目录项，不动源文件）。</summary>
    public static void ReleaseAlias(string? alias)
    {
        if (string.IsNullOrEmpty(alias)) return;
        try
        {
            if (IsAliasPath(alias) && File.Exists(alias))
                File.Delete(alias);
        }
        catch { /* 正在播放时删不掉也无妨，下次启动会清 */ }
    }

    /// <summary>启动时清掉上次残留的链接，避免缓存目录无限增长。</summary>
    public static void CleanStaleAliases()
    {
        CleanDir(LinkDir);

        // 跨卷链接散落在各盘根，异常退出会留下目录项（硬链接不占额外空间，但看着脏）。
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                var dir = Path.Combine(d.RootDirectory.FullName, VolumeLinkDirName);
                if (Directory.Exists(dir)) CleanDir(dir);
            }
        }
        catch { /* 有盘不可访问就跳过 */ }
    }

    private static void CleanDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, "v-*"))
            {
                try { File.Delete(f); } catch { /* 被占用就跳过 */ }
            }
        }
        catch { /* 清理失败不影响使用 */ }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);
}
