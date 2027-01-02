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
        return new ConversationOptions(kind, output, mic, profile, pair, transcribe, hold, ShortPause.IsChecked == true,
            SpeechGpu.IsChecked == true, Sensitive.IsChecked == true, !transcribe && !ModelFiles.IsOpus(profile) && Connected.IsChecked == true, UseKv);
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

    readonly Dictionary<string, Health> flows = [];
    void ShowHealth(Health h)
    {
        journal.Update(h);
        flows[h.Kind] = h;
        if (h.Backend.Contains("резерв") && Mode.SelectedIndex != 2)
            Status.Text = Status.Text.Replace("ASR Vulkan · адаптер найден", h.Backend);
        FlowInfo.Foreground = flows.Values.Any(x => x.Discontinuities + x.Gate.Dropped + x.Gate.Short +
            x.Empty + x.Failures + x.Cancelled + x.Gate.Forced > 0 || x.QueueMs > 1000)
            ? Brushes.Firebrick : (Brush)FindResource("Muted");
        FlowInfo.Text = string.Join("\n", flows.Values.Select(x =>
            $"{(x.Kind == "mic" ? "Микрофон" : x.Kind == "loopback" ? "Выход" : "WAV")} · {x.Backend} · очередь {x.Gate.Pending} ({x.QueueMs} мс)" +
            $" · готово {x.Done} · сброс {x.Gate.Dropped}" +
            (x.Discontinuities > 0 ? $" · разрывы {x.Discontinuities}" : "") +
            (x.Gate.Short > 0 ? $" · короткие {x.Gate.Short}" : "") +
            (x.Gate.Forced > 0 ? $" · разрезы {x.Gate.Forced}" : "") +
            (x.Empty > 0 ? $" · без текста {x.Empty}" : "") +
            (x.Failures > 0 ? $" · без перевода {x.Failures}" : "") +
            (x.Cancelled > 0 ? $" · отменены {x.Cancelled}" : "")));
        FlowInfo.ToolTip = "С начала захвата или возобновления. В скобках ожидание последней реплики.\n" +
            "Разрыв пакетов не обязательно означает пропуск слов.\n" +
            string.Join("\n", flows.Values.Select(x =>
                $"Звук {x.Gate.Received/16000.0:F1} с · слабый сигнал {x.Gate.Weak/16000.0:F1} с · вне фраз {x.Gate.Outside/16000.0:F1} с\n" +
                $"В очередь {x.Gate.Accepted/16000.0:F1} с · сброшено {x.Gate.DroppedSamples/16000.0:F1} с · короткие {x.Gate.ShortSamples/16000.0:F1} с"));
    }

    void PauseLengthChanged(object sender, RoutedEventArgs e) => run?.SetShortPause(ShortPause.IsChecked == true);

    void Ready(string backend)
    {
        if (stopping || pausing) return;
        Start.IsEnabled = Mode.SelectedIndex != 3;
        if (Start.IsEnabled) Start.Content = "Ⅱ  Пауза";
        bool ptt = Mode.SelectedIndex == 2 && PushToTalk.IsChecked == true;
        Talk.Visibility = ptt ? Visibility.Visible : Visibility.Collapsed;
        string grouping = Connected.IsChecked == true && Connected.Visibility == Visibility.Visible ? "Контекст Hy · " : "";
        ShowState(grouping + backend + " · " + (Mode.SelectedIndex switch
        {
            2 => "Диалог · мой ответ переводится в обратную сторону.",
            3 => "Распознаю WAV…",
            1 => "Выбран микрофон. Проверьте индикатор.",
            _ => "Весь звук выбранного выхода. Ожидаю речь."
        }));
    }

    async void StartClick(object sender, RoutedEventArgs e)
    {
        if (run != null) { PauseClick(sender, e); return; }
        if (running || readingDevices) return;
        ConversationOptions? options;
        try { options = SelectOptions(); }
        catch (InvalidDataException ex) { ShowState(ex.Message); return; }
        if (options == null) return;
        await LaunchAsync(options);
    }

    async Task LaunchAsync(ConversationOptions options)
    {
        int id = ++generation;
        string from = options.Pair.From.ToUpperInvariant(), to = options.Pair.To.ToUpperInvariant();
        string arrow = options.Kind == "dialog" ? "⇄" : "→";
        string asr = ModelFiles.SpeechModel(options.Profile) switch
        {
            ModelFiles.BaseEn => "Base.en", ModelFiles.TinyEn => "Tiny.en", ModelFiles.Tiny => "Tiny",
            ModelFiles.Small => "Small", ModelFiles.SmallEn => "Small.en", _ => "Base"
        };
        string mt = ModelFiles.IsOpus(options.Profile) ? "OPUS" : "Hy-MT3";
        if (options.Kv) mt += " · KV";
        ActivePair.Text = options.Transcribe ? $"{from} · {asr} · без перевода" : $"{from} {arrow} {to} · {asr} + {mt}";
        void Ui(Action action) => Dispatcher.InvokeAsync(() =>
        {
            if (id == generation && run != null) action();
        });
        run = new Conversation(options,
            line => Ui(() => { if (!stopping) ShowLine(line, id); else journal.FinishPending(line); }),
            state => Ui(() => Meter(state)), backend => Ui(() => Ready(backend)))
        {
            HistoryEpoch = () => journal.Epoch,
            Report = h => Ui(() => ShowHealth(h))
        };
        Inputs.IsEnabled = Models.IsEnabled = false;
        FlowInfo.Text = "";
        flows.Clear();
        outputMissed = micMissed = 0;
        Start.IsEnabled = false;
        Options.IsExpanded = false;
        last = null;
        await RunCycle();
    }

    async Task RunCycle()
    {
        var current = run!;
        journal.Begin(generation, current.Settings, ShortPause.IsChecked == true);
        string? failure = null;
        pausing = stopping = false;
        running = Stop.IsEnabled = true;
        Start.IsEnabled = false;
        Start.Content = Mode.SelectedIndex == 3 ? "Открыть WAV" : "▶  Старт";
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
            failure = ex.GetType().Name;
            result = ex switch
            {
                InvalidDataException => ex.Message,
                UnauthorizedAccessException => "Нет доступа. Проверьте разрешения устройств и папок.",
                IOException => "Не удалось открыть файл или устройство.",
                _ => $"Ошибка ({ex.GetType().Name}). Проверьте модели, Visual C++ x64 и устройства."
            };
        }
        // Drain all queued caption and counter callbacks before Finish
        // invalidates the run guard, including on cancellation.
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Normal);
        journal.End(failure != null ? "error" : stopping ? "stopped" : pausing ? "paused" : "completed", failure);
        running = false;
        Talk.Visibility = Visibility.Collapsed;
        Meter(new CaptureState("mic", false, 0, 0));
        Meter(new CaptureState("loopback", false, 0, 0));
        if (pausing && !stopping)
        {
            last = null;
            Start.Content = "▶  Продолжить";
            Start.IsEnabled = true;
            ShowState("Пауза. Оба устройства выключены.");
        }
        else Finish(stopping ? "Остановлено." : result, completed && !stopping && Mode.SelectedIndex == 3);
        if (closeRequested) Close();
    }

    void Finish(string message, bool keepCaption = false)
    {
        run?.Dispose();
        run = null;
        ActivePair.Text = "";
        foreach (var row in pending.Values)
        {
            int index = history.IndexOf(row);
            if (index >= 0) history[index] = row with { Line = row.Line with { Final = true } };
        }
        pending.Clear();
        cleared.Clear();
        if (!keepCaption) last = null;
        Start.IsEnabled = Inputs.IsEnabled = Models.IsEnabled = true;
        Stop.IsEnabled = false;
        Start.Content = Mode.SelectedIndex == 3 ? "Открыть WAV" : "▶  Старт";
        Options.IsExpanded = true;
        pausing = stopping = false;
        ShowState(message);
    }

    async void PauseClick(object sender, RoutedEventArgs e)
    {
        if (run == null || stopping) return;
        if (!running) { await RunCycle(); return; }
        pausing = true;
        Start.IsEnabled = false;
        Talk.Visibility = Visibility.Collapsed;
        run.Pause();
        ShowState("Завершаю распознавание принятых фрагментов…");
    }

    void StopClick(object sender, RoutedEventArgs e)
    {
        if (run == null) return;
        if (!running) { journal.StopPaused(); Finish("Остановлено."); return; }
        stopping = true;
        last = null;
        Stop.IsEnabled = Start.IsEnabled = false;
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
