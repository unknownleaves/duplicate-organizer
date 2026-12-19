using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DuplicateOrganizer
{
    // The living crystal: one block for every file (or for several, in very large folders).
    // Everything is light added on top of light, drawn straight into a bitmap across all processor cores.
    public unsafe class Crystal : FrameworkElement
    {
        struct Prim { public byte T; public float A0, B0, C0, A1, B1, C1, A2, B2, C2, A3, B3, C3, X0, X1, Y0, Y1; public int R, G, B; public bool Solid; }
        const int Max = 1331, V = 11;
        static readonly float[] Blue = { 77, 184, 255 }, Orange = { 255, 138, 61 }, White = { 235, 244, 255 }, Glass = { 70, 150, 235 };
        readonly float[] P = new float[Max * V], Q = new float[Max * V], lag = new float[Max], gx = new float[Max];
        readonly float[][] noise = new float[Max][]; int[][] cells; int N, side, files; float unit;
        readonly int[] grp = new int[Max], mem = new int[Max];
        readonly List<List<int>> groups = new List<List<int>>();
        readonly Random rnd = new Random(7);
        Prim[] prims = new Prim[8192]; int count;
        WriteableBitmap bmp; int[] buf; int W, H; double k, ox, oy;
        static readonly float[] glow = new float[257]; static readonly byte[] dither = new byte[4096];
        double time, ry = 0.62, rx = -0.42, cx = 890, cy = 385, tx = 890, ty = 385; double[] fix;
        public double MouseDX, MouseDY, Progress; public bool Still;
        public string View = "home";
        List<int[]> layers = new List<int[]>(); string digits = "2.0.0"; List<int> pads = new List<int>(); bool stay = true; int stray;

        static Crystal()
        {
            for (int i = 0; i <= 256; i++) { double r = Math.Sqrt(i / 256.0); glow[i] = (float)(r < 0.25 ? 0.9 + (0.35 - 0.9) * r / 0.25 : 0.35 * (1 - (r - 0.25) / 0.75)); }
            var q = new Random(3); for (int i = 0; i < dither.Length; i++) dither[i] = (byte)q.Next(256);
        }
        public Crystal()
        {
            for (int i = 0; i < Max; i++) { lag[i] = 2.2f + (float)rnd.NextDouble() * 4; noise[i] = new[] { (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f, (float)rnd.NextDouble() - 0.5f }; }
            SetFiles(1284); Aim("home"); Array.Copy(Q, P, P.Length);
        }

        public void SetFiles(int n)
        {
            files = Math.Max(1, n); N = Math.Min(Max, files); side = 2; while (side * side * side < N && side < 11) side++;
            unit = Math.Min(80f, 350f / Math.Max(1, side - 1)); double c = (side - 1) / 2.0; var r = new Random(files); var all = new List<double[]>();
            for (int i = 0; i < side; i++) for (int j = 0; j < side; j++) for (int l = 0; l < side; l++)
            { double a = i - c, b = j - c, d = l - c; var s = new[] { Math.Abs(a), Math.Abs(b), Math.Abs(d) }; Array.Sort(s); all.Add(new[] { a, b, d, s[2] + s[1] * 0.6 + s[0] * 0.2 + r.NextDouble() * 0.6 }); }
            cells = all.OrderBy(x => x[3]).Take(N).OrderBy(x => r.Next()).Select(x => new[] { (int)Math.Round(x[0] * 2), (int)Math.Round(x[1] * 2), (int)Math.Round(x[2] * 2) }).ToArray();
            ClearGroups();
        }
        public void ClearGroups() { groups.Clear(); for (int i = 0; i < Max; i++) grp[i] = -1; }
        int Block(int file)
        {
            int v = (int)((long)file * N / files);
            for (int t = 0; t < N; t++) { int w = (v + t) % N; if (grp[w] < 0) return w; }
            return -1;
        }
        // Two or more files were found to be the same: light them up and join them.
        readonly Dictionary<int, int> blockOf = new Dictionary<int, int>();
        public void Join(IEnumerable<int> fileIndexes)
        {
            int g = -1; var fresh = new List<int>();
            foreach (int f in fileIndexes) { int b; if (blockOf.TryGetValue(f, out b) && grp[b] >= 0) g = grp[b]; else fresh.Add(f); }
            if (g < 0) { if (groups.Count >= 120) return; g = groups.Count; groups.Add(new List<int>()); }
            foreach (int f in fresh) { int b = Block(f); if (b < 0) return; grp[b] = g; mem[b] = groups[g].Count; groups[g].Add(b); blockOf[f] = b; }
        }
        public void SetGroups(IEnumerable<IEnumerable<int>> sets) { ClearGroups(); blockOf.Clear(); foreach (var s in sets) Join(s); }
        public void Reset(int n) { blockOf.Clear(); SetFiles(n); Aim(View); }
        public void SetPads(List<int> movedPerSet, bool bestStays) { pads = movedPerSet; stay = bestStays; }
        public void SetLayers(List<int[]> l) { layers = l; }     // width, lit blocks
        public void SetVersion(string v) { digits = v; }
        bool[] marked = new bool[0]; bool burst;
        public void SetMarked(bool[] m) { marked = m; burst = false; if (View == "delete") Aim("delete"); }
        public void Burst() { burst = true; Aim("delete"); }
        public void SetStray(int n) { stray = Math.Min(8, n); }

        void Put(int i, double lx, double ly, double lz, double x, double y, double z, double s, float[] c, double a)
        { int b = i * V; Q[b] = (float)lx; Q[b + 1] = (float)ly; Q[b + 2] = (float)lz; Q[b + 3] = (float)x; Q[b + 4] = (float)y; Q[b + 5] = (float)z; Q[b + 6] = (float)s; Q[b + 7] = c[0]; Q[b + 8] = c[1]; Q[b + 9] = c[2]; Q[b + 10] = (float)a; }
        void Lattice(double f, double size, double a, double jitter, bool glass)
        {
            double h = side - 1, u = unit * f / 2;
            for (int i = 0; i < Max; i++)
            {
                if (i >= N) { Put(i, 0, 0, 0, 0, 0, 0, 0, Glass, 0); continue; }
                var c = cells[i]; var n = noise[i]; double edge = h < 1 ? 1 : Math.Max(Math.Abs(c[0]), Math.Max(Math.Abs(c[1]), Math.Abs(c[2]))) / h;
                double thin = 0.1 + 0.62 * Math.Pow(edge, 5); if (side < 6) thin = 0.55 + 0.4 * edge;
                Put(i, c[0] * u + n[0] * jitter, c[1] * u + n[1] * jitter, c[2] * u + n[2] * jitter, 0, 0, 0, unit * f * size, Glass, glass ? a * thin : a);
            }
        }
        static readonly Dictionary<char, string[]> Font = new Dictionary<char, string[]> {
            {'0',new[]{"01110","10001","10001","10001","10001","10001","01110"}},{'1',new[]{"010","110","010","010","010","010","111"}},{'2',new[]{"01110","10001","00001","00110","01000","10000","11111"}},{'3',new[]{"11110","00001","00001","01110","00001","00001","11110"}},{'4',new[]{"00010","00110","01010","10010","11111","00010","00010"}},{'5',new[]{"11111","10000","11110","00001","00001","10001","01110"}},{'6',new[]{"01110","10000","10000","11110","10001","10001","01110"}},{'7',new[]{"11111","00001","00010","00100","01000","01000","01000"}},{'8',new[]{"01110","10001","10001","01110","10001","10001","01110"}},{'9',new[]{"01110","10001","10001","01111","00001","00001","01110"}},{'.',new[]{"0","0","0","0","0","0","1"}} };

        public void Aim(string v)
        {
            View = v; fix = null; ry = Math.IEEERemainder(ry, Math.PI * 2);
            switch (v)
            {
                case "home": tx = 890; ty = 385; Lattice(1.34, 0.21, 0.5, 34, false); break;
                case "scan": tx = 850; ty = 385; Lattice(1, 0.63, 0.4, 0, true); break;
                case "clean": tx = 850; ty = 385; Lattice(1, 0.77, 0.6, 0, true); break;
                case "settings": tx = 1070; ty = 385; Lattice(0.72, 0.63, 0.45, 0, true); break;
                case "skipped":
                    tx = 350; ty = 400; Lattice(0.74, 0.66, 0.42, 0, true);
                    for (int s = 0; s < stray && s < N; s++) { double a = s * 2.4 + 0.5, b = Math.Sin(s * 1.7) * 0.8; Put(s * Math.Max(1, N / Math.Max(1, stray)) % N, 245 * Math.Cos(a) * Math.Cos(b), 245 * Math.Sin(b), 245 * Math.Sin(a) * Math.Cos(b), 0, 0, 0, 25, Orange, 1); }
                    break;
                case "delete":
                    tx = 340; ty = 390; Lattice(0.82, 0.62, 0.5, 0, true);
                    for (int i = 0; i < N && i < marked.Length; i++) if (marked[i]) { int b = i * V; double o = burst ? 3.4 : 1.12; Put(i, Q[b] * o + (burst ? noise[i][0] * 900 : 0), Q[b + 1] * o + (burst ? noise[i][1] * 900 : 0), Q[b + 2] * o, 0, 0, 0, burst ? 0 : Math.Min(40, unit * 0.82 * 0.62), Orange, 1); }
                    break;
                case "results":
                    tx = 830; ty = 360;
                    for (int i = 0; i < Max; i++) { var n = noise[i]; if (i < 900) Put(i, n[0] * 3000, n[1] * 1900, n[2] * 1600, 0, 0, 1500, 11, Glass, 0.5); else Put(i, 0, 0, 900, 0, 0, 0, 0, Glass, 0); }
                    break;
                case "confirm":
                case "done":
                    tx = 830; ty = 265; Lattice(0.7, 0.64, v == "done" ? 0.46 : 0.38, 0, true);
                    for (int g = 0; g < groups.Count; g++)
                    {
                        var m = groups[g]; int moved = g < pads.Count ? pads[g] : 0, first = m.Count - moved; if (g >= 6) first = m.Count;
                        for (int j = 0; j < m.Count; j++)
                        {
                            int i = m[j];
                            if (j < first) { if (stay && j == 0) { int b = i * V; Put(i, Q[b], Q[b + 1], Q[b + 2], 0, 0, 0, 21, White, 1); } continue; }
                            int q = j - first; if (q > 5) { Put(i, 0, 0, 0, Pad(g), 330, 0, 0, Glass, 0); continue; }
                            if (v == "done") Put(i, 0, 0, 0, Pad(g), 330 - q * 25, 0, 26, White, 1);
                            else Put(i, 0, 0, 0, Pad(g) + (q - (Math.Min(6, moved) - 1) / 2.0) * 34, 262 + (q % 2) * 18, 0, 22, stay || q > 0 ? Orange : Blue, 1);
                        }
                    }
                    break;
                case "history":
                    {
                        tx = 290; ty = 400; fix = new[] { -0.27, 0.78 }; int i = 0;
                        for (int s = 0; s < layers.Count; s++)
                        {
                            int n = layers[s][0], lit = layers[s][1], done = 0, all = n * n; var order = new Random(s + 5);
                            for (int a = 0; a < n; a++) for (int b = 0; b < n && i < Max; b++)
                            { int left = all - (a * n + b); bool l = lit - done > 0 && order.Next(left) < lit - done; if (l) done++; Put(i++, (a - (n - 1) / 2.0) * 15, l ? -7 : 0, (b - (n - 1) / 2.0) * 15, 0, -175 + s * 112, 0, 11, l ? White : Glass, l ? 1 : 0.62); }
                        }
                        for (; i < Max; i++) Put(i, 0, 0, 0, 0, 0, 0, 0, Glass, 0);
                        break;
                    }
                case "update":
                case "updating":
                    {
                        tx = 350; ty = 385; fix = new[] { -0.2, 0.42 }; int cellsUsed = digits.Where(Font.ContainsKey).Sum(c => Font[c].Sum(r => r.Count(z => z == '1'))), wide = digits.Where(Font.ContainsKey).Sum(c => Font[c][0].Length + 1) - 1;
                        int sub = cellsUsed * 27 <= Max ? 3 : 2; double u = Math.Min(10.5, 540.0 / (wide * sub)); int i = 0, col = 0;
                        foreach (char ch in digits.Where(Font.ContainsKey))
                        {
                            for (int y = 0; y < 7; y++) for (int x = 0; x < Font[ch][y].Length; x++) if (Font[ch][y][x] == '1')
                                for (int a = 0; a < sub; a++) for (int b = 0; b < sub; b++) for (int z = 0; z < sub && i < Max; z++)
                                { double X = ((col + x) * sub + a - wide * sub / 2.0) * u; gx[i] = (float)(X / (wide * sub * u) + 0.5); Put(i++, X, (y * sub + b - 3.5 * sub) * u, (z - (sub - 1) / 2.0) * u, 0, 0, 0, u * 0.76, new float[] { 90, 175, 250 }, 0.5); }
                            col += Font[ch][0].Length + 1;
                        }
                        for (; i < Max; i++) { var n = noise[i]; gx[i] = 9; Put(i, n[0] * 700, n[1] * 500, n[2] * 500, 0, 0, 0, 3, Glass, 0.5); }
                        break;
                    }
            }
            if (Still) Settle();
        }
        static double Pad(int g) => 490 + g * 136 - 830;
        public void Settle() { Array.Copy(Q, P, P.Length); cx = tx; cy = ty; rx = fix != null ? fix[0] : -0.42; if (fix != null) ry = fix[1]; }

        void Quad(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3, double r, double g, double b, bool solid)
        {
            x0 = (ox + x0 * k); x1 = (ox + x1 * k); x2 = (ox + x2 * k); x3 = (ox + x3 * k); y0 = (oy + y0 * k); y1 = (oy + y1 * k); y2 = (oy + y2 * k); y3 = (oy + y3 * k);
            double area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0) + (x2 - x0) * (y3 - y0) - (x3 - x0) * (y2 - y0); if (Math.Abs(area) < 0.02) return; double s = area > 0 ? 1 : -1;
            if (count == prims.Length) Array.Resize(ref prims, count * 2);
            var p = new Prim { T = 0, Solid = solid, R = (int)Math.Min(255, r), G = (int)Math.Min(255, g), B = (int)Math.Min(255, b) };
            Edge(x0, y0, x1, y1, s, out p.A0, out p.B0, out p.C0); Edge(x1, y1, x2, y2, s, out p.A1, out p.B1, out p.C1); Edge(x2, y2, x3, y3, s, out p.A2, out p.B2, out p.C2); Edge(x3, y3, x0, y0, s, out p.A3, out p.B3, out p.C3);
            p.X0 = (float)(Math.Min(Math.Min(x0, x1), Math.Min(x2, x3)) - 1); p.X1 = (float)(Math.Max(Math.Max(x0, x1), Math.Max(x2, x3)) + 1); p.Y0 = (float)(Math.Min(Math.Min(y0, y1), Math.Min(y2, y3)) - 1); p.Y1 = (float)(Math.Max(Math.Max(y0, y1), Math.Max(y2, y3)) + 1);
            prims[count++] = p;
        }
        static void Edge(double x0, double y0, double x1, double y1, double s, out float a, out float b, out float c)
        { double dx = x1 - x0, dy = y1 - y0, l = Math.Sqrt(dx * dx + dy * dy); if (l < 1e-6) { a = b = 0; c = 1e6f; return; } double nx = -dy / l * s, ny = dx / l * s; a = (float)nx; b = (float)ny; c = (float)-(nx * x0 + ny * y0); }
        void Line(double x0, double y0, double x1, double y1, double w, double r, double g, double b)
        { double dx = x1 - x0, dy = y1 - y0, l = Math.Sqrt(dx * dx + dy * dy); if (l < 1e-6) return; double nx = -dy / l * w / 2, ny = dx / l * w / 2; Quad(x0 + nx, y0 + ny, x1 + nx, y1 + ny, x1 - nx, y1 - ny, x0 - nx, y0 - ny, r, g, b, false); }
        void Glow(double x, double y, double radius, float[] c, double a)
        {
            if (count == prims.Length) Array.Resize(ref prims, count * 2); x = ox + x * k; y = oy + y * k; radius *= k; if (radius < 0.5) return;
            prims[count++] = new Prim { T = 1, A0 = (float)x, B0 = (float)y, C0 = (float)radius, X0 = (float)(x - radius), X1 = (float)(x + radius), Y0 = (float)(y - radius), Y1 = (float)(y + radius), R = (int)(c[0] * a), G = (int)(c[1] * a), B = (int)(c[2] * a) };
        }

        struct Solid { public double Z, X, Y, S; public float R, G, B; public int G0; }
        readonly List<Solid> solids = new List<Solid>();
        double cyR, syR, cxR, sxR;
        void Rot(double x, double y, double z, out double a, out double b, out double c) { double q = x * cyR + z * syR, w = -x * syR + z * cyR; a = q; b = y * cxR - w * sxR; c = y * sxR + w * cxR; }
        const double F = 1150;
        void Project(double x, double y, double z, out double px, out double py) { double a, b, c; Rot(x, y, z, out a, out b, out c); double s = F / (F + c); px = cx + a * s; py = cy + b * s; }

        public void Tick(double dt)
        {
            if (ActualWidth < 10 || ActualHeight < 10) return;
            double dpi = 1; var src = PresentationSource.FromVisual(this); if (src != null) dpi = src.CompositionTarget.TransformToDevice.M11;
            double sc = dpi, area = ActualWidth * ActualHeight; if (area * sc * sc > 2.3e6) sc = Math.Sqrt(2.3e6 / area);
            int w = Math.Max(16, (int)(ActualWidth * sc)), h = Math.Max(16, (int)(ActualHeight * sc));
            if (bmp == null || w != W || h != H) { W = w; H = h; bmp = new WriteableBitmap(W, H, 96, 96, PixelFormats.Bgr32, null); buf = new int[W * H]; InvalidateVisual(); }
            double fit = Math.Min(ActualWidth / 1280, ActualHeight / 800); k = fit * W / ActualWidth; ox = (W - 1280 * k) / 2; oy = (H - 800 * k) / 2;
            Update(Still ? 0 : dt); Build(); Raster(); bmp.WritePixels(new Int32Rect(0, 0, W, H), buf, W * 4, 0);
        }
        protected override void OnRender(DrawingContext d) { if (bmp != null) d.DrawImage(bmp, new Rect(0, 0, ActualWidth, ActualHeight)); }
        static double Ease(double dt, double s) => 1 - Math.Exp(-dt * s);

        void Update(double dt)
        {
            time += dt; double e = Ease(dt, 3.5); cx += (tx - cx) * e; cy += (ty - cy) * e; e = Ease(dt, 3);
            if (fix != null) { ry += (fix[1] + Math.Sin(time * 0.6) * (View == "history" ? 0 : 0.16) + MouseDX * 0.2 - ry) * e; rx += (fix[0] + MouseDY * 0.1 - rx) * e; }
            else { ry += dt * (View == "scan" ? 0.16 : 0.1); rx += (-0.42 + MouseDY * 0.18 - rx) * e; }
            if (dt <= 0) return;
            Parallel.For(0, 8, q => { for (int i = q * Max / 8; i < (q + 1) * Max / 8; i++) { float f = (float)Ease(dt, lag[i]); for (int c = i * V, z = c + V; c < z; c++) P[c] += (Q[c] - P[c]) * f; } });
        }

        void Build()
        {
            count = 0; solids.Clear(); double a = ry + (fix != null ? 0 : MouseDX * 0.25); cyR = Math.Cos(a); syR = Math.Sin(a); cxR = Math.Cos(rx); sxR = Math.Sin(rx);
            var ax = new double[3][]; for (int d = 0; d < 3; d++) { double x, y, z; Rot(d == 0 ? 1 : 0, d == 1 ? 1 : 0, d == 2 ? 1 : 0, out x, out y, out z); ax[d] = new[] { x, y, z }; }
            var face = new double[3][]; var shade = new[] { 0.6, 1.0, 0.34 };
            for (int d = 0; d < 3; d++)
            {
                double s = ax[d][2] < 0 ? 1 : -1; var u = ax[(d + 1) % 3]; var v = ax[(d + 2) % 3]; var o = ax[d]; face[d] = new double[8]; int[] m = { 1, 1, -1, -1 }, n = { 1, -1, -1, 1 };
                for (int q = 0; q < 4; q++) { face[d][q * 2] = (o[0] * s + u[0] * m[q] + v[0] * n[q]) / 2; face[d][q * 2 + 1] = (o[1] * s + u[1] * m[q] + v[1] * n[q]) / 2; }
            }
            bool scan = View == "scan"; double half = unit * (side - 1) / 2 + unit * 0.7, plane = -half + 2 * half * Progress;
            for (int i = 0; i < Max; i++)
            {
                int b = i * V; double x, y, z; if (P[b + 6] < 0.3) continue;
                Rot(P[b], P[b + 1], P[b + 2], out x, out y, out z); x += P[b + 3]; y += P[b + 4]; z += P[b + 5]; if (z < -900) continue;
                double s = F / (F + z), px = cx + x * s, py = cy + y * s, al = P[b + 10], sz = P[b + 6] * s; float R = P[b + 7], G = P[b + 8], B = P[b + 9]; bool hot = al > 0.82 && Q[b + 10] > 0.82;
                if (scan && i < N)
                {
                    double d = cells[i][0] * unit / 2 - plane;
                    if (grp[i] >= 0 && d < unit * 0.6) { hot = true; var c = mem[i] == 0 ? Blue : mem[i] == 1 ? Orange : White; R = c[0]; G = c[1]; B = c[2]; sz *= 1.12; }
                    else if (Math.Abs(d) < unit * 0.63) { double e = 1 - Math.Abs(d) / (unit * 0.63); al = 0.1 + e * 0.26; R = (float)(150 + 100 * e); G = (float)(200 + 50 * e); B = 255; sz *= 1 + 0.15 * e; }
                    else if (d > 0) { al *= 0.42; sz *= 0.62; }
                }
                if (View == "updating") { if (gx[i] < Progress) { R = 225; G = 240; B = 255; al = 0.5; } else al *= 0.35; }
                if (hot) { solids.Add(new Solid { Z = z - mem[i] * 0.5, X = px, Y = py, S = sz, R = R, G = G, B = B }); continue; }
                al *= Math.Max(0.12, Math.Min(1.1, 1 - z / 620)); if (View == "results") al = Math.Min(al * 0.6 + 0.2, 0.5) * 0.8;
                for (int f = 0; f < 3; f++) { var q = face[f]; double t = al * shade[f]; Quad(px + q[0] * sz, py + q[1] * sz, px + q[2] * sz, py + q[3] * sz, px + q[4] * sz, py + q[5] * sz, px + q[6] * sz, py + q[7] * sz, R * t, G * t, B * t, false); }
            }
            if (scan && Progress < 1)
            {
                double e = half * 1.02; var c = new double[8]; double[] m = { -e, e, e, -e }, n = { -e, -e, e, e };
                for (int q = 0; q < 4; q++) Project(plane, m[q], n[q], out c[q * 2], out c[q * 2 + 1]);
                Quad(c[0], c[1], c[2], c[3], c[4], c[5], c[6], c[7], 11, 22, 31, false);
                for (int q = 0; q < 4; q++) { int o = (q + 1) % 4 * 2; foreach (var l in new[] { new[] { 14, 0.07 }, new[] { 6, 0.16 }, new[] { 2, 1.0 } }) Line(c[q * 2], c[q * 2 + 1], c[o], c[o + 1], l[0], 200 * l[1], 235 * l[1], 255 * l[1]); }
            }
            if (scan) foreach (var g in groups.Take(40)) for (int j = 0; j + 1 < g.Count && j < 4; j++) Beam(g[j], g[j + 1], plane, j);
            if (View == "confirm" || View == "done") for (int g = 0; g < Math.Min(6, pads.Count); g++)
            {
                double x = 830 + Pad(g); Quad(x, 598, x + 44, 613, x, 628, x - 44, 613, 20, 30, 41, false);
                Line(x, 598, x + 44, 613, 1.3, 140, 182, 220); Line(x + 44, 613, x, 628, 1.3, 140, 182, 220); Line(x, 628, x - 44, 613, 1.3, 140, 182, 220); Line(x - 44, 613, x, 598, 1.3, 140, 182, 220);
                if (View == "confirm") for (int q = 0; q < 8; q++) { double y = 545 + q * 8.4, v0 = 46 - q * 1.5, v1 = 46 - (q + 1) * 1.5, t = (q + 1) * 6; Quad(x - v0, y, x + v0, y, x + v1, y + 8.4, x - v1, y + 8.4, t * 0.63, t * 0.8, t, false); }
            }
            solids.Sort((p, q) => q.Z.CompareTo(p.Z));
            foreach (var s in solids)
            {
                var c = s.R > 240 && s.G < 200 ? Orange : s.R < 150 ? Blue : White; Glow(s.X, s.Y, s.S * (View == "history" ? 1.2 : 2.2), c, 0.75);
                for (int f = 0; f < 3; f++) { var q = face[f]; double t = 0.45 + shade[f] * 0.55, z = s.S; Quad(s.X + q[0] * z, s.Y + q[1] * z, s.X + q[2] * z, s.Y + q[3] * z, s.X + q[4] * z, s.Y + q[5] * z, s.X + q[6] * z, s.Y + q[7] * z, s.R * t, s.G * t, s.B * t, true); }
            }
        }
        void Beam(int i, int j, double plane, int n)
        {
            double u = unit / 2; var A = cells[i]; var B = cells[j]; if (A[0] * u - plane > unit * 0.6 || B[0] * u - plane > unit * 0.6) return;
            double mx = (A[0] + B[0]) / 4.0, my = (A[1] + B[1]) / 4.0, mz = (A[2] + B[2]) / 4.0, len = Math.Max(1, Math.Sqrt(mx * mx + my * my + mz * mz)), lift = 0.55 * (1.2 + 3 / len);
            double lx = 0, ly = 0; const int S = 20; double at = (time * 0.5 + n * 0.4) % 1;
            for (int q = 0; q <= S; q++)
            {
                double t = q / (double)S, o = 1 + Math.Sin(t * Math.PI) * lift, x, y; Project((A[0] + (B[0] - A[0]) * t) * u * o, (A[1] + (B[1] - A[1]) * t) * u * o, (A[2] + (B[2] - A[2]) * t) * u * o, out x, out y);
                if (q > 0) { double z0 = Math.Sin((t - 1.0 / S) * Math.PI) * 2.5, z1 = Math.Sin(t * Math.PI) * 2.5; Line(lx - z0, ly - z0, x - z1, y - z1, 2, 65, 156, 216); Line(lx + z0, ly + z0, x + z1, y + z1, 2, 216, 117, 52); Line(lx, ly, x, y, 1.4, 190, 205, 216); if (at >= t - 1.0 / S && at < t) Glow(x, y, 15, White, 1); }
                lx = x; ly = y;
            }
        }

        void Raster()
        {
            var lut = new int[1024][]; for (int i = 0; i < 1024; i++) { double t = i / 1023.0, u; double[] a = { 12, 26, 46 }, b = { 7, 13, 24 }, c = { 4, 6, 10 }; if (t < 0.45) u = t / 0.45; else { a = b; b = c; u = (t - 0.45) / 0.55; } lut[i] = new[] { (int)((a[0] + (b[0] - a[0]) * u) * 256), (int)((a[1] + (b[1] - a[1]) * u) * 256), (int)((a[2] + (b[2] - a[2]) * u) * 256) }; }
            double gcx = ox + cx * k, gcy = oy + cy * k, inv = 1023 / (760 * k); int bands = Math.Min(H, Environment.ProcessorCount * 3), np = count; var pr = prims;
            Parallel.For(0, bands, q =>
            {
                int y0 = q * H / bands, y1 = (q + 1) * H / bands;
                fixed (int* o = buf)
                {
                    for (int y = y0; y < y1; y++)
                    {
                        int* p = o + y * W; double dy = (y - gcy) * inv; dy *= dy; int dr = (y & 63) * 64;
                        for (int x = 0; x < W; x++) { double dx = (x - gcx) * inv; int i = (int)Math.Sqrt(dx * dx + dy); var c = lut[i > 1023 ? 1023 : i]; int n = dither[dr + (x & 63)]; p[x] = (c[0] + n) >> 8 << 16 | (c[1] + n) >> 8 << 8 | (c[2] + n) >> 8; }
                    }
                    for (int i = 0; i < np; i++) { if (pr[i].Y1 < y0 || pr[i].Y0 >= y1) continue; if (pr[i].T == 0) FillQuad(o, ref pr[i], y0, y1); else FillGlow(o, ref pr[i], y0, y1); }
                }
            });
        }
        static void Add(int* p, int r, int g, int b) { int c = *p; r += c >> 16 & 255; g += c >> 8 & 255; b += c & 255; if (r > 255) r = 255; if (g > 255) g = 255; if (b > 255) b = 255; *p = r << 16 | g << 8 | b; }
        static void Span(float a, float v, float lim, ref float l, ref float r) { if (a > 1e-5f) { float x = (lim - v) / a; if (x > l) l = x; } else if (a < -1e-5f) { float x = (lim - v) / a; if (x < r) r = x; } else if (v < lim) r = -1e9f; }
        void FillQuad(int* o, ref Prim p, int from, int to)
        {
            int y0 = Math.Max(from, (int)p.Y0), y1 = Math.Min(to - 1, (int)p.Y1); int full = p.R << 16 | p.G << 8 | p.B;
            for (int y = y0; y <= y1; y++)
            {
                float fy = y + 0.5f, v0 = p.B0 * fy + p.C0, v1 = p.B1 * fy + p.C1, v2 = p.B2 * fy + p.C2, v3 = p.B3 * fy + p.C3, l = Math.Max(0, p.X0), r = Math.Min(W, p.X1), il, ir;
                Span(p.A0, v0, -0.5f, ref l, ref r); Span(p.A1, v1, -0.5f, ref l, ref r); Span(p.A2, v2, -0.5f, ref l, ref r); Span(p.A3, v3, -0.5f, ref l, ref r); if (r <= l) continue;
                il = l; ir = r; Span(p.A0, v0, 0.5f, ref il, ref ir); Span(p.A1, v1, 0.5f, ref il, ref ir); Span(p.A2, v2, 0.5f, ref il, ref ir); Span(p.A3, v3, 0.5f, ref il, ref ir);
                int x0 = Math.Max(0, (int)Math.Floor(l - 0.5f)), x1 = Math.Min(W - 1, (int)Math.Ceiling(r - 0.5f)); int* q = o + y * W;
                for (int x = x0; x <= x1; x++)
                {
                    float fx = x + 0.5f;
                    if (fx >= il && fx <= ir) { if (p.Solid) q[x] = full; else Add(q + x, p.R, p.G, p.B); continue; }
                    float c = Math.Min(Math.Min(p.A0 * fx + v0, p.A1 * fx + v1), Math.Min(p.A2 * fx + v2, p.A3 * fx + v3)) + 0.5f; if (c <= 0) continue; if (c > 1) c = 1; int w = (int)(c * 256);
                    if (p.Solid) { int d = q[x], i = 256 - w; q[x] = ((d >> 16 & 255) * i + p.R * w) >> 8 << 16 | ((d >> 8 & 255) * i + p.G * w) >> 8 << 8 | ((d & 255) * i + p.B * w) >> 8; }
                    else Add(q + x, p.R * w >> 8, p.G * w >> 8, p.B * w >> 8);
                }
            }
        }
        void FillGlow(int* o, ref Prim p, int from, int to)
        {
            int y0 = Math.Max(from, (int)p.Y0), y1 = Math.Min(to - 1, (int)p.Y1), x0 = Math.Max(0, (int)p.X0), x1 = Math.Min(W - 1, (int)p.X1); float inv = 256f / (p.C0 * p.C0);
            for (int y = y0; y <= y1; y++)
            {
                float dy = y + 0.5f - p.B0; dy *= dy; int* q = o + y * W;
                for (int x = x0; x <= x1; x++) { float dx = x + 0.5f - p.A0, d = (dx * dx + dy) * inv; if (d >= 256) continue; float g = glow[(int)d]; Add(q + x, (int)(p.R * g), (int)(p.G * g), (int)(p.B * g)); }
            }
        }
    }
}
