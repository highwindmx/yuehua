using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Yuehua.Views;

namespace Yuehua;

public partial class App : Application
{
    public override void Initialize()
    {
        InstallCrashLogger();
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>
    /// 装全局异常兜底：NativeAOT 下未捕获异常是直接静默退出的，
    /// 没有日志就只能靠猜。写到 %LOCALAPPDATA%\Yuehua\crash.log，追加不覆盖。
    /// </summary>
    private static void InstallCrashLogger()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrash("AppDomain", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrash("Task", e.Exception);
            e.SetObserved();
        };
    }

    private static void WriteCrash(string source, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yuehua");
            Directory.CreateDirectory(dir);
            var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}{Environment.NewLine}" +
                       $"{ex}{Environment.NewLine}{new string('-', 70)}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(dir, "crash.log"), text);
        }
        catch { /* 日志失败绝不能影响程序 */ }
    }

    /// <summary>
    /// 诊断日志（video.log）：记录渲染能力探测结果等"只在用户机器上才知道"的事实。
    /// 内嵌视频走不走得通完全取决于这台机器的 GPU 合成能力，写下来比远程猜快得多。
    /// </summary>
    public static void WriteDiag(string tag, string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yuehua");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "video.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {tag}: {message}{Environment.NewLine}");
        }
        catch { }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;

            // 外部来的「打开这些图片」请求：先接上转发通道（避免启动期丢消息），
            // 再把启动前攒下的（别的进程已转发但窗口还没建好）和本次命令行参数交给窗口。
            var single = AppStartup.Single;
            if (single != null)
            {
                single.Handler = paths => Dispatcher.UIThread.Post(() => window.OpenPathsFromOutside(paths));

                var pending = single.DrainPending();
                if (pending.Count > 0)
                    Dispatcher.UIThread.Post(() => window.OpenPathsFromOutside(pending), DispatcherPriority.Background);
            }

            var initial = AppStartup.InitialPaths;
            if (initial.Count > 0)
                Dispatcher.UIThread.Post(() => window.OpenPathsFromOutside(initial), DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
