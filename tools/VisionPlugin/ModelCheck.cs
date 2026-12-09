namespace Yuehua.VisionPlugin;

/// <summary>
/// --models 诊断：核对 9 个模型是否在可解析位置，输出「已就绪 / 缺失 + 建议放置路径」。
/// 分发后让用户跑一次即可确认模型放对了，不必等到点功能才报错。
/// </summary>
internal static class ModelCheck
{
    private static readonly (string Task, string File)[] Models =
    {
        ("ocr",          "ch_PP-OCRv5_det_mobile.onnx"),
        ("ocr",          "ch_PP-OCRv5_rec_mobile.onnx"),
        ("ocr",          "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
        ("inpaint",      "lama_fp32.onnx"),
        ("upscale",      "realesrgan_x4plus.onnx"),
        ("restore",      "gfpgan_v1.4.onnx"),
        ("detectfaces",  "yunet.onnx"),
        ("detectplates", "haarcascade_russian_plate_number.xml"),
        ("embed",        "dinov2_vits14.onnx"),
    };

    public static int Run()
    {
        int ok = 0, missing = 0;
        foreach (var (task, file) in Models)
        {
            string? path;
            try { path = ModelResolver.TryResolve(null, file); }
            catch { path = null; }

            if (path != null)
            {
                ok++;
                Console.WriteLine($"[ok]   {task,-13} {file}");
            }
            else
            {
                missing++;
                // 给出推荐落点：共享树优先，其次 exe 同级 models
                var candidates = ModelResolver.CandidatePaths(file);
                string hint = candidates.FirstOrDefault(p =>
                    p.Contains(Path.Combine("tools", "plugins", "models"), StringComparison.OrdinalIgnoreCase))
                    ?? candidates.FirstOrDefault() ?? file;
                Console.WriteLine($"[miss] {task,-13} {file}");
                Console.WriteLine($"       应放到：{hint}");
            }
        }

        Console.WriteLine();
        Console.WriteLine($"模型检查：{ok} 就绪 / {missing} 缺失（共 {Models.Length}）");
        return missing == 0 ? 0 : 3;
    }
}
