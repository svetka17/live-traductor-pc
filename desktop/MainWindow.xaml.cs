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
    static readonly string[] Profiles = ["--hy", "--opus", "--tiny", "--base-en", "--tiny-en"];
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

    sealed record Preferences(int From, int To, int Profile, bool Original, double Size, double Shade, int Color,
        bool Pinned = false, int Acceleration = 0, bool ShortPause = false, bool SpeechGpu = false, bool Sensitive = false, bool Connected = false);
    sealed record HistoryLine(int Run, Caption Line)
    {
        public string Original => Line.Original;
        public string Result => Line.Translation ?? (Line.Final ? Line.Transcript ? "" : "Перевод не получен" : "Перевожу…");
        public string Span => Line.StartSample is long a && Line.EndSample is long b
            ? $"Звук {a/16000.0:F2}–{b/16000.0:F2} с · " + (Line.Boundary switch
            {
                "limit" => "принудительный разрез", "valley" => "внутренняя пауза",
                "pause" => "пауза", "idle" => "нет пакетов", _ => "конец входа"
            }) + Environment.NewLine : "";
        public string Review => Line.Translation is string ru &&
            Lecture.Missing(Line.Original, ru) is { Length: >0 } terms
                ? "Сверьте термин в переводе · " + string.Join(", ", terms) : "";
        public string Timing => Line.Times is not { } t ? "" : Span +
            (t.Wait < 0 ? "" : $"Пауза {t.Wait} · ") + (t.Queue < 0 ? "" : $"Очередь {t.Queue} · ") +
            $"Речь {t.Asr}" + (t.Mt is long mt ? $" · Перевод {mt}" : "") +
            (Line.LatencyMs < 0 ? "" : $" · Всего {Line.LatencyMs}") + " мс";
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
        Profile.SelectedIndex = Math.Clamp(settings.Profile, 0, Profiles.Length - 1);
        ShowOriginal.IsChecked = settings.Original;
        Size.Value = settings.Size;
        Shade.Value = settings.Shade;
        ColorChoice.SelectedIndex = Math.Clamp(settings.Color, 0, 2);
        Pin.IsChecked = settings.Pinned;
        Compute.SelectedIndex = Math.Clamp(settings.Acceleration, 0, 2);
        ShortPause.IsChecked = settings.ShortPause;
        SpeechGpu.IsChecked = settings.SpeechGpu;
        Sensitive.IsChecked = settings.Sensitive;
        Connected.IsChecked = settings.Connected;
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
            if (!hotkey) Pass.Content = "Клики сквозь субтитры · клавиша занята";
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
        ShortPause.Visibility = mode == 3 ? Visibility.Collapsed : Visibility.Visible;
        if (mode == 2) AsrOnly.IsChecked = false;
        AsrOnly.IsEnabled = mode != 2;
        Start.Content = mode == 3 ? "Открыть WAV" : "▶  Старт";
        LanguageChanged(this, e);
    }

    void LanguageChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        bool only = AsrOnly.IsChecked == true;
        if (only && AsrProfile.Visibility != Visibility.Visible)
            AsrProfile.SelectedIndex = Math.Max(0, Profile.SelectedIndex - 1);
        bool en = From.SelectedIndex == 2;
        if (!en && AsrProfile.SelectedIndex >= 2) AsrProfile.SelectedIndex = 0;
        ((ComboBoxItem)AsrProfile.Items[2]).IsEnabled = ((ComboBoxItem)AsrProfile.Items[3]).IsEnabled = en;
        Connected.IsEnabled = !only;
        GroupingChanged(this, e);
        To.IsEnabled = Swap.IsEnabled = ShowOriginal.IsEnabled = !only;
        AsrProfile.Visibility = only ? Visibility.Visible : Visibility.Collapsed;
        Profile.Visibility = only ? Visibility.Collapsed : Visibility.Visible;
        if (run == null && last?.Transcript != only) { last = null; UpdateOverlay(); }
        bool opus = Mode.SelectedIndex != 2 && From.SelectedIndex is 0 or 2 && To.SelectedIndex == 1;
        bool english = opus && From.SelectedIndex == 2;
        if (!opus || !english && Profile.SelectedIndex >= 3) Profile.SelectedIndex = 0;
        ((ComboBoxItem)Profile.Items[3]).IsEnabled = ((ComboBoxItem)Profile.Items[4]).IsEnabled = english;
        ((ComboBoxItem)Profile.Items[1]).IsEnabled = ((ComboBoxItem)Profile.Items[2]).IsEnabled = opus;
        ProfileChanged(this, e);
    }

    void GroupingChanged(object sender, RoutedEventArgs e)
    {
        if (ShortPause == null) return;
        ShortPause.IsEnabled = Connected.IsChecked != true || AsrOnly.IsChecked == true;
        ShortPause.ToolTip = ShortPause.IsEnabled
            ? "Со следующей фразы. Короткие паузы могут разделить предложение."
            : "Связный перевод использует собственную паузу. Чтобы перейти на 320 мс, остановите сеанс и отключите его.";
        ToolTipService.SetShowOnDisabled(ShortPause, true);
    }

    void ProfileChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        Compute.Visibility = Profile.SelectedIndex == 0 && AsrOnly.IsChecked != true
            ? Visibility.Visible : Visibility.Collapsed;
    }

    void PinChanged(object sender, RoutedEventArgs e) => Topmost = Pin.IsChecked == true;

    string SelectedProfile()
    {
        if (AsrOnly.IsChecked == true) return AsrProfile.SelectedIndex switch { 1 => "--tiny", 2 => "--base-en", 3 => "--tiny-en", _ => "--hy" };
        return Profile.SelectedIndex == 0
            ? Compute.SelectedIndex switch { 1 => "--auto", 2 => "--vulkan", _ => "--hy" }
            : Profiles[Profile.SelectedIndex];
    }

    string DownloadProfile()
    {
        if (AsrOnly.IsChecked == true) return AsrProfile.SelectedIndex switch { 1 => "TinyAsr", 2 => "EnglishBaseAsr", 3 => "EnglishTinyAsr", _ => "BaseAsr" };
        if (Profile.SelectedIndex == 0) return "Hy";
        if (Profile.SelectedIndex >= 3) return Profile.SelectedIndex == 3 ? "EnglishBase" : "EnglishTiny";
        return (Profile.SelectedIndex == 1 ? "Opus" : "Tiny") + (From.SelectedIndex == 2 ? "En" : "");
    }

    void SwapClick(object sender, RoutedEventArgs e) =>
        (From.SelectedIndex, To.SelectedIndex) = (To.SelectedIndex, From.SelectedIndex);

    CancellationTokenSource? download;
    async void ModelsClick(object sender, RoutedEventArgs e)
    {
        if (download != null) { download.Cancel(); return; }
        if (run != null || readingDevices) return;
        var folder = Path.Combine(AppContext.BaseDirectory, "models");
        var files = ModelFiles.Required(SelectedProfile(), true, AsrOnly.IsChecked != true, Codes[From.SelectedIndex]).ToArray();
        var missing = files.Where(f => !File.Exists(Path.Combine(folder, f))).Sum(ModelFiles.Size);
        var command = $@".\scripts\Get-Models.ps1 -AppDir . -Profile {DownloadProfile()}";
        var answer = MessageBox.Show(this,
            "Выбранный комплект\n" + string.Join("\n", files) +
            $"\n\nДа — проверить SHA-256 и скачать недостающее с huggingface.co по HTTPS (до {Math.Ceiling(missing / 1000000d)} МБ)." +
            $"\nНет — скопировать команду PowerShell\n{command}\nОтмена — закрыть. Ручная установка описана в docs/models.md.",
            "Модели", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.No) Copy(command);
        if (answer != MessageBoxResult.Yes) return;
        using var cancel = download = new CancellationTokenSource(TimeSpan.FromHours(2));
        Models.Content = "Отмена";
        Start.IsEnabled = Inputs.IsEnabled = false;
        var progress = new Progress<string>(value => { if (download == cancel) Status.Text = value; });
        try
        {
            using var client = new System.Net.Http.HttpClient();
            await Task.Run(() => Installer.Prepare(folder, files, client, progress, cancel.Token));
            Status.Text = "Модели проверены. Можно начинать.";
        }
        catch (OperationCanceledException) { Status.Text = "Загрузка отменена или истекло время ожидания."; }
        catch (InvalidDataException ex) { Status.Text = ex.Message; }
        catch { Status.Text = "Проверьте сеть, место и доступ к папке. Ручная установка в docs/models.md."; }
        finally
        {
            download = null;
            Models.Content = "Модели";
            Start.IsEnabled = Inputs.IsEnabled = true;
            if (closeRequested) Close();
        }
    }

    void ShowLine(Caption line, int? sessionId = null)
    {
        Dispatcher.VerifyAccess();
        if (sessionId.HasValue && sessionId != generation) return;
        if (line.Times?.SpeechEnd is long end)
            line = line with { LatencyMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(end).TotalMilliseconds };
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
        // History may show drafts. Captions advance only to a complete, newer result.
        if (line.Final && (line.Transcript || !string.IsNullOrWhiteSpace(line.Translation)) &&
            (last == null || line.Id > last.Id))
        {
            last = line;
            UpdateOverlay();
        }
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
        run?.ClearContext();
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
        if (msg == 0x21 && Pin.IsMouseOver)
        {
            handled = true;
            return new IntPtr(3); // MA_NOACTIVATE for the pin only.
        }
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
        PassNote.Visibility = Pass.IsChecked == true && ShowOverlay.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PassNote.Text = "Клики проходят сквозь субтитры. Перемещение и изменение ширины отключены. " +
            (hotkey ? "Нажмите Ctrl+Alt+L или снимите галочку в «Вид»." : "Снимите галочку в «Вид».");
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
        overlay.StyleCaption(Size.Value, Shade.Value, ColorChoice.SelectedIndex, Pass.IsChecked == true, ShowOriginal.IsChecked == true, hotkey);
        overlay.Render(last, Status.Text, microphone);
    }

    void ClosingPanel(object? sender, CancelEventArgs e)
    {
        if (download != null)
        {
            e.Cancel = closeRequested = true;
            download.Cancel();
            return;
        }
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
                ShowOriginal.IsChecked == true, Size.Value, Shade.Value, ColorChoice.SelectedIndex,
                Pin.IsChecked == true, Compute.SelectedIndex, ShortPause.IsChecked == true, SpeechGpu.IsChecked == true, Sensitive.IsChecked == true, Connected.IsChecked == true);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(prefs));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal async Task SmokeTestAsync(string? fixture, string? mode)
    {
        ShowOverlay.IsChecked = true;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        overlay.CheckHandles(value => Pass.IsChecked = value);
        Pin.IsChecked = true;
        if (!Topmost || !overlay.Topmost) throw new InvalidOperationException();
        Pin.IsChecked = false;
        if (Topmost || !overlay.Topmost) throw new InvalidOperationException();
        var test = new Caption("loopback", 1, DateTime.Now, "Gracias", null, false, 0);
        var technical = new HistoryLine(1, test with { Original = "SQL Server", Translation = "Сервер", Final = true });
        if (!technical.Review.Contains("SQL Server") || technical.Original != "SQL Server")
            throw new InvalidOperationException();
        ShowOriginal.IsChecked = false;
        ShowLine(test);
        if (overlay.DisplayText.Contains(test.Original)) throw new InvalidOperationException();
        ClearClick(this, new RoutedEventArgs());
        ShowLine(test with { Translation = "Спасибо", Final = true });
        if (history.Count != 0 || pending.Count != 0 || last != null || overlay.DisplayText.Contains("Спасибо"))
            throw new InvalidOperationException();
        ShowOriginal.IsChecked = true;
        ShowLine(test);
        if (overlay.DisplayText.Contains(test.Original)) throw new InvalidOperationException();
        ShowLine(test with { Translation = "Спасибо", Final = true });
        if (overlay.Pair != ("Gracias", "Спасибо")) throw new InvalidOperationException();
        UpdateLayout();
        if (!overlay.IsVisible || history.Count != 1 || history[0].Result != "Спасибо") throw new InvalidOperationException();
        var second = test with { Id = 2, Original = "Hello" };
        ShowLine(second);
        if (overlay.Pair != ("Gracias", "Спасибо") || history[1].Original != "Hello") throw new InvalidOperationException();
        ShowOriginal.IsChecked = false;
        if (overlay.Pair != ("", "Спасибо")) throw new InvalidOperationException();
        ShowLine(second with { Translation = "Привет", Final = true });
        if (overlay.Pair != ("", "Привет")) throw new InvalidOperationException();
        ShowLine(test with { Id = 3, Original = "Hidden" });
        if (overlay.Pair != ("", "Привет")) throw new InvalidOperationException();
        ShowOriginal.IsChecked = true;
        if (overlay.Pair != ("Hello", "Привет")) throw new InvalidOperationException();
        ShowLine(test with { Id = 4, Original = "Yes", Translation = "Да", Final = true });
        ShowLine(test with { Id = 3, Original = "Hidden", Translation = "Скрыто", Final = true });
        ShowLine(test with { Id = 5, Translation = "Старый сеанс", Final = true }, generation - 1);
        if (overlay.Pair != ("Yes", "Да") || history.Count != 4) throw new InvalidOperationException();
        ClearClick(this, new RoutedEventArgs());
        From.SelectedIndex = 2;
        Profile.SelectedIndex = 4;
        From.SelectedIndex = 0;
        if (SelectedProfile() == "--tiny-en") throw new InvalidOperationException();
        Mode.SelectedIndex = 2;
        if (history.Count != 0 || Mic.Visibility != Visibility.Visible || run != null) throw new InvalidOperationException();
        Mode.SelectedIndex = 0;
        Connected.IsChecked = true;
        if (ShortPause.IsEnabled) throw new InvalidOperationException();
        Connected.IsChecked = false;
        Inputs.IsEnabled = false;
        Ready("test");
        if (!Start.IsEnabled || !Start.Content.ToString()!.Contains("Пауза") ||
            !ShortPause.IsEnabled || !ShowOriginal.IsEnabled || !Pin.IsEnabled || !Size.IsEnabled || Profile.IsEnabled)
            throw new InvalidOperationException();
        Finish("");
        if (!Start.Content.ToString()!.Contains("Старт") || !Profile.IsEnabled) throw new InvalidOperationException();
        if (fixture == null) return;
        Mode.SelectedIndex = 3;
        From.SelectedIndex = mode == null ? 0 : 2;
        To.SelectedIndex = 1;
        Profile.SelectedIndex = mode == "en" ? 3 : 2;
        SpeechGpu.IsChecked = mode == "en";
        if (mode == "en")
        {
            AsrOnly.IsChecked = true;
            if (DownloadProfile() != "EnglishBaseAsr" || SelectedProfile() != "--base-en")
                throw new InvalidOperationException();
        }
        AsrOnly.IsChecked = mode == "asr";
        bool only = AsrOnly.IsChecked == true;
        if (To.IsEnabled == only || Swap.IsEnabled == only || ShowOriginal.IsEnabled == only ||
            DownloadProfile() != (only ? "TinyAsr" : mode == null ? "Tiny" : "EnglishBase"))
            throw new InvalidOperationException();
        await LaunchAsync(new ConversationOptions("replay", fixture, "", SelectedProfile(),
            new Direction(Codes[From.SelectedIndex], "ru"), only, false, SpeechGpu: SpeechGpu.IsChecked == true));
        if (history.Count != 1 || !history[0].Line.Final || run != null) throw new InvalidOperationException();
        var final = history[0].Line;
        if (only)
        {
            if (final.Translation != null || final.Times?.Mt != null || !final.Transcript ||
                overlay.Pair != ("", final.Original)) throw new InvalidOperationException();
        }
        else if (final.Translation?.Contains("спасибо", StringComparison.OrdinalIgnoreCase) != true ||
            overlay.Pair != (final.Original, final.Translation)) throw new InvalidOperationException();
    }
}
