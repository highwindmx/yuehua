using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Yuehua.VisionPlugin;

/// <summary>LaMa 图像修复：白色 mask 区域被删除并补全。</summary>
internal static class InpaintTask
{
    public static void Run(Request req)
    {
        if (string.IsNullOrWhiteSpace(req.Mask))
            throw new ArgumentException("inpaint 需要 mask 参数（白色为待删除区域）");
        if (!File.Exists(req.Mask))
            throw new FileNotFoundException($"蒙版不存在：{req.Mask}");

        string modelPath = ModelResolver.Resolve(req.Model, "lama_fp32.onnx");
        using var src = ImageIo.ReadColor(req.Input!);
        using var maskRaw = ImageIo.ReadGray(req.Mask);
        using var mask = new Mat();
        if (maskRaw.Size() != src.Size())
            Cv2.Resize(maskRaw, mask, src.Size(), 0, 0, InterpolationFlags.Nearest);
        else
            maskRaw.CopyTo(mask);

        // 统一成二值图：白 = 删除
        using var bin = new Mat();
        Cv2.Threshold(mask, bin, 127, 255, ThresholdTypes.Binary);

        using var session = OnnxUtil.CreateSession(modelPath, "LaMa");
        string imageName = OnnxUtil.PickInput(session, "image", "img", "input");
        string maskName = OnnxUtil.PickInput(session, "mask");
        if (string.Equals(imageName, maskName, StringComparison.Ordinal))
            throw new InvalidOperationException("LaMa 模型需要 image 和 mask 两个输入，但只识别到一个");

        int[] imageDims = session.InputMetadata[imageName].Dimensions;
        int[] maskDims = session.InputMetadata[maskName].Dimensions;
        int maskChannels = maskDims.Length == 4 && maskDims[1] > 0 ? maskDims[1] : 1;

        int origH = src.Rows, origW = src.Cols;
        bool fixedSize = imageDims.Length == 4 && imageDims[2] > 0 && imageDims[3] > 0;
        int procH = fixedSize ? imageDims[2] : ImageIo.PadTo8(origH);
        int procW = fixedSize ? imageDims[3] : ImageIo.PadTo8(origW);

        using var work = new Mat();
        using var workMask = new Mat();
        var fitRect = new Rect(0, 0, origW, origH);
        if (fixedSize)
        {
            // 固定尺寸模型：等比缩放后居中 padding，避免把画面压扁
            double scale = Math.Min((double)procW / origW, (double)procH / origH);
            int fitW = Math.Max(1, (int)Math.Round(origW * scale));
            int fitH = Math.Max(1, (int)Math.Round(origH * scale));
            int left = (procW - fitW) / 2;
            int top = (procH - fitH) / 2;

            using var fitImg = new Mat();
            using var fitMask = new Mat();
            Cv2.Resize(src, fitImg, new Size(fitW, fitH), 0, 0, InterpolationFlags.Linear);
            Cv2.Resize(bin, fitMask, new Size(fitW, fitH), 0, 0, InterpolationFlags.Nearest);
            Cv2.CopyMakeBorder(fitImg, work, top, procH - fitH - top, left, procW - fitW - left,
                BorderTypes.Reflect101);
            Cv2.CopyMakeBorder(fitMask, workMask, top, procH - fitH - top, left, procW - fitW - left,
                BorderTypes.Constant, Scalar.Black);
            fitRect = new Rect(left, top, fitW, fitH);
        }
        else if (procH != origH || procW != origW)
        {
            // 动态尺寸模型：反射补边到 8 的倍数，mask 补黑
            Cv2.CopyMakeBorder(src, work, 0, procH - origH, 0, procW - origW,
                BorderTypes.Reflect101);
            Cv2.CopyMakeBorder(bin, workMask, 0, procH - origH, 0, procW - origW,
                BorderTypes.Constant, Scalar.Black);
        }
        else
        {
            src.CopyTo(work);
            bin.CopyTo(workMask);
        }

        var imageTensor = ImageIo.ToRgbTensor(work, 1f / 255f);
        var maskTensor = ImageIo.MaskToTensor(workMask, maskChannels);

        using var results = session.Run(new[]
        {
            NamedOnnxValue.CreateFromTensor(imageName, imageTensor),
            NamedOnnxValue.CreateFromTensor(maskName, maskTensor),
        });

        string outName = OnnxUtil.PickOutput(session, "output", "out", "image");
        var outputTensor = results.First(r => r.Name == outName).AsTensor<float>();
        var (alpha, beta) = ImageIo.InferOutputRange(outputTensor);

        int outH = (int)outputTensor.Dimensions[2];
        int outW = (int)outputTensor.Dimensions[3];
        using var predicted = ImageIo.TensorToBgr(outputTensor, alpha, beta);

        // 模型输出若与请求尺寸不一致，先拉回工作尺寸再裁掉 padding
        using var fitted = new Mat();
        if (outW != procW || outH != procH)
            Cv2.Resize(predicted, fitted, new Size(procW, procH), 0, 0, InterpolationFlags.Linear);
        else
            predicted.CopyTo(fitted);

        using var cropRoi = new Mat(fitted, fitRect);
        using var restored = new Mat();
        Cv2.Resize(cropRoi, restored, new Size(origW, origH), 0, 0, InterpolationFlags.Linear);

        // 只把 mask 区域内（带羽化）的结果贴回原图，避免整图被模型重新编码。
        // 羽化 3px（原 5px）：过大的羽化会让 mask 边缘残留原图颜色（如白底上的绿图标 → 绿色模糊晕）。
        using var alphaMask = ImageIo.MaskToAlpha(bin, origW, origH, 3, 1.0);
        using var composited = ImageIo.Blend(src, restored, alphaMask);
        ImageIo.WriteImage(composited, req.Output!);
    }
}
