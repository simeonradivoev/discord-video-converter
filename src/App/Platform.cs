#pragma warning disable CS0618 // IDataObject: still what DragEventArgs.Data gives in Avalonia 11
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace DiscordVideoConverter
{
    // The few things that work differently on Windows, macOS and Linux.
    public static class Platform
    {
        // Put files on the clipboard so they can be pasted straight into Discord.
        public static bool CopyFiles(TopLevel top, List<string> paths)
        {
            try
            {
                if (AppInfo.IsWindows) return WinClipboard.SetFiles(paths);
                if (AppInfo.IsMac)
                {
                    // Finder-style file references; Discord pastes them as uploads.
                    string list = string.Join(", ", paths.Select(p => "POSIX file \"" + p.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""));
                    Run("osascript", "-e", "set the clipboard to {" + list + "}");
                    return true;
                }
                var clip = top?.Clipboard;
                if (clip == null) return false;
                var uris = paths.Select(p => new Uri(p).AbsoluteUri).ToList();
                var data = new DataObject();
                data.Set("text/uri-list", Encoding.UTF8.GetBytes(string.Join("\r\n", uris) + "\r\n"));
                data.Set("x-special/gnome-copied-files", Encoding.UTF8.GetBytes("copy\n" + string.Join("\n", uris)));
                data.Set(DataFormats.Text, string.Join("\n", paths));
                clip.SetDataObjectAsync(data);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("clipboard: " + e.Message);
                return false;
            }
        }

        // Show the file in the system's file manager.
        public static void Reveal(string path)
        {
            new Thread(delegate()
            {
                try
                {
                    if (AppInfo.IsWindows) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    else if (AppInfo.IsMac) Run("open", "-R", path);
                    else if (Run("dbus-send", "--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "--type=method_call",
                                 "/org/freedesktop/FileManager1", "org.freedesktop.FileManager1.ShowItems",
                                 "array:string:" + new Uri(path).AbsoluteUri, "string:") != 0)
                        Run("xdg-open", Path.GetDirectoryName(path));
                }
                catch (Exception e) { Log.Error("reveal: " + e.Message); }
            }) { IsBackground = true }.Start();
        }

        // Open a file with its default app (video player).
        public static void Open(string path)
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }

        static int Run(string file, params string[] args)
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string a in args) psi.ArgumentList.Add(a);
            using (var p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(10000)) return -1;
                return p.ExitCode;
            }
        }

        // Files dropped onto the window (Avalonia's storage items, or plain paths from older providers).
        public static List<string> DroppedPaths(IDataObject data)
        {
            var paths = new List<string>();
            var items = data.GetFiles();
            if (items != null)
                foreach (IStorageItem i in items)
                {
                    string p = i.TryGetLocalPath();
                    if (p != null) paths.Add(p);
                }
            if (paths.Count == 0 && data.Get(DataFormats.FileNames) is IEnumerable<string> names) paths.AddRange(names);
            return paths;
        }

        public static bool HasFiles(IDataObject data)
        {
            return data.Contains(DataFormats.Files) || data.Contains(DataFormats.FileNames);
        }
    }

    // CF_HDROP on the Windows clipboard: what Explorer's Copy puts there, and what Discord accepts on Ctrl+V.
    static class WinClipboard
    {
        [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr mem);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr mem);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr mem);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr mem);
        const uint CF_HDROP = 15, GHND = 0x42;

        public static bool SetFiles(List<string> paths)
        {
            // DROPFILES header (20 bytes: offset of the list, point, fNC, fWide=1), then NUL-separated UTF-16 paths, then an extra NUL.
            byte[] list = Encoding.Unicode.GetBytes(string.Join("\0", paths) + "\0\0");
            var bytes = new byte[20 + list.Length];
            BitConverter.GetBytes(20).CopyTo(bytes, 0);
            BitConverter.GetBytes(1).CopyTo(bytes, 16);
            list.CopyTo(bytes, 20);
            for (int i = 0; i < 10; i++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    try
                    {
                        EmptyClipboard();
                        bool ok = Put(CF_HDROP, bytes);
                        Put(RegisterClipboardFormat("Preferred DropEffect"), BitConverter.GetBytes(1));  // copy, not move
                        return ok;
                    }
                    finally { CloseClipboard(); }
                }
                Thread.Sleep(50);  // another app has the clipboard open
            }
            return false;
        }

        static bool Put(uint format, byte[] bytes)
        {
            IntPtr mem = GlobalAlloc(GHND, (UIntPtr)bytes.Length);
            if (mem == IntPtr.Zero) return false;
            IntPtr p = GlobalLock(mem);
            Marshal.Copy(bytes, 0, p, bytes.Length);
            GlobalUnlock(mem);
            if (SetClipboardData(format, mem) != IntPtr.Zero) return true;  // the clipboard owns it now
            GlobalFree(mem);
            return false;
        }
    }
}
