using Microsoft.ML.OnnxRuntime;

namespace Yuehua.VisionPlugin;

/// <summary>ONNX 会话创建、模型路径解析与元数据输出。</summary>
internal static class OnnxUtil
{
    /// <summary>创建 CPU 会话并把自己的输入/输出名与形状打到 stderr，便于排查模型版本差异。</summary>
    public static InferenceSession CreateSession(string modelPath, string tag)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"缺少模型文件：{modelPath}");

        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount),
        };

        var session = new InferenceSession(modelPath, options);
        Console.Error.WriteLine($"[{tag}] {Path.GetFileName(modelPath)}");
        foreach (var kv in session.InputMetadata)
            Console.Error.WriteLine($"  in  {kv.Key} [{string.Join(",", kv.Value.Dimensions)}] {kv.Value.ElementType.Name}");
        foreach (var kv in session.OutputMetadata)
            Console.Error.WriteLine($"  out {kv.Key} [{string.Join(",", kv.Value.Dimensions)}] {kv.Value.ElementType.Name}");
        return session;
    }

    /// <summary>按关键字挑选输入名：先找完全相等的，再找包含的，最后退回第一个。</summary>
    public static string PickInput(InferenceSession session, params string[] keywords)
    {
        foreach (string name in session.InputMetadata.Keys)
            foreach (string kw in keywords)
                if (string.Equals(name, kw, StringComparison.OrdinalIgnoreCase))
                    return name;

        foreach (string name in session.InputMetadata.Keys)
            foreach (string kw in keywords)
                if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    return name;

        return session.InputMetadata.Keys.First();
    }

    /// <summary>按关键字挑选输出名，逻辑同 PickInput。</summary>
    public static string PickOutput(InferenceSession session, params string[] keywords)
    {
        foreach (string name in session.OutputMetadata.Keys)
            foreach (string kw in keywords)
                if (string.Equals(name, kw, StringComparison.OrdinalIgnoreCase))
                    return name;

        foreach (string name in session.OutputMetadata.Keys)
            foreach (string kw in keywords)
                if (name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    return name;

        return session.OutputMetadata.Keys.First();
    }
}

/// <summary>
/// 模型查找。按以下顺序，任一处命中即用：
///   1. 请求里的 model 绝对路径（主程序显式指定）
///   2. 从 exe 向上逐级找 tools/plugins/models/（平铺或一层任务子目录）
///   3. exe 同级 models/（平铺或一层任务子目录）——便于「exe + models 一起拷」的便携分发
///   4. 源码树 tools/VisionPlugin/models/（开发期）
/// 找不到时抛出的错误会列出所有搜索过的位置，便于用户对照放置。
/// </summary>
internal static class ModelResolver
{
    private const string ToolFolder = "VisionPlugin";

    public static string Resolve(string? explicitPath, string fileName)
    {
        string? found = TryResolve(explicitPath, fileName);
        if (found != null) return found;

        var tried = CandidatePaths(fileName);
        throw new FileNotFoundException(
            $"缺少模型文件：{fileName}\n" +
            "已查找以下位置：\n  " + string.Join("\n  ", tried) +
            "\n请把模型放到上述任一位置（推荐 tools/plugins/models/<任务>/），" +
            "或运行 tools/fetch-models.ps1 自动下载。");
    }

    public static string? TryResolve(string? explicitPath, string fileName)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            string p = Path.GetFullPath(explicitPath);
            if (!File.Exists(p))
                throw new FileNotFoundException($"指定的模型不存在：{p}");
            return p;
        }

        foreach (var dir in SearchRoots())
        {
            string? hit = FindIn(dir, fileName);
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>列出该文件名的所有候选位置（报错提示与自检复用）。</summary>
    public static IReadOnlyList<string> CandidatePaths(string fileName)
    {
        var list = new List<string>();
        foreach (var dir in SearchRoots())
        {
            list.Add(Path.Combine(dir, fileName));
            list.Add(Path.Combine(dir, "<任务>", fileName));
        }
        return list;
    }

    /// <summary>待搜索的 models 根目录（去重，按优先级）。</summary>
    private static IEnumerable<string> SearchRoots()
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;
            var full = Path.GetFullPath(path);
            if (seen.Add(full)) roots.Add(full);
        }

        // 共享树：从 exe 向上找 tools/plugins/models
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            Add(Path.Combine(dir.FullName, "tools", "plugins", "models"));

        // 便携布局：exe 同级 models
        Add(Path.Combine(AppContext.BaseDirectory, "models"));

        // 源码树
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            Add(Path.Combine(dir.FullName, "tools", ToolFolder, "models"));

        return roots.Where(Directory.Exists);
    }

    /// <summary>在根目录下找文件名：先平铺，再查一层子目录（任务目录）。</summary>
    private static string? FindIn(string root, string fileName)
    {
        string direct = Path.Combine(root, fileName);
        if (File.Exists(direct)) return direct;

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(root))
            {
                string candidate = Path.Combine(sub, fileName);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch { /* 无权限目录忽略 */ }
        return null;
    }
}
