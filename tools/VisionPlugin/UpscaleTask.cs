using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Yuehua.VisionPlugin;

/// <summary>Real-ESRGAN x4 超分。分块推理控制内存，块间留 padding 减少接缝。</summary>
internal static class UpscaleTask
{
    private const int TileSize = 256;
    private const int Pad = 8;
    private const int Scale = 4;

    public static void Run(Request req)
    {
        string modelPath = ModelResolver.Resolve(req.Model, "realesrgan_x4plus.onnx");
        using var src = ImageIo.ReadColor(req.Input!);
        using var dst = Upscale(src, modelPath);
        ImageIo.WriteImage(dst, req.Output!);
    }

    /// <summary>返回放大 4 倍后的新图（调用方负责释放）。restore 也会复用。</summary>
    public static Mat Upscale(Mat src, string modelPath)
    {
        using var session = OnnxUtil.CreateSession(modelPath, "Real-ESRGAN");
        string inputName = OnnxUtil.PickInput(session, "input", "image", "img");
        string outputName = OnnxUtil.PickOutput(session, "output", "out", "image");

        int width = src.Cols, height = src.Rows;
        var dst = new Mat(height * Scale, width * Scale, MatType.CV_8UC3, Scalar.Black);

        for (int y = 0; y < height; y += TileSize)
        {
            int y1 = Math.Min(y + TileSize, height);
            for (int x = 0; x < width; x += TileSize)
            {
                int x1 = Math.Min(x + TileSize, width);

                // 带上下文的有效区域
                int px0 = Math.Max(0, x - Pad);
                int py0 = Math.Max(0, y - Pad);
                int px1 = Math.Min(width, x1 + Pad);
                int py1 = Math.Min(height, y1 + Pad);

                using var crop = new Mat(src, new Rect(px0, py0, px1 - px0, py1 - py0));
                var tensor = ImageIo.ToRgbTensor(crop, 1f / 255f);

                using var results = session.Run(new[]
                {
                    NamedOnnxValue.CreateFromTensor(inputName, tensor),
                });
                var outputTensor = results.First(r => r.Name == outputName).AsTensor<float>();
                // Real-ESRGAN 输出固定为 [0,1]（个别像素会有轻微负向过冲，交给 8U 转换截断）
                using var tileOut = ImageIo.TensorToBgr(outputTensor, 255.0, 0.0);

                // 只取去掉 padding 的核心区域，写回放大图对应位置
                int coreX = (x - px0) * Scale;
                int coreY = (y - py0) * Scale;
                int coreW = (x1 - x) * Scale;
                int coreH = (y1 - y) * Scale;
                using var core = new Mat(tileOut, new Rect(coreX, coreY, coreW, coreH));
                using var target = new Mat(dst, new Rect(x * Scale, y * Scale, coreW, coreH));
                core.CopyTo(target);
            }
        }

        return dst;
    }
}
