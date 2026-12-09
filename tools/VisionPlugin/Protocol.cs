using System.Text.Json.Serialization;

namespace Yuehua.VisionPlugin;

/// <summary>
/// 统一行协议请求：stdin 每行一条 JSON。
/// 一条连接承载全部任务（OCR / 修图 / 检测 / 相似图），cmd 决定分派，task 决定具体模型。
/// 新增功能只需加一个 cmd/task 分支，无需新增 exe 或新协议。
/// </summary>
internal sealed class Request
{
    [JsonPropertyName("id")] public int Id { get; set; }
    /// <summary>ping / run / ocr / index / query / quit / inspect / bench</summary>
    [JsonPropertyName("cmd")] public string? Cmd { get; set; }
    /// <summary>run 时的具体任务：inpaint/upscale/restore/detectfaces/detectplates</summary>
    [JsonPropertyName("task")] public string? Task { get; set; }

    [JsonPropertyName("input")] public string? Input { get; set; }
    [JsonPropertyName("output")] public string? Output { get; set; }
    [JsonPropertyName("mask")] public string? Mask { get; set; }
    [JsonPropertyName("model")] public string? Model { get; set; }
    [JsonPropertyName("strength")] public float? Strength { get; set; }

    // embed index/query
    [JsonPropertyName("cache")] public string? Cache { get; set; }
    [JsonPropertyName("size")] public int? Size { get; set; }
    [JsonPropertyName("top")] public int? Top { get; set; }
    [JsonPropertyName("files")] public string[]? Files { get; set; }

    public float StrengthValue => Strength ?? 0.8f;
}

/// <summary>统一响应：stdout 每行一条 JSON，id 回显请求序号。</summary>
internal sealed class Response
{
    [JsonPropertyName("id")] public int Id { get; init; }
    [JsonPropertyName("ok")] public bool? Ok { get; init; }
    /// <summary>pong / done / progress / error / bye</summary>
    [JsonPropertyName("event")] public string Event { get; init; } = "done";
    [JsonPropertyName("message")] public string? Message { get; init; }
    [JsonPropertyName("text")] public string? Text { get; init; }
    [JsonPropertyName("output")] public string? Output { get; init; }
    [JsonPropertyName("version")] public int? Version { get; init; }

    // 进度
    [JsonPropertyName("done")] public int? Done { get; init; }
    [JsonPropertyName("total")] public int? Total { get; init; }
    [JsonPropertyName("reused")] public int? Reused { get; init; }
    [JsonPropertyName("computed")] public int? Computed { get; init; }
    [JsonPropertyName("skipped")] public int? Skipped { get; init; }
    [JsonPropertyName("path")] public string? Path { get; init; }

    // embed 结果
    [JsonPropertyName("indexed")] public int? Indexed { get; init; }
    [JsonPropertyName("dim")] public int? Dim { get; init; }
    [JsonPropertyName("size")] public int? Size { get; init; }
    [JsonPropertyName("ms")] public long? Ms { get; init; }
    [JsonPropertyName("cache")] public string? Cache { get; init; }
    [JsonPropertyName("results")] public Hit[]? Results { get; init; }
}

internal sealed class Hit
{
    [JsonPropertyName("path")] public string Path { get; init; } = "";
    [JsonPropertyName("score")] public double Score { get; init; }
}

/// <summary>检测框，坐标均为原图像素。</summary>
internal sealed class DetectionBox
{
    public int X { get; init; }
    public int Y { get; init; }
    public int W { get; init; }
    public int H { get; init; }
    public double Score { get; init; }
}
