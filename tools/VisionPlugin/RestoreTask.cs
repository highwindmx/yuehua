using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Yuehua.VisionPlugin;

/// <summary>
/// 人脸修复：YuNet 检测 → 5 点 FFHQ 对齐 → GFPGAN 推理 → 反变换羽化贴回。
/// 修复后如果长边 ≤1600，再走 Real-ESRGAN x4 放大；检测不到人脸则原样输出。
/// </summary>
internal static class RestoreTask
{
    // FFHQ 512x512 标准 5 点模板（左眼在图像左侧，与 YuNet 的“右眼、左眼、鼻尖、右嘴角、左嘴角”顺序一致）
    private static readonly Point2f[] FfhqTemplate =
    {
        new(192.98138f, 239.94708f),
        new(318.90277f, 240.19360f),
        new(256.63416f, 314.01935f),
        new(201.26117f, 371.41043f),
        new(313.08905f, 371.15118f),
    };

    private const int GfpganSize = 512;
    private const int UpscaleLimit = 1600;

    public static void Run(Request req)
    {
        string gfpganPath = ModelResolver.Resolve(req.Model, "gfpgan_v1.4.onnx");
        string yunetPath = ModelResolver.Resolve(null, "yunet.onnx");

        using var src = ImageIo.ReadColor(req.Input!);
        var faces = DetectTask.DetectFaces(src, yunetPath, 0.6f);

        if (faces.Count == 0)
        {
            // 按约定：无脸时原样输出（这里仍按目标扩展名重新编码，保证格式一致）
            Console.Error.WriteLine("未检测到人脸，原样输出");
            ImageIo.WriteImage(src, req.Output!);
            return;
        }

        Console.Error.WriteLine($"检测到 {faces.Count} 张人脸");
        using var session = OnnxUtil.CreateSession(gfpganPath, "GFPGAN");
        string inputName = OnnxUtil.PickInput(session, "input", "image", "img");
        string outputName = OnnxUtil.PickOutput(session, "output", "out", "image");

        int[] dims = session.InputMetadata[inputName].Dimensions;
        int faceSize = dims.Length == 4 && dims[2] > 0 ? dims[2] : GfpganSize;

        Mat work = src.Clone();
        try
        {
            foreach (var face in faces)
            {
                using var restored = RunOneFace(work, face, session, inputName, outputName, faceSize);
                if (restored == null) continue;

                // 反变换后只在人脸区域（羽化）贴回，避免影响背景
                int feather = Math.Clamp(face.Box.Width / 8, 5, 41);
                using var faceMask = new Mat(src.Rows, src.Cols, MatType.CV_8UC1, Scalar.Black);
                using var white = new Mat(faceSize, faceSize, MatType.CV_8UC1, Scalar.All(255));
                using var warp = BuildAlignMatrix(face);
                if (warp == null) continue;
                using var inv = new Mat();
                Cv2.InvertAffineTransform(warp, inv);
                Cv2.WarpAffine(white, faceMask, inv, new Size(src.Cols, src.Rows),
                    InterpolationFlags.Linear, BorderTypes.Constant, Scalar.Black);

                using var alpha = ImageIo.MaskToAlpha(faceMask, src.Cols, src.Rows, feather, req.StrengthValue);
                var blended = ImageIo.Blend(work, restored, alpha);
                work.Dispose();
                work = blended; // 由外层 finally 统一释放
            }

            if (Math.Max(src.Rows, src.Cols) <= UpscaleLimit)
            {
                string esrganPath = ModelResolver.Resolve(null, "realesrgan_x4plus.onnx");
                using var upscaled = UpscaleTask.Upscale(work, esrganPath);
                ImageIo.WriteImage(upscaled, req.Output!);
            }
            else
            {
                ImageIo.WriteImage(work, req.Output!);
            }
        }
        finally
        {
            work.Dispose();
        }
    }

    /// <summary>对单张人脸做对齐、GFPGAN 推理并反变换回原图坐标；失败返回 null。</summary>
    private static Mat? RunOneFace(
        Mat src, DetectTask.FaceInfo face, InferenceSession session,
        string inputName, string outputName, int faceSize)
    {
        using var m = BuildAlignMatrix(face);
        if (m == null) return null;

        using var aligned = new Mat();
        Cv2.WarpAffine(src, aligned, m, new Size(faceSize, faceSize),
            InterpolationFlags.Linear, BorderTypes.Reflect101);

        // GFPGAN 输入：RGB，[-1,1]
        var tensor = ImageIo.ToRgbTensor(aligned, 1f / 127.5f, -1f);
        using var results = session.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor(inputName, tensor),
        });
        var outputTensor = results.First(r => r.Name == outputName).AsTensor<float>();

        int outH = (int)outputTensor.Dimensions[2];
        int outW = (int)outputTensor.Dimensions[3];
        // GFPGAN 输出固定为 [-1,1]
        using var faceBgr = ImageIo.TensorToBgr(outputTensor, 127.5, 127.5);

        using var inv = new Mat();
        Cv2.InvertAffineTransform(m, inv);
        var back = new Mat();
        Cv2.WarpAffine(faceBgr, back, inv, new Size(src.Cols, src.Rows),
            InterpolationFlags.Linear, BorderTypes.Reflect101);
        return back;
    }

    /// <summary>用 5 点关键点估计“原图 → FFHQ 512”的相似变换，退化时返回 null。</summary>
    private static Mat? BuildAlignMatrix(DetectTask.FaceInfo face)
    {
        try
        {
            var srcPts = InputArray.Create(face.Landmarks);
            var dstPts = InputArray.Create(FfhqTemplate);
            var m = Cv2.EstimateAffinePartial2D(srcPts, dstPts);
            if (m == null || m.Empty())
            {
                if (m != null) m.Dispose();
                return null;
            }
            return m;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"人脸对齐失败，跳过：{ex.Message}");
            return null;
        }
    }
}
