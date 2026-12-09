using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace DiscordVideoConverter
{
    // Usage:
    //   DiscordVideoConverter [files...]          open the app
    //   DiscordVideoConverter --quick [files...]  convert right away with saved settings
    public static class Program
    {
        internal static bool Quick;
        internal static List<string> Files = new List<string>();
        internal static Instance Inst = new Instance();

        [STAThread]
        public static int Main(string[] args)
        {
            foreach (string a in args)
            {
                if (a == "--quick") Quick = true;
                else if (!a.StartsWith("--") && !a.StartsWith("-psn_")) Files.Add(System.IO.Path.GetFullPath(a));  // -psn_: old macOS launch arg
            }
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error((e.ExceptionObject as Exception)?.ToString() ?? "unknown error");

            Inst = Instance.Claim(Instance.Port(Quick), Files);
            if (Inst.HandedOff) return 0;  // an open window took our files
            try
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
            }
            catch (Exception e)
            {
                Log.Error(e.ToString());
                return 1;
            }
            finally { Inst.Stop(); }
            return 0;
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
        }
    }

    public class App : Application
    {
        Action<string[]> receive;

        public override void Initialize()
        {
            Name = AppInfo.Name;
            Skin.Apply(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                Dispatcher.UIThread.UnhandledException += (s, e) => { Report(desktop.MainWindow, e.Exception); e.Handled = true; };
                Instance inst = Program.Inst;
                Window w;
                if (Program.Quick)
                {
                    var q = new QuickWindow(Program.Files);
                    q.OnClosedHook = inst.Stop;
                    receive = f => q.Ui(() => q.Receive(f));
                    w = q;
                }
                else
                {
                    var m = new MainWindow(Program.Files);
                    m.OnClosedHook = inst.Stop;
                    receive = f => m.Ui(() => m.Receive(f));
                    w = m;
                }
                if (inst.Listener != null) w.Opened += delegate { inst.Serve(receive); };
                // macOS sends files opened from Finder ("Open With", drop on the Dock icon) as an event, not as arguments.
                var activatable = TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;
                if (activatable != null)
                    activatable.Activated += (s, e) =>
                    {
                        if (e is FileActivatedEventArgs fa)
                        {
                            var paths = fa.Files.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray();
                            if (paths.Length > 0) receive(paths);
                        }
                    };
                desktop.MainWindow = w;
            }
            base.OnFrameworkInitializationCompleted();
        }

        static async void Report(Window owner, Exception e)
        {
            if (e == null) return;
            Log.Error(e.ToString());
            try { await Dialogs.Show(owner, "Unexpected error:\n" + e.Message + "\n\nDetails were written to:\n" + Log.ErrorLog); }
            catch { }
        }
    }
}
