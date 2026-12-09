using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DiscordVideoConverter
{
    public class Job
    {
        public string Path;
        public MediaInfo Info;
        public string Error;
        public double Start, End, Pos;
        public string Status = "loading";  // loading, ready, working, done, error
        public EncodeResult Result;
        public string Name { get { return System.IO.Path.GetFileName(Path); } }
    }

    public class MainForm : Form
    {
        public static readonly string[] VideoExts = { ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".wmv", ".flv", ".ts", ".mts", ".mpg", ".mpeg", ".3gp", ".gif" };

        public Settings S;
        public readonly List<Job> Jobs = new List<Job>();
        public Job Cur;
        public bool Busy;
        public string View = "source";  // or "output" (encoded sample)
        public string SamplePath;
        public string Ffmpeg, Ffprobe, Ffplay;
        // Replaceable in tests: shows the Add dialog, returns chosen files (or null)
        public Func<string, string[]> OpenDialog;

        // controls (public so tests can drive them)
        public ListBox FilesList;
        public PictureBox Preview;
        public Label TitleLabel, PosLabel, CodecHint, EstKeys, EstVals, WarnLabel, StatusLabel;
        public Button SourceBtn, OutputBtn, ConvertBtn, AllBtn, AddBtn, RemoveBtn, PlayBtn, ResetBtn;
        public Timeline Timeline;
        public TextBox StartBox, EndBox, CustomBox, SuffixBox, OutDirBox;
        public RadioButton Size10, Size20, SizeCustom;
        public ComboBox CodecBox, ResBox, FpsBox, AudioBox, PresetBox;
        public CheckBox ClipCheck, OpenCheck;
        public ProgressBar Progress;
        public Panel SettingsPanel;
        public Action OnClosedHook;

        CancelFlag cancel = new CancelFlag();
        readonly object frameLock = new object();
        object[] frameWant;
        bool frameBusy;
        System.Windows.Forms.Timer frameTimer;
        Plan samplePlan;
        double sampleMid;
        int sampleToken;
        bool loading;
        readonly string tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dvc_ui_" + Guid.NewGuid().ToString("N").Substring(0, 8));

        public MainForm(IEnumerable<string> files)
        {
            S = SettingsStore.Load();
            Directory.CreateDirectory(tmpDir);
            frameTimer = new System.Windows.Forms.Timer { Interval = 60 };
            frameTimer.Tick += delegate { frameTimer.Stop(); RequestFrame(); };
            LocateTools();
            Text = AppInfo.Name;
            Font = Theme.Ui(9.75f);
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            ClientSize = new Size(1220, 780);
            MinimumSize = new Size(1000, 700);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BuildUi();
            LoadSettingsIntoUi();
            EnableDrop(this);
            KeyDown += OnKey;
            FormClosing += OnClosingForm;
            AddFiles(files);
            Shown += delegate { if (Ffmpeg == null || Ffprobe == null) MissingFfmpeg(); };
        }

        // ------------------------------------------------------------------ layout

        void BuildUi()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Padding = new Padding(6), BackColor = Theme.Bg };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            Controls.Add(root);

            // left: files
            var left = Card();
            var lt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = Theme.Card };
            lt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            lt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            lt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lt.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var head = Theme.Label("Videos", Theme.Fg, 11);
            head.Font = Theme.Bold(11);
            lt.Controls.Add(head, 0, 0);
            lt.SetColumnSpan(head, 2);
            FilesList = new ListBox { Dock = DockStyle.Fill, BackColor = Theme.Card, ForeColor = Theme.Fg, BorderStyle = BorderStyle.None,
                                      DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 24, IntegralHeight = false };
            FilesList.DrawItem += DrawFileItem;
            FilesList.SelectedIndexChanged += delegate { OnSelect(); };
            lt.Controls.Add(FilesList, 0, 1);
            lt.SetColumnSpan(FilesList, 2);
            AddBtn = Theme.Button("Add…", Theme.Field); AddBtn.Dock = DockStyle.Fill; AddBtn.Click += delegate { Browse(); };
            RemoveBtn = Theme.Button("Remove", Theme.Field); RemoveBtn.Dock = DockStyle.Fill; RemoveBtn.Click += delegate { RemoveCurrent(); };
            lt.Controls.Add(AddBtn, 0, 2);
            lt.Controls.Add(RemoveBtn, 1, 2);
            left.Controls.Add(lt);
            root.Controls.Add(left, 0, 0);

            // center: preview + timeline
            var mid = Card();
            var mt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Theme.Card };
            mt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mt.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            mt.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            mt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mt.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var top = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true, BackColor = Theme.Card };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            TitleLabel = Theme.Label("Open a video to get started", Theme.Fg, 11);
            TitleLabel.Font = Theme.Bold(11);
            TitleLabel.Anchor = AnchorStyles.Left;
            SourceBtn = Theme.Button("Source", Theme.Accent); SourceBtn.Click += delegate { SetView("source", true); };
            OutputBtn = Theme.Button("Preview output", Theme.Field); OutputBtn.Click += delegate { MakeSample(); };
            top.Controls.Add(TitleLabel, 0, 0);
            top.Controls.Add(SourceBtn, 1, 0);
            top.Controls.Add(OutputBtn, 2, 0);
            mt.Controls.Add(top, 0, 0);
            Preview = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.Black, SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(3, 8, 3, 8) };
            Preview.Paint += PaintPreviewOverlay;
            Preview.DoubleClick += delegate { Play(); };
            Preview.Resize += delegate { QueueFrame(150); };
            mt.Controls.Add(Preview, 0, 1);
            Timeline = new Timeline { Dock = DockStyle.Fill };
            Timeline.Changed += OnTimeline;
            mt.Controls.Add(Timeline, 0, 2);

            var trim = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, AutoSize = true, BackColor = Theme.Card };
            trim.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            trim.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            trim.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            trim.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            trim.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var setStart = Theme.Button("[ Set start", Theme.Field); setStart.Click += delegate { SetStart(); };
            var setEnd = Theme.Button("Set end ]", Theme.Field); setEnd.Click += delegate { SetEnd(); };
            StartBox = Theme.Text(""); EndBox = Theme.Text("");
            foreach (var tb in new[] { StartBox, EndBox })
            {
                tb.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                tb.Dock = DockStyle.None;
                tb.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { TrimFromBoxes(); e.SuppressKeyPress = true; } };
                tb.Leave += delegate { TrimFromBoxes(); };
            }
            PosLabel = Theme.Label("", Theme.Fg, 9.75f);
            PosLabel.Anchor = AnchorStyles.None;
            trim.Controls.Add(setStart, 0, 0);
            trim.Controls.Add(StartBox, 1, 0);
            trim.Controls.Add(PosLabel, 2, 0);
            trim.Controls.Add(EndBox, 3, 0);
            trim.Controls.Add(setEnd, 4, 0);
            mt.Controls.Add(trim, 0, 3);

            var brow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, BackColor = Theme.Card, WrapContents = false };
            PlayBtn = Theme.Button("▶ Play clip", Theme.Field); PlayBtn.Click += delegate { Play(); };
            ResetBtn = Theme.Button("Reset trim", Theme.Field); ResetBtn.Click += delegate { ResetTrim(); };
            var keys = Theme.Label("Drag blue handles to trim · ←/→ seek · I / O set in/out · Space play", Theme.Dim, 8.5f);
            keys.Margin = new Padding(8, 8, 0, 0);
            brow.Controls.Add(PlayBtn);
            brow.Controls.Add(ResetBtn);
            brow.Controls.Add(keys);
            mt.Controls.Add(brow, 0, 4);
            mid.Controls.Add(mt);
            root.Controls.Add(mid, 1, 0);

            root.Controls.Add(BuildSettings(), 2, 0);

            // bottom bar: progress + convert, always visible
            var bar = Card();
            var bt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, BackColor = Theme.Card };
            bt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            bt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            bt.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            bt.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            Progress = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000, Margin = new Padding(3, 8, 12, 2) };
            StatusLabel = Theme.Label("", Theme.Dim, 9);
            StatusLabel.AutoEllipsis = true;
            StatusLabel.AutoSize = false;
            StatusLabel.Dock = DockStyle.Fill;
            ConvertBtn = Theme.Button("Convert", Theme.Accent);
            ConvertBtn.Font = Theme.Bold(10);
            ConvertBtn.Dock = DockStyle.Fill;
            ConvertBtn.Click += delegate { if (Busy) CancelConvert(); else if (Cur != null && Cur.Info != null) Convert(new List<Job> { Cur }); };
            AllBtn = Theme.Button("Convert all", Theme.Field);
            AllBtn.Dock = DockStyle.Fill;
            AllBtn.Click += delegate { ConvertAll(); };
            bt.Controls.Add(Progress, 0, 0);
            bt.Controls.Add(StatusLabel, 0, 1);
            bt.Controls.Add(ConvertBtn, 1, 0);
            bt.SetRowSpan(ConvertBtn, 2);
            bt.Controls.Add(AllBtn, 2, 0);
            bt.SetRowSpan(AllBtn, 2);
            bar.Controls.Add(bt);
            root.Controls.Add(bar, 0, 1);
            root.SetColumnSpan(bar, 3);
        }

        Panel Card()
        {
            return new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(10), Margin = new Padding(4) };
        }

        Control BuildSettings()
        {
            SettingsPanel = Card();
            SettingsPanel.AutoScroll = true;  // never cut off on small screens / high scaling
            var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = Theme.Card };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            int row = 0;
            Action<string, Control, string> add = delegate(string label, Control c, string hint)
            {
                if (label != null)
                {
                    var l = Theme.Label(label, Theme.Fg, 9.75f);
                    l.Anchor = AnchorStyles.Left;
                    t.Controls.Add(l, 0, row);
                    t.Controls.Add(c, 1, row);
                }
                else
                {
                    t.Controls.Add(c, 0, row);
                    t.SetColumnSpan(c, 2);
                }
                row++;
                if (hint != null)
                {
                    var h = Theme.Label(hint, Theme.Dim, 8.5f);
                    h.Margin = new Padding(3, 0, 3, 4);
                    t.Controls.Add(h, 1, row++);
                }
            };
            var title = Theme.Label("Settings", Theme.Fg, 11);
            title.Font = Theme.Bold(11);
            title.Margin = new Padding(3, 0, 3, 8);
            add(null, title, null);

            var sizes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Height = 30, Margin = new Padding(0), BackColor = Theme.Card };
            for (int i = 0; i < 3; i++) sizes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            Size10 = Theme.Toggle("< 10 MB"); Size20 = Theme.Toggle("< 20 MB"); SizeCustom = Theme.Toggle("Custom");
            sizes.Controls.Add(Size10, 0, 0); sizes.Controls.Add(Size20, 1, 0); sizes.Controls.Add(SizeCustom, 2, 0);
            add("Max size", sizes, null);
            var custom = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Card };
            CustomBox = Theme.Text("25"); CustomBox.Dock = DockStyle.None; CustomBox.Width = 80;
            custom.Controls.Add(CustomBox);
            var mb = Theme.Label("MB", Theme.Fg, 9.75f); mb.Margin = new Padding(4, 6, 0, 0);
            custom.Controls.Add(mb);
            add("Custom size", custom, null);
            CodecBox = Theme.Combo(new[] { Options.CodecLabel("h264"), Options.CodecLabel("vp9") });
            add("Codec", CodecBox, null);
            CodecHint = Theme.Label("", Theme.Dim, 8.5f);
            CodecHint.Margin = new Padding(3, 0, 3, 4);
            t.Controls.Add(CodecHint, 1, row++);
            ResBox = Theme.Combo(Options.Resolutions); add("Resolution", ResBox, "Auto = sharpest size that fits");
            FpsBox = Theme.Combo(Options.FrameRates); add("Frame rate", FpsBox, "Auto = 60→30 fps when space is tight");
            AudioBox = Theme.Combo(Options.AudioRates); add("Audio kbps", AudioBox, null);
            PresetBox = Theme.Combo(Options.Presets); add("Encoder speed", PresetBox, "Slower = better quality");
            SuffixBox = Theme.Text("_discord"); add("File suffix", SuffixBox, null);
            var od = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Height = 28, Margin = new Padding(0), BackColor = Theme.Card };
            od.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            od.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            OutDirBox = Theme.Text("");
            var pick = Theme.Button("…", Theme.Field);
            pick.Click += delegate { PickOutDir(); };
            od.Controls.Add(OutDirBox, 0, 0);
            od.Controls.Add(pick, 1, 0);
            add("Save to", od, "Empty = next to the original");
            ClipCheck = Theme.Check("Copy result to clipboard (paste in Discord)"); add(null, ClipCheck, null);
            OpenCheck = Theme.Check("Show in folder when done"); add(null, OpenCheck, null);
            var sep = new Label { Height = 1, Dock = DockStyle.Fill, BackColor = Theme.Field, Margin = new Padding(3, 8, 3, 8) };
            add(null, sep, null);
            EstKeys = Theme.Label("", Theme.Fg, 9.5f);
            EstVals = Theme.Label("", Theme.Fg, 9.5f);
            EstVals.MaximumSize = new Size(210, 0);
            t.Controls.Add(EstKeys, 0, row);
            t.Controls.Add(EstVals, 1, row++);
            WarnLabel = Theme.Label("", Theme.Warn, 9);
            WarnLabel.MaximumSize = new Size(300, 0);
            add(null, WarnLabel, null);
            SettingsPanel.Controls.Add(t);

            foreach (var r in new[] { Size10, Size20, SizeCustom }) r.CheckedChanged += delegate { SettingsChanged(); };
            foreach (var c in new[] { CodecBox, ResBox, FpsBox, AudioBox, PresetBox }) c.SelectedIndexChanged += delegate { SettingsChanged(); };
            foreach (var tb in new[] { CustomBox, SuffixBox, OutDirBox }) tb.TextChanged += delegate { SettingsChanged(); };
            ClipCheck.CheckedChanged += delegate { SettingsChanged(); };
            OpenCheck.CheckedChanged += delegate { SettingsChanged(); };
            return SettingsPanel;
        }

        // ------------------------------------------------------------------ settings

        void LoadSettingsIntoUi()
        {
            loading = true;
            Size10.Checked = S.SizePreset == "10";
            Size20.Checked = S.SizePreset == "20";
            SizeCustom.Checked = S.SizePreset == "custom";
            CustomBox.Text = Fmt.Num(S.CustomMb);
            CodecBox.SelectedItem = Options.CodecLabel(S.Codec);
            ResBox.SelectedItem = S.Resolution;
            FpsBox.SelectedItem = S.Fps;
            AudioBox.SelectedItem = S.Audio;
            PresetBox.SelectedItem = S.Preset;
            SuffixBox.Text = S.Suffix;
            OutDirBox.Text = S.OutputDir;
            ClipCheck.Checked = S.CopyClipboard;
            OpenCheck.Checked = S.OpenFolder;
            loading = false;
            SettingsChanged();
        }

        public Settings ReadSettings()
        {
            S.SizePreset = Size10.Checked ? "10" : Size20.Checked ? "20" : "custom";
            double mb;
            if (Fmt.TryParseNumber(CustomBox.Text, out mb)) S.CustomMb = mb;
            S.Codec = (string)CodecBox.SelectedItem == Options.CodecLabel("vp9") ? "vp9" : "h264";
            S.Resolution = (string)ResBox.SelectedItem ?? "Auto";
            S.Fps = (string)FpsBox.SelectedItem ?? "Auto";
            S.Audio = (string)AudioBox.SelectedItem ?? "96";
            S.Preset = (string)PresetBox.SelectedItem ?? "medium";
            S.Suffix = SuffixBox.Text;
            S.OutputDir = OutDirBox.Text.Trim();
            S.CopyClipboard = ClipCheck.Checked;
            S.OpenFolder = OpenCheck.Checked;
            return S.Resolve();
        }

        void SettingsChanged()
        {
            if (loading) return;
            ReadSettings();
            CustomBox.Enabled = SizeCustom.Checked;
            CodecHint.Text = Options.CodecHint(S.Codec);
            UpdateEstimate();
            if (View == "output") SetView("source", true);
        }

        void PickOutDir()
        {
            using (var d = new FolderBrowserDialog { Description = "Save converted videos to…" })
                if (d.ShowDialog(this) == DialogResult.OK) OutDirBox.Text = d.SelectedPath;
        }

        public string EstimateText
        {
            get
            {
                string[] k = EstKeys.Text.Split('\n'), v = EstVals.Text.Split('\n');
                var lines = new List<string>();
                for (int i = 0; i < Math.Min(k.Length, v.Length); i++) lines.Add(k[i] + " " + v[i]);
                return string.Join("\n", lines.ToArray());
            }
        }

        public void UpdateEstimate()
        {
            var j = Cur;
            if (j == null || j.Info == null) { EstKeys.Text = EstVals.Text = WarnLabel.Text = ""; return; }
            Plan p = Planner.Compute(j.Info, S, j.Start, j.End);
            EstKeys.Text = "Clip length\nFormat\nOutput\nVideo\nAudio\nTarget\nSaves as";
            EstVals.Text = Fmt.Time(p.Duration) + "\n" + Options.CodecLabel(S.Codec) + "\n" + p.Width + "×" + p.Height + " @ " +
                           Math.Round(p.Fps).ToString(Fmt.Inv) + " fps\n" + Fmt.Kbps(p.VideoKbps) + "\n" +
                           (p.AudioKbps > 0 ? Fmt.Kbps(p.AudioKbps) : "none") + "\n≤ " + Fmt.Size(p.LimitBytes) + "\n" +
                           System.IO.Path.GetFileName(Encoder.OutputPath(j.Path, S));
            var warn = new List<string>(p.Warnings);
            if (j.Start < 0.05 && j.End > j.Info.Duration - 0.05 && j.Info.Size <= p.LimitBytes)
                warn.Add("This file is already under the limit; you may not need to convert it.");
            WarnLabel.Text = string.Join("\n", warn.ToArray());
        }

        // ------------------------------------------------------------------ tools

        void LocateTools()
        {
            Ffmpeg = Tools.Find("ffmpeg", S.FfmpegDir);
            Ffprobe = Tools.Find("ffprobe", S.FfmpegDir);
            Ffplay = Tools.Find("ffplay", S.FfmpegDir);
        }

        void MissingFfmpeg()
        {
            var r = MessageBox.Show(this, "ffmpeg wasn't found.\n\nRun Setup.exe again to install it, or click Yes to pick the folder " +
                                    "that contains ffmpeg.exe.", AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;
            using (var d = new FolderBrowserDialog { Description = "Folder containing ffmpeg.exe and ffprobe.exe" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                S.FfmpegDir = d.SelectedPath;
                LocateTools();
                SettingsStore.Save(S);
                if (Ffmpeg == null || Ffprobe == null) MessageBox.Show(this, "ffmpeg.exe / ffprobe.exe not found in that folder.", AppInfo.Name);
                else foreach (var j in Jobs) if (j.Status == "error" || j.Status == "loading") LoadJob(j);
            }
        }

        // ------------------------------------------------------------------ files

        public void Browse()
        {
            string start = S.LastDir;
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start))
                start = Cur != null ? System.IO.Path.GetDirectoryName(Cur.Path) : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            string[] files;
            if (OpenDialog != null) files = OpenDialog(start);
            else
            {
                using (var d = new OpenFileDialog { Title = "Choose videos", Multiselect = true, InitialDirectory = start,
                                                    Filter = "Video files|" + string.Join(";", VideoExts.Select(e => "*" + e).ToArray()) + "|All files|*.*" })
                    files = d.ShowDialog(this) == DialogResult.OK ? d.FileNames : null;
            }
            if (files == null || files.Length == 0) return;
            S.LastDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(files[0]));
            SettingsStore.Save(ReadSettings());
            AddFiles(files);
        }

        // Called for dropped files and for files handed over by a second launch.
        public void Receive(string[] paths)
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            AddFiles(paths);
        }

        public void AddFiles(IEnumerable<string> paths)
        {
            var expanded = new List<string>();
            foreach (string p in paths)
            {
                if (Directory.Exists(p))  // a dropped folder adds the videos inside it
                {
                    var inside = Directory.GetFiles(p).Where(f => VideoExts.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant())).ToList();
                    inside.Sort(StringComparer.OrdinalIgnoreCase);
                    expanded.AddRange(inside);
                }
                else expanded.Add(p);
            }
            Job first = null;
            foreach (string p in expanded)
            {
                string full;
                try { full = System.IO.Path.GetFullPath(p); } catch { continue; }
                if (!File.Exists(full) || Jobs.Any(j => string.Equals(j.Path, full, StringComparison.OrdinalIgnoreCase))) continue;
                var job = new Job { Path = full };
                Jobs.Add(job);
                FilesList.Items.Add(job);
                LoadJob(job);
                if (first == null) first = job;
            }
            if (first != null) FilesList.SelectedIndex = Jobs.IndexOf(first);
        }

        void LoadJob(Job j)
        {
            j.Status = "loading";
            j.Error = null;
            FilesList.Invalidate();
            if (Ffprobe == null) { j.Status = "error"; j.Error = "ffmpeg/ffprobe not found"; FilesList.Invalidate(); ShowJob(); return; }
            string probe = Ffprobe;
            new Thread(delegate()
            {
                MediaInfo info = null;
                string err = null;
                try { info = new MediaInfo(probe, j.Path); }
                catch (Exception e) { err = e.Message; }
                Ui(delegate
                {
                    j.Info = info;
                    j.Error = err;
                    if (info != null) { j.Start = 0; j.End = info.Duration; j.Pos = 0; j.Status = "ready"; }
                    else j.Status = "error";
                    FilesList.Invalidate();
                    if (j == Cur) ShowJob();
                });
            }) { IsBackground = true }.Start();
        }

        void OnSelect()
        {
            int i = FilesList.SelectedIndex;
            if (i < 0 || i >= Jobs.Count) return;
            if (Jobs[i] == Cur) return;
            Cur = Jobs[i];
            View = "source";
            SamplePath = null;
            ShowJob();
        }

        public void RemoveCurrent()
        {
            if (Busy || Cur == null) return;
            int i = Jobs.IndexOf(Cur);
            Jobs.RemoveAt(i);
            FilesList.Items.RemoveAt(i);
            Cur = null;
            if (Jobs.Count > 0) FilesList.SelectedIndex = Math.Min(i, Jobs.Count - 1);
            else ShowJob();
        }

        void DrawFileItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Jobs.Count) return;
            var j = Jobs[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.Accent : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            string icon = j.Status == "done" ? "✓" : j.Status == "error" ? "✗" : j.Status == "working" ? "⟳" : j.Status == "loading" ? "…" : "•";
            Color c = sel ? Color.White : j.Status == "done" ? Theme.Good : j.Status == "error" ? Theme.Bad : j.Status == "working" ? Theme.Warn : Theme.Fg;
            TextRenderer.DrawText(e.Graphics, " " + icon + "  " + j.Name, FilesList.Font, e.Bounds, c,
                                  TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
        }

        void EnableDrop(Control c)
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnter;
            c.DragDrop += OnDragDrop;
            foreach (Control child in c.Controls) EnableDrop(child);
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        public void OnDragDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null) BeginInvoke(new Action(delegate { Receive(files); }));
        }

        // ------------------------------------------------------------------ current job

        public void ShowJob()
        {
            var j = Cur;
            StyleViewButtons();
            if (j == null)
            {
                TitleLabel.Text = "Open a video to get started";
                Timeline.Set(0, 0, 0, 0);
                SetPreviewImage(null);
                UpdateEstimate();
                SyncTimeLabels();
                return;
            }
            if (j.Info != null)
            {
                TitleLabel.Text = j.Name + "   ·   " + j.Info.Width + "×" + j.Info.Height + "  " + Math.Round(j.Info.Fps).ToString(Fmt.Inv) +
                                  " fps  " + Fmt.Size(j.Info.Size);
                Timeline.Set(j.Info.Duration, j.Start, j.End, j.Pos);
            }
            else
            {
                TitleLabel.Text = j.Name;
                Timeline.Set(0, 0, 0, 0);
            }
            SyncTimeLabels();
            UpdateEstimate();
            SetPreviewImage(null);
            if (j.Info != null) QueueFrame(0);
        }

        void SyncTimeLabels()
        {
            var j = Cur;
            bool ok = j != null && j.Info != null;
            StartBox.Text = ok ? Fmt.Time(j.Start) : "";
            EndBox.Text = ok ? Fmt.Time(j.End) : "";
            PosLabel.Text = ok ? Fmt.Time(j.Pos) : "";
        }

        void OnTimeline(string kind, bool released)
        {
            var j = Cur;
            if (j == null || j.Info == null) return;
            j.Start = Timeline.Start; j.End = Timeline.End; j.Pos = Timeline.Pos;
            SyncTimeLabels();
            if (kind != "pos") UpdateEstimate();
            if (View == "output") SetView("source", false);
            QueueFrame(released ? 0 : 60);
        }

        void Seek(double delta)
        {
            var j = Cur;
            if (j == null || j.Info == null) return;
            j.Pos = Math.Min(j.Info.Duration, Math.Max(0, j.Pos + delta));
            Timeline.Set(j.Info.Duration, j.Start, j.End, j.Pos);
            SyncTimeLabels();
            SetView("source", false);
            QueueFrame(40);
        }

        public void SetStart() { var j = Cur; if (j != null && j.Info != null) { j.Start = Math.Min(j.Pos, j.End - 0.1); AfterTrim(); } }
        public void SetEnd() { var j = Cur; if (j != null && j.Info != null) { j.End = Math.Max(j.Pos, j.Start + 0.1); AfterTrim(); } }
        public void ResetTrim() { var j = Cur; if (j != null && j.Info != null) { j.Start = 0; j.End = j.Info.Duration; AfterTrim(); } }

        public void TrimFromBoxes()
        {
            var j = Cur;
            if (j == null || j.Info == null) return;
            double s, e;
            try { s = Fmt.ParseTime(StartBox.Text); e = Fmt.ParseTime(EndBox.Text); }
            catch { SyncTimeLabels(); return; }
            s = Math.Min(Math.Max(0, s), j.Info.Duration - 0.1);
            e = Math.Min(Math.Max(s + 0.1, e), j.Info.Duration);
            if (Math.Abs(s - j.Start) > 0.005 || Math.Abs(e - j.End) > 0.005)
            {
                bool movedStart = Math.Abs(s - j.Start) > 0.005;
                j.Start = s; j.End = e;
                j.Pos = movedStart ? j.Start : j.End;
                AfterTrim();
                QueueFrame(0);
            }
        }

        void AfterTrim()
        {
            var j = Cur;
            Timeline.Set(j.Info.Duration, j.Start, j.End, j.Pos);
            SyncTimeLabels();
            UpdateEstimate();
            if (View == "output") SetView("source", true);
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (ActiveControl is TextBoxBase || ActiveControl is ComboBox) return;
            if (e.KeyCode == Keys.Left) Seek(e.Shift ? -0.1 : -1);
            else if (e.KeyCode == Keys.Right) Seek(e.Shift ? 0.1 : 1);
            else if (e.KeyCode == Keys.I) SetStart();
            else if (e.KeyCode == Keys.O) SetEnd();
            else if (e.KeyCode == Keys.Space) Play();
            else if (e.KeyCode == Keys.Delete) RemoveCurrent();
            else return;
            e.Handled = e.SuppressKeyPress = true;
        }

        // ------------------------------------------------------------------ preview

        void QueueFrame(int delay)
        {
            frameTimer.Stop();
            if (delay <= 0) RequestFrame();
            else { frameTimer.Interval = delay; frameTimer.Start(); }
        }

        void RequestFrame()
        {
            var j = Cur;
            if (j == null || j.Info == null || Ffmpeg == null) { Preview.Invalidate(); return; }
            int w = Math.Max(64, Preview.Width), h = Math.Max(36, Preview.Height);
            object[] want = View == "output" && SamplePath != null
                ? new object[] { SamplePath, sampleMid, w, h, "output", j }
                : new object[] { j.Path, j.Pos, w, h, "source", j };
            lock (frameLock)
            {
                frameWant = want;
                if (frameBusy) return;
                frameBusy = true;
            }
            string ffmpeg = Ffmpeg;
            new Thread(delegate()
            {
                while (true)
                {
                    object[] cur;
                    lock (frameLock)
                    {
                        cur = frameWant;
                        frameWant = null;
                        if (cur == null) { frameBusy = false; return; }
                    }
                    byte[] png = null;
                    string err = null;
                    try { png = Encoder.Frame(ffmpeg, (string)cur[0], (double)cur[1], (int)cur[2], (int)cur[3]); }
                    catch (Exception e) { err = e.Message; }
                    object[] c = cur;
                    Ui(delegate { ShowFrame(png, (string)c[4], (Job)c[5], err); });
                }
            }) { IsBackground = true }.Start();
        }

        string previewError;

        void ShowFrame(byte[] png, string kind, Job job, string err)
        {
            if (job != Cur || kind != View) return;
            Image img = null;
            if (png != null && png.Length > 0)
            {
                try { img = Image.FromStream(new MemoryStream(png)); }
                catch (Exception e) { err = e.Message; }
            }
            previewError = img == null ? (err ?? "no frame") : null;
            SetPreviewImage(img);
        }

        void SetPreviewImage(Image img)
        {
            var old = Preview.Image;
            Preview.Image = img;
            if (old != null) old.Dispose();
            if (img != null) previewError = null;
            Preview.Invalidate();
        }

        void PaintPreviewOverlay(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = Preview.ClientRectangle;
            if (Cur == null)
            {
                TextRenderer.DrawText(g, "Drop videos here\nor click Add… / right-click a video › Send to", Theme.Ui(11), r, Theme.Dim,
                                      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            if (Cur.Error != null)
            {
                TextRenderer.DrawText(g, "Couldn't read this file:\n" + Cur.Error, Theme.Ui(10), r, Theme.Bad,
                                      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            if (Cur.Info == null)
            {
                TextRenderer.DrawText(g, "Loading…", Theme.Ui(11), r, Theme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            if (Preview.Image == null && previewError != null)
                TextRenderer.DrawText(g, "Preview unavailable:\n" + previewError, Theme.Ui(10), r, Theme.Dim,
                                      TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            if (View == "output" && samplePlan != null)
            {
                string badge = " OUTPUT PREVIEW · " + samplePlan.Width + "×" + samplePlan.Height + " · " + samplePlan.VideoKbps + " kbps ";
                var f = Theme.Bold(9);
                Size sz = TextRenderer.MeasureText(badge, f);
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, 8, 8, sz.Width, sz.Height + 2);
                TextRenderer.DrawText(g, badge, f, new Point(8, 9), Color.White);
                TextRenderer.DrawText(g, "Double-click to play the 4-second sample", Theme.Ui(9), new Point(8, r.Height - 24), Theme.Dim);
            }
        }

        void StyleViewButtons()
        {
            SourceBtn.BackColor = View == "source" ? Theme.Accent : Theme.Field;
            SourceBtn.ForeColor = View == "source" ? Color.White : Theme.Fg;
            OutputBtn.BackColor = View == "output" ? Theme.Accent : Theme.Field;
            OutputBtn.ForeColor = View == "output" ? Color.White : Theme.Fg;
        }

        public void SetView(string view, bool refresh)
        {
            if (view == "output" && SamplePath == null) return;
            View = view;
            if (view == "source") { SamplePath = null; sampleToken++; }
            StyleViewButtons();
            if (refresh) QueueFrame(0);
        }

        // Encode ~4 s around the playhead with the real settings so you can judge quality before converting.
        public void MakeSample()
        {
            var j = Cur;
            if (j == null || j.Info == null || Ffmpeg == null) return;
            Settings s = ReadSettings().Clone();
            Plan plan = Planner.Compute(j.Info, s, j.Start, j.End);
            double length = Math.Min(4.0, j.End - j.Start);
            double t0 = Math.Min(Math.Max(j.Start, j.Pos - length / 2), j.End - length);
            int token = ++sampleToken;
            string outPath = System.IO.Path.Combine(tmpDir, "sample_" + token + (s.IsVp9 ? ".webm" : ".mp4"));
            OutputBtn.Text = "Encoding sample…";
            string ffmpeg = Ffmpeg;
            new Thread(delegate()
            {
                string err = null;
                try { Encoder.SampleEncode(ffmpeg, j.Path, plan, s, t0, length, outPath); }
                catch (Exception e) { err = e.Message; }
                Ui(delegate
                {
                    OutputBtn.Text = "Preview output";
                    if (token != sampleToken || j != Cur) return;
                    if (err != null) { MessageBox.Show(this, "Couldn't encode the preview:\n" + err, AppInfo.Name); return; }
                    SamplePath = outPath;
                    sampleMid = Math.Min(length / 2, j.Pos - t0);
                    samplePlan = plan;
                    View = "output";
                    StyleViewButtons();
                    QueueFrame(0);
                });
            }) { IsBackground = true }.Start();
        }

        public void Play()
        {
            var j = Cur;
            if (j == null || j.Info == null) return;
            try
            {
                if (View == "output" && SamplePath != null)
                {
                    if (Ffplay != null) Process.Start(Proc.Info(Ffplay, new[] { "-hide_banner", "-loglevel", "error", "-autoexit", "-window_title", "Output preview", SamplePath }));
                    else Process.Start(new ProcessStartInfo(SamplePath) { UseShellExecute = true });
                    return;
                }
                if (Ffplay != null)
                    Process.Start(Proc.Info(Ffplay, new[] { "-hide_banner", "-loglevel", "error", "-autoexit", "-ss", j.Start.ToString("0.000", Fmt.Inv),
                        "-t", (j.End - j.Start).ToString("0.000", Fmt.Inv), "-window_title", j.Name + "  [" + Fmt.Time(j.Start) + " – " + Fmt.Time(j.End) + "]", j.Path }));
                else Process.Start(new ProcessStartInfo(j.Path) { UseShellExecute = true });
            }
            catch (Exception e) { MessageBox.Show(this, "Couldn't play:\n" + e.Message, AppInfo.Name); }
        }

        // ------------------------------------------------------------------ converting

        public void ConvertAll()
        {
            if (Busy) return;
            var todo = Jobs.Where(j => j.Info != null && j.Status != "done").ToList();
            if (todo.Count == 0) todo = Jobs.Where(j => j.Info != null).ToList();
            Convert(todo);
        }

        void CancelConvert()
        {
            cancel.Cancel();
            StatusLabel.Text = "Cancelling…";
        }

        void SetBusy(bool busy)
        {
            Busy = busy;
            ConvertBtn.Text = busy ? "Cancel" : "Convert";
            ConvertBtn.BackColor = busy ? Theme.Bad : Theme.Accent;
            AllBtn.Enabled = !busy;
        }

        public void Convert(List<Job> jobs)
        {
            if (jobs.Count == 0) return;
            if (Ffmpeg == null) { MissingFfmpeg(); return; }
            Settings s = ReadSettings().Clone();
            SettingsStore.Save(S);
            cancel = new CancelFlag();
            CancelFlag myCancel = cancel;
            SetBusy(true);
            Progress.Value = 0;
            string ffmpeg = Ffmpeg;
            int total = jobs.Count;
            new Thread(delegate()
            {
                var outputs = new List<string>();
                var errors = new List<string>();
                for (int n = 0; n < total && !myCancel.IsCancelled; n++)
                {
                    Job j = jobs[n];
                    int idx = n;
                    string prefix = total > 1 ? "[" + (n + 1) + "/" + total + "] " : "";
                    j.Status = "working";
                    Ui(delegate { FilesList.Invalidate(); });
                    try
                    {
                        EncodeResult r = Encoder.Encode(ffmpeg, j.Path, j.Info, j.Start, j.End, s,
                            delegate(double p) { Ui(delegate { Progress.Value = (int)(1000 * (idx + p) / total); }); },
                            delegate(string m) { Ui(delegate { StatusLabel.ForeColor = Theme.Dim; StatusLabel.Text = prefix + m; }); },
                            myCancel);
                        j.Status = "done";
                        j.Result = r;
                        outputs.Add(r.Output);
                    }
                    catch (CancelledException) { j.Status = "ready"; }
                    catch (Exception e)
                    {
                        j.Status = "error";
                        errors.Add(j.Name + ": " + e.Message);
                        Log.Error(j.Path + ": " + e);
                    }
                    Ui(delegate { FilesList.Invalidate(); });
                }
                Ui(delegate { Done(outputs, errors, jobs, myCancel.IsCancelled, s); });
            }) { IsBackground = true }.Start();
        }

        void Done(List<string> outputs, List<string> errors, List<Job> jobs, bool cancelled, Settings s)
        {
            SetBusy(false);
            if (cancelled)
            {
                StatusLabel.ForeColor = Theme.Dim;
                StatusLabel.Text = "Cancelled.";
                Progress.Value = 0;
                return;
            }
            Progress.Value = 1000;
            string msg = "";
            if (outputs.Count > 0)
            {
                var first = jobs.First(j => j.Result != null && j.Result.Output == outputs[0]);
                msg = outputs.Count == 1 ? "✓ Saved " + System.IO.Path.GetFileName(outputs[0]) + " (" + Fmt.Size(first.Result.Size) + ")"
                                         : "✓ Converted " + outputs.Count + " videos";
                if (s.CopyClipboard && CopyToClipboard(outputs)) msg += "  ·  Copied to clipboard. Paste into Discord with Ctrl+V.";
                if (s.OpenFolder) Reveal(outputs[outputs.Count - 1]);
            }
            if (errors.Count > 0) msg += (msg.Length > 0 ? "  ·  " : "") + "✗ " + errors.Count + " failed";
            StatusLabel.ForeColor = errors.Count == 0 ? Theme.Good : outputs.Count > 0 ? Theme.Warn : Theme.Bad;
            StatusLabel.Text = msg;
            if (errors.Count > 0)
            {
                string all = string.Join("\n\n", errors.ToArray());
                MessageBox.Show(this, all.Length > 2000 ? all.Substring(0, 2000) : all, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // Put files on the clipboard so you can Ctrl+V them straight into Discord.
        public static bool CopyToClipboard(List<string> paths)
        {
            try
            {
                var list = new StringCollection();
                list.AddRange(paths.ToArray());
                Clipboard.SetFileDropList(list);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("clipboard: " + e.Message);
                return false;
            }
        }

        public static void Reveal(string path)
        {
            try
            {
                if (AppInfo.IsWindows) Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch { }
        }

        // ------------------------------------------------------------------ misc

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

        void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            SettingsStore.Save(ReadSettings());
            if (Busy)
            {
                if (MessageBox.Show(this, "A conversion is running. Cancel it and quit?", AppInfo.Name, MessageBoxButtons.YesNo) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                cancel.Cancel();
            }
            if (OnClosedHook != null) OnClosedHook();
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }
}
