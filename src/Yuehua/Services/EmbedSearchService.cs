using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Yuehua.Models;
using Yuehua.ViewModels;

namespace Yuehua.Services;

/// <summary>一条相似图结果（Path = 绝对路径，Score = 余弦相似度 0..1）。</summary>
public sealed class SimilarHit
{
    public string Path { get; init; } = "";
    public double Score { get; init; }
}

/// <summary>索引 / 查询进度。</summary>
public sealed class EmbedProgress
{
    public int Done { get; init; }
    public int Total { get; init; }
    public bool Indexing { get; init; }
}

/// <summary>一次检索的完整结果（含索引规模与耗时，便于在状态栏交代清楚）。</summary>
public sealed class SimilarSearchResult
{
    public List<SimilarHit> Hits { get; init; } = new();
    public int Indexed { get; init; }
    public bool Truncated { get; init; }
    public long ElapsedMs { get; init; }
}

/// <summary>
/// 本地相似图检索（统一视觉插件 yuehua-vision.exe，DINOv2 ViT-S/14）。
///
/// 索引 / 查询都走 VisionClient 的常驻行协议 —— 模型只加载一次，第二次检索秒开。
/// 目录枚举放后台线程，慢盘上不卡界面；索引缓存在 %LOCALAPPDATA%\Yuehua\embed\，
/// 用户图片目录里不会多出任何文件。
/// </summary>
public sealed class EmbedSearchService
{
    /// <summary>查询返回的最大条数（面板与底栏都按这个量级展示）。</summary>
    public const int MaxResults = 120;
    private const int EmbedSize = 224;

    private readonly string _modelPath;

    /// <summary>插件 + 模型都就位才返回实例；否则返回 null（调用方提示安装方式）。</summary>
    public static EmbedSearchService? Create()
    {
        var manifest = PluginManager.FindAvailable(null, PluginTask.Embed);
        if (manifest == null) return null;
        var model = PluginManager.ResolveModelPath(manifest, "dinov2_vits14.onnx", "dinov2_small.onnx");
        return model == null ? null : new EmbedSearchService(model);
    }

    private EmbedSearchService(string modelPath) => _modelPath = modelPath;

    public string ModelName => Path.GetFileName(_modelPath);

    /// <summary>特征索引缓存路径：按目录绝对路径取哈希，落在 LOCALAPPDATA 下。</summary>
    public static string CachePathFor(string folder)
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Yuehua", "embed");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToLowerInvariant())))[..16];
        return Path.Combine(root, key + ".yhei");
    }

    /// <summary>
    /// 索引目录内（可选含子目录）的全部图片，再以 queryPath 为查询图按相似度倒序返回。
    /// progress 先报索引进度（Indexing = true）；结果不含查询图自身。
    /// </summary>
    public async Task<SimilarSearchResult> SearchAsync(
        string queryPath, string folder, bool recursive, int top,
        IProgress<EmbedProgress>? progress, CancellationToken ct)
    {
        var (files, truncated) = await Task.Run(() =>
        {
            var list = MainViewModel.ScanImageFiles(folder, recursive, out var cut);
            return (list, cut);
        }, ct).ConfigureAwait(false);
        if (files.Count == 0) return new SimilarSearchResult { Truncated = truncated };

        var cache = CachePathFor(folder);
        var total = files.Count;
        var sw = Stopwatch.StartNew();
        var client = VisionClient.Instance;

        // ---- 1. 索引（命中缓存的图秒过，但逐张回报进度）----
        var indexed = await client.IndexAsync(_modelPath, cache, EmbedSize, files, r =>
        {
            progress?.Report(new EmbedProgress
            {
                Done = r.Done,
                Total = r.Total > 0 ? r.Total : total,
                Indexing = true,
            });
        }, ct).ConfigureAwait(false);

        // ---- 2. 查询 ----
        var hit = await client.QueryAsync(_modelPath, cache, queryPath, top, EmbedSize, ct).ConfigureAwait(false);

        return new SimilarSearchResult
        {
            Hits = hit.Results,
            Indexed = hit.Indexed > 0 ? hit.Indexed : indexed.Indexed > 0 ? indexed.Indexed : total,
            Truncated = truncated,
            ElapsedMs = sw.ElapsedMilliseconds,
        };
    }
}
