// Test suite for Discord Video Converter. Self-contained (no test framework needed):
//   run_tests.bat            on Windows (builds everything with the C# compiler built into Windows)
//   tests/run_tests.sh       on Linux with mono (how it's checked in CI-like environments)
// Every bug we've hit so far has a regression test here; search for "Regression".
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using DiscordVideoConverter;
using Encoder = DiscordVideoConverter.Encoder;
using Timer = System.Threading.Timer;

[AttributeUsage(AttributeTargets.Method)]
public class TestAttribute : Attribute { }

public class SkipException : Exception { public SkipException(string m) : base(m) { } }

public static class Assert
{
    public static void True(bool c, string msg = "expected true") { if (!c) throw new Exception(msg); }
    public static void False(bool c, string msg = "expected false") { if (c) throw new Exception(msg); }
    public static void Equal<T>(T expected, T actual, string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception((what.Length > 0 ? what + ": " : "") + "expected <" + expected + "> but got <" + actual + ">");
    }
    public static void Near(double expected, double actual, double tol, string what = "")
    {
        if (Math.Abs(expected - actual) > tol) throw new Exception(what + " expected ~" + expected + " got " + actual);
    }
    public static void Contains(string needle, string hay) { if (hay == null || !hay.Contains(needle)) throw new Exception("<" + needle + "> not in <" + hay + ">"); }
    public static T Throws<T>(Action a) where T : Exception
    {
        try { a(); }
        catch (T e) { return e; }
        catch (Exception e) { throw new Exception("expected " + typeof(T).Name + " but got " + e.GetType().Name + ": " + e.Message); }
        throw new Exception("expected " + typeof(T).Name + " but nothing was thrown");
    }
    public static void Skip(string why) { throw new SkipException(why); }
}

// ---------------------------------------------------------------------------- environment

public static class Env
{
    public static readonly string Root = FindRoot();
    public static readonly string Tmp = Path.Combine(Path.GetTempPath(), "dvc_tests_" + Process.GetCurrentProcess().Id);
    public static string Out { get { return Path.Combine(Tmp, "out"); } }
    public static readonly bool Win = AppInfo.IsWindows;
    public static string Ffmpeg, Ffprobe, AppExe, SetupExe;

    static string FindRoot()
    {
        string d = AppDomain.CurrentDomain.BaseDirectory;
        for (int i = 0; i < 5 && d != null; i++, d = Path.GetDirectoryName(d.TrimEnd(Path.DirectorySeparatorChar)))
            if (File.Exists(Path.Combine(d, "setup.cs"))) return d;
        return Directory.GetCurrentDirectory();
    }

    public static void Init()
    {
        foreach (string sub in new[] { "config", "logs", "out" }) Directory.CreateDirectory(Path.Combine(Tmp, sub));
        // Tests use their own settings/logs/port, so real settings and an open app aren't touched.
        Environment.SetEnvironmentVariable("DVC_CONFIG_DIR", Path.Combine(Tmp, "config"));
        Environment.SetEnvironmentVariable("DVC_LOG_DIR", Path.Combine(Tmp, "logs"));
        Environment.SetEnvironmentVariable("DVC_INSTANCE_PORT", (42000 + Process.GetCurrentProcess().Id % 15000).ToString());
        Ffmpeg = Tools.Find("ffmpeg", null);
        Ffprobe = Tools.Find("ffprobe", null);
        AppExe = Path.Combine(Path.Combine(Root, "build"), "Discord Video Converter.exe");
        SetupExe = Path.Combine(Path.Combine(Root, "build"), "Setup.exe");
    }

    public static void NeedFfmpeg() { if (Ffmpeg == null || Ffprobe == null) Assert.Skip("ffmpeg/ffprobe not found"); }

    public static Settings S(Action<Settings> change)
    {
        var s = new Settings { OutputDir = Out };
        if (change != null) change(s);
        return s.Resolve();
    }

    public static MediaInfo Fake(int w = 1920, int h = 1080, double fps = 30, double dur = 60, bool audio = true)
    {
        return new MediaInfo { Width = w, Height = h, Fps = fps, Duration = dur, HasAudio = audio, Size = 100000000 };
    }

    static readonly Dictionary<string, string> clips = new Dictionary<string, string>();

    // Generate (once) a small test video. noise=true makes it hard to compress, like real footage.
    public static string Clip(string name, string size = "640x360", int rate = 30, double seconds = 4, bool audio = true,
                              string bitrate = "6M", bool noise = true)
    {
        NeedFfmpeg();
        string key = string.Join("|", new object[] { name, size, rate, seconds, audio, bitrate, noise });
        string path;
        if (clips.TryGetValue(key, out path)) return path;
        path = Path.Combine(Tmp, name);
        var a = new List<string> { "-loglevel", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=" + size + ":rate=" + rate };
        if (audio) a.AddRange(new[] { "-f", "lavfi", "-i", "sine=frequency=440" });
        a.AddRange(new[] { "-t", seconds.ToString(Fmt.Inv) });
        if (noise) a.AddRange(new[] { "-vf", "noise=alls=25:allf=t" });
        a.AddRange(new[] { "-c:v", "libx264", "-preset", "ultrafast", "-b:v", bitrate, "-pix_fmt", "yuv420p" });
        if (audio) a.AddRange(new[] { "-c:a", "aac", "-b:a", "128k" });
        a.Add(path);
        Proc.Capture(Ffmpeg, a);
        clips[key] = path;
        return path;
    }

    public static Dictionary<string, object> Probe(string path)
    {
        return (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(
            Proc.CaptureText(Ffprobe, new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }));
    }

    public static List<string> Codecs(string path)
    {
        var l = ((object[])Probe(path)["streams"]).Select(o => (string)((Dictionary<string, object>)o)["codec_name"]).ToList();
        l.Sort(StringComparer.Ordinal);
        return l;
    }

    public static void ResetSettings()
    {
        if (File.Exists(SettingsStore.FilePath)) File.Delete(SettingsStore.FilePath);
    }

    // ---------------- running .NET programs and the C# compiler (csc on Windows, mono's mcs elsewhere)

    public static string Mono { get { return Win ? null : Tools.OnPath("mono"); } }
    public const string ApiDir = "/usr/lib/mono/4.5-api";

    public static string Csc()
    {
        if (!Win) return Tools.OnPath("mcs");
        string fw = Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", "Microsoft.NET");
        foreach (string arch in new[] { "Framework64", "Framework" })
        {
            string d = Path.Combine(fw, arch);
            if (!Directory.Exists(d)) continue;
            foreach (string v in Directory.GetDirectories(d, "v4*").OrderByDescending(x => x))
                if (File.Exists(Path.Combine(v, "csc.exe"))) return Path.Combine(v, "csc.exe");
        }
        return null;
    }

    public static void NeedCsc() { if (Csc() == null || (!Win && (Mono == null || !Directory.Exists(ApiDir)))) Assert.Skip("no C# compiler"); }

    public static readonly string[] AppRefs = { "System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll", "System.Web.Extensions.dll" };

    // Compile like build.bat: C# 5 against .NET Framework 4.x. Returns compiler output; throws if it fails.
    public static string Compile(IEnumerable<string> sources, string output, IEnumerable<string> refs, IEnumerable<string[]> resources,
                                 string target = "exe", bool api = true)
    {
        NeedCsc();
        var a = new List<string>();
        string p = Win ? "/" : "-";
        a.Add(p + "target:" + target);
        a.Add(p + "out:" + output);
        if (Win) a.Add("/nologo");
        else
        {
            a.Add("-langversion:5");
            if (api) a.AddRange(new[] { "-nostdlib", "-r:" + ApiDir + "/mscorlib.dll" });
        }
        foreach (string r in refs)
            a.Add(p + "r:" + (!Win && api && !Path.IsPathRooted(r) ? ApiDir + "/" + r : r));
        foreach (string[] res in resources ?? new string[0][]) a.Add(p + "resource:" + res[0] + "," + res[1]);
        a.AddRange(sources);
        var r2 = Run(Csc(), a, null, 180000, false);
        if (r2.Code != 0 || !File.Exists(output)) throw new Exception("compile failed:\n" + r2.Out + r2.Err);
        return r2.Out;
    }

    public class Result { public int Code; public string Out = "", Err = ""; }

    public static Result Run(string exe, IEnumerable<string> args, Dictionary<string, string> env, int timeoutMs, bool dotnet)
    {
        var list = new List<string>(args);
        string file = exe;
        if (dotnet && !Win) { list.Insert(0, exe); file = Mono; }
        var psi = Proc.Info(file, list);
        if (env != null) foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;
        var res = new Result();
        using (var pr = Process.Start(psi))
        {
            var err = pr.StandardError.ReadToEndAsync();
            res.Out = pr.StandardOutput.ReadToEnd();
            if (!pr.WaitForExit(timeoutMs)) { try { pr.Kill(); } catch { } throw new Exception("timed out: " + exe); }
            res.Err = err.Result;
            res.Code = pr.ExitCode;
        }
        return res;
    }

    public static string Version { get { return File.ReadAllText(Path.Combine(Root, "version.txt")).Trim(); } }

    // Same file build.bat generates from version.txt
    public static string WriteVersionFile(string dir)
    {
        string v = Version, path = Path.Combine(dir, "Version.cs");
        File.WriteAllText(path, "[assembly: System.Reflection.AssemblyVersion(\"" + v + ".0\")]\n" +
            "[assembly: System.Reflection.AssemblyFileVersion(\"" + v + ".0\")]\n" +
            "[assembly: System.Reflection.AssemblyInformationalVersion(\"" + v + "\")]\n" +
            "static class BuildInfo { public const string Version = \"" + v + "\"; }\n");
        return path;
    }

    // Build the app and Setup.exe from source into a folder (mirrors build.bat).
    public static void BuildAll(string dir, out string app, out string setup)
    {
        string version = WriteVersionFile(dir);
        app = Path.Combine(dir, "Discord Video Converter.exe");
        Compile(Directory.GetFiles(Path.Combine(Root, "src"), "*.cs").Concat(new[] { version }), app, AppRefs, null, "winexe");
        setup = Path.Combine(dir, "Setup.exe");
        Compile(new[] { Path.Combine(Root, "setup.cs"), version }, setup, AppRefs, new[] {
            new[] { app, "app.exe" }, new[] { Path.Combine(Root, "icon.ico"), "icon.ico" },
            new[] { Path.Combine(Root, "icon.png"), "icon.png" }, new[] { Path.Combine(Root, "README.md"), "README.md" } }, "winexe");
    }

    // Run the WinForms message loop until cond() is true (or timeout).
    public static bool Pump(Func<bool> cond, double seconds)
    {
        var end = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < end)
        {
            Application.DoEvents();
            if (cond != null && cond()) return true;
            Thread.Sleep(15);
        }
        return cond == null || cond();
    }
}

// ---------------------------------------------------------------------------- runner

public static class Runner
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--echo-args")  // helper for the argument-quoting test
        {
            File.WriteAllText(args[1], string.Join("\n", args.Skip(2).ToArray()), new UTF8Encoding(false));
            return 0;
        }
        Env.Init();
        string filter = args.Length > 0 ? args[0] : null;
        int pass = 0, fail = 0, skip = 0;
        var failures = new List<string>();
        foreach (Type t in typeof(Runner).Assembly.GetTypes().OrderBy(x => x.Name))
        {
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                                      .Where(x => x.GetCustomAttributes(typeof(TestAttribute), false).Length > 0).OrderBy(x => x.MetadataToken))
            {
                string name = t.Name + "." + m.Name;
                if (filter != null && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                Console.Write(name + " ... ");
                var sw = Stopwatch.StartNew();
                try
                {
                    object inst = m.IsStatic ? null : Activator.CreateInstance(t);
                    m.Invoke(inst, null);
                    Console.WriteLine("ok (" + sw.Elapsed.TotalSeconds.ToString("0.0", Fmt.Inv) + "s)");
                    pass++;
                }
                catch (TargetInvocationException e)
                {
                    Exception inner = e.InnerException;
                    if (inner is SkipException) { Console.WriteLine("skipped: " + inner.Message); skip++; }
                    else
                    {
                        Console.WriteLine("FAIL");
                        failures.Add(name + "\n    " + inner.Message.Replace("\n", "\n    ") + "\n" + inner.StackTrace);
                        fail++;
                    }
                }
                finally
                {
                    foreach (Form f in Application.OpenForms.Cast<Form>().ToList()) { try { f.Dispose(); } catch { } }
                    Encoder.Runner = Encoder.RunFfmpeg;
                    Env.ResetSettings();
                }
            }
        }
        foreach (string f in failures) Console.WriteLine("\n==== FAIL: " + f);
        Console.WriteLine("\n" + (pass + fail + skip) + " tests: " + pass + " passed, " + fail + " failed, " + skip + " skipped");
        try { Directory.Delete(Env.Tmp, true); } catch { }
        return fail == 0 ? 0 : 1;
    }
}

// ---------------------------------------------------------------------------- logic (fast, no ffmpeg)

public class FormattingTests
{
    [Test] public void TimeRoundTrip()
    {
        foreach (double t in new[] { 0, 1.5, 59.99, 61.25, 3599.5, 3723.5 }) Assert.Near(t, Fmt.ParseTime(Fmt.Time(t)), 0.01, "t");
        Assert.Near(90, Fmt.ParseTime("90"), 0.001);
        Assert.Near(90, Fmt.ParseTime("1:30"), 0.001);
        Assert.Near(3723.5, Fmt.ParseTime("1:02:03.5"), 0.001);
    }

    [Test] public void CommaDecimalsAccepted()
    {
        double v;
        Assert.True(Fmt.TryParseNumber("8,5", out v));
        Assert.Near(8.5, v, 0.0001);
        Assert.Near(1.25, Fmt.ParseTime("0:01,25"), 0.001);
    }

    [Test] public void NumbersUseDotsWhateverTheWindowsLanguage()
    {
        // Regression guard: on e.g. Bulgarian Windows "8.5" would format as "8,5" in names and ffmpeg args.
        var old = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("bg-BG");
            var s = Env.S(x => { x.SizePreset = "custom"; x.CustomMb = 8.5; });
            Assert.Contains("_8.5MB", Encoder.OutputPath("/v/a.mp4", s));
            Assert.Equal("0:01.50", Fmt.Time(1.5));
            Plan p = Planner.Compute(Env.Fake(fps: 59.94, dur: 300), Env.S(x => x.Fps = "24"), 0, 300);
            Assert.Contains("fps=24", p.Vf);
            Assert.Equal("12.35 MB", Fmt.Size(12345678L));
        }
        finally { Thread.CurrentThread.CurrentCulture = old; }
    }
}

public class SizePresetTests
{
    [Test] public void PresetsResolve()
    {
        Assert.Equal(10.0, Env.S(s => s.SizePreset = "10").TargetMb);
        Assert.Equal(20.0, Env.S(s => s.SizePreset = "20").TargetMb);
        Assert.Equal(8.5, Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 8.5; }).TargetMb);
        Assert.Equal(20.0, new Settings().Resolve().TargetMb, "default");
    }

    [Test] public void CustomValueKeptWhenSwitchingToPreset()
    {
        var s = Env.S(x => { x.SizePreset = "10"; x.CustomMb = 33; });
        Assert.Equal(10.0, s.TargetMb);
        Assert.Equal(33.0, s.CustomMb);
    }

    [Test] public void BadValuesFallBack()
    {
        var s = Env.S(x => { x.SizePreset = "weird"; x.CustomMb = 12; });
        Assert.Equal("custom", s.SizePreset);
        Assert.Equal(12.0, s.TargetMb);
        Assert.Equal(0.5, Env.S(x => { x.SizePreset = "custom"; x.CustomMb = 0; }).TargetMb, "minimum");
        Assert.Equal(25.0, Env.S(x => { x.SizePreset = "custom"; x.CustomMb = double.NaN; }).TargetMb);
        Assert.Equal("h264", Env.S(x => x.Codec = "av1").Codec);
    }
}

public class SettingsFileTests
{
    [Test] public void RoundTripIncludingLastFolder()
    {
        var s = Env.S(x => { x.SizePreset = "custom"; x.CustomMb = 7.5; x.Codec = "vp9"; x.LastDir = Env.Tmp; x.Suffix = "_x"; });
        SettingsStore.Save(s);
        var l = SettingsStore.Load();
        Assert.Equal("custom", l.SizePreset);
        Assert.Equal(7.5, l.TargetMb);
        Assert.Equal("vp9", l.Codec);
        Assert.Equal(Env.Tmp, l.LastDir);
        Assert.Equal("_x", l.Suffix);
    }

    [Test] public void CorruptFileDoesNotBreakStartup()
    {
        Directory.CreateDirectory(SettingsStore.Dir);
        File.WriteAllText(SettingsStore.FilePath, "{not json");
        Assert.Equal(20.0, SettingsStore.Load().TargetMb);
        File.WriteAllText(SettingsStore.FilePath, "{\"resolution\": \"9999p\", \"custom_mb\": \"abc\", \"mystery\": 1}");
        var s = SettingsStore.Load();
        Assert.Equal("Auto", s.Resolution);
        Assert.Equal(25.0, s.CustomMb);
    }

    [Test] public void ReadsSettingsSavedByThePythonVersion()
    {
        Directory.CreateDirectory(SettingsStore.Dir);
        File.WriteAllText(SettingsStore.FilePath, "{\n  \"size_preset\": \"custom\",\n  \"custom_mb\": 8.5,\n  \"target_mb\": 8.5,\n  \"safety_pct\": 3,\n" +
            "  \"resolution\": \"720p\",\n  \"fps\": \"30\",\n  \"audio\": \"64\",\n  \"preset\": \"slow\",\n  \"codec\": \"vp9\",\n  \"suffix\": \"_dc\",\n" +
            "  \"output_dir\": \"\",\n  \"copy_clipboard\": false,\n  \"open_folder\": true,\n  \"ffmpeg_dir\": \"\",\n  \"last_dir\": \"E:\\\\Videos\"\n}");
        var s = SettingsStore.Load();
        Assert.Equal(8.5, s.TargetMb);
        Assert.Equal("720p", s.Resolution);
        Assert.Equal("30", s.Fps);
        Assert.Equal("64", s.Audio);
        Assert.Equal("slow", s.Preset);
        Assert.Equal("vp9", s.Codec);
        Assert.Equal("_dc", s.Suffix);
        Assert.False(s.CopyClipboard);
        Assert.True(s.OpenFolder);
        Assert.Equal(@"E:\Videos", s.LastDir);
    }
}

public class PlanningTests
{
    [Test] public void FitsBudget()
    {
        foreach (double mb in new[] { 10.0, 20, 50 })
        {
            Plan p = Planner.Compute(Env.Fake(dur: 90), Env.S(s => { s.SizePreset = "custom"; s.CustomMb = mb; }), 0, 90);
            Assert.True((p.VideoKbps + p.AudioKbps) * 1000.0 * 90 / 8 < mb * 1000000, "budget " + mb);
        }
    }

    [Test] public void Long1080p60DropsResolutionAndFps()
    {
        Plan p = Planner.Compute(Env.Fake(fps: 60, dur: 180), Env.S(s => s.SizePreset = "10"), 0, 180);
        Assert.True(p.Height < 1080);
        Assert.Equal(30.0, p.Fps);
        Assert.Contains("fps=30", p.Vf);
    }

    [Test] public void ShortClipKeepsFullQuality()
    {
        Plan p = Planner.Compute(Env.Fake(fps: 60, dur: 10), Env.S(null), 0, 10);
        Assert.Equal(1920, p.Width);
        Assert.Equal(1080, p.Height);
        Assert.Equal(60.0, p.Fps);
    }

    [Test] public void NeverUpscales()
    {
        Plan p = Planner.Compute(Env.Fake(640, 360, dur: 5), Env.S(s => s.Resolution = "1080p"), 0, 5);
        Assert.Equal(640, p.Width);
        Assert.Equal(360, p.Height);
    }

    [Test] public void PortraitScalesTheShortSide()
    {
        Plan p = Planner.Compute(Env.Fake(1080, 1920, dur: 30), Env.S(s => s.Resolution = "720p"), 0, 30);
        Assert.Equal(720, p.Width);
        Assert.Equal(1280, p.Height);
        Assert.True(p.Vf.StartsWith("scale=720:-2"), p.Vf);
    }

    [Test] public void TrimmingRaisesBitrate()
    {
        var info = Env.Fake(dur: 120);
        Plan full = Planner.Compute(info, Env.S(null), 0, 120), half = Planner.Compute(info, Env.S(null), 30, 90);
        Assert.Near(60, half.Duration, 0.001);
        Assert.True(half.VideoKbps > full.VideoKbps * 1.8);
    }

    [Test] public void Vp9KeepsMoreResolutionThanH264()
    {
        bool differs = false;
        for (int dur = 20; dur < 400; dur += 5)
        {
            int h = Planner.Compute(Env.Fake(dur: dur), Env.S(s => s.Codec = "h264"), 0, dur).Height;
            int v = Planner.Compute(Env.Fake(dur: dur), Env.S(s => s.Codec = "vp9"), 0, dur).Height;
            Assert.True(v >= h, "dur " + dur);
            differs |= v > h;
        }
        Assert.True(differs);
    }

    [Test] public void VeryLongClipLowersAudioAndWarns()
    {
        Plan p = Planner.Compute(Env.Fake(dur: 1800), Env.S(s => s.SizePreset = "10"), 0, 1800);
        Assert.True(p.AudioKbps <= 48);
        Assert.True(p.Warnings.Count > 0);
    }

    [Test] public void NoAudioStreamMeansNoAudio()
    {
        Assert.Equal(0, Planner.Compute(Env.Fake(audio: false), Env.S(null), 0, 60).AudioKbps);
        Assert.Equal("-an", string.Join(" ", Encoder.AudioArgs(Env.S(null), 0).ToArray()));
    }
}

public class OutputNameTests
{
    static Settings S(Action<Settings> c) { var s = Env.S(c); s.OutputDir = ""; return s; }
    static string Name(string src, Action<Settings> c) { return Path.GetFileName(Encoder.OutputPath(src, S(c))); }

    [Test] public void NextToSourceWithSuffixAndSize()
    {
        string src = Path.Combine(Env.Tmp, "clip.mov");
        Assert.Equal(Path.Combine(Env.Tmp, "clip_discord_20MB.mp4"), Encoder.OutputPath(src, S(null)));
        Assert.Equal("clip_discord_10MB.mp4", Name(src, s => s.SizePreset = "10"));
        Assert.Equal("clip_discord_8.5MB.mp4", Name(src, s => { s.SizePreset = "custom"; s.CustomMb = 8.5; }));
    }

    [Test] public void Vp9WritesWebm() { Assert.Equal("a_discord_20MB.webm", Name("/v/a.mp4", s => s.Codec = "vp9")); }
    [Test] public void EmptySuffixFallsBack() { Assert.Equal("a_discord_20MB.mp4", Name("/v/a.mp4", s => s.Suffix = "")); }
    [Test] public void CustomSuffix() { Assert.Equal("a_small_20MB.mp4", Name("/v/a.mp4", s => s.Suffix = "_small")); }

    [Test] public void NeverOverwritesTheSource()
    {
        foreach (string src in new[] { "/v/a_discord_20MB.mp4", "/v/x.mp4", "/v/a_discord.mp4" })
            foreach (var s in new[] { S(null), S(x => x.Suffix = ""), S(x => x.Codec = "vp9") })
                Assert.False(string.Equals(Path.GetFullPath(Encoder.OutputPath(src, s)), Path.GetFullPath(src), StringComparison.OrdinalIgnoreCase), src);
    }

    [Test] public void OutputFolderUsedAndMissingFolderFallsBack()
    {
        string src = Path.Combine(Env.Tmp, "clip.mp4");
        Assert.Equal(Env.Out, Path.GetDirectoryName(Encoder.OutputPath(src, Env.S(null))));
        Assert.Equal(Env.Tmp, Path.GetDirectoryName(Encoder.OutputPath(src, Env.S(s => s.OutputDir = Path.Combine(Env.Tmp, "gone")))));
    }
}

public class ToolTests
{
    [Test] public void FindsFfmpegInChosenFolderOrItsBin()
    {
        string exe = Env.Win ? "ffmpeg.exe" : "ffmpeg";
        foreach (string sub in new[] { "", "bin" })
        {
            string d = Path.Combine(Env.Tmp, "fake_ffmpeg_" + (sub.Length > 0 ? sub : "root"));
            Directory.CreateDirectory(Path.Combine(d, sub));
            string p = Path.Combine(Path.Combine(d, sub), exe);
            File.WriteAllText(p, "");
            Assert.Equal(p, Tools.Find("ffmpeg", d));
        }
    }

    [Test] public void ArgumentQuotingMatchesWindowsRules()
    {
        // Expected values are what Windows' own rules give (same as Python's subprocess.list2cmdline).
        var cases = new Dictionary<string, string> {
            { @"E:\My Videos\clip one.mp4", "\"E:\\My Videos\\clip one.mp4\"" },
            { "C:\\path with trailing\\", "\"C:\\path with trailing\\\\\"" },
            { "say \"hi\".mp4", "\"say \\\"hi\\\".mp4\"" },
            { "plain.mp4", "plain.mp4" },
            { "", "\"\"" },
            { @"D:\a\b\\", @"D:\a\b\\" },
            { @"\\server\share\x y.mov", "\"\\\\server\\share\\x y.mov\"" } };
        foreach (var kv in cases) Assert.Equal(kv.Value, Proc.Quote(kv.Key), kv.Key);
    }

    [Test] public void ArgumentsReachTheChildProcessIntact()
    {
        // Files with spaces, quotes and non-Latin names must arrive exactly as given (ffmpeg, ffplay, quick mode).
        var args = new List<string> { @"E:\My Videos\clip one.mp4", "ünïcødé видео.mkv", "--quick", "plain.mp4", "say \"hi\".mp4" };
        if (Env.Win) args.AddRange(new[] { "C:\\trailing\\", @"\\server\share\x y.mov" });
        string dump = Path.Combine(Env.Tmp, "argv.txt");
        string self = Assembly.GetExecutingAssembly().Location;
        var all = new List<string> { "--echo-args", dump };
        all.AddRange(args);
        var r = Env.Run(self, all, null, 60000, true);
        Assert.Equal(0, r.Code, r.Err);
        Assert.Equal(string.Join("\n", args.ToArray()), File.ReadAllText(dump, Encoding.UTF8));
    }
}

// ---------------------------------------------------------------------------- real encodes

public class MediaInfoTests
{
    [Test] public void BasicInfo()
    {
        var info = new MediaInfo(Env.Ffprobe, Env.Clip("info.mp4", seconds: 2));
        Assert.Equal(640, info.Width);
        Assert.Equal(360, info.Height);
        Assert.Near(2, info.Duration, 0.1);
        Assert.True(info.HasAudio);
    }

    [Test] public void PhoneRotationSwapsDimensions()
    {
        string src = Env.Clip("plain.mp4", seconds: 1, audio: false, noise: false);
        string rotated = Path.Combine(Env.Tmp, "rotated.mp4");
        Proc.Capture(Env.Ffmpeg, new[] { "-loglevel", "error", "-y", "-display_rotation", "90", "-i", src, "-c", "copy", rotated });
        var info = new MediaInfo(Env.Ffprobe, rotated);
        Assert.Equal(360, info.Width);
        Assert.Equal(640, info.Height);
        Assert.False(info.HasAudio);
    }

    [Test] public void NonVideoIsAClearError()
    {
        Env.NeedFfmpeg();
        string bad = Path.Combine(Env.Tmp, "notes.txt");
        File.WriteAllText(bad, "hello");
        Assert.Throws<Exception>(() => new MediaInfo(Env.Ffprobe, bad));
    }
}

public class EncodingTests
{
    static EncodeResult Encode(string src, Settings s, double start, double end, CancelFlag cancel = null, List<double> progress = null)
    {
        var info = new MediaInfo(Env.Ffprobe, src);
        return Encoder.Encode(Env.Ffmpeg, src, info, start, end < 0 ? info.Duration : end, s,
                              p => { if (progress != null) lock (progress) progress.Add(p); }, m => { }, cancel ?? new CancelFlag());
    }

    [Test] public void H264FitsLimitAndRespectsTrim()
    {
        string src = Env.Clip("busy.mp4", seconds: 6);
        var progress = new List<double>();
        var r = Encode(src, Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 0.6; }), 1, 5, null, progress);
        Assert.True(r.Size <= 600000, "size " + r.Size);
        Assert.True(r.Output.EndsWith("busy_discord_0.6MB.mp4"), r.Output);
        var fmt = (Dictionary<string, object>)Env.Probe(r.Output)["format"];
        Assert.Near(4.0, double.Parse((string)fmt["duration"], Fmt.Inv), 0.3, "duration");
        Assert.Equal("aac,h264", string.Join(",", Env.Codecs(r.Output).ToArray()));
        Assert.True(progress.Max() >= 0.95, "progress reached the end");
    }

    [Test] public void Vp9FitsLimitAsWebmWithOpus()
    {
        string src = Env.Clip("busy.mp4", seconds: 6);
        var r = Encode(src, Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 0.6; s.Codec = "vp9"; s.Preset = "veryfast"; }), 0, 4);
        Assert.True(r.Size <= 600000, "size " + r.Size);
        Assert.True(r.Output.EndsWith(".webm"));
        Assert.Equal("opus,vp9", string.Join(",", Env.Codecs(r.Output).ToArray()));
    }

    [Test] public void NoAudioOption()
    {
        string src = Env.Clip("busy.mp4", seconds: 6);
        var r = Encode(src, Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 0.5; s.Audio = "None"; s.Suffix = "_mute"; }), 0, 3);
        Assert.Equal("h264", string.Join(",", Env.Codecs(r.Output).ToArray()));
    }

    [Test] public void CancelStopsAndRemovesPartialFile()
    {
        string src = Env.Clip("long.mp4", seconds: 12);
        var s = Env.S(x => { x.SizePreset = "custom"; x.CustomMb = 1; x.Suffix = "_cancel"; });
        var cancel = new CancelFlag();
        new Timer(_ => cancel.Cancel(), null, 500, Timeout.Infinite);
        Assert.Throws<CancelledException>(() => Encode(src, s, 0, -1, cancel));
        Assert.False(File.Exists(Encoder.OutputPath(src, s)));
    }
}

public class OvershootFallbackTests
{
    // Regression: on very busy footage VP9 hit its lowest quality and the file stayed too big at any
    // bitrate. Encode must then step down the resolution instead of failing.
    const long Limit = 2000000;

    static FfmpegRunner Fake(int tooBigAtOrAbove)
    {
        return delegate(string ff, List<string> args, double d, Action<double> prog, CancelFlag c)
        {
            int pi = args.IndexOf("-pass");
            if (pi >= 0 && args[pi + 1] == "2")
            {
                string vf = args[args.IndexOf("-vf") + 1];
                var m = System.Text.RegularExpressions.Regex.Match(vf, @"scale=-2:(\d+)|scale=(\d+):-2");
                int shortSide = m.Success ? int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : 720;
                long size = shortSide >= tooBigAtOrAbove ? (long)(Limit * 1.15) : (long)(Limit * 0.9);
                File.WriteAllBytes(args[args.Count - 1], new byte[size]);
            }
            prog(1.0);
        };
    }

    [Test] public void StepsDownResolutionWhenBitrateAloneDoesNotHelp()
    {
        Encoder.Runner = Fake(720);
        var statuses = new List<string>();
        var r = Encoder.Encode("ffmpeg", Path.Combine(Env.Tmp, "x.mp4"), Env.Fake(1280, 720, dur: 12), 0, 12,
                               Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 2; s.Codec = "vp9"; s.Resolution = "720p"; s.Suffix = "_fb"; }),
                               p => { }, statuses.Add, new CancelFlag());
        Assert.True(r.Size <= Limit);
        Assert.True(r.Plan.Height < 720, "height " + r.Plan.Height);
        Assert.True(statuses.Any(m => m.Contains("960×540")), string.Join(" | ", statuses.ToArray()));
    }

    [Test] public void ClearErrorWhenNothingFits()
    {
        Encoder.Runner = Fake(0);
        var e = Assert.Throws<Exception>(() => Encoder.Encode("ffmpeg", Path.Combine(Env.Tmp, "y.mp4"), Env.Fake(1280, 720, dur: 12), 0, 12,
            Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 2; s.Suffix = "_nofit"; }), p => { }, m => { }, new CancelFlag()));
        Assert.Contains("still", e.Message);
    }
}

// ---------------------------------------------------------------------------- single instance

public class InstanceTests
{
    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    [Test] public void SecondLaunchHandsFilesToTheFirst()
    {
        int port = FreePort();
        var got = new List<string[]>();
        var first = Instance.Claim(port, new string[0]);
        Assert.True(first.Listener != null);
        first.Serve(f => { lock (got) got.Add(f); });
        Assert.True(Instance.Claim(port, new[] { "a.mp4", "b mp4 with spaces.mov" }).HandedOff);
        Env.Pump(() => { lock (got) return got.Count > 0; }, 3);
        Assert.Equal("a.mp4|b mp4 with spaces.mov", string.Join("|", got[0]));
        first.Stop();
        // Regression: after the window closed, the old listener could still swallow files (Linux) or the port
        // stayed blocked (TIME_WAIT on Windows) - a new launch must become the instance instead.
        var again = Instance.Claim(port, new[] { "c.mp4" });
        Assert.True(again.Listener != null, "new launch should become the instance");
        Assert.Equal(1, got.Count);
        again.Stop();
    }

    [Test] public void ManySimultaneousLaunchesEndUpInOneInstance()
    {
        int port = FreePort();
        var got = new List<string>();
        var results = new List<Instance>();
        var threads = Enumerable.Range(0, 6).Select(n => new Thread(() =>
        {
            var r = Instance.Claim(port, new[] { "file" + n + ".mp4" });
            lock (results) results.Add(r);
            if (r.Listener != null) r.Serve(f => { lock (got) got.AddRange(f); });
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join(15000));
        Assert.Equal(1, results.Count(r => r.Listener != null), "instances");
        Assert.Equal(0, results.Count(r => r.Standalone), "standalone");
        Env.Pump(() => { lock (got) return got.Count >= 5; }, 3);
        Assert.Equal(5, got.Count, "handed-over files");
        results.First(r => r.Listener != null).Stop();
    }

    [Test] public void RepeatedOpenCloseNeverFallsBackToStandalone()
    {
        int port = FreePort();
        for (int i = 0; i < 10; i++)
        {
            var a = Instance.Claim(port, new string[0]);
            Assert.True(a.Listener != null, "round " + i);
            a.Serve(f => { });
            Assert.True(Instance.Claim(port, new[] { "x" }).HandedOff, "handoff " + i);
            a.Stop();
        }
    }
}

// ---------------------------------------------------------------------------- UI

public class UiTests
{
    static MainForm Open(params string[] files)
    {
        var f = new MainForm(files);
        f.Show();
        Env.Pump(null, 0.3);
        return f;
    }

    static MainForm OpenLoaded(string clip)
    {
        var f = Open(clip);
        Assert.True(Env.Pump(() => f.Cur != null && f.Cur.Info != null, 20), "video didn't load");
        return f;
    }

    static int Bottom(Control c) { return c.RectangleToScreen(c.ClientRectangle).Bottom; }
    static int FormBottom(Form f) { return f.RectangleToScreen(f.ClientRectangle).Bottom; }

    [Test] public void ConvertButtonsVisibleWithTallestSettings()
    {
        // Regression: adding the codec row pushed Convert/progress off the bottom of the window.
        var f = OpenLoaded(Env.Clip("ui.mp4", seconds: 3));
        f.CodecBox.SelectedItem = Options.CodecLabel("vp9");
        f.SizeCustom.Checked = true;
        Env.Pump(null, 0.3);
        foreach (Control c in new Control[] { f.ConvertBtn, f.AllBtn, f.Progress })
        {
            Assert.True(c.Visible, c.Name + " visible");
            Assert.True(Bottom(c) <= FormBottom(f) + 1, c.Text + " inside window");
        }
        f.ClientSize = f.MinimumSize;
        Env.Pump(null, 0.3);
        Assert.True(Bottom(f.ConvertBtn) <= FormBottom(f) + 1, "convert inside window at minimum size");
        Assert.True(f.SettingsPanel.AutoScroll, "settings scroll instead of being cut off");
    }

    [Test] public void SizePresetsAndCustomBox()
    {
        var f = OpenLoaded(Env.Clip("ui.mp4", seconds: 3));
        f.Size10.Checked = true;
        Env.Pump(null, 0.1);
        Assert.False(f.CustomBox.Enabled);
        Assert.Equal(10.0, f.S.TargetMb);
        f.SizeCustom.Checked = true;
        f.CustomBox.Text = "7,5";  // comma works too
        Env.Pump(null, 0.1);
        Assert.True(f.CustomBox.Enabled);
        Assert.Equal(7.5, f.S.TargetMb);
        Assert.Contains("7.50 MB", f.EstimateText);
    }

    [Test] public void SavesAsLineFollowsSizeCodecAndSuffix()
    {
        var f = OpenLoaded(Env.Clip("ui.mp4", seconds: 3));
        f.CodecBox.SelectedItem = Options.CodecLabel("vp9");
        f.Size10.Checked = true;
        f.SuffixBox.Text = "_dc";
        Env.Pump(null, 0.1);
        Assert.Contains("Saves as ui_dc_10MB.webm", f.EstimateText);
        Assert.Contains("Sharper", f.CodecHint.Text);
    }

    [Test] public void TrimBoxesUpdateClipLength()
    {
        var f = OpenLoaded(Env.Clip("ui.mp4", seconds: 3));
        f.StartBox.Text = "0:00.50";
        f.EndBox.Text = "0:02.50";
        f.TrimFromBoxes();
        Assert.Contains("Clip length 0:02.00", f.EstimateText);
        Assert.Near(2.0, f.Cur.End - f.Cur.Start, 0.01);
    }

    [Test] public void SettingsSavedOnClose()
    {
        var f = Open();
        f.SizeCustom.Checked = true;
        f.CustomBox.Text = "12";
        f.Close();
        Assert.Equal(12.0, SettingsStore.Load().TargetMb);
    }

    [Test] public void AddDialogRemembersLastFolderAcrossRestarts()
    {
        string folder = Path.Combine(Env.Tmp, "videos_here");
        Directory.CreateDirectory(folder);
        string video = Path.Combine(folder, "a.mp4");
        if (!File.Exists(video)) File.Copy(Env.Clip("ui.mp4", seconds: 3), video);
        var seen = new List<string>();
        var f = Open();
        f.OpenDialog = start => { seen.Add(start); return new[] { video }; };
        f.Browse();
        f.Browse();
        Assert.Equal(folder, seen.Last());
        f.Close();
        var g = Open();
        g.OpenDialog = start => { seen.Add(start); return null; };
        g.Browse();
        Assert.Equal(folder, seen.Last());
    }

    [Test] public void DuplicatesIgnored()
    {
        string v = Env.Clip("ui.mp4", seconds: 3);
        var f = Open();
        f.AddFiles(new[] { v, v });
        f.AddFiles(new[] { v });
        Assert.Equal(1, f.Jobs.Count);
    }

    [Test] public void DroppingFilesAndFoldersAddsVideos()
    {
        // Regression: dropping a file crashed the old app. Drops now use WinForms' own drag & drop.
        string folder = Path.Combine(Env.Tmp, "drop_folder");
        Directory.CreateDirectory(folder);
        foreach (string n in new[] { "one.mp4", "two.mov" })
            if (!File.Exists(Path.Combine(folder, n))) File.Copy(Env.Clip("ui.mp4", seconds: 3), Path.Combine(folder, n));
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "");
        var f = Open();
        Assert.True(f.AllowDrop && f.Preview.AllowDrop && f.FilesList.AllowDrop, "drop accepted everywhere");
        var data = new DataObject(DataFormats.FileDrop, new[] { folder });
        f.OnDragDrop(f.Preview, new DragEventArgs(data, 0, 10, 10, DragDropEffects.Copy, DragDropEffects.Copy));
        Assert.True(Env.Pump(() => f.Jobs.Count == 2, 3));
        Assert.Equal("one.mp4,two.mov", string.Join(",", f.Jobs.Select(j => j.Name).ToArray()));
        Assert.True(f.Visible && !f.IsDisposed, "window still alive");
    }

    [Test] public void SourceFrameIsShown()
    {
        var f = OpenLoaded(Env.Clip("ui.mp4", seconds: 3));
        Assert.True(Env.Pump(() => f.Preview.Image != null, 15), "no preview frame");
    }

    [Test] public void OutputPreviewSampleForBothCodecs()
    {
        var f = OpenLoaded(Env.Clip("busy.mp4", seconds: 6));
        foreach (string codec in new[] { "h264", "vp9" })
        {
            f.CodecBox.SelectedItem = Options.CodecLabel(codec);
            f.PresetBox.SelectedItem = "veryfast";
            Env.Pump(null, 0.1);
            f.MakeSample();
            Assert.True(Env.Pump(() => f.View == "output", 90), codec + " sample");
            Assert.True(f.SamplePath.EndsWith(codec == "vp9" ? ".webm" : ".mp4"));
            Assert.True(new FileInfo(f.SamplePath).Length > 0);
            Assert.True(Env.Pump(() => f.Preview.Image != null, 15), "sample frame");
            f.SetView("source", true);
        }
    }

    [Test] public void ConvertInApp()
    {
        var f = OpenLoaded(Env.Clip("busy.mp4", seconds: 6));
        f.SizeCustom.Checked = true;
        f.CustomBox.Text = "0.6";
        f.PresetBox.SelectedItem = "veryfast";
        f.ClipCheck.Checked = false;
        Env.Pump(null, 0.1);
        f.ConvertBtn.PerformClick();
        Assert.True(f.Busy);
        Assert.True(Env.Pump(() => !f.Busy, 120), "conversion finished");
        Assert.Equal("done", f.Jobs[0].Status, f.StatusLabel.Text);
        Assert.True(f.Jobs[0].Result.Size <= 600000);
        Assert.Contains("Saved", f.StatusLabel.Text);
    }
}

public class QuickModeTests
{
    [Test] public void SmallFilePassesThroughAndMoreFilesQueueUp()
    {
        SettingsStore.Save(Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 0.5; s.Preset = "veryfast"; s.CopyClipboard = false; }));
        string tiny = Env.Clip("tiny.mp4", size: "160x120", seconds: 1, bitrate: "100k", noise: false);
        string big = Env.Clip("busy.mp4", seconds: 6);
        var q = new QuickForm(new[] { tiny });
        q.AutoCloseMs = 0;
        q.Show();
        q.Receive(new[] { big });  // arrives while the first is being handled (multi-select in Explorer)
        q.Receive(new[] { big });  // duplicates ignored
        Assert.True(Env.Pump(() => q.Finished, 120), q.StatusLabel.Text);
        Assert.Equal(2, q.Outputs.Count);
        Assert.Equal(tiny, q.Outputs[0]);  // already under the limit: handed over as-is
        Assert.True(new FileInfo(q.Outputs[1]).Length <= 500000);
        Assert.Equal(0, q.Errors.Count, string.Join(";", q.Errors.ToArray()));
    }

    [Test] public void ThreeQuickConvertsAtOnceShareOneWindow()
    {
        // Explorer starts one process per selected file; they must queue up in one window.
        Env.NeedFfmpeg();
        if (!File.Exists(Env.AppExe)) Assert.Skip("build the app first");
        int port = 46000 + Process.GetCurrentProcess().Id % 3000;
        SettingsStore.Save(Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 0.6; s.Preset = "veryfast"; s.CopyClipboard = false; }));
        var srcs = new List<string>();
        for (int n = 0; n < 3; n++)
        {
            string p = Path.Combine(Env.Tmp, "multi" + n + ".mp4");
            File.Copy(Env.Clip("busy.mp4", seconds: 6), p, true);
            srcs.Add(p);
        }
        var env = new Dictionary<string, string> { { "DVC_INSTANCE_PORT", port.ToString() } };
        var procs = srcs.Select(p => {
            var list = new List<string> { "--quick", p };
            string file = Env.AppExe;
            if (!Env.Win) { list.Insert(0, Env.AppExe); file = Env.Mono; }
            var psi = Proc.Info(file, list);
            foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;
            return Process.Start(psi);
        }).ToList();
        foreach (var p in procs) Assert.True(p.WaitForExit(240000), "process exited");
        foreach (string src in srcs)
        {
            string o = Encoder.OutputPath(src, Env.S(s => { s.SizePreset = "custom"; s.CustomMb = 0.6; }));
            Assert.True(File.Exists(o), o);
            Assert.True(new FileInfo(o).Length <= 600000);
        }
    }
}

// ---------------------------------------------------------------------------- build / Setup.exe

public class BuildTests
{
    static string dir;
    static string app, setup;

    static void Build()
    {
        if (dir != null) return;
        dir = Path.Combine(Env.Tmp, "build");
        Directory.CreateDirectory(dir);
        Env.BuildAll(dir, out app, out setup);  // C# 5 against .NET 4.x: fails here if it doesn't build
    }

    static string auditExe;

    static Env.Result Audit(params string[] args)
    {
        if (auditExe == null)
        {
            string tools = Path.Combine(Path.Combine(Env.Root, "tests"), "tools");
            auditExe = Path.Combine(dir, "audit.exe");
            if (Env.Win) Env.Compile(new[] { Path.Combine(tools, "api_audit_win.cs") }, auditExe, new[] { "System.dll" }, null);
            else
            {
                string cecil = Directory.GetDirectories("/usr/lib/mono/gac/Mono.Cecil", "0.11*").Select(d => Path.Combine(d, "Mono.Cecil.dll"))
                                        .FirstOrDefault(File.Exists);
                if (cecil == null) Assert.Skip("Mono.Cecil not found");
                File.Copy(cecil, Path.Combine(dir, "Mono.Cecil.dll"), true);
                Env.Compile(new[] { Path.Combine(tools, "api_audit_cecil.cs") }, auditExe, new[] { cecil }, null, "exe", false);
            }
        }
        var a = new List<string>(args);
        if (!Env.Win && a[0] != "--resources") a.Add(Env.ApiDir);
        return Env.Run(auditExe, a, null, 120000, true);
    }

    [Test] public void SourcesWithNonAsciiHaveUtf8Bom()
    {
        // Windows' csc reads files without a BOM in the local code page, which garbles ✓ … · × etc.
        var files = Directory.GetFiles(Path.Combine(Env.Root, "src"), "*.cs").ToList();
        files.Add(Path.Combine(Env.Root, "setup.cs"));
        foreach (string f in files)
        {
            byte[] b = File.ReadAllBytes(f);
            if (b.Any(x => x > 127)) Assert.True(b.Length > 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF, Path.GetFileName(f) + " needs a UTF-8 BOM");
        }
    }

    [Test] public void BinariesAreNotCommitted()
    {
        // Build output lives in build\ (ignored by git); releases are built by GitHub Actions.
        string ignore = File.ReadAllText(Path.Combine(Env.Root, ".gitignore"));
        Assert.Contains("build/", ignore);
        Assert.Contains("tests/bin/", ignore);
        Assert.False(File.Exists(Path.Combine(Env.Root, "Setup.exe")) || File.Exists(Path.Combine(Env.Root, "Discord Video Converter.exe")),
                     "exes belong in build\\, not the repo root");
        string bat = File.ReadAllText(Path.Combine(Env.Root, "build.bat"));
        Assert.Contains("build\\Setup.exe", bat);
    }

    [Test] public void BuildBatMatchesWhatSetupExpects()
    {
        string bat = File.ReadAllText(Path.Combine(Env.Root, "build.bat"));
        foreach (string r in new[] { "app.exe", "icon.ico", "icon.png", "README.md" }) Assert.Contains("," + r, bat);
        foreach (string r in Env.AppRefs) Assert.Contains("/r:" + r, bat);
        string setupCs = File.ReadAllText(Path.Combine(Env.Root, "setup.cs"));
        foreach (string r in new[] { "\"app.exe\"", "\"icon.ico\"", "\"icon.png\"", "\"README.md\"" }) Assert.Contains(r, setupCs);
    }

    [Test] public void AppAndSetupUseOnlyApisThatExistOnWindows()
    {
        // Regression: Setup.exe crashed with "Method not found: System.String.Split(Char, ...)" because it was
        // built against a newer .NET library than Windows has.
        Build();
        foreach (string exe in new[] { app, setup, Env.AppExe, Env.SetupExe }.Where(File.Exists))
        {
            var r = Audit(exe);
            Assert.Equal(0, r.Code, exe + "\n" + r.Out + r.Err);
            Assert.Contains(" 0 missing", r.Out);
        }
    }

    [Test] public void AuditCatchesTheSplitBug()
    {
        if (Env.Win) Assert.Skip("Windows' compiler can't produce the bad binary in the first place");
        Build();
        string src = Path.Combine(dir, "bad.cs");
        File.WriteAllText(src, "static class B { static void Main() { var p = \"a;b\".Split(';'); var t = \"x\\\\\".TrimEnd('\\\\'); } }");
        string bad = Path.Combine(dir, "bad.exe");
        Env.Compile(new[] { src }, bad, new string[0], null, "exe", false);  // against mono's own (newer) library
        var r = Audit(bad);
        Assert.True(r.Code != 0, "audit should fail: " + r.Out);
        Assert.Contains("Split", r.Out);
    }

    [Test] public void SetupBundlesTheApp()
    {
        Build();
        foreach (string exe in new[] { setup, Env.SetupExe }.Where(File.Exists))
        {
            var names = Audit("--resources", exe).Out.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string n in new[] { "app.exe", "icon.ico", "icon.png", "README.md" }) Assert.True(names.Contains(n), exe + " lacks " + n);
        }
    }

    [Test] public void BuildOutputIsUpToDate()
    {
        // The exes in build\ should be built from the current sources (run_tests.bat rebuilds them first).
        if (!File.Exists(Env.SetupExe) || !File.Exists(Env.AppExe)) Assert.Skip("not built yet");
        DateTime newest = Directory.GetFiles(Path.Combine(Env.Root, "src"), "*.cs").Concat(new[] { Path.Combine(Env.Root, "setup.cs") })
                                   .Max(f => File.GetLastWriteTimeUtc(f));
        Assert.True(File.GetLastWriteTimeUtc(Env.AppExe) >= newest.AddSeconds(-2), "app exe older than sources - run build.bat");
        Assert.True(File.GetLastWriteTimeUtc(Env.SetupExe) >= newest.AddSeconds(-2), "Setup.exe older than sources - run build.bat");
    }

    [Test] public void BuiltExesCarryTheVersionFromVersionTxt()
    {
        Build();
        string want = Env.Version + ".0";
        foreach (string exe in new[] { app, setup, Env.AppExe, Env.SetupExe }.Where(File.Exists))
            Assert.Equal(want, AssemblyName.GetAssemblyName(exe).Version.ToString(), Path.GetFileName(exe));
    }

    [Test] public void InstallUpdateUninstall()
    {
        if (Env.Win) Assert.Skip("would change this PC's real registry; covered by the mono run");
        Build();
        string harness = Path.Combine(dir, "harness.exe");
        Env.Compile(new[] { Path.Combine(Path.Combine(Path.Combine(Env.Root, "tests"), "tools"), "install_harness.cs") }, harness,
                    new[] { "System.dll", "System.Windows.Forms.dll", setup }, null);
        string target = Path.Combine(dir, "Install Here");
        Directory.CreateDirectory(target);
        // leftovers from the Python version must be cleaned up
        File.WriteAllText(Path.Combine(target, "discord_video_converter.py"), "old");
        File.WriteAllText(Path.Combine(target, "launcher.cfg"), "old");
        var env = new Dictionary<string, string> { { "MONO_REGISTRY_PATH", Path.Combine(dir, "registry") } };
        Func<string, Dictionary<string, string>> step = s =>
        {
            var r = Env.Run(harness, new[] { setup, target, s }, env, 120000, true);
            Assert.Equal(0, r.Code, r.Out + r.Err);
            return r.Out.Split('\n').Where(l => l.Contains("=")).ToDictionary(l => l.Substring(0, l.IndexOf('=')), l => l.Substring(l.IndexOf('=') + 1).TrimEnd('\r'));
        };
        string exe = Path.Combine(target, "Discord Video Converter.exe");
        var v = step("install");
        var files = v["FILES"].Split('|');
        foreach (string f in new[] { "Discord Video Converter.exe", "icon.ico", "README.md", "Setup.exe" }) Assert.True(files.Contains(f), "missing " + f);
        Assert.False(files.Contains("discord_video_converter.py") || files.Contains("launcher.cfg"), "Python leftovers removed");
        Assert.Equal("\"" + exe + "\" --quick \"%1\"", v["QUICK"]);
        Assert.Equal("\"" + exe + "\" \"%1\"", v["OPEN"]);
        Assert.Equal("\"" + exe + "\" \"%1\"", v["PROGID"]);  // Open with runs our exe -> our icon, not Python's
        Assert.Equal("Discord Video Converter", v["APPNAME"]);
        Assert.True(v["OPENWITH"] != "<nokey>");
        Assert.Equal("Discord Video Converter", v["DISPLAYNAME"]);
        Assert.Contains("/uninstall", v["UNINSTALL"]);
        Assert.Equal(target, v["INSTALLED"]);
        Assert.True(File.ReadAllBytes(exe).SequenceEqual(File.ReadAllBytes(app)), "installed app is the bundled build");

        v = step("update-no-menu");  // unticking an option on update removes it
        Assert.Equal("<nokey>", v["QUICK"]);
        Assert.True(v["PROGID"] != "<nokey>");

        File.WriteAllText(Path.Combine(target, "my notes.txt"), "not ours");
        v = step("uninstall");
        Assert.Equal("my notes.txt", v["FILES"]);  // only our files removed, never the user's
        foreach (string k in new[] { "QUICK", "OPEN", "PROGID", "APPNAME", "UNINSTALL" }) Assert.Equal("<nokey>", v[k], k);
        Assert.Equal("<novalue>", v["OPENWITH"]);
        Assert.Equal("<none>", v["INSTALLED"]);
    }
}

// ---------------------------------------------------------------------------- versioning / releases

public class ReleaseTests
{
    static string Read(params string[] parts) { return File.ReadAllText(Path.Combine(Env.Root, Path.Combine(parts))); }

    [Test] public void VersionIsSemver()
    {
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(Env.Version, @"^\d+\.\d+\.\d+$"), "version.txt: " + Env.Version);
    }

    [Test] public void ReleasePleaseManifestMatchesVersionTxt()
    {
        var m = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(Read(".release-please-manifest.json"));
        Assert.Equal(Env.Version, (string)m["."]);
        var cfg = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(Read("release-please-config.json"));
        var pkg = (Dictionary<string, object>)((Dictionary<string, object>)cfg["packages"])["."];
        Assert.Equal("simple", (string)pkg["release-type"]);  // simple = version.txt + CHANGELOG.md
    }

    [Test] public void WorkflowBuildsTestsAndReleasesTheRightFiles()
    {
        string wf = Read(".github", "workflows", "release.yml");
        foreach (string s in new[] { "run_tests.bat", "build.bat", "googleapis/release-please-action@v4", "build/Setup.exe",
                                     "build/Discord Video Converter.exe", "release_created", "windows-latest" })
            Assert.Contains(s, wf);
        string ci = Read(".github", "workflows", "commits.yml");
        Assert.Contains("feat|fix", ci);
    }

    [Test] public void TestScriptDoesNotWaitForAKeyOnCi()
    {
        // A "pause" would hang the GitHub Actions job forever.
        foreach (string line in Read("run_tests.bat").Split('\n'))
            if (line.Contains("pause") && !line.TrimStart().StartsWith("rem ")) Assert.Contains("not defined CI", line);
    }
}
