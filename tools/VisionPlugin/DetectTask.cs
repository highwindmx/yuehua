using System.Text;
using System.Text.Json;
using OpenCvSharp;

namespace Yuehua.VisionPlugin;

/// <summary>人脸 / 车牌检测，结果为原图像素坐标，写入 output 指定的 JSON。</summary>
internal static class DetectTask
{
    /// <summary>人脸检测结果，restore 需要复用 5 点关键点。</summary>
    internal sealed class FaceInfo
    {
        public required Rect Box { get; init; }
        public required Point2f[] Landmarks { get; init; }
        public float Score { get; init; }
    }

    public static void RunFaces(Request req)
    {
        using var image = ImageIo.ReadColor(req.Input!);
        string modelPath = ModelResolver.Resolve(req.Model, "yunet.onnx");

        var faces = DetectFaces(image, modelPath, 0.6f);
        var boxes = faces.Select(f => new DetectionBox
        {
            X = f.Box.X,
            Y = f.Box.Y,
            W = f.Box.Width,
            H = f.Box.Height,
            Score = Math.Round(f.Score, 4),
        }).ToList();

        WriteJson(req.Output!, boxes);
    }

    public static void RunPlates(Request req)
    {
        string modelPath = ModelResolver.Resolve(req.Model, "haarcascade_russian_plate_number.xml");
        using var image = ImageIo.ReadColor(req.Input!);
        using var gray = new Mat();
        Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
        Cv2.EqualizeHist(gray, gray);

        using var cascade = new CascadeClassifier(modelPath);
        if (cascade.Empty())
            throw new InvalidOperationException($"无法加载 Haar 车牌模型：{modelPath}");

        Rect[] rects = cascade.DetectMultiScale(
            gray, 1.1, 5, HaarDetectionTypes.ScaleImage, new Size(30, 30));

        // Haar 只给框不给置信度，score 固定 1.0
        var boxes = rects.Select(r => new DetectionBox
        {
            X = Math.Clamp(r.X, 0, image.Cols - 1),
            Y = Math.Clamp(r.Y, 0, image.Rows - 1),
            W = Math.Clamp(r.Width, 0, image.Cols),
            H = Math.Clamp(r.Height, 0, image.Rows),
            Score = 1.0,
        }).ToList();

        WriteJson(req.Output!, boxes);
    }

    /// <summary>用 YuNet 检测人脸并取出 5 点关键点（原图像素坐标）。</summary>
    internal static List<FaceInfo> DetectFaces(Mat image, string yunetPath, float scoreThreshold)
    {
        var size = new Size(image.Cols, image.Rows);
        using var detector = FaceDetectorYN.Create(
            yunetPath, string.Empty, size, scoreThreshold, 0.3f, 5000);
        detector.SetInputSize(size);

        using var faces = new Mat();
        detector.Detect(image, faces);

        var result = new List<FaceInfo>();
        if (faces.Empty() || faces.Rows <= 0)
            return result;

        int cols = faces.Cols;
        int rows = faces.Rows;
        using var f32 = new Mat();
        if (faces.Type() == MatType.CV_32F) faces.CopyTo(f32);
        else faces.ConvertTo(f32, MatType.CV_32F);
        f32.GetArray(out float[] data);

        for (int i = 0; i < rows; i++)
        {
            int o = i * cols;
            // YuNet 输出列：x,y,w,h, 5 个关键点(x,y), score
            float x = data[o + 0], y = data[o + 1], w = data[o + 2], h = data[o + 3];
            float score = cols >= 15 ? data[o + 14] : 1f;

            var landmarks = new Point2f[5];
            for (int k = 0; k < 5; k++)
                landmarks[k] = new Point2f(data[o + 4 + k * 2], data[o + 5 + k * 2]);

            int bx = Math.Clamp((int)MathF.Round(x), 0, image.Cols - 1);
            int by = Math.Clamp((int)MathF.Round(y), 0, image.Rows - 1);
            int bw = Math.Clamp((int)MathF.Round(w), 0, image.Cols - bx);
            int bh = Math.Clamp((int)MathF.Round(h), 0, image.Rows - by);

            result.Add(new FaceInfo
            {
                Box = new Rect(bx, by, bw, bh),
                Landmarks = landmarks,
                Score = score,
            });
        }
        return result;
    }

    private static void WriteJson(string outputPath, List<DetectionBox> boxes)
    {
        var payload = new
        {
            ok = true,
            count = boxes.Count,
            boxes = boxes.Select(b => new
            {
                x = b.X,
                y = b.Y,
                w = b.W,
                h = b.H,
                score = b.Score,
            }),
        };

        string json = JsonSerializer.Serialize(payload);
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outputPath, json, new UTF8Encoding(false));
    }
}
