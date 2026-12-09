using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace Yuehua.VisionPlugin;

/// <summary>
/// DINOv2 ViT-S/14 图像编码器：把一张图片变成 384 维单位向量。
///
/// 预处理沿用 DINOv2 官方评估口径：短边缩到 size×1.15 → 居中裁 size×size →
/// 按 ImageNet 均值方差归一化 → NCHW。相似度用余弦（向量已归一化，点积即余弦）。
/// </summary>
internal sealed class Embedder : IDisposable
{
    /// <summary>默认输入边长。DINOv2 的 patch 为 14，224 正好 16×16 个 token，速度与精度平衡点。</summary>
    public const int DefaultSize = 224;

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string _outputName;
    private readonly int _size;

    public string ModelPath { get; }
    public int Dim { get; }
    /// <summary>实际输入边长（模型写死时以模型为准）。</summary>
    public int Size => _size;
    /// <summary>缓存校验用标签：模型文件名 + 字节数 + 输入边长的组合。</summary>
    public string Tag { get; }

    public Embedder(string modelPath, int requestedSize)
    {
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"缺少模型文件：{modelPath}");

        ModelPath = Path.GetFullPath(modelPath);
        _session = new InferenceSession(ModelPath, new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount),
        });

        _inputName = PickName(_session.InputMetadata.Keys, "pixel_values", "image", "input");
        // DINOv2 的原生导出通常带 last_hidden_state；部分导出会多给一个 pooler_output，
        // 后者就是 CLS 过一个 LayerNorm，做检索更稳，优先用它。
        _outputName = PickName(_session.OutputMetadata.Keys, "pooler_output", "last_hidden_state", "embedding");

        // 模型若把 H/W 写死，就以模型为准；动态轴则用调用方给的长边
        var inDims = _session.InputMetadata[_inputName].Dimensions;
        var fixedH = inDims.Length == 4 && inDims[2] > 0 ? inDims[2] : 0;
        _size = fixedH > 0 ? fixedH : Math.Clamp(requestedSize, 98, 1024);

        var outDims = _session.OutputMetadata[_outputName].Dimensions;
        Dim = outDims.Length > 0 && outDims[^1] > 0 ? outDims[^1] : 384;

        Tag = $"{Path.GetFileName(ModelPath)}:{new FileInfo(ModelPath).Length}:{_size}";
        Console.Error.WriteLine($"[dinov2] {Path.GetFileName(ModelPath)} size={_size} dim={Dim} in={_inputName} out={_outputName}");
    }

    private static string PickName(IEnumerable<string> names, params string[] keywords)
    {
        var list = names.ToList();
        foreach (var kw in keywords)
            foreach (var n in list)
                if (string.Equals(n, kw, StringComparison.OrdinalIgnoreCase)) return n;
        foreach (var kw in keywords)
            foreach (var n in list)
                if (n.Contains(kw, StringComparison.OrdinalIgnoreCase)) return n;
        return list[0];
    }

    /// <summary>读图 → 归一化向量（长度为 1）。</summary>
    public float[] Embed(string imagePath)
    {
        using var src = ReadColor(imagePath);
        var tensor = Preprocess(src);

        using var results = _session.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor(_inputName, tensor),
        });
        var output = results.First(r => r.Name == _outputName).AsTensor<float>();

        // ★ 先整体拷到托管数组再切片：DenseTensor.Buffer 是 Memory<float>，
        //   直接对临时 Span 取值会在 Run 的结果释放后失效。
        var raw = output is DenseTensor<float> dense
            ? dense.Buffer.Span.ToArray()
            : output.ToArray();

        var vec = new float[Dim];
        // 3 维输出 [1, tokens, dim] → 取第 0 个 token（CLS）；2 维 [1, dim] 直接就是特征
        var take = output.Dimensions.Length == 3
            ? Math.Min(Dim, (int)output.Dimensions[2])
            : Math.Min(Dim, raw.Length);
        Array.Copy(raw, vec, take);

        // L2 归一化：之后点积即余弦相似度
        double sum = 0;
        foreach (var v in vec) sum += v * v;
        var norm = Math.Sqrt(sum);
        if (norm > 1e-8)
            for (var i = 0; i < vec.Length; i++) vec[i] = (float)(vec[i] / norm);
        return vec;
    }

    private DenseTensor<float> Preprocess(Mat src)
    {
        var shortSide = (int)Math.Round(_size * 1.15);
        var scale = (double)shortSide / Math.Min(src.Cols, src.Rows);
        var nw = Math.Max(_size, (int)Math.Round(src.Cols * scale));
        var nh = Math.Max(_size, (int)Math.Round(src.Rows * scale));

        using var resized = new Mat();
        // 缩小时用 Area（抗锯齿、接近平均池化），放大时用 Cubic
        var interp = nw < src.Cols ? InterpolationFlags.Area : InterpolationFlags.Cubic;
        Cv2.Resize(src, resized, new Size(nw, nh), 0, 0, interp);

        var x0 = (nw - _size) / 2;
        var y0 = (nh - _size) / 2;
        using var crop = new Mat(resized, new Rect(x0, y0, _size, _size));

        using var f32 = new Mat();
        crop.ConvertTo(f32, MatType.CV_32FC3, 1.0 / 255.0);
        f32.GetArray(out Vec3f[] px);

        var tensor = new DenseTensor<float>(new[] { 1, 3, _size, _size });
        var span = tensor.Buffer.Span;
        var plane = _size * _size;
        const float mr = 0.485f, mg = 0.456f, mb = 0.406f;
        const float sr = 0.229f, sg = 0.224f, sb = 0.225f;

        for (var i = 0; i < plane; i++)
        {
            var p = px[i];
            span[i] = (p.Item2 - mr) / sr;              // R
            span[plane + i] = (p.Item1 - mg) / sg;      // G
            span[2 * plane + i] = (p.Item0 - mb) / sb;  // B
        }
        return tensor;
    }

    /// <summary>用 File.ReadAllBytes + ImDecode 规避 OpenCV 对中文路径的兼容问题。</summary>
    private static Mat ReadColor(string path)
    {
        var mat = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
        if (mat.Empty())
        {
            mat.Dispose();
            throw new InvalidDataException($"无法解码图片：{path}");
        }
        return mat;
    }

    public void Dispose() => _session.Dispose();
}
