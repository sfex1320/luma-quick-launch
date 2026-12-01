using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Luma.Host.Interop;

namespace Luma.Host.Windows;

/// <summary>A small, input-transparent cue with one pulse when the pointer enters.</summary>
internal sealed class ActivationFeedbackWindow : Window
{
    private readonly Border _line, _glow;
    private readonly ScaleTransform _spread = new(1, 1);
    private IntPtr _handle;
    private bool _hovered, _reduced, _hideIdle;
    private double _idleOpacity=.9;
    private string _mode = "hover";

    public ActivationFeedbackWindow()
    {
        Title = "Luma Activation Cue";
        WindowStyle = WindowStyle.None; AllowsTransparency = true;
        Background = Brushes.Transparent; ShowActivated = false; ShowInTaskbar = false;
        Topmost = true; IsHitTestVisible = false; ResizeMode = ResizeMode.NoResize;
        Height = 24; Width = 116;
        var grid = new Grid();
        _glow = new Border { Width = 116, Height = 24, VerticalAlignment = VerticalAlignment.Top,
            Background = new RadialGradientBrush(Color.FromArgb(170, 85, 218, 162), Colors.Transparent) { Center = new Point(.5,0), GradientOrigin = new Point(.5,0), RadiusX = .5, RadiusY = 1 },
            RenderTransform = _spread, RenderTransformOrigin = new Point(.5,0), Opacity = 0 };
        _line = new Border { Width = 64, Height = 3, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(0,0,3,3), Background = new SolidColorBrush(Color.FromRgb(34,131,92)) };
        grid.Children.Add(_glow); grid.Children.Add(_line); Content = grid;
        SourceInitialized += (_,_) => {
            _handle = new WindowInteropHelper(this).Handle;
            Win32.SetWindowLong(_handle, Win32.GWL_EXSTYLE, Win32.GetWindowLong(_handle, Win32.GWL_EXSTYLE) | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | 0x20);
            HwndSource.FromHwnd(_handle)?.AddHook((IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled) => {
                if(message == 0x0084) { handled = true; return new IntPtr(-1); }
                return IntPtr.Zero;
            });
        };
    }

    public void Position(int x,int y,int width,double scale)
    {
        if(!IsVisible) Show();
        Win32.SetWindowPos(_handle, Win32.HwndTopmost, x + (width-(int)(116*scale))/2, y, (int)(116*scale), (int)(24*scale), Win32.SWP_NOACTIVATE);
    }
    public void Configure(string mode,bool expanded,bool reduced,bool hideIdle=false)
    {
        _mode = mode; _reduced = reduced; _hideIdle=hideIdle;
        _line.Width = mode == "click" ? 88 : 64;
        _line.Height = mode == "click" ? 5 : 3;
        _idleOpacity = mode == "shortcut" && !expanded ? .25 : .9;
        _line.Background = new SolidColorBrush(expanded ? Color.FromRgb(231,162,60) : Color.FromRgb(34,131,92));
        Hover(_hovered);
    }
    public void Hover(bool hovered)
    {
        _hovered = hovered;
        _line.Opacity = _hideIdle && !hovered ? 0 : _idleOpacity;
        _glow.BeginAnimation(OpacityProperty, null); _spread.BeginAnimation(ScaleTransform.ScaleXProperty, null); _spread.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _glow.Opacity = hovered && _mode != "shortcut" ? .55 : 0;
        if(!hovered || _mode == "shortcut" || _reduced) return;
        var duration = TimeSpan.FromMilliseconds(1400);
        _glow.BeginAnimation(OpacityProperty, new DoubleAnimation(.8, _glow.Opacity, duration, FillBehavior.Stop));
        var animation = new DoubleAnimation(.55, 1, duration, FillBehavior.Stop);
        _spread.BeginAnimation(ScaleTransform.ScaleXProperty,animation); _spread.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
    }
}
