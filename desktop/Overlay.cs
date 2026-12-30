using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

    [StructLayout(LayoutKind.Sequential)]
    struct RectPx { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RectPx rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    readonly Thumb move = new() { Tag = "✥   Переместить субтитры", Cursor = Cursors.SizeAll,
        ToolTip = "Удерживайте левую кнопку и тяните окно, в том числе на другой монитор." };
    readonly Thumb grip = new() { Tag = "Ширина   ◢", Cursor = Cursors.SizeWE,
        HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,5,0,0),
        ToolTip = "Потяните влево или вправо, чтобы изменить ширину. Высота подстроится под текст." };
    readonly TextBlock locked = new() { FontSize = 13, Foreground = Brushes.LightSteelBlue, TextWrapping = TextWrapping.Wrap };
    bool passThrough;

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
        move.Template = grip.Template = (ControlTemplate)Application.Current.FindResource("CaptionHandle");
        move.Margin = new Thickness(0,0,0,6);
        stack.Children.Add(move);
        stack.Children.Add(locked);
        stack.Children.Add(source);
        stack.Children.Add(original);
        stack.Children.Add(result);
        stack.Children.Add(grip);
        panel.Child = stack;
        Content = panel;
        move.DragDelta += (_, e) =>
        {
            if (passThrough || !GetWindowRect(handle, out var bounds)) return;
            // WPF gives DIPs relative to the moving thumb. Preserve the native screen origin
            // (including negative coordinates), z-order and activation across monitors.
            var dpi = VisualTreeHelper.GetDpi(this);
            SetWindowPos(handle, IntPtr.Zero, bounds.Left + (int)Math.Round(e.HorizontalChange * dpi.DpiScaleX),
                bounds.Top + (int)Math.Round(e.VerticalChange * dpi.DpiScaleY), 0, 0, 0x01 | 0x04 | 0x10);
        };
        grip.DragDelta += (_, e) =>
        {
            if (!passThrough) Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, MaxWidth);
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

    public void StyleCaption(double size, double opacity, int color, bool pass, bool showOriginal, bool hotkey)
    {
        passThrough = pass;
        if (pass)
        {
            if (move.IsDragging) move.CancelDrag();
            if (grip.IsDragging) grip.CancelDrag();
        }
        move.Visibility = grip.Visibility = pass ? Visibility.Collapsed : Visibility.Visible;
        locked.Visibility = pass ? Visibility.Visible : Visibility.Collapsed;
        locked.Text = hotkey ? "Клики сквозь окно · Ctrl+Alt+L для настройки" : "Клики сквозь окно · снимите галочку в «Вид»";
        long flags = GetStyle(handle, ExStyle).ToInt64() | NoActivate;
        SetStyle(handle, ExStyle, new IntPtr(pass ? flags | Transparent : flags & ~Transparent));
        panel.Background = new SolidColorBrush(Color.FromArgb((byte)(opacity * 2.55), 12, 22, 38));
        original.Visibility = showOriginal ? Visibility.Visible : Visibility.Collapsed;
        original.FontSize = size * .68;
        result.FontSize = size;
        result.Foreground = color switch { 1 => Brushes.Khaki, 2 => Brushes.Aquamarine, _ => Brushes.White };
    }

    // Exercise the real WPF thumbs, HWND and extended styles on a Windows runner.
    internal void CheckHandles(Action<bool> setPass)
    {
        void Drag(Thumb thumb, double x, double y)
        {
            thumb.RaiseEvent(new DragDeltaEventArgs(x, y) { RoutedEvent = Thumb.DragDeltaEvent });
            UpdateLayout();
        }
        RectPx Bounds() => GetWindowRect(handle, out var r) ? r : throw new InvalidOperationException();
        UpdateLayout();
        var a = Bounds();
        double width = Width;
        Drag(move, 20, -10);
        var b = Bounds();
        if (b.Left <= a.Left || b.Top >= a.Top) throw new InvalidOperationException("move");
        Drag(grip, 32, 0);
        if (Width != width + 32) throw new InvalidOperationException("resize");
        Render(null, "WPF", false);
        UpdateLayout();
        if (Bounds().Left != b.Left || Bounds().Top != b.Top) throw new InvalidOperationException("position");
        var point = new System.Drawing.Point(b.Left + 50, b.Top + 22);
        bool hit = WindowFromPoint(point) == handle;
        setPass(true);
        Drag(move, 40, 10);
        Drag(grip, 40, 0);
        if ((GetStyle(handle, ExStyle).ToInt64() & (Transparent | NoActivate)) != (Transparent | NoActivate)
            || Bounds().Left != b.Left || Width != width + 32 || move.IsVisible || grip.IsVisible ||
            hit && WindowFromPoint(point) == handle) throw new InvalidOperationException("pass");
        setPass(false);
        Drag(move, -20, 10);
        Drag(grip, -32, 0);
        if ((GetStyle(handle, ExStyle).ToInt64() & (Transparent | NoActivate)) != NoActivate ||
            Bounds().Left != a.Left || Width != width || !move.IsVisible || !grip.IsVisible || !Topmost)
            throw new InvalidOperationException("unlock");
        Reset();
    }

    internal string DisplayText => original.Text + result.Text;
    internal (string, string) Pair => (original.Text, result.Text);

    public void Render(Caption? line, string state, bool mic)
    {
        Dispatcher.VerifyAccess();
        if (line is { Final: false } || line is { Transcript: false, Translation: null }) return;
        var label = line?.Source switch { "mic" => "Я", "loopback" => "Собеседник", "replay" => "WAV", _ => "" };
        source.Text = (mic ? "● Микрофон включён   " : "") + label + (line?.Transcript == true ? " · Распознавание без перевода" : "");
        source.Foreground = mic || line?.Source == "mic" ? Brushes.LightSalmon : Brushes.Aquamarine;
        // Commit both strings in a single Dispatcher turn, never carry text from a previous ID.
        var pair = line switch
        {
            null => ("", state),
            { Transcript: true } => ("", line.Original),
            _ => (original.Visibility == Visibility.Visible ? line.Original : "", line.Translation!)
        };
        (original.Text, result.Text) = pair;
    }
}
