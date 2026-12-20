using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using IO = System.IO;

namespace DuplicateOrganizer
{
    public class Line2 { public string Title { get; set; } public string Meta { get; set; } }

    public class SetVm : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        public DupSet Set; public HashSet<Item> Keep = new HashSet<Item>(); public Action Changed = delegate { };
        static readonly SemaphoreSlim gate = new SemaphoreSlim(2);
        bool include = true, asked; ImageSource thumb; public ImageSource[][] Pics; public int Page;
        public bool Include { get { return include; } set { include = value; Say("Include"); Changed(); } }
        public string Title => IO.Path.GetFileNameWithoutExtension(Set.Best.Path);
        public string Meta => Set.Items.Count + " copies" + (Set.Best.Quality == "" ? "" : ", best is " + Set.Best.Quality) + ", " + MainWindow.Nice(Set.Items.Sum(i => i.Size));
        public ImageSource Thumb
        {
            get
            {
                if (!asked) { asked = true; var it = Set.Best; Task.Run(async () => { await gate.WaitAsync(); try { thumb = Pictures.Frame(it, it.Dur * 0.35, 128); } finally { gate.Release(); } Say("Thumb"); }); }
                return thumb;
            }
        }
        public void Say(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        public List<Item> Moving(bool stay) => Include ? Set.Items.Where(i => !Keep.Contains(i) && !(stay && i == Set.Best)).ToList() : new List<Item>();
        // The best copy first, then up to two others.
        public List<Item> Shown { get { var x = Set.Extras.ToList(); var l = new List<Item> { Set.Best }; l.AddRange(x.Skip(Page * 2).Take(2)); return l; } }
        public int Pages => (Set.Items.Count - 1 + 1) / 2;
    }

    public class ExtraVm : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        static readonly SemaphoreSlim gate = new SemaphoreSlim(2); public static volatile bool Pause;
        public Extra E; public Action Changed = delegate { }; bool tick, asked; ImageSource thumb; public string Trouble;
        public bool Tick { get { return tick; } set { if (tick == value) return; tick = value; Say("Tick"); Changed(); } }
        public bool Risky => E.Safety == Safety.BestIsMissing || E.Safety == Safety.IsBest;
        public string Title => IO.Path.GetFileName(E.Path);
        public string Full => E.Path;
        public string BestFull => E.BestPath ?? "Organized by an older version, which did not write down the best copy";
        public string Size => MainWindow.Nice(E.Size);
        public string Meta => Trouble ?? (E.Safety == Safety.BestIsSafe ? "Best copy is safe: " + IO.Path.GetFileName(E.BestPath) : E.Safety == Safety.IsBest ? "This is the best copy of its set" : E.Safety == Safety.BestIsMissing ? "Best copy not found, so this may be your last one" : "In " + IO.Path.GetFileName(E.Set) + ". Check you still have another copy");
        public Brush Tone => Trouble != null || Risky ? MainWindow.Orange : MainWindow.Quiet;
        public ImageSource Thumb
        {
            get
            {
                if (!asked) { asked = true; var it = new Item { Path = E.Path, Kind = Engine.KindOf(E.Path) }; Task.Run(async () => { await gate.WaitAsync(); try { if (!Pause) thumb = Pictures.Frame(it, 3, 128); } finally { gate.Release(); } Say("Thumb"); }); }
                return thumb;
            }
        }
        public void Say(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }

    public partial class MainWindow : Window
    {
        readonly Settings set; readonly Memory memory; readonly History history;
        Dictionary<string, FrameworkElement> views; string view = "home", back = "results"; string root = "";
        Engine engine; ScanResult result; List<SetVm> vms = new List<SetVm>(); SetVm cur; Run lastRun; Release release; bool cancelUpdate, busy; int histPage, matches;
        readonly Stopwatch clock = Stopwatch.StartNew(); double lastFrame; bool filming;
        internal static readonly Brush Quiet = B("#9FB0C7"), Text = B("#EEF4FC"), Rule = B("#3896BEEB"), Orange = B("#FF9E5E");
        static Brush B(string c) { var b = (Brush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }
        Style S(string k) => (Style)Application.Current.FindResource(k);
        public static string Nice(long b) => b >= 1L << 30 ? (b / 1073741824.0).ToString("0.00") + " GB" : b >= 1 << 20 ? (b / 1048576.0).ToString(b >= 100 << 20 ? "0" : "0.0") + " MB" : Math.Max(1, b / 1024) + " KB";
        static string Many(int n, string one, string many) => n.ToString("N0") + " " + (n == 1 ? one : many);
        static string Clock(double s) { var t = TimeSpan.FromSeconds(s); return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"); }

        public MainWindow()
        {
            InitializeComponent(); Directory.CreateDirectory(Settings.Dir);
            set = Settings.Load(); memory = new Memory(IO.Path.Combine(Settings.Dir, "memory.bin")); history = new History(IO.Path.Combine(Settings.Dir, "history"));
            Engine.Ffmpeg = IO.Path.Combine(Settings.Dir, "ffmpeg.exe");
            views = new Dictionary<string, FrameworkElement> { { "home", vHome }, { "scan", vScan }, { "clean", vClean }, { "results", vResults }, { "skipped", vSkipped }, { "confirm", vConfirm }, { "done", vDone }, { "history", vHistory }, { "delete", vDelete }, { "settings", vSettings }, { "update", vUpdate }, { "updating", vUpdating } };
            path.Text = set.Folder; optSub.IsChecked = set.Subfolders; optVid.IsChecked = set.Videos;
            if (!File.Exists(Engine.Ffmpeg)) { optVid.IsChecked = false; optVid.IsEnabled = false; vidNote.Text = "Needs FFmpeg. Run the setup script again to add it."; }
            crystal.Still = !SystemParameters.ClientAreaAnimation; BuildSettings(); Go("home"); btnScan.IsEnabled = path.Text.Trim().Length > 0;
            MouseMove += (s, e) => { var p = e.GetPosition(this); crystal.MouseDX = p.X / ActualWidth - 0.5; crystal.MouseDY = p.Y / ActualHeight - 0.5; };
            DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !busy ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
            Drop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f == null || f.Length == 0 || busy) return; path.Text = Directory.Exists(f[0]) ? f[0] : IO.Path.GetDirectoryName(f[0]); Go("home"); };
            StateChanged += (s, e) => { Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0); AutomationProperties.SetName(btnMax, WindowState == WindowState.Maximized ? "Restore" : "Maximize"); };
            Closing += (s, e) => { if (view == "scan" && engine != null) engine.Stop = true; if (busy && view != "scan") e.Cancel = true; };
            CompositionTarget.Rendering += Frame;
            Loaded += (s, e) => { Updater.CleanUp(App.Exe); if (!filming) FixIcons(); if (set.AutoUpdate && !filming) CheckUpdate(false); };
        }

        static void FixIcons()
        {
            byte[] icon; using (var s = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream) using (var m = new MemoryStream()) { s.CopyTo(m); icon = m.ToArray(); }
            var t = new Thread(() => { try { Shortcuts.Repair(App.Exe, icon); } catch { } }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start();
        }

        // Runs only while the window can be seen, and slower while a scan needs the processor.
        void Frame(object s, EventArgs e)
        {
            if (filming || WindowState == WindowState.Minimized) return;
            double now = clock.Elapsed.TotalSeconds, gap = now - lastFrame, want = !IsActive ? (view == "scan" ? 0.2 : 0.5) : view == "scan" ? 1 / 30.0 : 0;
            if (gap < want - 0.004) return; lastFrame = now; double dt = Math.Min(0.05, gap); crystal.Tick(dt); tunnel.Tick(crystal.Still ? 1 : dt);
        }

        void Go(string v)
        {
            if (view == "delete" && v != "delete") { ExtraVm.Pause = true; crystal.Reset(result != null ? Math.Max(1, result.Files) : 1284); }
            view = v; foreach (var p in views) p.Value.Visibility = p.Key == v ? Visibility.Visible : Visibility.Collapsed;
            pads.Visibility = v == "confirm" || v == "done" ? Visibility.Visible : Visibility.Collapsed; tunnel.Show = v == "results" && cur != null;
            if (!crystal.Still && !filming) views[v].BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
            tabScan.IsChecked = v == "home" || v == "scan"; tabResults.IsChecked = v == "results" || v == "clean" || v == "skipped" || v == "confirm" || v == "done"; tabHistory.IsChecked = v == "history" || v == "delete"; tabSettings.IsChecked = v == "settings" || v == "update" || v == "updating";
            tabResults.IsEnabled = result != null; tabResults.Opacity = result != null ? 1 : 0.45; dock.IsEnabled = !busy; dock.Opacity = busy ? 0.4 : 1; crystal.Aim(v);
        }
        void GoHome(object s, RoutedEventArgs e) => Go("home");
        void GoResults(object s, RoutedEventArgs e) => Go(result == null ? "home" : vms.Count == 0 ? "clean" : "results");
        void TabScan(object s, RoutedEventArgs e) => Go(view == "scan" ? "scan" : "home");
        void TabResults(object s, RoutedEventArgs e) => GoResults(s, e);
        void TabHistory(object s, RoutedEventArgs e) { histPage = 0; ShowHistory(); Go("history"); }
        void TabSettings(object s, RoutedEventArgs e) { BuildSettings(); Go("settings"); }
        void Minimise(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Maximise(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void CloseMe(object s, RoutedEventArgs e) => Close();

        // ---------- choosing and scanning
        void Browse(object s, RoutedEventArgs e) { string p = FolderPicker.Pick(this, path.Text.Trim()); if (p != null) path.Text = p; }
        void PathChanged(object s, TextChangedEventArgs e) { if (btnScan != null) btnScan.IsEnabled = path.Text.Trim().Length > 0; if (homeError != null) homeError.Visibility = Visibility.Collapsed; }
        void PathKey(object s, KeyEventArgs e) { if (e.Key == Key.Enter && btnScan.IsEnabled) StartScan(s, e); }
        void Options(object s, RoutedEventArgs e) { set.Subfolders = optSub.IsChecked == true; set.Videos = optVid.IsChecked == true; set.Save(); }
        void StopScan(object s, RoutedEventArgs e) { if (engine != null) engine.Stop = true; stage.Text = "Stopping"; }
        async void StartScan(object s, RoutedEventArgs e) => await Scan();

        async Task Scan()
        {
            string r = path.Text.Trim().Trim('"');
            if (!Directory.Exists(r)) { homeError.Text = "That folder was not found. Check the spelling, or press Browse."; homeError.Visibility = Visibility.Visible; Go("home"); return; }
            root = IO.Path.GetFullPath(r); path.Text = root; set.Folder = root; set.Save(); history.Import(root);
            result = null; vms.Clear(); cur = null; matches = 0; busy = true; crystal.Progress = 0; crystal.Reset(1284); Progress(0, root, 0); nFiles.Text = "0"; nSets.Text = "0"; nowFile.Text = ""; scanText.Text = "The light passes through every file in " + root + ". Matches ignite behind it."; Go("scan");
            var en = engine = new Engine(set.Options(), memory);
            en.Report = (st, what, p) => Dispatcher.BeginInvoke((Action)(() => { if (engine == en && view == "scan") Progress(st, what, p); }));
            en.Listed = n => Dispatcher.BeginInvoke((Action)(() => { if (engine != en) return; nFiles.Text = n.ToString("N0"); crystal.Reset(Math.Max(1, n)); }));
            en.Matched = m => { var ids = m.Select(i => i.Index).ToList(); Dispatcher.BeginInvoke((Action)(() => { if (engine != en) return; crystal.Join(ids); nSets.Text = (++matches).ToString("N0"); })); };
            ScanResult res = null; Exception err = null;
            await Task.Run(() => { try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; res = en.Scan(root); } catch (Exception x) { err = x; } finally { Thread.CurrentThread.Priority = ThreadPriority.Normal; } });
            busy = false; engine = null;
            if (res == null) { if (!en.Stop && err != null) { homeError.Text = "The scan stopped: " + err.Message; homeError.Visibility = Visibility.Visible; } Go("home"); return; }
            if (!crystal.Still && !filming) { Progress(4, "", 100); await Task.Delay(700); }
            result = res; vms = res.Sets.Select(x => new SetVm { Set = x, Changed = Counts }).ToList(); ShowResults();
        }
        void Progress(int st, string what, double p)
        {
            crystal.Progress = p / 100; pct.Text = ((int)p).ToString(); nowFile.Text = what == "" ? "" : IO.Path.GetFileName(what.TrimEnd('\\'));
            if (engine == null || !engine.Stop) stage.Text = new[] { "Listing files", "Comparing file contents", "Reading video lengths", "Comparing video frames", "Finished" }[Math.Min(4, st)];
        }

        // ---------- results
        void ShowResults()
        {
            string sk = result.Skipped.Count == 0 ? "" : Many(result.Skipped.Count, "file was skipped", "files were skipped");
            skippedLink.Content = sk; skippedLink.Visibility = cleanSkipped.Visibility = sk == "" ? Visibility.Collapsed : Visibility.Visible; cleanSkipped.Content = sk;
            if (vms.Count == 0) { cleanText.Text = result.Files == 0 ? "There are no files in " + root + " to compare." : "All " + result.Files.ToString("N0") + " files in " + root + " are different. The crystal is whole."; Go("clean"); return; }
            list.ItemsSource = null; list.ItemsSource = vms; list.SelectedIndex = 0; Counts(); Go("results");
        }
        void Counts()
        {
            if (result == null) return; int n = vms.Sum(v => v.Moving(set.Stay).Count); long extra = vms.Sum(v => v.Set.Extras.Sum(i => i.Size));
            setsTitle.Text = Many(vms.Count, "set", "sets"); setsSub.Text = Nice(extra) + " in extra copies"; btnOrganize.Content = n == 0 ? "Nothing ticked" : "Organize " + Many(n, "file", "files"); btnOrganize.IsEnabled = n > 0;
        }
        void PickSet(object s, SelectionChangedEventArgs e) { var v = list.SelectedItem as SetVm; if (v == null) return; cur = v; tunnel.Reset(); slider.Value = 0; LoadPics(); Captions(); tunnel.Show = view == "results"; }
        CancellationTokenSource picWork = new CancellationTokenSource();
        void LoadPics()
        {
            picWork.Cancel(); picWork = new CancellationTokenSource(); var stop = picWork.Token; var v = cur; var shown = v.Shown; var times = v.Set.Times.ToList(); bool video = v.Set.IsVideo;
            if (!video) times = times.Take(6).ToList(); if (times.Count == 0) times.Add(0);
            var pics = shown.Select(i => new ImageSource[times.Count]).ToArray(); tunnel.Pics = pics; tunnel.Off = times.Select(t => v.Set.Off.Contains(t)).ToArray(); tunnel.InvalidateVisual();
            slider.SmallChange = slider.LargeChange = 1.0 / Math.Max(1, times.Count - 1); tTo.Text = video ? Clock(shown.Min(i => i.Dur)) : "End";
            Task.Run(() =>
            {
                for (int j = 0; j < times.Count; j++) for (int m = 0; m < shown.Count; m++)
                {
                    if (stop.IsCancellationRequested) return; var it = shown[m]; ImageSource p = video ? Pictures.Frame(it, times[j], 480) : j == 0 ? Pictures.Frame(it, 0, 480) : Pictures.Bytes(it, j / (double)(times.Count - 1), 480);
                    int a = m, b = j; Dispatcher.BeginInvoke((Action)(() => { if (stop.IsCancellationRequested) return; pics[a][b] = p; tunnel.InvalidateVisual(); }));
                }
            });
        }
        Button Small(string t, RoutedEventHandler h, double left = 0) { var b = new Button { Style = S("Plain"), Content = t, Margin = new Thickness(left, 0, 0, 0) }; b.Click += h; return b; }
        TextBlock T(string t, double size, Brush c, FontWeight w) => new TextBlock { Text = t, FontSize = size, Foreground = c, FontWeight = w, TextTrimming = TextTrimming.CharacterEllipsis };
        void Captions()
        {
            caps.Children.Clear(); if (cur == null) return; var v = cur; var shown = v.Shown; int n = shown.Count; bool fused = tunnel.Fuse; caps.Visibility = fused ? Visibility.Collapsed : Visibility.Visible; fusedNote.Visibility = fused ? Visibility.Visible : Visibility.Collapsed; btnFuse.Content = fused ? "Pull apart" : "Fuse copies";
            verdict.Text = v.Set.Identical ? "Every byte is the same" : v.Set.Hit + " of " + v.Set.Total + " frames match"; fuseText.Text = v.Set.Identical ? "These files are exact copies of each other." : v.Set.Off.Count == 0 ? "The copies sit exactly on top of each other. Nothing is left over." : "Orange marks show a moment that did not line up. Drag the time bar to see it.";
            double w = Tunnel.Width(n);
            for (int i = 0; i < n; i++)
            {
                var it = shown[i]; bool best = it == v.Set.Best; var p = new StackPanel { Width = w }; var head = new DockPanel();
                head.Children.Add(new Rectangle { Width = 8, Height = 8, Fill = new[] { B("#4DB8FF"), B("#FF8A3D"), Brushes.White }[Math.Min(2, i)], Margin = new Thickness(0, 0, 8, 0) }); var name = T(it.Name, 14, Text, FontWeights.SemiBold); name.ToolTip = it.Path; head.Children.Add(name); p.Children.Add(head);
                p.Children.Add(T((it.W > 0 ? it.Quality + ", " + it.W + " x " + it.H + ", " : "") + Nice(it.Size) + ", " + IO.Path.GetFileName(it.Folder), 13, Quiet, FontWeights.Normal));
                var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 30 };
                if (best) row.Children.Add(new Border { Background = (Brush)FindResource("Ice"), Padding = new Thickness(8, 1, 8, 2), VerticalAlignment = VerticalAlignment.Center, Child = T(set.Stay ? "Best copy, stays here" : "Best copy", 13, (Brush)FindResource("Ink"), FontWeights.SemiBold) });
                else { var c = new CheckBox { Style = S("Tick"), Content = "Move", IsChecked = !v.Keep.Contains(it) }; AutomationProperties.SetName(c, "Move " + it.Name); c.Click += (s, e) => { if (c.IsChecked == true) v.Keep.Remove(it); else v.Keep.Add(it); Counts(); }; row.Children.Add(c); row.Children.Add(Small("Make best", (s, e) => { v.Set.Best = it; v.Set.Items = new[] { it }.Concat(v.Set.Items.Where(x => x != it)).ToList(); v.Keep.Remove(it); v.Page = 0; v.Say("Title"); v.Say("Meta"); LoadPics(); Captions(); Counts(); }, 16)); }
                row.Children.Add(Small(it.Kind == Kind.Video ? "Play" : "Open", (s, e) => Open(it.Path), 16)); p.Children.Add(row); Canvas.SetLeft(p, Tunnel.Left(n, i)); Canvas.SetTop(p, 548); caps.Children.Add(p);
            }
            if (v.Pages > 1) { var m = Small("Next copies (" + (v.Page + 1) + " of " + v.Pages + ")", (s, e) => { v.Page = (v.Page + 1) % v.Pages; LoadPics(); Captions(); }); Canvas.SetLeft(m, Tunnel.Left(3, 0)); Canvas.SetTop(m, 628); caps.Children.Add(m); }
        }
        void Open(string p) { try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); } catch (Exception e) { MessageBox.Show(this, e.Message, Title); } }
        void Seek(object s, RoutedPropertyChangedEventArgs<double> e) { tunnel.Time = slider.Value; if (cur != null && cur.Set.IsVideo && cur.Set.Times.Count > 0) tFrom.Text = Clock(cur.Set.Times[(int)Math.Round(slider.Value * (cur.Set.Times.Count - 1))]); else tFrom.Text = "Start"; }
        void FuseCopies(object s, RoutedEventArgs e) { tunnel.Fuse = !tunnel.Fuse; Captions(); }
        void NotSame(object s, RoutedEventArgs e)
        {
            if (cur == null) return; int i = vms.IndexOf(cur); vms.RemoveAt(i); cur = null; tunnel.Pics = new ImageSource[0][]; list.ItemsSource = null;
            if (vms.Count == 0) { cleanText.Text = "You cleared the last set, so there is nothing left to organize."; Go("clean"); return; }
            list.ItemsSource = vms; list.SelectedIndex = Math.Min(i, vms.Count - 1); Counts();
        }
        void GoSkipped(object s, RoutedEventArgs e) { back = view; skTitle.Text = Many(result.Skipped.Count, "file", "files") + " stayed outside"; skList.ItemsSource = result.Skipped.Select(x => new Line2 { Title = IO.Path.GetFileName(x.Key.TrimEnd('\\')), Meta = x.Value }).ToList(); crystal.SetStray(result.Skipped.Count); Go("skipped"); }
        void BackFromSkipped(object s, RoutedEventArgs e) => Go(back);

        // ---------- organizing
        List<Job> Jobs() => vms.Select(v => new Job { Name = v.Set.Best.Name, Items = v.Moving(set.Stay), Best = v.Set.Best }).Where(j => j.Items.Count > 0).ToList();
        void Pads(List<SetVm> v)
        {
            crystal.SetGroups(v.Select(x => { var m = x.Moving(set.Stay); return x.Set.Items.Where(i => !m.Contains(i)).Concat(m).Select(i => i.Index); })); crystal.SetPads(v.Select(x => x.Moving(set.Stay).Count).ToList(), set.Stay); pads.Children.Clear();
            for (int i = 0; i < Math.Min(6, v.Count); i++)
            {
                var t = new StackPanel { Width = 128 }; var a = T(v[i].Title, 13, Text, FontWeights.SemiBold); a.TextAlignment = TextAlignment.Center; var b = T(Many(v[i].Moving(set.Stay).Count, "file", "files"), 13, Quiet, FontWeights.Normal); b.TextAlignment = TextAlignment.Center; t.Children.Add(a); t.Children.Add(b); Canvas.SetLeft(t, 490 + i * 136 - 64); Canvas.SetTop(t, 636); pads.Children.Add(t);
            }
            if (v.Count > 6) { var m = T("and " + Many(v.Count - 6, "more folder", "more folders"), 14, Quiet, FontWeights.Normal); Canvas.SetLeft(m, 430); Canvas.SetTop(m, 690); pads.Children.Add(m); }
        }
        void GoConfirm(object s, RoutedEventArgs e)
        {
            var v = vms.Where(x => x.Moving(set.Stay).Count > 0).ToList(); int n = v.Sum(x => x.Moving(set.Stay).Count);
            cfTitle.Text = "Pull " + Many(n, "file", "files") + " out into " + Many(v.Count, "folder", "folders") + "?"; cfText.Text = (set.Stay ? "The best copy of each set stays exactly where it is. The others go into " : "Each set goes into its own folder inside ") + IO.Path.Combine(root, "_Duplicates") + ". Nothing is deleted, and you can undo it."; btnMove.IsEnabled = true; Pads(v); Go("confirm");
        }
        async void MoveFiles(object s, RoutedEventArgs e) => await Organize();
        async Task Organize()
        {
            var jobs = Jobs(); btnMove.IsEnabled = false; busy = true; dock.IsEnabled = false; var errors = new List<string>(); int n = 0; Run run = null; Exception err = null; string outDir = IO.Path.Combine(root, "_Duplicates");
            await Task.Run(() => { try { run = history.Begin(root, outDir, result.Files, jobs.Count); n = Mover.Organize(run, jobs, errors); } catch (Exception x) { err = x; } });
            busy = false; if (err != null) errors.Add(err.Message); lastRun = run; result = null; vms = new List<SetVm>(); cur = null;
            doneTitle.Text = n > 0 ? "Sorted" : "Nothing moved"; doneText.Text = Many(n, "file is", "files are") + " now in " + Many(jobs.Count, "folder", "folders") + "." + (set.Stay ? " The best copy of each one is right where it was." : "") + (errors.Count > 0 ? "\n\n" + Many(errors.Count, "file was", "files were") + " left alone. " + errors[0] : "");
            btnUndoLast.IsEnabled = run != null && run.CanUndo; btnOpen.IsEnabled = btnClearLast.IsEnabled = n > 0; Go("done");
        }
        void OpenOut(object s, RoutedEventArgs e) { if (lastRun != null && Directory.Exists(lastRun.OutDir)) Open(lastRun.OutDir); }
        async Task<string> Undo(Run r)
        {
            busy = true; dock.IsEnabled = false; var errors = new List<string>(); int n = 0; await Task.Run(() => { try { n = Mover.Undo(r, errors); } catch (Exception x) { errors.Add(x.Message); } }); busy = false; result = null;
            return Many(n, "file is", "files are") + " back where " + (n == 1 ? "it" : "they") + " came from." + (errors.Count > 0 ? " " + Many(errors.Count, "file", "files") + " could not be moved: " + errors[0] : "");
        }
        async void UndoLast(object s, RoutedEventArgs e) { if (lastRun == null) return; btnUndoLast.IsEnabled = btnOpen.IsEnabled = btnClearLast.IsEnabled = false; string t = await Undo(lastRun); doneTitle.Text = "Put back"; doneText.Text = t; Pads(new List<SetVm>()); Go("done"); }

        // ---------- history
        void Newer(object s, RoutedEventArgs e) { histPage--; ShowHistory(); crystal.Aim("history"); }
        void Older(object s, RoutedEventArgs e) { histPage++; ShowHistory(); crystal.Aim("history"); }
        void ShowHistory()
        {
            var all = history.All().Where(r => r.Moves.Count > 0).ToList(); histPage = Math.Max(0, Math.Min(histPage, (all.Count - 1) / 4)); var page = all.Skip(histPage * 4).Take(4).ToList(); runs.Children.Clear();
            btnClearAll.Visibility = all.Any(r => r.CanUndo) ? Visibility.Visible : Visibility.Collapsed;
            noHistory.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed; newer.Visibility = older.Visibility = all.Count > 4 ? Visibility.Visible : Visibility.Collapsed; newer.IsEnabled = histPage > 0; older.IsEnabled = (histPage + 1) * 4 < all.Count;
            double top = Math.Sqrt(Math.Max(1, page.Count == 0 ? 1 : page.Max(r => Math.Max(r.Files, r.Moves.Count))));
            crystal.SetLayers(page.Select(r => new[] { (int)Math.Max(7, Math.Round(17 * Math.Sqrt(Math.Max(1, Math.Max(r.Files, r.Moves.Count))) / top)), r.Undone ? 0 : Math.Min(40, r.Moves.Count) }).ToList());
            for (int i = 0; i < page.Count; i++)
            {
                var r = page[i]; var g = new Grid { Width = 692, Height = 112 }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) }); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (i > 0) { var l = new Rectangle { Height = 1, Fill = Rule, VerticalAlignment = VerticalAlignment.Top }; Grid.SetColumnSpan(l, 3); g.Children.Add(l); }
                string day = r.When.Date == DateTime.Today ? "Today" : r.When.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : r.When.ToString("d MMMM"); var a = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) }; a.Children.Add(T(day + ", " + r.When.ToShortTimeString(), 15, Text, FontWeights.SemiBold)); var f = T(r.Folder, 13, Quiet, FontWeights.Normal); f.ToolTip = r.Folder; a.Children.Add(f); g.Children.Add(a);
                var b = T(r.Undone ? "Put back" : r.Deleted.Count >= r.Moves.Count ? Many(r.Moves.Count, "file", "files") + ", deleted" : Many(r.Moves.Count, "file", "files") + ", " + (r.Deleted.Count > 0 ? r.Deleted.Count + " deleted" : Many(r.Sets, "folder", "folders")), 15, r.Undone ? Quiet : Text, FontWeights.Normal); b.VerticalAlignment = VerticalAlignment.Center; b.TextWrapping = TextWrapping.Wrap; Grid.SetColumn(b, 1); g.Children.Add(b);
                if (r.CanUndo) { var u = new Button { Style = S("Ghost"), Content = "Undo", VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(u, 2); u.Click += async (s, e) => { u.IsEnabled = false; b.Text = await Undo(r); ShowHistory(); if (Mover_Left(r)) MessageBox.Show(this, b.Text, Title); Go("history"); }; g.Children.Add(u); }
                Canvas.SetLeft(g, 540); Canvas.SetTop(g, 168 + i * 112); runs.Children.Add(g);
            }
        }
        static bool Mover_Left(Run r) => !r.Undone;

        // ---------- force delete
        List<ExtraVm> extras = new List<ExtraVm>(); bool fromDone, closing;
        void ClearLast(object s, RoutedEventArgs e) { fromDone = true; OpenDelete(); }
        void ClearAll(object s, RoutedEventArgs e) { fromDone = false; OpenDelete(); }
        void LeaveDelete(object s, RoutedEventArgs e)
        {
            if (fromDone && lastRun != null && lastRun.CanUndo) { Go("done"); Pads(new List<SetVm>()); crystal.Aim("done"); } else { histPage = 0; ShowHistory(); Go("history"); }
        }
        void OpenDelete(string note = "")
        {
            ExtraVm.Pause = false; var list = Extra.In(fromDone && lastRun != null ? new List<Run> { lastRun } : history.All()); extras = list.Select(x => new ExtraVm { E = x, Changed = DeleteCounts }).ToList(); delList.ItemsSource = extras;
            delText.Text = extras.Count == 0 ? "The duplicates folder is empty." : "Tick what you want gone for good. These are the copies that were moved into your duplicates folder.";
            crystal.SetMarked(new bool[0]); crystal.Reset(Math.Max(1, extras.Count)); Ask(null, null, null, null); Go("delete"); DeleteCounts(); delNote.Text = note;
        }
        void DeleteCounts()
        {
            var t = extras.Where(x => x.Tick).ToList(); btnDelete.IsEnabled = t.Count > 0; btnDelete.Content = t.Count == 0 ? "Nothing ticked" : "Force delete " + Many(t.Count, "file", "files") + ", " + Nice(t.Sum(x => x.E.Size)); delAll.IsEnabled = extras.Count > 0; delAll.Content = t.Count > 0 ? "Untick all" : "Tick all"; delNote.Text = "";
            if (view == "delete") crystal.SetMarked(extras.Select(x => x.Tick).ToArray());
        }
        void TickAll(object s, RoutedEventArgs e)
        {
            bool on = !extras.Any(x => x.Tick); foreach (var x in extras) { x.Changed = delegate { }; x.Tick = on && !x.Risky; x.Changed = DeleteCounts; } DeleteCounts(); int left = extras.Count(x => x.Risky);
            if (on && left > 0) delNote.Text = Many(left, "file was", "files were") + " left unticked, because no better copy was found. Tick " + (left == 1 ? "it" : "them") + " yourself if you are sure.";
        }
        void DelKey(object s, KeyEventArgs e) { var x = delList.SelectedItem as ExtraVm; if (e.Key == Key.Space && x != null && delAsk.Visibility != Visibility.Visible) { x.Tick = !x.Tick; e.Handled = true; } }
        void Ask(string question, string warn, string yes, string no)
        {
            bool on = question != null; delAsk.Visibility = on ? Visibility.Visible : Visibility.Collapsed; delPick.Visibility = on ? Visibility.Collapsed : Visibility.Visible; delList.IsEnabled = delAll.IsEnabled = !on; if (!on) { closing = false; return; }
            delQuestion.Text = question; delWarn.Text = warn; delYes.Content = yes; delNo.Content = no; delYes.IsEnabled = delNo.IsEnabled = delBack.IsEnabled = true;
        }
        void AskDelete(object s, RoutedEventArgs e)
        {
            var t = extras.Where(x => x.Tick).ToList(); if (t.Count == 0) return; int risky = t.Count(x => x.Risky), unsure = t.Count(x => x.E.Safety == Safety.Unknown); closing = false;
            Ask("Delete " + Many(t.Count, "file", "files") + " forever?", "This frees " + Nice(t.Sum(x => x.E.Size)) + ". Deleted files skip the Recycle Bin, and Undo cannot bring them back." + (risky > 0 ? " " + Many(risky, "file has", "files have") + " no better copy that the app can find." : "") + (unsure > 0 ? " For " + Many(unsure, "file", "files") + ", the app cannot tell if you still have another copy." : ""), "Force delete", "Keep them");
            delNo.Focus();
        }
        void DeleteNo(object s, RoutedEventArgs e) { if (closing) OpenDelete("The open files were left alone."); else { Ask(null, null, null, null); DeleteCounts(); } }
        async void DeleteYes(object s, RoutedEventArgs e) => await DeleteTicked(closing);
        async Task DeleteTicked(bool closePrograms)
        {
            var t = extras.Where(x => x.Tick).ToList(); delYes.IsEnabled = delNo.IsEnabled = delBack.IsEnabled = false; busy = true; dock.IsEnabled = false; ExtraVm.Pause = true; delQuestion.Text = "Deleting"; delWarn.Text = ""; crystal.Burst();
            var left = new List<KeyValuePair<ExtraVm, Outcome>>(); int n = 0; long freed = 0;
            await Task.Run(() => { foreach (var x in t) { Outcome o; try { o = Force.Delete(x.E.Run, x.E.Path, closePrograms); } catch (Exception z) { o = new Outcome { Problem = z.Message }; } if (o.Deleted) { n++; freed += x.E.Size; } else left.Add(new KeyValuePair<ExtraVm, Outcome>(x, o)); } });
            if (!crystal.Still && !filming) await Task.Delay(500); busy = false; dock.IsEnabled = true; delBack.IsEnabled = true;
            if (lastRun != null) { var now = history.All().FirstOrDefault(r => r.File == lastRun.File); if (now != null) lastRun = now; btnUndoLast.IsEnabled = btnOpen.IsEnabled = btnClearLast.IsEnabled = lastRun.CanUndo; }
            string done = n == 0 ? "" : Many(n, "file", "files") + " deleted, " + Nice(freed) + " freed.";
            OpenDelete(done); if (left.Count == 0) return;
            foreach (var p in left) { var v = extras.FirstOrDefault(x => x.E.Path == p.Key.E.Path); if (v == null) continue; v.Trouble = p.Value.Holders.Count > 0 ? "Open in " + string.Join(", ", p.Value.Holders.Select(h => h.Name).Distinct()) : "Not deleted: " + p.Value.Problem; v.Tick = true; v.Say("Meta"); v.Say("Tone"); }
            var open = left.SelectMany(p => p.Value.Holders).Where(h => h.CanClose).Select(h => h.Name).Distinct().ToList();
            if (open.Count > 0 && !closePrograms)
            {
                foreach (var v in extras) if (v.Tick && !left.Any(p => p.Key.E.Path == v.E.Path && p.Value.Holders.Any(h => h.CanClose))) v.Tick = false;
                Ask(Many(extras.Count(x => x.Tick), "file is", "files are") + " open in " + string.Join(" and ", open) + ". Close it and delete?", (done == "" ? "" : done + " ") + "Anything you have not saved in that program will be lost.", "Close and delete", "Leave them"); closing = true; delNo.Focus();
            }
            else delNote.Text = (done == "" ? "" : done + " ") + Many(left.Count, "file", "files") + " could not be deleted. The reason is shown under each one.";
        }

        // ---------- settings
        void Row(string t, string d, FrameworkElement c)
        {
            var g = new Grid { Height = 68 }; g.Children.Add(new Rectangle { Height = 1, Fill = Rule, VerticalAlignment = VerticalAlignment.Top }); var a = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; a.Children.Add(T(t, 15, Text, FontWeights.Medium)); a.Children.Add(T(d, 13, Quiet, FontWeights.Normal)); g.Children.Add(a); c.HorizontalAlignment = HorizontalAlignment.Right; c.VerticalAlignment = VerticalAlignment.Center; g.Children.Add(c); rows.Children.Add(g);
        }
        FrameworkElement Choice(string name, int now, Action<int> pick, params string[] o)
        {
            var g = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Width = 340 }; for (int i = 0; i < o.Length; i++) { int k = i; var r = new RadioButton { Style = S("Seg"), GroupName = name, Content = o[i], IsChecked = i == now }; AutomationProperties.SetName(r, name + ": " + o[i]); r.Checked += (s, e) => { pick(k); set.Save(); }; g.Children.Add(r); }
            return new Border { BorderBrush = (Brush)FindResource("Edge"), BorderThickness = new Thickness(1), Child = g };
        }
        void BuildSettings()
        {
            rows.Children.Clear();
            Row("Best copy", "Best quality picks 4K over 1080p, and 1080p over 480p", Choice("Best copy", set.Best, i => { set.Best = i; foreach (var v in vms) { v.Set.Rank((BestRule)i); v.Page = 0; v.Say("Title"); v.Say("Meta"); } if (cur != null) { LoadPics(); Captions(); Counts(); } }, "Best quality", "Largest file", "Oldest file"));
            Row("When organizing", "Where the best copy of each set ends up", Choice("When organizing", set.Stay ? 0 : 1, i => { set.Stay = i == 0; Counts(); Captions(); }, "Best copy stays", "Move all together"));
            Row("How alike frames must be", "Loose finds more, but check the results", Choice("How alike frames must be", set.Strictness, i => set.Strictness = i, "Strict", "Normal", "Loose"));
            Row("How hard to work", "Gentle is slowest, and barely noticeable while you do other things", Choice("How hard to work", set.Power, i => set.Power = i, "Gentle", "Balanced", "Full speed"));
            var c = new CheckBox { Style = S("Switch"), IsChecked = set.AutoUpdate }; AutomationProperties.SetName(c, "Check for updates when the app opens"); c.Click += (s, e) => { set.AutoUpdate = c.IsChecked == true; set.Save(); }; Row("Check for updates when the app opens", "You choose when to install", c);
            var b = new Button { Style = S("Ghost"), Content = "Check now", Width = 170 }; b.Click += (s, e) => CheckUpdate(true); var q = new StackPanel { Orientation = Orientation.Horizontal }; var m = Small("Forget remembered files", (s, e) => { memory.Clear(); ((Button)s).Content = "Forgotten"; ((Button)s).IsEnabled = false; }); m.VerticalAlignment = VerticalAlignment.Center; m.Margin = new Thickness(0, 0, 24, 0); m.ToolTip = "The app remembers files it has checked, so the next scan is faster. This clears that memory."; q.Children.Add(m); q.Children.Add(b); versionRow = null; Row("Version " + App.Version, "Updates come from GitHub", q); versionRow = (TextBlock)((StackPanel)((Grid)rows.Children[rows.Children.Count - 1]).Children[1]).Children[1];
        }
        TextBlock versionRow;

        // ---------- updates
        async void CheckUpdate(bool asked)
        {
            if (asked && versionRow != null) versionRow.Text = "Checking"; string err = null; Release r = null; var v = App.Version;
            await Task.Run(() => { try { r = Updater.Check(v); } catch (Exception e) { err = e.Message; } });
            release = r; bool show = r != null && (asked || r.Version.ToString() != set.Skip); upBadge.Content = r == null ? "" : r.Version + " is ready"; upBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!asked) return; if (r != null) GoUpdate(null, null); else if (versionRow != null) versionRow.Text = err == null ? "You have the newest version" : "Could not check: " + err;
        }
        void GoUpdate(object s, RoutedEventArgs e)
        {
            if (release == null || busy) return; crystal.SetVersion(release.Version.ToString()); upTitle.Text = "A new version has formed"; upText.Text = "You have " + App.Version + ". Version " + release.Version + " is ready, and the app restarts once to finish."; upNotes.Children.Clear();
            foreach (string n in release.Notes) { upNotes.Children.Add(new Rectangle { Height = 1, Fill = Rule }); var t = T(n, 14, Text, FontWeights.Normal); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 11, 0, 11); upNotes.Children.Add(t); }
            btnUpdate.IsEnabled = true; Go("update");
        }
        void SkipVersion(object s, RoutedEventArgs e) { set.Skip = release.Version.ToString(); set.Save(); upBadge.Visibility = Visibility.Collapsed; Go("home"); }
        void CancelUpdate(object s, RoutedEventArgs e) => cancelUpdate = true;
        async void InstallUpdate(object s, RoutedEventArgs e)
        {
            cancelUpdate = false; busy = true; btnCancelUp.IsEnabled = true; Action<double, string> show = (p, t) => { crystal.Progress = p; upPct.Text = ((int)(p * 100)).ToString(); upStage.Text = t; }; show(0, "Downloading"); Go("updating"); string err = null; bool ok = false; var r = release;
            await Task.Run(() => { try { string f = Updater.Download(r, Settings.Dir, p => Dispatcher.BeginInvoke((Action)(() => show(p * 0.8, p < 1 ? "Downloading" : "Checking the download is genuine"))), () => cancelUpdate); Dispatcher.Invoke(() => { btnCancelUp.IsEnabled = false; show(0.9, "Opening the new version"); }); ok = Updater.Apply(App.Exe, f); } catch (OperationCanceledException) { err = ""; } catch (Exception x) { err = x.Message; } });
            busy = false; if (ok) { Application.Current.Shutdown(); return; }
            upTitle.Text = err == "" ? "Update cancelled" : "The update did not work"; upText.Text = (err == "" ? "Nothing was changed." : err ?? "The new version did not open, so this one was put back.") + " You still have version " + App.Version + "."; crystal.SetVersion(App.Version.ToString()); upNotes.Children.Clear(); Go("update");
        }

        // ---------- pictures of every screen, for the automatic checks
        public void Film(string dir, string folder)
        {
            filming = true; Directory.CreateDirectory(dir); Width = 1280; Height = 800; Left = Top = 0; WindowStartupLocation = WindowStartupLocation.Manual; crystal.Still = false;
            Action<string, double> snap = (name, secs) =>
            {
                UpdateLayout(); Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); for (double t = 0; t < secs; t += 0.04) { crystal.Tick(0.04); } for (int i = 0; i < 60; i++) tunnel.Tick(0.05); tunnel.Settle(); UpdateLayout();
                Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); var b = new RenderTargetBitmap((int)Root.ActualWidth, (int)Root.ActualHeight, 96, 96, PixelFormats.Pbgra32); b.Render(Root); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(IO.Path.Combine(dir, name + ".png"))) e.Save(f); Console.WriteLine("shot " + name);
            };
            Loaded += async (s, e) =>
            {
                await Task.Delay(300); var sw = Stopwatch.StartNew(); for (int i = 0; i < 60; i++) crystal.Tick(0.016); Console.WriteLine("crystal frame " + sw.ElapsedMilliseconds / 60.0 + " ms at " + (int)crystal.ActualWidth + "x" + (int)crystal.ActualHeight);
                path.Text = folder; snap("01-home", 4); var scan = Scan(); bool took = false;
                while (!scan.IsCompleted) { if (!took && crystal.Progress > 0.6 && matches > 1) { took = true; snap("02-scan", 3); } await Task.Delay(15); }
                await scan; if (!took) { Go("scan"); Progress(3, "", 70); snap("02-scan", 3); Go("results"); }   // a very quick scan can finish before its picture
                for (int i = 0; i < 400 && tunnel.Pics.Any(p => p.Any(q => q == null)); i++) await Task.Delay(50); list.SelectedIndex = vms.FindIndex(v => v.Set.Items.Count > 2); await Task.Delay(200); for (int i = 0; i < 600 && tunnel.Pics.Any(p => p.Any(q => q == null)); i++) await Task.Delay(50);
                slider.Value = 0.2; snap("03-results", 4); slider.Value = 0.5; FuseCopies(null, null); snap("04-fused", 1); FuseCopies(null, null); list.SelectedIndex = vms.FindIndex(v => !v.Set.IsVideo); await Task.Delay(800); snap("05-files", 1); GoSkipped(null, null); snap("06-skipped", 4); Go("results"); GoConfirm(null, null); snap("07-confirm", 4); await Organize(); snap("08-done", 4); ClearLast(null, null); TickAll(null, null); await Task.Delay(2500); snap("08b-delete", 4); AskDelete(null, null); snap("08c-ask", 1); DeleteNo(null, null);
                var one = extras.First(x => x.E.Set.EndsWith("holiday final")); foreach (var x in extras) x.Tick = x == one; await DeleteTicked(false); snap("08d-deleted", 3); Console.WriteLine("deleted: " + delNote.Text + " best still there: " + extras.Count(x => x.E.Safety == Safety.BestIsSafe) + " of " + extras.Count);
                histPage = 0; ShowHistory(); Go("history"); snap("09-history", 5); string undone = await Undo(history.All().First()); Console.WriteLine("undo: " + undone); BuildSettings(); Go("settings"); snap("10-settings", 4);
                release = new Release { Version = new Version(2, 1, 0), Notes = new List<string> { "Example note one", "Example note two" } }; GoUpdate(null, null); snap("11-update", 5); crystal.Progress = 0.62; upPct.Text = "62"; upStage.Text = "Downloading"; Go("updating"); snap("12-updating", 3); result = new ScanResult { Files = 412 }; cleanText.Text = "All 412 files in this folder are different. The crystal is whole."; Go("clean"); snap("13-clean", 4);
                Console.WriteLine("filmed"); Environment.Exit(0);
            };
        }
    }
}
