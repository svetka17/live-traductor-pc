using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LiveTraductor.Desktop;

sealed class Overlay : Window
{
    readonly TextBlock original = new() { Foreground = Brushes.Gainsboro, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock result = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock source = new() { Foreground = Brushes.Aquamarine, FontSize = 14 };
    readonly Border panel = new() { CornerRadius = new CornerRadius(14), Padding = new Thickness(20,12,20,14) };
    const int ExStyle = -20, Transparent = 0x20, NoActivate = 0x08000000;
    readonly IntPtr handle;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetStyle(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetStyle(IntPtr hwnd, int index, IntPtr value);

    public Overlay()
    {
        Title = "Субтитры";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Focusable = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        MinWidth = 340;
        MaxWidth = 2000;
        var stack = new StackPanel();
        stack.Children.Add(source);
        stack.Children.Add(original);
        stack.Children.Add(result);
        var grip = new System.Windows.Controls.Primitives.Thumb
        {
            Width = 28, Height = 6, HorizontalAlignment = HorizontalAlignment.Right,
            Cursor = Cursors.SizeWE, Background = Brushes.Gray, Margin = new Thickness(0,5,0,0)
        };
        grip.DragDelta += (_, e) => Width = Math.Clamp(ActualWidth + e.HorizontalChange, MinWidth, MaxWidth);
        stack.Children.Add(grip);
        panel.Child = stack;
        Content = panel;
        panel.MouseLeftButtonDown += (_, e) =>
        {
            if (!e.Handled && e.LeftButton == MouseButtonState.Pressed) DragMove();
        };
        Reset();
        handle = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(handle)?.AddHook(NoFocus);
    }

    static IntPtr NoFocus(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x21) { handled = true; return new IntPtr(3); }
        return IntPtr.Zero;
    }

    public void Reset()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Clamp(area.Width * .68, 340, 1250);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Bottom - Math.Min(280, area.Height * .42);
    }

    public void StyleCaption(double size, double opacity, int color, bool pass, bool showOriginal)
    {
        long flags = GetStyle(handle, ExStyle).ToInt64() | NoActivate;
        SetStyle(handle, ExStyle, new IntPtr(pass ? flags | Transparent : flags & ~Transparent));
        panel.Background = new SolidColorBrush(Color.FromArgb((byte)(opacity * 2.55), 12, 22, 38));
        original.Visibility = showOriginal ? Visibility.Visible : Visibility.Collapsed;
        original.FontSize = size * .68;
        result.FontSize = size;
        result.Foreground = color switch { 1 => Brushes.Khaki, 2 => Brushes.Aquamarine, _ => Brushes.White };
    }

    internal string DisplayText => original.Text + result.Text;

    public void Render(Caption? line, string state, bool mic)
    {
        var label = line?.Source switch { "mic" => "Я", "loopback" => "Собеседник", "replay" => "WAV", _ => "" };
        source.Text = (mic ? "● Микрофон включён   " : "") + label;
        source.Foreground = mic || line?.Source == "mic" ? Brushes.LightSalmon : Brushes.Aquamarine;
        bool translated = line?.Translation != null;
        bool hidden = original.Visibility != Visibility.Visible;
        original.Text = translated && !hidden ? line!.Original : "";
        result.Text = line switch
        {
            null => state,
            { Final: false } when hidden => "Перевожу…",
            _ => line.Translation ?? line.Original
        };
    }
}
