using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using Yuehua.Services;
using Yuehua.ViewModels;

namespace Yuehua.Views;

/// <summary>设置对话框：工具条浮动样式 / 显示行为 / 浮动位置复位。改动即时生效并落盘。</summary>
public partial class SettingsDialog : Window
{
    private readonly MainViewModel _vm;

    /// <summary>仅用于 XAML 资源可达性（Avalonia 加载器）；实际使用请传 ViewModel。</summary>
    public SettingsDialog()
    {
        InitializeComponent();
        _vm = null!;
    }

    public SettingsDialog(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        KeyBindings.Add(new KeyBinding
        {
            Gesture = KeyGesture.Parse("Escape"),
            Command = new RelayCommand(() => Close(false))
        });
        Opened += (_, _) => UiAccessibility.ApplyNames(this);
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
        => TitleBarHelper.OnPointerPressed(this, sender, e);

    private void OnCloseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close(false);

    private void OnResetPositions(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => _vm.ResetFloatPositions();

    private async void OnPickArchiveFolder(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择归档目录",
            AllowMultiple = false,
        });
        var fo = folders.FirstOrDefault();
        if (fo == null) return;
        _vm.Settings.ArchiveFolder = fo.Path.LocalPath;
        SettingsService.Save(_vm.Settings);
        _vm.RefreshArchiveFolder();
    }

    private void OnRescanPlugins(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => _vm.RefreshPlugins();

    /// <summary>打开模型树目录（不存在则创建），用户下载的模型可直接拖进去。</summary>
    private void OnOpenModelsFolder(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var root = PluginManager.FindModelsRoot()
                   ?? Path.Combine(AppContext.BaseDirectory, "tools", "plugins", "models");
        try
        {
            Directory.CreateDirectory(root);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = root,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            _vm.StatusText = "打开模型目录失败：" + ex.Message;
        }
    }
}
