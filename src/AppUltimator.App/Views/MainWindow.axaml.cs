using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AppUltimator.App.ViewModels;

namespace AppUltimator.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        TrySetIcon();
    }

    public MainWindow(MainViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        viewModel.OpenUrl = async uri =>
        {
            if (Launcher is { } launcher)
            {
                await launcher.LaunchUriAsync(uri);
            }
        };
        // Closing during an update would leave an installer running with nobody watching it.
        Closing += (_, e) =>
        {
            if ((viewModel.Phase == AppPhase.Updating || viewModel.Install.IsInstalling || viewModel.Uninstall.IsWorking) && e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
                viewModel.RequestStop();
                viewModel.Install.RequestStop();
                viewModel.Uninstall.RequestStop();
            }
        };

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && (viewModel.IsInstallPage ? viewModel.Install.IsBrowsing : viewModel.IsUninstallPage ? viewModel.Uninstall.IsBrowsing : viewModel.ShowFilter))
            {
                (viewModel.IsInstallPage ? InstallPage.FindControl<TextBox>("SearchBox")
                    : viewModel.IsUninstallPage ? UninstallPage.FindControl<TextBox>("SearchBox")
                    : this.FindControl<TextBox>("FilterBox"))?.Focus(NavigationMethod.Tab);
                e.Handled = true;
            }
        });

        // Remember how the user last drove the app, so focus moved for them only shows a ring for keyboard use.
        AddHandler(KeyDownEvent, (_, _) => _lastInputWasKeyboard = true, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, _) => _lastInputWasKeyboard = false, RoutingStrategies.Tunnel);

        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsSettingsOpen) && viewModel.IsSettingsOpen)
            {
                // Move focus into the pane once its 160 ms slide-in has finished.
                var method = _lastInputWasKeyboard ? NavigationMethod.Tab : NavigationMethod.Pointer;
                DispatcherTimer.RunOnce(() => this.FindControl<Button>("CloseSettingsButton")?.Focus(method), TimeSpan.FromMilliseconds(200));
            }
        };
    }

    private bool _lastInputWasKeyboard;

    private void TrySetIcon()
    {
        var uri = new Uri("avares://AppUltimator/Assets/icon.ico");
        if (AssetLoader.Exists(uri))
        {
            using var stream = AssetLoader.Open(uri);
            Icon = new WindowIcon(stream);
        }
    }

    /// <summary>Up and Down move between sections, as in any group of radio buttons.</summary>
    private void OnSectionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down && sender is Control list
            && list.GetVisualDescendants().OfType<RadioButton>().Where(r => r.IsEffectivelyVisible && r.IsEffectivelyEnabled).ToList() is { Count: > 0 } buttons
            && buttons.FindIndex(r => r.IsFocused) is >= 0 and var at)
        {
            var next = buttons[Math.Clamp(at + (e.Key == Key.Down ? 1 : -1), 0, buttons.Count - 1)];
            next.IsChecked = true;
            next.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }

    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        // Text in the open details can be selected, so clicks there must not close the row.
        if (sender is Control { DataContext: AppRowViewModel row } control && e.Source is Visual source
            && !source.GetSelfAndVisualAncestors().TakeWhile(v => v != control).Any(v => v is Button or CheckBox or Border { Name: "Details" }))
        {
            row.ToggleExpandCommand.Execute(null);
        }
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsSettingsOpen = false;
        }
    }
}
