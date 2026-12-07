using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Yuehua.Services;

/// <summary>
/// 无障碍名称补全：项目里绝大多数按钮的内容只有一个 &lt;Path&gt; 图标，
/// 人能看懂靠 ToolTip，但屏幕阅读器不会把 Tip 当作控件的 Name（WCAG 4.1.2）。
/// 这里在窗口打开后把所有「有 Tip、无 Name」的按钮统一搬运一次，
/// 避免在每个 XAML 里重复写 AutomationProperties.Name 又漏掉。
/// </summary>
internal static class UiAccessibility
{
    public static void ApplyNames(Visual root)
    {
        foreach (var visual in root.GetVisualDescendants())
        {
            if (visual is not Button button) continue;   // ToggleButton / ToolButton 均继承 Button
            if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button))) continue;

            // ToolTip.Tip 可能是绑定尚未求值的结果，只认已经落到字符串的那些；
            // 有文本内容（如「75%」「另存为」）的按钮自带名称，无需处理。
            if (ToolTip.GetTip(button) is string tip && !string.IsNullOrWhiteSpace(tip))
                AutomationProperties.SetName(button, tip);
        }
    }
}
