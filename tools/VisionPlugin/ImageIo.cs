using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace Yuehua.VisionPlugin;

/// <summary>图片与张量互转、中文路径读写、羽化融合等通用工具。</summary>
internal static class ImageIo
{
    /// <summary>读成 3 通道 BGR。用 File.ReadAllBytes + ImDecode 规避 OpenCV 对中文路径的兼容问题。</summary>
    public static Mat ReadColor(string path)
    {
        var mat = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Color);
        if (mat.Empty())
        {
            mat.Dispose();
            throw new InvalidDataException($"无法解码图片：{path}");
        }
        return mat;
    }

    /// <summary>读成单通道灰度图。</summary>
    public static Mat ReadGray(string path)
    {
        var mat = Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Grayscale);
        if (mat.Empty())
        {
            mat.Dispose();
            throw new InvalidDataException($"无法解码图片：{path}");
        }
        return mat;
    }

    /// <summary>按输出扩展名编码（png/jpg/jpeg/webp），其它扩展名按 PNG 写。</summary>
    public static void WriteImage(Mat image, string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string encodeExt = ext switch
        {
            ".jpg" or ".jpeg" => ".jpg",
            ".webp" => ".webp",
            ".bmp" => ".bmp",
            _ => ".png",
        };

        Cv2.ImEncode(encodeExt, image, out byte[] buffer);
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, buffer);
    }

    /// <summary>把 BGR 图转成 NCHW 的 RGB 张量，value = pixel / 255 * scale + offset。</summary>
    public static DenseTensor<float> ToRgbTensor(Mat bgr, float scale = 1f / 255f, float offset = 0f)
    {
        int h = bgr.Rows, w = bgr.Cols;
        using var f32 = new Mat();
        bgr.ConvertTo(f32, MatType.CV_32FC3, scale, offset);
        f32.GetArray(out Vec3f[] pixels);

        var tensor = new DenseTensor<float>(new[] { 1, 3, h, w });
        var span = tensor.Buffer.Span;
        int plane = h * w;
        for (int i = 0; i < plane; i++)
        {
            var p = pixels[i];
            // OpenCV 的 Vec3f 是 BGR 顺序，模型需要 RGB
            span[i] = p.Item2;
            span[plane + i] = p.Item1;
            span[2 * plane + i] = p.Item0;
        }
        return tensor;
    }

    /// <summary>把 mask 转成 NCHW 张量（1 或 3 通道），值域 [0,1]，白色视为 1。</summary>
    public static DenseTensor<float> MaskToTensor(Mat mask8, int channels = 1)
    {
        int h = mask8.Rows, w = mask8.Cols;
        using var f32 = new Mat();
        mask8.ConvertTo(f32, MatType.CV_32FC1, 1.0 / 255.0);
        f32.GetArray(out float[] values);

        if (channels <= 1)
        {
            var t = new DenseTensor<float>(new[] { 1, 1, h, w });
            values.AsSpan().CopyTo(t.Buffer.Span);
            return t;
        }

        var t3 = new DenseTensor<float>(new[] { 1, channels, h, w });
        var span = t3.Buffer.Span;
        int plane = h * w;
        for (int c = 0; c < channels; c++)
            values.AsSpan().CopyTo(span.Slice(c * plane, plane));
        return t3;
    }

    /// <summary>
    /// 把模型输出张量（1x3xHxW，RGB）转回 BGR 8U。
    /// value = clamp(raw * alpha + beta)。
    /// </summary>
    public static Mat TensorToBgr(Tensor<float> tensor, double alpha, double beta)
    {
        var dense = tensor as DenseTensor<float>
                    ?? throw new InvalidOperationException("模型输出不是 DenseTensor，无法读取");
        int h = (int)dense.Dimensions[2];
        int w = (int)dense.Dimensions[3];
        var src = dense.Buffer.Span;

        var pixels = new Vec3f[h * w];
        int plane = h * w;
        for (int i = 0; i < plane; i++)
        {
            // 模型输出是 RGB（通道 0/1/2 = R/G/B），Mat 的 3 通道按 BGR 解释，写入时换成 B,G,R
            pixels[i] = new Vec3f(
                (float)(src[2 * plane + i] * alpha + beta),
                (float)(src[plane + i] * alpha + beta),
                (float)(src[i] * alpha + beta));
        }

        using var f32 = Mat.FromPixelData(h, w, MatType.CV_32FC3, pixels);
        var dst = new Mat();
        f32.ConvertTo(dst, MatType.CV_8UC3); // 8U 会自动做 0..255 饱和截断
        return dst;
    }

    /// <summary>扫描张量值域，返回适合的 alpha/beta。兼容 [0,1]、[-1,1]、[0,255] 三种常见输出。</summary>
    public static (double Alpha, double Beta) InferOutputRange(Tensor<float> tensor)
    {
        var dense = tensor as DenseTensor<float>
                    ?? throw new InvalidOperationException("模型输出不是 DenseTensor，无法读取");
        var span = dense.Buffer.Span;
        float min = float.MaxValue, max = float.MinValue;
        foreach (float v in span)
        {
            if (v < min) min = v;
            if (v > max) max = v;
        }

        // [-1,1] 的输出通常会接近 -1；[0,1] 的输出偶尔有轻微负向过冲，用 -0.5 区分
        if (min < -0.5f) return (127.5, 127.5);  // [-1,1]（GFPGAN）
        if (max <= 1.5f) return (255.0, 0.0);    // [0,1]
        return (1.0, 0.0);                        // [0,255]
    }

    /// <summary>把 mask 变成 0..1 的浮点 alpha，并按需要高斯羽化。</summary>
    public static Mat MaskToAlpha(Mat mask8, int width, int height, int feather, double strength)
    {
        using var m = new Mat();
        if (mask8.Size() != new Size(width, height))
            Cv2.Resize(mask8, m, new Size(width, height), 0, 0, InterpolationFlags.Nearest);
        else
            mask8.CopyTo(m);

        if (feather > 1)
        {
            int k = Math.Clamp(feather, 3, 63);
            if (k % 2 == 0) k++;
            Cv2.GaussianBlur(m, m, new Size(k, k), 0);
        }

        var alpha = new Mat();
        m.ConvertTo(alpha, MatType.CV_32FC1, strength / 255.0);
        return alpha;
    }

    /// <summary>按 alpha（CV_32FC1，0..1）把 overlay 融合到 base 上，返回新图。</summary>
    public static Mat Blend(Mat baseBgr, Mat overlayBgr, Mat alpha32)
    {
        using var b = new Mat();
        using var o = new Mat();
        baseBgr.ConvertTo(b, MatType.CV_32FC3);
        overlayBgr.ConvertTo(o, MatType.CV_32FC3);

        using var a3 = new Mat();
        Cv2.CvtColor(alpha32, a3, ColorConversionCodes.GRAY2BGR);
        using var inv = new Mat(a3.Size(), MatType.CV_32FC3, Scalar.All(1.0));
        Cv2.Subtract(inv, a3, inv);

        Cv2.Multiply(b, inv, b);
        Cv2.Multiply(o, a3, o);
        Cv2.Add(b, o, b);

        var dst = new Mat();
        b.ConvertTo(dst, MatType.CV_8UC3);
        return dst;
    }

    /// <summary>向上取整到 8 的倍数（LaMa 的 FFC 模块要求）。</summary>
    public static int PadTo8(int v) => (v + 7) / 8 * 8;
}
