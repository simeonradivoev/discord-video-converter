using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace DiscordVideoConverter
{
    // Small progress window for "quick convert" (Send to / right-click menu / file manager scripts): converts
    // straight away with the saved settings. More files can arrive while it runs (multi-select) and are queued.
    public class QuickWindow : Window
    {
        public readonly List<string> Files = new List<string>();
        public readonly List<string> Outputs = new List<string>();
        public readonly List<string> Errors = new List<string>();
        public volatile int Index;
        public bool Running, Finished;
        public TextBlock TitleLabel, StatusLabel;
        public ProgressBar Bar;
        public Button Btn;
        public Action OnClosedHook;
        public int AutoCloseMs = 3500;
        readonly Settings s;
        readonly CancelFlag cancel = new CancelFlag();
        DispatcherTimer closeTimer;
        bool closed;

        public QuickWindow() : this(new string[0]) { }

        public QuickWindow(IEnumerable<string> files)
        {
            s = SettingsStore.Load();
            Skin.Window(this, AppInfo.Name + " – quick");
            Width = 460;
            Height = 160;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,*") };
            TitleLabel = Skin.Label("Preparing…", Skin.Fg, Skin.Big, true);
            TitleLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumnSpan(TitleLabel, 2);
            g.Children.Add(TitleLabel);
            Bar = new ProgressBar { Minimum = 0, Maximum = 1000, Height = 10, MinHeight = 10, Margin = new Thickness(3, 8) };
            Grid.SetRow(Bar, 1);
            Grid.SetColumnSpan(Bar, 2);
            g.Children.Add(Bar);
            StatusLabel = Skin.Label("", Skin.Dim, 12);
            StatusLabel.TextWrapping = TextWrapping.Wrap;
            StatusLabel.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(StatusLabel, 2);
            g.Children.Add(StatusLabel);
            Btn = Skin.Button("Cancel");
            Btn.MinWidth = 92;
            Btn.VerticalAlignment = VerticalAlignment.Bottom;
            Btn.Click += delegate { CancelOrClose(); };
            Grid.SetRow(Btn, 2);
            Grid.SetColumn(Btn, 1);
            g.Children.Add(Btn);
            var card = Skin.CardOf(g);
            card.Margin = new Thickness(10);
            card.Padding = new Thickness(12, 10);
            Content = card;
            Closing += delegate
            {
                closed = true;
                cancel.Cancel();
                OnClosedHook?.Invoke();
            };
            Receive(files.ToArray());
            if (Files.Count == 0) Finish("No video files were given.", Skin.Bad, false);
        }

        public void Receive(string[] files)
        {
            foreach (string f in files)
            {
                string p;
                try { p = Path.GetFullPath(f); } catch { continue; }
                if (File.Exists(p) && !Files.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) Files.Add(p);
            }
            if (Index < Files.Count && !Running)
            {
                if (closeTimer != null) { closeTimer.Stop(); closeTimer = null; }
                Running = true;
                Finished = false;
                Btn.Content = "Cancel";
                StatusLabel.Foreground = Skin.Brush(Skin.Dim);
                new Thread(Work) { IsBackground = true }.Start();
            }
        }

        void CancelOrClose()
        {
            if (Running) cancel.Cancel();
            Close();
        }

        void Work()
        {
            string ffmpeg = Tools.Find("ffmpeg", s.FfmpegDir), ffprobe = Tools.Find("ffprobe", s.FfmpegDir);
            if (ffmpeg == null || ffprobe == null)
            {
                Index = Files.Count;
                Ui(delegate { Finish("ffmpeg not found. " + Tools.InstallHint + ".", Skin.Bad, false); });
                return;
            }
            while (Index < Files.Count && !cancel.IsCancelled)  // the list can grow while we work
            {
                int n = Index;
                string path = Files[n];
                string name = Path.GetFileName(path);
                Ui(delegate { TitleLabel.Text = name + (Files.Count > 1 ? "  (" + (n + 1) + "/" + Files.Count + ")" : ""); });
                try
                {
                    var info = new MediaInfo(ffprobe, path);
                    if (info.Size <= s.TargetMb * 1000000 * (1 - s.SafetyPct / 100))
                        Outputs.Add(path);  // already small enough: just hand it over
                    else
                    {
                        EncodeResult r = Encoder.Encode(ffmpeg, path, info, 0, info.Duration, s,
                            p => Ui(delegate { Bar.Value = (int)(1000 * (n + p) / Files.Count); }),
                            m => Ui(delegate { StatusLabel.Text = m; }), cancel);
                        Outputs.Add(r.Output);
                    }
                }
                catch (CancelledException) { return; }
                catch (Exception e)
                {
                    Errors.Add(name + ": " + e.Message);
                    Log.Error(path + ": " + e);
                }
                Index = n + 1;
            }
            Ui(delegate
            {
                bool copied = Outputs.Count > 0 && s.CopyClipboard && Platform.CopyFiles(this, Outputs);
                if (Outputs.Count > 0 && s.OpenFolder) Platform.Reveal(Outputs[Outputs.Count - 1]);
                if (Errors.Count > 0) Finish(string.Join("\n", Errors), Skin.Bad, false);
                else
                {
                    string sizes = string.Join(", ", Outputs.Select(o => Fmt.Size(new FileInfo(o).Length)));
                    Finish("✓ Done (" + sizes + ")" + (copied ? "; copied to clipboard, paste into Discord." : ""), Skin.Good, true);
                }
            });
        }

        void Finish(string msg, Color color, bool autoClose)
        {
            Running = false;
            if (Index < Files.Count && !cancel.IsCancelled)  // files arrived just as we finished
            {
                Receive(new string[0]);
                return;
            }
            Finished = true;
            Bar.Value = 1000;
            StatusLabel.Text = msg;
            StatusLabel.Foreground = Skin.Brush(color);
            Btn.Content = "Close";
            if (autoClose && AutoCloseMs > 0)
            {
                closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AutoCloseMs) };
                closeTimer.Tick += delegate { closeTimer?.Stop(); Close(); };
                closeTimer.Start();
            }
        }

        public void Ui(Action a)
        {
            if (closed) return;
            if (Dispatcher.UIThread.CheckAccess()) a();
            else Dispatcher.UIThread.Post(() => { if (!closed) a(); });
        }
    }
}
