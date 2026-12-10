using System;
using System.Threading;
using System.Windows;

namespace UniversalQuickReplies;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, "Local\\UniversalQuickReplies.SingleInstance", out bool created);
        if (!created) return;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Info("Unhandled UI exception: " + e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Info("Fatal: " + e.ExceptionObject);

        _ = new AppController(app);
        app.Run();
    }
}
