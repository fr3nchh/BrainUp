// Copyright (c) 2026 fr3nchh - Tous droits réservés. Logiciel propriétaire, voir LICENSE.
// BrainUp : la fenêtre (MainWindow.xaml, chargée au démarrage) et ce qu'elle fait.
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

    [STAThread]
    static int Main(string[] args) {
        // LibreHardwareMonitorLib et HidSharp sont embarquées dans l'exe : on les charge depuis les ressources.
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            string file = new AssemblyName(e.Name).Name + ".dll";
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream(file)) {
                if (st == null) return null;
                var buf = new byte[st.Length]; st.Read(buf, 0, buf.Length); return Assembly.Load(buf);
            }
        };
        AppDomain.CurrentDomain.ProcessExit += (s, e) => Lhm.Close();   // décharge le pilote des capteurs
        bool capture = args.Contains("--capture");
        // Captures d'écran : dossier de données à part, avec des parties de démonstration.
        if (capture) { DataDir = System.IO.Path.Combine(args[Array.IndexOf(args, "--capture") + 1], "data"); Directory.CreateDirectory(DataDir); SelfTest.DemoHistory(); }
        if (!capture) {   // l'app s'appelait GameBoost : on reprend ses réglages et son historique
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

        bool first, solo = args.Contains("--solo");   // --solo : lancement de test, à côté du BrainUp ouvert
        mutex = new Mutex(!solo, solo ? "GameBoost.App.Solo" : "GameBoost.App.Instance", out first);
        if (solo) { capture = false; first = true; }
        if (!first && args.Contains("--relaunch")) {
            try { first = mutex.WaitOne(8000); } catch (AbandonedMutexException) { first = true; }
        }
        if (!first && !capture && OlderRunning()) {
            // Une version plus ancienne tourne encore : on lui demande de se fermer (elle remet tout comme avant), puis on prend sa place.
            try { EventWaitHandle.OpenExisting("GameBoost.App.Quit").Set(); } catch { }
            try { first = mutex.WaitOne(10000); } catch (AbandonedMutexException) { first = true; }
            if (!first) {   // trop ancienne pour savoir se fermer seule
                MessageBox.Show("Une ancienne version de BrainUp est encore ouverte.\n\nQuitte-la (clic droit sur son icône près de l'horloge, puis Quitter), puis relance BrainUp.",
                                "BrainUp", MessageBoxButton.OK, MessageBoxImage.Information);
                return 0;
            }
        }
        if (!first && !capture) {
            // BrainUp tourne déjà (peut-être caché près de l'horloge) : on lui demande de se montrer.
            try { EventWaitHandle.OpenExisting("GameBoost.App.Show").Set(); } catch { }
            return 0;
        }

        if (!capture && !args.Contains("--tray")) Splash.Start();   // le cerveau en chiffres, pendant que l'app se prépare
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // L'interface est créée avant app.Run() : sans ça, les « await » reprendraient hors du thread de la fenêtre.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var ui = new MainUi(args);
        app.DispatcherUnhandledException += (s, e) => { ui.Log("Erreur : " + e.Exception.Message, 2); e.Handled = true; };
        if (solo) {   // test : rouvre l'app au bout de 6 s (le cerveau doit rejouer), puis la quitte
            int n = 0; var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            timer.Tick += (s, e) => { if (++n == 1) ui.TestReopen(); else ui.Quit(); }; timer.Start();
        }
        else if (!capture) {
            var show = new EventWaitHandle(false, EventResetMode.AutoReset, "GameBoost.App.Show");
            var t = new Thread(() => { while (true) { show.WaitOne(); app.Dispatcher.BeginInvoke(new Action(ui.ShowWindow)); } });
            t.IsBackground = true; t.Start();
            var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "GameBoost.App.Quit");   // une version plus récente prend la place
            var q = new Thread(() => { quit.WaitOne(); app.Dispatcher.BeginInvoke(new Action(ui.Quit)); });
            q.IsBackground = true; q.Start();
        }
        app.Run();
        GC.KeepAlive(mutex);
        return 0;
    }

    public static void ReleaseInstance() { try { mutex.ReleaseMutex(); } catch { } }

    // Vrai si le BrainUp déjà ouvert vient d'un .exe plus ancien que celui-ci (après une recompilation ou une mise à jour).
    static bool OlderRunning() {
        try {
            int me = Process.GetCurrentProcess().Id; DateTime mine = File.GetLastWriteTimeUtc(Sys.ExePath);
            foreach (var p in Process.GetProcessesByName("BrainUp").Concat(Process.GetProcessesByName("GameBoost"))) {   // GameBoost : l'ancien nom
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

// Petit graphique en ligne. Les valeurs négatives sont des paquets perdus (trait rouge).
public class Spark : FrameworkElement {
    public int Keep = 60;
    public double Max;   // 0 : échelle automatique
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

// Le détail de la note du PC : une branche par domaine, plus elle va loin mieux c'est.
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
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly Window win;
    readonly Settings settings = Settings.Load();
    readonly Booster booster = new Booster();      // boost du jeu en cours
    readonly Booster pcBooster = new Booster();    // boost de tout le PC
    readonly Ping pinger = new Ping();
    readonly bool capture; readonly string captureDir;
    readonly Spark cpuSpark, ramSpark, pingSpark, netSpark;

    Process game; DateTime gameStart; List<int> samples = new List<int>(); DateTime lastAlert = DateTime.MinValue;
    long lastIdle, lastKernel, lastUser; int tick; bool pinging, analyzing, quitting, trayHinted;
    long binBytes;
    WinForms.NotifyIcon tray;
    readonly List<int> recentPings = new List<int>();      // pour la note du réseau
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
        win.SourceInitialized += (s, e) => { int on = 1; Native.DwmSetWindowAttribute(new WindowInteropHelper(win).Handle, 20, ref on, 4); };   // barre de titre sombre
        win.Closing += OnClosing;
        Application.Current.SessionEnding += (s, e) => { booster.Stop(); pcBooster.Stop(); };

        Tb("AdminText").Text = Sys.IsAdmin ? "Mode administrateur : toutes les optimisations sont actives."
                                           : "Sans droits administrateur : trois options sont inactives (voir Réglages).";
        Log("BrainUp actif. En attente d'un jeu...", 0);
        SetStatus();
        foreach (var t in cleanTargets) cleanPick[t.Name] = t.Default && t.Usable;
        var chips = F<WrapPanel>("HardwareChips");
        foreach (string hw in new[] { Hardware.Cpu(), Hardware.Gpu(), Hardware.Ram(), Hardware.Board(), Hardware.Windows() })
            chips.Children.Add(new Border { Background = Hex("#231C17"), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 8),
                                            Child = new TextBlock { Text = hw, Foreground = Ash, FontSize = 12.5 } });
        RefreshCheckup(); RefreshClean(); RefreshBin(); RefreshDisk(); RefreshScore(); RefreshTemps();
        if (settings.PcBoost && !capture) StartPcBoost();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += OnTick; timer.Start();

        if (capture) { CaptureFlow(); return; }
        SetupTray();
        if (!args.Contains("--tray")) Splash.ThenShow(Reveal);
    }

    // ---------- Journal ----------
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

    // ---------- Boucle : toutes les secondes ----------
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
        Tb("RamSub").Text = string.Format(Sys.Fr, "{0:0.0} Go libres sur {1:0} Go", free / 1024.0, totalMB / 1024.0);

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
        Tb("PingValue").Text = ms < 0 ? "perdu" : ms + " ms";
        Tb("NetLive").Text = ms < 0 ? "paquet perdu" : "maintenant : " + ms + " ms";
        if (game == null) return;
        samples.Add(ms);
        int avg = PingStats.Of(samples).Avg;
        Tb("PingSub").Text = avg >= 0 ? "moyenne de la partie : " + avg + " ms" : PingLabel();
        bool spike = (ms >= 0 && ms > settings.LagThreshold) || samples.Skip(Math.Max(0, samples.Count - 6)).Count(x => x < 0) >= 2;
        if (spike && (DateTime.Now - lastAlert).TotalSeconds >= 60) {
            lastAlert = DateTime.Now;
            Log(string.Format("[{0:HH:mm}] Lag : {1}", lastAlert, ms < 0 ? "paquets perdus" : string.Format("pic à {0} ms (moyenne {1} ms)", ms, avg)), 2);
        }
    }

    // ---------- Parties ----------
    void StartGame(Process p) {
        game = p; gameStart = DateTime.Now; samples = new List<int>();
        Log(string.Format("[{0:HH:mm}] Jeu détecté : {1}", gameStart, p.ProcessName), 1);
        booster.Start(p, settings, Log);
        SetStatus();
        TrayTip("Boost activé", Games.Pretty(p.ProcessName) + " : Windows est réglé pour ton jeu.");
        RunAnalysis(true);
    }

    void EndGame() {
        var st = PingStats.Of(samples);
        var s = new Session { Game = game.ProcessName, Start = gameStart, Minutes = Math.Round((DateTime.Now - gameStart).TotalMinutes, 1),
                              Ping = st.Avg, PingMax = st.Max, Loss = samples.Count > 0 ? st.Loss : -1 };
        History.Add(s);
        Log(string.Format(Sys.Fr, "[fin] {0} : {1:0.0} min, ping moyen {2} ms, max {3} ms, perte {4} % (noté dans l'historique)",
                          s.Game, s.Minutes, st.Avg, st.Max, st.Loss), 0);
        booster.Stop();
        Log("  Réglages remis comme avant.", 0);
        game.Dispose(); game = null;
        Tb("PingSub").Text = PingLabel();
        SetStatus(); RefreshCheckup();
    }

    string PingLabel() { return "vers Internet (" + settings.PingTarget + ")"; }

    void SetStatus() {
        var chips = new List<string>(pcBooster.Active);
        chips.AddRange(booster.Active.Where(c => !chips.Contains(c)));
        if (game != null) ShowStatus(true, pcBooster.Running ? "Jeu et PC boostés" : "Boost actif", Games.Pretty(game.ProcessName),
            string.Format("En jeu depuis {0:HH:mm}. Tout revient comme avant quand tu quittes le jeu.", gameStart), chips);
        else if (pcBooster.Running) ShowStatus(true, "PC boosté", "Tout le PC est boosté",
            settings.Auto ? "Et dès qu'un jeu se lance, BrainUp le règle en plus pour lui. Coupe l'interrupteur pour tout remettre comme avant."
                          : "Coupe l'interrupteur pour tout remettre comme avant.", chips);
        else if (settings.Auto) ShowStatus(false, "En veille", "En attente d'un jeu", "Lance un jeu : BrainUp le repère tout seul et règle Windows pour lui.", null);
        else ShowStatus(false, "Boost automatique coupé", "BrainUp ne touche à rien", "Réactive le boost automatique pour qu'il règle Windows à chaque partie.", null);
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

    // ---------- Bilan du PC ----------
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
                var b = new Button { Content = "Régler", Style = (Style)win.FindResource("Small"), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                b.Click += (s, e) => { try { Process.Start(uri); } catch { } };
                Grid.SetColumn(b, 2); row.Children.Add(b);
            }
            list.Children.Add(row);
        }
    }

    // ---------- Outils, nettoyage ----------
    void WireTools() {
        Func<Button, Task> freeRam = async b => {
            b.IsEnabled = false; Status("Libération de la RAM…");
            int skip = game != null ? game.Id : -1;
            long mb = await Task.Run(() => Tools.FreeRam(skip));
            Status(mb + " Mo de RAM libérés.");
            Log("  RAM libérée à la main : " + mb + " Mo", 1);
            b.IsEnabled = true;
        };
        F<Button>("BtnRam").Click += async (s, e) => await freeRam((Button)s);
        F<Button>("QuickRam").Click += async (s, e) => await freeRam((Button)s);
        F<Button>("QuickClean").Click += (s, e) => Go("Clean");
        F<Button>("QuickNet").Click += (s, e) => {
            bool ok = Tools.FlushDns();
            if (ok) Log("  Cache DNS vidé", 1);
            Go("Net"); RunAnalysis(false);
        };
        F<Button>("BtnAnalyze").Click += (s, e) => RunAnalysis(false);
        F<Button>("BtnRescore").Click += (s, e) => { RefreshCheckup(); RefreshScore(); };
        F<Button>("BtnReanalyze").Click += (s, e) => RefreshAdvisor();

        F<Button>("BtnOptimize").Click += async (s, e) => {
            var picks = cleanTargets.Where(t => t.Default && t.Usable && t.Size > 0).ToList();
            long junk = picks.Sum(t => t.Size);
            string msg = "BrainUp va :\n\n- libérer la RAM des applis ouvertes\n"
                + (Sys.IsAdmin ? "- vider la mémoire en attente\n" : "")
                + (junk > 0 ? "- supprimer " + Sys.Size(junk) + " de fichiers inutiles : " + string.Join(", ", picks.Select(t => t.Name.ToLower(Sys.Fr))) + "\n" : "")
                + "- vider le cache DNS\n\nTes documents, tes jeux et la corbeille ne sont pas touchés.";
            if (MessageBox.Show(win, msg, "Optimiser tout", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            var b = (Button)s; b.IsEnabled = false; Status("Optimisation…");
            int skip = game != null ? game.Id : -1;
            var r = await Task.Run(() => Tuple.Create(Tools.FreeRam(skip), Sys.IsAdmin && Native.PurgeStandby(), picks.Sum(t => t.Clean()), Tools.FlushDns()));
            var done = new List<string> { r.Item1 + " Mo de RAM libérés" };
            if (r.Item2) done.Add("mémoire en attente vidée");
            if (r.Item3 > 0) done.Add(Sys.Size(r.Item3) + " de fichiers supprimés");
            if (r.Item4) done.Add("cache DNS vidé");
            Status("Fait : " + string.Join(", ", done) + ".");
            Log("  Optimisation : " + string.Join(", ", done), 1);
            b.IsEnabled = true; RefreshClean(); RefreshDisk(); RefreshScore();
        };

        F<Button>("BtnClean").Click += async (s, e) => {
            var picks = cleanTargets.Where(t => t.Usable && cleanPick[t.Name] && t.Size > 0).ToList();
            if (picks.Count == 0) { Status("Rien à nettoyer dans ta sélection."); return; }
            string msg = "Supprimer " + Sys.Size(picks.Sum(t => t.Size)) + " ?\n\n" + string.Join("\n", picks.Select(t => "- " + t.Name + " : " + Sys.Size(t.Size)))
                       + "\n\nLes fichiers en cours d'utilisation sont ignorés.";
            if (MessageBox.Show(win, msg, "Nettoyage", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            var b = (Button)s; b.IsEnabled = false; Status("Nettoyage…");
            long n = await Task.Run(() => picks.Sum(t => t.Clean()));
            Status(Sys.Size(n) + " supprimés.");
            Log("  Nettoyage : " + Sys.Size(n) + " supprimés", 1);
            b.IsEnabled = true; RefreshClean(); RefreshDisk(); RefreshScore();
        };

        var sb = F<Button>("BtnStandby");
        sb.IsEnabled = Sys.IsAdmin;
        Tb("StandbyInfo").Text = Sys.IsAdmin ? "la mémoire gardée « au cas où », qui peut faire saccader" : "demande les droits administrateur (voir Réglages)";
        sb.Click += async (s, e) => {
            sb.IsEnabled = false;
            bool ok = await Task.Run(() => Native.PurgeStandby());
            Status(ok ? "Mémoire en attente vidée." : "Windows a refusé de vider la mémoire en attente.");
            if (ok) Log("  Mémoire en attente vidée à la main", 1);
            sb.IsEnabled = true;
        };
        F<Button>("BtnBin").Click += async (s, e) => {
            if (binBytes <= 0) { Status("La corbeille est déjà vide."); return; }
            if (MessageBox.Show(win, "Supprimer définitivement " + Sys.Size(binBytes) + " de la corbeille ?\n\nCes fichiers ne pourront plus être récupérés.",
                                "Vider la corbeille", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            long n = binBytes;
            bool ok = await Task.Run(() => Tools.EmptyRecycleBin());
            Status(ok ? "Corbeille vidée : " + Sys.Size(n) + " libérés." : "Windows n'a pas pu vider la corbeille.");
            if (ok) Log("  Corbeille vidée : " + Sys.Size(n), 1);
            RefreshBin(); RefreshDisk();
        };
        F<Button>("BtnDns").Click += (s, e) => {
            bool ok = Tools.FlushDns();
            Status(ok ? "Cache DNS vidé." : "Windows n'a pas pu vider le cache DNS.");
            if (ok) Log("  Cache DNS vidé", 1);
        };
        var fdns = F<Button>("BtnFastDns");
        fdns.IsEnabled = Sys.IsAdmin; RefreshFastDns();
        fdns.Click += async (s, e) => {
            bool on = FastDns.IsOn();
            fdns.IsEnabled = false; Status(on ? "Retour au DNS automatique…" : "Passage au DNS rapide (Cloudflare)…");
            int n = await Task.Run(() => FastDns.Set(!on));
            if (n == 0) Status("Aucune carte réseau connectée à changer.");
            else if (!on) Status("DNS rapide activé sur " + n + (n > 1 ? " cartes" : " carte") + " (Cloudflare 1.1.1.1).");
            else Status("DNS remis en automatique sur " + n + (n > 1 ? " cartes." : " carte."));
            if (n > 0) Log("  DNS rapide " + (on ? "désactivé" : "activé") + " (" + n + ")", 1);
            fdns.IsEnabled = Sys.IsAdmin; RefreshFastDns();
        };
        var hiber = F<Button>("BtnHiber");
        hiber.IsEnabled = Sys.IsAdmin; RefreshHiber();
        hiber.Click += async (s, e) => {
            bool on = HiberOn();
            hiber.IsEnabled = false; Status(on ? "Désactivation de la veille prolongée…" : "Réactivation de la veille prolongée…");
            long before = SysFree();
            await Task.Run(() => Sys.Run(Sys.PowerCfg, "/hibernate " + (on ? "off" : "on")));
            long delta = SysFree() - before;
            if (!on) Status("Veille prolongée réactivée.");
            else Status(delta > 0 ? "Veille prolongée désactivée : " + Sys.Size(delta) + " récupérés." : "Veille prolongée désactivée.");
            Log("  Veille prolongée " + (on ? "désactivée" : "réactivée"), 1);
            hiber.IsEnabled = Sys.IsAdmin; RefreshHiber(); RefreshDisk();
        };
        var rsv = F<Button>("BtnReserved");
        rsv.IsEnabled = Sys.IsAdmin; RefreshReserved();
        rsv.Click += async (s, e) => {
            rsv.IsEnabled = false;
            bool on = await Task.Run(() => ReservedOn());
            Status(on ? "Désactivation du stockage réservé…" : "Réactivation du stockage réservé…");
            long before = SysFree();
            await Task.Run(() => Sys.Run(Dism, "/Online /Set-ReservedStorageState /State:" + (on ? "Disabled" : "Enabled")));
            bool ok = Sys.LastExit == 0; long delta = SysFree() - before;
            if (!ok) Status("Windows a refusé : le stockage réservé peut être verrouillé pendant une mise à jour.");
            else if (on) Status(delta > 0 ? "Stockage réservé désactivé : " + Sys.Size(delta) + " récupérés." : "Stockage réservé désactivé (effet au prochain nettoyage de Windows).");
            else Status("Stockage réservé réactivé.");
            if (ok) Log("  Stockage réservé " + (on ? "désactivé" : "réactivé"), 1);
            rsv.IsEnabled = Sys.IsAdmin; RefreshReserved(); RefreshDisk();
        };
        F<Button>("BtnPrivacyAll").Click += (s, e) => {
            int n = 0;
            foreach (var t in Privacy.All) if (!t.IsOn && (!t.Admin || Sys.IsAdmin) && t.Set(true)) n++;
            if (n > 0) Log("  Confidentialité : " + n + " réglages coupés", 1);
            RefreshPrivacy(); RefreshScore();
        };
    }

    async void RefreshBin() {
        binBytes = await Task.Run(() => Tools.RecycleBinSize());
        Tb("BinInfo").Text = binBytes > 0 ? Sys.Size(binBytes) + " dans la corbeille." : "La corbeille est vide.";
    }

    async void RefreshClean() {
        if (cleaningScan) return;
        cleaningScan = true;
        Tb("QuickCleanSub").Text = "calcul de la place…";
        await Task.Run(() => { foreach (var t in cleanTargets) if (t.Usable) t.Measure(); });
        cleaningScan = false;

        long safe = cleanTargets.Where(t => t.Default && t.Usable).Sum(t => t.Size);
        Tb("QuickCleanSub").Text = Sys.Size(safe) + " à récupérer";
        var list = F<StackPanel>("CleanList"); list.Children.Clear();
        Action total = () => {
            long n = cleanTargets.Where(t => t.Usable && cleanPick[t.Name]).Sum(t => t.Size);
            F<Button>("BtnClean").Content = "Nettoyer la sélection (" + Sys.Size(n) + ")";
        };
        foreach (var it in cleanTargets) {
            var t = it;
            var head = new DockPanel();
            var size = new TextBlock { Text = t.Usable ? Sys.Size(t.Size) : "–", Foreground = t.Size > 0 ? Warn : Ash, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(size, Dock.Right); head.Children.Add(size);
            head.Children.Add(new TextBlock { Text = t.Name });
            var cb = new CheckBox {
                Style = (Style)win.FindResource("Toggle"), IsChecked = t.Usable && cleanPick[t.Name], IsEnabled = t.Usable, Margin = new Thickness(0, 0, 0, 16),
                Content = new StackPanel { Children = { head, new TextBlock { Text = t.Usable ? t.Note : t.Note + " Demande les droits administrateur.", Style = (Style)win.FindResource("Note") } } }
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
        Tb("DiskSub").Text = string.Format(Sys.Fr, "{0:0} Go libres sur {1:0} Go", d.AvailableFreeSpace / 1073741824.0, d.TotalSize / 1073741824.0);
        var bar = F<Border>("DiskBar"); var parent = (FrameworkElement)bar.Parent;
        bar.Width = parent.ActualWidth * used / 100; bar.Background = used > 90 ? Hex("#E06C5A") : Warn;
    }

    // ---------- Espace disque : veille prolongée + stockage réservé ----------
    static readonly string Dism = System.IO.Path.Combine(Environment.SystemDirectory, "Dism.exe");

    static long SysFree() {
        try { return new DriveInfo(System.IO.Path.GetPathRoot(Environment.SystemDirectory)).AvailableFreeSpace; } catch { return 0; }
    }
    void RefreshFastDns() {
        if (!Sys.IsAdmin) { Tb("FastDnsInfo").Text = "demande les droits administrateur (voir Réglages)"; return; }
        bool on = FastDns.IsOn();
        F<Button>("BtnFastDns").Content = on ? "DNS automatique" : "DNS rapide";
        Tb("FastDnsInfo").Text = on ? "sur Cloudflare (1.1.1.1) ; reviens en automatique si un site ne répond plus."
                                    : "bascule tes cartes réseau sur Cloudflare (1.1.1.1) : résolution des noms plus rapide. Réversible.";
    }
    static bool HiberOn() {
        var v = Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled");
        return v is int && (int)v != 0;
    }
    static bool ReservedOn() {
        string o = Sys.Run(Dism, "/Online /Get-ReservedStorageState");
        var m = System.Text.RegularExpressions.Regex.Match(o, @":\s*([01])\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value == "1" : true;   // par défaut : supposé activé
    }
    void RefreshHiber() {
        if (!Sys.IsAdmin) { Tb("HiberInfo").Text = "demande les droits administrateur (voir Réglages)"; return; }
        bool on = HiberOn();
        F<Button>("BtnHiber").Content = on ? "Désactiver" : "Réactiver";
        Tb("HiberInfo").Text = on ? "hiberfil.sys occupe plusieurs Go (≈ ta RAM). À couper si tu n'utilises jamais la mise en veille prolongée."
                                  : "veille prolongée désactivée ; l'espace est récupéré.";
    }
    async void RefreshReserved() {
        if (!Sys.IsAdmin) { Tb("ReservedInfo").Text = "demande les droits administrateur (voir Réglages)"; return; }
        Tb("ReservedInfo").Text = "lecture de l'état…";
        bool on = await Task.Run(() => ReservedOn());
        F<Button>("BtnReserved").Content = on ? "Désactiver" : "Réactiver";
        Tb("ReservedInfo").Text = on ? "Windows réserve ≈ 7 Go pour ses mises à jour. Désactiver rend la place (effet au prochain nettoyage de Windows)."
                                     : "stockage réservé désactivé.";
    }

    // ---------- Températures ----------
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
        Tb(sub).Text = t.Ok ? (t.Celsius >= 85 ? "chaud — vérifie l'aération" : t.Celsius >= 70 ? "tiède, normal en jeu" : "bonne température") : t.Note;
    }

    // ---------- Note du PC ----------
    async void RefreshScore() {
        if (scoring) return;
        scoring = true;
        var pings = recentPings.ToList();
        string target = settings.PingTarget;
        var parts = await Task.Run(() => Score.Run(pings, target));
        scoring = false;
        int note = (int)Math.Round(parts.Average(p => p.Value));
        Tb("ScoreValue").Text = note.ToString();
        Tb("ScoreTitle").Text = note >= 90 ? "Excellent état" : note >= 75 ? "Bon état" : note >= 55 ? "Peut mieux faire" : "À optimiser";
        var weak = parts.Where(p => p.Value < 100).OrderBy(p => p.Value).FirstOrDefault();
        Tb("ScoreWeak").Text = weak == null ? "Tout est au maximum." : string.Format("Le point le plus faible : {0}, {1} sur 100. Pour gagner des points, {2}.", weak.Name.ToLower(Sys.Fr), weak.Value, weak.Hint);
        F<Radar>("ScoreRadar").Set(parts);
    }

    // ---------- Assistant (IA locale) ----------
    bool advising;
    async void RefreshAdvisor() {
        if (advising) return;
        advising = true;
        Tb("AdvisorHead").Text = "Analyse de ton PC…";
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
                if (n > 0) Log("  Confidentialité : " + n + " réglages coupés", 1);
                RefreshPrivacy(); break;
            }
            case "ram": {
                b.IsEnabled = false; int skip = game != null ? game.Id : -1;
                long mb = await Task.Run(() => Tools.FreeRam(skip));
                if (Sys.IsAdmin) await Task.Run(() => Native.PurgeStandby());
                Log("  RAM libérée : " + mb + " Mo", 1); b.IsEnabled = true; break;
            }
            case "clean": {
                var picks = cleanTargets.Where(t => t.Default && t.Usable && t.Size > 0).ToList();
                if (picks.Count == 0) { Status("Rien à nettoyer."); return; }
                string msg = "Supprimer " + Sys.Size(picks.Sum(t => t.Size)) + " de fichiers inutiles ?\n\n"
                           + "Tes documents, tes jeux et la corbeille ne sont pas touchés. Les fichiers en cours d'utilisation sont ignorés.";
                if (MessageBox.Show(win, msg, "Nettoyage", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                b.IsEnabled = false;
                long n = await Task.Run(() => picks.Sum(t => t.Clean()));
                Log("  Nettoyage : " + Sys.Size(n) + " supprimés", 1);
                b.IsEnabled = true; RefreshClean(); RefreshDisk(); break;
            }
        }
        RefreshScore(); RefreshAdvisor();
    }

    // ---------- Processus ----------
    async void RefreshProcs() {
        if (sampling || F<StackPanel>("ProcList").IsMouseOver) return;   // pas de rafraîchissement sous la souris : les boutons ne bougent pas
        sampling = true;
        var all = await Task.Run(() => procs.Sample());
        sampling = false;
        Tb("ProcSummary").Text = string.Format("{0} applis et processus en cours. Les 30 qui prennent le plus de mémoire :", all.Sum(g => g.Count));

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
            var h = row(); string[] titles = { "Appli", "Nombre", "Mémoire", "Processeur", "" };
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
                var slow = new Button { Content = "Ralentir", Style = (Style)win.FindResource("Small"), Margin = new Thickness(0, 0, 8, 0),
                                        ToolTip = "Passe derrière les autres applis jusqu'à sa fermeture." };
                slow.Click += (s, e) => { int n = ProcWatch.Lower(g); Log("  " + g.Display + " ralenti (" + n + " processus)", 1); };
                var kill = new Button { Content = "Fermer", Style = (Style)win.FindResource("Small") };
                kill.Click += (s, e) => {
                    if (MessageBox.Show(win, "Fermer " + g.Display + " (" + g.Count + " processus) ?\n\nCe qui n'est pas enregistré dans cette appli sera perdu.",
                                        "Fermer une appli", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                    int n = ProcWatch.Kill(g); Log("  " + g.Display + " fermé (" + n + " processus)", 1);
                    RefreshProcs();
                };
                acts.Children.Add(slow); acts.Children.Add(kill);
                put(r, 4, acts);
            }
            list.Children.Add(line);
        }
    }

    // ---------- Windows : confidentialité, applis préinstallées ----------
    void RefreshPrivacy() {
        var list = F<StackPanel>("PrivacyList"); list.Children.Clear();
        foreach (var it in Privacy.All) {
            var t = it; bool can = !t.Admin || Sys.IsAdmin;
            var cb = new CheckBox {
                Style = (Style)win.FindResource("Toggle"), IsChecked = t.IsOn, IsEnabled = can, Margin = new Thickness(0, 0, 0, 16),
                Content = new StackPanel { Children = { new TextBlock { Text = t.Name },
                    new TextBlock { Text = can ? t.Note : t.Note + " Demande les droits administrateur (Réglages).", Style = (Style)win.FindResource("Note") } } }
            };
            RoutedEventHandler h = (s, e) => {
                bool on = cb.IsChecked == true;
                if (!t.Set(on)) { cb.IsChecked = t.IsOn; return; }
                Log("  Confidentialité : " + t.Name.ToLower(Sys.Fr) + (on ? "" : " (annulé)"), on ? 1 : 0);
                RefreshScore();
            };
            cb.Checked += h; cb.Unchecked += h;
            list.Children.Add(cb);
        }
    }

    async void RefreshBloat() {
        var list = F<StackPanel>("BloatList"); list.Children.Clear();
        Tb("BloatSummary").Text = "Recherche des applis…";
        var items = await Task.Run(() => Bloatware.List());
        Tb("BloatSummary").Text = items.Count == 0 ? "Aucune appli superflue trouvée : Windows est déjà propre." : items.Count + " applis superflues installées.";
        foreach (var it in items) {
            var b = it;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var btn = new Button { Content = "Désinstaller", Style = (Style)win.FindResource("Small"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(btn, Dock.Right); row.Children.Add(btn);
            row.Children.Add(new StackPanel { Children = { new TextBlock { Text = b.Label }, new TextBlock { Text = b.Note, Style = (Style)win.FindResource("Note"), FontSize = 12 } } });
            btn.Click += async (s, e) => {
                if (MessageBox.Show(win, "Désinstaller " + b.Label + " ?\n\nTu pourras la réinstaller depuis le Microsoft Store.", "Applis préinstallées",
                                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                btn.IsEnabled = false; btn.Content = "…";
                bool ok = await Task.Run(() => Bloatware.Remove(b));
                Log(ok ? "  " + b.Label + " désinstallée" : "  " + b.Label + " : Windows a refusé la désinstallation", ok ? 1 : 2);
                RefreshBloat();
            };
            list.Children.Add(row);
        }
    }

    // ---------- Boost de tout le PC ----------
    // Le boost du jeu est retiré puis remis par-dessus : chacun remet ainsi exactement ce qu'il a changé.
    void StartPcBoost() {
        if (pcBooster.Running) return;
        if (game != null) booster.Stop();
        Log(string.Format("[{0:HH:mm}] Boost de tout le PC", DateTime.Now), 1);
        pcBooster.Start(null, settings, Log);
        if (game != null) booster.Start(game, settings, Log);
        SetStatus();
        TrayTip("PC boosté", "Windows est réglé pour la performance. Coupe l'interrupteur pour tout remettre comme avant.");
    }

    void StopPcBoost() {
        if (!pcBooster.Running) return;
        if (game != null) booster.Stop();
        pcBooster.Stop();
        Log(string.Format("[{0:HH:mm}] Boost du PC coupé : réglages remis comme avant.", DateTime.Now), 0);
        if (game != null) booster.Start(game, settings, Log);
        SetStatus();
    }

    // ---------- Démarrage de Windows ----------
    async void RefreshStartup() {
        var list = F<StackPanel>("StartupList"); list.Children.Clear();
        Tb("StartupSummary").Text = "Lecture des applis de démarrage…";
        var items = await Task.Run(() => StartupApps.List());
        Action summary = () => Tb("StartupSummary").Text = items.Count == 0 ? "Aucune appli ne se lance avec Windows."
            : string.Format("{0} applis sur {1} se lancent avec Windows.", items.Count(i => i.Enabled), items.Count);
        summary();
        foreach (var it in items) {
            var item = it;
            var note = item.Where + (item.CanChange ? "" : " : demande les droits administrateur");
            var cb = new CheckBox {
                Style = (Style)win.FindResource("Toggle"), IsChecked = item.Enabled, IsEnabled = item.CanChange, Margin = new Thickness(0, 0, 0, 16),
                Content = new StackPanel { Children = {
                    new TextBlock { Text = item.Display, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = note, Style = (Style)win.FindResource("Note"), ToolTip = item.Command } } }
            };
            RoutedEventHandler h = (s, e) => {
                bool on = cb.IsChecked == true;
                if (!StartupApps.Set(item, on)) { cb.IsChecked = item.Enabled; return; }
                Log("  Démarrage de Windows : " + item.Display + (on ? " réactivé" : " coupé"), on ? 0 : 1);
                summary();
            };
            cb.Checked += h; cb.Unchecked += h;
            list.Children.Add(cb);
        }
    }

    // ---------- Réseau ----------
    async void RunAnalysis(bool toLog) {
        if (analyzing) return;
        analyzing = true;
        F<Button>("BtnAnalyze").IsEnabled = false; Tb("NetBusy").Text = "Analyse en cours, une dizaine de secondes…";
        string target = settings.PingTarget;
        NetResult r = await Task.Run(() => Net.Analyze(target));
        Tb("NetSignal").Text = r.Wifi ? "Wi-Fi " + r.Signal + " %" : "Câble";
        Tb("NetBand").Text = r.Wifi ? r.Band + ", canal " + r.Channel + (r.Neighbours > 0 ? ", " + r.Neighbours + " réseaux voisins dessus" : "") : "Ethernet : la connexion la plus stable";
        Tb("NetBox").Text = r.Box != null && r.Box.Has ? r.Box.Avg + " ms" : "–";
        Tb("NetInternet").Text = r.Internet.Has ? r.Internet.Avg + " ms" : "–";
        Tb("NetJitter").Text = r.Internet.Has ? r.Internet.Jitter + " ms" : "–";
        Tb("NetLoss").Text = r.Internet.Loss + " %";
        Tb("NetDown").Text = r.Mbps.ToString("0.#", Sys.Fr) + " Mbit/s";

        var adv = F<StackPanel>("NetAdvice"); adv.Children.Clear();
        if (r.Advice.Count == 0) adv.Children.Add(AdviceRow("Rien à corriger : ta connexion est propre.", true));
        foreach (string a in r.Advice) adv.Children.Add(AdviceRow(a, false));
        if (toLog) foreach (var l in r.Lines) Log(l.Key, l.Value);
        Tb("NetBusy").Text = "Dernière analyse à " + DateTime.Now.ToString("HH:mm");
        F<Button>("BtnAnalyze").IsEnabled = true;
        analyzing = false;
    }

    UIElement AdviceRow(string text, bool ok) {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = ok ? Ok : Warn, Margin = new Thickness(0, 7, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(dot, Dock.Left); row.Children.Add(dot);
        row.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        return row;
    }

    // ---------- Historique ----------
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
        var rows = new List<string[]> { new[] { "Jeu", "Parties", "Temps de jeu", "Ping moyen", "Dernière partie" } };
        rows.AddRange(totals.Select(t => new[] { Games.Pretty(t.Game), t.Count.ToString(), Duration(t.Minutes),
            t.Ping >= 0 ? Math.Round(t.Ping) + " ms" : "–", t.Last.ToString("d MMM, HH:mm", Sys.Fr) }));
        FillTable(F<Grid>("HistoryTotals"), rows);

        var recent = new List<string[]> { new[] { "Jeu", "Début", "Durée", "Ping moyen", "Ping max", "Perte" } };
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

    // ---------- Réglages ----------
    void WireSettings() {
        var map = new Dictionary<string, string> { { "AutoToggle", "Auto" }, { "OptPriority", "Priority" }, { "OptPlan", "Plan" },
            { "OptCoreParking", "CoreParking" }, { "OptGameMode", "GameMode" }, { "OptUpdates", "Updates" }, { "OptIndexing", "Indexing" },
            { "OptBackground", "Background" }, { "OptRam", "Ram" }, { "OptStandby", "Standby" }, { "OptMouseAccel", "MouseAccel" },
            { "OptStickyKeys", "StickyKeys" }, { "OptWinKey", "WinKey" }, { "OptWifiPower", "WifiPower" }, { "OptVisuals", "Visuals" },
            { "OptGameProfile", "GameProfile" }, { "OptNagle", "Nagle" }, { "OptNotify", "Notify" } };
        foreach (var kv in map) {
            var cb = F<CheckBox>(kv.Key); var field = typeof(Settings).GetField(kv.Value); bool isAuto = kv.Value == "Auto";
            cb.IsChecked = (bool)field.GetValue(settings);
            RoutedEventHandler h = (s, e) => {
                field.SetValue(settings, cb.IsChecked == true); settings.Save();
                if (isAuto) { if (!settings.Auto && game != null) EndGame(); SetStatus(); }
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
            rb.Checked += (s, e) => { field.SetValue(settings, val); settings.Save(); if (game == null) Tb("PingSub").Text = PingLabel(); };
        }

        RefreshSlow();
        F<Button>("BtnAddSlow").Click += (s, e) => {
            var dlg = new OpenFileDialog { Filter = "Applis (*.exe)|*.exe", Title = "Choisis le fichier .exe de l'appli à ralentir pendant tes parties" };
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
        if (!capture && Sys.RegValue(Registry.CurrentUser, RunKey, "GameBoost") != null)   // ancien nom : on garde le lancement avec Windows, avec le nouveau .exe
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) { k.DeleteValue("GameBoost", false); k.SetValue("BrainUp", "\"" + Sys.ExePath + "\" --tray"); }
        startup.IsChecked = Sys.RegValue(Registry.CurrentUser, RunKey, "BrainUp") != null;
        RoutedEventHandler sh = (s, e) => {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) {
                if (startup.IsChecked == true) k.SetValue("BrainUp", "\"" + Sys.ExePath + "\" --tray");
                else k.DeleteValue("BrainUp", false);
            }
        };
        startup.Checked += sh; startup.Unchecked += sh;

        RefreshGames();
        F<Button>("BtnAddGame").Click += (s, e) => {
            var dlg = new OpenFileDialog { Filter = "Jeux (*.exe)|*.exe", Title = "Choisis le fichier .exe de ton jeu" };
            if (dlg.ShowDialog(win) != true) return;
            string name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
            if (!settings.Games.Contains(name, StringComparer.OrdinalIgnoreCase)) { settings.Games.Add(name); settings.Save(); RefreshGames(); }
        };
        F<Button>("BtnRemoveGame").Click += (s, e) => {
            var sel = F<ListBox>("GamesList").SelectedItem as string;
            if (sel != null) { settings.Games.Remove(sel); settings.Save(); RefreshGames(); }
        };

        Tb("AdminInfo").Text = Sys.IsAdmin ? "BrainUp a les droits administrateur : toutes les options sont actives."
                                           : "Sans droits administrateur, BrainUp ne peut pas mettre Windows Update et l'indexation en pause, ni vider la mémoire en attente. Le reste marche normalement.";
        F<Button>("BtnAdmin").Visibility = Sys.IsAdmin ? Visibility.Collapsed : Visibility.Visible;
        F<Button>("BtnAdmin").Click += (s, e) => {
            try {
                App.ReleaseInstance();
                Process.Start(new ProcessStartInfo(Sys.ExePath, "--relaunch") { UseShellExecute = true, Verb = "runas" });
                Quit();
            } catch (Win32Exception) { }   // l'utilisateur a refusé la demande de Windows
        };
    }

    void RefreshSlow() {
        var lb = F<ListBox>("SlowList"); lb.Items.Clear();
        foreach (string g in settings.SlowApps) lb.Items.Add(g);
    }

    void RefreshGames() {
        var lb = F<ListBox>("GamesList"); lb.Items.Clear();
        foreach (string g in settings.Games) lb.Items.Add(g);
    }

    // ---------- Icône près de l'horloge ----------
    void SetupTray() {
        tray = new WinForms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Sys.ExePath), Text = "BrainUp", Visible = true };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Ouvrir BrainUp", null, (s, e) => ShowWindow());
        menu.Items.Add("Quitter", null, (s, e) => Quit());
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (s, e) => ShowWindow();
    }

    void TrayTip(string title, string text) {
        if (tray != null && settings.Notify) tray.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.None);
    }

    // Rouvrir l'app (double-clic sur le .exe, icône près de l'horloge) rejoue le cerveau, comme au lancement.
    public void ShowWindow() {
        if (!win.IsVisible && !Splash.Busy && !capture) { Splash.Start(); Splash.ThenShow(Reveal); }
        else Reveal();
    }

    public void TestReopen() { win.Hide(); ShowWindow(); }

    void Reveal() {
        win.Show();
        if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
        win.Activate();
    }

    void OnClosing(object sender, CancelEventArgs e) {
        if (quitting || capture) return;
        e.Cancel = true; win.Hide();
        if (!trayHinted) { trayHinted = true; TrayTip("BrainUp tourne toujours", "Il reste près de l'horloge pour booster tes jeux. Clic droit sur son icône pour le quitter."); }
    }

    public void Quit() {
        quitting = true;
        if (game != null) EndGame();
        booster.Stop(); pcBooster.Stop();
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        App.ReleaseInstance();   // une nouvelle version qui attend peut démarrer tout de suite
        Application.Current.Shutdown();
    }

    // ---------- Captures d'écran pour vérifier l'interface (--capture dossier) ----------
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
        for (int i = 1; i <= 3; i++) {   // la suite de la page Réglages
            F<ScrollViewer>("PageSettings").ScrollToVerticalOffset(900 * i);
            await Task.Delay(500); Snap("Settings" + i);
        }
        F<RadioButton>("NavHome").IsChecked = true;
        Log("[21:04] Jeu détecté : VALORANT-Win64-Shipping", 1);
        Log("  Priorité CPU du jeu : haute", 1);
        Log("  Applis de fond ralenties : brave, Spotify", 1);
        Log("[21:31] Lag : pic à 186 ms (moyenne 38 ms)", 2);
        ShowStatus(true, "Boost actif", "VALORANT", "En jeu depuis 21:04. Tout revient comme avant quand tu quittes le jeu.",
                   new[] { "Jeu en priorité haute", "Performances élevées", "Mode jeu", "Applis de fond en retrait" });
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
        check(Games.IsGame("foo", @"D:\SteamLibrary\steamapps\common\Elden Ring\eldenring.exe", none), "chemin Steam");
        check(!Games.IsGame("chrome", @"C:\Program Files\Google\Chrome\chrome.exe", none), "chrome");
        check(!Games.IsGame("EpicGamesLauncher", @"C:\Program Files\Epic Games\Launcher\EpicGamesLauncher.exe", none), "launcher");
        check(Games.IsGame("MonJeu", @"E:\Jeux\MonJeu.exe", new List<string> { "monjeu" }), "jeu ajouté");
        check(Games.Pretty("VALORANT-Win64-Shipping") == "VALORANT" && Games.Pretty("FortniteClient-Win64-Shipping") == "Fortnite" && Games.Pretty("cs2") == "cs2", "Pretty");
        int sig, ch; string band;
        check(Net.ReadWifi("    SSID                   : Box\r\n    Bande                  : 2,4 GHz\r\n    Canal                  : 6\r\n    Signal                 : 58%\r\n", out sig, out band, out ch)
              && sig == 58 && band == "2,4 GHz" && ch == 6, "ReadWifi");
        check(!Net.ReadWifi("Aucune interface sans fil", out sig, out band, out ch), "ReadWifi sans Wi-Fi");
        check(Net.Neighbours("    Canal : 6\r\n    Canal : 11\r\n    Canal : 6\r\n    Channel : 6\r\n", 6) == 2, "Neighbours");
        var p = PingStats.Of(new[] { 10, 20, -1, 30 });
        check(p.Avg == 20 && p.Max == 30 && p.Loss == 25 && p.Jitter == 10, "PingStats");
        check(PingStats.Of(new[] { -1, -1 }).Loss == 100 && !PingStats.Of(new[] { -1 }).Has, "PingStats perdu");
        string adv = Advisor.SelfCheck(); check(adv == null, "Advisor : " + adv);
        int tc;
        check(Temps.ParseAcpi("3032", out tc) && tc == 30, "ParseAcpi");
        check(!Temps.ParseAcpi("0", out tc) && !Temps.ParseAcpi("", out tc), "ParseAcpi vide");
        check(Temps.ParseSmi("\r\n45\r\n", out tc) && tc == 45, "ParseSmi");
        check(Temps.ParseSmi("46.77", out tc) && tc == 47, "ParseSmi décimal");
        check(!Temps.ParseSmi("N/A", out tc), "ParseSmi N/A");
        Console.WriteLine(fails.Count == 0 ? "SelfTest OK" : "ÉCHEC : " + string.Join(", ", fails));
        return fails.Count == 0 ? 0 : 1;
    }

    // Lance vraiment le boost sur ce processus, puis vérifie que tout est remis comme avant.
    // Lance vraiment le boost du PC puis celui d'un jeu (ce processus), et vérifie que tout est remis comme avant.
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
            return string.Format("plan={0} souris={1} rémanentes={2} anim={3}/{4} transparence={5} cœurs(actuel)={6} cœurs(perf)={7} profil={8}/{9}/{10}",
                Sys.ActivePlan(), string.Join(",", m), st.dwFlags, anim, ai.iMinAnimate, tr, cores("SCHEME_CURRENT"), cores("SCHEME_MIN"),
                sr == null ? "-" : sr.ToString(), nt == null ? "-" : nt.ToString(), ps == null ? "-" : ps.ToString());
        };
        // --force : allume pour le test l'accélération de la souris et le raccourci des touches rémanentes (sans l'enregistrer),
        // pour vérifier que BrainUp les coupe puis les remet ; tout est remis à l'état d'origine à la fin.
        bool force = Environment.GetCommandLineArgs().Contains("--force");
        var mouse0 = new int[3]; Native.SystemParametersInfo(3, 0, mouse0, 0);
        var sticky0 = new Native.ACCESSFLAGS { cbSize = 8 }; Native.SystemParametersInfo(0x3A, 8, ref sticky0, 0);
        if (force) {
            Native.SystemParametersInfo(4, 0, new[] { 6, 10, 1 }, 0);
            var f = new Native.ACCESSFLAGS { cbSize = 8, dwFlags = (sticky0.dwFlags | 4u) & ~1u }; Native.SystemParametersInfo(0x3B, 8, ref f, 0);
        }
        string before = snap();
        Console.WriteLine("avant   : " + before);
        var s = new Settings { MouseAccel = true, WinKey = false };
        var pc = new Booster(); var game = new Booster();
        pc.Start(null, s, (t, l) => Console.WriteLine("[PC]  " + t));
        using (var me = Process.GetCurrentProcess()) game.Start(me, s, (t, l) => Console.WriteLine("[jeu] " + t));
        Console.WriteLine("pendant : " + snap());
        game.Stop(); pc.Stop();
        string after = snap();
        Console.WriteLine("après   : " + after);
        Console.WriteLine(after == before ? "Tout est remis comme avant." : "DIFFÉRENCE après le boost !");
        if (force) { Native.SystemParametersInfo(4, 0, mouse0, 0); Native.SystemParametersInfo(0x3B, 8, ref sticky0, 0); }
        return after == before ? 0 : 1;
    }

    // Vérifie l'Assistant IA : affiche le diagnostic et les recommandations, puis exécute pour de vrai
    // la libération de la RAM (sans risque) et mesure le nettoyage. Avec --force, supprime vraiment les fichiers.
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
            Console.WriteLine(string.Format("  [{0,2}] {1}{2}", r.Priority, r.Title, r.Button != null ? "  -> " + r.Button : "  (conseil)"));
        Console.WriteLine();

        Console.WriteLine("Température CPU : " + (cpu.Ok ? cpu.Celsius + " °C" : "– (" + cpu.Note + ")"));
        if (!cpu.Ok && Lhm.Error != null) Console.WriteLine("  LHM : " + Lhm.Error);
        Console.WriteLine("Température GPU : " + (gpu.Ok ? gpu.Celsius + " °C" : "– (" + gpu.Note + ")"));
        Console.WriteLine();

        long mb = Tools.FreeRam(-1);
        if (Sys.IsAdmin) Native.PurgeStandby();
        Console.WriteLine("Action RAM : " + mb + " Mo libérés" + (Sys.IsAdmin ? " (+ mémoire en attente vidée)" : ""));

        long junk = targets.Where(x => x.Default && x.Usable && x.Size > 0).Sum(x => x.Size);
        if (force) {
            long n = targets.Where(x => x.Default && x.Usable && x.Size > 0).Sum(x => x.Clean());
            Console.WriteLine("Action Nettoyage : " + Sys.Size(n) + " supprimés");
        } else {
            Console.WriteLine("Action Nettoyage : " + Sys.Size(junk) + " prêts à supprimer (ajoute --force pour supprimer vraiment)");
        }
        Console.WriteLine("iatest OK");
        return 0;
    }

    // Teste le « DNS rapide » en vrai : montre l'état avant, bascule sur Cloudflare, puis restaure.
    // Demande les droits administrateur. Affiche l'état netsh à chaque étape pour qu'on vérifie la réversibilité.
    public static int Dns() {
        if (!Sys.IsAdmin) { Console.WriteLine("dnstest : lance en administrateur."); return 1; }
        Action<string> show = tag => {
            Console.WriteLine("---- " + tag + " ----");
            Console.WriteLine(Sys.Run(Sys.Netsh, "interface ipv4 show dnsservers").Trim());
        };
        show("AVANT");
        int on = FastDns.Set(true);
        Console.WriteLine("\nFastDns.Set(true) : " + on + " carte(s) ; IsOn=" + FastDns.IsOn());
        show("APRÈS ACTIVATION (attendu : 1.1.1.1 / 1.0.0.1)");
        int off = FastDns.Set(false);
        Console.WriteLine("\nFastDns.Set(false) : " + off + " carte(s) ; IsOn=" + FastDns.IsOn());
        show("APRÈS RESTAURATION (attendu : identique à AVANT)");
        bool ok = !FastDns.IsOn();
        Console.WriteLine(ok ? "\ndnstest OK : DNS rapide activé puis restauré." : "\ndnstest : le DNS n'est pas revenu à l'état automatique !");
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
