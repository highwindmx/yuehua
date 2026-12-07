using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.Input;
using Yuehua.Services;

namespace Yuehua.Views;

/// <summary>轻量提示对话框：标题 + 消息 + 详情 + 「知道了」。用于打开失败等错误提示。</summary>
public partial class MessageDialog : Window
{
    public MessageDialog()
    {
        InitializeComponent();
        // Esc 关闭与 Enter 触发「知道了」（后者由 XAML 的 IsDefault/IsCancel 提供）
        KeyBindings.Add(new KeyBinding
        {
            Gesture = KeyGesture.Parse("Escape"),
            Command = new RelayCommand(() => Close())
        });
        Opened += (_, _) => UiAccessibility.ApplyNames(this);
    }

    public MessageDialog(string title, string message, string? detail = null) : this()
    {
        Title = title;
        MessageText.Text = message;
        DetailText.Text = detail ?? "";
        DetailText.IsVisible = !string.IsNullOrEmpty(detail);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
        => TitleBarHelper.OnPointerPressed(this, sender, e);
}
