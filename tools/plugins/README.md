# 插件清单规范

每个插件是一个独立目录，目录内放一份 `plugin.json`；主程序启动时递归扫描本目录下的所有 `plugin.json` 完成导入。插件之间彼此独立，可单独增删。

## 清单字段

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `id` | 是 | 唯一标识，重名时先扫描到的生效 |
| `name` | 是 | 显示名称 |
| `version` | 否 | 版本号 |
| `description` | 否 | 简介 |
| `tasks` | 是 | 任务数组，见下 |
| `executable` | 是 | 可执行文件路径，相对本清单目录 |
| `protocol` | 否 | `json`（统一行协议，默认）或 `image-to-text`（旧式外部 OCR） |

`tasks` 可用值：`ocr` / `inpaint` / `upscale` / `restore` / `detectfaces` / `detectplates` / `embed`。

## 当前插件

| 目录 | 任务 | 可执行文件 |
| --- | --- | --- |
| `vision/` | 全部 7 项：OCR / 涂抹删除 / 放大 / 修复 / 人脸车牌检测 / 相似图 | `VisionPlugin/publish/yuehua-vision.exe` |

一个 exe 承载全部任务，一个常驻进程、一条行协议连接；模型按任务懒加载并复用。

## 统一行协议

`stdin` 每行一条 JSON 请求，`stdout` 每行一条 JSON 响应（进程常驻，`quit` 退出）。`id` 回显请求序号，`cmd` 分派任务：

| cmd | 字段 | 响应 |
| --- | --- | --- |
| `ping` | — | `pong`（版本握手） |
| `run` | `task` / `input` / `output` / `mask` / `strength` | `done`（结果写到 output） |
| `ocr` | `input` | `done` + `text` |
| `index` | `model` / `cache` / `size` / `files` | `progress`×N + `done` |
| `query` | `model` / `cache` / `input` / `top` | `done` + `results` |
| `quit` | — | `bye` 后退出 |

错误走 `{"ok":false,"event":"error","message":"..."}`，单条失败不杀进程。**新增功能只需加一个 cmd/task 分支 + 主程序一个调用方法**，无需新建 exe、清单或协议。

诊断入口（命令行）：`--inspect` 导出模型输入输出形状；`--bench <model> <image> [size]` 测编码速度。

## 模型树

模型集中放在共享树形目录，按功能分组：

```
tools/plugins/models/
├── ocr/                ch_PP-OCRv5_det_mobile.onnx
│                       ch_PP-OCRv5_rec_mobile.onnx
│                       ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx
├── inpaint/           lama_fp32.onnx
├── upscale/           realesrgan_x4plus.onnx
├── restore/           gfpgan_v1.4.onnx
├── detectfaces/       yunet.onnx
├── detectplates/      haarcascade_russian_plate_number.xml
└── embed/             dinov2_vits14.onnx
```

每个功能模块一个目录，对应设置页「插件」里的一项。模型不入库（`tools/plugins/models/` 已 gitignore），用 `tools/fetch-models.ps1` 一次下载（约 730MB），已完整的文件自动跳过。

## 导入流程

主程序 `PluginManager.Discover()` 扫描全部清单 → 按 `tasks` 建立任务索引 → `FindAvailable(task)` 取第一个可用插件 → `ResolveModelPath()` 解析模型路径。

所有任务经 `VisionClient`（`src/Yuehua/Services/VisionClient.cs`）走同一条常驻行协议连接；取消时杀进程、下次自动重建。设置 → 插件页按功能模块展示状态（插件 / 模型是否就绪）并可重新扫描。

## 构建

```powershell
dotnet publish tools/VisionPlugin -c Release -r win-x64 --self-contained false -o tools/VisionPlugin/publish
powershell -ExecutionPolicy Bypass -File tools\fetch-models.ps1
```
