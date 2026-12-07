using Avalonia.Controls;
using Avalonia.Input;

namespace Yuehua.Services;

/// <summary>
/// 自绘标题栏的拖拽逻辑。主窗口 + 5 个对话框原本各写一份，
/// 统一到这里：一是避免改漏，二是顺手修掉「点标题栏按钮也会触发拖动」
/// （ClosePromptDialog 原来没排除 Button）。
/// </summary>
internal static class TitleBarHelper
{
    public static void OnPointerPressed(Window window, object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Button) return;   // 按钮留给 Click（ToggleButton 也继承自 Button）
        if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            window.BeginMoveDrag(e);
    }
}
