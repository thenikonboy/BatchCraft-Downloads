using System.Windows;
using BatchCraft.App.Services;

namespace BatchCraft.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var feedback = new FeedbackService();
        DispatcherUnhandledException += (_, args) =>
        {
            feedback.AppendErrorLog("DispatcherUnhandledException", args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                feedback.AppendErrorLog("AppDomainUnhandledException", ex);
        };

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        if (e.Args.Length > 0)
            window.HandleExternalFiles(e.Args);
    }
}
