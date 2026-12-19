using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DuplicateOrganizer
{
    // One text file per run. Every move is written down before it happens, so it can always be reversed.
    public class Run
    {
        public string File, Folder, OutDir;
        public DateTime When;
        public int Files, Sets;
        public bool Undone;
        public List<KeyValuePair<string, string>> Moves = new List<KeyValuePair<string, string>>();   // to, from
        public class Kept { public string Path; public long Size; public bool StillThere { get { try { var f = new FileInfo(Path); return f.Exists && f.Length == Size; } catch { return false; } } } }
        public Dictionary<string, Kept> Best = new Dictionary<string, Kept>(StringComparer.OrdinalIgnoreCase);   // set folder, best copy
        public HashSet<string> Deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<KeyValuePair<string, string>> Left() => Moves.Where(m => !Deleted.Contains(m.Key) && System.IO.File.Exists(m.Key));
        public bool CanUndo => !Undone && Left().Any();
    }

    public class History
    {
        readonly string dir;
        public History(string d) { dir = d; Directory.CreateDirectory(d); }

        public List<Run> All()
        {
            var l = new List<Run>();
            foreach (string f in Directory.GetFiles(dir, "*.txt")) { try { l.Add(Read(f)); } catch { } }
            return l.OrderByDescending(r => r.When).ToList();
        }
        static Run Read(string f)
        {
            var r = new Run { File = f };
            foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
            {
                var p = line.Split('\t');
                if (p[0] == "#run") { r.When = new DateTime(long.Parse(p[1]), DateTimeKind.Utc).ToLocalTime(); r.Folder = p[2]; r.OutDir = p[3]; r.Files = int.Parse(p[4]); r.Sets = int.Parse(p[5]); }
                else if (p[0] == "#undone") r.Undone = true;
                else if (p[0] == "#deleted") r.Deleted.Add(p[1]);
                else if (p[0] == "#best") r.Best[p[1]] = new Run.Kept { Path = p[2], Size = long.Parse(p[3]) };
                else if (p.Length == 2) r.Moves.Add(new KeyValuePair<string, string>(p[0], p[1]));
            }
            return r;
        }
        public Run Begin(string folder, string outDir, int files, int sets)
        {
            DateTime now = DateTime.UtcNow; string f;
            for (int i = 0; File.Exists(f = Path.Combine(dir, now.ToString("yyyyMMdd-HHmmss") + (i == 0 ? "" : "-" + i) + ".txt")); i++) { }
            File.WriteAllText(f, "#run\t" + now.Ticks + "\t" + folder + "\t" + outDir + "\t" + files + "\t" + sets + "\r\n", Encoding.UTF8);
            return Read(f);
        }
        // Moves made by version 1 kept their list inside the duplicates folder.
        public void Import(string folder)
        {
            try
            {
                string old = Path.Combine(folder, "_Duplicates", "undo-log.txt");
                if (!File.Exists(old)) return;
                var moves = File.ReadAllLines(old, Encoding.UTF8).Where(l => l.Split('\t').Length == 2).ToArray();
                var r = Begin(folder, Path.Combine(folder, "_Duplicates"), 0, moves.Select(m => Path.GetDirectoryName(m.Split('\t')[0])).Distinct().Count());
                File.AppendAllLines(r.File, moves, Encoding.UTF8); File.Delete(old);
            }
            catch { }
        }
    }

    public class Job { public string Name; public List<Item> Items; public Item Best; }

    public static class Mover
    {
        public static string FreePath(string p)
        {
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
            string b = Path.Combine(Path.GetDirectoryName(p), Path.GetFileNameWithoutExtension(p)), e = Path.GetExtension(p);
            for (int i = 2; ; i++) { string q = b + " (" + i + ")" + e; if (!File.Exists(q) && !Directory.Exists(q)) return q; }
        }
        public static string FolderName(string file)
        {
            string n = Path.GetFileNameWithoutExtension(file).Trim(' ', '.');
            if (n.Length > 60) n = n.Substring(0, 60).Trim(' ', '.');
            return n.Length == 0 ? "Set" : n;
        }
        public static int Organize(Run run, List<Job> jobs, List<string> errors)
        {
            Directory.CreateDirectory(run.OutDir); int moved = 0;
            foreach (var job in jobs)
            {
                string name = FolderName(job.Name), to0 = Path.Combine(run.OutDir, name);
                for (int i = 2; Directory.Exists(to0) || File.Exists(to0); i++) to0 = Path.Combine(run.OutDir, name + " (" + i + ")");
                Directory.CreateDirectory(to0); string best = job.Best == null ? null : job.Best.Path;
                foreach (var it in job.Items)
                {
                    try
                    {
                        var f = new FileInfo(it.Path);
                        if (!f.Exists || f.Length != it.Size || f.LastWriteTimeUtc != it.Time) throw new IOException("changed since the scan, so it was left alone");
                        string to = FreePath(Path.Combine(to0, Path.GetFileName(it.Path)));
                        File.AppendAllText(run.File, to + "\t" + it.Path + "\r\n", Encoding.UTF8);
                        File.Move(it.Path, to);
                        run.Moves.Add(new KeyValuePair<string, string>(to, it.Path)); moved++; if (it == job.Best) best = to;
                    }
                    catch (Exception e) { errors.Add(Path.GetFileName(it.Path) + ": " + e.Message); }
                }
                if (best != null) { run.Best[to0] = new Run.Kept { Path = best, Size = job.Best.Size }; File.AppendAllText(run.File, "#best\t" + to0 + "\t" + best + "\t" + job.Best.Size + "\r\n", Encoding.UTF8); }
                Prune(to0);
            }
            Prune(run.OutDir); return moved;
        }
        public static void Prune(string d) { try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { } }
        public static int Undo(Run run, List<string> errors)
        {
            int n = 0, left = 0;
            foreach (var m in Enumerable.Reverse(run.Moves).ToList())
            {
                if (!File.Exists(m.Key)) continue;
                try { Directory.CreateDirectory(Path.GetDirectoryName(m.Value)); File.Move(m.Key, FreePath(m.Value)); n++; Prune(Path.GetDirectoryName(m.Key)); }
                catch (Exception e) { left++; errors.Add(Path.GetFileName(m.Key) + ": " + e.Message); }
            }
            Prune(run.OutDir);
            if (left == 0) { File.AppendAllText(run.File, "#undone\r\n", Encoding.UTF8); run.Undone = true; }
            return n;
        }
    }
}
