#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using DuplicateOrganizer;

public static partial class Tests
{
    static void ForceDelete()
    {
        var h = new History(dir + "-data/history2"); var errors = new List<string>(); string box = Path.Combine(dir, "_Duplicates");
        var r = new Engine(new ScanOptions(), new Memory(Path.Combine(dir + "-data", "memory.bin"))).Scan(dir); var run = h.Begin(dir, box, r.Files, r.Sets.Count);
        Mover.Organize(run, r.Sets.Select(s => new Job { Name = s.Best.Name, Items = s.Extras.ToList(), Best = s.Best }).ToList(), errors); run = h.All().First();
        var all = Extra.In(new[] { run }); Ok(all.Count == 5 && all.All(e => e.Safety == Safety.BestIsSafe), "all 5 extras are listed, and each best copy is seen as safe");
        string best = Path.Combine(dir, "holiday final.mkv"); File.Move(best, best + ".away"); Ok(Extra.In(new[] { run }).Count(e => e.Safety == Safety.BestIsMissing) == 3, "extras are flagged when their best copy has gone missing"); File.Move(best + ".away", best);
        string outside = Path.Combine(dir, "c.txt"); Ok(!Force.Delete(run, outside, true).Deleted && File.Exists(outside) && !Force.Delete(run, Path.Combine(box, "..", "c.txt"), true).Deleted && !Force.Delete(run, best, true).Deleted && File.Exists(best), "files outside the duplicates folder can never be deleted");
        string stranger = Path.Combine(box, "mine.txt"); File.WriteAllText(stranger, "x"); Ok(!Force.Delete(run, stranger, true).Deleted && File.Exists(stranger), "a file you put in the folder yourself is refused"); File.Delete(stranger);
        string a = all.First(e => e.Path.EndsWith("Talk 1.mp4")).Path, b = all.First(e => e.Path.EndsWith(".avi")).Path, c = all.First(e => e.Path.EndsWith("b.txt") || e.Path.EndsWith("a.txt")).Path;
        File.SetAttributes(a, FileAttributes.ReadOnly | FileAttributes.Hidden); Ok(Force.Delete(run, a, false).Deleted && !File.Exists(a), "a read-only, hidden file is deleted");
        var acl = File.GetAccessControl(c); acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.Delete | FileSystemRights.WriteAttributes, AccessControlType.Deny)); File.SetAccessControl(c, acl); Ok(Force.Delete(run, c, false).Deleted && !File.Exists(c), "a file that refuses permission is deleted");
        string flag = Path.Combine(dir + "-data", "held"); var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"$f=[IO.File]::Open('" + b + "','Open','Read','Read'); Set-Content '" + flag + "' 1; Start-Sleep 120\"") { UseShellExecute = false }); for (int i = 0; i < 100 && !File.Exists(flag); i++) Thread.Sleep(200);
        var o = Force.Delete(run, b, false); Ok(!o.Deleted && File.Exists(b) && o.Holders.Any(x => x.Id == p.Id && x.CanClose) && !p.HasExited, "a file open in a program is left alone at first, and the program is named (" + string.Join(", ", o.Holders.Select(x => x.Name)) + ")");
        Ok(Force.Delete(run, b, true).Deleted && !File.Exists(b) && p.WaitForExit(2000), "with your yes, the program is closed and the file is deleted");
        run = h.All().First(); Ok(run.Deleted.Count == 3 && Extra.In(new[] { run }).Count == 2 && run.CanUndo, "deletions are remembered after a restart"); Ok(Mover.Undo(run, errors) == 2 && errors.Count == 0 && !Directory.Exists(box), "undo still puts back the files that were not deleted");
    }
}
#endif
