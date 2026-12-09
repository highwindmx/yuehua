# 下载统一视觉插件的全部模型到共享树形目录 tools/plugins/models/<任务>/。
# 9 个模型合计约 730MB；已完整的文件会跳过，体积不符才会重下。
# models/ 已加入 .gitignore，不要提交 git。
# 用法：powershell -ExecutionPolicy Bypass -File tools\VisionPlugin\fetch-models.ps1 [-Force]
param([switch]$Force)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$root = Split-Path -Parent $PSScriptRoot
$shared = Join-Path $root 'plugins\models'

# 每项：任务目录 + 文件名 + 精确字节数（校验完整性）；HuggingFace 失败自动回退 hf-mirror。
$items = @(
    @{ Task = 'inpaint';      Name = 'lama_fp32.onnx';                          Url = 'https://huggingface.co/Carve/LaMa-ONNX/resolve/main/lama_fp32.onnx';                       Mirror = 'https://hf-mirror.com/Carve/LaMa-ONNX/resolve/main/lama_fp32.onnx';                       Size = 208044816 },
    @{ Task = 'upscale';      Name = 'realesrgan_x4plus.onnx';                  Url = 'https://huggingface.co/skillsafe-ai/realesrgan-x4plus/resolve/main/model.onnx';             Mirror = 'https://hf-mirror.com/skillsafe-ai/realesrgan-x4plus/resolve/main/model.onnx';             Size = 67051650 },
    @{ Task = 'restore';      Name = 'gfpgan_v1.4.onnx';                        Url = 'https://huggingface.co/Neus/GFPGANv1.4/resolve/main/GFPGANv1.4.onnx';                        Mirror = 'https://hf-mirror.com/Neus/GFPGANv1.4/resolve/main/GFPGANv1.4.onnx';                        Size = 340256686 },
    @{ Task = 'detectfaces';  Name = 'yunet.onnx';                              Url = 'https://github.com/opencv/opencv_zoo/raw/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx'; Mirror = $null; Size = 232589 },
    @{ Task = 'detectplates'; Name = 'haarcascade_russian_plate_number.xml';    Url = 'https://raw.githubusercontent.com/opencv/opencv/4.x/data/haarcascades/haarcascade_russian_plate_number.xml'; Mirror = $null; Size = 75482 },
    @{ Task = 'embed';        Name = 'dinov2_vits14.onnx';                      Url = 'https://huggingface.co/Xenova/dinov2-small/resolve/main/onnx/model.onnx';                  Mirror = 'https://hf-mirror.com/Xenova/dinov2-small/resolve/main/onnx/model.onnx';                  Size = 88459888 }
)

# OCR 三个模型来自 ModelScope（PP-OCRv5），路径含版本与子目录。
$ocrBase   = 'https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.1/onnx/PP-OCRv5'
$ocrMirror = 'https://www.modelscope.ai/models/RapidAI/RapidOCR/resolve/master/onnx/PP-OCRv5'
$items += @(
    @{ Task = 'ocr'; Name = 'ch_PP-OCRv5_det_mobile.onnx';                   Url = "$ocrBase/det/ch_PP-OCRv5_det_mobile.onnx";   Mirror = "$ocrMirror/det/ch_PP-OCRv5_det_mobile.onnx";   Size = 4819576 },
    @{ Task = 'ocr'; Name = 'ch_PP-OCRv5_rec_mobile.onnx';                   Url = "$ocrBase/rec/ch_PP-OCRv5_rec_mobile.onnx";   Mirror = "$ocrMirror/rec/ch_PP-OCRv5_rec_mobile.onnx";   Size = 16631306 },
    @{ Task = 'ocr'; Name = 'ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx'; Url = "$ocrBase/cls/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"; Mirror = "$ocrMirror/cls/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"; Size = 1018508 }
)

foreach ($item in $items) {
    $taskDir = Join-Path $shared $item.Task
    if (-not (Test-Path $taskDir)) { New-Item -ItemType Directory -Force -Path $taskDir | Out-Null }
    $dst = Join-Path $taskDir $item.Name

    if (-not $Force -and (Test-Path $dst) -and ((Get-Item $dst).Length -eq $item.Size)) {
        $mb = [math]::Round((Get-Item $dst).Length / 1MB, 1)
        Write-Host "[skip] $($item.Name) 已存在且完整（$mb MB）"
        continue
    }

    Write-Host "[download] $($item.Name)"
    try {
        Invoke-WebRequest -Uri $item.Url -OutFile $dst -UseBasicParsing
    }
    catch {
        if (-not $item.Mirror) { throw }
        Write-Warning "主地址下载失败，改用镜像重试：$($_.Exception.Message)"
        Invoke-WebRequest -Uri $item.Mirror -OutFile $dst -UseBasicParsing
    }

    $size = (Get-Item $dst).Length
    if ($size -ne $item.Size) {
        throw "下载文件大小不符，可能失败：$($item.Name)（实际 $size / 预期 $($item.Size) 字节）"
    }
    Write-Host ("[ok] {0} {1} MB" -f $item.Name, [math]::Round($size / 1MB, 1))
}

Write-Host "全部模型已就绪：$shared"
