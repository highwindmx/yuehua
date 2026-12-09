using Microsoft.ML.OnnxRuntime;

namespace Yuehua.VisionPlugin;

/// <summary>--inspect 诊断：输出各模型真实的输入/输出名与形状。</summary>
internal static class ModelInspector
{
    private static readonly string[] ModelFiles =
    {
        "lama_fp32.onnx",
        "realesrgan_x4plus.onnx",
        "gfpgan_v1.4.onnx",
        "yunet.onnx",
        "haarcascade_russian_plate_number.xml",
    };    public static int Run()
    {
        foreach (string file in ModelFiles)
        {
            string? path = ModelResolver.TryResolve(null, file);
            if (path == null)
            {
                Console.WriteLine($"{file}: <缺失>");
                continue;
            }

            if (file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"{file}: Haar 级联 XML，{new FileInfo(path).Length} 字节");
                continue;
            }

            try
            {
                using var session = new InferenceSession(path);
                Console.WriteLine($"== {file}");
                foreach (var kv in session.InputMetadata)
                    Console.WriteLine($"  in  {kv.Key} [{string.Join(",", kv.Value.Dimensions)}] {kv.Value.ElementType.Name}");
                foreach (var kv in session.OutputMetadata)
                    Console.WriteLine($"  out {kv.Key} [{string.Join(",", kv.Value.Dimensions)}] {kv.Value.ElementType.Name}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{file}: 读取失败 {ex.Message}");
            }
        }
        return 0;
    }
}
