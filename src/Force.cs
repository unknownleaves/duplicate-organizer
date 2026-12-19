using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace DuplicateOrganizer
{
    public enum Safety { BestIsSafe, Unknown, BestIsMissing, IsBest }

    // One file in a duplicates folder that this app put there, and whether it is safe to lose.
    public class Extra
    {
        public Run Run; public string Path, Set; public long Size; public Safety Safety; public string BestPath;

        public static List<Extra> In(IEnumerable<Run> runs)
        {
            var l = new List<Extra>();
            foreach (var r in runs.Where(x => !x.Undone))
                foreach (var m in r.Left())
                {
                    var e = new Extra { Run = r, Path = m.Key, Set = System.IO.Path.GetDirectoryName(m.Key), Size = new FileInfo(m.Key).Length }; Run.Kept b;
                    if (!r.Best.TryGetValue(e.Set, out b)) e.Safety = Safety.Unknown;
                    else { e.BestPath = b.Path; e.Safety = b.Path.Equals(m.Key, StringComparison.OrdinalIgnoreCase) ? Safety.IsBest : b.StillThere ? Safety.BestIsSafe : Safety.BestIsMissing; }
                    l.Add(e);
                }
            return l.OrderBy(e => e.Set, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public class Holder { public int Id; public string Name; public bool CanClose; }
    public class Outcome { public bool Deleted; public string Problem; public List<Holder> Holders = new List<Holder>(); }

    public static class Force
    {
        [StructLayout(LayoutKind.Sequential)] struct Unique { public int Id; public System.Runtime.InteropServices.ComTypes.FILETIME Start; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Info { public Unique P; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string App; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service; public int Type; public uint Status; public uint Session; [MarshalAs(UnmanagedType.Bool)] public bool Restart; }
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint h, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint h);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint h, uint files, string[] names, uint apps, IntPtr a, uint services, IntPtr s);
        [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint h, out uint needed, ref uint count, [In, Out] Info[] list, out uint reasons);

        // Asks Windows which programs have the file open.
        public static List<Holder> WhoHas(string path)
        {
            var l = new List<Holder>(); uint h; if (RmStartSession(out h, 0, new StringBuilder(64)) != 0) return l;
            try
            {
                if (RmRegisterResources(h, 1, new[] { path }, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return l;
                uint need, n = 0, why; int r = RmGetList(h, out need, ref n, null, out why);
                for (int t = 0; r == 234 && t < 5; t++)
                {
                    var a = new Info[need]; n = need; r = RmGetList(h, out need, ref n, a, out why);
                    if (r == 0) for (int i = 0; i < n; i++)
                        l.Add(new Holder { Id = a[i].P.Id, Name = string.IsNullOrEmpty(a[i].App) ? "another program" : a[i].App, CanClose = a[i].Type != 3 && a[i].Type != 4 && a[i].Type != 1000 && a[i].P.Id > 4 && a[i].P.Id != Process.GetCurrentProcess().Id });   // never Windows services, Explorer or critical parts
                }
            }
            finally { RmEndSession(h); }
            return l;
        }

        // Only ever touches a file that this app moved, and only while it is still inside that run's duplicates folder.
        public static bool Allowed(Run run, string path)
        {
            try
            {
                string full = Path.GetFullPath(path), box = Path.GetFullPath(run.OutDir).TrimEnd('\\') + "\\";
                if (!full.StartsWith(box, StringComparison.OrdinalIgnoreCase) || !run.Moves.Any(m => m.Key.Equals(path, StringComparison.OrdinalIgnoreCase))) return false;
                for (string d = Path.GetDirectoryName(full); d.Length >= box.Length - 1; d = Path.GetDirectoryName(d)) if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) return false;   // a link could lead somewhere else
                return true;
            }
            catch { return false; }
        }

        public static Outcome Delete(Run run, string path, bool closePrograms)
        {
            var o = new Outcome(); if (!Allowed(run, path)) { o.Problem = "it is not a file that this app moved"; return o; }
            bool asked = false, owned = false;
            for (int t = 0; t < 12; t++)
            {
                try
                {
                    if (!File.Exists(path)) { o.Deleted = true; break; }
                    if ((File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0) File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path); if (!File.Exists(path)) { o.Deleted = true; break; }
                }
                catch (UnauthorizedAccessException e) { o.Problem = e.Message; if (!owned) { owned = true; Own(path); continue; } }
                catch (IOException e)
                {
                    o.Problem = e.Message; int c = e.HResult & 0xFFFF;
                    if (c == 32 || c == 33)
                    {
                        o.Problem = "it is open in another program"; o.Holders = WhoHas(path);
                        if (closePrograms && !asked) { asked = true; foreach (var h in o.Holders.Where(x => x.CanClose)) Close(h.Id); continue; }
                        if (!closePrograms && t >= 4) break;
                    }
                }
                Thread.Sleep(200);
            }
            if (!o.Deleted) return o;
            o.Problem = null; o.Holders.Clear(); run.Deleted.Add(path); File.AppendAllText(run.File, "#deleted\t" + path + "\r\n", Encoding.UTF8);
            Mover.Prune(Path.GetDirectoryName(path)); Mover.Prune(run.OutDir); return o;
        }
        static void Own(string path)
        {
            var me = WindowsIdentity.GetCurrent().User;
            try { var s = new FileSecurity(); s.SetOwner(me); File.SetAccessControl(path, s); } catch { }
            try { var s = File.GetAccessControl(path); s.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow)); foreach (FileSystemAccessRule r in s.GetAccessRules(true, false, typeof(SecurityIdentifier))) if (r.AccessControlType == AccessControlType.Deny) s.RemoveAccessRuleSpecific(r); File.SetAccessControl(path, s); } catch { }
        }
        // Politely first, so the program can tidy up, then firmly.
        static void Close(int id)
        {
            try { using (var p = Process.GetProcessById(id)) { if (p.CloseMainWindow() && p.WaitForExit(3000)) return; if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } } } catch { }
        }
    }
}
