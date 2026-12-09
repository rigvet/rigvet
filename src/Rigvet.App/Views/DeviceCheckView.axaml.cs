using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Rigvet.App.ViewModels;

namespace Rigvet.App.Views;

public partial class DeviceCheckView : UserControl
{
    private DeviceCheckViewModel? _vm;
    private TopLevel? _topLevel;

    public DeviceCheckView()
    {
        InitializeComponent();
        var touchpad = this.FindControl<Border>("TouchpadArea")!;
        touchpad.PointerPressed += OnTouchpadPressed;
        touchpad.PointerWheelChanged += OnTouchpadWheel;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.DeadPixelTestRequested -= OnDeadPixelTestRequested;
        }

        _vm = DataContext as DeviceCheckViewModel;
        if (_vm is not null)
        {
            _vm.DeadPixelTestRequested += OnDeadPixelTestRequested;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);

        // Tunnel so Tab, arrows and Space light their key instead of moving focus while the keyboard test is open.
        _topLevel?.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel?.RemoveHandler(KeyDownEvent, OnKeyDown);
        _topLevel = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is { KeyboardTestOpen: true } vm && vm.KeyPressed(e.PhysicalKey))
        {
            e.Handled = true;
        }
    }

    private void OnTouchpadPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsLeftButtonPressed)
        {
            vm.LeftClicked = true;
        }

        if (props.IsRightButtonPressed)
        {
            vm.RightClicked = true;
        }

        if (props.IsMiddleButtonPressed)
        {
            vm.MiddleClicked = true;
        }

        e.Handled = true;
    }

    private void OnTouchpadWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        if (e.Delta.Y > 0)
        {
            vm.ScrolledUp = true;
        }
        else if (e.Delta.Y < 0)
        {
            vm.ScrolledDown = true;
        }

        e.Handled = true;
    }

    private void OnDeadPixelTestRequested(object? sender, EventArgs e)
    {
        var window = new DeadPixelWindow();
        if (TopLevel.GetTopLevel(this) is Window owner)
        {
            window.Show(owner);
        }
        else
        {
            window.Show();
        }
    }
}
