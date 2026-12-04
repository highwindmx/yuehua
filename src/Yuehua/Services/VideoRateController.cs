using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NativeMedia.Avalonia;
using Windows.Win32.Media.MediaFoundation;

namespace Yuehua.Services;

/// <summary>
/// 播放速率控制。
///
/// 库（NativeMedia.Avalonia 1.0.17）没有公开速率 API，这里顺着私有字段拿到
/// 它内部的 <c>IMFMediaEngine*</c>，直接调 Windows 官方的
/// <c>IMFMediaEngine::SetPlaybackRate</c>（等价于 HTMLMediaElement.playbackRate）。
///
/// 关键时序（Chromium 在 Windows 上的做法）：Media Engine 会在拓扑加载完成后
/// 用 <c>defaultPlaybackRate</c> 覆盖当前速率，所以必须在首次 Play 之前把
/// <c>SetDefaultPlaybackRate</c> 和 <c>SetPlaybackRate</c> 一起设好，否则会被冲掉。
/// 播放途中调整则只调 <c>SetPlaybackRate</c> 即可，实测即时生效。
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class VideoRateController
{
    /// <summary>上一次失败的原因，供日志与界面提示。</summary>
    public static string LastError { get; private set; } = "";

    /// <summary>设置播放速率（1.0 为正常）。</summary>
    public static bool SetRate(MediaPlayer player, double rate)
    {
        if (!TryGetEngine(player, out var engine)) return false;
        try
        {
            engine->SetPlaybackRate(rate);
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"SetPlaybackRate({rate:0.0}) 失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 同时设「默认速率」与「当前速率」。
    /// 默认速率决定下一次 Play 之后沿用的速度，是防止被拓扑加载覆盖的那一半。
    /// </summary>
    public static bool SetRatePersistent(MediaPlayer player, double rate)
    {
        if (!TryGetEngine(player, out var engine)) return false;
        try
        {
            engine->SetDefaultPlaybackRate(rate);
            engine->SetPlaybackRate(rate);
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"SetDefaultPlaybackRate({rate:0.0}) 失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 直接暂停引擎（同步、立即断音频）。
    ///
    /// 退出视频时库的 <c>StopAsync</c> 是异步的，而 <c>VideoSource = null</c> 紧接着就执行，
    /// 中间存在一个窗口：画面已经隐藏、音频输出还在。这里先同步 Pause 一次把时钟停住，
    /// 音频立刻断，剩下的资源释放交给 StopAsync 慢慢做。
    /// </summary>
    public static bool PauseEngine(MediaPlayer player)
    {
        if (!TryGetEngine(player, out var engine)) return false;
        try
        {
            engine->Pause();
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"Pause 失败：{ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// 引擎侧的媒体状态快照。
    ///
    /// 用来分辨「有声无画」的两种成因：
    ///   · <c>HasVideo=false</c> / 尺寸为 0 —— 引擎根本没挂上视频流（源或输出格式问题）；
    ///   · 尺寸正常但合成计数不涨 —— 帧出来了但没人消费（呈现链路问题）。
    /// </summary>
    public static string DescribeEngine(MediaPlayer player)
    {
        if (!TryGetEngine(player, out var engine)) return $"引擎不可达（{LastError}）";
        try
        {
            engine->GetNativeVideoSize(out var w, out var h);

            // 引擎错误码藏在 IMFMediaError 里，取完必须 Release（CsWin32 不走封送，得自己管引用）。
            uint errCode = 0;
            IMFMediaError* err = null;
            engine->GetError(&err);
            if (err != null)
            {
                errCode = err->GetErrorCode();
                err->Release();
            }

            return $"engine=0x{(nint)engine:X} hasVideo={engine->HasVideo()} hasAudio={engine->HasAudio()} " +
                   $"size={w}x{h} readyState={engine->GetReadyState()} networkState={engine->GetNetworkState()} " +
                   $"paused={engine->IsPaused()} ended={engine->IsEnded()} seeking={engine->IsSeeking()} " +
                   $"err=0x{errCode:X8}";
        }
        catch (Exception ex)
        {
            return "读取引擎状态失败：" + ex.Message;
        }
    }

    /// <summary>读回引擎当前速率；拿不到引擎返回 null。</summary>
    public static double? GetRate(MediaPlayer player)
    {
        if (!TryGetEngine(player, out var engine)) return null;
        try { return engine->GetPlaybackRate(); }
        catch { return null; }
    }

    /// <summary>读引擎时钟（秒）。用来分辨「速率没生效」和「库的位置上报滞后」。</summary>
    public static double? GetEnginePosition(MediaPlayer player)
    {
        if (!TryGetEngine(player, out var engine)) return null;
        try { return engine->GetCurrentTime(); }
        catch (Exception ex) { LastError = ex.Message; return null; }
    }

    private static bool TryGetEngine(MediaPlayer player, out IMFMediaEngine* engine)
    {
        engine = null;
        var backend = GetField(player, "_backend");
        if (backend is null) { LastError = "拿不到后端实例"; return false; }

        // GPU 路径：backend._gpu (GpuVideoSession) → ._native (MediaEngineNative) → ._engine
        var native = GetField(backend, "_gpu") is { } gpu ? GetField(gpu, "_native") : null;
        native ??= GetField(backend, "_native");          // CPU 路径直接把 native 挂在后端上
        if (native is null) { LastError = "当前后端没有 MediaEngineNative"; return false; }

        if (GetField(native, "_engine") is not { } raw) { LastError = "引擎指针为空"; return false; }
        var ptr = raw is Pointer p ? (IntPtr)Pointer.Unbox(p) : (IntPtr)raw;
        if (ptr == IntPtr.Zero) { LastError = "引擎指针为空"; return false; }

        engine = (IMFMediaEngine*)ptr;
        return true;
    }

    // 反射取私有字段会触发裁剪告警；csproj 里已用 TrimmerRootAssembly 保住
    // NativeMedia.Avalonia(/.Windows) 的完整元数据，这些字段不会被裁掉，告警是误报。
    [UnconditionalSuppressMessage("Trimming", "IL2075",
        Justification = "NativeMedia 程序集已通过 TrimmerRootAssembly 完整保留元数据。")]
    private static object? GetField(object instance, string name)
    {
        for (var t = instance.GetType(); t is not null; t = t.BaseType)
        {
            var f = t.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (f is not null) return f.GetValue(instance);
        }
        return null;
    }
}
