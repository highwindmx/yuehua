using RapidOCRSharpOnnx;
using RapidOCRSharpOnnx.Configurations;
using RapidOCRSharpOnnx.Providers;
using RapidOCRSharpOnnx.Utils;

// 阅画 OCR 插件：约定「接收图片路径为唯一参数，把识别文本写到 stdout」。
// 主程序（阅画）不内置 ONNX/OpenCv，保持 NativeAOT 发布干净；本插件独立编译运行。
//
// 模型文件（三个 onnx）放在本 exe 同级的 models/ 目录，文件名：
//   ch_PP-OCRv5_det_mobile.onnx
//   ch_PP-OCRv5_rec_mobile.onnx
//   ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx
// 从 https://www.modelscope.cn/models/RapidAI/RapidOCR/tree/master/onnx 下载。

if (args.Length == 0)
{
    Console.Error.WriteLine("用法：yuehua-ocr.exe <图片路径>");
    return 2;
}

var imagePath = args[0];
if (!File.Exists(imagePath))
{
    Console.Error.WriteLine($"图片不存在：{imagePath}");
    return 3;
}

// 模型查找：先 exe 同级 models/，再源码树 tools/OcrPlugin/models/（发布目录被清理时仍可用）。
string FindModel(string name)
{
    var local = Path.Combine(AppContext.BaseDirectory, "models", name);
    if (File.Exists(local)) return local;
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null)
    {
        var candidate = Path.Combine(dir.FullName, "tools", "OcrPlugin", "models", name);
        if (File.Exists(candidate)) return candidate;
        dir = dir.Parent;
    }
    return local; // 都没找到时返回本地路径，让下面的 missing 提示报错
}

var det = FindModel("ch_PP-OCRv5_det_mobile.onnx");
var rec = FindModel("ch_PP-OCRv5_rec_mobile.onnx");
var cls = FindModel("ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx");

var missing = new[] { det, rec, cls }.Where(p => !File.Exists(p)).ToList();
if (missing.Count > 0)
{
    Console.Error.WriteLine("缺少 OCR 模型文件：\n  " + string.Join("\n  ", missing));
    Console.Error.WriteLine("请从 https://www.modelscope.cn/models/RapidAI/RapidOCR/tree/master/onnx 下载并放到 exe 同级的 models/ 目录（或源码 tools/OcrPlugin/models/）。");
    return 4;
}

try
{
    var config = new OcrConfig(det, rec, LangRec.CH, OCRVersion.PPOCRV5, cls);
    using var ocr = new RapidOCRSharp(new ExecutionProviderCPU(config));
    var savePath = Path.Combine(Path.GetTempPath(), "yuehua-ocr-" + Guid.NewGuid().ToString("N") + ".png");
    var result = ocr.RecognizeText(imagePath, savePath);

    // OcrResult.TextBlocks 是纯文本（按行拼好），ToString() 另含性能统计，不要用它。
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    Console.WriteLine(result.TextBlocks ?? "");
    try { if (File.Exists(savePath)) File.Delete(savePath); } catch { }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("OCR 识别失败：" + ex.Message);
    return 5;
}
