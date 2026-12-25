using Notch.App.Hosting;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace Notch.App;

/// <summary>
/// Where the program starts (the XAML-generated Main is off: DISABLE_XAML_GENERATED_MAIN). Velopack goes first. When
/// the installer or updater starts Notch.exe with one of its hook arguments, it does its thing and exits here, before
/// there's any window or log file. Then we start WinUI exactly like the generated Main does.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main()
    {
        VelopackApp.Build()
            // A fresh install launches at sign-in by default. Uninstall removes that, along with our hooks in the
            // agents' configs. An update points an existing entry at the new exe. These callbacks have to be quick,
            // with no UI.
            .OnAfterInstallFastCallback(_ => StartupTaskService.RegisterForCurrentExe(enable: true))
            .OnAfterUpdateFastCallback(_ => StartupTaskService.RegisterForCurrentExe(enable: null))
            .OnBeforeUninstallFastCallback(_ =>
            {
                StartupTaskService.RegisterForCurrentExe(enable: false);
                UninstallCleanup.Run();
            })
            .Run();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
