using RapidOCRSharpOnnx;
using RapidOCRSharpOnnx.Configurations;
using RapidOCRSharpOnnx.Providers;
using RapidOCRSharpOnnx.Utils;

namespace Yuehua.VisionPlugin;

/// <summary>
/// 文字识别：RapidOCR PP-OCRv5（det/rec/cls 三个 ONNX）。
/// 从 OcrPlugin 迁入，模型查找统一走 ModelResolver 的共享树。
/// </summary>
internal static class OcrTask
{
    private const string Det = "ch_PP-OCRv5_det_mobile.onnx";
    private const string Rec = "ch_PP-OCRv5_rec_mobile.onnx";
    private const string Cls = "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx";

    /// <summary>返回识别文本（按行拼接）；失败抛异常由统一入口回报。</summary>
    public static string Run(string imagePath)
    {
        if (!File.Exists(imagePath))
            throw new FileNotFoundException($"图片不存在：{imagePath}");

        var det = ModelResolver.Resolve(null, Det);
        var rec = ModelResolver.Resolve(null, Rec);
        var cls = ModelResolver.Resolve(null, Cls);

        var config = new OcrConfig(det, rec, LangRec.CH, OCRVersion.PPOCRV5, cls);
        using var ocr = new RapidOCRSharp(new ExecutionProviderCPU(config));
        var savePath = Path.Combine(Path.GetTempPath(), "yuehua-vision-ocr-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var result = ocr.RecognizeText(imagePath, savePath);
            // TextBlocks 是纯文本（按行拼好）；ToString() 另含性能统计，不要用它。
            return result.TextBlocks ?? "";
        }
        finally
        {
            try { if (File.Exists(savePath)) File.Delete(savePath); } catch { }
        }
    }
}
