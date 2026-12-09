#pragma warning disable CS0618 // DragEventArgs.Data: the Avalonia 11 drag & drop API
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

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

    public class MainWindow : Window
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
        public Grid Preview;
        public Image PreviewImage;
        public TextBlock TitleLabel, PosLabel, CodecHint, WarnLabel, StatusLabel, PreviewMessage, Badge, SampleHint;
        public Button SourceBtn, OutputBtn, ConvertBtn, AllBtn, AddBtn, RemoveBtn, PlayBtn, ResetBtn;
        public Timeline Timeline;
        public TextBox StartBox, EndBox, CustomBox, SuffixBox, OutDirBox;
        public RadioButton Size10, Size20, SizeCustom;
        public ComboBox CodecBox, ResBox, FpsBox, AudioBox, PresetBox;
        public CheckBox ClipCheck, OpenCheck;
        public ProgressBar Progress;
        public ScrollViewer SettingsScroll;
        public Grid EstGrid;
        public Action OnClosedHook;

        CancelFlag cancel = new CancelFlag();
        readonly object frameLock = new object();
        object[] frameWant;
        bool frameBusy;
        readonly DispatcherTimer frameTimer;
        Plan samplePlan;
        double sampleMid;
        int sampleToken;
        bool loading, closed, quitConfirmed;
        string previewError;
        string[] estKeys = new string[0], estVals = new string[0];
        readonly string tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dvc_ui_" + Guid.NewGuid().ToString("N").Substring(0, 8));

        public MainWindow() : this(new string[0]) { }

        public MainWindow(IEnumerable<string> files)
        {
            S = SettingsStore.Load();
            Directory.CreateDirectory(tmpDir);
            frameTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            frameTimer.Tick += delegate { frameTimer.Stop(); RequestFrame(); };
            LocateTools();
            Skin.Window(this, AppInfo.Name);
            Width = 1220;
            Height = 780;
            MinWidth = 1000;
            MinHeight = 700;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            BuildUi();
            LoadSettingsIntoUi();
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, OnDragOver);
            AddHandler(DragDrop.DropEvent, OnDrop);
            AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
            Closing += OnClosingWindow;
            AddFiles(files);
            ShowJob();
            Opened += delegate { if (Ffmpeg == null || Ffprobe == null) MissingFfmpeg(); };
        }

        // ------------------------------------------------------------------ layout

        void BuildUi()
        {
            var root = new Grid { Margin = new Thickness(6), ColumnDefinitions = new ColumnDefinitions("230,*,330"), RowDefinitions = new RowDefinitions("*,Auto") };
            Content = root;

            // left: files
            var lt = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), ColumnDefinitions = new ColumnDefinitions("*,*") };
            var head = Skin.Label("Videos", Skin.Fg, Skin.Big, true);
            Grid.SetColumnSpan(head, 2);
            lt.Children.Add(head);
            FilesList = new ListBox { Background = Brushes.Transparent, Margin = new Thickness(0, 4) };
            FilesList.SelectionChanged += delegate { OnSelect(); };
            Grid.SetRow(FilesList, 1);
            Grid.SetColumnSpan(FilesList, 2);
            lt.Children.Add(FilesList);
            AddBtn = Skin.Button("Add…"); AddBtn.HorizontalAlignment = HorizontalAlignment.Stretch; AddBtn.Click += delegate { _ = Browse(); };
            RemoveBtn = Skin.Button("Remove"); RemoveBtn.HorizontalAlignment = HorizontalAlignment.Stretch; RemoveBtn.Click += delegate { RemoveCurrent(); };
            Place(lt, AddBtn, 2, 0);
            Place(lt, RemoveBtn, 2, 1);
            Place(root, Skin.CardOf(lt), 0, 0);

            // center: preview + timeline
            var mt = new Grid { RowDefinitions = new RowDefinitions("Auto,*,52,Auto,Auto") };
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            TitleLabel = Skin.Label("Open a video to get started", Skin.Fg, Skin.Big, true);
            TitleLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            SourceBtn = Skin.Button("Source", true); SourceBtn.Click += delegate { SetView("source", true); };
            OutputBtn = Skin.Button("Preview output"); OutputBtn.Click += delegate { MakeSample(); };
            Place(top, TitleLabel, 0, 0);
            Place(top, SourceBtn, 0, 1);
            Place(top, OutputBtn, 0, 2);
            Place(mt, top, 0, 0);

            Preview = new Grid { Background = Brushes.Black, Margin = new Thickness(3, 8) };
            PreviewImage = new Image { Stretch = Stretch.Uniform };
            PreviewMessage = new TextBlock { Foreground = Skin.Brush(Skin.Dim), FontSize = Skin.Big, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                                             HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20) };
            Badge = new TextBlock { Foreground = Brushes.White, Background = Skin.Brush(Skin.Accent), FontWeight = FontWeight.SemiBold, FontSize = 12,
                                    Padding = new Thickness(6, 2), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left,
                                    VerticalAlignment = VerticalAlignment.Top, IsVisible = false };
            SampleHint = new TextBlock { Text = "Double-click to play the 4-second sample", Foreground = Skin.Brush(Skin.Dim), FontSize = 12, Margin = new Thickness(8),
                                         HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsVisible = false };
            Preview.Children.Add(PreviewImage);
            Preview.Children.Add(PreviewMessage);
            Preview.Children.Add(Badge);
            Preview.Children.Add(SampleHint);
            Preview.DoubleTapped += delegate { Play(); };
            Preview.SizeChanged += delegate { QueueFrame(150); };
            Place(mt, Preview, 1, 0);
            Timeline = new Timeline();
            Timeline.Changed += OnTimeline;
            Place(mt, Timeline, 2, 0);

            var trim = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,100,*,100,Auto") };
            var setStart = Skin.Button("[ Set start"); setStart.Click += delegate { SetStart(); };
            var setEnd = Skin.Button("Set end ]"); setEnd.Click += delegate { SetEnd(); };
            StartBox = Skin.Text(""); EndBox = Skin.Text("");
            foreach (var tb in new[] { StartBox, EndBox })
            {
                tb.AddHandler(KeyDownEvent, (object o, KeyEventArgs e) => { if (e.Key == Key.Enter) { TrimFromBoxes(); e.Handled = true; } }, RoutingStrategies.Tunnel);
                tb.LostFocus += delegate { TrimFromBoxes(); };
            }
            PosLabel = Skin.Label("", Skin.Fg);
            PosLabel.HorizontalAlignment = HorizontalAlignment.Center;
            Place(trim, setStart, 0, 0);
            Place(trim, StartBox, 0, 1);
            Place(trim, PosLabel, 0, 2);
            Place(trim, EndBox, 0, 3);
            Place(trim, setEnd, 0, 4);
            Place(mt, trim, 3, 0);

            var brow = new StackPanel { Orientation = Orientation.Horizontal };
            PlayBtn = Skin.Button("▶ Play clip"); PlayBtn.Click += delegate { Play(); };
            ResetBtn = Skin.Button("Reset trim"); ResetBtn.Click += delegate { ResetTrim(); };
            var keys = Skin.Label("Drag blue handles to trim · ←/→ seek · I / O set in/out · Space play", Skin.Dim, Skin.Small);
            keys.Margin = new Thickness(8, 0, 0, 0);
            brow.Children.Add(PlayBtn);
            brow.Children.Add(ResetBtn);
            brow.Children.Add(keys);
            Place(mt, brow, 4, 0);
            Place(root, Skin.CardOf(mt), 0, 1);

            Place(root, BuildSettings(), 0, 2);

            // bottom bar: progress + convert, always visible
            var bt = new Grid { ColumnDefinitions = new ColumnDefinitions("*,150,120"), RowDefinitions = new RowDefinitions("Auto,Auto"), Height = 50 };
            Progress = new ProgressBar { Minimum = 0, Maximum = 1000, Height = 8, MinHeight = 8, Margin = new Thickness(3, 8, 12, 2), VerticalAlignment = VerticalAlignment.Center };
            StatusLabel = Skin.Label("", Skin.Dim, 12);
            StatusLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            ConvertBtn = Skin.Button("Convert", true);
            ConvertBtn.FontWeight = FontWeight.SemiBold;
            ConvertBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            ConvertBtn.VerticalAlignment = VerticalAlignment.Stretch;
            ConvertBtn.Click += delegate { ConvertClicked(); };
            AllBtn = Skin.Button("Convert all");
            AllBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            AllBtn.VerticalAlignment = VerticalAlignment.Stretch;
            AllBtn.Click += delegate { ConvertAll(); };
            Place(bt, Progress, 0, 0);
            Place(bt, StatusLabel, 1, 0);
            Place(bt, ConvertBtn, 0, 1);
            Grid.SetRowSpan(ConvertBtn, 2);
            Place(bt, AllBtn, 0, 2);
            Grid.SetRowSpan(AllBtn, 2);
            var bar = Skin.CardOf(bt);
            bar.Padding = new Thickness(10, 6);
            Place(root, bar, 1, 0);
            Grid.SetColumnSpan(bar, 3);
        }

        static void Place(Grid g, Control c, int row, int col)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, col);
            g.Children.Add(c);
        }

        Control BuildSettings()
        {
            var t = new Grid { ColumnDefinitions = new ColumnDefinitions("100,*"), Margin = new Thickness(0, 0, 10, 0) };  // room for the scroll bar
            int row = 0;
            Action<Control, int, int, int> put = (c, r, col, span) =>
            {
                while (t.RowDefinitions.Count <= r) t.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                Grid.SetRow(c, r);
                Grid.SetColumn(c, col);
                Grid.SetColumnSpan(c, span);
                t.Children.Add(c);
            };
            Action<string, Control, string> add = (label, c, hint) =>
            {
                if (label != null)
                {
                    put(Skin.Label(label, Skin.Fg), row, 0, 1);
                    put(c, row, 1, 1);
                }
                else put(c, row, 0, 2);
                row++;
                if (hint != null)
                {
                    var h = Skin.Label(hint, Skin.Dim, Skin.Small);
                    h.Margin = new Thickness(3, 0, 3, 6);
                    h.TextWrapping = TextWrapping.Wrap;
                    put(h, row++, 1, 1);
                }
            };
            var title = Skin.Label("Settings", Skin.Fg, Skin.Big, true);
            title.Margin = new Thickness(3, 0, 3, 8);
            add(null, title, null);

            var sizes = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), Margin = new Thickness(2) };
            Size10 = Skin.Toggle("< 10 MB", "size"); Size20 = Skin.Toggle("< 20 MB", "size"); SizeCustom = Skin.Toggle("Custom", "size");
            Place(sizes, Size10, 0, 0); Place(sizes, Size20, 0, 1); Place(sizes, SizeCustom, 0, 2);
            add("Max size", sizes, null);
            var custom = new StackPanel { Orientation = Orientation.Horizontal };
            CustomBox = Skin.Text("25"); CustomBox.Width = 80;
            custom.Children.Add(CustomBox);
            custom.Children.Add(Skin.Label("MB", Skin.Fg));
            add("Custom size", custom, null);
            CodecBox = Skin.Combo(new[] { Options.CodecLabel("h264"), Options.CodecLabel("vp9") });
            add("Codec", CodecBox, null);
            CodecHint = Skin.Label("", Skin.Dim, Skin.Small);
            CodecHint.Margin = new Thickness(3, 0, 3, 6);
            put(CodecHint, row++, 1, 1);
            ResBox = Skin.Combo(Options.Resolutions); add("Resolution", ResBox, "Auto = sharpest size that fits");
            FpsBox = Skin.Combo(Options.FrameRates); add("Frame rate", FpsBox, "Auto = 60→30 fps when space is tight");
            AudioBox = Skin.Combo(Options.AudioRates); add("Audio kbps", AudioBox, null);
            PresetBox = Skin.Combo(Options.Presets); add("Encoder speed", PresetBox, "Slower = better quality");
            SuffixBox = Skin.Text("_discord"); add("File suffix", SuffixBox, null);
            var od = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            OutDirBox = Skin.Text("");
            var pick = Skin.Button("…");
            pick.Click += delegate { _ = PickOutDir(); };
            Place(od, OutDirBox, 0, 0);
            Place(od, pick, 0, 1);
            add("Save to", od, "Empty = next to the original");
            ClipCheck = Skin.Check("Copy result to clipboard (paste in Discord)"); add(null, ClipCheck, null);
            OpenCheck = Skin.Check("Show in folder when done"); add(null, OpenCheck, null);
            add(null, new Border { Height = 1, Background = Skin.Brush(Skin.Field), Margin = new Thickness(3, 8) }, null);
            EstGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("97,*") };
            add(null, EstGrid, null);
            WarnLabel = Skin.Label("", Skin.Warn, 12);
            WarnLabel.TextWrapping = TextWrapping.Wrap;
            add(null, WarnLabel, null);

            foreach (var r in new[] { Size10, Size20, SizeCustom }) r.IsCheckedChanged += delegate { SettingsChanged(); };
            foreach (var c in new[] { CodecBox, ResBox, FpsBox, AudioBox, PresetBox }) c.SelectionChanged += delegate { SettingsChanged(); };
            foreach (var tb in new[] { CustomBox, SuffixBox, OutDirBox }) tb.TextChanged += delegate { SettingsChanged(); };
            ClipCheck.IsCheckedChanged += delegate { SettingsChanged(); };
            OpenCheck.IsCheckedChanged += delegate { SettingsChanged(); };

            // never cut off on small screens / high scaling
            SettingsScroll = new ScrollViewer { Content = t, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                                                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
            return Skin.CardOf(SettingsScroll);
        }

        // ------------------------------------------------------------------ settings

        void LoadSettingsIntoUi()
        {
            loading = true;
            Size10.IsChecked = S.SizePreset == "10";
            Size20.IsChecked = S.SizePreset == "20";
            SizeCustom.IsChecked = S.SizePreset == "custom";
            CustomBox.Text = Fmt.Num(S.CustomMb);
            CodecBox.SelectedItem = Options.CodecLabel(S.Codec);
            ResBox.SelectedItem = S.Resolution;
            FpsBox.SelectedItem = S.Fps;
            AudioBox.SelectedItem = S.Audio;
            PresetBox.SelectedItem = S.Preset;
            SuffixBox.Text = S.Suffix;
            OutDirBox.Text = S.OutputDir;
            ClipCheck.IsChecked = S.CopyClipboard;
            OpenCheck.IsChecked = S.OpenFolder;
            loading = false;
            SettingsChanged();
        }

        public Settings ReadSettings()
        {
            S.SizePreset = Size10.IsChecked == true ? "10" : Size20.IsChecked == true ? "20" : "custom";
            double mb;
            if (Fmt.TryParseNumber(CustomBox.Text, out mb)) S.CustomMb = mb;
            S.Codec = (string)CodecBox.SelectedItem == Options.CodecLabel("vp9") ? "vp9" : "h264";
            S.Resolution = (string)ResBox.SelectedItem ?? "Auto";
            S.Fps = (string)FpsBox.SelectedItem ?? "Auto";
            S.Audio = (string)AudioBox.SelectedItem ?? "96";
            S.Preset = (string)PresetBox.SelectedItem ?? "medium";
            S.Suffix = SuffixBox.Text ?? "";
            S.OutputDir = (OutDirBox.Text ?? "").Trim();
            S.CopyClipboard = ClipCheck.IsChecked == true;
            S.OpenFolder = OpenCheck.IsChecked == true;
            return S.Resolve();
        }

        void SettingsChanged()
        {
            if (loading) return;
            ReadSettings();
            CustomBox.IsEnabled = SizeCustom.IsChecked == true;
            CodecHint.Text = Options.CodecHint(S.Codec);
            UpdateEstimate();
            if (View == "output") SetView("source", true);
        }

        async Task PickOutDir()
        {
            string d = await PickFolder("Save converted videos to…");
            if (d != null) OutDirBox.Text = d;
        }

        async Task<string> PickFolder(string title)
        {
            var r = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            return r.Count > 0 ? r[0].TryGetLocalPath() : null;
        }

        public string EstimateText
        {
            get
            {
                var lines = new List<string>();
                for (int i = 0; i < Math.Min(estKeys.Length, estVals.Length); i++) lines.Add(estKeys[i] + " " + estVals[i]);
                return string.Join("\n", lines);
            }
        }

        public void UpdateEstimate()
        {
            var j = Cur;
            if (j == null || j.Info == null)
            {
                estKeys = estVals = new string[0];
                WarnLabel.Text = "";
            }
            else
            {
                Plan p = Planner.Compute(j.Info, S, j.Start, j.End);
                estKeys = new[] { "Clip length", "Format", "Output", "Video", "Audio", "Target", "Saves as" };
                estVals = new[] { Fmt.Time(p.Duration), Options.CodecLabel(S.Codec),
                                  p.Width + "×" + p.Height + " @ " + Math.Round(p.Fps).ToString(Fmt.Inv) + " fps", Fmt.Kbps(p.VideoKbps),
                                  p.AudioKbps > 0 ? Fmt.Kbps(p.AudioKbps) : "none", "≤ " + Fmt.Size(p.LimitBytes),
                                  System.IO.Path.GetFileName(Encoder.OutputPath(j.Path, S)) };
                var warn = new List<string>(p.Warnings);
                if (j.Start < 0.05 && j.End > j.Info.Duration - 0.05 && j.Info.Size <= p.LimitBytes)
                    warn.Add("This file is already under the limit; you may not need to convert it.");
                WarnLabel.Text = string.Join("\n", warn);
            }
            EstGrid.Children.Clear();
            EstGrid.RowDefinitions.Clear();
            for (int i = 0; i < estKeys.Length; i++)
            {
                EstGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var k = Skin.Label(estKeys[i], Skin.Dim, 12.5);
                k.Margin = new Thickness(3, 1);
                var v = Skin.Label(estVals[i], Skin.Fg, 12.5);
                v.Margin = new Thickness(3, 1);
                v.TextWrapping = TextWrapping.Wrap;
                Place(EstGrid, k, i, 0);
                Place(EstGrid, v, i, 1);
            }
        }

        // ------------------------------------------------------------------ tools

        void LocateTools()
        {
            Ffmpeg = Tools.Find("ffmpeg", S.FfmpegDir);
            Ffprobe = Tools.Find("ffprobe", S.FfmpegDir);
            Ffplay = Tools.Find("ffplay", S.FfmpegDir);
        }

        async void MissingFfmpeg()
        {
            string r = await Dialogs.Show(this, "ffmpeg wasn't found.\n\n" + Tools.InstallHint + ", or choose the folder that contains ffmpeg and ffprobe.",
                                          AppInfo.Name, "Choose folder…", "Later");
            if (r != "Choose folder…") return;
            string d = await PickFolder("Folder containing ffmpeg and ffprobe");
            if (d == null) return;
            S.FfmpegDir = d;
            LocateTools();
            SettingsStore.Save(S);
            if (Ffmpeg == null || Ffprobe == null) await Dialogs.Show(this, "ffmpeg / ffprobe not found in that folder.");
            else foreach (var j in Jobs) if (j.Status == "error" || j.Status == "loading") LoadJob(j);
        }

        // ------------------------------------------------------------------ files

        // Shows the Add dialog. With OpenDialog set (tests) it finishes synchronously.
        public async Task Browse()
        {
            string start = S.LastDir;
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start))
                start = Cur != null ? System.IO.Path.GetDirectoryName(Cur.Path) : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            string[] files;
            if (OpenDialog != null) files = OpenDialog(start);
            else
            {
                var opts = new FilePickerOpenOptions
                {
                    Title = "Choose videos", AllowMultiple = true,
                    FileTypeFilter = new[] { new FilePickerFileType("Video files") { Patterns = VideoExts.Select(e => "*" + e).ToArray() }, FilePickerFileTypes.All }
                };
                try { if (!string.IsNullOrEmpty(start)) opts.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(start); } catch { }
                var picked = await StorageProvider.OpenFilePickerAsync(opts);
                files = picked.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray();
            }
            if (files == null || files.Length == 0) return;
            S.LastDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(files[0]));
            SettingsStore.Save(ReadSettings());
            AddFiles(files);
        }

        // Called for dropped files and for files handed over by a second launch.
        public void Receive(string[] paths)
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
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
                FilesList.Items.Add(new ListBoxItem { Content = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis }, Tag = job, Padding = new Thickness(8, 4) });
                LoadJob(job);
                if (first == null) first = job;
            }
            RefreshList();
            if (first != null) FilesList.SelectedIndex = Jobs.IndexOf(first);
        }

        // Status icon + colour per file (replaces the owner-drawn list of the WinForms version).
        public void RefreshList()
        {
            foreach (ListBoxItem item in FilesList.Items.OfType<ListBoxItem>())
            {
                var j = (Job)item.Tag;
                var tb = (TextBlock)item.Content;
                string icon = j.Status == "done" ? "✓" : j.Status == "error" ? "✗" : j.Status == "working" ? "⟳" : j.Status == "loading" ? "…" : "•";
                tb.Text = icon + "  " + j.Name;
                tb.Foreground = Skin.Brush(j.Status == "done" ? Skin.Good : j.Status == "error" ? Skin.Bad : j.Status == "working" ? Skin.Warn : Skin.Fg);
                ToolTip.SetTip(item, j.Error != null ? j.Path + "\n" + j.Error : j.Path);
            }
        }

        void LoadJob(Job j)
        {
            j.Status = "loading";
            j.Error = null;
            RefreshList();
            if (Ffprobe == null) { j.Status = "error"; j.Error = "ffmpeg/ffprobe not found"; RefreshList(); ShowJob(); return; }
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
                    RefreshList();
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
            Cur = null;
            FilesList.Items.RemoveAt(i);
            if (Jobs.Count > 0) FilesList.SelectedIndex = Math.Min(i, Jobs.Count - 1);
            if (Cur == null) ShowJob();
        }

        void OnDragOver(object sender, DragEventArgs e)
        {
            e.DragEffects = Platform.HasFiles(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        public void OnDrop(object sender, DragEventArgs e)
        {
            var files = Platform.DroppedPaths(e.Data);
            if (files.Count > 0) Dispatcher.UIThread.Post(() => Receive(files.ToArray()));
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
            try { s = Fmt.ParseTime(StartBox.Text ?? ""); e = Fmt.ParseTime(EndBox.Text ?? ""); }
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
            var focused = FocusManager?.GetFocusedElement();
            if (focused is TextBox || focused is ComboBox || focused is ComboBoxItem) return;
            bool shift = (e.KeyModifiers & KeyModifiers.Shift) != 0;
            if (e.Key == Key.Left) Seek(shift ? -0.1 : -1);
            else if (e.Key == Key.Right) Seek(shift ? 0.1 : 1);
            else if (e.Key == Key.I) SetStart();
            else if (e.Key == Key.O) SetEnd();
            else if (e.Key == Key.Space) Play();
            else if (e.Key == Key.Delete) RemoveCurrent();
            else return;
            e.Handled = true;
        }

        // ------------------------------------------------------------------ preview

        void QueueFrame(int delay)
        {
            frameTimer.Stop();
            if (delay <= 0) RequestFrame();
            else { frameTimer.Interval = TimeSpan.FromMilliseconds(delay); frameTimer.Start(); }
        }

        void RequestFrame()
        {
            var j = Cur;
            if (j == null || j.Info == null || Ffmpeg == null) { UpdateOverlay(); return; }
            double scale = RenderScaling > 0 ? RenderScaling : 1;
            int w = Math.Max(64, (int)(Preview.Bounds.Width * scale)), h = Math.Max(36, (int)(Preview.Bounds.Height * scale));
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

        void ShowFrame(byte[] png, string kind, Job job, string err)
        {
            if (job != Cur || kind != View) return;
            Bitmap img = null;
            if (png != null && png.Length > 0)
            {
                try { img = new Bitmap(new MemoryStream(png)); }
                catch (Exception e) { err = e.Message; }
            }
            previewError = img == null ? (err ?? "no frame") : null;
            SetPreviewImage(img);
        }

        void SetPreviewImage(Bitmap img)
        {
            var old = PreviewImage.Source as Bitmap;
            PreviewImage.Source = img;
            if (old != null) old.Dispose();
            if (img != null) previewError = null;
            UpdateOverlay();
        }

        void UpdateOverlay()
        {
            string msg = null;
            Color color = Skin.Dim;
            if (Cur == null) msg = "Drop videos here\nor click Add…" + (AppInfo.IsWindows ? " / right-click a video › Send to" : "");
            else if (Cur.Error != null) { msg = "Couldn't read this file:\n" + Cur.Error; color = Skin.Bad; }
            else if (Cur.Info == null) msg = "Loading…";
            else if (PreviewImage.Source == null && previewError != null) msg = "Preview unavailable:\n" + previewError;
            PreviewMessage.Text = msg ?? "";
            PreviewMessage.Foreground = Skin.Brush(color);
            PreviewMessage.IsVisible = msg != null;
            bool output = View == "output" && samplePlan != null && Cur != null;
            Badge.IsVisible = SampleHint.IsVisible = output;
            if (output) Badge.Text = "OUTPUT PREVIEW · " + samplePlan.Width + "×" + samplePlan.Height + " · " + samplePlan.VideoKbps + " kbps";
        }

        void StyleViewButtons()
        {
            SourceBtn.Classes.Set("accent", View == "source");
            OutputBtn.Classes.Set("accent", View == "output");
            UpdateOverlay();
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
            OutputBtn.Content = "Encoding sample…";
            string ffmpeg = Ffmpeg;
            new Thread(delegate()
            {
                string err = null;
                try { Encoder.SampleEncode(ffmpeg, j.Path, plan, s, t0, length, outPath); }
                catch (Exception e) { err = e.Message; }
                Ui(delegate
                {
                    OutputBtn.Content = "Preview output";
                    if (token != sampleToken || j != Cur) return;
                    if (err != null) { _ = Dialogs.Show(this, "Couldn't encode the preview:\n" + err); return; }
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
                    else Platform.Open(SamplePath);
                    return;
                }
                if (Ffplay != null)
                    Process.Start(Proc.Info(Ffplay, new[] { "-hide_banner", "-loglevel", "error", "-autoexit", "-ss", j.Start.ToString("0.000", Fmt.Inv),
                        "-t", (j.End - j.Start).ToString("0.000", Fmt.Inv), "-window_title", j.Name + "  [" + Fmt.Time(j.Start) + " – " + Fmt.Time(j.End) + "]", j.Path }));
                else Platform.Open(j.Path);
            }
            catch (Exception e) { _ = Dialogs.Show(this, "Couldn't play:\n" + e.Message); }
        }

        // ------------------------------------------------------------------ converting

        public void ConvertClicked()
        {
            if (Busy) CancelConvert();
            else if (Cur != null && Cur.Info != null) Convert(new List<Job> { Cur });
        }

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
            ConvertBtn.Content = busy ? "Cancel" : "Convert";
            ConvertBtn.Classes.Set("accent", !busy);
            ConvertBtn.Classes.Set("danger", busy);
            AllBtn.IsEnabled = !busy;
        }

        void SetStatus(string text, Color color)
        {
            StatusLabel.Text = text;
            StatusLabel.Foreground = Skin.Brush(color);
            ToolTip.SetTip(StatusLabel, string.IsNullOrEmpty(text) ? null : text);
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
                    Ui(RefreshList);
                    try
                    {
                        EncodeResult r = Encoder.Encode(ffmpeg, j.Path, j.Info, j.Start, j.End, s,
                            p => Ui(delegate { Progress.Value = (int)(1000 * (idx + p) / total); }),
                            m => Ui(delegate { SetStatus(prefix + m, Skin.Dim); }),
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
                    Ui(RefreshList);
                }
                Ui(delegate { Done(outputs, errors, jobs, myCancel.IsCancelled, s); });
            }) { IsBackground = true }.Start();
        }

        void Done(List<string> outputs, List<string> errors, List<Job> jobs, bool cancelled, Settings s)
        {
            SetBusy(false);
            if (cancelled)
            {
                SetStatus("Cancelled.", Skin.Dim);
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
                if (s.CopyClipboard && Platform.CopyFiles(this, outputs))
                    msg += "  ·  Copied to clipboard. Paste into Discord with " + (AppInfo.IsMac ? "⌘V." : "Ctrl+V.");
                if (s.OpenFolder) Platform.Reveal(outputs[outputs.Count - 1]);
            }
            if (errors.Count > 0) msg += (msg.Length > 0 ? "  ·  " : "") + "✗ " + errors.Count + " failed";
            SetStatus(msg, errors.Count == 0 ? Skin.Good : outputs.Count > 0 ? Skin.Warn : Skin.Bad);
            if (errors.Count > 0)
            {
                string all = string.Join("\n\n", errors);
                _ = Dialogs.Show(this, all.Length > 2000 ? all.Substring(0, 2000) : all);
            }
        }

        // ------------------------------------------------------------------ misc

        // Run on the UI thread (from worker threads); ignored once the window has closed.
        public void Ui(Action a)
        {
            if (closed) return;
            if (Dispatcher.UIThread.CheckAccess()) a();
            else Dispatcher.UIThread.Post(() => { if (!closed) a(); });
        }

        void OnClosingWindow(object sender, WindowClosingEventArgs e)
        {
            SettingsStore.Save(ReadSettings());
            if (Busy && !quitConfirmed)
            {
                e.Cancel = true;
                AskQuit();
                return;
            }
            if (Busy) cancel.Cancel();
            closed = true;
            frameTimer.Stop();
            OnClosedHook?.Invoke();
            try { Directory.Delete(tmpDir, true); } catch { }
        }

        async void AskQuit()
        {
            if (await Dialogs.Show(this, "A conversion is running. Cancel it and quit?", AppInfo.Name, "Quit", "Keep converting") != "Quit") return;
            quitConfirmed = true;
            Close();
        }
    }
}
