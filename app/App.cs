// Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
// BrainUp: the window (MainWindow.xaml, loaded at startup) and what it does.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace BrainUp {

public static class App {
    public static string DataDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrainUp");
    static Mutex mutex;
    static EventWaitHandle adminMark;   // exists while the open BrainUp is elevated

    [STAThread]
    static int Main(string[] args) {
        // LibreHardwareMonitorLib and HidSharp are embedded in the exe: load them from the resources.
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            string file = new AssemblyName(e.Name).Name + ".dll";
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(file)) {
                if (st == null) return null;
                var buf = new byte[st.Length]; st.Read(buf, 0, buf.Length); return Assembly.Load(buf);
            }
        };
        AppDomain.CurrentDomain.ProcessExit += (s, e) => Lhm.Close();   // unloads the sensor driver
        bool capture = args.Contains("--capture");
        // Screenshots: a separate data folder, with demo sessions.
        if (capture) { DataDir = System.IO.Path.Combine(args[Array.IndexOf(args, "--capture") + 1], "data"); Directory.CreateDirectory(DataDir); SelfTest.DemoHistory(); }
        if (!capture) {   // the app used to be called GameBoost: carry over its settings and history
            string old = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameBoost");
            if (!Directory.Exists(DataDir) && Directory.Exists(old)) {
                Directory.CreateDirectory(DataDir);
                foreach (string f in Directory.GetFiles(old)) { try { File.Copy(f, System.IO.Path.Combine(DataDir, System.IO.Path.GetFileName(f))); } catch { } }
            }
        }
        Directory.CreateDirectory(DataDir);
        if (args.Contains("--selftest")) return SelfTest.Run();
        if (args.Contains("--boosttest")) return SelfTest.Boost();
        if (args.Contains("--iatest")) return SelfTest.IA();
        if (args.Contains("--dnstest")) return SelfTest.Dns();
        if (args.Contains("--splashtest")) return Splash.Test(args[Array.IndexOf(args, "--splashtest") + 1]);
        if (args.Contains("--brainshot")) { Splash.Snapshot(args[Array.IndexOf(args, "--brainshot") + 1], 4); return 0; }

        bool first, solo = args.Contains("--solo");   // --solo: test launch, alongside the open BrainUp
        // Before the mutex: a normal launch can't open the one held by an elevated BrainUp. --elevated: came from the task, never hand over again.
        if (!solo && !capture && !Sys.IsAdmin && !args.Contains("--elevated") && AdminTask.Launch()) return 0;
        mutex = new Mutex(!solo, solo ? "GameBoost.App.Solo" : "GameBoost.App.Instance", out first);
        if (solo) { capture = false; first = true; }
        if (!first && args.Contains("--relaunch")) {
            try { first = mutex.WaitOne(8000); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first && !capture && (OlderRunning() || (Sys.IsAdmin && !AdminRunning()))) {
            // An older version, or one without administrator rights, is still running: ask it to close (it restores everything), then take its place.
            try { EventWaitHandle.OpenExisting("GameBoost.App.Quit").Set(); } catch { }
            try { first = mutex.WaitOne(10000); } catch (AbandonedMutexException) { first = true; }
            if (!first) {   // too old to close on its own
                MessageBox.Show("Another BrainUp is still open.\n\nQuit it (right-click its icon near the clock, then Quit), then relaunch BrainUp.",
                                "BrainUp", MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }
        }
        if (!first && !capture) {
            // BrainUp is already running (maybe hidden near the clock): ask it to show itself.
            try { EventWaitHandle.OpenExisting("GameBoost.App.Show").Set(); } catch { }
            return 0;
        }

        if (!solo && !capture && Sys.IsAdmin) {
            adminMark = new EventWaitHandle(false, EventResetMode.ManualReset, "GameBoost.App.Admin");
            AdminTask.Install();
        }
        if (!capture && !args.Contains("--tray")) Splash.Start();   // the brain in digits, while the app gets ready
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // The UI is created before app.Run(): without this, the "await"s would resume off the window thread.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var ui = new MainUi(args);
        app.DispatcherUnhandledException += (s, e) => { ui.Log("Error: " + e.Exception.Message, 2); e.Handled = true; };
        if (solo) {   // test: reopen the app after 6 s (the brain must replay), then quit it
            int n = 0; var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            timer.Tick += (s, e) => { if (++n == 1) ui.TestReopen(); else ui.Quit(); }; timer.Start();
        }
        else if (!capture) {
            var show = new EventWaitHandle(false, EventResetMode.AutoReset, "GameBoost.App.Show");
            var t = new Thread(() => { while (true) { show.WaitOne(); app.Dispatcher.BeginInvoke(new Action(ui.ShowWindow)); } });
            t.IsBackground = true; t.Start();
            var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "GameBoost.App.Quit");   // a newer version takes over
            var q = new Thread(() => { quit.WaitOne(); app.Dispatcher.BeginInvoke(new Action(ui.Quit)); });
            q.IsBackground = true; q.Start();
        }
        app.Run();
        GC.KeepAlive(mutex);
        return 0;
    }

    public static void ReleaseInstance() { try { mutex.ReleaseMutex(); } catch { } }

    static bool AdminRunning() { try { using (EventWaitHandle.OpenExisting("GameBoost.App.Admin")) return true; } catch { return false; } }

    // True if the already-open BrainUp comes from an .exe older than this one (after a rebuild or an update).
    static bool OlderRunning() {
        try {
            int me = Process.GetCurrentProcess().Id; DateTime mine = File.GetLastWriteTimeUtc(Sys.ExePath);
            foreach (var p in Process.GetProcessesByName("BrainUp").Concat(Process.GetProcessesByName("GameBoost"))) {   // GameBoost: the old name
                using (p) {
                    if (p.Id == me) continue;
                    string path = Sys.ProcessPath(p.Id);
                    if (path != null && File.Exists(path) && File.GetLastWriteTimeUtc(path) < mine.AddSeconds(-2)) return true;
                }
            }
        } catch { }
        return false;
    }
}

// Small inline chart. Negative values are lost packets (red mark).
public class Spark : FrameworkElement {
    public int Keep = 60;
    public double Max;   // 0: automatic scale
    public Color Stroke = Color.FromRgb(0xF0, 0xB2, 0x4A);
    readonly List<double> values = new List<double>();

    public void Push(double v) { values.Add(v); if (values.Count > Keep) values.RemoveAt(0); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc) {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x2E, 0x25, 0x1E)), 1), new Point(0, h - .5), new Point(w, h - .5));
        if (values.Count < 2 || w <= 0) return;
        var ok = values.Where(v => v >= 0).ToList();
        double max = Max > 0 ? Max : Math.Max(10, (ok.Count > 0 ? ok.Max() : 1) * 1.25);
        Func<int, double> X = i => w * (i + Keep - values.Count) / (Keep - 1);
        Func<double, double> Y = v => h - 2 - (h - 4) * Math.Min(1, v / max);

        var loss = new Pen(new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x5A)), 2);
        var line = new StreamGeometry(); var area = new StreamGeometry();
        using (StreamGeometryContext l = line.Open(), a = area.Open()) {
            bool open = false; double startX = 0, lastX = 0;
            for (int i = 0; i < values.Count; i++) {
                if (values[i] < 0) { dc.DrawLine(loss, new Point(X(i), 0), new Point(X(i), h)); continue; }
                var p = new Point(X(i), Y(values[i]));
                if (!open) { l.BeginFigure(p, false, false); a.BeginFigure(new Point(p.X, h), true, true); a.LineTo(p, false, false); startX = p.X; open = true; }
                else { l.LineTo(p, true, true); a.LineTo(p, false, false); }
                lastX = p.X;
            }
            if (open) a.LineTo(new Point(lastX, h), false, false);
        }
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x30, Stroke.R, Stroke.G, Stroke.B)), null, area);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Stroke), 1.6) { LineJoin = PenLineJoin.Round }, line);
    }
}

// The breakdown of the PC score: one branch per area, the further it reaches the better.
public class Radar : FrameworkElement {
    List<ScorePart> parts = new List<ScorePart>();
    public void Set(List<ScorePart> p) { parts = p; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc) {
        double w = ActualWidth, h = ActualHeight; int n = parts.Count;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (n < 3 || w <= 0) return;
        var c = new Point(w / 2, h / 2 + 4); double r = Math.Min(w / 2 - 74, h / 2 - 34);
        Func<int, double, Point> P = (i, f) => { double a = -Math.PI / 2 + 2 * Math.PI * i / n; return new Point(c.X + Math.Cos(a) * r * f, c.Y + Math.Sin(a) * r * f); };
        Func<double[], StreamGeometry> poly = f => {
            var g = new StreamGeometry();
            using (var x = g.Open()) { x.BeginFigure(P(0, f[0]), true, true); for (int i = 1; i < n; i++) x.LineTo(P(i, f[i]), true, true); }
            return g;
        };
        var gridPen = new Pen(new SolidColorBrush(Color.FromRgb(0x2E, 0x25, 0x1E)), 1);
        for (int ring = 1; ring <= 4; ring++) dc.DrawGeometry(null, gridPen, poly(Enumerable.Repeat(ring / 4.0, n).ToArray()));
        for (int i = 0; i < n; i++) dc.DrawLine(gridPen, c, P(i, 1));

        var amber = Color.FromRgb(0xF0, 0xB2, 0x4A);
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x38, amber.R, amber.G, amber.B)), new Pen(new SolidColorBrush(amber), 1.8) { LineJoin = PenLineJoin.Round },
                        poly(parts.Select(p => Math.Max(0.04, p.Value / 100.0)).ToArray()));

        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface("Segoe UI"); var text = new SolidColorBrush(Color.FromRgb(0xE8, 0xDD, 0xD0)); var low = new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x5A));
        var ash = new SolidColorBrush(Color.FromRgb(0xA3, 0x97, 0x89));
        for (int i = 0; i < n; i++) {
            var pt = P(i, Math.Max(0.04, parts[i].Value / 100.0));
            dc.DrawEllipse(parts[i].Value < 60 ? low : new SolidColorBrush(amber), null, pt, 3.5, 3.5);
            var name = new FormattedText(parts[i].Name, Sys.Fr, FlowDirection.LeftToRight, face, 12.5, text, dip);
            var val = new FormattedText(parts[i].Value.ToString(), Sys.Fr, FlowDirection.LeftToRight, face, 12, parts[i].Value < 60 ? low : ash, dip);
            var lp = P(i, 1.13); double cos = (lp.X - c.X) / (r * 1.13);
            double bw = Math.Max(name.Width, val.Width), x0 = cos > 0.25 ? lp.X : cos < -0.25 ? lp.X - bw : lp.X - bw / 2;
            double y0 = lp.Y - (name.Height + val.Height) / 2 + (lp.Y < c.Y - r * 0.9 ? -8 : lp.Y > c.Y + r * 0.9 ? 8 : 0);
            dc.DrawText(name, new Point(x0 + (bw - name.Width) / 2, y0));
            dc.DrawText(val, new Point(x0 + (bw - val.Width) / 2, y0 + name.Height));
        }
    }
}

public class MainUi {
    static readonly Brush Ash = Hex("#A39789"), Ok = Hex("#9FD1A9"), Warn = Hex("#F0B24A"), Text = Hex("#E8DDD0"), Rule = Hex("#2E251E");
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly Window win;
    readonly Settings settings = Settings.Load();
    readonly Booster booster = new Booster();      // boost of the current game
    readonly Booster pcBooster = new Booster();    // boost of the whole PC
    readonly Ping pinger = new Ping();
    readonly bool capture; readonly string captureDir;
    readonly Spark cpuSpark, ramSpark, pingSpark, netSpark;

    Process game; DateTime gameStart; List<int> samples = new List<int>(); DateTime lastAlert = DateTime.MinValue;
    long lastIdle, lastKernel, lastUser; int tick; bool pinging, analyzing, quitting, trayHinted, driveHintShown, latencyBusy, pendingReset;
    DateTime pcBoostStart;
    long binBytes;
    WinForms.NotifyIcon tray;
    readonly List<int> recentPings = new List<int>();      // for the network score
    readonly ProcWatch procs = new ProcWatch(); bool sampling, scoring, cleaningScan;
    readonly List<CleanTarget> cleanTargets = Cleaner.All();
    readonly Dictionary<string, bool> cleanPick = new Dictionary<string, bool>();
    static readonly string[] Pages = { "Home", "IA", "Net", "Proc", "Clean", "Startup", "Windows", "History", "Settings" };

    static Brush Hex(string c) { var b = (Brush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }
    T F<T>(string name) where T : class { return win.FindName(name) as T; }
    TextBlock Tb(string name) { return F<TextBlock>(name); }

    public MainUi(string[] args) {
        int ci = Array.IndexOf(args, "--capture");
        capture = ci >= 0; if (capture) captureDir = args[ci + 1];

        var asm = Assembly.GetExecutingAssembly();
        using (var s = asm.GetManifestResourceStream("MainWindow.xaml")) win = (Window)XamlReader.Load(s);
        var logo = new BitmapImage();
        using (var s = asm.GetManifestResourceStream("logo.png")) {
            logo.BeginInit(); logo.CacheOption = BitmapCacheOption.OnLoad; logo.StreamSource = s; logo.EndInit();
        }
        F<Image>("Logo").Source = logo; win.Icon = logo;

        cpuSpark = F<Spark>("CpuSpark"); cpuSpark.Max = 100;
        ramSpark = F<Spark>("RamSpark"); ramSpark.Max = 100;
        pingSpark = F<Spark>("PingSpark"); pingSpark.Keep = 30;
        netSpark = F<Spark>("NetSpark");

        WireNav(); WireSettings(); WireTools();
        win.SourceInitialized += (s, e) => { int on = 1; Native.DwmSetWindowAttribute(new WindowInteropHelper(win).Handle, 20, ref on, 4); };   // dark title bar
        win.Closing += OnClosing;
        Application.Current.SessionEnding += (s, e) => { booster.Stop(); pcBooster.Stop(); UpdateBoostLock(); };

        Tb("AdminText").Text = Sys.IsAdmin ? "Administrator mode: all optimizations are active."
                                           : "Without administrator rights: three options are inactive (see Settings).";
        Log("BrainUp active. Waiting for a game...", 0);
        SetStatus();
        foreach (var t in cleanTargets) cleanPick[t.Name] = t.Default && t.Usable;
        var chips = F<WrapPanel>("HardwareChips");
        foreach (string hw in new[] { Hardware.Cpu(), Hardware.Gpu(), Hardware.Ram(), Hardware.Board(), Hardware.Windows() })
            chips.Children.Add(new Border { Background = Hex("#231C17"), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 8),
                                            Child = new TextBlock { Text = hw, Foreground = Ash, FontSize = 12.5 } });
        RefreshCheckup(); RefreshClean(); RefreshBin(); RefreshDisk(); RefreshDriveHealth(); RefreshScore(); RefreshTemps();
        // A boost marker left from a run that didn't shut down cleanly (and no always-on PC boost): offer to undo tweaks left on.
        if (!capture && !settings.PcBoost && File.Exists(BoostLockPath)) { pendingReset = true; try { File.Delete(BoostLockPath); } catch { } }
        if (settings.PcBoost && !capture) StartPcBoost();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += OnTick; timer.Start();

        if (capture) { CaptureFlow(); return; }
        SetupTray();
        if (!args.Contains("--tray")) Splash.ThenShow(Reveal);
    }

    // ---------- Log ----------
    public void Log(string text, int level) {
        var panel = F<StackPanel>("LogPanel");
        panel.Children.Add(new TextBlock {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 1, 0, 1),
            FontFamily = (FontFamily)win.FindResource("Mono"), Foreground = level == 1 ? Ok : level == 2 ? Warn : Text
        });
        while (panel.Children.Count > 300) panel.Children.RemoveAt(0);
        F<ScrollViewer>("LogScroll").ScrollToEnd();
    }

    // ---------- Navigation ----------
    void WireNav() {
        foreach (string p in Pages) {
            string page = p;
            F<RadioButton>("Nav" + page).Checked += (s, e) => {
                foreach (string q in Pages) F<ScrollViewer>("Page" + q).Visibility = q == page ? Visibility.Visible : Visibility.Collapsed;
                if (page == "IA") RefreshAdvisor();
                if (page == "History") RefreshHistory();
                if (page == "Startup") RefreshStartup();
                if (page == "Proc") RefreshProcs();
                if (page == "Clean") { RefreshClean(); RefreshBin(); }
                if (page == "Windows") { RefreshPrivacy(); RefreshBloat(); }
            };
        }
    }

    void Go(string page) { F<RadioButton>("Nav" + page).IsChecked = true; }
    bool Showing(string page) { return F<ScrollViewer>("Page" + page).Visibility == Visibility.Visible && win.IsVisible; }

    void Status(string text) { Tb("ToolStatus").Text = text; Tb("CleanStatus").Text = text; }

    // ---------- Loop: every second ----------
    async void OnTick(object sender, EventArgs e) {
        tick++;
        long idle, kernel, user; Native.GetSystemTimes(out idle, out kernel, out user);
        if (lastKernel > 0) {
            long total = (kernel - lastKernel) + (user - lastUser);
            double busy = total > 0 ? 100.0 * (total - (idle - lastIdle)) / total : 0;
            cpuSpark.Push(busy); Tb("CpuValue").Text = Math.Round(busy) + " %";
        }
        lastIdle = idle; lastKernel = kernel; lastUser = user;

        int pct; long free, totalMB; Sys.Ram(out pct, out free, out totalMB);
        ramSpark.Push(100 - pct); Tb("RamValue").Text = (100 - pct) + " %";
        Tb("RamSub").Text = string.Format(Sys.Fr, "{0:0.0} GB free of {1:0} GB", free / 1024.0, totalMB / 1024.0);

        if (game != null && Sys.Exited(game)) EndGame();
        if (game == null && settings.Auto && tick % 2 == 0 && !capture) {
            var p = Sys.Foreground();
            if (p != null && p.Id != Process.GetCurrentProcess().Id && Games.IsGame(p.ProcessName, Sys.ProcessPath(p.Id), settings.Games)) StartGame(p);
            else if (p != null) p.Dispose();
        }
        if (tick % 30 == 0) { if (game != null) booster.Maintain(settings, Log); else pcBooster.Maintain(settings, Log); }
        if (tick % 10 == 1) RefreshDisk();
        if (tick % 15 == 5) RefreshTemps();
        if (tick % 120 == 0) RefreshScore();
        if (tick % 2 == 0 && Showing("Proc")) RefreshProcs();

        if (tick % 2 == 0 && !pinging) {
            pinging = true; int ms = -1;
            try { var r = await pinger.SendPingAsync(settings.PingTarget, 1000); if (r.Status == IPStatus.Success) ms = (int)r.RoundtripTime; } catch { }
            pinging = false;
            OnPing(ms);
        }
    }

    void OnPing(int ms) {
        pingSpark.Push(ms); netSpark.Push(ms);
        recentPings.Add(ms); if (recentPings.Count > 30) recentPings.RemoveAt(0);
        Tb("PingValue").Text = ms < 0 ? "lost" : ms + " ms";
        Tb("NetLive").Text = ms < 0 ? "packet lost" : "now: " + ms + " ms";
        if (game == null) return;
        samples.Add(ms);
        int avg = PingStats.Of(samples).Avg;
        Tb("PingSub").Text = avg >= 0 ? "session average: " + avg + " ms" : PingLabel();
        bool spike = (ms >= 0 && ms > settings.LagThreshold) || samples.Skip(Math.Max(0, samples.Count - 6)).Count(x => x < 0) >= 2;
        if (spike && (DateTime.Now - lastAlert).TotalSeconds >= 60) {
            lastAlert = DateTime.Now;
            Log(string.Format("[{0:HH:mm}] Lag: {1}", lastAlert, ms < 0 ? "lost packets" : string.Format("spike at {0} ms (average {1} ms)", ms, avg)), 2);
        }
    }

    // ---------- Sessions ----------
    void StartGame(Process p) {
        game = p; gameStart = DateTime.Now; samples = new List<int>();
        Log(string.Format("[{0:HH:mm}] Game detected: {1}", gameStart, p.ProcessName), 1);
        booster.Start(p, settings, Log);
        UpdateBoostLock(); SetStatus();
        TrayTip("Boost on", Games.Pretty(p.ProcessName) + ": Windows is tuned for your game.");
        RunAnalysis(true);
    }

    void EndGame() {
        var st = PingStats.Of(samples);
        var s = new Session { Game = game.ProcessName, Start = gameStart, Minutes = Math.Round((DateTime.Now - gameStart).TotalMinutes, 1),
                              Ping = st.Avg, PingMax = st.Max, Loss = samples.Count > 0 ? st.Loss : -1 };
        History.Add(s);
        Log(string.Format(Sys.Fr, "[end] {0}: {1:0.0} min, average ping {2} ms, max {3} ms, loss {4}% (recorded in history)",
                          s.Game, s.Minutes, st.Avg, st.Max, st.Loss), 0);
        booster.Stop();
        Log("  Settings restored.", 0);
        game.Dispose(); game = null;
        UpdateBoostLock();
        Tb("PingSub").Text = PingLabel();
        SetStatus(); RefreshCheckup();
    }

    string PingLabel() { return "to the internet (" + settings.PingTarget + ")"; }

    void SetStatus() {
        var chips = new List<string>(pcBooster.Active);
        chips.AddRange(booster.Active.Where(c => !chips.Contains(c)));
        if (game != null) ShowStatus(true, pcBooster.Running ? "Game and PC boosted" : "Boost on", Games.Pretty(game.ProcessName),
            string.Format("Playing since {0:HH:mm}. Everything is restored when you quit the game.", gameStart), chips);
        else if (pcBooster.Running) ShowStatus(true, "PC boosted", "The whole PC is boosted",
            settings.Auto ? "And as soon as a game launches, BrainUp also tunes it for that game. Turn off the switch to restore everything."
                          : "Turn off the switch to restore everything.", chips);
        else if (settings.Auto) ShowStatus(false, "Idle", "Waiting for a game", "Launch a game: BrainUp spots it on its own and tunes Windows for it.", null);
        else ShowStatus(false, "Automatic boost off", "BrainUp isn't touching anything", "Turn automatic boost back on so it tunes Windows for each session.", null);
    }

    void ShowStatus(bool active, string kicker, string title, string sub, IEnumerable<string> chips) {
        F<System.Windows.Shapes.Ellipse>("StatusDot").Fill = active ? Ok : Ash;
        Tb("StatusKicker").Text = kicker; Tb("StatusKicker").Foreground = active ? Ok : Ash;
        Tb("StatusTitle").Text = title; Tb("StatusSub").Text = sub;
        var wrap = F<WrapPanel>("BoostChips"); wrap.Children.Clear();
        if (chips != null)
            foreach (string c in chips)
                wrap.Children.Add(new Border {
                    Background = Hex("#24201A"), BorderBrush = Hex("#3A4A3C"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 8),
                    Child = new TextBlock { Text = "✓  " + c, Foreground = Ok, FontSize = 13 }
                });
    }

    // ---------- PC checkup ----------
    void RefreshCheckup() {
        var list = F<StackPanel>("CheckupList"); list.Children.Clear();
        foreach (var f in Checkup.Run()) {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = f.Ok ? Ok : Warn, Margin = new Thickness(0, 7, 12, 0), VerticalAlignment = VerticalAlignment.Top });
            var t = new TextBlock { Text = f.Text, TextWrapping = TextWrapping.Wrap, Foreground = f.Ok ? Ash : Text };
            Grid.SetColumn(t, 1); row.Children.Add(t);
            if (f.Uri != null) {
                string uri = f.Uri;
                var b = new Button { Content = "Fix", Style = (Style)win.FindResource("Small"), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                b.Click += (s, e) => { try { Process.Start(uri); } catch { } };
                Grid.SetColumn(b, 2); row.Children.Add(b);
            }
            list.Children.Add(row);
        }
    }

    // ---------- Tools, cleanup ----------
    void WireTools() {
        Func<Button, Task> freeRam = async b => {
            b.IsEnabled = false; Status("Freeing the RAM…");
            int skip = game != null ? game.Id : -1;
            long mb = await Task.Run(() => Tools.FreeRam(skip));
            Status(mb + " MB of RAM freed.");
            Log("  RAM freed manually: " + mb + " MB", 1);
            b.IsEnabled = true;
        };
        F<Button>("BtnRam").Click += async (s, e) => await freeRam((Button)s);
        F<Button>("QuickRam").Click += async (s, e) => await freeRam((Button)s);
        F<Button>("QuickClean").Click += (s, e) => Go("Clean");
        F<Button>("QuickNet").Click += (s, e) => {
            bool ok = Tools.FlushDns();
            if (ok) Log("  DNS cache cleared", 1);
            Go("Net"); RunAnalysis(false);
        };
        F<Button>("BtnAnalyze").Click += (s, e) => RunAnalysis(false);
        F<Button>("BtnLatency").Click += (s, e) => RunLatency();
        F<Button>("BtnRescore").Click += (s, e) => { RefreshCheckup(); RefreshScore(); };
        F<Button>("BtnReanalyze").Click += (s, e) => RefreshAdvisor();

        F<Button>("BtnOptimize").Click += async (s, e) => {
            var picks = cleanTargets.Where(t => t.Default && t.Usable && t.Size > 0).ToList();
            long junk = picks.Sum(t => t.Size);
            string msg = "BrainUp will:\n\n- free the RAM from open apps\n"
                + (Sys.IsAdmin ? "- clear standby memory\n" : "")
                + (junk > 0 ? "- delete " + Sys.Size(junk) + " of junk files: " + string.Join(", ", picks.Select(t => t.Name.ToLower(Sys.Fr))) + "\n" : "")
                + "- clear the DNS cache\n\nYour documents, your games and the Recycle Bin are not touched.";
            if (MessageBox.Show(win, msg, "Optimize all", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            var b = (Button)s; b.IsEnabled = false; Status("Optimizing…");
            int skip = game != null ? game.Id : -1;
            var r = await Task.Run(() => Tuple.Create(Tools.FreeRam(skip), Sys.IsAdmin && Native.PurgeStandby(), picks.Sum(t => t.Clean()), Tools.FlushDns()));
            var done = new List<string> { r.Item1 + " MB of RAM freed" };
            if (r.Item2) done.Add("standby memory cleared");
            if (r.Item3 > 0) done.Add(Sys.Size(r.Item3) + " of files deleted");
            if (r.Item4) done.Add("DNS cache cleared");
            Status("Done: " + string.Join(", ", done) + ".");
            Log("  Optimization: " + string.Join(", ", done), 1);
            b.IsEnabled = true; RefreshClean(); RefreshDisk(); RefreshScore();
        };

        F<Button>("BtnClean").Click += async (s, e) => {
            var picks = cleanTargets.Where(t => t.Usable && cleanPick[t.Name] && t.Size > 0).ToList();
            if (picks.Count == 0) { Status("Nothing to clean in your selection."); return; }
            string msg = "Delete " + Sys.Size(picks.Sum(t => t.Size)) + "?\n\n" + string.Join("\n", picks.Select(t => "- " + t.Name + ": " + Sys.Size(t.Size)))
                       + "\n\nFiles in use are skipped.";
            if (MessageBox.Show(win, msg, "Cleanup", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            var b = (Button)s; b.IsEnabled = false; Status("Cleaning…");
            long n = await Task.Run(() => picks.Sum(t => t.Clean()));
            Status(Sys.Size(n) + " deleted.");
            Log("  Cleanup: " + Sys.Size(n) + " deleted", 1);
            b.IsEnabled = true; RefreshClean(); RefreshDisk(); RefreshScore();
        };

        var sb = F<Button>("BtnStandby");
        sb.IsEnabled = Sys.IsAdmin;
        Tb("StandbyInfo").Text = Sys.IsAdmin ? "memory kept 'just in case', which can cause stutter" : "needs administrator rights (see Settings)";
        sb.Click += async (s, e) => {
            sb.IsEnabled = false;
            bool ok = await Task.Run(() => Native.PurgeStandby());
            Status(ok ? "Standby memory cleared." : "Windows refused to clear standby memory.");
            if (ok) Log("  Standby memory cleared manually", 1);
            sb.IsEnabled = true;
        };
        F<Button>("BtnBin").Click += async (s, e) => {
            if (binBytes <= 0) { Status("The Recycle Bin is already empty."); return; }
            if (MessageBox.Show(win, "Permanently delete " + Sys.Size(binBytes) + " from the Recycle Bin?\n\nThese files can't be recovered.",
                                "Empty Recycle Bin", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            long n = binBytes;
            bool ok = await Task.Run(() => Tools.EmptyRecycleBin());
            Status(ok ? "Recycle Bin emptied: " + Sys.Size(n) + " freed." : "Windows couldn't empty the Recycle Bin.");
            if (ok) Log("  Recycle Bin emptied: " + Sys.Size(n), 1);
            RefreshBin(); RefreshDisk();
        };
        F<Button>("BtnDns").Click += (s, e) => {
            bool ok = Tools.FlushDns();
            Status(ok ? "DNS cache cleared." : "Windows couldn't clear the DNS cache.");
            if (ok) Log("  DNS cache cleared", 1);
        };
        var fdns = F<Button>("BtnFastDns");
        fdns.IsEnabled = Sys.IsAdmin; RefreshFastDns();
        fdns.Click += async (s, e) => {
            bool on = FastDns.IsOn();
            fdns.IsEnabled = false; Status(on ? "Back to automatic DNS…" : "Switching to fast DNS (Cloudflare)…");
            int n = await Task.Run(() => FastDns.Set(!on));
            if (n == 0) Status("No connected network adapter to change.");
            else if (!on) Status("Fast DNS turned on for " + n + (n > 1 ? " adapters" : " adapter") + " (Cloudflare 1.1.1.1).");
            else Status("DNS set back to automatic on " + n + (n > 1 ? " adapters." : " adapter."));
            if (n > 0) Log("  Fast DNS " + (on ? "turned off" : "turned on") + " (" + n + ")", 1);
            fdns.IsEnabled = Sys.IsAdmin; RefreshFastDns();
        };
        var hiber = F<Button>("BtnHiber");
        hiber.IsEnabled = Sys.IsAdmin; RefreshHiber();
        hiber.Click += async (s, e) => {
            bool on = HiberOn();
            hiber.IsEnabled = false; Status(on ? "Turning off hibernation…" : "Turning hibernation back on…");
            long before = SysFree();
            await Task.Run(() => Sys.Run(Sys.PowerCfg, "/hibernate " + (on ? "off" : "on")));
            long delta = SysFree() - before;
            if (!on) Status("Hibernation turned back on.");
            else Status(delta > 0 ? "Hibernation turned off: " + Sys.Size(delta) + " reclaimed." : "Hibernation turned off.");
            Log("  Hibernation " + (on ? "turned off" : "turned back on"), 1);
            hiber.IsEnabled = Sys.IsAdmin; RefreshHiber(); RefreshDisk();
        };
        var rsv = F<Button>("BtnReserved");
        rsv.IsEnabled = Sys.IsAdmin; RefreshReserved();
        rsv.Click += async (s, e) => {
            rsv.IsEnabled = false;
            bool on = await Task.Run(() => ReservedOn());
            Status(on ? "Turning off reserved storage…" : "Turning reserved storage back on…");
            long before = SysFree();
            await Task.Run(() => Sys.Run(Dism, "/Online /Set-ReservedStorageState /State:" + (on ? "Disabled" : "Enabled")));
            bool ok = Sys.LastExit == 0; long delta = SysFree() - before;
            if (!ok) Status("Windows refused: reserved storage may be locked during an update.");
            else if (on) Status(delta > 0 ? "Reserved storage turned off: " + Sys.Size(delta) + " reclaimed." : "Reserved storage turned off (takes effect at the next Windows cleanup).");
            else Status("Reserved storage turned back on.");
            if (ok) Log("  Reserved storage " + (on ? "turned off" : "turned back on"), 1);
            rsv.IsEnabled = Sys.IsAdmin; RefreshReserved(); RefreshDisk();
        };
        F<Button>("BtnPrivacyAll").Click += (s, e) => {
            int n = 0;
            foreach (var t in Privacy.All) if (!t.IsOn && (!t.Admin || Sys.IsAdmin) && t.Set(true)) n++;
            if (n > 0) Log("  Privacy: " + n + " settings turned off", 1);
            RefreshPrivacy(); RefreshScore();
        };
        var hags = F<Button>("BtnHags");
        hags.IsEnabled = Sys.IsAdmin; RefreshHags();
        hags.Click += (s, e) => {
            bool on = HagsOn();
            try { using (var k = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers")) k.SetValue("HwSchMode", on ? 1 : 2, RegistryValueKind.DWord); } catch { }
            Status("GPU scheduling turned " + (on ? "off" : "on") + " — restart the PC to apply.");
            Log("  Hardware GPU scheduling " + (on ? "turned off" : "turned on") + " (restart needed)", 1);
            RefreshHags(); RefreshScore();
        };
    }

    async void RefreshBin() {
        binBytes = await Task.Run(() => Tools.RecycleBinSize());
        Tb("BinInfo").Text = binBytes > 0 ? Sys.Size(binBytes) + " in the Recycle Bin." : "The Recycle Bin is empty.";
    }

    async void RefreshClean() {
        if (cleaningScan) return;
        cleaningScan = true;
        Tb("QuickCleanSub").Text = "measuring space…";
        await Task.Run(() => { foreach (var t in cleanTargets) if (t.Usable) t.Measure(); });
        cleaningScan = false;

        long safe = cleanTargets.Where(t => t.Default && t.Usable).Sum(t => t.Size);
        Tb("QuickCleanSub").Text = Sys.Size(safe) + " to reclaim";
        var list = F<StackPanel>("CleanList"); list.Children.Clear();
        Action total = () => {
            long n = cleanTargets.Where(t => t.Usable && cleanPick[t.Name]).Sum(t => t.Size);
            F<Button>("BtnClean").Content = "Clean selection (" + Sys.Size(n) + ")";
        };
        foreach (var it in cleanTargets) {
            var t = it;
            var head = new DockPanel();
            var size = new TextBlock { Text = t.Usable ? Sys.Size(t.Size) : "–", Foreground = t.Size > 0 ? Warn : Ash, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(size, Dock.Right); head.Children.Add(size);
            head.Children.Add(new TextBlock { Text = t.Name });
            var cb = new CheckBox {
                Style = (Style)win.FindResource("Toggle"), IsChecked = t.Usable && cleanPick[t.Name], IsEnabled = t.Usable, Margin = new Thickness(0, 0, 0, 16),
                Content = new StackPanel { Children = { head, new TextBlock { Text = t.Usable ? t.Note : t.Note + " Needs administrator rights.", Style = (Style)win.FindResource("Note") } } }
            };
            RoutedEventHandler h = (s, e) => { cleanPick[t.Name] = cb.IsChecked == true; total(); };
            cb.Checked += h; cb.Unchecked += h;
            list.Children.Add(cb);
        }
        total();
    }

    void RefreshDisk() {
        var d = new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory));
        if (d.TotalSize <= 0) return;
        double used = 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
        Tb("DiskValue").Text = Math.Round(used) + " %";
        Tb("DiskSub").Text = string.Format(Sys.Fr, "{0:0} GB free of {1:0} GB", d.AvailableFreeSpace / 1073741824.0, d.TotalSize / 1073741824.0);
        var bar = F<Border>("DiskBar"); var parent = (FrameworkElement)bar.Parent;
        bar.Width = parent.ActualWidth * used / 100; bar.Background = used > 90 ? Hex("#E06C5A") : Warn;
    }

    async void RefreshDriveHealth() {
        var drives = await Task.Run(() => Disks.All());
        var list = F<StackPanel>("DriveHealthList"); list.Children.Clear();
        if (drives.Count == 0) { Tb("DriveHealthSummary").Text = "Couldn't read the drives on this PC."; return; }
        int bad = drives.Count(d => d.Bad);
        Tb("DriveHealthSummary").Text = bad == 0 ? "Every drive reports healthy." : bad + (bad > 1 ? " drives need attention." : " drive needs attention.");
        if (bad > 0 && !driveHintShown) { driveHintShown = true; TrayTip("Check your drives", bad + (bad > 1 ? " drives report" : " drive reports") + " a problem, high wear or heat. See the Cleanup page."); }
        foreach (var d in drives) {
            var bits = new List<string>();
            string media = d.Media == "4" ? "SSD" : d.Media == "3" ? "HDD" : d.Media;
            if (!string.IsNullOrWhiteSpace(media) && media != "Unspecified") bits.Add(media);
            if (d.WearPct > 0) bits.Add(d.WearPct + "% worn");
            if (d.TempC > 0) bits.Add(d.TempC + " °C");
            if (d.PowerOnHours > 0) bits.Add(string.Format(Sys.Fr, "{0:n0} h on", d.PowerOnHours));
            list.Children.Add(new TextBlock {
                Text = d.Name + "   " + (string.IsNullOrWhiteSpace(d.Health) ? "?" : d.Health) + (bits.Count > 0 ? "   —   " + string.Join(" · ", bits) : ""),
                Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap, Foreground = d.Bad ? Hex("#E06C5A") : Text
            });
        }
    }

    // ---------- Disk space: hibernation + reserved storage ----------
    static readonly string Dism = System.IO.Path.Combine(Environment.SystemDirectory, "Dism.exe");

    static long SysFree() {
        try { return new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace; } catch { return 0; }
    }
    void RefreshFastDns() {
        if (!Sys.IsAdmin) { Tb("FastDnsInfo").Text = "needs administrator rights (see Settings)"; return; }
        bool on = FastDns.IsOn();
        F<Button>("BtnFastDns").Content = on ? "Automatic DNS" : "Fast DNS";
        Tb("FastDnsInfo").Text = on ? "on Cloudflare (1.1.1.1); switch back to automatic if a site stops responding."
                                    : "switches your network adapters to Cloudflare (1.1.1.1): faster name resolution. Reversible.";
    }
    static bool HiberOn() {
        var v = Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
        return v is int && (int)v != 0;
    }
    static bool HagsOn() {
        return 2.Equals(Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"));
    }
    void RefreshHags() {
        bool on = HagsOn();
        F<Button>("BtnHags").Content = on ? "Turn off" : "Turn on";
        Tb("HagsInfo").Text = (Sys.IsAdmin ? "" : "Needs administrator rights (see Settings). ")
            + "Lets the graphics card run its own scheduler; can shave a little latency on recent GPUs. "
            + (on ? "On now" : "Off now") + " — takes effect after a restart.";
    }
    static bool ReservedOn() {
        string o = Sys.Run(Dism, "/Online /Get-ReservedStorageState");
        var m = System.Text.RegularExpressions.Regex.Match(o, @":\s*([01])\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value == "1" : true;   // default: assumed enabled
    }
    void RefreshHiber() {
        if (!Sys.IsAdmin) { Tb("HiberInfo").Text = "needs administrator rights (see Settings)"; return; }
        bool on = HiberOn();
        F<Button>("BtnHiber").Content = on ? "Turn off" : "Turn on";
        Tb("HiberInfo").Text = on ? "hiberfil.sys takes several GB (≈ your RAM). Turn it off if you never use hibernation."
                                  : "hibernation turned off; the space is reclaimed.";
    }
    async void RefreshReserved() {
        if (!Sys.IsAdmin) { Tb("ReservedInfo").Text = "needs administrator rights (see Settings)"; return; }
        Tb("ReservedInfo").Text = "reading the state…";
        bool on = await Task.Run(() => ReservedOn());
        F<Button>("BtnReserved").Content = on ? "Turn off" : "Turn on";
        Tb("ReservedInfo").Text = on ? "Windows reserves ≈ 7 GB for its updates. Turning it off frees the space (takes effect at the next Windows cleanup)."
                                     : "reserved storage turned off.";
    }

    // ---------- Temperatures ----------
    bool tempsBusy;
    async void RefreshTemps() {
        if (tempsBusy) return;
        tempsBusy = true;
        var r = await Task.Run(() => Tuple.Create(Temps.Cpu(), Temps.Gpu()));
        tempsBusy = false;
        SetTemp("CpuTemp", "CpuTempSub", r.Item1);
        SetTemp("GpuTemp", "GpuTempSub", r.Item2);
    }

    void SetTemp(string value, string sub, TempReading t) {
        Tb(value).Text = t.Ok ? t.Celsius + " °C" : "–";
        Tb(value).Foreground = !t.Ok ? Ash : t.Celsius >= 85 ? Hex("#E06C5A") : t.Celsius >= 70 ? Warn : Ok;
        Tb(sub).Text = t.Ok ? (t.Celsius >= 85 ? "hot — check airflow" : t.Celsius >= 70 ? "warm, normal in game" : "good temperature") : t.Note;
    }

    // ---------- PC score ----------
    async void RefreshScore() {
        if (scoring) return;
        scoring = true;
        var pings = recentPings.ToList();
        string target = settings.PingTarget;
        var parts = await Task.Run(() => Score.Run(pings, target));
        scoring = false;
        int note = (int)Math.Round(parts.Average(p => p.Value));
        Tb("ScoreValue").Text = note.ToString();
        Tb("ScoreTitle").Text = note >= 90 ? "Excellent shape" : note >= 75 ? "Good shape" : note >= 55 ? "Room to improve" : "Needs optimizing";
        var weak = parts.Where(p => p.Value < 100).OrderBy(p => p.Value).FirstOrDefault();
        Tb("ScoreWeak").Text = weak == null ? "Everything is maxed out." : string.Format("The weakest point: {0}, {1} out of 100. To gain points, {2}.", weak.Name.ToLower(Sys.Fr), weak.Value, weak.Hint);
        F<Radar>("ScoreRadar").Set(parts);
    }

    // ---------- Assistant (local AI) ----------
    bool advising;
    async void RefreshAdvisor() {
        if (advising) return;
        advising = true;
        Tb("AdvisorHead").Text = "Analyzing your PC…";
        F<StackPanel>("AdvisorList").Children.Clear();
        var pings = recentPings.ToList(); string target = settings.PingTarget;
        bool boosting = pcBooster.Running, admin = Sys.IsAdmin;
        int ramPct; long rf, rt; Sys.Ram(out ramPct, out rf, out rt);
        var f = await Task.Run(() => {
            foreach (var t in cleanTargets.Where(t => t.Default && t.Usable)) t.Measure();
            var parts = Score.Run(pings, target);
            int heavy = procs.Sample().Count(g => !g.Protected && (g.Memory > (1L << 30) || g.Cpu > 20));
            int startupOn = 0; try { startupOn = StartupApps.List().Count(i => i.Enabled); } catch { }
            var ct = Temps.Cpu(); var gt = Temps.Gpu();
            return new PcFacts {
                Note = (int)Math.Round(parts.Average(p => p.Value)),
                Boosting = boosting, Admin = admin,
                Junk = cleanTargets.Where(t => t.Default && t.Usable).Sum(t => t.Size),
                RamUsed = 100 - ramPct,
                PrivacyOff = Privacy.All.Count(t => !t.IsOn && (!t.Admin || admin)),
                StartupOn = startupOn,
                HeavyProcs = heavy,
                UptimeDays = Hardware.Uptime.TotalDays,
                CpuTemp = ct.Ok ? ct.Celsius : 0, GpuTemp = gt.Ok ? gt.Celsius : 0,
            };
        });
        advising = false;
        var recos = Advisor.Plan(f);
        Tb("AdvisorHead").Text = Advisor.Headline(f.Note, recos);
        var list = F<StackPanel>("AdvisorList"); list.Children.Clear();
        foreach (var it in recos) {
            var reco = it;
            var head = new DockPanel { LastChildFill = true };
            if (reco.Button != null) {
                bool nav = reco.Fix != null && reco.Fix.StartsWith("go:");
                var btn = new Button { Content = reco.Button, Style = (Style)win.FindResource(nav ? "Small" : "Primary"),
                                       VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
                DockPanel.SetDock(btn, Dock.Right); head.Children.Add(btn);
                btn.Click += (s, e) => ApplyFix(reco.Fix, btn);
            }
            head.Children.Add(new StackPanel { Children = {
                new TextBlock { Text = reco.Title, FontWeight = FontWeights.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = reco.Why, Style = (Style)win.FindResource("Note"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) } } });
            list.Children.Add(new Border { Style = (Style)win.FindResource("Card"), Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(22, 18, 22, 18), Child = head });
        }
    }

    async void ApplyFix(string fix, Button b) {
        if (fix == null) return;
        if (fix.StartsWith("go:")) { Go(fix.Substring(3)); return; }
        switch (fix) {
            case "boost": StartPcBoost(); break;
            case "privacy": {
                int n = 0; foreach (var t in Privacy.All) if (!t.IsOn && (!t.Admin || Sys.IsAdmin) && t.Set(true)) n++;
                if (n > 0) Log("  Privacy: " + n + " settings turned off", 1);
                RefreshPrivacy(); break;
            }
            case "ram": {
                b.IsEnabled = false; int skip = game != null ? game.Id : -1;
                long mb = await Task.Run(() => Tools.FreeRam(skip));
                if (Sys.IsAdmin) await Task.Run(() => Native.PurgeStandby());
                Log("  RAM freed: " + mb + " MB", 1); b.IsEnabled = true; break;
            }
            case "clean": {
                var picks = cleanTargets.Where(t => t.Default && t.Usable && t.Size > 0).ToList();
                if (picks.Count == 0) { Status("Nothing to clean."); return; }
                string msg = "Delete " + Sys.Size(picks.Sum(t => t.Size)) + " of junk files?\n\n"
                           + "Your documents, your games and the Recycle Bin are not touched. Files in use are skipped.";
                if (MessageBox.Show(win, msg, "Cleanup", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                b.IsEnabled = false;
                long n = await Task.Run(() => picks.Sum(t => t.Clean()));
                Log("  Cleanup: " + Sys.Size(n) + " deleted", 1);
                b.IsEnabled = true; RefreshClean(); RefreshDisk(); break;
            }
        }
        RefreshScore(); RefreshAdvisor();
    }

    // ---------- Processes ----------
    async void RefreshProcs() {
        if (sampling || F<StackPanel>("ProcList").IsMouseOver) return;   // no refresh under the mouse: the buttons don't move
        sampling = true;
        var all = await Task.Run(() => procs.Sample());
        sampling = false;
        Tb("ProcSummary").Text = string.Format("{0} apps and processes running. The 30 taking the most memory:", all.Sum(g => g.Count));

        Func<Grid> row = () => {
            var g = new Grid();
            foreach (var w in new[] { new GridLength(1, GridUnitType.Star), new GridLength(70), new GridLength(100), new GridLength(90), new GridLength(180) })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            return g;
        };
        Action<Grid, int, UIElement> put = (g, c, el) => { Grid.SetColumn(el, c); g.Children.Add(el); };
        var head = F<Grid>("ProcHeader");
        if (head.Children.Count == 0) {
            head.ColumnDefinitions.Clear();
            var h = row(); string[] titles = { "App", "Count", "Memory", "Processor", "" };
            for (int i = 0; i < titles.Length; i++) put(h, i, new TextBlock { Text = titles[i], Foreground = Ash, FontSize = 13 });
            head.Children.Add(h);
        }
        var list = F<StackPanel>("ProcList"); list.Children.Clear();
        foreach (var gr in all.Take(30)) {
            var g = gr; var r = row(); r.Margin = new Thickness(0, 0, 0, 0);
            var line = new Border { BorderBrush = Rule, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 8), Child = r };
            put(r, 0, new StackPanel { Children = {
                new TextBlock { Text = g.Display, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = g.Name + (g.Why != null ? ", " + g.Why : ""), Style = (Style)win.FindResource("Note"), FontSize = 12 } } });
            put(r, 1, new TextBlock { Text = g.Count.ToString(), VerticalAlignment = VerticalAlignment.Center, Foreground = Ash });
            put(r, 2, new TextBlock { Text = Sys.Size(g.Memory), VerticalAlignment = VerticalAlignment.Center, Foreground = g.Memory > (1L << 30) ? Warn : Text });
            put(r, 3, new TextBlock { Text = g.Cpu.ToString("0.0", Sys.Fr) + " %", VerticalAlignment = VerticalAlignment.Center, Foreground = g.Cpu > 20 ? Warn : Text });
            if (!g.Protected) {
                var acts = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                var slow = new Button { Content = g.Slowed ? "Slowed" : "Slow down", Foreground = g.Slowed ? Ok : Text, Style = (Style)win.FindResource("Small"), Margin = new Thickness(0, 0, 8, 0),
                                        ToolTip = g.Slowed ? "Click to put it back to normal." : "The other apps get the processor first, until it closes. Its memory doesn't change." };
                slow.Click += (s, e) => {   // the list doesn't refresh under the mouse: show the result on the button itself
                    bool on = !g.Slowed; int n = ProcWatch.SetSlow(g, on);
                    if (n == 0) { slow.Content = "Refused"; slow.Foreground = Warn; slow.ToolTip = "Windows or an anti-cheat protects this app: its priority can't be changed."; Log("  " + g.Display + ": priority can't be changed (protected app)", 2); return; }
                    g.Slowed = on; slow.Content = on ? "Slowed" : "Slow down"; slow.Foreground = on ? Ok : Text;
                    Log("  " + g.Display + (on ? " slowed down (" : " back to normal (") + n + " processes)", 1);
                };
                var kill = new Button { Content = "Close", Style = (Style)win.FindResource("Small") };
                kill.Click += (s, e) => {
                    if (MessageBox.Show(win, "Close " + g.Display + " (" + g.Count + " processes)?\n\nAnything unsaved in this app will be lost.",
                                        "Close an app", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                    int n = ProcWatch.Kill(g); Log("  " + g.Display + " closed (" + n + " processes)", 1);
                    RefreshProcs();
                };
                acts.Children.Add(slow); acts.Children.Add(kill);
                put(r, 4, acts);
            }
            list.Children.Add(line);
        }
    }

    // ---------- Windows: privacy, preinstalled apps ----------
    void RefreshPrivacy() {
        var list = F<StackPanel>("PrivacyList"); list.Children.Clear();
        foreach (var it in Privacy.All) {
            var t = it; bool can = !t.Admin || Sys.IsAdmin;
            var cb = new CheckBox {
                Style = (Style)win.FindResource("Toggle"), IsChecked = t.IsOn, IsEnabled = can, Margin = new Thickness(0, 0, 0, 16),
                Content = new StackPanel { Children = { new TextBlock { Text = t.Name },
                    new TextBlock { Text = can ? t.Note : t.Note + " Needs administrator rights (Settings).", Style = (Style)win.FindResource("Note") } } }
            };
            RoutedEventHandler h = (s, e) => {
                bool on = cb.IsChecked == true;
                if (!t.Set(on)) { cb.IsChecked = t.IsOn; return; }
                Log("  Privacy: " + t.Name.ToLower(Sys.Fr) + (on ? "" : " (undone)"), on ? 1 : 0);
                RefreshScore();
            };
            cb.Checked += h; cb.Unchecked += h;
            list.Children.Add(cb);
        }
    }

    async void RefreshBloat() {
        var list = F<StackPanel>("BloatList"); list.Children.Clear();
        Tb("BloatSummary").Text = "Looking for apps…";
        var items = await Task.Run(() => Bloatware.List());
        Tb("BloatSummary").Text = items.Count == 0 ? "No unnecessary apps found: Windows is already clean." : items.Count + " unnecessary apps installed.";
        foreach (var it in items) {
            var b = it;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var btn = new Button { Content = "Uninstall", Style = (Style)win.FindResource("Small"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(btn, Dock.Right); row.Children.Add(btn);
            row.Children.Add(new StackPanel { Children = { new TextBlock { Text = b.Label }, new TextBlock { Text = b.Note, Style = (Style)win.FindResource("Note"), FontSize = 12 } } });
            btn.Click += async (s, e) => {
                if (MessageBox.Show(win, "Uninstall " + b.Label + "?\n\nYou can reinstall it from the Microsoft Store.", "Preinstalled apps",
                                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                btn.IsEnabled = false; btn.Content = "…";
                bool ok = await Task.Run(() => Bloatware.Remove(b));
                Log(ok ? "  " + b.Label + " uninstalled" : "  " + b.Label + ": Windows refused the uninstall", ok ? 1 : 2);
                RefreshBloat();
            };
            list.Children.Add(row);
        }
    }

    // ---------- Boost of the whole PC ----------
    // The game boost is removed then reapplied on top: this way each restores exactly what it changed.
    void StartPcBoost() {
        if (pcBooster.Running) return;
        if (game != null) booster.Stop();
        Log(string.Format("[{0:HH:mm}] Boost of the whole PC", DateTime.Now), 1);
        pcBoostStart = DateTime.Now;
        pcBooster.Start(null, settings, Log);
        if (game != null) booster.Start(game, settings, Log);
        UpdateBoostLock(); SetStatus();
        TrayTip("PC boosted", "Windows is tuned for performance. Turn off the switch to restore everything.");
    }

    void StopPcBoost() {
        if (!pcBooster.Running) return;
        if (game != null) booster.Stop();
        pcBooster.Stop();
        if (pcBoostStart != default(DateTime))   // keep it in the History journal
            History.Add(new Session { Game = "Whole-PC boost", Start = pcBoostStart, Minutes = Math.Round((DateTime.Now - pcBoostStart).TotalMinutes, 1) });
        Log(string.Format("[{0:HH:mm}] PC boost turned off: settings restored.", DateTime.Now), 0);
        if (game != null) booster.Start(game, settings, Log);
        UpdateBoostLock(); SetStatus();
    }

    // A marker on disk while any boost is live, so a launch after a crash can offer to undo tweaks left on.
    static string BoostLockPath { get { return System.IO.Path.Combine(App.DataDir, "boost.active"); } }
    void UpdateBoostLock() {
        try {
            if (pcBooster.Running || game != null) File.WriteAllText(BoostLockPath, "");
            else if (File.Exists(BoostLockPath)) File.Delete(BoostLockPath);
        } catch { }
    }

    // A setting changed while a boost is running: restart it so Stop reverts what was removed and
    // Start re-applies what's still on. Does nothing when nothing is boosting (the change takes effect next boost).
    void ReapplyBoost() {
        if (!pcBooster.Running && game == null) return;
        if (game != null) booster.Stop();
        if (pcBooster.Running) { pcBooster.Stop(); pcBooster.Start(null, settings, Log); }
        if (game != null) booster.Start(game, settings, Log);
        SetStatus();
    }

    // ---------- Windows startup ----------
    async void RefreshStartup() {
        var list = F<StackPanel>("StartupList"); list.Children.Clear();
        Tb("StartupSummary").Text = "Reading startup apps…";
        var items = await Task.Run(() => StartupApps.List());
        Action summary = () => Tb("StartupSummary").Text = items.Count == 0 ? "No apps launch with Windows."
            : string.Format("{0} of {1} apps launch with Windows.", items.Count(i => i.Enabled), items.Count);
        summary();
        foreach (var it in items) {
            var item = it;
            var note = item.Where + (item.CanChange ? "" : ": needs administrator rights");
            var cb = new CheckBox {
                Style = (Style)win.FindResource("Toggle"), IsChecked = item.Enabled, IsEnabled = item.CanChange, Margin = new Thickness(0, 0, 0, 16),
                Content = new StackPanel { Children = {
                    new TextBlock { Text = item.Display, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = note, Style = (Style)win.FindResource("Note"), ToolTip = item.Command } } }
            };
            RoutedEventHandler h = (s, e) => {
                bool on = cb.IsChecked == true;
                if (!StartupApps.Set(item, on)) { cb.IsChecked = item.Enabled; return; }
                Log("  Windows startup: " + item.Display + (on ? " turned back on" : " turned off"), on ? 0 : 1);
                summary();
            };
            cb.Checked += h; cb.Unchecked += h;
            list.Children.Add(cb);
        }
    }

    // ---------- Network ----------
    async void RunAnalysis(bool toLog) {
        if (analyzing) return;
        analyzing = true;
        F<Button>("BtnAnalyze").IsEnabled = false; Tb("NetBusy").Text = "Analyzing, about ten seconds…";
        string target = settings.PingTarget;
        NetResult r = await Task.Run(() => Net.Analyze(target));
        Tb("NetSignal").Text = !r.Wifi ? "Cable" : r.Signal > 0 ? "Wi-Fi " + r.Signal + " %" : "Wi-Fi";
        Tb("NetBand").Text = !r.Wifi ? "Ethernet: the most stable connection"
            : r.Signal > 0 ? r.Band + ", channel " + r.Channel + (r.Neighbours > 0 ? ", " + r.Neighbours + " neighbouring networks on it" : "")
            : "Signal details need Location on + admin";
        Tb("NetBox").Text = r.Box != null && r.Box.Has ? r.Box.Avg + " ms" : "–";
        Tb("NetInternet").Text = r.Internet.Has ? r.Internet.Avg + " ms" : "–";
        Tb("NetJitter").Text = r.Internet.Has ? r.Internet.Jitter + " ms" : "–";
        Tb("NetLoss").Text = r.Internet.Loss + " %";
        Tb("NetDown").Text = r.Mbps.ToString("0.#", Sys.Fr) + " Mbit/s";

        var adv = F<StackPanel>("NetAdvice"); adv.Children.Clear();
        if (r.Advice.Count == 0) adv.Children.Add(AdviceRow("Nothing to fix: your connection is clean.", true));
        foreach (string a in r.Advice) adv.Children.Add(AdviceRow(a, false));
        if (toLog) foreach (var l in r.Lines) Log(l.Key, l.Value);
        Tb("NetBusy").Text = "Last analysis at " + DateTime.Now.ToString("HH:mm");
        F<Button>("BtnAnalyze").IsEnabled = true;
        analyzing = false;
    }

    // Reliable anycast hosts that answer ICMP: a quick read of your latency to several major networks.
    static readonly KeyValuePair<string, string>[] LatencyHosts = {
        new KeyValuePair<string, string>("Cloudflare", "1.1.1.1"), new KeyValuePair<string, string>("Google", "8.8.8.8"),
        new KeyValuePair<string, string>("Quad9", "9.9.9.9"), new KeyValuePair<string, string>("OpenDNS", "208.67.222.222") };

    async void RunLatency() {
        if (latencyBusy) return;
        latencyBusy = true;
        var btn = F<Button>("BtnLatency"); btn.IsEnabled = false; btn.Content = "Testing…";
        var results = await Task.Run(() => LatencyHosts.Select(h => new KeyValuePair<string, PingStats>(h.Key, PingStats.Of(Net.PingMany(h.Value, 5)))).ToList());
        var panel = F<StackPanel>("LatencyList"); panel.Children.Clear();
        foreach (var r in results) {
            var st = r.Value;
            panel.Children.Add(new TextBlock {
                Text = st.Has ? r.Key + ": " + st.Avg + " ms" + (st.Jitter > 0 ? "  (±" + st.Jitter + " ms)" : "") + (st.Loss > 0 ? "  " + st.Loss + "% loss" : "") : r.Key + ": no reply",
                Margin = new Thickness(0, 0, 0, 6), Foreground = !st.Has ? Ash : st.Avg < 40 ? Ok : st.Avg < 90 ? Warn : Hex("#E06C5A")
            });
        }
        btn.Content = "Test latency"; btn.IsEnabled = true; latencyBusy = false;
    }

    UIElement AdviceRow(string text, bool ok) {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = ok ? Ok : Warn, Margin = new Thickness(0, 7, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(dot, Dock.Left); row.Children.Add(dot);
        row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        return row;
    }

    // ---------- History ----------
    void RefreshHistory() {
        var all = History.Load();
        bool any = all.Count > 0;
        Tb("HistoryEmpty").Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        F<Border>("HistoryTotalsCard").Visibility = F<Border>("HistoryRecentCard").Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) return;

        var totals = all.GroupBy(s => s.Game).Select(g => new {
            Game = g.Key, Count = g.Count(), Minutes = g.Sum(s => s.Minutes),
            Ping = g.Where(s => s.Ping >= 0).Select(s => (double)s.Ping).DefaultIfEmpty(-1).Average(), Last = g.Max(s => s.Start)
        }).OrderByDescending(t => t.Minutes);
        var rows = new List<string[]> { new[] { "Game", "Sessions", "Play time", "Average ping", "Last session" } };
        rows.AddRange(totals.Select(t => new[] { Games.Pretty(t.Game), t.Count.ToString(), Duration(t.Minutes),
            t.Ping >= 0 ? Math.Round(t.Ping) + " ms" : "–", t.Last.ToString("d MMM, HH:mm", Sys.Fr) }));
        FillTable(F<Grid>("HistoryTotals"), rows);

        var recent = new List<string[]> { new[] { "Game", "Start", "Duration", "Average ping", "Max ping", "Loss" } };
        recent.AddRange(all.OrderByDescending(s => s.Start).Take(20).Select(s => new[] { Games.Pretty(s.Game), s.Start.ToString("d MMM, HH:mm", Sys.Fr),
            Duration(s.Minutes), s.Ping >= 0 ? s.Ping + " ms" : "–", s.PingMax >= 0 ? s.PingMax + " ms" : "–", s.Loss >= 0 ? s.Loss + " %" : "–" }));
        FillTable(F<Grid>("HistoryRecent"), recent);
    }

    static string Duration(double minutes) {
        if (minutes < 60) return Math.Round(minutes) + " min";
        return string.Format("{0} h {1:00}", (int)(minutes / 60), (int)Math.Round(minutes % 60));
    }

    static void FillTable(Grid g, List<string[]> rows) {
        g.Children.Clear(); g.RowDefinitions.Clear(); g.ColumnDefinitions.Clear();
        for (int c = 0; c < rows[0].Length; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 ? new GridLength(1.6, GridUnitType.Star) : new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < rows.Count; r++) {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var line = new Border { BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1) };
            Grid.SetRow(line, r); Grid.SetColumnSpan(line, rows[0].Length); g.Children.Add(line);
            for (int c = 0; c < rows[r].Length; c++) {
                var t = new TextBlock { Text = rows[r][c], Padding = new Thickness(0, 9, 12, 9), TextTrimming = TextTrimming.CharacterEllipsis,
                                        Foreground = r == 0 ? Ash : Text, FontSize = r == 0 ? 13 : 14 };
                Grid.SetRow(t, r); Grid.SetColumn(t, c); g.Children.Add(t);
            }
        }
    }

    // ---------- Settings ----------
    void WireSettings() {
        var map = new Dictionary<string, string> { { "AutoToggle", "Auto" }, { "OptPriority", "Priority" }, { "OptPlan", "Plan" },
            { "OptCoreParking", "CoreParking" }, { "OptGameMode", "GameMode" }, { "OptUpdates", "Updates" }, { "OptIndexing", "Indexing" },
            { "OptBackground", "Background" }, { "OptRam", "Ram" }, { "OptStandby", "Standby" }, { "OptMouseAccel", "MouseAccel" },
            { "OptStickyKeys", "StickyKeys" }, { "OptWinKey", "WinKey" }, { "OptWifiPower", "WifiPower" }, { "OptVisuals", "Visuals" },
            { "OptGameProfile", "GameProfile" }, { "OptNagle", "Nagle" }, { "OptNotify", "Notify" },
            { "OptCpuMax", "CpuMax" }, { "OptTimer", "Timer" }, { "OptPowerThrottle", "PowerThrottle" }, { "OptGameDvr", "GameDvr" }, { "OptUsbPower", "UsbPower" },
            { "OptMaxPlan", "MaxPlan" }, { "OptBgApps", "BgApps" }, { "OptBoostMode", "BoostMode" }, { "OptPciePower", "PciePower" },
            { "OptServices", "Services" }, { "OptCloseApps", "CloseApps" } };
        foreach (var kv in map) {
            var cb = F<CheckBox>(kv.Key); var field = typeof(Settings).GetField(kv.Value); bool isAuto = kv.Value == "Auto";
            cb.IsChecked = (bool)field.GetValue(settings);
            RoutedEventHandler h = (s, e) => {
                field.SetValue(settings, cb.IsChecked == true); settings.Save();
                if (isAuto) { if (!settings.Auto && game != null) EndGame(); SetStatus(); }
                else ReapplyBoost();   // apply or undo the change now if a boost is running
            };
            cb.Checked += h; cb.Unchecked += h;
        }

        var pcT = F<CheckBox>("PcToggle");
        pcT.IsChecked = settings.PcBoost;
        RoutedEventHandler ph = (s, e) => {
            settings.PcBoost = pcT.IsChecked == true; settings.Save();
            if (settings.PcBoost) StartPcBoost(); else StopPcBoost();
        };
        pcT.Checked += ph; pcT.Unchecked += ph;

        var segs = new[] {
            Tuple.Create("PrioHigh", "GamePriority", (object)"High"), Tuple.Create("PrioAbove", "GamePriority", (object)"AboveNormal"),
            Tuple.Create("PingCf", "PingTarget", (object)"1.1.1.1"), Tuple.Create("PingGoogle", "PingTarget", (object)"8.8.8.8"),
            Tuple.Create("PingQuad9", "PingTarget", (object)"9.9.9.9"),
            Tuple.Create("Lag60", "LagThreshold", (object)60), Tuple.Create("Lag100", "LagThreshold", (object)100),
            Tuple.Create("Lag150", "LagThreshold", (object)150), Tuple.Create("Lag200", "LagThreshold", (object)200) };
        foreach (var sg in segs) {
            var rb = F<RadioButton>(sg.Item1); var field = typeof(Settings).GetField(sg.Item2); object val = sg.Item3;
            rb.IsChecked = field.GetValue(settings).Equals(val);
            string reapplyFor = sg.Item2;
            rb.Checked += (s, e) => { field.SetValue(settings, val); settings.Save(); if (game == null) Tb("PingSub").Text = PingLabel(); if (reapplyFor == "GamePriority") ReapplyBoost(); };
        }

        RefreshSlow();
        F<Button>("BtnAddSlow").Click += (s, e) => {
            var dlg = new OpenFileDialog { Filter = "Apps (*.exe)|*.exe", Title = "Choose the .exe file of the app to slow down during your sessions" };
            if (dlg.ShowDialog(win) != true) return;
            string name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
            if (!settings.SlowApps.Contains(name, StringComparer.OrdinalIgnoreCase)) { settings.SlowApps.Add(name); settings.Save(); RefreshSlow(); }
        };
        F<Button>("BtnRemoveSlow").Click += (s, e) => {
            var sel = F<ListBox>("SlowList").SelectedItem as string;
            if (sel != null) { settings.SlowApps.Remove(sel); settings.Save(); RefreshSlow(); }
        };
        F<Button>("BtnResetSlow").Click += (s, e) => { settings.SlowApps = new List<string>(Settings.DefaultSlowApps); settings.Save(); RefreshSlow(); };

        var startup = F<CheckBox>("OptStartup");
        string startCmd = "\"" + (File.Exists(AdminTask.Installed) ? AdminTask.Installed : Sys.ExePath) + "\"";   // opens the window at Windows startup (no --tray: the user chose to see it)
        Action<bool> runKey = on => { try { using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) { if (on) k.SetValue("BrainUp", startCmd); else k.DeleteValue("BrainUp", false); } } catch { } };
        Func<bool> runKeyOn = () => Sys.RegValue(Registry.CurrentUser, RunKey, "BrainUp") != null;
        if (!capture) {
            if (Sys.RegValue(Registry.CurrentUser, RunKey, "GameBoost") != null)   // old name: keep launch-with-Windows, with the new .exe
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) { k.DeleteValue("GameBoost", false); k.SetValue("BrainUp", startCmd); }
            if (!settings.StartupDone) { runKey(true); settings.StartupDone = true; settings.Save(); }   // first run: start with Windows by default
        }
        startup.IsChecked = runKeyOn();
        RoutedEventHandler sh = (s, e) => runKey(startup.IsChecked == true);
        startup.Checked += sh; startup.Unchecked += sh;

        RefreshGames();
        F<Button>("BtnAddGame").Click += (s, e) => {
            var dlg = new OpenFileDialog { Filter = "Games (*.exe)|*.exe", Title = "Choose the .exe file of your game" };
            if (dlg.ShowDialog(win) != true) return;
            string name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
            if (!settings.Games.Contains(name, StringComparer.OrdinalIgnoreCase)) { settings.Games.Add(name); settings.Save(); RefreshGames(); }
        };
        F<Button>("BtnRemoveGame").Click += (s, e) => {
            var sel = F<ListBox>("GamesList").SelectedItem as string;
            if (sel != null) { settings.Games.Remove(sel); settings.Save(); RefreshGames(); }
        };

        Tb("AdminInfo").Text = AdminTask.Error != null ? "BrainUp has administrator rights this time, but couldn't set itself up to always open this way: " + AdminTask.Error
                             : Sys.IsAdmin ? "BrainUp has administrator rights: all options are active. From now on it opens this way every time, with no prompt."
                                           : "Without administrator rights, BrainUp can't pause Windows Update and indexing, or clear standby memory. Everything else works normally. Restart it as administrator once: it then keeps a protected copy in Program Files and always opens as administrator.";
        F<Button>("BtnAdmin").Visibility = Sys.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        F<Button>("BtnAdmin").Click += (s, e) => {
            try {
                App.ReleaseInstance();
                Process.Start(new ProcessStartInfo(Sys.ExePath, "--relaunch") { UseShellExecute = true, Verb = "runas" });
                Quit();
            } catch (Win32Exception) { }   // the user declined the Windows prompt
        };
        F<Button>("BtnReset").Click += (s, e) => {
            if (MessageBox.Show(win, "Put every performance tweak back to how Windows ships?\n\nThis stops any active boost and undoes BrainUp's tweaks: power plan, turbo, cores, game settings, animations, mouse, GPU scheduling and network. It does NOT touch your privacy choices, DNS, hibernation or the cleanup. You can switch the tweaks back on anytime.",
                                "Reset to Windows defaults", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            DoReset();
        };
    }

    void DoReset() {
        if (game != null) EndGame();
        if (pcBooster.Running) StopPcBoost();
        Booster.ResetTweaks(Log);
        Status("Everything put back to Windows defaults. Restart the PC to finish resetting GPU scheduling.");
        RefreshHags(); RefreshScore(); SetStatus();
    }

    void RefreshSlow() {
        var lb = F<ListBox>("SlowList"); lb.Items.Clear();
        foreach (string g in settings.SlowApps) lb.Items.Add(g);
    }

    void RefreshGames() {
        var lb = F<ListBox>("GamesList"); lb.Items.Clear();
        foreach (string g in settings.Games) lb.Items.Add(g);
    }

    // ---------- Tray icon ----------
    void SetupTray() {
        tray = new WinForms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Sys.ExePath), Text = "BrainUp", Visible = true };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open BrainUp", null, (s, e) => ShowWindow());
        menu.Items.Add("Quit", null, (s, e) => Quit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (s, e) => ShowWindow();
    }

    void TrayTip(string title, string text) {
        if (tray != null && settings.Notify) tray.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.None);
    }

    // Reopening the app (double-click the .exe, tray icon) replays the brain, like at launch.
    public void ShowWindow() {
        if (!win.IsVisible && !Splash.Busy && !capture) { Splash.Start(); Splash.ThenShow(Reveal); }
        else Reveal();
    }

    public void TestReopen() { win.Hide(); ShowWindow(); }

    void Reveal() {
        win.Show();
        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
        win.Activate();
        if (pendingReset) {
            pendingReset = false;
            if (MessageBox.Show(win, "BrainUp didn't shut down cleanly last time while a boost was on, so some performance tweaks may still be applied.\n\nPut them back to Windows defaults now? (This won't touch your privacy, DNS or cleanup choices.)",
                                "A boost was left on", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) DoReset();
        }
    }

    void OnClosing(object sender, CancelEventArgs e) {
        if (quitting || capture) return;
        e.Cancel = true; win.Hide();
        if (!trayHinted) { trayHinted = true; TrayTip("BrainUp is still running", "It stays near the clock to boost your games. Right-click its icon to quit."); }
    }

    public void Quit() {
        quitting = true;
        if (game != null) EndGame();
        booster.Stop(); pcBooster.Stop(); UpdateBoostLock();
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        App.ReleaseInstance();   // a newer version that's waiting can start right away
        Application.Current.Shutdown();
    }

    // ---------- Screenshots to check the UI (--capture folder) ----------
    async void CaptureFlow() {
        win.ShowActivated = false; win.ShowInTaskbar = false; win.WindowStartupLocation = WindowStartupLocation.Manual;
        win.Left = -20000; win.Top = 0; win.Width = 1180; win.Height = 1020;
        win.Show();
        RunAnalysis(false);
        await Task.Delay(16000);
        foreach (string page in Pages) {
            F<RadioButton>("Nav" + page).IsChecked = true;
            await Task.Delay(page == "Windows" ? 7000 : 1500); Snap(page);
        }
        for (int i = 1; i <= 3; i++) {   // the rest of the Settings page
            F<ScrollViewer>("PageSettings").ScrollToVerticalOffset(900 * i);
            await Task.Delay(500); Snap("Settings" + i);
        }
        F<RadioButton>("NavHome").IsChecked = true;
        Log("[21:04] Game detected: VALORANT-Win64-Shipping", 1);
        Log("  Game CPU priority: high", 1);
        Log("  Background apps slowed down: brave, Spotify", 1);
        Log("[21:31] Lag: spike at 186 ms (average 38 ms)", 2);
        ShowStatus(true, "Boost on", "VALORANT", "Playing since 21:04. Everything is restored when you quit the game.",
                   new[] { "Game at high priority", "High performance", "Game Mode", "Background apps held back" });
        await Task.Delay(500); Snap("HomeGame");
        Application.Current.Shutdown();
    }

    void Snap(string name) {
        var root = (FrameworkElement)win.Content; root.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(System.IO.Path.Combine(captureDir, name + ".png"))) enc.Save(f);
    }
}

static class SelfTest {
    public static int Run() {
        var fails = new List<string>();
        Action<bool, string> check = (c, m) => { if (!c) fails.Add(m); };
        var none = new List<string>();
        check(Games.IsGame("cs2", null, none), "cs2");
        check(Games.IsGame("foo", @"D:\SteamLibrary\steamapps\common\Elden Ring\eldenring.exe", none), "Steam path");
        check(!Games.IsGame("chrome", @"C:\Program Files\Google\Chrome\chrome.exe", none), "chrome");
        check(!Games.IsGame("EpicGamesLauncher", @"C:\Program Files\Epic Games\Launcher\EpicGamesLauncher.exe", none), "launcher");
        check(Games.IsGame("MyGame", @"E:\Games\MyGame.exe", new List<string> { "mygame" }), "added game");
        check(Games.Pretty("VALORANT-Win64-Shipping") == "VALORANT" && Games.Pretty("FortniteClient-Win64-Shipping") == "Fortnite" && Games.Pretty("cs2") == "cs2", "Pretty");
        int sig, ch; string band;
        check(Net.ReadWifi("    SSID                   : Box\r\n    Bande                  : 2,4 GHz\r\n    Canal                  : 6\r\n    Signal                 : 58%\r\n", out sig, out band, out ch)
              && sig == 58 && band == "2,4 GHz" && ch == 6, "ReadWifi");
        var task = new System.Xml.XmlDocument(); task.LoadXml(AdminTask.Xml(@"C:\A & B\BrainUp.exe", "PC\\me"));
        check(task.GetElementsByTagName("Command")[0].InnerText == @"C:\A & B\BrainUp.exe", "AdminTask.Xml");
        check(AdminTask.IsNewer(Sys.ExePath, @"C:\missing\BrainUp.exe") && !AdminTask.IsNewer(Sys.ExePath, Sys.ExePath), "AdminTask.IsNewer");
        using (var ping = Process.Start(new ProcessStartInfo("ping.exe", "-n 20 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) {
            var g = new ProcGroup(); g.Ids.Add(ping.Id);
            bool slowed = ProcWatch.SetSlow(g, true) == 1 && ping.PriorityClass == ProcessPriorityClass.BelowNormal && new ProcWatch().Sample().Any(x => x.Ids.Contains(ping.Id) && x.Slowed);
            ping.Refresh(); check(slowed && ProcWatch.SetSlow(g, false) == 1 && ping.PriorityClass == ProcessPriorityClass.Normal, "ProcWatch.SetSlow");
            ping.Kill();
        }
        check(!Net.ReadWifi("Aucune interface sans fil", out sig, out band, out ch), "ReadWifi no Wi-Fi");
        check(Net.Neighbours("    Canal : 6\r\n    Canal : 11\r\n    Canal : 6\r\n    Channel : 6\r\n", 6) == 2, "Neighbours");
        var p = PingStats.Of(new[] { 10, 20, -1, 30 });
        check(p.Avg == 20 && p.Max == 30 && p.Loss == 25 && p.Jitter == 10, "PingStats");
        check(PingStats.Of(new[] { -1, -1 }).Loss == 100 && !PingStats.Of(new[] { -1 }).Has, "PingStats lost");
        string adv = Advisor.SelfCheck(); check(adv == null, "Advisor : " + adv);
        int tc;
        check(Temps.ParseAcpi("3032", out tc) && tc == 30, "ParseAcpi");
        check(!Temps.ParseAcpi("0", out tc) && !Temps.ParseAcpi("", out tc), "ParseAcpi empty");
        check(Temps.ParseSmi("\r\n45\r\n", out tc) && tc == 45, "ParseSmi");
        check(Temps.ParseSmi("46.77", out tc) && tc == 47, "ParseSmi decimal");
        check(!Temps.ParseSmi("N/A", out tc), "ParseSmi N/A");
        Console.WriteLine(fails.Count == 0 ? "SelfTest OK" : "FAIL: " + string.Join(", ", fails));
        return fails.Count == 0 ? 0 : 1;
    }

    // Actually runs the boost on this process, then checks everything is restored.
    // Actually runs the PC boost then a game boost (this process), and checks everything is restored.
    public static int Boost() {
        Func<string> snap = () => {
            var m = new int[3]; Native.SystemParametersInfo(3, 0, m, 0);
            var st = new Native.ACCESSFLAGS { cbSize = 8 }; Native.SystemParametersInfo(0x3A, 8, ref st, 0);
            int anim = 0; Native.SystemParametersInfo(0x1042, 0, ref anim, 0);
            var ai = new Native.ANIMATIONINFO { cbSize = 8 }; Native.SystemParametersInfo(0x48, 8, ref ai, 0);
            object tr = Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency");
            Func<string, string> cores = scheme => string.Join("/", System.Text.RegularExpressions.Regex.Matches(
                Sys.Run(Sys.PowerCfg, "/qh " + scheme + " SUB_PROCESSOR CPMINCORES"), "0x[0-9a-fA-F]{8}").Cast<System.Text.RegularExpressions.Match>().Skip(3).Select(x => x.Value));
            const string mm = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
            object sr = Sys.RegValue(Registry.LocalMachine, mm, "SystemResponsiveness"), nt = Sys.RegValue(Registry.LocalMachine, mm, "NetworkThrottlingIndex"),
                   ps = Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation");
            int pmin, pminDc, usb, usbDc;
            Booster.ReadPower("SUB_PROCESSOR", "PROCTHROTTLEMIN", out pmin, out pminDc);
            Booster.ReadPower("2a737441-1930-4402-8d77-b2bebba308a3", "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", out usb, out usbDc);
            object dvr = Sys.RegValue(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled");
            object pt = Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff");
            return string.Format("plan={0} mouse={1} stickykeys={2} anim={3}/{4} transparency={5} cores(current)={6} cores(perf)={7} profile={8}/{9}/{10} cpumin={11} usb={12} gamedvr={13} throttle={14}",
                Sys.ActivePlan(), string.Join(",", m), st.dwFlags, anim, ai.iMinAnimate, tr, cores("SCHEME_CURRENT"), cores("SCHEME_MIN"),
                sr == null ? "-" : sr.ToString(), nt == null ? "-" : nt.ToString(), ps == null ? "-" : ps.ToString(),
                pmin, usb, dvr == null ? "-" : dvr.ToString(), pt == null ? "-" : pt.ToString());
        };
        // --force: for the test, turns on mouse acceleration and the Sticky Keys shortcut (without saving them),
        // to check that BrainUp turns them off then restores them; everything is returned to its original state at the end.
        bool force = Environment.GetCommandLineArgs().Contains("--force");
        var mouse0 = new int[3]; Native.SystemParametersInfo(3, 0, mouse0, 0);
        var sticky0 = new Native.ACCESSFLAGS { cbSize = 8 }; Native.SystemParametersInfo(0x3A, 8, ref sticky0, 0);
        if (force) {
            Native.SystemParametersInfo(4, 0, new[] { 6, 10, 1 }, 0);
            var f = new Native.ACCESSFLAGS { cbSize = 8, dwFlags = (sticky0.dwFlags | 4u) & ~1u }; Native.SystemParametersInfo(0x3B, 8, ref f, 0);
        }
        string before = snap();
        Console.WriteLine("before  : " + before);
        var s = new Settings { MouseAccel = true, WinKey = false };
        var pc = new Booster(); var game = new Booster();
        pc.Start(null, s, (t, l) => Console.WriteLine("[PC]  " + t));
        using (var me = Process.GetCurrentProcess()) game.Start(me, s, (t, l) => Console.WriteLine("[game] " + t));
        Console.WriteLine("during  : " + snap());
        game.Stop(); pc.Stop();
        string after = snap();
        Console.WriteLine("after   : " + after);
        Console.WriteLine(after == before ? "Everything restored." : "DIFFERENCE after the boost!");
        if (force) { Native.SystemParametersInfo(4, 0, mouse0, 0); Native.SystemParametersInfo(0x3B, 8, ref sticky0, 0); }
        return after == before ? 0 : 1;
    }

    // Checks the AI Assistant: shows the diagnosis and recommendations, then actually runs
    // the RAM freeing (safe) and measures the cleanup. With --force, really deletes the files.
    public static int IA() {
        bool force = Environment.GetCommandLineArgs().Contains("--force");
        var settings = Settings.Load();
        var targets = Cleaner.All();
        foreach (var t in targets.Where(x => x.Default && x.Usable)) t.Measure();
        var parts = Score.Run(new List<int>(), settings.PingTarget);
        var sample = new ProcWatch().Sample();
        int startupOn = 0; try { startupOn = StartupApps.List().Count(i => i.Enabled); } catch { }
        int ramPct; long rf, rt; Sys.Ram(out ramPct, out rf, out rt);
        var cpu = Temps.Cpu(); var gpu = Temps.Gpu();
        var f = new PcFacts {
            Note = (int)Math.Round(parts.Average(p => p.Value)),
            Boosting = false, Admin = Sys.IsAdmin,
            Junk = targets.Where(x => x.Default && x.Usable).Sum(x => x.Size),
            RamUsed = 100 - ramPct,
            PrivacyOff = Privacy.All.Count(t => !t.IsOn && (!t.Admin || Sys.IsAdmin)),
            StartupOn = startupOn,
            HeavyProcs = sample.Count(g => !g.Protected && (g.Memory > (1L << 30) || g.Cpu > 20)),
            UptimeDays = Hardware.Uptime.TotalDays,
            CpuTemp = cpu.Ok ? cpu.Celsius : 0, GpuTemp = gpu.Ok ? gpu.Celsius : 0,
        };
        var recos = Advisor.Plan(f);
        Console.WriteLine(Advisor.Headline(f.Note, recos));
        foreach (var r in recos)
            Console.WriteLine(string.Format("  [{0,2}] {1}{2}", r.Priority, r.Title, r.Button != null ? "  -> " + r.Button : "  (advice)"));
        Console.WriteLine();

        Console.WriteLine("CPU temperature: " + (cpu.Ok ? cpu.Celsius + " °C" : "– (" + cpu.Note + ")"));
        if (!cpu.Ok && Lhm.Error != null) Console.WriteLine("  LHM: " + Lhm.Error);
        Console.WriteLine("GPU temperature: " + (gpu.Ok ? gpu.Celsius + " °C" : "– (" + gpu.Note + ")"));
        Console.WriteLine();

        long mb = Tools.FreeRam(-1);
        if (Sys.IsAdmin) Native.PurgeStandby();
        Console.WriteLine("RAM action: " + mb + " MB freed" + (Sys.IsAdmin ? " (+ standby memory cleared)" : ""));

        long junk = targets.Where(x => x.Default && x.Usable && x.Size > 0).Sum(x => x.Size);
        if (force) {
            long n = targets.Where(x => x.Default && x.Usable && x.Size > 0).Sum(x => x.Clean());
            Console.WriteLine("Cleanup action: " + Sys.Size(n) + " deleted");
        } else {
            Console.WriteLine("Cleanup action: " + Sys.Size(junk) + " ready to delete (add --force to really delete)");
        }
        Console.WriteLine("iatest OK");
        return 0;
    }

    // Tests "Fast DNS" for real: shows the state before, switches to Cloudflare, then restores.
    // Needs administrator rights. Shows the netsh state at each step so reversibility can be checked.
    public static int Dns() {
        if (!Sys.IsAdmin) { Console.WriteLine("dnstest: run as administrator."); return 1; }
        Action<string> show = tag => {
            Console.WriteLine("---- " + tag + " ----");
            Console.WriteLine(Sys.Run(Sys.Netsh, "interface ipv4 show dnsservers").Trim());
        };
        show("BEFORE");
        int on = FastDns.Set(true);
        Console.WriteLine("\nFastDns.Set(true): " + on + " adapter(s); IsOn=" + FastDns.IsOn());
        show("AFTER ENABLING (expected: 1.1.1.1 / 1.0.0.1)");
        int off = FastDns.Set(false);
        Console.WriteLine("\nFastDns.Set(false): " + off + " adapter(s); IsOn=" + FastDns.IsOn());
        show("AFTER RESTORE (expected: identical to BEFORE)");
        bool ok = !FastDns.IsOn();
        Console.WriteLine(ok ? "\ndnstest OK: fast DNS enabled then restored." : "\ndnstest: DNS did not return to the automatic state!");
        return ok ? 0 : 1;
    }

    public static void DemoHistory() {
        var r = new Random(4);
        string[] games = { "VALORANT-Win64-Shipping", "VALORANT-Win64-Shipping", "cs2", "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping", "RocketLeague", "cs2" };
        for (int i = 0; i < games.Length; i++)
            History.Add(new Session { Game = games[i], Start = new DateTime(2026, 12, 1 + i, 20, 10 + i * 3, 0), Minutes = 25 + r.Next(0, 110) + 0.5,
                                      Ping = 30 + r.Next(0, 25), PingMax = 90 + r.Next(0, 120), Loss = r.Next(0, 3) });
    }
}
}
