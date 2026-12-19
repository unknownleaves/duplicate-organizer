using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DuplicateOrganizer
{
    public enum Kind { Other, Video, Image }
    public enum BestRule { Quality, LargestFile, OldestFile }

    public class Item
    {
        public string Path;
        public long Size;
        public DateTime Time;
        public Kind Kind;
        public int W, H, Index;
        public double Dur;
        public string Hash, Samples;
        public SortedDictionary<double, float[]> Frames;   // 32x32, zero mean, unit length
        public SortedDictionary<double, byte[]> Raw;       // 64x64 grey, only while sampling
        public bool Complete;
        public SortedDictionary<double, float[]> Quick, QuickCrop;   // the first few moments, kept so a ruled-out video is not opened again
        public string Name => System.IO.Path.GetFileName(Path);
        public string Folder => System.IO.Path.GetDirectoryName(Path);

        public string Quality
        {
            get
            {
                int s = Math.Min(W, H), l = Math.Max(W, H);
                if (s <= 0) return "";
                if (s >= 4000 || l >= 7600) return "8K";
                if (s >= 2000 || l >= 3800) return "4K";
                if (s >= 1400 || l >= 2500) return "1440p";
                if (s >= 1000 || l >= 1900) return "1080p";
                if (s >= 700 || l >= 1270) return "720p";
                if (s >= 460) return "480p";
                return s + "p";
            }
        }
    }

    public class DupSet
    {
        public List<Item> Items = new List<Item>();
        public bool Identical = true;
        public int Hit, Total;
        public List<double> Times = new List<double>();
        public HashSet<double> Off = new HashSet<double>();
        public Item Best;
        public bool IsVideo => Items.Any(i => i.Kind == Kind.Video);
        public IEnumerable<Item> Extras => Items.Where(i => i != Best);

        // The best copy is the sharpest one. A 4K file wins over a 1080p file even when the 1080p file is bigger.
        public void Rank(BestRule rule)
        {
            IOrderedEnumerable<Item> o;
            if (rule == BestRule.LargestFile) o = Items.OrderByDescending(i => i.Size).ThenByDescending(i => (long)i.W * i.H);
            else if (rule == BestRule.OldestFile) o = Items.OrderBy(i => i.Time).ThenByDescending(i => (long)i.W * i.H);
            else o = Items.OrderByDescending(i => (long)i.W * i.H).ThenByDescending(i => i.Size);
            Items = o.ThenBy(i => LooksCopied(i.Path)).ThenBy(i => i.Time).ThenBy(i => i.Path.Length).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
            Best = Items[0];
        }
        static bool LooksCopied(string p) => Regex.IsMatch(System.IO.Path.GetFileNameWithoutExtension(p), @"(\(\d+\)|- Copy.*)$", RegexOptions.IgnoreCase);
    }

    public class ScanOptions
    {
        public bool Subfolders = true, Videos = true;
        public int Strictness = 1;   // 0 strict, 1 normal, 2 loose
        public int Power = 1;        // 0 gentle, 1 balanced, 2 full speed
        public BestRule Best = BestRule.Quality;
        public string OutName = "_Duplicates";
    }

    public class ScanResult
    {
        public List<DupSet> Sets = new List<DupSet>();
        public int Files;
        public List<KeyValuePair<string, string>> Skipped = new List<KeyValuePair<string, string>>();
    }

    // Remembers what was learned about each file, so a second scan only reads what is new or changed.
    public class Memory
    {
        class Entry { public string Samples, Hash; public int W, H; public double Dur; public bool Complete; public SortedDictionary<double, float[]> Frames, Quick, QuickCrop; public int Day; }
        readonly ConcurrentDictionary<string, Entry> map = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        readonly string file;
        const int Version = 5;
        static int Today => (int)(DateTime.UtcNow - new DateTime(2020, 1, 1)).TotalDays;
        static string Key(Item i) => i.Path + "|" + i.Size + "|" + i.Time.Ticks;

        public Memory(string path)
        {
            file = path;
            if (file == null || !File.Exists(file)) return;
            try
            {
                using (var r = new BinaryReader(new BufferedStream(File.OpenRead(file), 1 << 16)))
                {
                    if (r.ReadInt32() != Version) return;
                    int n = r.ReadInt32();
                    for (int k = 0; k < n; k++)
                    {
                        string key = r.ReadString();
                        var e = new Entry { Day = r.ReadInt32(), Samples = r.ReadString(), Hash = r.ReadString(), W = r.ReadInt32(), H = r.ReadInt32(), Dur = r.ReadDouble(), Complete = r.ReadBoolean() };
                        e.Frames = Get(r); e.Quick = Get(r); e.QuickCrop = Get(r);
                        map[key] = e;
                    }
                }
            }
            catch { map.Clear(); }
        }

        static SortedDictionary<double, float[]> Get(BinaryReader r)
        {
            int f = r.ReadInt32(); if (f == 0) return null;
            var d = new SortedDictionary<double, float[]>();
            for (int j = 0; j < f; j++)
            {
                double t = r.ReadDouble(); float scale = r.ReadSingle(); byte[] b = r.ReadBytes(Vision.N * Vision.N); var v = new float[b.Length];
                for (int q = 0; q < v.Length; q++) v[q] = ((sbyte)b[q]) * scale;
                d[t] = v;
            }
            return d;
        }
        static void Put(BinaryWriter w, SortedDictionary<double, float[]> d)
        {
            w.Write(d == null ? 0 : d.Count); if (d == null) return;
            foreach (var f in d)
            {
                float m = Math.Max(1e-9f, f.Value.Max(x => Math.Abs(x))) / 127f; w.Write(f.Key); w.Write(m);
                foreach (float x in f.Value) w.Write((byte)(sbyte)Math.Round(x / m));
            }
        }

        public void Load(Item i)
        {
            Entry e;
            if (!map.TryGetValue(Key(i), out e)) return;
            e.Day = Today; i.Samples = e.Samples == "" ? null : e.Samples; i.Hash = e.Hash == "" ? null : e.Hash;
            i.W = e.W; i.H = e.H; i.Dur = e.Dur; i.Complete = e.Complete; i.Frames = e.Frames; i.Quick = e.Quick; i.QuickCrop = e.QuickCrop;
        }

        public void Store(IEnumerable<Item> items)
        {
            foreach (var i in items)
                if (i.Samples != null || i.Dur > 0 || i.W > 0)
                    map[Key(i)] = new Entry { Samples = i.Samples, Hash = i.Hash, W = i.W, H = i.H, Dur = i.Dur, Complete = i.Complete, Frames = i.Complete ? i.Frames : null, Quick = i.Complete ? null : i.Quick, QuickCrop = i.Complete ? null : i.QuickCrop, Day = Today };
            if (file == null) return;
            try
            {
                var keep = map.Where(p => p.Value.Day > Today - 120).ToList();
                using (var w = new BinaryWriter(new BufferedStream(File.Create(file + ".new"), 1 << 16)))
                {
                    w.Write(Version); w.Write(keep.Count);
                    foreach (var p in keep)
                    {
                        var e = p.Value;
                        w.Write(p.Key); w.Write(e.Day); w.Write(e.Samples ?? ""); w.Write(e.Hash ?? ""); w.Write(e.W); w.Write(e.H); w.Write(e.Dur); w.Write(e.Complete);
                        Put(w, e.Frames); Put(w, e.Quick); Put(w, e.QuickCrop);
                    }
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(file + ".new", file);
            }
            catch { }
        }
        public void Clear() { map.Clear(); try { if (file != null) File.Delete(file); } catch { } }
    }

    // Reads length and size straight out of MP4 and MKV files. This takes a few small reads instead of starting FFmpeg.
    public static class Header
    {
        public static bool Read(Item it)
        {
            try
            {
                using (var fs = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096))
                {
                    var b = new byte[12]; if (fs.Read(b, 0, 12) < 12) return false; fs.Position = 0;
                    if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return Mkv(fs, it);
                    string t = Encoding.ASCII.GetString(b, 4, 4);
                    if (t == "ftyp" || t == "moov" || t == "mdat" || t == "wide" || t == "free" || t == "skip") return Mp4(fs, it);
                }
            }
            catch { }
            return false;
        }
        static long Big(Stream s, int n) { long v = 0; while (n-- > 0) { int c = s.ReadByte(); if (c < 0) throw new EndOfStreamException(); v = v << 8 | (long)c; } return v; }
        static bool Mp4(FileStream fs, Item it)
        {
            double dur = 0; long w = 0, h = 0;
            Action<long, long, int> walk = null;
            walk = (from, to, depth) =>
            {
                for (long p = from; p + 8 <= to;)
                {
                    fs.Position = p; long size = Big(fs, 4); string type = new string(new[] { (char)Big(fs, 1), (char)Big(fs, 1), (char)Big(fs, 1), (char)Big(fs, 1) }); int head = 8;
                    if (size == 1) { size = Big(fs, 8); head = 16; } else if (size == 0) size = to - p;
                    if (size < head) return;
                    if (type == "moov" || type == "trak") walk(p + head, Math.Min(to, p + size), depth + 1);
                    else if (type == "mvhd") { int v = (int)Big(fs, 1); Big(fs, 3); Big(fs, v == 1 ? 16 : 8); long ts = Big(fs, 4), d = Big(fs, v == 1 ? 8 : 4); if (ts > 0 && d > 0 && d != 0xFFFFFFFF) dur = d / (double)ts; }
                    else if (type == "tkhd") { int v = (int)Big(fs, 1); fs.Position = p + head + (v == 1 ? 88 : 76); long a = Big(fs, 4) >> 16, c = Big(fs, 4) >> 16; if (a * c > w * h) { w = a; h = c; } }
                    if (depth == 0 && type == "moov") return;
                    p += size;
                }
            };
            walk(0, fs.Length, 0);
            return Done(it, dur, w, h);
        }
        static long Vint(Stream s, bool id)
        {
            int f = s.ReadByte(); if (f <= 0) throw new EndOfStreamException();
            int n = 1; for (int m = 0x80; (f & m) == 0; m >>= 1) n++;
            long v = id ? f : f & (0xFF >> n); bool all = !id && v == (0xFF >> n);
            for (int k = 1; k < n; k++) { int c = s.ReadByte(); if (c < 0) throw new EndOfStreamException(); if (c != 0xFF) all = false; v = v << 8 | (long)c; }
            return all ? -1 : v;
        }
        static bool Mkv(FileStream fs, Item it)
        {
            double dur = 0, scale = 1000000; long w = 0, h = 0;
            Func<long, long, bool> walk = null;
            walk = (from, to) =>
            {
                fs.Position = from;
                while (fs.Position < to)
                {
                    long id = Vint(fs, true), size = Vint(fs, false), p = fs.Position; if (size < 0) size = to - p;
                    if (id == 0x1F43B675) return false;                                   // first cluster: the headers are over
                    if (id == 0x18538067 || id == 0x1549A966 || id == 0x1654AE6B || id == 0xAE || id == 0xE0) { if (!walk(p, Math.Min(to, p + size))) return false; }
                    else if (id == 0x2AD7B1) scale = Big(fs, (int)size);
                    else if (id == 0x4489) { long v = Big(fs, (int)size); dur = size == 4 ? BitConverter.ToSingle(BitConverter.GetBytes((int)v), 0) : BitConverter.Int64BitsToDouble(v); }
                    else if (id == 0xB0) w = Math.Max(w, Big(fs, (int)size)); else if (id == 0xBA) h = Math.Max(h, Big(fs, (int)size));
                    fs.Position = p + size;
                }
                return true;
            };
            walk(0, fs.Length);
            return Done(it, dur * scale / 1e9, w, h);
        }
        static bool Done(Item it, double dur, long w, long h) { if (dur <= 0 || dur > 1e6 || w < 2 || h < 2 || w > 20000 || h > 20000) return false; it.Dur = dur; it.W = (int)w; it.H = (int)h; return true; }
    }

    public static class Vision
    {
        public const int N = 32, S = 64;

        // Samples sit on a power-of-two time grid, so videos of similar length always share timestamps.
        public static List<double> Times(double dur)
        {
            double step = Math.Pow(2, Math.Floor(Math.Log(dur / 8, 2)));
            var r = new List<double>();
            for (int i = 1; i * step < dur * 0.98; i++) r.Add(i * step);
            return r;
        }
        // A few of those moments are enough to rule out most videos.
        public static List<double> QuickTimes(double dur) { var t = Times(dur); return t.Where((x, i) => (i + 1) % 4 == 0).ToList(); }

        public static bool NearLength(Item a, Item b) => Math.Abs(a.Dur - b.Dur) <= Math.Min(30, Math.Max(2, 0.02 * Math.Max(a.Dur, b.Dur)));

        // Finds black bars (dark in every sampled frame), so a copy with bars still matches one without.
        static void Bars(IEnumerable<byte[]> frames, out int x0, out int y0, out int x1, out int y1)
        {
            var row = new int[S]; var col = new int[S];
            foreach (var f in frames) for (int y = 0; y < S; y++) for (int x = 0; x < S; x++) { int v = f[y * S + x]; if (v > row[y]) row[y] = v; if (v > col[x]) col[x] = v; }
            x0 = 0; y0 = 0; x1 = S; y1 = S;
            while (y0 < 22 && row[y0] < 24) y0++; while (S - y1 < 22 && row[y1 - 1] < 24) y1--;
            while (x0 < 22 && col[x0] < 24) x0++; while (S - x1 < 22 && col[x1 - 1] < 24) x1--;
            if (y0 >= 22 || S - y1 >= 22) { y0 = 0; y1 = S; }
            if (x0 >= 22 || S - x1 >= 22) { x0 = 0; x1 = S; }
        }
        public static SortedDictionary<double, float[]> Normalise(SortedDictionary<double, byte[]> raw, bool crop)
        {
            int x0 = 0, y0 = 0, x1 = S, y1 = S;
            if (crop) Bars(raw.Values, out x0, out y0, out x1, out y1);
            var res = new SortedDictionary<double, float[]>();
            foreach (var f in raw)
            {
                var o = new float[N * N]; double fx = (x1 - x0) / (double)N, fy = (y1 - y0) / (double)N;
                for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
                {
                    double ax = x0 + x * fx, bx = ax + fx, ay = y0 + y * fy, by = ay + fy, sum = 0, area = 0;
                    for (int v = (int)ay; v < Math.Min(S, Math.Ceiling(by - 1e-6)); v++) for (int u = (int)ax; u < Math.Min(S, Math.Ceiling(bx - 1e-6)); u++)
                    { double w = (Math.Min(bx, u + 1) - Math.Max(ax, u)) * (Math.Min(by, v + 1) - Math.Max(ay, v)); sum += w * f.Value[v * S + u]; area += w; }
                    o[y * N + x] = (float)(sum / area);
                }
                float m = o.Average(); for (int i = 0; i < o.Length; i++) o[i] -= m;
                res[f.Key] = o;
            }
            return res;
        }
        static double Dot(float[] a, float[] b)
        {
            float s0 = 0, s1 = 0, s2 = 0, s3 = 0;
            for (int i = 0; i < a.Length; i += 4) { s0 += a[i] * b[i]; s1 += a[i + 1] * b[i + 1]; s2 += a[i + 2] * b[i + 2]; s3 += a[i + 3] * b[i + 3]; }
            return s0 + s1 + s2 + s3;
        }
        static bool Blank(double energy) => energy < 16 * N * N;

        public static bool CouldMatch(SortedDictionary<double, float[]> a, SortedDictionary<double, float[]> b)
        {
            int seen = 0, ok = 0;
            foreach (var f in a)
            {
                float[] o; if (!b.TryGetValue(f.Key, out o)) continue;
                double ea = Dot(f.Value, f.Value), eb = Dot(o, o); seen++;
                if (Blank(ea) && Blank(eb) || Dot(f.Value, o) > 0.8 * Math.Sqrt(ea * eb + 1e-9)) ok++;
            }
            return seen == 0 || ok * 2 >= seen;
        }

        // Compares the pictures, and also what changes between pictures. The second test stops
        // two different videos shot against the same background from being called the same.
        public static bool Same(Item a, Item b, int strictness, out int hit, out int total, List<double> off = null)
        {
            hit = 0; total = 0;
            if (!NearLength(a, b)) return false;
            double rawMin = new[] { 0.94, 0.9, 0.84 }[strictness], moveMin = new[] { 0.88, 0.8, 0.68 }[strictness], share = new[] { 0.85, 0.75, 0.65 }[strictness];
            var ts = new List<double>(); var raw = new List<double>(); int usable = 0, poor = 0;
            foreach (var f in a.Frames)
            {
                float[] o; if (!b.Frames.TryGetValue(f.Key, out o)) continue;
                double ea = Dot(f.Value, f.Value), eb = Dot(o, o), r = Blank(ea) && Blank(eb) ? double.NaN : Dot(f.Value, o) / Math.Sqrt(ea * eb + 1e-9);
                ts.Add(f.Key); raw.Add(r);
                if (double.IsNaN(r)) continue;
                usable++; if (r <= rawMin && ++poor > 15 * (1 - share) + 1) return false;   // already too many misses to recover
            }
            if (ts.Count < 4 || usable < 4) return false;
            int n = N * N; var ma = new float[n]; var mb = new float[n]; float inv = 1f / ts.Count;
            foreach (double t in ts) { var fa = a.Frames[t]; var fb = b.Frames[t]; for (int i = 0; i < n; i++) { ma[i] += fa[i] * inv; mb[i] += fb[i] * inv; } }
            int still = 0;
            for (int k = 0; k < ts.Count; k++)
            {
                if (double.IsNaN(raw[k])) continue;
                var fa = a.Frames[ts[k]]; var fb = b.Frames[ts[k]]; double s = 0, ea = 0, eb = 0;
                for (int i = 0; i < n; i++) { float x = fa[i] - ma[i], y = fb[i] - mb[i]; s += x * y; ea += x * x; eb += y * y; }
                total++; bool ok;
                if (ea < 2.25 * n && eb < 2.25 * n) { ok = raw[k] > 0.99; if (ok) still++; }
                else ok = raw[k] > rawMin && s > moveMin * Math.Sqrt(ea * eb + 1e-9);
                if (ok) hit++; else if (off != null) off.Add(ts[k]);
            }
            if (total < 4 || hit < total * share) return false;
            return still * 2 < total || Math.Abs(a.Dur - b.Dur) < 0.3;   // mostly a still picture: the lengths must agree too
        }
    }

    public class Engine
    {
        static readonly HashSet<string> VideoExt = new HashSet<string>(".mp4 .mkv .avi .mov .wmv .m4v .webm .flv .mpg .mpeg .m2ts .mts .3gp .vob .ogv .divx .asf .f4v".Split(' '), StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> ImageExt = new HashSet<string>(".jpg .jpeg .png .gif .bmp .webp .tif .tiff".Split(' '), StringComparer.OrdinalIgnoreCase);
        public static Kind KindOf(string path) { string x = Path.GetExtension(path); return VideoExt.Contains(x) ? Kind.Video : ImageExt.Contains(x) ? Kind.Image : Kind.Other; }
        public static string Ffmpeg;
        public static int Started;   // how many times FFmpeg was started, for the speed test
        public volatile bool Stop;
        public Action<int, string, double> Report = delegate { };      // stage 0-3, what is being read, percent
        public Action<int> Listed = delegate { };
        public Action<IList<Item>> Matched = delegate { };
        readonly ScanOptions opt;
        readonly Memory memory;
        readonly ScanResult res = new ScanResult();
        int lastPct = -1; long lastTick;

        public Engine(ScanOptions o, Memory m) { opt = o; memory = m ?? new Memory(null); }
        void Skip(string p, string why) { lock (res) res.Skipped.Add(new KeyValuePair<string, string>(p, why)); }
        void Check() { if (Stop) throw new OperationCanceledException(); }
        void Tell(int stage, string what, double pct)
        {
            long now = Environment.TickCount; int p = (int)pct;
            if (p == lastPct && now - lastTick < 100) return;
            lastPct = p; lastTick = now; Report(stage, what, pct);
        }
        int Workers => opt.Power == 0 ? 1 : opt.Power == 2 ? Math.Max(1, Math.Min(8, Environment.ProcessorCount)) : Math.Max(1, Math.Min(3, Environment.ProcessorCount / 2));

        void Walk(string dir, List<Item> found)
        {
            Check();
            try
            {
                foreach (FileInfo f in new DirectoryInfo(dir).EnumerateFiles())
                {
                    int a = (int)f.Attributes;
                    // 0x1000 offline, 0x400000 online-only cloud file: reading it would start a download
                    if ((a & 0x401000) != 0) { Skip(f.FullName, "Online only, not downloaded to this PC"); continue; }
                    if ((f.Attributes & FileAttributes.System) != 0 || f.Length == 0) continue;
                    var k = KindOf(f.Name);
                    found.Add(new Item { Path = f.FullName, Size = f.Length, Time = f.LastWriteTimeUtc, Kind = k });
                }
                if (!opt.Subfolders) return;
                foreach (DirectoryInfo d in new DirectoryInfo(dir).EnumerateDirectories())
                {
                    if (d.Name.Equals(opt.OutName, StringComparison.OrdinalIgnoreCase) || d.Name.Equals("_Duplicates", StringComparison.OrdinalIgnoreCase)) continue;
                    if ((d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    Walk(d.FullName, found);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Skip(dir, e.Message); }
        }

        static HashAlgorithm Sha()
        {
#if NETFRAMEWORK
            return new SHA256Cng();   // the processor's own SHA instructions, many times faster than the managed version
#else
            return SHA256.Create();
#endif
        }
        const int Block = 1 << 16;

        // Four small reads spread through the file. Files that differ almost always differ here.
        string SampleHash(Item it)
        {
            using (var sha = Sha())
            using (var fs = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess))
            {
                var b = new byte[Block]; long last = -1;
                for (int k = 0; k < 4; k++)
                {
                    long at = Math.Max(0, (it.Size - Block) * k / 3); if (at == last) continue; last = at; fs.Position = at;
                    int n = 0, r; while (n < Block && (r = fs.Read(b, n, Block - n)) > 0) n += r;
                    sha.TransformBlock(b, 0, n, null, 0);
                }
                sha.TransformFinalBlock(b, 0, 0); return Convert.ToBase64String(sha.Hash, 0, 16);
            }
        }
        string FullHash(Item it, Action<int> read)
        {
            using (var sha = Sha())
            using (var fs = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan))
            {
                var b = new byte[1 << 20]; int n;
                while ((n = fs.Read(b, 0, b.Length)) > 0) { Check(); sha.TransformBlock(b, 0, n, null, 0); read(n); }
                sha.TransformFinalBlock(b, 0, 0); return Convert.ToBase64String(sha.Hash);
            }
        }

        List<List<Item>> Identical(List<Item> all)
        {
            var same = all.GroupBy(i => i.Size).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();
            int done = 0, count = Math.Max(1, same.Sum(g => g.Count)); var next = new List<List<Item>>();
            foreach (var g in same)
            {
                foreach (var it in g)
                {
                    Check(); Tell(1, it.Path, 5 + 5.0 * done++ / count);
                    if (it.Samples == null) try { it.Samples = SampleHash(it); } catch (Exception e) when (!(e is OperationCanceledException)) { Skip(it.Path, Plain(e)); }
                }
                next.AddRange(g.Where(i => i.Samples != null).GroupBy(i => i.Samples).Where(x => x.Count() > 1).Select(x => x.ToList()));
            }
            long total = Math.Max(1, next.Sum(g => g.Where(i => i.Hash == null).Sum(i => i.Size))), read = 0; var res2 = new List<List<Item>>();
            foreach (var g in next)
            {
                foreach (var it in g)
                {
                    Check(); if (it.Hash != null) continue;
                    if (it.Size <= Block) { it.Hash = it.Samples; continue; }   // the sample already covered all of it
                    try { it.Hash = FullHash(it, n => { read += n; Tell(1, it.Path, 10 + 25.0 * read / total); }); } catch (Exception e) when (!(e is OperationCanceledException)) { Skip(it.Path, Plain(e)); }
                }
                foreach (var x in g.Where(i => i.Hash != null).GroupBy(i => i.Hash).Where(x => x.Count() > 1)) { var l = x.ToList(); res2.Add(l); Matched(l); }
            }
            return res2;
        }
        static string Plain(Exception e) => e is IOException && (e.HResult & 0xFFFF) == 32 ? "Open in another program" : e is UnauthorizedAccessException ? "Windows would not allow it to be read" : e.Message;

        public static byte[] Run(string args, bool wantErr, bool low = true)
        {
            var si = new ProcessStartInfo(Ffmpeg, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = !wantErr, RedirectStandardError = wantErr };
            Interlocked.Increment(ref Started);
            using (Process p = Process.Start(si))
            using (new System.Threading.Timer(delegate { try { p.Kill(); } catch { } }, null, 60000, Timeout.Infinite))
            using (var ms = new MemoryStream())
            {
                if (low) try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                (wantErr ? p.StandardError : p.StandardOutput).BaseStream.CopyTo(ms);
                p.WaitForExit(); return ms.ToArray();
            }
        }
        static string Sec(double t) => t.ToString("0.#####", CultureInfo.InvariantCulture);

        void Probe(Item it)
        {
            if (it.Dur > 0 || Header.Read(it)) return;
            string s = Encoding.UTF8.GetString(Run("-hide_banner -nostdin -i \"" + it.Path + "\"", true));
            Match d = Regex.Match(s, @"Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)"), v = Regex.Match(s, @"Stream #.*Video: .*?[ ,](\d{2,5})x(\d{2,5})[ ,\r\n]");
            if (d.Success) it.Dur = int.Parse(d.Groups[1].Value) * 3600 + int.Parse(d.Groups[2].Value) * 60 + double.Parse(d.Groups[3].Value, CultureInfo.InvariantCulture);
            if (v.Success) { it.W = int.Parse(v.Groups[1].Value); it.H = int.Parse(v.Groups[2].Value); }
            if (it.Dur <= 0 || it.W == 0) { it.Dur = 0; Skip(it.Path, "Could not be read as a video"); }
        }

        // Several moments per FFmpeg start, on one thread, skipping the polish step that a 64 pixel picture cannot show.
        void Grab(Item it, List<double> times)
        {
            if (it.Raw == null) it.Raw = new SortedDictionary<double, byte[]>();
            var want = times.Where(t => !it.Raw.ContainsKey(t)).ToList(); int px = Vision.S * Vision.S;
            for (int k = 0; k < want.Count; k += 4)
            {
                Check(); var part = want.Skip(k).Take(4).ToList(); byte[] b = part.Count > 1 ? Frames(it, part) : new byte[0];
                if (b.Length == px * part.Count) { for (int j = 0; j < part.Count; j++) { var f = new byte[px]; Buffer.BlockCopy(b, j * px, f, 0, px); it.Raw[part[j]] = f; } }
                else foreach (double t in part) { Check(); var f = Frames(it, new List<double> { t }); if (f.Length == px) it.Raw[t] = f; }
            }
        }
        static byte[] Frames(Item it, List<double> ts)
        {
            var a = new StringBuilder("-v quiet -nostdin -filter_threads 1 -filter_complex_threads 1"); var g = new StringBuilder();
            for (int i = 0; i < ts.Count; i++)
            {
                a.Append(" -threads 1 -skip_loop_filter all -an -sn -dn -ss ").Append(Sec(ts[i])).Append(" -i \"").Append(it.Path).Append('"');
                g.Append('[').Append(i).Append(":v:0]trim=end_frame=1,setpts=0,scale=" + Vision.S + ":" + Vision.S + ":flags=area,format=gray").Append(ts.Count > 1 ? "[a" + i + "];" : "[o]");
            }
            if (ts.Count > 1) { for (int i = 0; i < ts.Count; i++) g.Append("[a").Append(i).Append(']'); g.Append("vstack=inputs=").Append(ts.Count).Append("[o]"); }
            return Run(a + " -filter_complex \"" + g + "\" -map \"[o]\" -frames:v 1 -f rawvideo -", false);
        }

        void Each(List<Item> list, int stage, double from, double to, Action<Item> work)
        {
            int done = 0; if (list.Count == 0) return;
            Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = Workers }, (it, st) =>
            {
                if (Stop) { st.Stop(); return; }
                try { work(it); }
                catch (OperationCanceledException) { st.Stop(); return; }
                catch (Exception e) { Skip(it.Path, Plain(e)); it.Dur = 0; }
                int d = Interlocked.Increment(ref done); Tell(stage, it.Path, from + (to - from) * d / list.Count);
            });
            Check();
        }

        static List<Item> WithPartner(List<Item> sorted, Func<Item, Item, bool> test)
        {
            var keep = new HashSet<Item>();
            for (int i = 0; i < sorted.Count; i++)
                for (int j = i + 1; j < sorted.Count && Vision.NearLength(sorted[i], sorted[j]); j++)
                {
                    if (keep.Contains(sorted[i]) && keep.Contains(sorted[j])) continue;
                    if (test(sorted[i], sorted[j])) { keep.Add(sorted[i]); keep.Add(sorted[j]); }
                }
            return sorted.Where(keep.Contains).ToList();
        }

        List<List<Item>> SameVideos(List<Item> vids)
        {
            Each(vids, 2, 35, 45, Probe);
            vids = vids.Where(i => i.Dur > 0.5).OrderBy(i => i.Dur).ToList();
            var cand = WithPartner(vids, (a, b) => true);                            // no video of similar length: no need to open it
            var plain = new ConcurrentDictionary<Item, SortedDictionary<double, float[]>>(); var cropped = new ConcurrentDictionary<Item, SortedDictionary<double, float[]>>();
            Each(cand, 3, 45, 65, it =>
            {
                if (it.Complete) { plain[it] = cropped[it] = it.Frames; return; }
                if (it.Quick == null || it.QuickCrop == null) { Grab(it, Vision.QuickTimes(it.Dur)); it.Quick = Vision.Normalise(it.Raw, false); it.QuickCrop = Vision.Normalise(it.Raw, true); }
                plain[it] = it.Quick; cropped[it] = it.QuickCrop;
            });
            cand = WithPartner(cand.Where(i => i.Dur > 0).ToList(), (a, b) => Vision.CouldMatch(plain[a], plain[b]) || Vision.CouldMatch(cropped[a], cropped[b]));
            var ready = new List<Item>(); var gate = new object();
            Each(cand, 3, 65, 99, it =>
            {
                if (!it.Complete)
                {
                    Grab(it, Vision.Times(it.Dur)); it.Frames = Vision.Normalise(it.Raw, true); it.Raw = null; it.Complete = it.Frames.Count >= 4;
                    if (!it.Complete) { Skip(it.Path, "Too few pictures could be read"); return; }
                }
                Item with = null; int h, t; List<Item> seen; lock (gate) { seen = ready.ToList(); ready.Add(it); }
                foreach (var o in seen) if (Vision.Same(o, it, opt.Strictness, out h, out t)) { with = o; break; }
                if (with != null) Matched(new[] { with, it });
            });
            foreach (var i in vids) i.Raw = null;
            var groups = new List<List<Item>>();
            foreach (var v in cand.Where(i => i.Complete))
            {
                Check(); List<Item> home = null;
                foreach (var g in groups)
                {
                    if (!Vision.NearLength(g[0], v)) continue; int ok = 0, h, t;
                    foreach (var o in g) if (Vision.Same(o, v, opt.Strictness, out h, out t)) ok++;
                    if (ok * 2 > g.Count) { home = g; break; }
                }
                if (home != null) home.Add(v); else groups.Add(new List<Item> { v });
            }
            return groups.Where(g => g.Count > 1).ToList();
        }

        public ScanResult Scan(string root)
        {
            var all = new List<Item>();
            Tell(0, root, 0); Walk(root, all); res.Files = all.Count;
            for (int i = 0; i < all.Count; i++) { all[i].Index = i; memory.Load(all[i]); }
            Listed(all.Count); Tell(1, root, 5);
            try
            {
                var owner = new Dictionary<Item, DupSet>();
                foreach (var g in Identical(all)) { var s = new DupSet { Items = g }; res.Sets.Add(s); foreach (var i in g) owner[i] = s; }
                if (opt.Videos && Ffmpeg != null && File.Exists(Ffmpeg))
                {
                    // one copy stands in for a whole identical set
                    var vids = all.Where(i => i.Kind == Kind.Video && (!owner.ContainsKey(i) || owner[i].Items[0] == i)).ToList();
                    foreach (var g in SameVideos(vids))
                    {
                        var s = new DupSet { Identical = false };
                        foreach (var v in g) { DupSet o; if (owner.TryGetValue(v, out o)) { foreach (var i in o.Items) Share(v, i); s.Items.AddRange(o.Items); res.Sets.Remove(o); } else s.Items.Add(v); }
                        res.Sets.Add(s);
                    }
                    foreach (var s in res.Sets.Where(x => x.Identical && x.IsVideo)) foreach (var i in s.Items) Share(s.Items[0], i);
                }
                foreach (var s in res.Sets) Finish(s, opt);
            }
            finally { memory.Store(all); }
            res.Sets = res.Sets.OrderByDescending(s => s.Items.Sum(i => i.Size)).ToList();
            Tell(4, "", 100); return res;
        }
        static void Share(Item from, Item to) { if (from == to) return; to.W = from.W; to.H = from.H; to.Dur = from.Dur; to.Frames = from.Frames; to.Complete = from.Complete; }

        public static void Finish(DupSet s, ScanOptions opt)
        {
            s.Rank(opt.Best); s.Off.Clear(); s.Times.Clear(); s.Hit = s.Total = 0;
            if (s.Identical) { double d = s.Items[0].Dur; for (int i = 0; i < 11; i++) s.Times.Add(d > 0 ? d * (i + 0.5) / 11 : i); return; }
            IEnumerable<double> ts = s.Best.Frames.Keys; foreach (var i in s.Extras) ts = ts.Where(i.Frames.ContainsKey); s.Times = ts.ToList();
            foreach (var i in s.Extras)
            {
                int h, t; var off = new List<double>(); Vision.Same(s.Best, i, opt.Strictness, out h, out t, off); foreach (double x in off) s.Off.Add(x);
                if (s.Total == 0 || h * s.Total < s.Hit * t) { s.Hit = h; s.Total = t; }
            }
        }
    }
}
