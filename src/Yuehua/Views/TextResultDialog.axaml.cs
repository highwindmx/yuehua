using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;

namespace Yuehua.Views;

public partial class TextResultDialog : Window
{
    public TextResultDialog()
    {
        InitializeComponent();
    }

    public TextResultDialog(string title, string text) : this()
    {
        Title = title;
        ResultBox.Text = text;
        KeyBindings.Add(new KeyBinding
        {
            Gesture = KeyGesture.Parse("Escape"),
            Command = new CommunityToolkit.Mvvm.Input.RelayCommand(Close),
        });
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(ResultBox.Text ?? "");
    }
}
