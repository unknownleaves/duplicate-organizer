& {
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:LOCALAPPDATA 'DuplicateOrganizer'
$exe = Join-Path $dir 'DuplicateOrganizer.exe'
$ff  = Join-Path $dir 'ffmpeg.exe'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
if (Get-Process DuplicateOrganizer -ErrorAction SilentlyContinue) { Write-Host 'Duplicate Organizer is open. Close it, then paste this again.' -ForegroundColor Yellow; return }
$code = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
public class Item {
  public string Path, Note = "";
  public long Size;
  public DateTime Time;
  public int W, H;
  public double Dur;
  public bool Best;
  public SortedDictionary<double, byte[]> Frames;
}
public class DupSet { public List<Item> Items = new List<Item>(); public bool IsVideo; }
public class Engine {
  public const string OutName = "_Duplicates";
  const int N = 32;
  static readonly HashSet<string> VideoExt = new HashSet<string>(
    ".mp4 .mkv .avi .mov .wmv .m4v .webm .flv .mpg .mpeg .ts .m2ts .mts .3gp .vob .ogv .divx .asf .f4v".Split(' '),
    StringComparer.OrdinalIgnoreCase);
  public string Ffmpeg;
  public volatile bool Stop;
  public Action<string, int> Report = delegate { };
  public List<string> Skipped = new List<string>();
  public int FileCount;
  void Skip(string p, string why) { lock (Skipped) Skipped.Add(p + "  -  " + why); }
  void Check() { if (Stop) throw new OperationCanceledException(); }
  void Walk(string dir, bool sub, List<Item> found) {
    Check();
    try {
      foreach (FileInfo f in new DirectoryInfo(dir).GetFiles()) {
        int a = (int)f.Attributes;
        // 0x1000 offline, 0x400000 online-only cloud file: reading it would trigger a download
        if ((a & 0x401000) != 0) { Skip(f.FullName, "online-only cloud file"); continue; }
        if ((f.Attributes & FileAttributes.System) != 0 || f.Length == 0) continue;
        found.Add(new Item { Path = f.FullName, Size = f.Length, Time = f.LastWriteTimeUtc });
      }
      if (!sub) return;
      foreach (DirectoryInfo d in new DirectoryInfo(dir).GetDirectories()) {
        if (d.Name.Equals(OutName, StringComparison.OrdinalIgnoreCase)) continue;
        if ((d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
        Walk(d.FullName, sub, found);
      }
    }
    catch (OperationCanceledException) { throw; }
    catch (Exception e) { Skip(dir, e.Message); }
  }
  string Hash(Item it, bool whole) {
    try {
      using (SHA256 sha = SHA256.Create())
      using (FileStream fs = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20)) {
        byte[] buf = new byte[whole ? 1 << 20 : 1 << 16];
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0) {
          Check();
          sha.TransformBlock(buf, 0, n, null, 0);
          if (!whole) break;
        }
        sha.TransformFinalBlock(buf, 0, 0);
        return Convert.ToBase64String(sha.Hash);
      }
    }
    catch (OperationCanceledException) { throw; }
    catch (Exception e) { Skip(it.Path, e.Message); return null; }
  }
  List<List<Item>> Split(List<List<Item>> groups, bool whole, string label) {
    List<List<Item>> res = new List<List<Item>>();
    long total = groups.Sum(g => g.Sum(i => whole ? i.Size : 1L)), done = 0;
    foreach (List<Item> g in groups) {
      Dictionary<string, List<Item>> by = new Dictionary<string, List<Item>>();
      foreach (Item it in g) {
        Report(label + Path.GetFileName(it.Path), (int)(done * 100 / Math.Max(1, total)));
        string h = Hash(it, whole);
        done += whole ? it.Size : 1;
        if (h == null) continue;
        if (!by.ContainsKey(h)) by[h] = new List<Item>();
        by[h].Add(it);
      }
      res.AddRange(by.Values.Where(v => v.Count > 1));
    }
    return res;
  }
  byte[] Run(string args, bool wantErr) {
    ProcessStartInfo si = new ProcessStartInfo(Ffmpeg, args);
    si.UseShellExecute = false; si.CreateNoWindow = true;
    si.RedirectStandardOutput = !wantErr; si.RedirectStandardError = wantErr;
    using (Process p = Process.Start(si))
    using (System.Threading.Timer t = new System.Threading.Timer(delegate { try { p.Kill(); } catch { } }, null, 60000, Timeout.Infinite))
    using (MemoryStream ms = new MemoryStream()) {
      (wantErr ? p.StandardError : p.StandardOutput).BaseStream.CopyTo(ms);
      p.WaitForExit();
      return ms.ToArray();
    }
  }
  static string Sec(double t) { return t.ToString("0.#####", CultureInfo.InvariantCulture); }
  void Probe(Item it) {
    string s = Encoding.UTF8.GetString(Run("-hide_banner -nostdin -i \"" + it.Path + "\"", true));
    Match d = Regex.Match(s, @"Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)");
    if (d.Success) it.Dur = int.Parse(d.Groups[1].Value) * 3600 + int.Parse(d.Groups[2].Value) * 60
      + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
    Match v = Regex.Match(s, @"Stream #.*Video: .*?[ ,](\d{2,5})x(\d{2,5})[ ,\r\n]");
    if (v.Success) { it.W = int.Parse(v.Groups[1].Value); it.H = int.Parse(v.Groups[2].Value); }
    if (it.Dur <= 0 || it.W == 0) { it.Dur = 0; Skip(it.Path, "could not be read as a video"); }
  }
  // Samples sit on a power-of-two time grid, so videos of similar length always share timestamps.
  static List<double> Times(double dur) {
    double step = Math.Pow(2, Math.Floor(Math.Log(dur / 8, 2)));
    List<double> r = new List<double>();
    for (int i = 1; i * step < dur * 0.98; i++) r.Add(i * step);
    return r;
  }
  void Sample(Item it) {
    it.Frames = new SortedDictionary<double, byte[]>();
    foreach (double t in Times(it.Dur)) {
      Check();
      byte[] b = Run("-v quiet -nostdin -ss " + Sec(t) + " -i \"" + it.Path + "\" -map 0:v:0 -frames:v 1 -vf scale="
        + N + ":" + N + ":flags=area,format=gray -f rawvideo -", false);
      if (b.Length == N * N) it.Frames[t] = b;
    }
    if (it.Frames.Count < 4) Skip(it.Path, "too few frames could be read");
  }
  static double Corr(double[] a, double[] b, out double ea, out double eb) {
    double ma = a.Average(), mb = b.Average(), s = 0; ea = 0; eb = 0;
    for (int i = 0; i < a.Length; i++) { double x = a[i] - ma, y = b[i] - mb; s += x * y; ea += x * x; eb += y * y; }
    double r = s / Math.Sqrt(ea * eb + 1e-9);
    ea = Math.Sqrt(ea / a.Length); eb = Math.Sqrt(eb / b.Length);
    return r;
  }
  static bool NearLength(Item a, Item b) {
    return Math.Abs(a.Dur - b.Dur) <= Math.Min(30, Math.Max(2, 0.02 * Math.Max(a.Dur, b.Dur)));
  }
  // Compares the pictures, and also what changes between pictures. The second test stops
  // two different videos shot against the same background from being called the same.
  public static bool SameVideo(Item a, Item b, out int hit, out int total) {
    hit = 0; total = 0;
    if (!NearLength(a, b)) return false;
    List<double> ts = a.Frames.Keys.Where(b.Frames.ContainsKey).ToList();
    if (ts.Count < 4) return false;
    int n = N * N;
    double[] ma = new double[n], mb = new double[n];
    foreach (double t in ts) for (int i = 0; i < n; i++) { ma[i] += a.Frames[t][i] / (double)ts.Count; mb[i] += b.Frames[t][i] / (double)ts.Count; }
    int still = 0;
    foreach (double t in ts) {
      byte[] fa = a.Frames[t], fb = b.Frames[t];
      double ea, eb, ra, rb;
      double raw = Corr(fa.Select(x => (double)x).ToArray(), fb.Select(x => (double)x).ToArray(), out ea, out eb);
      if (ea < 4 && eb < 4) continue; // both blank: says nothing
      total++;
      double mov = Corr(fa.Select((x, i) => x - ma[i]).ToArray(), fb.Select((x, i) => x - mb[i]).ToArray(), out ra, out rb);
      if (ra < 1.5 && rb < 1.5) { if (raw > 0.99) { hit++; still++; } }
      else if (raw > 0.9 && mov > 0.8) hit++;
    }
    if (total < 4 || hit < total * 0.75) return false;
    // Mostly a still picture: only trust it when the lengths agree almost exactly
    return still * 2 < total || Math.Abs(a.Dur - b.Dur) < 0.3;
  }
  void Parallel_(List<Item> list, string label, Action<Item> work) {
    int done = 0;
    ParallelOptions po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount)) };
    Parallel.ForEach(list, po, delegate(Item it, ParallelLoopState st) {
      if (Stop) { st.Stop(); return; }
      try { work(it); }
      catch (OperationCanceledException) { st.Stop(); return; }
      catch (Exception e) { Skip(it.Path, e.Message); it.Dur = 0; }
      int d = Interlocked.Increment(ref done);
      Report(label + d + " of " + list.Count, d * 100 / list.Count);
    });
    Check();
  }
  static bool CopyName(string p) {
    return Regex.IsMatch(Path.GetFileNameWithoutExtension(p), @"(\(\d+\)|- Copy.*)$", RegexOptions.IgnoreCase);
  }
  public List<DupSet> Scan(string root, bool sub, bool videos) {
    List<Item> all = new List<Item>();
    Report("Listing files...", 0);
    Walk(root, sub, all);
    FileCount = all.Count;
    List<List<Item>> g = all.GroupBy(i => i.Size).Where(x => x.Count() > 1).Select(x => x.ToList()).ToList();
    g = Split(g, false, "Quick check: ");
    g = Split(g, true, "Comparing contents: ");
    List<DupSet> sets = new List<DupSet>();
    Dictionary<Item, DupSet> owner = new Dictionary<Item, DupSet>();
    foreach (List<Item> x in g) {
      DupSet s = new DupSet { Items = x };
      foreach (Item i in x) { i.Note = "Identical file"; owner[i] = s; }
      sets.Add(s);
    }
    if (videos) {
      // identical files only need one representative in the frame comparison
      List<Item> vids = all.Where(i => VideoExt.Contains(Path.GetExtension(i.Path)) && (!owner.ContainsKey(i) || owner[i].Items[0] == i)).ToList();
      Parallel_(vids, "Reading video lengths: ", Probe);
      vids = vids.Where(i => i.Dur > 0).OrderBy(i => i.Dur).ToList();
      List<Item> cand = vids.Where((v, i) => (i > 0 && NearLength(v, vids[i - 1])) || (i + 1 < vids.Count && NearLength(v, vids[i + 1]))).ToList();
      Parallel_(cand, "Looking at video frames: ", Sample);
      cand = cand.Where(i => i.Dur > 0 && i.Frames != null && i.Frames.Count >= 4).ToList();
      List<List<Item>> vg = new List<List<Item>>();
      foreach (Item v in cand) {
        Check();
        bool placed = false;
        foreach (List<Item> grp in vg) {
          int h = 0, t = 0;
          if (!grp.All(o => SameVideo(o, v, out h, out t))) continue;
          v.Note = "Same video (" + h + " of " + t + " frames match)";
          if (grp.Count == 1) grp[0].Note = v.Note;
          grp.Add(v); placed = true; break;
        }
        if (!placed) vg.Add(new List<Item> { v });
      }
      foreach (List<Item> grp in vg.Where(x => x.Count > 1)) {
        DupSet m = new DupSet { IsVideo = true };
        foreach (Item v in grp) {
          if (owner.ContainsKey(v)) {
            foreach (Item o in owner[v].Items) { o.Dur = v.Dur; o.W = v.W; o.H = v.H; o.Note = v.Note; }
            m.Items.AddRange(owner[v].Items); sets.Remove(owner[v]);
          } else m.Items.Add(v);
        }
        sets.Add(m);
      }
    }
    foreach (DupSet s in sets) {
      if (s.Items.All(i => VideoExt.Contains(Path.GetExtension(i.Path)))) s.IsVideo = true;
      s.Items = s.Items.OrderByDescending(i => (long)i.W * i.H).ThenByDescending(i => i.Size)
        .ThenBy(i => CopyName(i.Path)).ThenBy(i => i.Time).ThenBy(i => i.Path.Length).ToList();
      s.Items[0].Best = true;
    }
    return sets.OrderByDescending(s => s.Items.Sum(i => i.Size)).ToList();
  }
  public byte[] Thumb(Item it, double at) {
    return Run("-v quiet -nostdin -ss " + Sec(at) + " -i \"" + it.Path
      + "\" -map 0:v:0 -frames:v 1 -vf scale=176:100:force_original_aspect_ratio=decrease -f image2pipe -c:v mjpeg -", false);
  }
  static string FreePath(string p) {
    if (!File.Exists(p) && !Directory.Exists(p)) return p;
    string b = Path.Combine(Path.GetDirectoryName(p), Path.GetFileNameWithoutExtension(p)), e = Path.GetExtension(p);
    for (int i = 2; ; i++) { string q = b + " (" + i + ")" + e; if (!File.Exists(q) && !Directory.Exists(q)) return q; }
  }
  static string LogPath(string root) { return Path.Combine(Path.Combine(root, OutName), "undo-log.txt"); }
  public static bool CanUndo(string root) { try { return File.Exists(LogPath(root)); } catch { return false; } }
  public int Organize(string root, List<KeyValuePair<string, List<Item>>> jobs, List<string> errors) {
    string outDir = Path.Combine(root, OutName);
    Directory.CreateDirectory(outDir);
    int moved = 0, k = 0;
    foreach (KeyValuePair<string, List<Item>> job in jobs) {
      if (Stop) break;
      Report("Moving: " + job.Key, 100 * k++ / jobs.Count);
      string name = Path.GetFileNameWithoutExtension(job.Key).Trim(' ', '.');
      if (name.Length > 60) name = name.Substring(0, 60).Trim(' ', '.');
      if (name.Length == 0) name = "Set";
      string dir = Path.Combine(outDir, name);
      for (int i = 2; Directory.Exists(dir) || File.Exists(dir); i++) dir = Path.Combine(outDir, name + " (" + i + ")");
      Directory.CreateDirectory(dir);
      foreach (Item it in job.Value) {
        try {
          FileInfo f = new FileInfo(it.Path);
          if (!f.Exists || f.Length != it.Size || f.LastWriteTimeUtc != it.Time) throw new IOException("changed since the scan, left alone");
          string to = FreePath(Path.Combine(dir, Path.GetFileName(it.Path)));
          // logged before the move so a crash can never leave an unrecorded move
          File.AppendAllText(LogPath(root), to + "\t" + it.Path + "\r\n", Encoding.UTF8);
          File.Move(it.Path, to);
          moved++;
        } catch (Exception e) { errors.Add(it.Path + "  -  " + e.Message); }
      }
      if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir);
    }
    return moved;
  }
  public static int Undo(string root, List<string> errors) {
    int n = 0;
    List<string> keep = new List<string>();
    foreach (string line in File.ReadAllLines(LogPath(root), Encoding.UTF8).Reverse()) {
      string[] p = line.Split('\t');
      if (p.Length != 2 || !File.Exists(p[0])) continue;
      try {
        Directory.CreateDirectory(Path.GetDirectoryName(p[1]));
        File.Move(p[0], FreePath(p[1]));
        n++;
        string d = Path.GetDirectoryName(p[0]);
        if (Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d);
      } catch (Exception e) { errors.Add(p[0] + "  -  " + e.Message); keep.Insert(0, line); }
    }
    if (keep.Count > 0) File.WriteAllLines(LogPath(root), keep.ToArray(), Encoding.UTF8);
    else {
      File.Delete(LogPath(root));
      string o = Path.Combine(root, OutName);
      if (Directory.GetFileSystemEntries(o).Length == 0) Directory.Delete(o);
    }
    return n;
  }
}
public class MainForm : Form {
  TextBox folder = new TextBox();
  CheckBox sub = new CheckBox(), vid = new CheckBox();
  ComboBox mode = new ComboBox();
  Button browse, scan, stop, go, undo, open, play;
  ListView list = new ListView();
  FlowLayoutPanel preview = new FlowLayoutPanel();
  ProgressBar bar = new ProgressBar();
  Label status = new Label();
  Engine eng;
  List<DupSet> sets = new List<DupSet>();
  string root = "", ffmpeg;
  bool busy, filling;
  int previewId;
  DateTime lastTick;
  Button Btn(string t, int w, EventHandler h) {
    Button b = new Button { Text = t, Width = w, Height = 30, Margin = new Padding(4) };
    b.Click += h; return b;
  }
  public MainForm(string ff) {
    ffmpeg = ff;
    Text = "Duplicate Organizer"; Font = new Font("Segoe UI", 9.5f);
    AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
    ClientSize = new Size(1080, 720); MinimumSize = new Size(900, 560); StartPosition = FormStartPosition.CenterScreen;
    folder.Width = 440; folder.Margin = new Padding(4, 7, 4, 4);
    folder.TextChanged += delegate { SyncUi(); };
    browse = Btn("Choose folder...", 130, delegate {
      using (FolderBrowserDialog d = new FolderBrowserDialog { Description = "Folder to check for duplicates", SelectedPath = folder.Text })
        if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
    });
    scan = Btn("Scan", 90, delegate { StartScan(); });
    stop = Btn("Stop", 80, delegate { if (eng != null) eng.Stop = true; status.Text = "Stopping..."; });
    play = Btn("Play selected", 120, delegate { if (list.SelectedItems.Count > 0) OpenPath(((Item)list.SelectedItems[0].Tag).Path); });
    sub.Text = "Include subfolders"; sub.Checked = true; sub.AutoSize = true; sub.Margin = new Padding(6, 6, 16, 4);
    vid.Text = "Compare videos by their frames (finds the same video under a different title)"; vid.Checked = true; vid.AutoSize = true; vid.Margin = new Padding(6, 6, 4, 4);
    FlowLayoutPanel r1 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false };
    r1.Controls.AddRange(new Control[] { folder, browse, scan, stop, play });
    FlowLayoutPanel r2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32, WrapContents = false };
    r2.Controls.AddRange(new Control[] { sub, vid });
    list.Dock = DockStyle.Fill; list.View = View.Details; list.CheckBoxes = true; list.FullRowSelect = true; list.ShowItemToolTips = true; list.HideSelection = false;
    list.Columns.Add("File", 330); list.Columns.Add("Why", 220); list.Columns.Add("Size", 80); list.Columns.Add("Video", 150); list.Columns.Add("Folder", 280);
    list.SelectedIndexChanged += delegate { if (list.SelectedItems.Count == 1) ShowPreview((DupSet)list.SelectedItems[0].Group.Tag); };
    list.ItemChecked += delegate { if (!filling) SyncUi(); };
    preview.Dock = DockStyle.Fill; preview.AutoScroll = true; preview.FlowDirection = FlowDirection.TopDown; preview.WrapContents = false; preview.BackColor = Color.White;
    SplitContainer split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(1080, 560), SplitterDistance = 330 };
    split.Panel1.Controls.Add(list); split.Panel2.Controls.Add(preview);
    mode.DropDownStyle = ComboBoxStyle.DropDownList; mode.Width = 400; mode.Margin = new Padding(6, 7, 4, 4);
    mode.Items.Add("Put every copy of a set together in its own folder");
    mode.Items.Add("Leave the best copy where it is, move only the extras");
    mode.SelectedIndex = 0; mode.SelectedIndexChanged += delegate { ApplyMode(); };
    go = Btn("Organize ticked files", 200, delegate { DoOrganize(); });
    undo = Btn("Undo all moves", 130, delegate { DoUndo(); });
    open = Btn("Open duplicates folder", 170, delegate { OpenPath(Path.Combine(folder.Text.Trim(), Engine.OutName)); });
    FlowLayoutPanel r3 = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, WrapContents = false };
    r3.Controls.AddRange(new Control[] { mode, go, undo, open });
    status.Dock = DockStyle.Bottom; status.Height = 26; status.TextAlign = ContentAlignment.MiddleLeft; status.Padding = new Padding(6, 0, 0, 0); status.AutoEllipsis = true;
    status.Text = "Choose a folder, then press Scan. Nothing is ever deleted.";
    bar.Dock = DockStyle.Bottom; bar.Height = 8;
    Controls.AddRange(new Control[] { split, r2, r1, bar, status, r3 });
    if (!File.Exists(ffmpeg)) { vid.Checked = false; vid.Enabled = false; vid.Text += " - video engine missing, run the setup script again"; }
    FormClosing += delegate(object s, FormClosingEventArgs e) {
      if (!busy) return;
      e.Cancel = true; if (eng != null) eng.Stop = true; status.Text = "Stopping... close again in a moment.";
    };
    SyncUi();
  }
  void OpenPath(string p) { try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); } catch (Exception e) { MessageBox.Show(this, e.Message, Text); } }
  void SyncUi() {
    string f = folder.Text.Trim();
    scan.Enabled = !busy && f.Length > 0; stop.Enabled = busy;
    folder.Enabled = browse.Enabled = mode.Enabled = sub.Enabled = list.Enabled = !busy;
    vid.Enabled = !busy && File.Exists(ffmpeg);
    go.Enabled = !busy && list.CheckedItems.Count > 0;
    undo.Enabled = open.Enabled = !busy && f.Length > 0 && Engine.CanUndo(f);
  }
  void Background(Action work, Action<Exception> done) {
    busy = true; SyncUi();
    Thread t = new Thread((ThreadStart)delegate {
      Exception err = null;
      try { work(); } catch (Exception e) { err = e; }
      BeginInvoke((Action)delegate { busy = false; bar.Value = 0; done(err); SyncUi(); });
    });
    t.IsBackground = true; t.Start();
  }
  Engine NewEngine() {
    Engine e = new Engine { Ffmpeg = ffmpeg };
    e.Report = delegate(string s, int p) {
      lock (this) { if ((DateTime.Now - lastTick).TotalMilliseconds < 80) return; lastTick = DateTime.Now; }
      BeginInvoke((Action)delegate { if (busy && !e.Stop) { status.Text = s; bar.Value = Math.Max(0, Math.Min(100, p)); } });
    };
    return e;
  }
  void Clear() { sets.Clear(); list.Items.Clear(); list.Groups.Clear(); ClearPreview(); }
  void ClearPreview() {
    previewId++;
    while (preview.Controls.Count > 0) preview.Controls[0].Dispose();
  }
  public void StartScan(string path) { folder.Text = path; StartScan(); }
  void StartScan() {
    string r = folder.Text.Trim().Trim('"');
    if (!Directory.Exists(r)) { MessageBox.Show(this, "That folder was not found.", Text); return; }
    r = Path.GetFullPath(r); folder.Text = r; root = r;
    Clear();
    eng = NewEngine();
    bool s = sub.Checked, v = vid.Checked;
    List<DupSet> res = null;
    Background(delegate { res = eng.Scan(r, s, v); }, delegate(Exception err) {
      if (err is OperationCanceledException || err is AggregateException) { status.Text = "Scan stopped."; return; }
      if (err != null) { status.Text = "Scan failed: " + err.Message; return; }
      sets = res; Fill();
      status.Text = eng.FileCount + " files checked. " + (sets.Count == 0 ? "No duplicates found." :
        sets.Count + " duplicate sets found, " + sets.Count(x => x.IsVideo) + " of them videos. Click a row to compare frames.")
        + (eng.Skipped.Count > 0 ? "  " + eng.Skipped.Count + " skipped (listed in skipped.txt)." : "");
      try { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "skipped.txt"), eng.Skipped.ToArray()); } catch { }
    });
  }
  static string Nice(long b) { return b >= 1 << 30 ? (b / 1073741824.0).ToString("0.00") + " GB" : b >= 1 << 20 ? (b / 1048576.0).ToString("0.0") + " MB" : Math.Max(1, b / 1024) + " KB"; }
  void Fill() {
    filling = true; list.BeginUpdate();
    int k = 1;
    foreach (DupSet s in sets) {
      ListViewGroup g = new ListViewGroup("Set " + k++ + "  -  " + s.Items.Count + " copies" + (s.IsVideo ? "  -  video" : "")) { Tag = s };
      list.Groups.Add(g);
      foreach (Item i in s.Items) {
        ListViewItem li = new ListViewItem(new string[] { (i.Best ? "[BEST] " : "") + Path.GetFileName(i.Path), i.Note, Nice(i.Size),
          i.Dur > 0 ? i.W + "x" + i.H + "  " + TimeSpan.FromSeconds((int)i.Dur) : "", Path.GetDirectoryName(i.Path) }, g);
        li.Tag = i; li.ToolTipText = i.Path;
        if (i.Best) li.Font = new Font(Font, FontStyle.Bold);
        list.Items.Add(li);
      }
    }
    list.EndUpdate(); filling = false;
    ApplyMode();
  }
  void ApplyMode() {
    filling = true;
    foreach (ListViewItem li in list.Items) li.Checked = mode.SelectedIndex == 0 || !((Item)li.Tag).Best;
    filling = false; SyncUi();
  }
  void ShowPreview(DupSet s) {
    ClearPreview();
    if (!s.IsVideo || !File.Exists(ffmpeg)) {
      preview.Controls.Add(new Label { AutoSize = true, Margin = new Padding(10), Text = "These files are byte-for-byte identical." });
      return;
    }
    int id = previewId;
    double dur = s.Items.Where(i => i.Dur > 0).Select(i => i.Dur).DefaultIfEmpty(0).Min();
    List<KeyValuePair<Item, PictureBox[]>> rows = new List<KeyValuePair<Item, PictureBox[]>>();
    foreach (Item i in s.Items.Take(8)) {
      preview.Controls.Add(new Label { AutoSize = true, Margin = new Padding(8, 8, 0, 0), Text = Path.GetFileName(i.Path), UseMnemonic = false });
      FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(4, 0, 0, 0) };
      PictureBox[] pb = new PictureBox[5];
      for (int k = 0; k < 5; k++) { pb[k] = new PictureBox { Size = new Size(176, 100), BackColor = Color.Gainsboro, SizeMode = PictureBoxSizeMode.Zoom }; row.Controls.Add(pb[k]); }
      preview.Controls.Add(row);
      rows.Add(new KeyValuePair<Item, PictureBox[]>(i, pb));
    }
    Engine e = new Engine { Ffmpeg = ffmpeg };
    ThreadPool.QueueUserWorkItem(delegate {
      foreach (KeyValuePair<Item, PictureBox[]> r in rows) for (int k = 0; k < 5; k++) {
        if (id != previewId) return;
        try {
          byte[] b = e.Thumb(r.Key, dur * (k + 1) / 6);
          if (b.Length == 0) continue;
          Image img = Image.FromStream(new MemoryStream(b));
          PictureBox p = r.Value[k];
          BeginInvoke((Action)delegate { if (id == previewId && !p.IsDisposed) p.Image = img; });
        } catch { }
      }
    });
  }
  void Finish(string msg, List<string> errors) {
    status.Text = msg;
    if (errors.Count > 0) MessageBox.Show(this, msg + "\r\n\r\nLeft alone:\r\n" + string.Join("\r\n", errors.Take(15).ToArray()), Text);
  }
  void DoOrganize() {
    bool whole = mode.SelectedIndex == 0;
    List<KeyValuePair<string, List<Item>>> jobs = new List<KeyValuePair<string, List<Item>>>();
    foreach (ListViewGroup g in list.Groups) {
      List<Item> pick = g.Items.Cast<ListViewItem>().Where(x => x.Checked).Select(x => (Item)x.Tag).ToList();
      if (pick.Count < (whole ? 2 : 1)) continue;
      jobs.Add(new KeyValuePair<string, List<Item>>(Path.GetFileName(((DupSet)g.Tag).Items[0].Path), pick));
    }
    if (jobs.Count == 0) { MessageBox.Show(this, "Tick at least two files in a set.", Text); return; }
    string q = "Move " + jobs.Sum(j => j.Value.Count) + " files into " + jobs.Count + " folders inside:\r\n" + Path.Combine(root, Engine.OutName) + "\r\n\r\nNothing is deleted, and you can undo it.";
    if (MessageBox.Show(this, q, Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
    ClearPreview();
    eng = NewEngine();
    int n = 0; List<string> errors = new List<string>();
    Background(delegate { n = eng.Organize(root, jobs, errors); }, delegate(Exception err) {
      Clear();
      Finish(err != null ? "Stopped: " + err.Message : n + " files moved into folders. Scan again to continue.", errors);
    });
  }
  void DoUndo() {
    string r = folder.Text.Trim();
    if (MessageBox.Show(this, "Put every organized file back where it came from?", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
    Clear();
    int n = 0; List<string> errors = new List<string>(); eng = null;
    Background(delegate { n = Engine.Undo(r, errors); }, delegate(Exception err) {
      Finish(err != null ? "Undo stopped: " + err.Message : n + " files put back.", errors);
    });
  }
}
public static class Program {
  [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
  [STAThread] public static void Main() {
    try { SetProcessDPIAware(); } catch { }
    Application.EnableVisualStyles();
    Application.SetCompatibleTextRenderingDefault(false);
    Application.Run(new MainForm(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe")));
  }
}
'@
Write-Host 'Building the app...' -ForegroundColor Cyan
$cs = Join-Path $dir 'app.cs'
[IO.File]::WriteAllText($cs, $code)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /optimize /target:winexe "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll $cs
if ($LASTEXITCODE -ne 0) { Write-Host 'The app did not build. Copy the text above back to Claude.' -ForegroundColor Red; return }
if (-not (Test-Path $ff)) {
  Write-Host 'Downloading FFmpeg, the free tool that reads video frames (one time, 100-200 MB)...' -ForegroundColor Cyan
  $zip = Join-Path $dir 'ffmpeg.zip'
  foreach ($url in 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip', 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip') {
    try {
      curl.exe -L --fail --retry 2 -o $zip $url
      if ($LASTEXITCODE -ne 0) { throw 'download failed' }
      Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
      $z = [IO.Compression.ZipFile]::OpenRead($zip)
      try {
        $entry = $z.Entries | Where-Object { $_.Name -eq 'ffmpeg.exe' } | Select-Object -First 1
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $ff, $true)
      } finally { $z.Dispose() }
      break
    } catch { Write-Host "That source did not work: $_" -ForegroundColor Yellow }
  }
  Remove-Item $zip -ErrorAction SilentlyContinue
  if (-not (Test-Path $ff)) { Write-Host 'FFmpeg could not be downloaded. Exact duplicates will work; paste this again later to add video matching.' -ForegroundColor Yellow }
}
$s = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Duplicate Organizer.lnk'))
$s.TargetPath = $exe; $s.WorkingDirectory = $dir; $s.Save()
Write-Host 'Done. Duplicate Organizer is on your desktop and opening now.' -ForegroundColor Green
Start-Process $exe
}
