# 阅画 (Yuehua)

> 当前版本：**v0.0.7**（2026-12-10）

本地图片查看器与视频播放器：快速打开、多格式支持、可标注、可按指定尺寸另存为，并带本地 AI 与以图搜图能力。

## 功能特性

### 图片浏览

-   多格式打开：JPG / PNG / WebP / GIF / BMP / TIFF / ICO / HEIC / AVIF 及常见相机 RAW；拖入文件或文件夹、拖到桌面快捷方式打开，已有窗口直接复用
-   文件夹导航与缩略图条：← → 翻页、点选缩略图切换；大文件夹按需后台生成缩略图，不卡前台
-   缩放 1%~800%：滚轮、对数滑条、百分比输入框、13 档预设、Ctrl+R 适应画布 ↔ 1:1 轮换
-   旋转 / 水平翻转 / 垂直翻转；关闭未保存的旋转时提示保存 / 放弃 / 取消
-   打开失败单独提示，停留在原文件，不静默跳图

### 标注

-   11 种标注：选择、矩形、椭圆、箭头、直线、文字、画笔、马赛克、模糊
-   多图层：新建 / 删除 / 显隐 / 烙印进导出图；选中图层后新标注落到该层
-   选择工具支持手型平移 / 框选标注两种形态；选中「原图」拖动 = 平移画布，框选后可整组拖动，中键任意时候都是平移
-   文字：画布就地输入，可拖动、双击再编辑；字体、字号、粗斜体、字距、行距、左中右对齐实时套用
-   马赛克 / 模糊：强度可调、按区域裁切降采样，块大小随图宽自适应
-   撤销 / 重做（Ctrl+Z / Ctrl+Y）+ 历史记录，点任意一步直接跳转，最多 60 步
-   标注属性（线宽 / 强度 / 文字排版）在画布浮动属性条上调节，右侧面板专注图层与历史

### 对比与裁剪

-   新旧图对比：分割线手柄可平移、旋转任意角度，竖 / 横切换、复位、新旧互换、标注显隐
-   裁剪 / 证件照：自由比例及身份证 26×32mm、护照 / 签证 35×45 等标准预设，另存为新文件

### 以图搜图

-   在线以图搜图：上传当前图到 Google Lens 或 Bing 视觉搜索，浏览器打开结果
-   本地以图搜图：以当前图检索「当前目录」或「指定目录」（含子目录），DINOv2 特征比对，按相似度倒序
-   结果落在底部「相似图」标签，缩略图标相似度；右键任一结果可直接「与当前图比较」
-   索引缓存按目录存于本地，同一目录二次检索秒开；不往图片目录写任何文件

### AI 与 OCR

-   AI 工具：涂抹删除（画笔涂区域）、细节放大、旧照修复、自动人脸打码、自动车牌打码
-   OCR 文字识别：RapidOCR PP-OCRv5 中英双语，结果弹窗可复制
-   全部任务共用一个常驻插件：一条行协议连接、模型按需加载复用；支持取消与阶段提示，完成后自动进入新旧对比
-   清单放 `tools/plugins/vision/`，设置里可查看 7 个功能模块 / 重扫；新增功能只需加协议分支，无需新建 exe

### 导出与隐私

-   另存为：指定像素尺寸（含 100% / 75% / 50% / 25% / 1920 宽预设、锁定宽高比）或指定文件体积（有损调质量、无损调尺寸）
-   格式含 ICO（一组标准分辨率正方形图标写入单文件）、JPEG / PNG / WebP / BMP / TIFF；铅笔素描作为一种效果
-   转 Base64：原始文件字节，可切换 `data:` 前缀、复制或保存
-   查看 EXIF / GPS / 设备 / XMP 隐私信息，可另存为去元数据副本（默认保留 ICC）
-   画布右键：复制图片 / 复制路径 / 移动至目录 / 另存为 / 裁剪 / 转 Base64 / 设为桌面背景 / 打开所在位置

### 视频播放

-   打开即自动判断：默认 ≤80MB 且 GPU 可用才内嵌，否则交系统播放器；可改为优先内嵌或始终外置
-   播放 / 暂停、进度拖动定位、快退快进 10s、音量 / 静音、循环、全屏；鼠标一动控制条升起，静止 1.5 秒收起
-   变速 0.4×~4×（C / X，右键菜单同款），音视频同步；中文路径自动桥接为 ASCII 别名，退出即清理
-   片名居中显示在顶栏，过长时中段省略并保留扩展名（悬停看全称）；「用系统播放器打开」移入画面右键菜单

### 界面与体验

-   深浅色切换（Ctrl+D）、专注模式（F11，仅隐藏工具条 / 面板 / 浮层，标题栏与窗口控制保留）
-   标注工具箱 / 缩略图条可固定或浮动拖动，支持空闲自动淡出；设置里可复位位置
-   默认取主屏工作区 0.56 比例居中，打开即「纯看图」；面板与缩略图按需唤出
-   设置即时生效，保存在 `%LOCALAPPDATA%\Yuehua\settings.json`

### 系统要求

Windows 10 / 11 x64。主程序 NativeAOT 自包含，无需安装 .NET；视觉插件为框架依赖发布，运行 AI / OCR / 相似图功能需本机装有 .NET 10 运行时。

## 构建

```bat
dotnet restore
dotnet publish src/Yuehua -c Release -r win-x64 --self-contained
dotnet publish tools/VisionPlugin -c Release -r win-x64 --self-contained false -o tools/VisionPlugin/publish
powershell -ExecutionPolicy Bypass -File tools\fetch-models.ps1
```

若链接阶段报 `Platform linker not found` / `LNK1181`，改用 `tools\build-aot.ps1`。插件协议与模型树见 `tools/plugins/README.md`。

> 原生库在单文件打包时会版本错乱，**不要把 exe 单独拷走**：请将主程序与 `tools/VisionPlugin/publish/` 各自整个目录分发。

### 分发目录结构

分发包必须保持下面的相对结构，插件按「从 exe 向上找 tools/plugins/models」解析模型，脱离该结构会找不到模型：

```text
Yuehua/
├── Yuehua.exe                  # 主程序（NativeAOT，可自包含）
└── tools/
    ├── VisionPlugin/
    │   └── publish/            # yuehua-vision.exe 及其依赖
    └── plugins/
        ├── vision/plugin.json  # 插件清单
        └── models/             # 模型树，按任务分目录
            ├── ocr/
            ├── inpaint/
            ├── upscale/
            ├── restore/
            ├── detectfaces/
            ├── detectplates/
            └── embed/
```

模型文件名固定，放进对应任务目录即可被识别（插件在 `models/` 下递归按文件名查找，不依赖目录名精确匹配）：

| 任务目录 | 模型文件 | 来源项目 | 下载页 |
| --- | --- | --- | --- |
| ocr | ch_PP-OCRv5_det_mobile.onnx | PaddleOCR PP-OCRv5 | https://github.com/PaddlePaddle/PaddleOCR |
| ocr | ch_PP-OCRv5_rec_mobile.onnx | PaddleOCR PP-OCRv5 | https://github.com/PaddlePaddle/PaddleOCR |
| ocr | ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx | PaddleOCR PP-OCRv5 | https://www.modelscope.cn/models/RapidAI/RapidOCR |
| inpaint | lama_fp32.onnx | LaMa（ONNX 转换） | https://github.com/advimman/lama |
| upscale | realesrgan_x4plus.onnx | Real-ESRGAN（ONNX 转换） | https://github.com/xinntao/Real-ESRGAN |
| restore | gfpgan_v1.4.onnx | GFPGAN v1.4 | https://github.com/TencentARC/GFPGAN |
| detectfaces | yunet.onnx | OpenCV Zoo YuNet | https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet |
| detectplates | haarcascade_russian_plate_number.xml | OpenCV Haar Cascade | https://github.com/opencv/opencv/blob/4.x/data/haarcascades/haarcascade_russian_plate_number.xml |
| embed | dinov2_vits14.onnx | DINOv2（ONNX 转换） | https://github.com/facebookresearch/dinov2 |

模型转换后的实际下载地址与字节校验值见 `tools/VisionPlugin/fetch-models.ps1`；中国大陆网络可设 `HF_ENDPOINT` 或使用脚本内置的 hf-mirror 回退。

### 模型放置与自检

插件按以下顺序找模型，任一命中即可，因此手动下载的模型不必严格按目录名放在某个固定位置：

1. 主程序显式传入的 model 绝对路径
2. 从 exe 向上逐级查 `tools/plugins/models/`（平铺或一层任务子目录均可）
3. exe 同级 `models/`（便携分发：exe 与 models 放一起即可）
4. 源码树 `tools/VisionPlugin/models/`

放置后运行一次自检，直接看出每个模型是否就绪、缺失的应放到哪：

```bat
tools\VisionPlugin\publish\yuehua-vision.exe --models
```

输出形如 `[ok] inpaint lama_fp32.onnx` / `[miss] restore gfpgan_v1.4.onnx`（附建议路径），末行汇总 `N 就绪 / M 缺失`，有缺失时退出码为 3。设置 →「插件」页也有「模型目录…」按钮，点开直接把下载的模型拖进去，再点「重新扫描」。

文件名必须与上表完全一致；从 HuggingFace 下的 ONNX 转换件原始名可能是 `model.onnx`，需改名为表中的名字。

## 目录结构

```
Yuehua/
├── src/Yuehua/          # 主程序（Avalonia + NativeAOT）
├── src/Yuehua.M0Check/  # Magick.NET 在 AOT 下的运行时探针
└── tools/
    ├── build-aot.ps1        # 一键 AOT 构建
    ├── fetch-models.ps1     # 一次下载全部 9 个模型（约 693MB）
    ├── VisionPlugin/        # 统一视觉插件：一个进程承载 OCR / 修图 / 检测 / 相似图
    ├── plugins/             # 插件清单（vision/ 一份 + models/ 共享模型树）
    └── geometry-probe/      # 一次性 UI 几何探针（仅源码，非运行依赖）
```

旧插件（AiPlugin / EmbedPlugin / OcrPlugin）与一次性探针的历史产物已移入 `archive/`，不参与构建与运行；`archive/` 已加入 `.gitignore`，由本地自行复核处置。

## 许可证

本项目基于 [GNU General Public License v3.0](LICENSE) 开源，版权 © 2026 highwindmx。

Powered by WorkBuddy