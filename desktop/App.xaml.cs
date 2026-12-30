using System.Windows;

namespace LiveTraductor.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--asr-worker", var model, var language])
        {
            Shutdown(Task.Run(() => GpuSpeech.Serve(model, language)).GetAwaiter().GetResult());
            return;
        }
        var panel = new MainWindow();
        MainWindow = panel;
        panel.Show();
        if (e.Args is ["--ui-smoke"] or ["--ui-smoke", _] or ["--ui-smoke", _, "en" or "asr"])
            Dispatcher.InvokeAsync(async () =>
            {
                try { await panel.SmokeTestAsync(e.Args.ElementAtOrDefault(1), e.Args.ElementAtOrDefault(2)); Shutdown(0); }
                catch (Exception ex)
                {
                    Shutdown(ex.Message switch
                    {
                        "move" => 11, "resize" => 12, "position" => 13, "pass" => 14, "unlock" => 15, _ => 1
                    });
                }
            });
    }
}
