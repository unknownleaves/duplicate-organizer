// Usage: Tests <ffmpeg> <empty work folder> [only-scan <folder>]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DuplicateOrganizer;

public static partial class Tests
{
    static string ff, dir;
    static int failed;
    static void Ok(bool pass, string what) { Console.WriteLine((pass ? "PASS  " : "FAIL  ") + what); if (!pass) failed++; }
    static void Make(string args)
    {
        using (Process p = Process.Start(new ProcessStartInfo(ff, "-v error -y -nostdin " + args) { UseShellExecute = false, WorkingDirectory = dir })) { p.WaitForExit(); if (p.ExitCode != 0) throw new Exception("ffmpeg could not make: " + args); }
    }
    static string State() => string.Join("|", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).Select(x => x + new FileInfo(x).Length));
    static DupSet With(ScanResult r, string name) => r.Sets.FirstOrDefault(s => s.Items.Any(i => i.Name == name));
    static string Names(DupSet s) => s == null ? "none" : string.Join(", ", s.Items.Select(i => i.Name).OrderBy(x => x, StringComparer.Ordinal));
    static void Is(DupSet s, string what, params string[] names) => Ok(Names(s) == string.Join(", ", names.OrderBy(x => x, StringComparer.Ordinal)), what + "  [" + Names(s) + "]");

    public static void Samples()
    {
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        // Two different videos with the same background and the same length
        for (int s = 1; s <= 2; s++)
            Make("-f lavfi -i testsrc=s=1920x1080:r=25:d=1 -f lavfi -i color=white:s=300x450:d=40:r=25 -filter_complex \"[0]trim=end_frame=1,loop=-1:1,setpts=N/25/TB[b];[b][1]overlay=shortest=1:x='750+600*sin(t*0." + s * 3 + "+" + s * 2 + ")':y='300+225*cos(t*0." + (s * 2 + 1) + "+" + s + ")'\" -t 40 -c:v mpeg4 -q:v 1 \"Talk " + s + ".mp4\"");
        // The same video at three sizes. The 4K copy is deliberately a smaller file than the 1080p one.
        Make("-i \"Talk 1.mp4\" -vf scale=3840:2160 -c:v libx264 -preset ultrafast -crf 44 -r 10 \"holiday final.mkv\"");
        Make("-i \"Talk 1.mp4\" -vf scale=854:480,fps=20 -c:v mpeg4 -q:v 9 \"sub/Completely Other Title.avi\"");
        Make("-i \"Talk 1.mp4\" -vf scale=640:270,pad=640:360:0:45 -c:v mpeg4 -q:v 5 \"with black bars.mp4\"");
        Make("-f lavfi -i testsrc2=s=640x360:r=25:d=40 -c:v mpeg4 -q:v 3 pattern.mp4");
        File.Copy(Path.Combine(dir, "pattern.mp4"), Path.Combine(dir, "pattern - Copy.mp4"));
        File.WriteAllText(Path.Combine(dir, "a.txt"), "hello"); File.WriteAllText(Path.Combine(dir, "sub/b.txt"), "hello");
        File.WriteAllText(Path.Combine(dir, "c.txt"), "hellx"); File.WriteAllText(Path.Combine(dir, "bad.mp4"), "junk");
        var big = new byte[3000000]; new Random(1).NextBytes(big); File.WriteAllBytes(Path.Combine(dir, "big1.bin"), big); big[1234567] ^= 1; File.WriteAllBytes(Path.Combine(dir, "big2.bin"), big);
    }

    public static int Main(string[] a)
    {
        ff = Path.GetFullPath(a[0]); dir = Path.GetFullPath(a[1]); Engine.Ffmpeg = ff;
        if (a.Length > 3 && a[2] == "only-scan")
        {
            var mem = new Memory(Path.Combine(dir, "memory.bin")); var sw = Stopwatch.StartNew(); var x = new Engine(new ScanOptions { Power = 2 }, mem).Scan(a[3]);
            Console.WriteLine(x.Files + " files, " + x.Sets.Count + " sets, " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s, FFmpeg started " + Engine.Started + " times"); return 0;
        }
        Samples(); string before = State(), store = dir + "-data"; Directory.CreateDirectory(store);
        var o = new ScanOptions(); var e = new Engine(o, new Memory(Path.Combine(store, "memory.bin"))); int live = 0; e.Matched = m => live++;
        var r = e.Scan(dir);
        Ok(r.Sets.Count == 3, "finds exactly 3 sets (found " + r.Sets.Count + ")");
        Is(With(r, "a.txt"), "identical text files matched", "a.txt", "b.txt");
        Is(With(r, "pattern.mp4"), "identical videos matched", "pattern.mp4", "pattern - Copy.mp4");
        var t = With(r, "Talk 1.mp4");
        Is(t, "480p, 1080p, 4K and black-bar copies matched under different titles", "Talk 1.mp4", "holiday final.mkv", "Completely Other Title.avi", "with black bars.mp4");
        Ok(t != null && t.Best.Name == "holiday final.mkv" && t.Best.Quality == "4K" && t.Best.Size < t.Items.First(i => i.Name == "Talk 1.mp4").Size, "the 4K copy is chosen as best, even though its file is smaller than the 1080p one (" + (t == null ? "" : t.Best.Name + " " + t.Best.Size + " against " + t.Items.First(i => i.Name == "Talk 1.mp4").Size) + ")");
        Ok(t != null && t.Items[1].Quality == "1080p", "1080p is next best");
        Ok(With(r, "Talk 2.mp4") == null, "different video with the same background kept apart");
        Ok(With(r, "big1.bin") == null, "files that differ by one byte kept apart");
        Ok(r.Skipped.Any(s => s.Key.EndsWith("bad.mp4")), "unreadable video reported");
        Ok(live >= 3, "matches reported while scanning");
        int used = Engine.Started; Engine.Started = 0;
        var r2 = new Engine(o, new Memory(Path.Combine(store, "memory.bin"))).Scan(dir);
        Ok(r2.Sets.Count == 3 && Engine.Started <= 1, "second scan gives the same answer from memory (FFmpeg started " + used + " times, then " + Engine.Started + ")");

        var h = new History(Path.Combine(store, "history")); var errors = new List<string>();
        var run = h.Begin(dir, Path.Combine(dir, "_Duplicates"), r.Files, r.Sets.Count);
        int moved = Mover.Organize(run, r.Sets.Select(s => new Job { Name = s.Best.Name, Items = s.Extras.ToList() }).ToList(), errors);
        Ok(moved == 5 && errors.Count == 0, "moves the 5 lower quality or extra copies (moved " + moved + ")");
        Ok(File.Exists(Path.Combine(dir, "holiday final.mkv")), "the 4K copy stays where it was");
        Ok(Directory.GetFiles(Path.Combine(dir, "_Duplicates", "holiday final")).Length == 3, "the others are together in its folder");
        Ok(new Engine(o, null).Scan(dir).Sets.Count == 0, "nothing left to find afterwards");
        var again = h.All().First();
        Ok(Mover.Undo(again, errors) == 5 && State() == before && h.All().First().Undone, "undo restores everything, even after a restart");
        WindowsOnly();
        Console.WriteLine(failed == 0 ? "ALL PASSED" : failed + " FAILED"); return failed;
    }
    static partial void WindowsOnly();
}
