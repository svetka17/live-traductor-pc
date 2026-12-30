using System.Windows;

namespace LiveTraductor.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var panel = new MainWindow();
        MainWindow = panel;
        panel.Show();
        if (e.Args is ["--ui-smoke"] or ["--ui-smoke", _])
            Dispatcher.InvokeAsync(async () =>
            {
                try { await panel.SmokeTestAsync(e.Args.ElementAtOrDefault(1)); Shutdown(0); }
                catch { Shutdown(1); }
            });
    }
}
