// Scan, move and undo checks. Usage: Tests.exe <path to ffmpeg> <empty work folder>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
public static class Tests {
  static string ff, dir;
  static int failed;
  static void Ok(bool pass, string what) { Console.WriteLine((pass ? "PASS  " : "FAIL  ") + what); if (!pass) failed++; }
  static void Make(string args) {
    using (Process p = Process.Start(new ProcessStartInfo(ff, "-v error -y -nostdin " + args) { UseShellExecute = false, WorkingDirectory = dir })) {
      p.WaitForExit(); if (p.ExitCode != 0) throw new Exception("ffmpeg could not make: " + args);
    }
  }
  static string State() {
    return string.Join("|", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).Select(x => x + new FileInfo(x).Length).ToArray());
  }
  static bool Together(List<DupSet> sets, params string[] names) {
    return sets.Any(s => s.Items.Select(i => Path.GetFileName(i.Path)).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(names.OrderBy(x => x, StringComparer.Ordinal)));
  }
  public static int Main(string[] a) {
    ff = Path.GetFullPath(a[0]); dir = Path.GetFullPath(a[1]);
    Directory.CreateDirectory(Path.Combine(dir, "sub"));
    // Two different videos with the same background and the same length
    for (int s = 1; s <= 2; s++)
      Make("-f lavfi -i testsrc=s=640x360:r=25:d=1 -f lavfi -i color=white:s=100x150:d=40:r=25 -filter_complex \"[0]trim=end_frame=1,loop=-1:1,setpts=N/25/TB[b];[b][1]overlay=shortest=1:x='250+200*sin(t*0." + s * 3 + "+" + s * 2 + ")':y='100+75*cos(t*0." + (s * 2 + 1) + "+" + s + ")'\" -t 40 -c:v mpeg4 -q:v 3 \"Talk " + s + ".mp4\"");
    Make("-i \"Talk 1.mp4\" -vf scale=320:180,fps=20 -c:v mpeg4 -q:v 9 \"sub/Completely Other Title.mkv\"");
    Make("-f lavfi -i testsrc2=s=640x360:r=25:d=20 -c:v mpeg4 -q:v 3 pattern.mp4");
    File.Copy(Path.Combine(dir, "pattern.mp4"), Path.Combine(dir, "pattern - Copy.mp4"));
    File.WriteAllText(Path.Combine(dir, "a.txt"), "hello"); File.WriteAllText(Path.Combine(dir, "sub/b.txt"), "hello");
    File.WriteAllText(Path.Combine(dir, "c.txt"), "hellx"); File.WriteAllText(Path.Combine(dir, "bad.mp4"), "junk");
    string before = State();
    Engine e = new Engine { Ffmpeg = ff };
    List<DupSet> r = e.Scan(dir, true, true);
    Ok(r.Count == 3, "finds exactly 3 sets (found " + r.Count + ")");
    Ok(Together(r, "a.txt", "b.txt"), "identical text files matched, different one left out");
    Ok(Together(r, "pattern.mp4", "pattern - Copy.mp4"), "identical videos matched");
    Ok(Together(r, "Talk 1.mp4", "Completely Other Title.mkv"), "same video matched under another title, size and format");
    Ok(!r.Any(s => s.Items.Any(i => i.Path.EndsWith("Talk 2.mp4"))), "different video with the same background kept apart");
    Ok(e.Skipped.Any(s => s.Contains("bad.mp4")), "unreadable video reported");
    List<string> errors = new List<string>();
    int moved = e.Organize(dir, r.Select(s => new KeyValuePair<string, List<Item>>(Path.GetFileName(s.Items[0].Path), s.Items)).ToList(), errors);
    Ok(moved == 6 && errors.Count == 0, "moves all 6 files");
    Ok(new Engine { Ffmpeg = ff }.Scan(dir, true, true).Count == 0, "nothing left to find afterwards");
    Ok(Engine.Undo(dir, errors) == 6 && State() == before, "undo restores everything");
    Console.WriteLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
    return failed;
  }
}
