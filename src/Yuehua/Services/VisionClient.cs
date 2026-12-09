using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Yuehua.Models;

namespace Yuehua.Services;

/// <summary>
/// 统一视觉插件客户端：一个常驻进程 + 一条行协议连接，承载 OCR / 修图 / 检测 / 相似图全部任务。
///
/// 历史上有三种协议（AI 单次 JSON、Embed 常驻行协议、OCR 命令行参数），现统一为：
/// stdin 每行一条 JSON 请求，stdout 每行一条 JSON 响应；cmd 分派任务，id 回显请求序号。
/// 新增功能只需在插件加 cmd 分支、这里加一个调用方法，无需新建 exe / 插件目录 / 协议。
///
/// 所有请求经 SemaphoreSlim 串行（单进程单连接）；取消时杀进程，下次调用自动重建。
/// 进程只启动一次，模型按任务懒加载并复用 —— 第二次 OCR / 查询均免模型加载。
/// </summary>
public sealed class VisionClient : IDisposable
{
    private static readonly Lazy<VisionClient> Singleton = new(() => new VisionClient());
    public static VisionClient Instance => Singleton.Value;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StringBuilder _stderr = new();
    private Process? _proc;
    private string? _exePath;
    private int _nextId;

    private VisionClient() { }

    /// <summary>一条响应（progress 会被 onProgress 回调消费，这里返回终态）。</summary>
    public sealed class Reply
    {
        public string Event { get; init; } = "done";
        public bool Ok { get; init; }
        public string Message { get; init; } = "";
        public string Text { get; init; } = "";
        public string Output { get; init; } = "";
        public int Done { get; init; }
        public int Total { get; init; }
        public int Indexed { get; init; }
        public int Dim { get; init; }
        public long Ms { get; init; }
        public List<SimilarHit> Results { get; init; } = new();
    }

    // ==================== 高层调用 ====================

    /// <summary>文字识别，返回识别文本。</summary>
    public async Task<string> OcrAsync(string imagePath, CancellationToken ct = default)
    {
        var reply = await CallAsync(w =>
        {
            w.WriteString("cmd", "ocr");
            w.WriteString("input", imagePath);
        }, null, ct).ConfigureAwait(false);
        if (!reply.Ok) throw new InvalidOperationException(reply.Message.Length > 0 ? reply.Message : "OCR 失败");
        return reply.Text;
    }

    /// <summary>图像任务：输出写到 outputPath；检测任务则写框到该路径的 JSON。</summary>
    public async Task<PluginRunResult> RunTaskAsync(
        PluginTask task, string inputPath, string outputPath, string? maskPath,
        double strength, CancellationToken ct = default)
    {
        try
        {
            var reply = await CallAsync(w =>
            {
                w.WriteString("cmd", "run");
                w.WriteString("task", task.ToString().ToLowerInvariant());
                w.WriteString("input", inputPath);
                w.WriteString("output", outputPath);
                if (!string.IsNullOrEmpty(maskPath)) w.WriteString("mask", maskPath);
                w.WriteNumber("strength", strength);
            }, null, ct).ConfigureAwait(false);

            return reply.Ok && File.Exists(outputPath)
                ? new PluginRunResult { Ok = true, OutputPath = outputPath }
                : new PluginRunResult
                {
                    Ok = false,
                    Message = reply.Message.Length > 0 ? reply.Message :
                              File.Exists(outputPath) ? "" : "插件未生成输出文件",
                };
        }
        catch (OperationCanceledException)
        {
            return new PluginRunResult { Ok = false, Message = "已取消" };
        }
        catch (Exception ex)
        {
            return new PluginRunResult { Ok = false, Message = ex.Message };
        }
    }

    /// <summary>相似图索引：returns 终态 done（含 indexed/dim/ms），progress 逐张回调。</summary>
    public Task<Reply> IndexAsync(string model, string cache, int size, IReadOnlyList<string> files,
        Action<Reply>? onProgress, CancellationToken ct)
        => CallAsync(w =>
        {
            w.WriteString("cmd", "index");
            w.WriteString("model", model);
            w.WriteString("cache", cache);
            w.WriteNumber("size", size);
            w.WriteStartArray("files");
            foreach (var f in files) w.WriteStringValue(f);
            w.WriteEndArray();
        }, onProgress, ct);

    /// <summary>相似图查询：returns done + results。</summary>
    public Task<Reply> QueryAsync(string model, string cache, string input, int top, int size, CancellationToken ct)
        => CallAsync(w =>
        {
            w.WriteString("cmd", "query");
            w.WriteString("model", model);
            w.WriteString("cache", cache);
            w.WriteString("input", input);
            w.WriteNumber("top", top);
            w.WriteNumber("size", size);
        }, null, ct);

    // ==================== 行协议核心 ====================

    /// <summary>写一行请求，读 progress×N 直到终态（done / error）。</summary>
    private async Task<Reply> CallAsync(Action<Utf8JsonWriter> body, Action<Reply>? onProgress, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));   // 大图 GFPGAN 可能跑几十秒

        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            EnsureStarted(timeout.Token);
            var proc = _proc ?? throw new InvalidOperationException("插件进程未启动");

            var id = ++_nextId;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("id", id);
                body(w);
                w.WriteEndObject();
            }
            await proc.StandardInput.WriteLineAsync(Encoding.UTF8.GetString(ms.ToArray()).AsMemory(), timeout.Token)
                .ConfigureAwait(false);
            await proc.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);

            while (true)
            {
                var line = await ReadLineAsync(timeout.Token).ConfigureAwait(false);
                var reply = Parse(line);
                if (reply.Event == "progress") { onProgress?.Invoke(reply); continue; }
                if (reply.Event == "error" || !reply.Ok && reply.Event != "done")
                    throw new InvalidOperationException(reply.Message.Length > 0 ? reply.Message : "插件返回错误");
                if (!reply.Ok && reply.Message.Length > 0)
                    throw new InvalidOperationException(reply.Message);
                return reply;
            }
        }
        catch (OperationCanceledException)
        {
            Kill();   // 取消后协议里可能留着半截响应，重建进程最干净
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureStarted(CancellationToken ct)
    {
        if (_proc is { HasExited: false }) return;
        Kill();

        var exe = PluginManager.FindAvailable(null, PluginTask.Ocr)?.ExecutablePath
                  ?? PluginManager.FindAvailable(null, PluginTask.Embed)?.ExecutablePath;
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            throw new FileNotFoundException("未找到统一视觉插件（tools/plugins/vision/plugin.json）", exe);
        _exePath = exe;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        _proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动视觉插件进程");
        lock (_stderr) _stderr.Clear();
        _proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (_stderr) { if (_stderr.Length < 4000) _stderr.AppendLine(e.Data); }
        };
        _proc.BeginErrorReadLine();
    }

    private async Task<string> ReadLineAsync(CancellationToken ct)
    {
        var proc = _proc ?? throw new InvalidOperationException("插件进程未启动");
        var line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
        if (line != null) return line;

        string detail;
        lock (_stderr) detail = _stderr.ToString().Trim();
        Kill();
        throw new InvalidOperationException(
            "视觉插件意外退出" + (detail.Length > 0 ? "：" + Trim(detail) : "（无输出）"));
    }

    private static string Trim(string s) => s.Length <= 400 ? s : s[..400] + "…";

    private static Reply Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line[0] != '{') return new Reply();
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;

            string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";
            int Int(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number &&
                                    v.TryGetInt32(out var i) ? i : 0;
            long Long(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number &&
                                      v.TryGetInt64(out var i) ? i : 0;
            bool Bool(string name, bool fallback = false) =>
                root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? v.GetBoolean() : fallback;

            var results = new List<SimilarHit>();
            if (root.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var item in arr.EnumerateArray())
                {
                    var path = item.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                    var score = item.TryGetProperty("score", out var sc) && sc.TryGetDouble(out var d) ? d : 0;
                    if (path.Length > 0) results.Add(new SimilarHit { Path = path, Score = score });
                }

            return new Reply
            {
                Event = Str("event"),
                Ok = Bool("ok", true),   // 缺 ok 视为成功（插件对纯 progress 行会省略）
                Message = Str("message"),
                Text = Str("text"),
                Output = Str("output"),
                Done = Int("done"),
                Total = Int("total"),
                Indexed = Int("indexed"),
                Dim = Int("dim"),
                Ms = Long("ms"),
                Results = results,
            };
        }
        catch (JsonException)
        {
            return new Reply();   // 第三方库日志行忽略
        }
    }

    private void Kill()
    {
        var p = _proc;
        _proc = null;
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(true); } catch { }
        try { p.Dispose(); } catch { }
    }

    public void Dispose()
    {
        try
        {
            if (_proc is { HasExited: false })
            {
                _proc.StandardInput.WriteLine("{\"cmd\":\"quit\"}");
                _proc.StandardInput.Flush();
                if (!_proc.WaitForExit(1500)) Kill();
            }
        }
        catch { }
        finally { Kill(); }
        _gate.Dispose();
    }
}
