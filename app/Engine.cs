// Copyright (c) 2026 fr3nchh - Tous droits réservés. Logiciel propriétaire, voir LICENSE.
// BrainUp : le moteur (détection des jeux, boost, réseau, bilan du PC, historique).
// C# 5 : se compile avec le csc fourni avec Windows (voir build.ps1).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BrainUp {

static class Native {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("psapi.dll")] public static extern bool EmptyWorkingSet(IntPtr h);
    [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    [StructLayout(LayoutKind.Sequential)]
    public struct POWER { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int LifeTime, FullLifeTime; }
    [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out POWER p);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct DEVMODE {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Ansi)] static extern bool EnumDisplaySettings(string dev, int mode, ref DEVMODE dm);

    // Écran principal : { fréquence actuelle, fréquence max disponible dans la même définition }
    public static int[] RefreshRates() {
        var d = new DEVMODE(); d.dmSize = (short)Marshal.SizeOf(d);
        if (!EnumDisplaySettings(null, -1, ref d)) return new[] { 0, 0 };
        int cur = d.dmDisplayFrequency, w = d.dmPelsWidth, h = d.dmPelsHeight, max = cur;
        for (int i = 0; EnumDisplaySettings(null, i, ref d); i++)
            if (d.dmPelsWidth == w && d.dmPelsHeight == h && d.dmDisplayFrequency > max) max = d.dmDisplayFrequency;
        return new[] { cur, max };
    }

    // Réglages d'accessibilité et de souris (SystemParametersInfo). winIni = 2 : appliqué tout de suite mais pas enregistré,
    // donc tout revient de soi-même à la prochaine session Windows si BrainUp est coupé net.
    [StructLayout(LayoutKind.Sequential)] public struct ACCESSFLAGS { public uint cbSize, dwFlags; }
    [StructLayout(LayoutKind.Sequential)] public struct ANIMATIONINFO { public uint cbSize; public int iMinAnimate; }
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, int[] v, uint winIni);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, ref ACCESSFLAGS v, uint winIni);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, ref ANIMATIONINFO v, uint winIni);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, ref int v, uint winIni);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, IntPtr v, uint winIni);

    public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(string name);

    [DllImport("dnsapi.dll")] public static extern bool DnsFlushResolverCache();
    [StructLayout(LayoutKind.Sequential)] public struct SHQUERYRBINFO { public int cbSize; public long i64Size, i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

    // Vider la liste de mémoire « en attente » (standby) : demande les droits administrateur.
    [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int cls, ref int info, int len);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string sys, string name, out long luid);
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TOKEN_PRIV { public int Count; public long Luid; public int Attr; }
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIV n, int len, IntPtr prev, IntPtr retLen);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
    // Prévient Windows qu'un réglage a changé (ex. la transparence), pour qu'il l'applique tout de suite.
    public static void BroadcastSettingChange(string what) { IntPtr r; SendMessageTimeout((IntPtr)0xFFFF, 0x1A, IntPtr.Zero, what, 2, 1000, out r); }

    public static bool PurgeStandby() {
        IntPtr t;
        using (var me = Process.GetCurrentProcess())
            if (!OpenProcessToken(me.Handle, 0x28, out t)) return false;   // TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY
        try {
            var p = new TOKEN_PRIV { Count = 1, Attr = 2 };              // SE_PRIVILEGE_ENABLED
            if (!LookupPrivilegeValue(null, "SeProfileSingleProcessPrivilege", out p.Luid)) return false;
            if (!AdjustTokenPrivileges(t, false, ref p, 0, IntPtr.Zero, IntPtr.Zero) || Marshal.GetLastWin32Error() != 0) return false;
            int purge = 4;                                               // MemoryPurgeStandbyList
            return NtSetSystemInformation(80, ref purge, 4) == 0;        // SystemMemoryListInformation
        } finally { CloseHandle(t); }
    }
}

static class Sys {
    public static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    public static readonly bool IsAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    public static readonly string PowerCfg = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
    public static readonly string Netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");
    public static string ExePath { get { return Assembly.GetExecutingAssembly().Location; } }

    // Lance un outil de Windows sans fenêtre et renvoie ce qu'il écrit.
    public static string Run(string file, string args) {
        var psi = new ProcessStartInfo(file, args);
        psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        using (var p = Process.Start(psi)) { var err = p.StandardError.ReadToEndAsync(); string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); err.Wait(); LastExit = p.ExitCode; return o; }
    }
    [ThreadStatic] public static int LastExit;

    public static void Ram(out int freePct, out long freeMB, out long totalMB) {
        var m = new Native.MEMORYSTATUSEX(); m.dwLength = (uint)Marshal.SizeOf(m);
        Native.GlobalMemoryStatusEx(ref m);
        totalMB = (long)(m.ullTotalPhys / 1048576); freeMB = (long)(m.ullAvailPhys / 1048576);
        freePct = totalMB > 0 ? (int)Math.Round(100.0 * freeMB / totalMB) : 0;
    }

    public static string ProcessPath(int pid) {
        IntPtr h = Native.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION : marche aussi sur les jeux protégés
        if (h == IntPtr.Zero) return null;
        try { var sb = new StringBuilder(1024); int n = sb.Capacity; return Native.QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { Native.CloseHandle(h); }
    }

    public static Process Foreground() {
        uint pid; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
        if (pid == 0) return null;
        try { return Process.GetProcessById((int)pid); } catch { return null; }
    }

    public static bool Exited(Process p) {
        try { return p.HasExited; }
        catch { try { using (Process.GetProcessById(p.Id)) return false; } catch { return true; } }
    }

    public static object RegValue(RegistryKey root, string path, string name) {
        using (var k = root.OpenSubKey(path)) return k == null ? null : k.GetValue(name);
    }

    public static string ActivePlan() {
        var m = Regex.Match(Run(PowerCfg, "/getactivescheme"), "[0-9a-fA-F]{8}-[0-9a-fA-F-]{27}");
        return m.Success ? m.Value : null;
    }

    public static string Size(long bytes) {
        if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.0", Fr) + " Go";
        return Math.Round(bytes / 1048576.0).ToString(Fr) + " Mo";
    }
}

public class Settings {
    public static readonly string[] DefaultSlowApps = { "chrome", "msedge", "firefox", "opera", "brave", "OneDrive", "Teams", "ms-teams", "Dropbox",
        "GoogleDriveFS", "steamwebhelper", "EpicGamesLauncher", "Spotify", "Creative Cloud", "AdobeIPCBroker" };   // pas Discord : il sert au vocal

    // Pendant une partie
    public bool Auto = true, Priority = true, Plan = true, CoreParking = true, GameMode = true, Updates = true, Indexing = true,
                Background = true, Ram = true, Standby = true, MouseAccel = false, StickyKeys = true, WinKey = false, WifiPower = true,
                GameProfile = true, Nagle = true;
    // Boost de tout le PC
    public bool PcBoost = false, Visuals = true;
    // L'app
    public bool Notify = true;
    public string GamePriority = "High", PingTarget = "1.1.1.1";
    public int LagThreshold = 100;
    public List<string> Games = new List<string>();
    public List<string> SlowApps = new List<string>(DefaultSlowApps);

    static string FilePath { get { return Path.Combine(App.DataDir, "settings.ini"); } }
    static IEnumerable<FieldInfo> Fields() { return typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance); }

    public static Settings Load() {
        var s = new Settings();
        if (!File.Exists(FilePath)) return s;
        foreach (string line in File.ReadAllLines(FilePath)) {
            int i = line.IndexOf('='); if (i < 0) continue;
            string k = line.Substring(0, i), v = line.Substring(i + 1);
            if (k == "game") { if (v.Length > 0) s.Games.Add(v); continue; }   // ancien format
            var f = typeof(Settings).GetField(k, BindingFlags.Public | BindingFlags.Instance);
            if (f == null) continue;
            int n;
            if (f.FieldType == typeof(bool)) f.SetValue(s, v == "1");
            else if (f.FieldType == typeof(int) && int.TryParse(v, out n)) f.SetValue(s, n);
            else if (f.FieldType == typeof(string)) f.SetValue(s, v);
            else if (f.FieldType == typeof(List<string>)) f.SetValue(s, v.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList());
        }
        return s;
    }

    public void Save() {
        var lines = new List<string>();
        foreach (var f in Fields()) {
            object v = f.GetValue(this);
            if (v is bool) lines.Add(f.Name + "=" + ((bool)v ? "1" : "0"));
            else if (v is List<string>) lines.Add(f.Name + "=" + string.Join("|", (List<string>)v));
            else lines.Add(f.Name + "=" + v);
        }
        File.WriteAllLines(FilePath, lines);
    }
}

static class Games {
    static readonly string[] Known = { "FortniteClient-Win64-Shipping", "VALORANT-Win64-Shipping", "cs2", "League of Legends",
        "RocketLeague", "r5apex", "GTA5", "Minecraft.Windows", "javaw", "FC25", "RobloxPlayerBeta" };
    static readonly Regex Dirs = new Regex(@"steamapps\\common|Epic Games|Riot Games|Ubisoft Game Launcher\\games|EA Games|XboxGames|Battle\.net", RegexOptions.IgnoreCase);
    static readonly Regex NotGame = new Regex("Launcher|Helper|CrashReport", RegexOptions.IgnoreCase);

    public static bool IsGame(string name, string path, IList<string> extra) {
        if (Known.Contains(name, StringComparer.OrdinalIgnoreCase) || extra.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        return path != null && Dirs.IsMatch(path) && !NotGame.IsMatch(path);
    }

    // « VALORANT-Win64-Shipping » -> « VALORANT »
    public static string Pretty(string name) {
        string n = Regex.Replace(name, @"(-Win64)?-Shipping$|Client(-Win64-Shipping)?$", "", RegexOptions.IgnoreCase).Trim('-', ' ');
        return n.Length > 0 ? n : name;
    }
}

public class PingStats {
    public int Avg = -1, Max = -1, Loss, Jitter;
    public bool Has { get { return Avg >= 0; } }

    // Échantillons en ms, -1 pour un paquet perdu.
    public static PingStats Of(IList<int> s) {
        var r = new PingStats(); var ok = s.Where(x => x >= 0).ToList();
        if (s.Count > 0) r.Loss = (int)Math.Round(100.0 * (s.Count - ok.Count) / s.Count);
        if (ok.Count > 0) {
            r.Avg = (int)Math.Round(ok.Average()); r.Max = ok.Max();
            if (ok.Count > 1) { double j = 0; for (int i = 1; i < ok.Count; i++) j += Math.Abs(ok[i] - ok[i - 1]); r.Jitter = (int)Math.Round(j / (ok.Count - 1)); }
        }
        return r;
    }
}

public class Finding {
    public string Text, Uri; public bool Ok;
    public Finding(string text, string uri, bool ok) { Text = text; Uri = uri; Ok = ok; }
}

public class NetResult {
    public bool Wifi; public int Signal, Channel, Neighbours; public string Band = "?";
    public PingStats Internet, Box; public double Mbps;
    public List<KeyValuePair<string, int>> Lines = new List<KeyValuePair<string, int>>();   // pour le journal (0 normal, 1 ok, 2 alerte)
    public List<string> Advice = new List<string>();
    public void Line(string t) { Lines.Add(new KeyValuePair<string, int>(t, 0)); }
    public void Warn(string t) { Lines.Add(new KeyValuePair<string, int>("  -> " + t, 2)); Advice.Add(t); }
}

static class Net {
    // Lit la sortie de « netsh wlan show interfaces » (français ou anglais).
    public static bool ReadWifi(string text, out int signal, out string band, out int channel) {
        signal = 0; band = "?"; channel = 0;
        var m = Regex.Match(text, @"(?m)^\s*Signal\s*:\s*(\d+)\s*%");
        if (!m.Success) return false;
        signal = int.Parse(m.Groups[1].Value);
        m = Regex.Match(text, @"(?m)^\s*(Bande|Band)\s*:\s*(.+?)\s*$"); if (m.Success) band = m.Groups[2].Value;
        m = Regex.Match(text, @"(?m)^\s*(Canal|Channel)\s*:\s*(\d+)"); if (m.Success) channel = int.Parse(m.Groups[2].Value);
        return true;
    }

    // Autres points d'accès sur le même canal, d'après « netsh wlan show networks mode=bssid ».
    public static int Neighbours(string text, int channel) {
        int same = Regex.Matches(text, @"(?m)^\s*(Canal|Channel)\s*:\s*(\d+)").Cast<Match>().Count(m => int.Parse(m.Groups[2].Value) == channel);
        return Math.Max(0, same - 1);   // -1 : ta propre box est dans la liste
    }

    public static List<int> PingMany(string host, int count) {
        var r = new List<int>();
        using (var p = new Ping())
            for (int i = 0; i < count; i++) {
                try { var x = p.Send(host, 1000); r.Add(x.Status == IPStatus.Success ? (int)x.RoundtripTime : -1); } catch { r.Add(-1); }
            }
        return r;
    }

    static IEnumerable<NetworkInterface> Connected() {
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up
            && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel
            && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)));
    }

    public static string Gateway() {
        foreach (var n in Connected())
            foreach (var g in n.GetIPProperties().GatewayAddresses)
                if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) return g.Address.ToString();
        return null;
    }

    static long Received() { return Connected().Sum(n => n.GetIPv4Statistics().BytesReceived); }

    public static NetResult Analyze(string target) {
        var r = new NetResult();
        string wl = ""; try { wl = Sys.Run(Sys.Netsh, "wlan show interfaces"); } catch { }
        r.Wifi = ReadWifi(wl, out r.Signal, out r.Band, out r.Channel);
        if (r.Wifi) {
            r.Line(string.Format("  Wi-Fi : signal {0}% | bande {1} | canal {2}", r.Signal, r.Band, r.Channel));
            if (r.Signal < 70) r.Warn("Signal faible : rapproche-toi de la box ou passe en câble Ethernet.");
            if (Regex.IsMatch(r.Band, @"2[.,]4")) r.Warn("Tu es en 2.4 GHz : connecte-toi au réseau 5 GHz (moins de latence).");
            try { r.Neighbours = Neighbours(Sys.Run(Sys.Netsh, "wlan show networks mode=bssid"), r.Channel); } catch { }
            if (r.Neighbours >= 3) r.Warn(string.Format("{0} autres réseaux Wi-Fi sont sur ton canal {1} : change de canal dans l'interface de ta box.", r.Neighbours, r.Channel));
        } else {
            r.Line("  Réseau : câble Ethernet");
        }

        r.Internet = PingStats.Of(PingMany(target, 10));
        string gw = Gateway();
        if (gw != null) r.Box = PingStats.Of(PingMany(gw, 10));
        if (!r.Internet.Has) { r.Warn("Internet ne répond pas au ping (" + target + ")."); return r; }
        r.Line(string.Format("  Ping Internet : {0} ms | gigue {1} ms | perte {2} %", r.Internet.Avg, r.Internet.Jitter, r.Internet.Loss));
        if (r.Box != null && r.Box.Has) {
            r.Line(string.Format("  Ping vers la box : {0} ms", r.Box.Avg));
            if (r.Box.Avg > 10 || r.Box.Loss > 0) r.Warn("Le problème est entre ton PC et ta box (Wi-Fi), pas chez ton opérateur.");
            else if (r.Internet.Avg > 60) r.Warn("Ta box répond bien : la latence vient de ta connexion Internet ou du serveur du jeu.");
        }
        if (r.Internet.Loss > 0) r.Warn("Des paquets se perdent : en jeu, ça donne des téléportations et des tirs qui ne comptent pas.");
        if (r.Internet.Jitter > 15) r.Warn("Le ping varie beaucoup : un téléchargement ou un autre appareil charge la connexion.");

        long a = Received(); System.Threading.Thread.Sleep(1000); long b = Received();
        r.Mbps = Math.Round((b - a) * 8 / 1e6, 1);
        if (r.Mbps > 5) r.Warn(string.Format(Sys.Fr, "Ta connexion reçoit déjà {0} Mbit/s : quelque chose télécharge (Steam, un navigateur, un autre appareil ?).", r.Mbps));
        return r;
    }
}

static class Checkup {
    // Ce qui bride le PC sans que tu le saches. Uri : la page des Paramètres Windows qui règle le problème.
    public static List<Finding> Run() {
        var l = new List<Finding>();
        int[] hz = Native.RefreshRates();
        if (hz[1] > hz[0]) l.Add(new Finding(string.Format("Ton écran tourne à {0} Hz alors qu'il peut monter à {1} Hz.", hz[0], hz[1]), "ms-settings:display-advanced", false));
        else if (hz[0] > 0) l.Add(new Finding(string.Format("Écran : {0} Hz, au maximum.", hz[0]), null, true));

        if (1.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled")))
            l.Add(new Finding("La Xbox Game Bar enregistre en continu en arrière-plan : la couper fait gagner des FPS.", "ms-settings:gaming-captures", false));
        if (1.Equals(Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode")))
            l.Add(new Finding("La planification GPU à accélération matérielle est coupée. Active-la, puis redémarre.", "ms-settings:display-advancedgraphics", false));
        if (0.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled")))
            l.Add(new Finding("Le Mode jeu de Windows est coupé. BrainUp l'active pendant tes parties.", "ms-settings:gaming-gamemode", false));

        Native.POWER pw;
        if (Native.GetSystemPowerStatus(out pw) && pw.ACLineStatus == 0 && pw.BatteryFlag != 128)
            l.Add(new Finding("Tu es sur batterie : branche le chargeur, sinon Windows bride le processeur et la carte graphique.", null, false));

        var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        string letter = d.Name.TrimEnd('\\', ':');
        if (d.TotalSize > 0 && d.AvailableFreeSpace < d.TotalSize / 10)
            l.Add(new Finding(string.Format("Il reste {0} sur le disque {1} : en dessous de 10 %, Windows et les jeux ralentissent.", Sys.Size(d.AvailableFreeSpace), letter), "ms-settings:storagesense", false));
        else l.Add(new Finding(string.Format("{1} libres sur le disque {0}.", letter, Sys.Size(d.AvailableFreeSpace)), null, true));

        int pct; long free, total; Sys.Ram(out pct, out free, out total);
        l.Add(new Finding(string.Format(Sys.Fr, "RAM : {0:0.0} Go libres sur {1:0} Go.", free / 1024.0, total / 1024.0), null, pct >= 20));
        return l.OrderBy(f => f.Ok).ToList();
    }
}

// Tout ce qui est changé pour une partie (game) ou pour tout le PC (game == null), et remis comme avant ensuite.
// Deux boosts peuvent s'empiler (PC puis jeu) : chacun ne note que ce qu'il a lui-même changé.
public class Booster {
    const string GameBarKey = @"Software\Microsoft\GameBar";
    const string HighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    const string WifiSub = "19cad22d-b1fe-4a39-b9a5-a56f2fd06f61", WifiSetting = "12bbebe6-58d6-4636-95bb-3217ef867c1a";
    const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    class PowerTweak { public string Scheme, Sub, Setting; public int Ac, Dc; }

    class RegSnap { public RegistryKey Root; public string Path, Name; public object Old; public RegistryValueKind Kind; public bool Existed; }

    readonly List<KeyValuePair<Process, ProcessPriorityClass>> lowered = new List<KeyValuePair<Process, ProcessPriorityClass>>();
    readonly List<string> stopped = new List<string>();
    readonly List<PowerTweak> tweaks = new List<PowerTweak>();
    readonly List<RegSnap> regSnaps = new List<RegSnap>();
    readonly KeyBlocker keys = new KeyBlocker();
    bool gameModeChanged, clientAnimChanged, transparencyChanged;
    string origPlan; int[] mouseOrig; uint? stickyOrig, toggleOrig; int? minAnimOrig; object transparencyOrig;
    public readonly List<string> Active = new List<string>();
    public bool Running { get; private set; }

    public void Start(Process game, Settings s, Action<string, int> log) {
        Active.Clear(); Running = true;
        bool pc = game == null; int gameId = pc ? -1 : game.Id;

        if (!pc && s.Priority) {
            bool high = s.GamePriority != "AboveNormal";
            try {
                game.PriorityClass = high ? ProcessPriorityClass.High : ProcessPriorityClass.AboveNormal;
                log("  Priorité CPU du jeu : " + (high ? "haute" : "au-dessus de la normale"), 1);
                Active.Add(high ? "Jeu en priorité haute" : "Jeu en priorité élevée");
            } catch { log("  Priorité du jeu non modifiable (anti-triche ?)", 0); }
        }
        if (s.Plan) {
            string cur = Sys.ActivePlan(); int minAc, minDc;
            // Un plan qui garde déjà le processeur à 100 % (Performances optimales, plan de constructeur…) est gardé tel quel.
            bool already = ReadPower("SUB_PROCESSOR", "PROCTHROTTLEMIN", out minAc, out minDc) && minAc >= 100;
            if (cur != null && !already && !cur.Equals(HighPerf, StringComparison.OrdinalIgnoreCase)) {
                origPlan = cur; Sys.Run(Sys.PowerCfg, "/setactive SCHEME_MIN");
                log("  Plan d'alimentation : performances élevées", 1);
            } else log("  Plan d'alimentation : déjà réglé pour la performance", 1);
            Active.Add("Performances élevées");
        }
        if (s.CoreParking) Tweak("SUB_PROCESSOR", "CPMINCORES", 100, "  Cœurs du processeur : tous actifs", "Tous les cœurs actifs", log);
        if (s.WifiPower) Tweak(WifiSub, WifiSetting, 0, "  Carte Wi-Fi : économie d'énergie coupée", "Wi-Fi sans économie d'énergie", log);

        if (!pc && s.GameMode) {
            using (var k = Registry.CurrentUser.OpenSubKey(GameBarKey, true))
                if (k != null && 0.Equals(k.GetValue("AutoGameModeEnabled"))) {
                    k.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord); gameModeChanged = true;
                    log("  Mode jeu de Windows : activé", 1);
                }
            Active.Add("Mode jeu");
        }

        if (s.Background) {
            foreach (string name in s.SlowApps)
                foreach (var p in Process.GetProcessesByName(name)) {
                    if (p.Id == gameId) { p.Dispose(); continue; }
                    try {
                        var o = p.PriorityClass;
                        if (o == ProcessPriorityClass.BelowNormal || o == ProcessPriorityClass.Idle) { p.Dispose(); continue; }
                        p.PriorityClass = ProcessPriorityClass.BelowNormal; lowered.Add(new KeyValuePair<Process, ProcessPriorityClass>(p, o));
                    } catch { p.Dispose(); }
                }
            if (lowered.Count > 0) {
                log("  Applis de fond ralenties : " + string.Join(", ", lowered.Select(l => l.Key.ProcessName).Distinct()), 1);
                Active.Add("Applis de fond en retrait");
            }
        }
        if (s.Ram) {
            int pct; long free, total; Sys.Ram(out pct, out free, out total);
            if (pct < 20) {
                foreach (var l in lowered) { try { Native.EmptyWorkingSet(l.Key.Handle); } catch { } }
                int pct2; long free2, total2; Sys.Ram(out pct2, out free2, out total2);
                log(string.Format("  RAM libérée : {0} Mo (il reste {1} % de libre)", Math.Max(0, free2 - free), pct2), 1);
                Active.Add("RAM libérée");
                foreach (var p in Process.GetProcesses().Where(p => p.Id != gameId && p.WorkingSet64 > 500L << 20 && p.SessionId != 0 && !ProcWatch.IsSystem(p.ProcessName) && !Games.IsGame(p.ProcessName, Sys.ProcessPath(p.Id), s.Games)).OrderByDescending(p => p.WorkingSet64).Take(3))
                    log(string.Format(Sys.Fr, "  -> {0} occupe {1:0.0} Go : ferme-le si tu n'en as pas besoin.", p.ProcessName, p.WorkingSet64 / 1073741824.0), 2);
            }
        }
        if (s.Standby && Sys.IsAdmin && Native.PurgeStandby()) { log("  Mémoire en attente : vidée", 1); Active.Add("Mémoire en attente vidée"); }
        if (Sys.IsAdmin) {
            if (s.Updates) Pause(new[] { "wuauserv", "BITS", "DoSvc" }, "  Windows Update et téléchargements de fond : en pause", "Windows Update en pause", log);
            if (s.Indexing) Pause(new[] { "WSearch", "SysMain" }, "  Indexation et SysMain : en pause", "Indexation en pause", log);
            if (s.GameProfile) ApplyGameProfile(log);
            if (s.Nagle) ApplyNagle(log);
        }

        if (!pc && s.MouseAccel) {
            var m = new int[3];
            if (Native.SystemParametersInfo(3, 0, m, 0) && m[2] != 0) {                      // SPI_GETMOUSE
                mouseOrig = m; Native.SystemParametersInfo(4, 0, new[] { 0, 0, 0 }, 2);      // SPI_SETMOUSE
                log("  Accélération de la souris : coupée", 1);
            }
            Active.Add("Souris sans accélération");
        }
        if (!pc && s.StickyKeys) {
            stickyOrig = DropHotkey(0x3A, 0x3B);   // touches rémanentes (Maj x5)
            toggleOrig = DropHotkey(0x34, 0x35);   // touches bascules (Verr. num. 5 s)
            if (stickyOrig != null || toggleOrig != null) log("  Raccourcis des touches rémanentes : bloqués", 1);
            Active.Add("Touches rémanentes bloquées");
        }
        if (!pc && s.WinKey) { keys.Start(game.Id); log("  Touche Windows : bloquée dans le jeu", 1); Active.Add("Touche Windows bloquée"); }

        if (pc && s.Visuals) {
            int anim = 0;
            if (Native.SystemParametersInfo(0x1042, 0, ref anim, 0) && anim != 0) {                // SPI_GETCLIENTAREAANIMATION
                Native.SystemParametersInfo(0x1043, 0, IntPtr.Zero, 2); clientAnimChanged = true;
            }
            var ai = new Native.ANIMATIONINFO { cbSize = 8 };
            if (Native.SystemParametersInfo(0x48, 8, ref ai, 0) && ai.iMinAnimate != 0) {           // SPI_GETANIMATION
                minAnimOrig = ai.iMinAnimate; ai.iMinAnimate = 0; Native.SystemParametersInfo(0x49, 8, ref ai, 2);
            }
            using (var k = Registry.CurrentUser.OpenSubKey(ThemeKey, true))
                if (k != null && 1.Equals(k.GetValue("EnableTransparency"))) {
                    transparencyOrig = 1; k.SetValue("EnableTransparency", 0, RegistryValueKind.DWord); transparencyChanged = true;
                    Native.BroadcastSettingChange("ImmersiveColorSet");
                }
            log("  Animations et transparence de Windows : coupées", 1); Active.Add("Animations coupées");
        }
    }

    // Pendant le boost : si la mémoire libre passe sous 15 %, on revide la mémoire en attente.
    public void Maintain(Settings s, Action<string, int> log) {
        if (!Running || !s.Standby || !Sys.IsAdmin) return;
        int pct; long free, total; Sys.Ram(out pct, out free, out total);
        if (pct < 15 && Native.PurgeStandby()) log(string.Format("[{0:HH:mm}] Mémoire libre sous 15 % : mémoire en attente vidée", DateTime.Now), 1);
    }

    public void Stop() {
        keys.Stop();
        if (mouseOrig != null) { Native.SystemParametersInfo(4, 0, mouseOrig, 2); mouseOrig = null; }
        if (stickyOrig != null) { RestoreHotkey(0x3B, stickyOrig.Value); stickyOrig = null; }
        if (toggleOrig != null) { RestoreHotkey(0x35, toggleOrig.Value); toggleOrig = null; }
        if (clientAnimChanged) { Native.SystemParametersInfo(0x1043, 0, (IntPtr)1, 2); clientAnimChanged = false; }
        if (minAnimOrig != null) { var ai = new Native.ANIMATIONINFO { cbSize = 8, iMinAnimate = minAnimOrig.Value }; Native.SystemParametersInfo(0x49, 8, ref ai, 2); minAnimOrig = null; }
        if (transparencyChanged) {
            using (var k = Registry.CurrentUser.OpenSubKey(ThemeKey, true)) if (k != null) k.SetValue("EnableTransparency", transparencyOrig, RegistryValueKind.DWord);
            Native.BroadcastSettingChange("ImmersiveColorSet"); transparencyChanged = false;
        }
        foreach (var l in lowered) { try { if (!l.Key.HasExited) l.Key.PriorityClass = l.Value; } catch { } l.Key.Dispose(); }
        lowered.Clear();
        foreach (string name in stopped) { try { using (var sc = new ServiceController(name)) sc.Start(); } catch { } }
        stopped.Clear();
        if (gameModeChanged) {
            using (var k = Registry.CurrentUser.OpenSubKey(GameBarKey, true)) if (k != null) k.SetValue("AutoGameModeEnabled", 0, RegistryValueKind.DWord);
            gameModeChanged = false;
        }
        foreach (var t in tweaks) SetPower(t.Scheme, t.Sub, t.Setting, t.Ac, t.Dc);
        tweaks.Clear();
        for (int i = regSnaps.Count - 1; i >= 0; i--) {
            var r = regSnaps[i];
            try { using (var k = r.Root.OpenSubKey(r.Path, true)) if (k != null) { if (r.Existed) k.SetValue(r.Name, r.Old, r.Kind); else k.DeleteValue(r.Name, false); } } catch { }
        }
        regSnaps.Clear();
        if (origPlan != null) { Sys.Run(Sys.PowerCfg, "/setactive " + origPlan); origPlan = null; }
        Active.Clear(); Running = false;
    }

    void Pause(string[] services, string line, string chip, Action<string, int> log) {
        int n = 0;
        foreach (string name in services) {
            try { using (var sc = new ServiceController(name)) if (sc.Status == ServiceControllerStatus.Running) { sc.Stop(); stopped.Add(name); n++; } }
            catch { }
        }
        if (n > 0) { log(line, 1); Active.Add(chip); }
    }

    // Change un réglage du plan d'alimentation actif (secteur et batterie), en notant l'ancienne valeur.
    void Tweak(string sub, string setting, int value, string line, string chip, Action<string, int> log) {
        string scheme = Sys.ActivePlan(); int ac, dc;
        if (scheme == null || !ReadPower(sub, setting, out ac, out dc)) return;   // réglage absent (ex. pas de Wi-Fi)
        if (ac == value && dc == value) { Active.Add(chip); return; }
        if (!SetPower(scheme, sub, setting, value, value)) return;
        tweaks.Add(new PowerTweak { Scheme = scheme, Sub = sub, Setting = setting, Ac = ac, Dc = dc });
        log(line, 1); Active.Add(chip);
    }

    public static bool ReadPower(string sub, string setting, out int ac, out int dc) {
        ac = dc = 0;
        var m = Regex.Matches(Sys.Run(Sys.PowerCfg, "/qh SCHEME_CURRENT " + sub + " " + setting), @"0x([0-9a-fA-F]{8})");
        if (Sys.LastExit != 0 || m.Count < 2) return false;
        ac = Convert.ToInt32(m[m.Count - 2].Groups[1].Value, 16); dc = Convert.ToInt32(m[m.Count - 1].Groups[1].Value, 16);   // les deux dernières : secteur, batterie
        return true;
    }

    static bool SetPower(string scheme, string sub, string setting, int ac, int dc) {
        Sys.Run(Sys.PowerCfg, string.Format("/setacvalueindex {0} {1} {2} {3}", scheme, sub, setting, ac)); bool ok = Sys.LastExit == 0;
        Sys.Run(Sys.PowerCfg, string.Format("/setdcvalueindex {0} {1} {2} {3}", scheme, sub, setting, dc)); ok &= Sys.LastExit == 0;
        Sys.Run(Sys.PowerCfg, "/setactive " + scheme);   // applique le changement
        return ok;
    }

    // Met une valeur DWORD en notant l'ancienne. Si elle vaut déjà la cible (autre boost déjà passé), on n'y touche pas.
    void RegSet(RegistryKey root, string path, string name, int value) {
        try {
            using (var k = root.CreateSubKey(path)) {
                if (k == null) return;
                object cur = k.GetValue(name);
                if (cur is int && (int)cur == value) return;
                regSnaps.Add(new RegSnap { Root = root, Path = path, Name = name, Old = cur, Existed = cur != null,
                                           Kind = cur != null ? k.GetValueKind(name) : RegistryValueKind.DWord });
                k.SetValue(name, value, RegistryValueKind.DWord);
            }
        } catch { }
    }

    // Profil « multimédia/jeu » : priorité à l'appli au premier plan, réseau non bridé pour les jeux.
    void ApplyGameProfile(Action<string, int> log) {
        const string mm = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        RegSet(Registry.LocalMachine, mm, "SystemResponsiveness", 0);
        RegSet(Registry.LocalMachine, mm, "NetworkThrottlingIndex", unchecked((int)0xffffffff));
        RegSet(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 0x26);
        log("  Profil « jeu » de Windows : priorité au premier plan, réseau non bridé", 1);
        Active.Add("Profil jeu");
    }

    // Coupe l'algorithme de Nagle sur la (les) carte(s) réseau qui sortent sur Internet : moins de latence en jeu.
    void ApplyNagle(Action<string, int> log) {
        const string ifaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
        int n = 0;
        try {
            using (var root = Registry.LocalMachine.OpenSubKey(ifaces)) {
                if (root == null) return;
                foreach (string guid in root.GetSubKeyNames()) {
                    bool hasGw; using (var k = root.OpenSubKey(guid)) hasGw = k != null && HasGateway(k);
                    if (!hasGw) continue;
                    RegSet(Registry.LocalMachine, ifaces + "\\" + guid, "TcpAckFrequency", 1);
                    RegSet(Registry.LocalMachine, ifaces + "\\" + guid, "TCPNoDelay", 1);
                    n++;
                }
            }
        } catch { }
        if (n > 0) { log("  Latence réseau : algorithme de Nagle coupé", 1); Active.Add("Nagle coupé"); }
    }

    static bool HasGateway(RegistryKey k) {
        foreach (string name in new[] { "DhcpDefaultGateway", "DefaultGateway" }) {
            var v = k.GetValue(name) as string[];
            if (v != null && v.Any(g => !string.IsNullOrEmpty(g) && g != "0.0.0.0")) return true;
        }
        return false;
    }

    // Enlève le raccourci clavier d'une fonction d'accessibilité, si elle n'est pas déjà allumée. Renvoie l'ancien réglage.
    static uint? DropHotkey(uint get, uint set) {
        var a = new Native.ACCESSFLAGS { cbSize = 8 };
        if (!Native.SystemParametersInfo(get, 8, ref a, 0) || (a.dwFlags & 4) == 0 || (a.dwFlags & 1) != 0) return null;   // 4 : raccourci actif, 1 : fonction allumée
        uint orig = a.dwFlags; a.dwFlags &= ~4u;
        Native.SystemParametersInfo(set, 8, ref a, 2);
        return orig;
    }
    static void RestoreHotkey(uint set, uint flags) { var a = new Native.ACCESSFLAGS { cbSize = 8, dwFlags = flags }; Native.SystemParametersInfo(set, 8, ref a, 2); }
}

// Bloque les touches Windows tant que le jeu est au premier plan (crochet clavier, sur le fil de la fenêtre).
public class KeyBlocker {
    IntPtr hook; Native.HookProc proc; int pid;
    public void Start(int gamePid) {
        if (hook != IntPtr.Zero) return;
        pid = gamePid; proc = OnKey;
        hook = Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
    }
    IntPtr OnKey(int code, IntPtr w, IntPtr l) {
        if (code >= 0) {
            int vk = Marshal.ReadInt32(l);
            if (vk == 0x5B || vk == 0x5C) { uint fg; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out fg); if (fg == pid) return (IntPtr)1; }
        }
        return Native.CallNextHookEx(hook, code, w, l);
    }
    public void Stop() { if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; } }
}

// Applis lancées avec Windows : même mécanisme que le Gestionnaire des tâches (clés StartupApproved).
public class StartupItem {
    public string Name, Display, Command, Where, ApprovedSub; public RegistryKey Root; public bool Enabled, CanChange;
}

static class StartupApps {
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static List<StartupItem> List() {
        var l = new List<StartupItem>();
        AddRun(l, Registry.CurrentUser, Run, "Run", "Ton compte", true);
        AddRun(l, Registry.LocalMachine, Run, "Run", "Tous les comptes", Sys.IsAdmin);
        AddRun(l, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "Tous les comptes", Sys.IsAdmin);
        AddFolder(l, Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Dossier Démarrage", true);
        AddFolder(l, Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Dossier Démarrage commun", Sys.IsAdmin);
        return l.OrderBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void AddRun(List<StartupItem> l, RegistryKey root, string path, string sub, string where, bool canChange) {
        using (var k = root.OpenSubKey(path)) {
            if (k == null) return;
            foreach (string name in k.GetValueNames()) {
                if (name.Length == 0) continue;
                string cmd = Convert.ToString(k.GetValue(name));
                l.Add(new StartupItem { Name = name, Display = Describe(cmd, name), Command = cmd, Where = where, Root = root, ApprovedSub = sub,
                                        Enabled = IsEnabled(root, sub, name), CanChange = canChange });
            }
        }
    }

    static void AddFolder(List<StartupItem> l, RegistryKey root, string dir, string where, bool canChange) {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        foreach (string f in Directory.GetFiles(dir)) {
            string name = Path.GetFileName(f);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            l.Add(new StartupItem { Name = name, Display = Path.GetFileNameWithoutExtension(f), Command = f, Where = where, Root = root,
                                    ApprovedSub = "StartupFolder", Enabled = IsEnabled(root, "StartupFolder", name), CanChange = canChange });
        }
    }

    // Nom lisible : la description du .exe (« Discord », « Steam Client Bootstrapper »…) sinon le nom de l'entrée.
    static string Describe(string cmd, string fallback) {
        var m = Regex.Match(cmd ?? "", "^\"([^\"]+)\"|^(\\S+?\\.exe)", RegexOptions.IgnoreCase);
        string exe = m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;
        try {
            if (exe != null && File.Exists(exe)) {
                string d = FileVersionInfo.GetVersionInfo(exe).FileDescription;
                if (!string.IsNullOrWhiteSpace(d)) return d.Trim();
            }
        } catch { }
        return fallback;
    }

    static bool IsEnabled(RegistryKey root, string sub, string name) {
        var v = Sys.RegValue(root, Approved + sub, name) as byte[];
        return v == null || v.Length == 0 || (v[0] & 1) == 0;
    }

    public static bool Set(StartupItem i, bool on) {
        try {
            using (var k = i.Root.CreateSubKey(Approved + i.ApprovedSub)) {
                var b = new byte[12]; b[0] = (byte)(on ? 2 : 3);
                if (!on) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(b, 4);
                k.SetValue(i.Name, b, RegistryValueKind.Binary);
            }
            i.Enabled = on; return true;
        } catch { return false; }
    }
}

public class Session {
    public string Game; public DateTime Start; public double Minutes; public int Ping = -1, PingMax = -1, Loss = -1;
}

static class History {
    static string FilePath { get { return Path.Combine(App.DataDir, "usage.csv"); } }
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static void Add(Session s) {
        bool head = !File.Exists(FilePath);
        using (var w = new StreamWriter(FilePath, true, new UTF8Encoding(true))) {
            if (head) w.WriteLine("Jeu,Debut,Minutes,PingMoyen,PingMax,PertePct");
            w.WriteLine(string.Join(",", s.Game.Replace(",", " "), s.Start.ToString("yyyy-MM-dd HH:mm", Inv), s.Minutes.ToString("0.0", Inv),
                s.Ping < 0 ? "" : s.Ping.ToString(Inv), s.PingMax < 0 ? "" : s.PingMax.ToString(Inv), s.Loss < 0 ? "" : s.Loss.ToString(Inv)));
        }
    }

    public static List<Session> Load() {
        var r = new List<Session>();
        if (!File.Exists(FilePath)) return r;
        foreach (string line in File.ReadAllLines(FilePath).Skip(1)) {
            string[] c = line.Split(','); if (c.Length < 3) continue;
            var s = new Session { Game = c[0] }; DateTime d; double m; int n;
            if (!DateTime.TryParseExact(c[1], "yyyy-MM-dd HH:mm", Inv, DateTimeStyles.None, out d) || !double.TryParse(c[2], NumberStyles.Float, Inv, out m)) continue;
            s.Start = d; s.Minutes = m;
            if (c.Length > 3 && int.TryParse(c[3], out n)) s.Ping = n;
            if (c.Length > 4 && int.TryParse(c[4], out n)) s.PingMax = n;
            if (c.Length > 5 && int.TryParse(c[5], out n)) s.Loss = n;
            r.Add(s);
        }
        return r;
    }
}

// DNS rapide : bascule les cartes réseau connectées sur Cloudflare (1.1.1.1), puis remet EXACTEMENT
// la configuration DNS d'avant (statique propre à l'utilisateur, ou automatique/DHCP) — pas un simple retour au DHCP.
static class FastDns {
    static readonly string[] V4 = { "1.1.1.1", "1.0.0.1" };
    static readonly string[] V6 = { "2606:4700:4700::1111", "2606:4700:4700::1001" };
    const string Tcpip4 = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    const string Tcpip6 = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces";
    static string Backup { get { return Path.Combine(App.DataDir, "dns-backup.ini"); } }

    // Cartes « Up », non-loopback, avec une vraie passerelle (celles qui portent le trafic Internet).
    static List<NetworkInterface> Active() {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                     && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                     && n.GetIPProperties().GatewayAddresses.Any(g => g.Address != null && !g.Address.ToString().StartsWith("0."))).ToList();
    }

    // Le DNS rapide est-il déjà actif ? (au moins une carte sur 1.1.1.1)
    public static bool IsOn() {
        try {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().DnsAddresses)
                .Any(a => a.ToString() == V4[0]);
        } catch { return false; }
    }

    // DNS fixés par l'utilisateur sur une carte (NameServer du registre). Vide = fourni par DHCP (automatique).
    static string StaticDns(string tcpip, string guid) {
        var v = Sys.RegValue(Registry.LocalMachine, tcpip + "\\" + guid, "NameServer") as string;
        return v == null ? "" : v.Trim();
    }

    // Bascule (true = Cloudflare, false = remet la config sauvegardée). Renvoie le nombre de cartes changées.
    public static int Set(bool on) {
        int n = 0;
        if (on) {
            var lines = new List<string>();
            foreach (var nic in Active()) {
                lines.Add(nic.Name + "\t" + StaticDns(Tcpip4, nic.Id) + "\t" + StaticDns(Tcpip6, nic.Id));   // on note l'état d'avant
                Apply("ipv4", nic.Name, V4); Apply("ipv6", nic.Name, V6);
                n++;
            }
            try { File.WriteAllLines(Backup, lines); } catch { }
        } else {
            string[] lines = null;
            try { if (File.Exists(Backup)) lines = File.ReadAllLines(Backup); } catch { }
            if (lines != null && lines.Length > 0) {
                foreach (var line in lines) {
                    var p = line.Split('\t'); if (p.Length < 3) continue;
                    Restore("ipv4", p[0], p[1]); Restore("ipv6", p[0], p[2]);
                    n++;
                }
                try { File.Delete(Backup); } catch { }
            } else {   // pas de sauvegarde (ex. activé avant cette version) : retour en automatique
                foreach (var nic in Active()) { Restore("ipv4", nic.Name, ""); Restore("ipv6", nic.Name, ""); n++; }
            }
        }
        Tools.FlushDns();
        return n;
    }

    static void Apply(string fam, string name, string[] srv) {
        Sys.Run(Sys.Netsh, string.Format("interface {0} set dnsservers name=\"{1}\" static {2} primary validate=no", fam, name, srv[0]));
        for (int i = 1; i < srv.Length; i++)
            Sys.Run(Sys.Netsh, string.Format("interface {0} add dnsservers name=\"{1}\" {2} index={3} validate=no", fam, name, srv[i], i + 1));
    }

    // Remet la config notée : liste de serveurs statiques, ou automatique (DHCP) si la note est vide.
    static void Restore(string fam, string name, string servers) {
        if (string.IsNullOrEmpty(servers)) { Sys.Run(Sys.Netsh, string.Format("interface {0} set dnsservers name=\"{1}\" dhcp", fam, name)); return; }
        var list = servers.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        Apply(fam, name, list);
    }
}

static class Tools {
    // Vide la mémoire inutilisée des applis ouvertes (sauf le jeu). Renvoie les Mo libérés.
    public static long FreeRam(int skipPid) {
        int p0; long before, t; Sys.Ram(out p0, out before, out t);
        int self = Process.GetCurrentProcess().Id;
        foreach (var p in Process.GetProcesses()) {
            if (p.Id != skipPid && p.Id != self) { try { Native.EmptyWorkingSet(p.Handle); } catch { } }
            p.Dispose();
        }
        int p1; long after; Sys.Ram(out p1, out after, out t);
        return Math.Max(0, after - before);
    }

    public static bool FlushDns() { try { return Native.DnsFlushResolverCache(); } catch { return false; } }

    public static long RecycleBinSize() {
        var i = new Native.SHQUERYRBINFO(); i.cbSize = Marshal.SizeOf(i);
        return Native.SHQueryRecycleBin(null, ref i) == 0 ? i.i64Size : 0;
    }
    public static bool EmptyRecycleBin() { return Native.SHEmptyRecycleBin(IntPtr.Zero, null, 7) == 0; }   // sans confirmation Windows : l'app a déjà demandé

    public static long TempSize() {
        long n = 0;
        foreach (var f in Files(Path.GetTempPath())) { try { n += new FileInfo(f).Length; } catch { } }
        return n;
    }

    // Supprime les fichiers temporaires de l'utilisateur ; ceux qui sont ouverts sont ignorés. Renvoie les octets supprimés.
    public static long CleanTemp() {
        long n = 0; string root = Path.GetTempPath();
        foreach (var f in Files(root)) {
            try { long len = new FileInfo(f).Length; File.Delete(f); n += len; } catch { }
        }
        foreach (var d in Dirs(root).OrderByDescending(d => d.Length)) { try { Directory.Delete(d, false); } catch { } }
        return n;
    }

    public static IEnumerable<string> Files(string dir) {
        string[] here; try { here = Directory.GetFiles(dir); } catch { yield break; }
        foreach (var f in here) yield return f;
        foreach (var d in SubDirs(dir)) foreach (var f in Files(d)) yield return f;
    }
    public static IEnumerable<string> Dirs(string dir) {
        foreach (var d in SubDirs(dir)) { yield return d; foreach (var x in Dirs(d)) yield return x; }
    }
    static string[] SubDirs(string dir) {
        try { return Directory.GetDirectories(dir).Where(d => (new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) == 0).ToArray(); }
        catch { return new string[0]; }
    }
}
}
