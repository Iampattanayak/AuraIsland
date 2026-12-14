using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AuraIsland.App.Coordination;
using AuraIsland.Rendering;
using SkiaSharp;

namespace AuraIsland.App.Views;

/// <summary>
/// Thin WPF overlay shell. All logic lives in IslandCoordinator and modular services/modules.
/// </summary>
public partial class IslandOverlayWindow : Window
{
    private readonly IslandCoordinator _coordinator;
    private readonly Action _openSettings;
    private readonly Action _shutdown;
    private Point _dragStartDip;
    private bool _dragCandidate;

    public IslandOverlayWindow(IslandCoordinator coordinator, Action openSettings, Action shutdown)
    {
        _coordinator = coordinator;
        _openSettings = openSettings;
        _shutdown = shutdown;
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    public void ShowCommandInput(string initialText = "", bool isLightTheme = false)
    {
        double scale = Math.Clamp(_coordinator.Settings.PillScale, 0.8, 1.5);
        double topOffset = _coordinator.Settings.TopMarginDip + ((IslandRenderContext.ExpandedHeaderHeight + 13.0) * scale);
        CommandInputBox.Width = 448.0 * scale;
        CommandInputBox.Height = 26.0 * scale;
        CommandInputBox.FontSize = 13.0 * scale;
        CommandInputBox.Margin = new Thickness(0, topOffset, 0, 0);

        if (isLightTheme)
        {
            CommandInputBox.Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42));
            CommandInputBox.CaretBrush = new SolidColorBrush(Color.FromRgb(79, 70, 229));
        }
        else
        {
            CommandInputBox.Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252));
            CommandInputBox.CaretBrush = new SolidColorBrush(Color.FromRgb(165, 180, 252));
        }

        CommandInputBox.Text = initialText;
        CommandInputBox.Visibility = Visibility.Visible;
        CommandInputBox.Focus();
        CommandInputBox.CaretIndex = CommandInputBox.Text.Length;
    }

    public void HideCommandInput()
    {
        if (CommandInputBox.Visibility == Visibility.Visible)
        {
            CommandInputBox.Visibility = Visibility.Collapsed;
            CommandInputBox.Text = string.Empty;
        }
    }

    private async void OnSourceInitialized(object? sender, EventArgs e)
    {
        await _coordinator.AttachAndStartAsync(
            this,
            SkiaCanvas,
            ShowCommandInput,
            HideCommandInput,
            _openSettings,
            _shutdown,
            CancellationToken.None);
    }

    private void OnCommandTextChanged(object sender, TextChangedEventArgs e)
    {
        if (CommandInputBox.Visibility == Visibility.Visible)
        {
            _coordinator.HandleCommandQueryChanged(CommandInputBox.Text);
        }
    }

    private void OnCommandPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                _coordinator.ExecuteSelectedCommand();
                e.Handled = true;
                break;
            case Key.Up:
                _coordinator.MoveCommandSelection(-1);
                e.Handled = true;
                break;
            case Key.Down:
                _coordinator.MoveCommandSelection(1);
                e.Handled = true;
                break;
            case Key.Escape:
                _coordinator.CloseCommandBar();
                e.Handled = true;
                break;
        }
    }

    private void OnCommandLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Point cursor = Mouse.GetPosition(SkiaCanvas);
        SKRect pill = SkiaCanvas.CurrentPillRectDip;
        if (pill.Contains((float)cursor.X, (float)cursor.Y))
        {
            _coordinator.HandleCommandBoxFocusLostInsidePill();
            return;
        }

        _coordinator.CloseCommandBar();
    }

    private void OnCanvasMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point pt = e.GetPosition(SkiaCanvas);
        _dragStartDip = pt;
        _dragCandidate = true;
        _coordinator.HandlePointerDown(pt.X, pt.Y);
        e.Handled = true;
    }

    private void OnCanvasMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = false;
        _coordinator.HandlePointerUp();
    }

    private void OnCanvasMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point pt = e.GetPosition(SkiaCanvas);
        _coordinator.HandleSecondaryPointerDown(pt.X, pt.Y);
        e.Handled = true;
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        Point pt = e.GetPosition(SkiaCanvas);
        if (_dragCandidate && e.LeftButton == MouseButtonState.Pressed)
        {
            if (Math.Abs(pt.X - _dragStartDip.X) > 6 || Math.Abs(pt.Y - _dragStartDip.Y) > 6)
            {
                _dragCandidate = false;
                string? filePath = _coordinator.TryGetDragOutFilePath(_dragStartDip.X, _dragStartDip.Y);
                if (!string.IsNullOrEmpty(filePath))
                {
                    DragDrop.DoDragDrop(SkiaCanvas, new DataObject(DataFormats.FileDrop, new[] { filePath }), DragDropEffects.Copy);
                    return;
                }
            }
        }
        else if (e.LeftButton == MouseButtonState.Released)
        {
            _dragCandidate = false;
        }

        _coordinator.HandlePointerMove(pt.X, pt.Y);
    }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Point pt = e.GetPosition(SkiaCanvas);
        _coordinator.HandleMouseWheel(pt.X, pt.Y, e.Delta);
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            _coordinator.HandleExternalDragHover();
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            _coordinator.HandleFilesDropped(files);
        }
        e.Handled = true;
    }
}
