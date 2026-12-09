// Discord Video Converter - core logic (no UI): settings, ffprobe, planning, encoding, single instance.
// Runs on Windows, Linux and macOS (.NET 8); the UI lives in src/App.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DiscordVideoConverter
{
    // The version comes from version.txt via Directory.Build.props (assembly informational version).
    public static class BuildInfo
    {
        public static readonly string Version =
            typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
    }

    public static class AppInfo
    {
        public const string Name = "Discord Video Converter";
        public static string Version => BuildInfo.Version;
        public static readonly bool IsWindows = OperatingSystem.IsWindows();
        public static readonly bool IsMac = OperatingSystem.IsMacOS();
        public static readonly bool IsLinux = OperatingSystem.IsLinux();
        public static string AppDir => AppContext.BaseDirectory;
    }

    // Numbers are always formatted with "." (Windows set to e.g. Bulgarian uses ","), so file names,
    // settings and ffmpeg arguments look the same on every PC.
    public static class Fmt
    {
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Time(double t)
        {
            if (t < 0) t = 0;
            int h = (int)(t / 3600);
            int m = (int)(t % 3600 / 60);
            double s = t % 60;
            return h >= 1 ? h.ToString(Inv) + ":" + m.ToString("00", Inv) + ":" + s.ToString("00.00", Inv)
                          : m.ToString(Inv) + ":" + s.ToString("00.00", Inv);
        }

        public static double ParseTime(string text)
        {
            double total = 0;
            foreach (string part in text.Trim().Split(':'))
            {
                total = total * 60 + double.Parse(part.Trim().Replace(',', '.'), NumberStyles.Float, Inv);
            }
            return total;
        }

        public static bool TryParseNumber(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, Inv, out value);
        }

        public static string Size(long bytes) { return (bytes / 1000000.0).ToString("0.00", Inv) + " MB"; }
        public static string Size(double bytes) { return (bytes / 1000000.0).ToString("0.00", Inv) + " MB"; }
        public static string Num(double v) { return v.ToString("0.###", Inv); }
        public static string Kbps(int v) { return v.ToString("#,0", Inv) + " kbps"; }
    }

    public static class Log
    {
        public static string Dir
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("DVC_LOG_DIR");
                if (!string.IsNullOrEmpty(env)) return env;
                try
                {
                    string probe = Path.Combine(AppInfo.AppDir, ".write_test");
                    File.WriteAllText(probe, "");
                    File.Delete(probe);
                    return AppInfo.AppDir;
                }
                catch { return SettingsStore.Dir; }
            }
        }

        public static string ErrorLog { get { return Path.Combine(Dir, "error.log"); } }

        public static void Error(string text)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(ErrorLog, DateTime.Now.ToString("[yyyy-MM-dd HH:mm:ss] ", Fmt.Inv) + text + Environment.NewLine);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ settings

    public class Settings
    {
        public string SizePreset = "20";   // "10", "20" or "custom"
        public double CustomMb = 25;
        public double TargetMb = 20;       // resolved from the two above
        public double SafetyPct = 3;
        public string Resolution = "Auto";
        public string Fps = "Auto";
        public string Audio = "96";
        public string Preset = "medium";
        public string Codec = "h264";      // "h264" (MP4) or "vp9" (WebM)
        public string Suffix = "_discord";
        public string OutputDir = "";
        public bool CopyClipboard = true;
        public bool OpenFolder = false;
        public string FfmpegDir = "";
        public string LastDir = "";        // folder the Add dialog opens in

        public Settings Clone() { return (Settings)MemberwiseClone(); }

        public bool IsVp9 { get { return Codec == "vp9"; } }

        // Turn the size preset (or custom size) into the actual limit in MB.
        public Settings Resolve()
        {
            if (SizePreset == "10" || SizePreset == "20")
            {
                TargetMb = SizePreset == "10" ? 10 : 20;
            }
            else
            {
                SizePreset = "custom";
                if (double.IsNaN(CustomMb) || double.IsInfinity(CustomMb)) CustomMb = 25;
                CustomMb = Math.Max(0.5, CustomMb);
                TargetMb = CustomMb;
            }
            if (Codec != "h264" && Codec != "vp9") Codec = "h264";
            return this;
        }
    }

    public static class Options
    {
        public static readonly string[] Resolutions = { "Auto", "Original", "1080p", "720p", "540p", "480p", "360p" };
        public static readonly string[] FrameRates = { "Auto", "Original", "60", "30", "24" };
        public static readonly string[] AudioRates = { "160", "128", "96", "64", "48", "None" };
        public static readonly string[] Presets = { "veryfast", "faster", "fast", "medium", "slow", "slower" };
        public static readonly int[] AutoHeights = { 1080, 720, 540, 480, 360, 240 };
        public static string CodecLabel(string codec) { return codec == "vp9" ? "VP9 (WebM)" : "H.264 (MP4)"; }
        public static string CodecHint(string codec)
        {
            return codec == "vp9" ? "Sharper, plays in Discord, much slower" : "Fast, plays everywhere";
        }
        public static int Vp9Speed(string preset)
        {
            switch (preset)
            {
                case "veryfast": return 5;
                case "faster": return 4;
                case "fast": return 3;
                case "slow": return 1;
                case "slower": return 0;
                default: return 2;
            }
        }
    }

    // JSON as plain objects: objects -> Dictionary<string, object>, arrays -> object[], numbers -> double.
    public static class Json
    {
        public static object ToObject(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object: return ToDict(e);
                case JsonValueKind.Array: return e.EnumerateArray().Select(ToObject).ToArray();
                case JsonValueKind.String: return e.GetString();
                case JsonValueKind.Number: return e.GetDouble();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                default: return null;
            }
        }

        public static Dictionary<string, object> ToDict(JsonElement e)
        {
            var d = new Dictionary<string, object>();
            foreach (var p in e.EnumerateObject()) d[p.Name] = ToObject(p.Value);
            return d;
        }

        public static object Parse(string text)
        {
            using var doc = JsonDocument.Parse(text);
            return ToObject(doc.RootElement);
        }
    }

    public static class SettingsStore
    {
        public static string Dir
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("DVC_CONFIG_DIR");
                if (!string.IsNullOrEmpty(env)) return env;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DiscordVideoConverter");
            }
        }

        public static string FilePath { get { return Path.Combine(Dir, "settings.json"); } }

        // Same file and keys as the earlier Python version, so existing settings carry over.
        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s.Resolve();
                using var doc = JsonDocument.Parse(File.ReadAllText(FilePath, Encoding.UTF8));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return s.Resolve();
                var d = Json.ToDict(doc.RootElement);
                s.SizePreset = Str(d, "size_preset", s.SizePreset);
                s.CustomMb = Num(d, "custom_mb", s.CustomMb);
                s.SafetyPct = Num(d, "safety_pct", s.SafetyPct);
                s.Resolution = Pick(d, "resolution", s.Resolution, Options.Resolutions);
                s.Fps = Pick(d, "fps", s.Fps, Options.FrameRates);
                s.Audio = Pick(d, "audio", s.Audio, Options.AudioRates);
                s.Preset = Pick(d, "preset", s.Preset, Options.Presets);
                s.Codec = Str(d, "codec", s.Codec);
                s.Suffix = Str(d, "suffix", s.Suffix);
                s.OutputDir = Str(d, "output_dir", s.OutputDir);
                s.CopyClipboard = Bool(d, "copy_clipboard", s.CopyClipboard);
                s.OpenFolder = Bool(d, "open_folder", s.OpenFolder);
                s.FfmpegDir = Str(d, "ffmpeg_dir", s.FfmpegDir);
                s.LastDir = Str(d, "last_dir", s.LastDir);
            }
            catch (Exception e)
            {
                Log.Error("load settings: " + e.Message);
            }
            return s.Resolve();
        }

        public static void Save(Settings s)
        {
            try
            {
                s.Resolve();
                var d = new Dictionary<string, object>();
                d["size_preset"] = s.SizePreset;
                d["custom_mb"] = s.CustomMb;
                d["target_mb"] = s.TargetMb;
                d["safety_pct"] = s.SafetyPct;
                d["resolution"] = s.Resolution;
                d["fps"] = s.Fps;
                d["audio"] = s.Audio;
                d["preset"] = s.Preset;
                d["codec"] = s.Codec;
                d["suffix"] = s.Suffix;
                d["output_dir"] = s.OutputDir;
                d["copy_clipboard"] = s.CopyClipboard;
                d["open_folder"] = s.OpenFolder;
                d["ffmpeg_dir"] = s.FfmpegDir;
                d["last_dir"] = s.LastDir;
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                Log.Error("save settings: " + e.Message);
            }
        }

        static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v;
            return d.TryGetValue(k, out v) && v is string ? (string)v : def;
        }

        static string Pick(Dictionary<string, object> d, string k, string def, string[] allowed)
        {
            string v = Str(d, k, def);
            return Array.IndexOf(allowed, v) >= 0 ? v : def;
        }

        static double Num(Dictionary<string, object> d, string k, double def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            if (v is double) return (double)v;
            double parsed;
            return v is string && Fmt.TryParseNumber((string)v, out parsed) ? parsed : def;
        }

        static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v;
            return d.TryGetValue(k, out v) && v is bool ? (bool)v : def;
        }
    }

    // ------------------------------------------------------------------ processes / tools

    public static class Proc
    {
        // Quote one argument the way Windows programs split command lines (and mono on Linux accepts).
        public static string Quote(string s)
        {
            if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return s;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in s)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); slashes = 0; continue; }
                sb.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }

        public static string Join(IEnumerable<string> args)
        {
            var parts = new List<string>();
            foreach (string a in args) parts.Add(Quote(a));
            return string.Join(" ", parts.ToArray());
        }

        public static ProcessStartInfo Info(string file, IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(file);
            foreach (string a in args) psi.ArgumentList.Add(a);  // quoted by .NET the same way on every OS
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            return psi;
        }

        // Runs a tool and returns its stdout bytes; throws with the end of stderr on failure.
        public static byte[] Capture(string file, IEnumerable<string> args)
        {
            using (Process p = Process.Start(Info(file, args)))
            {
                var errTask = p.StandardError.ReadToEndAsync();
                var ms = new MemoryStream();
                p.StandardOutput.BaseStream.CopyTo(ms);
                p.WaitForExit();
                string err = errTask.Result.Trim();
                if (p.ExitCode != 0)
                {
                    if (err.Length > 800) err = err.Substring(err.Length - 800);
                    throw new Exception(err.Length > 0 ? err : "exit code " + p.ExitCode);
                }
                return ms.ToArray();
            }
        }

        public static string CaptureText(string file, IEnumerable<string> args)
        {
            return Encoding.UTF8.GetString(Capture(file, args));
        }
    }

    public static class Tools
    {
        static string ExeName(string name) { return AppInfo.IsWindows ? name + ".exe" : name; }

        public static string Find(string name, string extraDir)
        {
            string exe = ExeName(name);
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(extraDir))
            {
                candidates.Add(Path.Combine(extraDir, exe));
                candidates.Add(Path.Combine(Path.Combine(extraDir, "bin"), exe));
            }
            candidates.Add(Path.Combine(AppInfo.AppDir, exe));
            candidates.Add(Path.Combine(AppInfo.AppDir, Path.Combine("ffmpeg", Path.Combine("bin", exe))));
            foreach (string c in candidates) if (File.Exists(c)) return c;
            string onPath = OnPath(exe);
            if (onPath != null) return onPath;
            if (AppInfo.IsWindows)  // winget installs that this process's PATH may not know about yet
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string link = Path.Combine(local, @"Microsoft\WinGet\Links\" + exe);
                if (File.Exists(link)) return link;
                string pkgs = Path.Combine(local, @"Microsoft\WinGet\Packages");
                try
                {
                    if (Directory.Exists(pkgs))
                        foreach (string d in Directory.GetDirectories(pkgs))
                            if (Path.GetFileName(d).IndexOf("ffmpeg", StringComparison.OrdinalIgnoreCase) >= 0)
                                foreach (string f in Directory.GetFiles(d, exe, SearchOption.AllDirectories)) return f;
                }
                catch { }
            }
            else
            {
                // GUI apps on macOS (and some Linux launchers) don't get the shell's PATH.
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                foreach (string d in new[] { "/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/bin", "/snap/bin",
                                             "/opt/local/bin", Path.Combine(home, ".local", "bin"), Path.Combine(home, "bin") })
                {
                    string f = Path.Combine(d, exe);
                    if (File.Exists(f)) return f;
                }
            }
            return null;
        }

        // What to tell the user when ffmpeg is missing.
        public static string InstallHint
        {
            get
            {
                if (AppInfo.IsWindows) return "Run Setup.exe again to install it";
                if (AppInfo.IsMac) return "Install it with Homebrew (brew install ffmpeg)";
                return "Install it with your package manager (e.g. sudo apt install ffmpeg)";
            }
        }

        public static string OnPath(string exe)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                try
                {
                    if (dir.Trim().Length == 0) continue;
                    string f = Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"')), exe);
                    if (File.Exists(f)) return f;
                }
                catch { }
            }
            return null;
        }
    }

    // ------------------------------------------------------------------ ffprobe

    public class MediaInfo
    {
        public int Width, Height;
        public double Fps = 30, Duration;
        public bool HasAudio;
        public long Size;
        public string Codec = "?";

        public MediaInfo() { }

        public MediaInfo(string ffprobe, string path)
        {
            string json = Proc.CaptureText(ffprobe, new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path });
            Dictionary<string, object> data;
            try { data = Json.Parse(json) as Dictionary<string, object>; }
            catch (JsonException) { data = null; }
            if (data == null) throw new Exception("ffprobe returned nothing for this file.");
            var streams = new List<Dictionary<string, object>>();
            object so;
            if (data.TryGetValue("streams", out so) && so is object[])
                foreach (object o in (object[])so) if (o is Dictionary<string, object>) streams.Add((Dictionary<string, object>)o);
            object fo;
            var fmt = data.TryGetValue("format", out fo) ? fo as Dictionary<string, object> : null;
            if (fmt == null) fmt = new Dictionary<string, object>();

            Dictionary<string, object> v = null;
            foreach (var s in streams)
            {
                string type = S(s, "codec_type");
                if (type == "audio") HasAudio = true;
                if (type == "video" && v == null && !IsAttachedPic(s)) v = s;
            }
            if (v == null) throw new Exception("No video stream found in this file.");
            Duration = D(fmt, "duration");
            if (Duration <= 0) Duration = D(v, "duration");
            if (Duration <= 0) throw new Exception("Could not read the video's duration.");
            Size = (long)D(fmt, "size");
            if (Size <= 0) Size = new FileInfo(path).Length;
            int w = (int)D(v, "width"), h = (int)D(v, "height");
            int rot = 0;
            object tags;
            if (v.TryGetValue("tags", out tags) && tags is Dictionary<string, object>) rot = (int)D((Dictionary<string, object>)tags, "rotate");
            object sdl;
            if (v.TryGetValue("side_data_list", out sdl) && sdl is object[])
                foreach (object o in (object[])sdl)
                {
                    var sd = o as Dictionary<string, object>;
                    if (sd != null && sd.ContainsKey("rotation")) rot = (int)D(sd, "rotation");
                }
            if (Math.Abs(rot) % 180 == 90) { int t = w; w = h; h = t; }
            Width = w;
            Height = h;
            foreach (string key in new[] { "avg_frame_rate", "r_frame_rate" })
            {
                string[] parts = S(v, key).Split('/');
                double num, den;
                if (parts.Length == 2 && Fmt.TryParseNumber(parts[0], out num) && Fmt.TryParseNumber(parts[1], out den) && num > 0 && den > 0)
                {
                    Fps = num / den;
                    break;
                }
            }
            Codec = S(v, "codec_name");
        }

        static bool IsAttachedPic(Dictionary<string, object> s)
        {
            object d;
            if (!s.TryGetValue("disposition", out d)) return false;
            var disp = d as Dictionary<string, object>;
            return disp != null && D(disp, "attached_pic") > 0;
        }

        static string S(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, Fmt.Inv) : "";
        }

        static double D(Dictionary<string, object> d, string k)
        {
            double r;
            return Fmt.TryParseNumber(S(d, k), out r) ? r : 0;
        }
    }

    // ------------------------------------------------------------------ planning

    public class Plan
    {
        public double Duration;
        public int VideoKbps, AudioKbps, Width, Height;
        public double Fps, LimitBytes;
        public string Vf;
        public List<string> Warnings = new List<string>();
    }

    public static class Planner
    {
        // Work out bitrates, resolution and fps for a clip so it lands under the size limit.
        public static Plan Compute(MediaInfo info, Settings s, double start, double end)
        {
            var p = new Plan();
            double dur = Math.Max(0.1, end - start);
            p.Duration = dur;
            p.LimitBytes = s.TargetMb * 1000000;
            double budget = p.LimitBytes * 8 * (1 - s.SafetyPct / 100) - 8 * 40000;  // container overhead
            int audio = (s.Audio == "None" || !info.HasAudio) ? 0 : int.Parse(s.Audio, Fmt.Inv);
            double video = budget / dur / 1000 - audio;
            while (audio > 48 && video < 250)
            {
                audio = audio == 160 ? 128 : audio == 128 ? 96 : audio == 96 ? 64 : 48;
                video = budget / dur / 1000 - audio;
            }
            if (audio > 0 && video < 150) p.Warnings.Add("Clip is long for this size: audio lowered to 48 kbps.");
            if (video < 60)
            {
                p.Warnings.Add("Too long for this size limit: the result will look very bad. Trim it or raise the limit.");
                video = Math.Max(video, 30);
            }
            video = Math.Min(video, 20000);

            double srcFps = info.Fps > 0 ? info.Fps : 30;
            double fps = 0;
            if (s.Fps == "Auto")
            {
                if (srcFps > 31 && video < 2500) fps = 30;
            }
            else if (s.Fps != "Original")
            {
                double n = double.Parse(s.Fps, Fmt.Inv);
                if (n < srcFps - 0.5) fps = n;
            }
            double effFps = fps > 0 ? fps : srcFps;

            int w = info.Width, h = info.Height;
            int shortSide = Math.Min(w, h), longSide = Math.Max(w, h);
            double minBpp = s.IsVp9 ? 0.032 : 0.045;  // VP9 holds up at lower bits per pixel
            int targetShort = 0;
            if (s.Resolution == "Auto")
            {
                int chosen = 0;
                foreach (int hh in Options.AutoHeights)
                {
                    if (hh > shortSide) continue;
                    double px = hh * (longSide * (double)hh / shortSide);
                    if (video * 1000 / (px * effFps) >= minBpp) { chosen = hh; break; }
                }
                if (chosen == 0) chosen = Math.Min(shortSide, 240);
                if (chosen < shortSide) targetShort = chosen;
            }
            else if (s.Resolution != "Original")
            {
                int hh = int.Parse(s.Resolution.TrimEnd('p'), Fmt.Inv);
                if (hh < shortSide) targetShort = hh;
            }

            string scale;
            if (targetShort > 0)
            {
                int newLong = (int)(Math.Round(longSide * (double)targetShort / shortSide / 2) * 2);
                if (w >= h) { p.Width = newLong; p.Height = targetShort; scale = "scale=-2:" + targetShort; }
                else { p.Width = targetShort; p.Height = newLong; scale = "scale=" + targetShort + ":-2"; }
            }
            else
            {
                p.Width = w - w % 2;
                p.Height = h - h % 2;
                scale = "scale=trunc(iw/2)*2:trunc(ih/2)*2";
            }
            p.Vf = fps > 0 ? scale + ",fps=" + Fmt.Num(fps) : scale;
            p.VideoKbps = (int)video;
            p.AudioKbps = audio;
            p.Fps = effFps;
            return p;
        }
    }

    // ------------------------------------------------------------------ encoding

    public class CancelledException : Exception
    {
        public CancelledException() : base("Cancelled") { }
    }

    public class CancelFlag
    {
        volatile bool cancelled;
        Process current;
        readonly object gate = new object();

        public bool IsCancelled { get { return cancelled; } }

        public void Cancel()
        {
            cancelled = true;
            lock (gate)
            {
                try { if (current != null && !current.HasExited) current.Kill(); } catch { }
            }
        }

        public void Attach(Process p) { lock (gate) current = p; if (cancelled) Cancel(); }
        public void Detach() { lock (gate) current = null; }
    }

    public delegate void FfmpegRunner(string ffmpeg, List<string> args, double duration, Action<double> onProgress, CancelFlag cancel);

    public class EncodeResult
    {
        public string Output;
        public long Size;
        public Plan Plan;
    }

    public static class Encoder
    {
        // Tests replace this to simulate encoders without running ffmpeg.
        public static FfmpegRunner Runner = RunFfmpeg;

        public static string OutputPath(string src, Settings s)
        {
            string folder = !string.IsNullOrEmpty(s.OutputDir) && Directory.Exists(s.OutputDir) ? s.OutputDir : Path.GetDirectoryName(Path.GetFullPath(src));
            string stem = Path.GetFileNameWithoutExtension(src);
            string ext = s.IsVp9 ? ".webm" : ".mp4";
            string size = "_" + Fmt.Num(s.TargetMb) + "MB";  // e.g. _20MB, _8.5MB
            string suffix = string.IsNullOrEmpty(s.Suffix) ? "_discord" : s.Suffix;
            string outPath = Path.Combine(folder, stem + suffix + size + ext);
            if (string.Equals(Path.GetFullPath(outPath), Path.GetFullPath(src), StringComparison.OrdinalIgnoreCase))
                outPath = Path.Combine(folder, stem + "_discord" + size + "_1" + ext);
            return outPath;
        }

        public static List<string> VideoArgs(Settings s, int kbps, int stage)
        {
            if (s.IsVp9)
            {
                int speed = Options.Vp9Speed(s.Preset);
                if (stage == 1) speed = Math.Max(speed, 4);  // first pass only gathers stats
                return new List<string> { "-c:v", "libvpx-vp9", "-b:v", kbps + "k", "-deadline", "good", "-cpu-used", speed.ToString(Fmt.Inv),
                    "-row-mt", "1", "-tile-columns", "2", "-auto-alt-ref", "1", "-lag-in-frames", "25", "-g", "240", "-pix_fmt", "yuv420p" };
            }
            return new List<string> { "-c:v", "libx264", "-preset", s.Preset, "-b:v", kbps + "k", "-pix_fmt", "yuv420p" };
        }

        public static List<string> AudioArgs(Settings s, int kbps)
        {
            if (kbps <= 0) return new List<string> { "-an" };
            return new List<string> { "-map", "0:a:0?", "-c:a", s.IsVp9 ? "libopus" : "aac", "-b:a", kbps + "k", "-ac", "2" };
        }

        public static List<string> ContainerArgs(Settings s)
        {
            return s.IsVp9 ? new List<string>() : new List<string> { "-movflags", "+faststart" };
        }

        // Two-pass encode (x264 or VP9); re-encodes at a lower bitrate if the result overshoots, and at the
        // next lower resolution if lowering the bitrate stops helping (VP9 can bottom out on busy footage).
        public static EncodeResult Encode(string ffmpeg, string src, MediaInfo info, double start, double end, Settings s,
                                          Action<double> onProgress, Action<string> onStatus, CancelFlag cancel)
        {
            Plan plan = Planner.Compute(info, s, start, end);
            string outPath = OutputPath(src, s);
            string tmp = Path.Combine(Path.GetTempPath(), "dvc_" + Guid.NewGuid().ToString("N").Substring(0, 10));
            Directory.CreateDirectory(tmp);
            string passlog = Path.Combine(tmp, "pass");
            string nul = AppInfo.IsWindows ? "NUL" : "/dev/null";
            string name = s.IsVp9 ? "VP9" : "H.264";
            double split = s.IsVp9 ? 0.25 : 0.4;  // share of time spent in pass 1
            int videoKbps = plan.VideoKbps;
            string vf = plan.Vf;
            int outW = plan.Width, outH = plan.Height;
            long lastSize = -1, size = 0;
            try
            {
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    var common = new List<string> { "-hide_banner", "-loglevel", "error", "-nostats", "-progress", "pipe:1", "-y",
                        "-ss", start.ToString("0.000", Fmt.Inv), "-t", plan.Duration.ToString("0.000", Fmt.Inv),
                        "-i", src, "-map", "0:v:0", "-vf", vf };
                    string tag = attempt > 0 ? " (retry " + attempt + ")" : "";
                    string where = " · " + outW + "×" + outH + " · " + videoKbps + " kbps";

                    onStatus(name + " pass 1/2" + tag + where);
                    var pass1 = new List<string>(common);
                    pass1.AddRange(VideoArgs(s, videoKbps, 1));
                    pass1.AddRange(new[] { "-passlogfile", passlog, "-pass", "1", "-an", "-f", "null", nul });
                    Runner(ffmpeg, pass1, plan.Duration, delegate(double p) { onProgress(p * split); }, cancel);

                    onStatus(name + " pass 2/2" + tag + where);
                    var pass2 = new List<string>(common);
                    pass2.AddRange(VideoArgs(s, videoKbps, 2));
                    pass2.AddRange(new[] { "-passlogfile", passlog, "-pass", "2" });
                    pass2.AddRange(AudioArgs(s, plan.AudioKbps));
                    pass2.AddRange(new[] { "-sn", "-dn" });
                    pass2.AddRange(ContainerArgs(s));
                    pass2.Add(outPath);
                    Runner(ffmpeg, pass2, plan.Duration, delegate(double p) { onProgress(split + p * (1 - split)); }, cancel);

                    size = new FileInfo(outPath).Length;
                    if (size <= plan.LimitBytes)
                    {
                        plan.Width = outW;
                        plan.Height = outH;
                        plan.Vf = vf;
                        plan.VideoKbps = videoKbps;
                        return new EncodeResult { Output = outPath, Size = size, Plan = plan };
                    }
                    bool stuck = lastSize >= 0 && size > lastSize * 0.93;
                    lastSize = size;
                    if (stuck || attempt >= 1)
                    {
                        int shortSide = Math.Min(outW, outH);
                        int lower = 0;
                        foreach (int hh in Options.AutoHeights) if (hh < shortSide) { lower = hh; break; }
                        if (lower > 0)
                        {
                            int newLong = (int)(Math.Round(Math.Max(outW, outH) * (double)lower / shortSide / 2) * 2);
                            bool landscape = outW >= outH;
                            outW = landscape ? newLong : lower;
                            outH = landscape ? lower : newLong;
                            string extra = "";
                            foreach (string f in vf.Split(',')) if (f.StartsWith("fps=")) extra = "," + f;
                            vf = (landscape ? "scale=-2:" + lower : "scale=" + lower + ":-2") + extra;
                        }
                    }
                    videoKbps = Math.Max(30, (int)(videoKbps * plan.LimitBytes * 0.95 / size));
                }
                throw new Exception("Output is still " + Fmt.Size(size) + " after retries. Try trimming or a lower resolution.");
            }
            catch (CancelledException)
            {
                try { File.Delete(outPath); } catch { }
                throw;
            }
            finally
            {
                try { Directory.Delete(tmp, true); } catch { }
            }
        }

        public static void RunFfmpeg(string ffmpeg, List<string> args, double duration, Action<double> onProgress, CancelFlag cancel)
        {
            if (cancel.IsCancelled) throw new CancelledException();
            var errLines = new List<string>();
            using (Process p = new Process())
            {
                p.StartInfo = Proc.Info(ffmpeg, args);
                p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (errLines) { errLines.Add(e.Data); if (errLines.Count > 40) errLines.RemoveAt(0); }
                };
                p.Start();
                cancel.Attach(p);
                p.BeginErrorReadLine();
                try
                {
                    string line;
                    while ((line = p.StandardOutput.ReadLine()) != null)
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq);
                        long us;
                        if ((key == "out_time_us" || key == "out_time_ms") && long.TryParse(line.Substring(eq + 1), NumberStyles.Integer, Fmt.Inv, out us))
                            onProgress(Math.Min(1.0, Math.Max(0.0, us / 1000000.0 / duration)));
                    }
                    p.WaitForExit();
                }
                finally { cancel.Detach(); }
                if (cancel.IsCancelled) throw new CancelledException();
                if (p.ExitCode != 0)
                {
                    string err;
                    lock (errLines) err = string.Join("\n", errLines.ToArray());
                    throw new Exception("ffmpeg failed:\n" + err.Trim());
                }
            }
        }

        public static void SampleEncode(string ffmpeg, string src, Plan plan, Settings s, double t0, double length, string outPath)
        {
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-ss", t0.ToString("0.000", Fmt.Inv),
                "-t", length.ToString("0.000", Fmt.Inv), "-i", src, "-map", "0:v:0", "-vf", plan.Vf };
            args.AddRange(VideoArgs(s, plan.VideoKbps, 0));
            if (!s.IsVp9) args.AddRange(new[] { "-maxrate", (int)(plan.VideoKbps * 1.3) + "k", "-bufsize", plan.VideoKbps + "k" });
            args.AddRange(AudioArgs(s, plan.AudioKbps));
            args.AddRange(ContainerArgs(s));
            args.Add(outPath);
            Proc.Capture(ffmpeg, args);
        }

        public static byte[] Frame(string ffmpeg, string path, double t, int w, int h)
        {
            string vf = "scale=" + w + ":" + h + ":force_original_aspect_ratio=decrease:flags=bilinear";
            byte[] png = Proc.Capture(ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-ss", t.ToString("0.000", Fmt.Inv), "-i", path,
                "-frames:v", "1", "-an", "-vf", vf, "-f", "image2pipe", "-vcodec", "png", "pipe:1" });
            if (png.Length == 0 && t > 0.2)  // past the last decodable frame: take the last one
                png = Proc.Capture(ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-sseof", "-0.5", "-i", path, "-update", "1",
                    "-an", "-vf", vf, "-f", "image2pipe", "-vcodec", "png", "pipe:1" });
            return png;
        }
    }

    // ------------------------------------------------------------------ single instance

    // Selecting several videos in Explorer starts one process per file. The first one listens on a
    // localhost port; later ones hand their files to it and exit.
    public class Instance
    {
        public const int DefaultPort = 47653;  // quick mode uses the next one
        public TcpListener Listener;           // we are the instance
        public bool HandedOff;                 // another window took our files
        public bool Standalone { get { return Listener == null && !HandedOff; } }

        public static int Port(bool quick)
        {
            int p;
            string env = Environment.GetEnvironmentVariable("DVC_INSTANCE_PORT");
            if (string.IsNullOrEmpty(env) || !int.TryParse(env, out p)) p = DefaultPort;
            return quick ? p + 1 : p;
        }

        public static Instance Claim(int port, IList<string> files)
        {
            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(files.ToArray()));
            for (int i = 0; i < 15; i++)
            {
                // Retried every round: right after a window closes, its last connection can hold the port briefly.
                var l = new TcpListener(IPAddress.Loopback, port);
                try
                {
                    // Exclusive: nobody else may share the port. (No ReuseAddress: mono turns it into SO_REUSEPORT,
                    // which would let several instances listen at once.)
                    if (AppInfo.IsWindows) l.ExclusiveAddressUse = true;
                    l.Start(16);
                    return new Instance { Listener = l };
                }
                catch (SocketException) { try { l.Stop(); } catch { } }
                try
                {
                    using (var c = new TcpClient())
                    {
                        c.Connect(IPAddress.Loopback, port);
                        c.ReceiveTimeout = 3000;
                        NetworkStream ns = c.GetStream();
                        ns.Write(payload, 0, payload.Length);
                        c.Client.Shutdown(SocketShutdown.Send);
                        var buf = new byte[2];
                        int n = 0, r;
                        while (n < 2 && (r = ns.Read(buf, n, 2 - n)) > 0) n += r;
                        if (n == 2 && buf[0] == 'o' && buf[1] == 'k') return new Instance { HandedOff = true };
                    }
                }
                catch (Exception) { }
                Thread.Sleep(200);
            }
            return new Instance();
        }

        volatile bool stopped;

        // Accept file lists from later launches. Call Stop() when the window closes, so launches from then on
        // start their own window instead of handing files to one that's going away.
        public void Serve(Action<string[]> deliver)
        {
            var t = new Thread(delegate()
            {
                while (!stopped)
                {
                    TcpClient c;
                    try
                    {
                        if (!Listener.Pending()) { Thread.Sleep(25); continue; }
                        c = Listener.AcceptTcpClient();
                    }
                    catch (Exception) { return; }
                    try
                    {
                        if (stopped) continue;  // no "ok": the sender opens its own window
                        c.ReceiveTimeout = 3000;
                        NetworkStream ns = c.GetStream();
                        var ms = new MemoryStream();
                        var buf = new byte[65536];
                        int r;
                        while ((r = ns.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, r);
                        var arr = Json.Parse(Encoding.UTF8.GetString(ms.ToArray())) as object[];
                        if (arr != null && !stopped)
                        {
                            var files = new List<string>();
                            foreach (object o in arr) if (o is string) files.Add((string)o);
                            deliver(files.ToArray());
                            ns.Write(new[] { (byte)'o', (byte)'k' }, 0, 2);
                            // Let the sender close first: the side that closes first holds the port in TIME_WAIT,
                            // and on Windows that would block our port for minutes after we exit.
                            try { ns.Read(buf, 0, 1); } catch { }
                        }
                    }
                    catch (Exception) { }
                    finally { c.Close(); }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public void Stop()
        {
            stopped = true;
            try { if (Listener != null) Listener.Stop(); } catch { }
        }
    }
}
