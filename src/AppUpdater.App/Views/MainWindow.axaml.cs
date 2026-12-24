using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using AppUpdater.App.ViewModels;

namespace AppUpdater.App.Views;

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
            if (viewModel.Phase == AppPhase.Updating && e.CloseReason == WindowCloseReason.WindowClosing)
            {
                e.Cancel = true;
                viewModel.RequestStop();
            }
        };

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && viewModel.ShowFilter)
            {
                this.FindControl<TextBox>("FilterBox")?.Focus(NavigationMethod.Tab);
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
        var uri = new Uri("avares://AppUpdater/Assets/icon.ico");
        if (AssetLoader.Exists(uri))
        {
            using var stream = AssetLoader.Open(uri);
            Icon = new WindowIcon(stream);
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
