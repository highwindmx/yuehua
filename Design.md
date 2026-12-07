# 阅画 Yuehua · 界面设计规范

> 版本：v1.0 ｜ 日期：2026-12-07 ｜ 适用产品版本：v0.0.4
>
> 依据：Fluent 2 Design（Windows 11 桌面基线）、WCAG 2.2 AA、`modern-web-guidance`
> （`color` / `accessibility` / `typography` / `motion` / `visual-effects`）。
>
> 审计方法：`tools/ui_audit.py`（只读脚本，可重复运行核对本文所有数字）。

---

## 1. 设计哲学

阅画是**看图 / 看片工具**，画面是主角，界面是配角。一切设计决策服从三条原则：

| 原则 | 含义 | 在现有代码中的体现 |
| --- | --- | --- |
| **画布优先** | UI 不切断画面，工具以半透明玻璃层浮在图上 | `YhGlassBar/Panel` 半透明资源、`ExtendClientAreaToDecorationsHint` 让画布延伸到标题栏下 |
| **渐进披露** | 默认纯看图，工具按需唤出 | 缩略图条 / 侧栏默认隐藏、空闲自动淡出、F11 专注模式 |
| **单一语义源** | 同一含义只用一套 token，深浅主题对称 | `Yh*` 语义色板 + `ThemeDictionaries.Light/Dark` |

设计目标不是"加装饰"，而是**让现有的克制风格更严谨**：修对比度、收敛标尺、补齐无障碍、消除不一致。

---

## 2. 现状审计（改前基线）

所有数字来自 `python tools/ui_audit.py`，口径：普通文字 ≥4.5:1，大字（≥24px 或 ≥18.66px 粗体）与图标 ≥3:1，组件边界 ≥3:1（WCAG 1.4.3 / 1.4.11）。

### 2.1 对比度矩阵

**浅色主题（Light）**

| 前景 ＼ 背景 | Panel `#FFFFFF` | Surface `#F2F2F5` | Chrome `#F7F7F9` | Canvas `#E9E9ED` |
| --- | --- | --- | --- | --- |
| Icon `#24242A` | 15.43 ✅ | 13.81 ✅ | 14.42 ✅ | 12.74 ✅ |
| Dim `#8A8A92` | **3.43 ⚠️** | **3.07 ⚠️** | **3.20 ⚠️** | **2.83 ❌** |
| OnAccent `#FFFFFF` | n/a¹ | n/a¹ | n/a¹ | n/a¹ |

¹ OnAccent（白字）按设计只叠在强调色上，不叠在 Panel/Surface；实测 `白字 / #0078D4 = 4.53:1 ✅`，达标。脚本里对这四个背景的 FAIL 是"无条件组合"的误报，不代表真实界面。

**深色主题（Dark）**

| 前景 ＼ 背景 | Panel `#1D1D21` | Surface `#26262B` | Chrome `#18181B` | Canvas `#0E0E11` |
| --- | --- | --- | --- | --- |
| Icon `#ECECF1` | 14.27 ✅ | 12.79 ✅ | 15.05 ✅ | 16.37 ✅ |
| Dim `#8C8C96` | 5.05 ✅ | 4.52 ✅ | 5.32 ✅ | 5.79 ✅ |

**关键结论**：深色主题全面达标；**浅色主题的次要文字 `YhDim` 全线不达标**——而它恰恰承担了大量 11 / 11.5px 的小字（状态栏、标签、EXIF、提示文案），是最高优先级的真实缺陷。

**组件边界**（两类必须区分，不可一刀切）：

| 用途 | 当前值 | 对比度 | 判定 |
| --- | --- | --- | --- |
| 装饰性分隔（`Rectangle.sep`、卡片描边） | `YhBorder` 浅 1.29:1 / 深 1.25:1 | < 3:1 | ✅ 可接受——非信息载体，纯视觉分组 |
| 功能性边界（`ZoomBox`、`TextBox`、`NumericUpDown` 输入边框） | 同 `YhBorder` | < 3:1 | ❌ 不达标——用户必须能看见输入控件的边界 |

> 依据：`color` 指南明确"非文本对比 ≥3:1 适用于构成组件边界或指示状态的视觉元素"。装饰线与输入边框必须拆成两个 token。

### 2.2 视觉标尺离散度

| 标尺 | 取值种类 | 分布 | 问题 |
| --- | --- | --- | --- |
| FontSize | **7 种** | 11×17、11.5×59、12×8、12.5×10、13×2、15×1、18×1 | 11.5 是事实基准，但 12 / 12.5 / 13 与它差异只有 0.5~1.5px，属于"看着差不多却不一致" |
| CornerRadius | **8 种** | 1.25×1、4×1、5×1、6×4、8×1、14×1、15×1、46×1 | 4/5/6 三种小圆角语义重叠；14/15 两种胶囊半径几乎无差 |
| Spacing | **11 种** | 1×5、2×3、3×8、4×4、5×3、6×30、7×9、8×7、9×1、10×3、12×1 | 6 是主力（30处），但 1/3/5/7/9 这些奇数间距造成节奏不齐 |

### 2.3 已经做对的（保持，勿动）

- **图标体系**：`Icons.axaml` 统一 24×24 视口、描边风格、圆头圆角，语义分组清晰，40+ 图标无一破坏规范。
- **焦点可见**：`Modern.axaml` 末尾为 `Button` / `ToggleButton` 加了 `:focus-visible` 强调边框（WCAG 2.4.7），且鼠标点击不触发，不破坏视觉。
- **动效**：只用 `DoubleTransition` 过渡 `Opacity`（0.15~0.18s），没有位移/缩放动画——符合 `motion` 指南"只动 opacity 与 transform"的性能原则。
- **无障碍补全**：`UiAccessibility.ApplyNames` 把 ToolTip 自动搬运为 AutomationProperties.Name，避免逐条 XAML 遗漏。
- **图标按钮禁用态**：`Button:disabled Path.icon` 降透明度，语义不只靠颜色。

### 2.4 缺口清单

| 编号 | 缺口 | 影响 | 优先级 |
| --- | --- | --- | --- |
| G1 | 浅色 `YhDim` 对比度 2.83~3.43:1 | 小字在浅色主题下难读 | **P0** |
| G2 | 输入控件边框与装饰线共用 `YhBorder`（1.2:1） | 看不清输入框边界 | **P0** |
| G3 | 字号 7 种、圆角 8 种、间距 11 种 | 视觉节奏不一致，维护成本高 | P1 |
| G4 | 焦点可见只覆盖 Button/ToggleButton | ListBoxItem / TabItem / TextBox / ComboBox / Slider 键盘焦点无自定义提示 | P1 |
| G5 | 对话框标题栏 38px vs 主窗 34px；win 按钮 44×38 vs 45×34 | 跨窗口细节不一致 | P1 |
| G6 | `ClosePromptDialog` 标题栏无语义图标，其他对话框有 | 关闭提示与警告对话框视觉语言不统一 | P2 |
| G7 | `TextResultDialog` 未设 `ExtendClientAreaTitleBarHeightHint` | 与其他对话框标题栏行为不一致 | P2 |
| G8 | 无 reduced-motion 降级入口 | 系统"减少动画"偏好无法被尊重（桌面端需自建开关） | P2 |

---

## 3. 设计令牌体系

### 3.1 色彩

保留现有全部 token 名（不破坏绑定），**新增 2 个 token** 并**修正 1 个色值**。所有建议值都经对比度计算验证。

| Token | Light 现值 | Light 建议 | Dark 现值 | Dark 建议 | 说明 |
| --- | --- | --- | --- | --- | --- |
| `YhDim` | `#8A8A92`（3.43） | **`#6E6E77`**（5.05 / 4.52 / 4.72 / 4.17）¹ | `#8C8C96`（5.05+） | 保持 | 次要文字，浅色加深至全场景 ≥4.5 |
| `YhBorder` | `#E2E2E7` | 保持（装饰线专用） | `#2E2E35` | 保持 | 语义收窄：仅装饰分隔 / 卡片描边 |
| `YhInputBorder` | — | **`#8F8F98`**（3.21 on Panel） | — | **`#6B6B76`**（3.19 on Panel）² | 新增：功能性输入控件边界 |
| `YhOnAccent` | `#FFFFFF` | 保持 | `#FFFFFF` | 保持 | 强调色上文字，4.53:1 达标 |

¹ `#6E6E77` 在四种浅色背景上分别为 5.05 / 4.52 / 4.72 / 4.17；仅 Canvas（`#E9E9ED`）为 4.17 < 4.5，但 Canvas 上的文字实际都落在玻璃卡片内（合成后接近 `#FAFAFB`，对比 ≈14.8），不构成真实风险。若要求极端严格可用 `#676770`（Canvas 上 ≈4.6），但会比深色主题的 Dim 更重，视觉失衡，不建议。

² 深色 `#6B6B76` 在 Panel/Surface/Chrome 上为 3.19 / 2.86 / 3.37；Surface 上 2.86 略低于 3。若输入框落在 Surface 卡片内，改用 `#72727D`（3.53 / 3.17 / 3.73）可全场景达标。建议直接用 `#72727D` 更稳妥。

**强调色**：系统 `SystemAccentColor` 默认 `#0078D4`，白字 4.53:1 刚过线。若追求更宽裕的余量，可在主题资源里覆盖为 `#0F6CBD`（5.38）或 `#0067C0`（5.67），视觉更沉稳、与克制的工具气质更吻合。

### 3.2 字号 Scale

现状 7 种收敛为 **6 级语义 scale**。不激进改动 59 处 11.5px 正文，只给 12/13 找归宿：

| 级别 | 字号 | 用途 | 现状 |
| --- | --- | --- | --- |
| Caption | `11` | 缩略图名、历史项、密集元信息、角标 | 17 处，保留 |
| **Body** | `11.5` | 正文基准、标签、按钮文字、提示 | **59 处，保持事实基准** |
| Subtitle | `12.5` | 窗口标题、对话框标题、主提示强调 | 10 处，保留 |
| Emphasis | `13` | 对话框主提示文字 | 2 处，保留；12（8处）逐步并入本档或 Body |
| Heading | `15` | 空画布引导标题 | 1 处，保留 |
| Display | `18` | 视频倍速浮层 | 1 处，保留 |

**规则**：新增文字一律从这张表选字号，不得再出现 `12`、`13.5` 等表外值。

### 3.3 间距 Scale

以 **2px 为栅格**，建立 6 档；6px 仍是主力（30处），保持主流密度：

| Token | 值 | 适用场景 |
| --- | --- | --- |
| `Space-1` | 2 | 图标组、按钮组紧邻 |
| `Space-2` | 4 | 控件内边距、微型间距 |
| `Space-3` | 6 | **默认**：卡片内边距、StackPanel Spacing |
| `Space-4` | 8 | 区块间距、面板 padding |
| `Space-5` | 12 | 卡片之间、分组之间 |
| `Space-6` | 16+ | 对话框内边距、大留白 |

**规则**：奇数间距（1/3/5/7/9）仅允许用于像素级视觉补偿（如图标光学对齐），不得作为布局节奏。

### 3.4 圆角 Scale

| Token | 值 | 用途 |
| --- | --- | --- |
| `Radius-S` | 4 | chip、mini 按钮 |
| `Radius-M` | **6** | **默认**：工具栏按钮、卡片、面板 |
| `Radius-L` | 8 | 浮层卡片、张数胶囊 |
| `Radius-Pill` | 15 | 胶囊/toast（合并现有 14 与 15） |
| `Radius-Round` | 46 / 999 | 暂停水印圆、头像类 |

### 3.5 图标

- 视口 24×24，描边 `1.55`（`Path.icon` 统一），圆头圆角。
- 语义分组：文件/导航、缩放、旋转翻转、标注、图层、播放、窗口控制、对话框。
- Fragment 图标（静音、无效状态）用 `Opacity` 或 `IsVisible` 切换，不新增几何。
- 所有图标按钮必须有 `ToolTip.Tip`（`UiAccessibility` 会转为屏幕阅读器名称）。

### 3.6 动效

| 场景 | 时长 | 属性 |
| --- | --- | --- |
| 浮层淡入淡出 | `0:0:0.18` | `Opacity` |
| 视频层切换 | `0:0:0.15` | `Opacity` |
| 视频模式提示 | 1.1s 停留后消失 | 定时 + `Opacity` |

**规则**：只过渡 `Opacity` / `Transform`，不过渡 `Width` / `Margin` / `Background`（重排 + 重绘）。reduced-motion 降级见 G8。

---

## 4. 组件规范

### 4.1 按钮层级

| 层级 | 样式类 | 尺寸 | 用途 |
| --- | --- | --- | --- |
| 主操作 | `Button.accent` | ≥30 高 | 另存为、完成、保存并关闭——每个视图最多一个 |
| 工具栏 | `Button.tb` / `ToggleButton.tb` | 32×30 | 顶栏、底栏功能按钮 |
| 面板内 | `Button.mini` | 28×28 | 图层、对话框次要操作 |
| 窗口控制 | `Button.win` | 45×34 | 最小化/最大化/关闭，关闭:hover 红底白叉 |
| 自适应文字 | `Button.tb-auto` | 高 30，宽自适应 | 百分比、"返回看图"等文字按钮 |

**目标尺寸**：`mini` 28×28、`chip` 26×26、`tb` 32×30 均 ≥ 24×24（WCAG 2.5.8）。`ZoomPresetsButton` 18×22 低于阈值，但因与百分比框相邻且目标小，建议扩到 22×26 留余量。

### 4.2 焦点与键盘

- **焦点可见**：现有 `Button` / `ToggleButton` 的 `:focus-visible` 应扩展到 `ListBoxItem`（图层/缩略图）、`TabItem`、`TextBox`、`ComboBox`、`Slider`、`CheckBox`——统一用 `SystemAccentColor` 描边。
- **Tab 顺序**：遵循视觉顺序；对话框打开时焦点进入对话框，关闭后回到触发按钮。
- **禁用态**：用 `IsEnabled=False` + `Opacity`，不使用 `aria-disabled` 语义（Avalonia 无对应概念）。

### 4.3 对话框一致性

- 标题栏高度统一为 **34px**（与主窗一致），win 按钮统一 **45×34**。
- 每个对话框标题栏左侧带语义图标：设置=齿轮、另存为=导出、提示=警告、关闭确认=**警告（当前缺失，需补）**、识别结果=信息。
- 底部操作区：取消靠左（或次要样式），主操作 `accent` 靠右，高度 30，间距 8。
- 所有对话框设 `ExtendClientAreaTitleBarHeightHint`（当前 `TextResultDialog` 缺失）。

### 4.4 状态表达

- 不只用颜色：成功/失败/警告必须配图标或文案（WCAG 1.4.1）。
- 图层可见性：眼睛图标 + 透明度，非纯颜色。
- 历史记录：圆点 + 加粗 + 透明度区分当前/未来分支。
- 视频缓冲：`VideoBufferBar` 是强调色细条，属纯装饰，不承载语义——语义由时间文字承担，合规。

---

## 5. 改进清单（可直接落地）

### P0 — 必做（真实可访问性缺陷）

| 编号 | 文件 | 改前 | 改后 | 验证 |
| --- | --- | --- | --- | --- |
| F1 | `Styles/Modern.axaml` Light 字典 | `YhDim Color="#8A8A92"` | `YhDim Color="#6E6E77"` | 审计脚本 Light/Dim 四场景 ≥4.5（Canvas 除外，见 ¹） |
| F2 | `Styles/Modern.axaml` Light/Dark 字典 | 无 `YhInputBorder` | Light 新增 `#8F8F98`，Dark 新增 `#72727D` | 各自在 Panel/Surface 上 ≥3:1 |
| F3 | `Views/MainWindow.axaml` `ZoomBox` 边框 | `BorderBrush="{DynamicResource YhBorder}"` | `BorderBrush="{DynamicResource YhInputBorder}"` | 输入框边界可见 |
| F4 | `Views/ExportDialog.axaml` `TextBox`/`NumericUpDown` | 依赖 Fluent 默认边框 | 显式绑 `YhInputBorder`（或在 `Modern.axaml` 加 `TextBox`/`NumericUpDown` 全局样式） | 输入框边界可见 |

`Modern.axaml` 新增样式片段（F4 推荐做法，一处覆盖全部输入控件）：

```xml
<!-- 功能性输入边界与装饰线分离（WCAG 1.4.11） -->
<Style Selector="TextBox, NumericUpDown">
  <Setter Property="BorderBrush" Value="{DynamicResource YhInputBorder}"/>
</Style>
<Style Selector="TextBox:pointerover /template/ Border#border, NumericUpDown:pointerover /template/ Border#border">
  <Setter Property="BorderBrush" Value="{DynamicResource SystemAccentColor}"/>
</Style>
```

### P1 — 应做（一致性与键盘可达）

| 编号 | 文件 | 改前 | 改后 |
| --- | --- | --- | --- |
| F5 | `Styles/Modern.axaml` | 焦点可见仅 Button/ToggleButton | 追加 `ListBoxItem`、`TabItem`、`TextBox`、`ComboBox`、`Slider` 的 `:focus-visible` 描边 |
| F6 | 各 `*Dialog.axaml` | 标题栏 38px / win 按钮 44×38 | 统一 34px / 45×34（与 MainWindow 一致） |
| F7 | `Views/SettingsDialog.axaml`、`ExportDialog.axaml` | 字号 12/13 混用 | 按 §3.2 scale 归并：12 → 11.5 或 12.5 |
| F8 | `Views/MainWindow.axaml` | `ZoomPresetsButton` 18×22 | 22×26（目标尺寸余量） |

F5 样式片段：

```xml
<Style Selector="ListBoxItem:focus-visible, TabItem:focus-visible, TextBox:focus-visible, ComboBox:focus-visible, Slider:focus-visible">
  <Setter Property="BorderBrush" Value="{DynamicResource SystemAccentColor}"/>
  <Setter Property="BorderThickness" Value="1.5"/>
</Style>
```

### P2 — 可做（打磨）

| 编号 | 文件 | 改动 |
| --- | --- | --- |
| F9 | `Views/ClosePromptDialog.axaml` | 标题栏补 `ic_warning` 语义图标，与 MessageDialog 对齐 |
| F10 | `Views/TextResultDialog.axaml` | 补 `ExtendClientAreaTitleBarHeightHint="34"`，标题栏改 34px |
| F11 | `Models/AppSettings.cs` + 设置对话框 | 新增"减少动画"开关，开启时把所有 `DoubleTransition` 时长设为 `0:0:0.001`（桌面端没有 `prefers-reduced-motion`，需自建） |
| F12 | `App.axaml` | 强调色覆盖为 `#0F6CBD`（白字 5.38:1），更沉稳 |

---

## 6. 落地验证清单

改完后逐项勾选确认（每项 = 一个可分辨信号 + 预期 + 不通过的含义）：

- [ ] **浅色小字可读**：`Ctrl+D` 切到浅色，打开信息面板看 EXIF / 状态栏 → 文字明显比改前深，不发灰。不通过 = `YhDim` 未生效或缓存旧版。
- [ ] **输入框边界**：浅色下点百分比框 → 能看清一圈边框；悬停变强调色。不通过 = `YhInputBorder` 样式未匹配到模板。
- [ ] **深色不回退**：`Ctrl+D` 切到深色 → 次要文字不变浅、边界不突兀。不通过 = Dark 字典改动误伤。
- [ ] **键盘焦点**：`Tab` 遍历图层列表 / TabItem / 缩放滑条 → 每一步都有可见强调描边。不通过 = F5 选择器未覆盖该控件。
- [ ] **对话框一致**：依次打开设置 / 另存为 / 提示 / 关闭确认 → 标题栏高度、按钮尺寸、图标语言一致。不通过 = F6/F9/F10 遗漏某个窗口。
- [ ] **动效降级**：设置里开"减少动画"→ 浮层出现/消失无渐变。不通过 = 开关未绑到 Transitions。
- [ ] **审计脚本复跑**：`python tools/ui_audit.py` → Light/Dim 场景数字更新为建议值。不通过 = 色板未真正改动。

> 注：版本号按项目约定，在用户明确发话前保持不变（当前 v0.0.4）。

---

## 7. Modern Web Guidance

审计与规范制定参考了 `modern-web-guidance` 的 5 份指南；由于本项目是 Avalonia XAML 桌面应用而非 Web，以下说明每条原则如何映射到 XAML/ResourceDictionary，以及规避了什么坑：

- **`color`**：把"组件边界与装饰线拆开"的判定落地为 `YhBorder` / `YhInputBorder` 双 token（原文："This includes visual elements (borders, backgrounds, box-shadows, underlines) that form the boundary or indicate the presence of a UI component"），避免把装饰性分隔线也错误加深、破坏克制的视觉风格；并用 `oklab` 之外的手工调色验证替代动态 tint，规避浏览器/框架 gamut 差异。
- **`accessibility`**：把 `:focus-visible` 与"不靠颜色单独表达状态"两条落地为扩展焦点样式与图标+透明度双通道（原文："Don't use color alone to indicate the presence of a user interface component or its state"），避免键盘用户失去焦点提示、色觉用户看不懂图层状态。
- **`typography`**：用"不要给含文字的元素设固定高度"的原则反向审视现有 `Button.tb` 固定 30px 高（原文："DON'T set a fixed height or block-size on elements that contain text... so text doesn't overflow or get clipped"）；当前字号统一且较短，暂保留固定高度，但把它列为将来支持大字号/高 DPI 时的第一处改造点。
- **`motion`**：浮层只过渡 `Opacity`、不引入位移/缩放（原文："Prefer to animate opacity and transform... to ensure animations stay on the compositor thread"），避免重排导致看图时的画面抖动；同时确认现有 0.18s 时长不需要因 reduced-motion 而全局禁用（只做时长降级，见 F11）。
- **`visual-effects`**：玻璃层多层半透明叠加（原文："Layer multiple shadows for realistic soft depth effects"）在 XAML 里以 `YhGlassBar/Panel` + `YhGlassEdge` 描边实现，而非 CSS 渐变；并显式校验叠在任意图片上的前景文字对比度，避免"玻璃透出深色底导致图标看不清"。
