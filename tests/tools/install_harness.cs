// Drives Setup.exe's install/uninstall logic without its window (mono only: the registry is
// mono's emulated one, pointed at a temp folder by MONO_REGISTRY_PATH, and shortcuts are off
// because WScript.Shell doesn't exist outside Windows).
//   install_harness.exe <Setup.exe> <install-dir> install|update-no-menu|uninstall
// Prints KEY=VALUE lines for the test to check.
using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

static class Harness
{
    static string Val(string key, string name)
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
        {
            if (k == null) return "<nokey>";
            object v = k.GetValue(name);
            return v == null ? "<novalue>" : v.ToString();
        }
    }

    static int Main(string[] args)
    {
        Assembly setup = Assembly.LoadFrom(args[0]);
        Type inst = setup.GetType("Installer");
        Type optT = setup.GetType("Options");
        string dir = args[1];
        if (args[2] == "uninstall")
        {
            inst.GetMethod("Uninstall").Invoke(null, new object[] { false });
        }
        else
        {
            object o = Activator.CreateInstance(optT);
            optT.GetField("Dir").SetValue(o, dir);
            optT.GetField("StartMenu").SetValue(o, false);
            optT.GetField("SendTo").SetValue(o, false);
            optT.GetField("Desktop").SetValue(o, false);
            if (args[2] == "update-no-menu") optT.GetField("ContextMenu").SetValue(o, false);
            Action<string> log = delegate(string m) { };
            inst.GetMethod("Install").Invoke(null, new object[] { o, log });
        }
        const string C = @"Software\Classes";
        Console.WriteLine("FILES=" + (Directory.Exists(dir) ? string.Join("|", Array.ConvertAll(Directory.GetFiles(dir), Path.GetFileName)) : "<nodir>"));
        Console.WriteLine("QUICK=" + Val(C + @"\SystemFileAssociations\.mp4\shell\DiscordVideoConverter\shell\2quick\command", ""));
        Console.WriteLine("OPEN=" + Val(C + @"\SystemFileAssociations\.mkv\shell\DiscordVideoConverter\shell\1open\command", ""));
        Console.WriteLine("OPENWITH=" + Val(C + @"\.webm\OpenWithProgids", "DiscordVideoConverter.Video"));
        Console.WriteLine("PROGID=" + Val(C + @"\DiscordVideoConverter.Video\shell\open\command", ""));
        Console.WriteLine("APPNAME=" + Val(C + @"\Applications\Discord Video Converter.exe", "FriendlyAppName"));
        const string U = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DiscordVideoConverter";
        Console.WriteLine("UNINSTALL=" + Val(U, "UninstallString"));
        Console.WriteLine("DISPLAYNAME=" + Val(U, "DisplayName"));
        Console.WriteLine("INSTALLED=" + (inst.GetMethod("InstalledDir").Invoke(null, null) ?? "<none>"));
        return 0;
    }
}
