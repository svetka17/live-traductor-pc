using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LiveTraductor.Desktop;

public partial class MainWindow : Window
{
    static readonly string[] Codes = ["es", "ru", "en"];
    static readonly string[] Profiles = ["--hy", "--opus", "--tiny"];
    static readonly string SettingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
    readonly bool smoke = Environment.GetCommandLineArgs().Contains("--ui-smoke");
    readonly ObservableCollection<HistoryLine> history = [];
    readonly Dictionary<(int, long), HistoryLine> pending = [];
    readonly HashSet<(int, long)> cleared = [];
    readonly Overlay overlay = new();
    Caption? last;
    bool initialized, following = true, hotkey, microphone, readingDevices;
    int generation;
    const int HotkeyId = 0x4C54;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    sealed record Preferences(int From, int To, int Profile, bool Original, double Size, double Shade, int Color);
    sealed record HistoryLine(int Run, Caption Line)
    {
        public string Original => Line.Original;
        public string Result => Line.Translation ?? (Line.Final ? "" : "Перевожу…");
        public string Accent => Line.Source == "mic" ? "#A33754" : "#126E68";
        public string Header => $"{Line.Time:HH:mm:ss}   ·   {Label}   ·   #{Run}.{Line.Id}" +
            (Line.Final && Line.LatencyMs >= 0 ? $"   ·   {Line.LatencyMs / 1000.0:F1} с" : "");
        string Label => Line.Source switch { "mic" => "Я", "loopback" => "Собеседник", _ => "WAV" };
        public string Text => $"{Header}\r\n{Original}" + (Line.Translation == null ? "" : $"\r\n{Line.Translation}");
    }

    public MainWindow()
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Height = Math.Min(Height, area.Height);
        Left = area.Right - Width;
        Top = area.Top;
        Rows.ItemsSource = history;
        From.ItemsSource = To.ItemsSource = new[] { "Испанский", "Русский", "Английский" };
        var settings = new Preferences(0, 1, 0, true, 30, 86, 0);
        try
        {
            if (!smoke && File.Exists(SettingsPath))
                settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(SettingsPath)) ?? settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        From.SelectedIndex = Math.Clamp(settings.From, 0, 2);
        To.SelectedIndex = Math.Clamp(settings.To, 0, 2);
        if (To.SelectedIndex == From.SelectedIndex) To.SelectedIndex = (From.SelectedIndex + 1) % 3;
        Profile.SelectedIndex = Math.Clamp(settings.Profile, 0, 2);
        ShowOriginal.IsChecked = settings.Original;
        Size.Value = settings.Size;
        Shade.Value = settings.Shade;
        ColorChoice.SelectedIndex = Math.Clamp(settings.Color, 0, 2);
        initialized = true;
        ModeChanged(this, null!);
        Status.Text = "Выберите источник и нажмите «Старт».";
    }

    async void LoadedPanel(object sender, RoutedEventArgs e)
    {
        if (!smoke)
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(HotkeyMessage);
            hotkey = RegisterHotKey(handle, HotkeyId, 0x4003, 0x4C);
            if (!hotkey) Pass.Content = "Пропускать щелчки · клавиша занята";
            await LoadDevices();
        }
    }

    async Task LoadDevices()
    {
        if (readingDevices || run != null) return;
        readingDevices = true;
        Refresh.IsEnabled = Start.IsEnabled = false;
        string? output = (Output.SelectedItem as DeviceChoice)?.Key;
        string? mic = (Mic.SelectedItem as DeviceChoice)?.Key;
        try
        {
            var (outs, mics) = await Task.Run(() => (WasapiInput.Devices(false), WasapiInput.Devices(true)));
            Output.ItemsSource = outs;
            Mic.ItemsSource = mics;
            Output.SelectedItem = output == null ? outs.FirstOrDefault() : outs.Find(d => d.Key == output);
            Mic.SelectedItem = mic == null ? mics.FirstOrDefault() : mics.Find(d => d.Key == mic);
            if (Output.SelectedItem == null) Status.Text = "Нет выбранного выхода. Обновите устройства или выберите WAV.";
        }
        catch { Status.Text = "Не удалось получить устройства Windows. Для проверки можно выбрать WAV."; }
        finally { Refresh.IsEnabled = Start.IsEnabled = true; readingDevices = false; }
    }

    async void RefreshClick(object sender, RoutedEventArgs e) => await LoadDevices();

    void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized) return;
        int mode = Mode.SelectedIndex;
        Output.Visibility = mode is 0 or 2 ? Visibility.Visible : Visibility.Collapsed;
        Mic.Visibility = Privacy.Visibility = mode is 1 or 2 ? Visibility.Visible : Visibility.Collapsed;
        PushToTalk.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        Refresh.Visibility = mode == 3 ? Visibility.Collapsed : Visibility.Visible;
        if (mode == 2) AsrOnly.IsChecked = false;
        AsrOnly.IsEnabled = mode != 2;
        Start.Content = mode == 3 ? "Открыть WAV" : "▶  Старт";
        LanguageChanged(this, e);
    }

    void LanguageChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        To.IsEnabled = AsrOnly.IsChecked != true;
        bool opus = Mode.SelectedIndex != 2 &&
            (AsrOnly.IsChecked == true || (From.SelectedIndex == 0 && To.SelectedIndex == 1));
        if (!opus) Profile.SelectedIndex = 0;
        ((ComboBoxItem)Profile.Items[1]).IsEnabled = ((ComboBoxItem)Profile.Items[2]).IsEnabled = opus;
    }

    void SwapClick(object sender, RoutedEventArgs e) =>
        (From.SelectedIndex, To.SelectedIndex) = (To.SelectedIndex, From.SelectedIndex);

    void ModelsClick(object sender, RoutedEventArgs e)
    {
        var profile = new[] { "Hy", "Opus", "Tiny" }[Profile.SelectedIndex];
        var folder = Path.Combine(AppContext.BaseDirectory, "models");
        var state = string.Join("\n", ModelFiles.Names.Select(f =>
            (ModelFiles.Problem(folder, f) == null ? "✓  " : "—  ") + f));
        var command = $@".\scripts\Get-Models.ps1 -AppDir . -Profile {profile}";
        if (MessageBox.Show(this, $"Модели рядом с программой (✓ — размер совпадает)\n{state}\n\nДля загрузки откройте PowerShell в папке приложения и выполните\n{command}\n\nСкопировать команду? Загрузка не начнётся автоматически.",
            "Локальные модели", MessageBoxButton.YesNo) == MessageBoxResult.Yes) Copy(command);
    }

    void ShowLine(Caption line)
    {
        var key = (generation, line.Id);
        if (cleared.Contains(key))
        {
            if (line.Final) cleared.Remove(key);
            return;
        }
        var row = new HistoryLine(generation, line);
        if (pending.Remove(key, out var previous))
        {
            int index = history.IndexOf(previous);
            if (index >= 0) history[index] = row;
            else return;
        }
        else history.Add(row);
        if (!line.Final) pending[key] = row;
        Empty.Visibility = Visibility.Collapsed;
        last = line;
        UpdateOverlay();
        if (following) Dispatcher.InvokeAsync(() => { if (following) Log.ScrollToEnd(); });
    }

    void LogScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0 && e.VerticalChange != 0)
            following = Log.ScrollableHeight - Log.VerticalOffset < 4;
    }

    void LatestClick(object sender, RoutedEventArgs e) { following = true; Log.ScrollToEnd(); }
    void ClearClick(object sender, RoutedEventArgs e)
    {
        cleared.UnionWith(pending.Keys);
        pending.Clear();
        history.Clear();
        following = true;
        last = null;
        Empty.Visibility = Visibility.Visible;
        UpdateOverlay();
    }
    void CopyRow(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is HistoryLine row) Copy(row.Text);
    }
    void Copy(string text)
    {
        try { Clipboard.SetText(text); }
        catch (ExternalException) { Status.Text = "Буфер обмена занят. Повторите копирование."; }
    }
    void ExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Текст UTF-8|*.txt", FileName = "LiveTraductor.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllText(dialog.FileName, string.Join("\r\n\r\n", history.Select(x => x.Text)), Encoding.UTF8); }
        catch { Status.Text = "Не удалось сохранить файл. Выберите доступную папку."; }
    }

    IntPtr HotkeyMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312 && w.ToInt32() == HotkeyId)
        {
            Pass.IsChecked = false;
            ShowOverlay.IsChecked = true;
            handled = true;
        }
        return IntPtr.Zero;
    }

    void StyleClick(object sender, RoutedEventArgs e) =>
        StylePanel.Visibility = StylePanel.IsVisible ? Visibility.Collapsed : Visibility.Visible;
    void ResetOverlay(object sender, RoutedEventArgs e)
    {
        Pass.IsChecked = false;
        overlay.Reset();
        ShowOverlay.IsChecked = true;
    }

    void DisplayChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        if (ShowHistory.IsChecked != true && ShowOverlay.IsChecked != true)
        {
            if (sender == ShowHistory) ShowOverlay.IsChecked = true;
            else ShowHistory.IsChecked = true;
        }
        HistoryArea.Visibility = ShowHistory.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (ShowOverlay.IsChecked == true)
        {
            if (!overlay.IsVisible) overlay.Show();
            UpdateOverlay();
        }
        else
        {
            overlay.Render(null, "", false);
            overlay.Hide();
        }
    }

    void UpdateOverlay()
    {
        if (!overlay.IsVisible) return;
        overlay.StyleCaption(Size.Value, Shade.Value, ColorChoice.SelectedIndex, Pass.IsChecked == true, ShowOriginal.IsChecked == true);
        overlay.Render(last, Status.Text, microphone);
    }

    void ClosingPanel(object? sender, CancelEventArgs e)
    {
        if (running)
        {
            e.Cancel = true;
            closeRequested = true;
            StopClick(this, new RoutedEventArgs());
            return;
        }
        run?.Dispose();
        if (hotkey) UnregisterHotKey(new WindowInteropHelper(this).Handle, HotkeyId);
        overlay.Close();
        if (smoke) return;
        try
        {
            var prefs = new Preferences(From.SelectedIndex, To.SelectedIndex, Profile.SelectedIndex,
                ShowOriginal.IsChecked == true, Size.Value, Shade.Value, ColorChoice.SelectedIndex);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(prefs));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal async Task SmokeTestAsync(string? fixture)
    {
        ShowOverlay.IsChecked = true;
        var test = new Caption("loopback", 1, DateTime.Now, "Gracias", null, false, 0);
        ShowOriginal.IsChecked = false;
        ShowLine(test);
        if (overlay.DisplayText.Contains(test.Original)) throw new InvalidOperationException();
        ClearClick(this, new RoutedEventArgs());
        ShowLine(test with { Translation = "Спасибо", Final = true });
        if (history.Count != 0 || pending.Count != 0 || last != null || overlay.DisplayText.Contains("Спасибо"))
            throw new InvalidOperationException();
        ShowOriginal.IsChecked = true;
        ShowLine(test);
        ShowLine(test with { Translation = "Спасибо", Final = true });
        UpdateLayout();
        if (!overlay.IsVisible || history.Count != 1 || history[0].Result != "Спасибо") throw new InvalidOperationException();
        ClearClick(this, new RoutedEventArgs());
        Mode.SelectedIndex = 2;
        if (history.Count != 0 || Mic.Visibility != Visibility.Visible || run != null) throw new InvalidOperationException();
        if (fixture == null) return;
        Mode.SelectedIndex = 3;
        await LaunchAsync(new ConversationOptions("replay", fixture, "", "--tiny", Direction.Default, false, false));
        if (history.Count != 1 || history[0].Line.Translation?.Contains("спасибо", StringComparison.OrdinalIgnoreCase) != true
            || !history[0].Line.Final || run != null) throw new InvalidOperationException();
    }
}
