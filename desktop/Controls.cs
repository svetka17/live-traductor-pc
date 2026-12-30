using Microsoft.Win32;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace LiveTraductor.Desktop;

public partial class MainWindow
{
    Conversation? run;
    bool running, pausing, stopping, closeRequested;
    long outputMissed, micMissed;

    ConversationOptions? SelectOptions()
    {
        string kind = new[] { "loopback", "mic", "dialog", "replay" }[Mode.SelectedIndex];
        var pair = new Direction(Codes[From.SelectedIndex], Codes[To.SelectedIndex]);
        string profile = SelectedProfile();
        bool transcribe = AsrOnly.IsChecked == true;
        pair.Validate(!transcribe, profile);
        string output = (Output.SelectedItem as DeviceChoice)?.Key ?? "";
        string mic = (Mic.SelectedItem as DeviceChoice)?.Key ?? "";
        if ((kind is "loopback" or "dialog" && output.Length == 0) ||
            (kind is "mic" or "dialog" && mic.Length == 0))
            throw new InvalidDataException("Выберите устройство. Для повторного поиска нажмите «Обновить».");
        if (kind == "replay")
        {
            var dialog = new OpenFileDialog { Filter = "PCM16 · моно · 16 кГц|*.wav" };
            if (dialog.ShowDialog(this) != true) return null;
            output = dialog.FileName;
        }
        bool hold = PushToTalk.IsChecked == true;
        if ((kind == "mic" || kind == "dialog" && !hold) &&
            MessageBox.Show(this, "После прогрева микрофон будет включён постоянно до паузы или остановки. Микрофон звонка управляется отдельно. Продолжить?",
                "Включение микрофона", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return null;
        return new ConversationOptions(kind, output, mic, profile, pair, transcribe, hold, ShortPause.IsChecked == true);
    }

    void ShowState(string message)
    {
        Status.Text = message;
        UpdateOverlay();
    }

    void Meter(CaptureState state)
    {
        if (state.Kind == "mic")
        {
            microphone = state.Active;
            Title = microphone ? "● Микрофон включён  ·  LiveTraductor" : "LiveTraductor";
            MicState.Foreground = state.Active ? Brushes.Firebrick : (Brush)FindResource("Muted");
            MicState.Text = state.Active ? "● МИКРОФОН ВКЛЮЧЁН" : "Микрофон выключен";
            MicMeter.Value = state.Active ? state.Level : 0;
            micMissed = state.Dropped;
        }
        else
        {
            OutputState.Text = state.Active ? "● Захват выхода" : "Выход выключен";
            OutputMeter.Value = state.Active ? state.Level : 0;
            outputMissed = state.Dropped;
        }
        if (outputMissed + micMissed > 0 && !pausing && !stopping)
            Status.Text = $"Перегрузка. Пропущено реплик за сеанс захвата: {outputMissed + micMissed}.";
        UpdateOverlay();
    }

    void Ready(string backend)
    {
        if (stopping || pausing) return;
        Pause.IsEnabled = Mode.SelectedIndex != 3;
        bool ptt = Mode.SelectedIndex == 2 && PushToTalk.IsChecked == true;
        Talk.Visibility = ptt ? Visibility.Visible : Visibility.Collapsed;
        ShowState(backend + " · " + (Mode.SelectedIndex switch
        {
            2 => "Диалог · мой ответ переводится в обратную сторону.",
            3 => "Распознаю WAV…",
            1 => "Выбран микрофон. Проверьте индикатор.",
            _ => "Весь звук выбранного выхода. Ожидаю речь."
        }));
    }

    async void StartClick(object sender, RoutedEventArgs e)
    {
        if (running || readingDevices || run != null) return;
        ConversationOptions? options;
        try { options = SelectOptions(); }
        catch (InvalidDataException ex) { ShowState(ex.Message); return; }
        if (options == null) return;
        await LaunchAsync(options);
    }

    async Task LaunchAsync(ConversationOptions options)
    {
        int id = ++generation;
        void Ui(Action action) => Dispatcher.InvokeAsync(() =>
        {
            if (id == generation && run != null) action();
        });
        run = new Conversation(options,
            line => Ui(() => { if (!stopping) ShowLine(line, id); }),
            state => Ui(() => Meter(state)), backend => Ui(() => Ready(backend)));
        Inputs.IsEnabled = false;
        Start.IsEnabled = false;
        Options.IsExpanded = false;
        last = null;
        await RunCycle();
    }

    async Task RunCycle()
    {
        var current = run!;
        pausing = stopping = false;
        running = Stop.IsEnabled = true;
        Pause.IsEnabled = false;
        Pause.Content = "Пауза";
        ShowState("Подготовка моделей…");
        string result = "Готово.";
        bool completed = false;
        try
        {
            await Task.Run(current.RunAsync);
            completed = true;
        }
        catch (OperationCanceledException) when (stopping) { }
        catch (Exception ex)
        {
            pausing = false;
            result = ex switch
            {
                InvalidDataException => ex.Message,
                UnauthorizedAccessException => "Нет доступа. Проверьте разрешения устройств и папок.",
                IOException => "Не удалось открыть файл или устройство.",
                _ => $"Ошибка ({ex.GetType().Name}). Проверьте модели, Visual C++ x64 и устройства."
            };
        }
        running = false;
        Talk.Visibility = Visibility.Collapsed;
        Meter(new CaptureState("mic", false, 0, 0));
        Meter(new CaptureState("loopback", false, 0, 0));
        if (pausing && !stopping)
        {
            last = null;
            Pause.Content = "Продолжить";
            Pause.IsEnabled = true;
            ShowState("Пауза. Оба устройства выключены.");
        }
        else Finish(stopping ? "Остановлено." : result, completed && !stopping && Mode.SelectedIndex == 3);
        if (closeRequested) Close();
    }

    void Finish(string message, bool keepCaption = false)
    {
        run?.Dispose();
        run = null;
        foreach (var row in pending.Values)
        {
            int index = history.IndexOf(row);
            if (index >= 0) history[index] = row with { Line = row.Line with { Final = true } };
        }
        pending.Clear();
        cleared.Clear();
        if (!keepCaption) last = null;
        Start.IsEnabled = Inputs.IsEnabled = true;
        Pause.IsEnabled = Stop.IsEnabled = false;
        Pause.Content = "Пауза";
        Options.IsExpanded = true;
        pausing = stopping = false;
        ShowState(message);
    }

    async void PauseClick(object sender, RoutedEventArgs e)
    {
        if (run == null || stopping) return;
        if (!running) { await RunCycle(); return; }
        pausing = true;
        Pause.IsEnabled = false;
        Talk.Visibility = Visibility.Collapsed;
        run.Pause();
        ShowState("Завершаю распознавание принятых фрагментов…");
    }

    void StopClick(object sender, RoutedEventArgs e)
    {
        if (run == null) return;
        if (!running) { Finish("Остановлено."); return; }
        stopping = true;
        last = null;
        Stop.IsEnabled = Pause.IsEnabled = false;
        Talk.Visibility = Visibility.Collapsed;
        run.Stop();
        ShowState("Остановка…");
    }

    void TalkDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!Talk.CaptureMouse()) return;
        if (run?.Press() != true)
        {
            Talk.ReleaseMouseCapture();
            ShowState("Предыдущий ответ ещё обрабатывается.");
        }
    }

    void TalkUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Talk.ReleaseMouseCapture();
        run?.Release();
    }
    void TalkLost(object sender, MouseEventArgs e) => run?.Release();
}
