using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DiscordVideoConverter
{
    // Small progress window for Send To / right-click "quick convert": converts straight away with the
    // saved settings. More files can arrive while it runs (multi-select in Explorer) and are queued.
    public class QuickForm : Form
    {
        public readonly List<string> Files = new List<string>();
        public readonly List<string> Outputs = new List<string>();
        public readonly List<string> Errors = new List<string>();
        public volatile int Index;
        public bool Running, Finished;
        public Label TitleLabel, StatusLabel;
        public ProgressBar Bar;
        public Button Btn;
        public Action OnClosedHook;
        public int AutoCloseMs = 3500;
        readonly Settings s;
        readonly CancelFlag cancel = new CancelFlag();
        System.Windows.Forms.Timer closeTimer;

        public QuickForm(IEnumerable<string> files)
        {
            s = SettingsStore.Load();
            Text = AppInfo.Name + " – quick";
            Font = Theme.Ui(9.75f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(460, 150);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            var card = new Panel { Location = new Point(10, 10), Size = new Size(440, 130), BackColor = Theme.Card };
            TitleLabel = Theme.Label("Preparing…", Theme.Fg, 11);
            TitleLabel.Font = Theme.Bold(11);
            TitleLabel.AutoSize = false;
            TitleLabel.AutoEllipsis = true;
            TitleLabel.SetBounds(14, 12, 412, 24);
            Bar = new ProgressBar { Maximum = 1000 };
            Bar.SetBounds(14, 46, 412, 10);
            StatusLabel = Theme.Label("", Theme.Dim, 9);
            StatusLabel.AutoSize = false;
            StatusLabel.SetBounds(14, 66, 310, 56);
            Btn = Theme.Button("Cancel", Theme.Field);
            Btn.AutoSize = false;
            Btn.SetBounds(334, 80, 92, 32);
            Btn.Click += delegate { CancelOrClose(); };
            card.Controls.AddRange(new Control[] { TitleLabel, Bar, StatusLabel, Btn });
            Controls.Add(card);
            FormClosing += delegate
            {
                cancel.Cancel();
                if (OnClosedHook != null) OnClosedHook();
            };
            Receive(files.ToArray());
            if (Files.Count == 0) Finish("No video files were given.", Theme.Bad, false);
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
                Btn.Text = "Cancel";
                StatusLabel.ForeColor = Theme.Dim;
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
                Ui(delegate { Finish("ffmpeg not found. Run Setup.exe again to install it.", Theme.Bad, false); });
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
                            delegate(double p) { Ui(delegate { Bar.Value = (int)(1000 * (n + p) / Files.Count); }); },
                            delegate(string m) { Ui(delegate { StatusLabel.Text = m; }); }, cancel);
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
                bool copied = Outputs.Count > 0 && s.CopyClipboard && MainForm.CopyToClipboard(Outputs);
                if (Outputs.Count > 0 && s.OpenFolder) MainForm.Reveal(Outputs[Outputs.Count - 1]);
                if (Errors.Count > 0) Finish(string.Join("\n", Errors.ToArray()), Theme.Bad, false);
                else
                {
                    string sizes = string.Join(", ", Outputs.Select(o => Fmt.Size(new FileInfo(o).Length)).ToArray());
                    Finish("✓ Done (" + sizes + ")" + (copied ? "; copied to clipboard, paste into Discord." : ""), Theme.Good, true);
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
            StatusLabel.ForeColor = color;
            Btn.Text = "Close";
            if (autoClose && AutoCloseMs > 0)
            {
                closeTimer = new System.Windows.Forms.Timer { Interval = AutoCloseMs };
                closeTimer.Tick += delegate { closeTimer.Stop(); Close(); };
                closeTimer.Start();
            }
        }

        public void Ui(Action a)
        {
            if (IsDisposed || Disposing) return;
            try
            {
                if (InvokeRequired) BeginInvoke(a); else a();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
    }
}
