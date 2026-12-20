using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DuplicateOrganizer
{
    // Windows remembers icons by file name, and version 1 of this app had no icon. So the icon also lives in a file of its
    // own, and this app's shortcuts on the desktop, taskbar and Start menu point at that.
    public static class Shortcuts
    {
        [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, IntPtr a, IntPtr b);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHChangeNotify")] static extern void Notify(int what, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string a, IntPtr b);

        public static int Repair(string exe, byte[] icon)
        {
            string file = Path.Combine(Path.GetDirectoryName(exe), "DuplicateOrganizer-eye.ico"); int n = 0;
            if (!File.Exists(file) || new FileInfo(file).Length != icon.Length) File.WriteAllBytes(file, icon);
            string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach (string dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Path.Combine(data, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string lnk in Directory.GetFiles(dir, "*.lnk"))
                    try
                    {
                        dynamic s = shell.CreateShortcut(lnk); if (!string.Equals((string)s.TargetPath, exe, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!string.Equals((string)s.IconLocation, file + ",0", StringComparison.OrdinalIgnoreCase)) { s.IconLocation = file + ",0"; s.Save(); n++; }
                        Notify(0x2000, 0x5, lnk, IntPtr.Zero);
                    }
                    catch { }
            }
            Notify(0x2000, 0x5, exe, IntPtr.Zero); if (n > 0) SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);   // tells Windows to look at the icons again
            return n;
        }
    }
}
