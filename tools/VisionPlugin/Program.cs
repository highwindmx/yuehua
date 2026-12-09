using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Yuehua.VisionPlugin;

/// <summary>
/// 阅画统一视觉插件（常驻进程）。
///
/// 行协议：stdin 每行一条 JSON 请求，stdout 每行一条 JSON 响应；进程常驻，模型按需懒加载。
/// 三种历史协议（AI 单次 JSON / Embed 常驻行协议 / OCR 参数式）在此统一。
/// 新增功能 = 加一个 cmd/task 分支，主程序加一个调用方法，无需新建 exe 或插件目录。
///
/// 命令：
///   ping                                     → pong（握手 / 探活）
///   run   task/input/output/mask/model/…     → 修图与检测任务，输出写到 output
///   ocr   input                              → text（识别文本）
///   index model/cache/size/files             → progress×N + done（相似图索引，带缓存）
///   query model/cache/input/top              → done + results（相似图查询）
///   quit                                     → bye 后退出
/// 诊断（不进主协议）：--inspect / --models / --bench &lt;model&gt; &lt;image&gt; [size]
/// </summary>
internal static class Program
{
    private const int ProtocolVersion = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private static Embedder? _embedder;
    private static readonly object WriteLock = new();

    private static int Main(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);

        // ---- 诊断入口（命令行参数，不进常驻协议）----
        if (args.Length > 0 && args[0] == "--inspect") return ModelInspector.Run();
        if (args.Length > 0 && args[0] == "--models") return ModelCheck.Run();
        if (args.Length >= 3 && args[0] == "--bench")
            return Bench(args[1], args[2], args.Length > 3 && int.TryParse(args[3], out var s) ? s : Embedder.DefaultSize);

        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            line = line.TrimStart('\uFEFF').Trim();
            if (line.Length == 0) continue;
            if (!Handle(line)) break;
        }
        _embedder?.Dispose();
        return 0;
    }

    /// <summary>处理一行请求；返回 false 表示收到 quit，应退出循环。</summary>
    private static bool Handle(string line)
    {
        Request req;
        try
        {
            req = JsonSerializer.Deserialize<Request>(line, JsonOptions)
                  ?? throw new ArgumentException("请求为空");
        }
        catch (JsonException ex)
        {
            Write(new Response { Ok = false, Event = "error", Message = "请求不是合法 JSON：" + ex.Message });
            return true;
        }

        var cmd = (req.Cmd ?? "").Trim().ToLowerInvariant();
        try
        {
            switch (cmd)
            {
                case "ping":
                    Write(new Response { Id = req.Id, Ok = true, Event = "pong", Version = ProtocolVersion });
                    return true;

                case "run":
                    RunImageTask(req);
                    return true;

                case "ocr":
                    var text = OcrTask.Run(Require(req.Input, "input"));
                    Write(new Response { Id = req.Id, Ok = true, Event = "done", Text = text });
                    return true;

                case "index":
                    DoIndex(req);
                    return true;

                case "query":
                    DoQuery(req);
                    return true;

                case "quit":
                    Write(new Response { Id = req.Id, Ok = true, Event = "bye" });
                    return false;

                case "inspect":
                    Write(new Response { Id = req.Id, Ok = true, Event = "done", Text = "见 stderr" });
                    ModelInspector.Run();
                    return true;

                default:
                    throw new ArgumentException($"未知 cmd：{cmd}");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[{cmd}] {ex}");
            Write(new Response { Id = req.Id, Ok = false, Event = "error", Message = ex.Message });
            return true;   // 单条失败不杀进程，后续请求继续
        }
    }

    // ==================== 修图 / 检测 ====================

    private static void RunImageTask(Request req)
    {
        var task = (req.Task ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(req.Input) || !File.Exists(req.Input))
            throw new FileNotFoundException($"输入图片不存在：{req.Input}");
        if (string.IsNullOrWhiteSpace(req.Output))
            throw new ArgumentException("缺少 output");

        switch (task)
        {
            case "inpaint":  InpaintTask.Run(req); break;
            case "upscale":  UpscaleTask.Run(req); break;
            case "restore":  RestoreTask.Run(req); break;
            case "detectfaces":  DetectTask.RunFaces(req); break;
            case "detectplates": DetectTask.RunPlates(req); break;
            default: throw new ArgumentException($"未知 task：{task}");
        }
        Write(new Response { Id = req.Id, Ok = true, Event = "done", Output = req.Output });
    }

    // ==================== 相似图：索引 + 查询 ====================

    private static void DoIndex(Request req)
    {
        var model = Require(req.Model, "model");
        var cache = Require(req.Cache, "cache");
        var size = req.Size ?? Embedder.DefaultSize;
        var files = req.Files ?? Array.Empty<string>();

        var emb = GetEmbedder(model, size);
        var store = IndexStore.Load(cache, emb.Tag, emb.Dim);

        int reused = 0, computed = 0, skipped = 0;
        var sw = Stopwatch.StartNew();
        foreach (var f in files)
        {
            try
            {
                var fi = new FileInfo(f);
                if (!fi.Exists) skipped++;
                else if (store.TryGet(fi.FullName, fi.LastWriteTimeUtc.Ticks, fi.Length, out _)) reused++;
                else
                {
                    var vec = emb.Embed(fi.FullName);
                    store.Put(fi.FullName, fi.LastWriteTimeUtc.Ticks, fi.Length, vec);
                    computed++;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[skip] {f}: {ex.Message}");
                skipped++;
            }
            Write(new Response
            {
                Id = req.Id, Event = "progress", Done = reused + computed + skipped, Total = files.Length,
                Computed = computed, Reused = reused, Skipped = skipped, Path = f,
            });
        }

        store.Save(cache);
        Write(new Response
        {
            Id = req.Id, Ok = true, Event = "done", Indexed = computed, Reused = reused, Skipped = skipped,
            Total = files.Length, Dim = emb.Dim, Size = emb.Size, Ms = sw.ElapsedMilliseconds, Cache = cache,
        });
    }

    private static void DoQuery(Request req)
    {
        var model = Require(req.Model, "model");
        var cache = Require(req.Cache, "cache");
        var input = Path.GetFullPath(Require(req.Input, "input"));
        var size = req.Size ?? Embedder.DefaultSize;
        var top = Math.Clamp(req.Top ?? 60, 1, 5000);

        var emb = GetEmbedder(model, size);
        var store = IndexStore.Load(cache, emb.Tag, emb.Dim);

        var sw = Stopwatch.StartNew();
        var q = emb.Embed(input);
        var scored = new List<(string Path, float Score)>(store.Count);
        foreach (var (path, vec) in store.Items())
        {
            if (string.Equals(path, input, StringComparison.OrdinalIgnoreCase)) continue;
            double dot = 0;
            var n = Math.Min(q.Length, vec.Length);
            for (var i = 0; i < n; i++) dot += q[i] * vec[i];
            scored.Add((path, (float)dot));
        }
        scored.Sort((a, b) => b.Score.CompareTo(a.Score));

        Write(new Response
        {
            Id = req.Id, Ok = true, Event = "done", Indexed = store.Count, Dim = emb.Dim,
            Ms = sw.ElapsedMilliseconds,
            Results = scored.Take(top).Select(h => new Hit { Path = h.Path, Score = Math.Round(h.Score, 4) }).ToArray(),
        });
    }

    /// <summary>模型/尺寸不变就复用已加载的 embedder —— 第二次查询毫秒级。</summary>
    private static Embedder GetEmbedder(string model, int size)
    {
        var full = Path.GetFullPath(model);
        if (_embedder != null &&
            string.Equals(_embedder.ModelPath, full, StringComparison.OrdinalIgnoreCase) &&
            _embedder.Size == size)
            return _embedder;
        _embedder?.Dispose();
        _embedder = new Embedder(full, size);
        return _embedder;
    }

    // ==================== 基准（诊断） ====================

    private static int Bench(string model, string image, int size)
    {
        try
        {
            var emb = new Embedder(model, size);
            emb.Embed(image);
            const int rounds = 5;
            var sw = Stopwatch.StartNew();
            float[]? v = null;
            for (var i = 0; i < rounds; i++) v = emb.Embed(image);
            sw.Stop();
            var ms = sw.Elapsed.TotalMilliseconds / rounds;
            Write(new Response
            {
                Ok = true,
                Message = $"size={emb.Size} dim={emb.Dim} avg={Math.Round(ms, 1)}ms/张 " +
                          $"100张≈{Math.Round(ms * 100 / 1000, 1)}s norm={(v == null ? 0 : Math.Round(Math.Sqrt(v.Sum(x => (double)x * x)), 4))}",
            });
            emb.Dispose();
            return 0;
        }
        catch (Exception ex)
        {
            Write(new Response { Ok = false, Event = "error", Message = ex.Message });
            return 5;
        }
    }

    // ==================== 工具 ====================

    /// <summary>统一写一行 JSON；带锁，避免进度与结果交错。缺字段不序列化，保持报文精简。</summary>
    private static void Write(Response payload)
    {
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        });
        lock (WriteLock)
        {
            Console.Out.WriteLine(json);
            Console.Out.Flush();
        }
    }

    private static string Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"缺少参数：{name}");
        return value;
    }
}
