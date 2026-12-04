using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Yuehua.Services;

/// <summary>以图搜图引擎。</summary>
public enum ImageSearchEngine
{
    GoogleLens, // 上传图片到 lens.google.com/v3/upload 后打开结果页
    Bing,       // 上传图片到 Bing 视觉搜索页后打开结果页
}

/// <summary>
/// 以图搜图：把本地图片上传到所选引擎，拿到结果页 URL 后用系统浏览器打开。
/// 全程不引入额外 NuGet 依赖，主程序保持干净发布。失败时回退到引擎主页让用户手动拖图。
/// </summary>
public static class ImageSearchService
{
    private const string LensUploadUrl = "https://lens.google.com/v3/upload?hl=zh-CN";
    private const string LensHomeUrl = "https://lens.google.com/";
    private const string BingUploadUrl = "https://www.bing.com/images/searchbyimage/upload";
    private const string BingHomeUrl = "https://www.bing.com/visualsearch";

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>上传图片并打开结果页。返回给用户看的状态文本。</summary>
    public static async Task<string> SearchAsync(string path, ImageSearchEngine engine)
        => engine == ImageSearchEngine.Bing
            ? await SearchBingAsync(path)
            : await SearchLensAsync(path);

    // ---------- Google Lens ----------
    private static async Task<string> SearchLensAsync(string path)
    {
        if (!File.Exists(path)) return "以图搜图失败：当前图片不存在";
        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new ByteArrayContent(await File.ReadAllBytesAsync(path)),
                "encoded_image", Path.GetFileName(path));

            using var resp = await Client.PostAsync(LensUploadUrl, content);
            var url = resp.RequestMessage?.RequestUri?.ToString();

            // Lens 上传成功会 302 到结果页；HttpClient 默认跟随重定向。
            // 若最终 URI 仍是 upload 端点，再从响应体里找结果链接。
            if (string.IsNullOrEmpty(url) || url.Contains("/v3/upload"))
            {
                var html = await resp.Content.ReadAsStringAsync();
                url = ExtractLensResultUrl(html);
            }
            if (string.IsNullOrEmpty(url) || url.Contains("/v3/upload"))
            {
                OpenBrowser(LensHomeUrl);
                return "Google Lens 上传未返回有效结果页，已打开主页，请手动拖入图片";
            }

            OpenBrowser(url);
            return $"已在浏览器打开 Google Lens 结果：{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            OpenBrowser(LensHomeUrl);
            return $"Google Lens 上传失败（{ex.Message}），已打开主页，请手动拖入图片";
        }
    }

    /// <summary>从 Lens 响应 HTML 里挖出结果页 URL（形如 /search?p=... 或 lens.google.com/uploadbyurl?url=...）。</summary>
    private static string? ExtractLensResultUrl(string html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        // 优先匹配绝对 URL（Google 结果页常写进 window.location / <a href>）
        foreach (var pattern in new[]
        {
            @"https://lens\.google\.com/[^\s""'<>]*uploadbyurl[^\s""'<>]*,",
            @"https://lens\.google\.com/[^\s""'<>]*\?p=[^\s""'<>]*,",
            @"https://www\.google\.com/search\?[^\s""'<>]*,",
        })
        {
            var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
            if (m.Success) return m.Value.TrimEnd(',');
        }
        // 相对路径 /search?p=... → 补域名
        var rel = Regex.Match(html, @"(/search\?[^\s""'<>]*)", RegexOptions.IgnoreCase);
        if (rel.Success) return "https://lens.google.com" + rel.Value.TrimEnd(',');
        return null;
    }

    // ---------- Bing Visual Search ----------
    private static async Task<string> SearchBingAsync(string path)
    {
        if (!File.Exists(path)) return "以图搜图失败：当前图片不存在";
        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(""), "imgurl");
            content.Add(new StringContent("sbi"), "cbir");
            content.Add(new ByteArrayContent(await File.ReadAllBytesAsync(path)),
                "imageBin", Path.GetFileName(path));

            using var resp = await Client.PostAsync(BingUploadUrl, content);
            var url = resp.RequestMessage?.RequestUri?.ToString();
            if (string.IsNullOrEmpty(url) || url.Contains("/searchbyimage/upload") || !url.Contains("bing.com"))
            {
                var html = await resp.Content.ReadAsStringAsync();
                url = ExtractBingResultUrl(html);
            }
            if (string.IsNullOrEmpty(url) || !url.Contains("bing.com") || url.Contains("/searchbyimage/upload"))
            {
                OpenBrowser(BingHomeUrl);
                return "Bing 上传未返回有效结果页，已打开视觉搜索页，请手动拖入图片";
            }

            OpenBrowser(url);
            return $"已在浏览器打开 Bing 视觉搜索结果：{Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            OpenBrowser(BingHomeUrl);
            return $"Bing 上传失败（{ex.Message}），已打开视觉搜索页，请手动拖入图片";
        }
    }

    private static string? ExtractBingResultUrl(string html)
    {
        if (string.IsNullOrEmpty(html)) return null;
        var m = Regex.Match(html, @"https://www\.bing\.com/images/search\?[^\s""'<>]*,", RegexOptions.IgnoreCase);
        if (m.Success) return m.Value.TrimEnd(',');
        m = Regex.Match(html, @"(/images/search\?[^\s""'<>]*)", RegexOptions.IgnoreCase);
        if (m.Success) return "https://www.bing.com" + m.Value.TrimEnd(',');
        return null;
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // 无默认浏览器时不阻塞主流程
        }
    }
}
