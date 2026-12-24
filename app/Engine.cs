// Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
// BrainUp: the engine (game detection, boost, network, PC checkup, history).
// C# 5: compiles with the csc that ships with Windows (see build.ps1).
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

    // Primary display: { current rate, max rate available at the same resolution }
    public static int[] RefreshRates() {
        var d = new DEVMODE(); d.dmSize = (short)Marshal.SizeOf(d);
        if (!EnumDisplaySettings(null, -1, ref d)) return new[] { 0, 0 };
        int cur = d.dmDisplayFrequency, w = d.dmPelsWidth, h = d.dmPelsHeight, max = cur;
        for (int i = 0; EnumDisplaySettings(null, i, ref d); i++)
            if (d.dmPelsWidth == w && d.dmPelsHeight == h && d.dmDisplayFrequency > max) max = d.dmDisplayFrequency;
        return new[] { cur, max };
    }

    // Accessibility and mouse settings (SystemParametersInfo). winIni = 2: applied right away but not saved,
    // so everything comes back on its own at the next Windows session if BrainUp is killed outright.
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

    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);   // raises the system timer resolution while the app holds it
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);

    // Power plans, read and written directly: a powercfg.exe launch costs about 35 ms, and a boost needed forty of them.
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    public static string ActivePlan() {
        IntPtr p; if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return null;
        try { return ((Guid)Marshal.PtrToStructure(p, typeof(Guid))).ToString(); } finally { LocalFree(p); }
    }
    public static bool SetPlan(string scheme) { var g = new Guid(scheme); return PowerSetActiveScheme(IntPtr.Zero, ref g) == 0; }
    public static bool ReadPower(string scheme, string sub, string setting, out int ac, out int dc) {
        Guid p = new Guid(scheme), s = new Guid(sub), v = new Guid(setting); uint a = 0, d = 0;
        bool ok = PowerReadACValueIndex(IntPtr.Zero, ref p, ref s, ref v, out a) == 0 && PowerReadDCValueIndex(IntPtr.Zero, ref p, ref s, ref v, out d) == 0;
        ac = (int)a; dc = (int)d; return ok;
    }
    // Takes effect once the plan is activated again (SetPlan).
    public static bool WritePower(string scheme, string sub, string setting, int ac, int dc) {
        Guid p = new Guid(scheme), s = new Guid(sub), v = new Guid(setting);
        return PowerWriteACValueIndex(IntPtr.Zero, ref p, ref s, ref v, (uint)ac) == 0 & PowerWriteDCValueIndex(IntPtr.Zero, ref p, ref s, ref v, (uint)dc) == 0;
    }

    // What Task Manager calls "Efficiency mode", plus the priority of a process for memory and for the disk.
    [StructLayout(LayoutKind.Sequential)] public struct THROTTLING { public uint Version, Control, State; }
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr h, int cls, ref THROTTLING v, int size);
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref THROTTLING v, int size);
    [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr h, int cls, ref uint v, int size);
    [DllImport("kernel32.dll")] static extern bool SetProcessInformation(IntPtr h, int cls, ref uint v, int size);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, ref int v, int len, IntPtr ret);
    [DllImport("ntdll.dll")] static extern int NtSetInformationProcess(IntPtr h, int cls, ref int v, int len);

    // Windows 10 before 1709 doesn't know these calls: the process then keeps its normal behaviour.
    public static THROTTLING GetThrottling(IntPtr h) { var t = new THROTTLING { Version = 1 }; try { GetProcessInformation(h, 4, ref t, 12); } catch (EntryPointNotFoundException) { } return t; }
    public static bool SetThrottling(IntPtr h, uint control, uint state) { var t = new THROTTLING { Version = 1, Control = control, State = state }; try { return SetProcessInformation(h, 4, ref t, 12); } catch (EntryPointNotFoundException) { return false; } }
    public static uint GetMemPriority(IntPtr h) { uint v = 5; try { GetProcessInformation(h, 0, ref v, 4); } catch (EntryPointNotFoundException) { } return v; }   // 5: normal
    public static bool SetMemPriority(IntPtr h, uint v) { try { return SetProcessInformation(h, 0, ref v, 4); } catch (EntryPointNotFoundException) { return false; } }
    public static int GetIoPriority(IntPtr h) { int v = 2; NtQueryInformationProcess(h, 33, ref v, 4, IntPtr.Zero); return v; }   // 2: normal
    public static bool SetIoPriority(IntPtr h, int v) { return NtSetInformationProcess(h, 33, ref v, 4) == 0; }

    [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);   // tied to the calling thread
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    public static bool ExclusiveFullscreen() { int s; return SHQueryUserNotificationState(out s) == 0 && s == 3; }   // QUNS_RUNNING_D3D_FULL_SCREEN

    [DllImport("dnsapi.dll")] public static extern bool DnsFlushResolverCache();
    [StructLayout(LayoutKind.Sequential)] public struct SHQUERYRBINFO { public int cbSize; public long i64Size, i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHQueryRecycleBin(string root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBin(IntPtr hwnd, string root, uint flags);

    // Clear the "standby" memory list: needs administrator rights.
    [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int cls, ref int info, int len);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr proc, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string sys, string name, out long luid);
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TOKEN_PRIV { public int Count; public long Luid; public int Attr; }
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIV n, int len, IntPtr prev, IntPtr retLen);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
    // Tells Windows a setting changed (e.g. transparency), so it applies it right away.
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

    // Runs a Windows tool with no window and returns what it writes.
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
        IntPtr h = Native.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION: works even on protected games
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

    public static string Size(long bytes) {
        if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.0", Fr) + " GB";
        return Math.Round(bytes / 1048576.0).ToString(Fr) + " MB";
    }
}

public class Settings {
    public static readonly string[] DefaultSlowApps = { "chrome", "msedge", "firefox", "opera", "brave", "OneDrive", "Teams", "ms-teams", "Dropbox",
        "GoogleDriveFS", "steamwebhelper", "EpicGamesLauncher", "Spotify", "Creative Cloud", "AdobeIPCBroker" };   // not Discord: it's used for voice chat

    // During a session
    public bool Auto = true, Priority = true, Plan = true, CoreParking = true, GameMode = true, Updates = true, Indexing = true,
                Background = true, Ram = true, Standby = true, MouseAccel = false, StickyKeys = true, WinKey = false, WifiPower = true,
                GameProfile = true, Nagle = true,
                CpuMax = true, Timer = true, PowerThrottle = true, GameDvr = true, UsbPower = true, MaxPlan = true, BgApps = true, BoostMode = true, PciePower = true,
                Services = true, CloseApps = false, Eco = true, KeepAwake = true;
    // Boost of the whole PC
    public bool PcBoost = false, Visuals = true;
    // The app
    public bool Notify = true, StartupDone = false, AdminAsked = false;   // AdminAsked: Windows' administrator prompt was shown once; StartupDone: first-run flag so launch-with-Windows is enabled once by default
    public string GamePriority = "High", PingTarget = "1.1.1.1", MaxPlanGuid = "";   // GUID of the Ultimate Performance plan once created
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
            if (k == "game") { if (v.Length > 0) s.Games.Add(v); continue; }   // old format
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
        string tmp = FilePath + ".tmp";   // write then swap: a crash mid-write can't leave a half-written settings.ini
        File.WriteAllLines(tmp, lines);
        if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
    }
}

// The three boost levels: each one adds to the previous. Options that are a matter of taste (mouse, Windows key, closing apps) aren't part of them.
static class Levels {
    static readonly string[] Light = { "Priority", "GameMode", "GameDvr", "Background", "Eco", "Updates", "Ram", "StickyKeys", "KeepAwake", "WifiPower", "UsbPower" };
    static readonly string[] Balanced = { "Plan", "CoreParking", "BoostMode", "PciePower", "Timer", "PowerThrottle", "BgApps", "Standby", "Indexing", "Services", "GameProfile", "Nagle" };
    static readonly string[] Max = { "MaxPlan", "CpuMax", "Visuals" };
    static readonly string[][] Tiers = { Light, Balanced, Max };

    static FieldInfo Field(string n) { return typeof(Settings).GetField(n); }
    public static void Apply(Settings s, int level) {
        for (int t = 0; t < Tiers.Length; t++) foreach (string n in Tiers[t]) Field(n).SetValue(s, t <= level);
    }
    // 0, 1 or 2; -1 when the options were picked by hand.
    public static int Of(Settings s) {
        for (int level = 0; level < Tiers.Length; level++)
            if (Enumerable.Range(0, Tiers.Length).All(t => Tiers[t].All(n => (bool)Field(n).GetValue(s) == (t <= level)))) return level;
        return -1;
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

    // "VALORANT-Win64-Shipping" -> "VALORANT"
    public static string Pretty(string name) {
        string n = Regex.Replace(name, @"(-Win64)?-Shipping$|Client(-Win64-Shipping)?$", "", RegexOptions.IgnoreCase).Trim('-', ' ');
        return n.Length > 0 ? n : name;
    }
}

public class PingStats {
    public int Avg = -1, Max = -1, Loss, Jitter;
    public bool Has { get { return Avg >= 0; } }

    // Samples in ms, -1 for a lost packet.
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
    public List<KeyValuePair<string, int>> Lines = new List<KeyValuePair<string, int>>();   // for the log (0 normal, 1 ok, 2 alert)
    public List<string> Advice = new List<string>();
    public void Line(string t) { Lines.Add(new KeyValuePair<string, int>(t, 0)); }
    public void Warn(string t) { Lines.Add(new KeyValuePair<string, int>("  -> " + t, 2)); Advice.Add(t); }
}

static class Net {
    // Reads the output of "netsh wlan show interfaces" (French or English).
    public static bool ReadWifi(string text, out int signal, out string band, out int channel) {
        signal = 0; band = "?"; channel = 0;
        var m = Regex.Match(text, @"(?m)^\s*Signal\s*:\s*(\d+)\s*%");
        if (!m.Success) return false;
        signal = int.Parse(m.Groups[1].Value);
        m = Regex.Match(text, @"(?m)^\s*(Bande|Band)\s*:\s*(.+?)\s*$"); if (m.Success) band = m.Groups[2].Value;
        m = Regex.Match(text, @"(?m)^\s*(Canal|Channel)\s*:\s*(\d+)"); if (m.Success) channel = int.Parse(m.Groups[2].Value);
        return true;
    }

    // Other access points on the same channel, from "netsh wlan show networks mode=bssid".
    public static int Neighbours(string text, int channel) {
        int same = Regex.Matches(text, @"(?m)^\s*(Canal|Channel)\s*:\s*(\d+)").Cast<Match>().Count(m => int.Parse(m.Groups[2].Value) == channel);
        return Math.Max(0, same - 1);   // -1: your own router is in the list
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

    // Is the active (gateway-bearing) connection wireless? Interface type is reliable with no permission;
    // netsh below needs Location on + admin and silently fails otherwise, which used to be misread as "Cable".
    public static bool IsWireless() {
        return Connected().Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
    }

    public static NetResult Analyze(string target) {
        var r = new NetResult();
        r.Wifi = IsWireless();
        string wl = ""; try { wl = Sys.Run(Sys.Netsh, "wlan show interfaces"); } catch { }
        bool details = ReadWifi(wl, out r.Signal, out r.Band, out r.Channel);
        if (r.Wifi && details) {
            r.Line(string.Format("  Wi-Fi: signal {0}% | band {1} | channel {2}", r.Signal, r.Band, r.Channel));
            if (r.Signal < 70) r.Warn("Weak signal: move closer to the router or switch to an Ethernet cable.");
            if (Regex.IsMatch(r.Band, @"2[.,]4")) r.Warn("You're on 2.4 GHz: connect to the 5 GHz network (less latency).");
            try { r.Neighbours = Neighbours(Sys.Run(Sys.Netsh, "wlan show networks mode=bssid"), r.Channel); } catch { }
            if (r.Neighbours >= 3) r.Warn(string.Format("{0} other Wi-Fi networks are on your channel {1}: change the channel in your router's interface.", r.Neighbours, r.Channel));
        } else if (r.Wifi) {
            r.Line("  Wi-Fi (turn on Location and run as admin to see signal, band and channel)");
        } else {
            r.Line("  Network: Ethernet cable");
        }

        r.Internet = PingStats.Of(PingMany(target, 10));
        string gw = Gateway();
        if (gw != null) r.Box = PingStats.Of(PingMany(gw, 10));
        if (!r.Internet.Has) { r.Warn("The internet isn't answering ping (" + target + ")."); return r; }
        r.Line(string.Format("  Internet ping: {0} ms | jitter {1} ms | loss {2}%", r.Internet.Avg, r.Internet.Jitter, r.Internet.Loss));
        if (r.Box != null && r.Box.Has) {
            r.Line(string.Format("  Ping to the router: {0} ms", r.Box.Avg));
            if (r.Box.Avg > 10 || r.Box.Loss > 0) r.Warn("The problem is between your PC and your router (Wi-Fi), not at your provider.");
            else if (r.Internet.Avg > 60) r.Warn("Your router responds well: the latency comes from your internet connection or the game server.");
        }
        if (r.Internet.Loss > 0) r.Warn("Packets are being lost: in game, that means teleports and shots that don't count.");
        if (r.Internet.Jitter > 15) r.Warn("The ping varies a lot: a download or another device is loading the connection.");

        long a = Received(); System.Threading.Thread.Sleep(1000); long b = Received();
        r.Mbps = Math.Round((b - a) * 8 / 1e6, 1);
        if (r.Mbps > 5) r.Warn(string.Format(Sys.Fr, "Your connection is already receiving {0} Mbit/s: something is downloading (Steam, a browser, another device?).", r.Mbps));
        return r;
    }
}

static class Checkup {
    // Memory sticks running below their rated speed, or a single stick: the two most common causes of lost FPS.
    static void Memory(List<Finding> l) {
        try {
            int sticks = 0, rated = 0, real = 0;
            using (var q = new System.Management.ManagementObjectSearcher("SELECT Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory"))
                foreach (System.Management.ManagementObject m in q.Get()) using (m) {
                    sticks++; rated = Math.Max(rated, Convert.ToInt32(m["Speed"] ?? 0)); real = Math.Max(real, Convert.ToInt32(m["ConfiguredClockSpeed"] ?? 0));
                }
            if (sticks == 0 || real == 0) return;
            if (rated > real + 50) l.Add(new Finding(string.Format("Your memory runs at {0} MT/s but is rated for {1}: turn on XMP or EXPO in the BIOS. It's often the biggest free gain.", real, rated), null, false));
            else l.Add(new Finding(string.Format("Memory speed: {0} MT/s, as rated.", real), null, true));
            if (sticks == 1) l.Add(new Finding("A single memory stick is installed: a second identical one doubles its bandwidth, and games gain FPS.", null, false));
        } catch { }   // WMI unavailable: nothing to say about it
    }

    // What's holding the PC back without you knowing. Uri: the Windows Settings page that fixes it.
    public static List<Finding> Run() {
        var l = new List<Finding>();
        int[] hz = Native.RefreshRates();
        if (hz[1] > hz[0]) l.Add(new Finding(string.Format("Your display runs at {0} Hz when it can go up to {1} Hz.", hz[0], hz[1]), "ms-settings:display-advanced", false));
        else if (hz[0] > 0) l.Add(new Finding(string.Format("Display: {0} Hz, at the maximum.", hz[0]), null, true));

        if (1.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled")))
            l.Add(new Finding("The Xbox Game Bar records continuously in the background: turning it off gains FPS.", "ms-settings:gaming-captures", false));
        if (1.Equals(Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode")))
            l.Add(new Finding("Hardware-accelerated GPU scheduling is off. Turn it on, then restart.", "ms-settings:display-advancedgraphics", false));
        if (0.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled")))
            l.Add(new Finding("Windows Game Mode is off. BrainUp turns it on during your sessions.", "ms-settings:gaming-gamemode", false));

        Native.POWER pw;
        if (Native.GetSystemPowerStatus(out pw) && pw.ACLineStatus == 0 && pw.BatteryFlag != 128)
            l.Add(new Finding("You're on battery: plug in the charger, otherwise Windows throttles the processor and the graphics card.", null, false));

        var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        string letter = d.Name.TrimEnd('\\', ':');
        if (d.TotalSize > 0 && d.AvailableFreeSpace < d.TotalSize / 10)
            l.Add(new Finding(string.Format("{0} left on drive {1}: below 10%, Windows and games slow down.", Sys.Size(d.AvailableFreeSpace), letter), "ms-settings:storagesense", false));
        else l.Add(new Finding(string.Format("{1} free on drive {0}.", letter, Sys.Size(d.AvailableFreeSpace)), null, true));

        int pct; long free, total; Sys.Ram(out pct, out free, out total);
        l.Add(new Finding(string.Format(Sys.Fr, "RAM: {0:0.0} GB free of {1:0} GB.", free / 1024.0, total / 1024.0), null, pct >= 20));
        Memory(l);
        if (1.Equals(Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled")))
            l.Add(new Finding("Memory integrity is on. It can cost a few % of FPS, but it protects Windows: BrainUp leaves it alone.", null, true));
        return l.OrderBy(f => f.Ok).ToList();
    }
}

// Everything changed for a session (game) or for the whole PC (game == null), and restored afterward.
// Two boosts can stack (PC then game): each only records what it changed itself.
public class Booster {
    const string GameBarKey = @"Software\Microsoft\GameBar";
    const string HighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    const string WifiSub = "19cad22d-b1fe-4a39-b9a5-a56f2fd06f61", WifiSetting = "12bbebe6-58d6-4636-95bb-3217ef867c1a";
    const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    // Power settings (powercfg /aliases)
    const string Cpu = "54533251-82be-4824-96c1-47b60b740d00", MinState = "893dee8e-2bef-41e0-89c6-b55d0929964c", MinCores = "0cc5b647-c1df-4637-891a-dec35c318583",
                 MinCores1 = "0cc5b647-c1df-4637-891a-dec35c318584", TurboMode = "be337238-0d82-4146-a960-4f3749d470c7", EnergyPref = "36687f9e-e3a5-4dbf-b1dc-15eb381c6863",
                 Pcie = "501a4d13-42af-4429-9fd1-a8218c268e20", LinkState = "ee12f906-d277-404b-b6da-e5fa1a576df5",
                 Disk = "0012ee47-9041-4b5d-9b77-535fba8b1442", DiskIdle = "6738e2c4-e8a5-4a42-b16a-e040e769756e",
                 Usb = "2a737441-1930-4402-8d77-b2bebba308a3", UsbSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

    class PowerTweak { public string Scheme, Sub, Setting; public int Ac, Dc; }
    class RegSnap { public RegistryKey Root; public string Path, Name; public object Old; public RegistryValueKind Kind; public bool Existed; }
    class HeldBack { public Process P; public ProcessPriorityClass Priority; public bool Eco; public Native.THROTTLING Throttling; public uint Mem; public int Io; }

    readonly List<HeldBack> lowered = new List<HeldBack>();
    readonly List<string> stopped = new List<string>();
    readonly List<PowerTweak> tweaks = new List<PowerTweak>();
    readonly List<RegSnap> regSnaps = new List<RegSnap>();
    readonly KeyBlocker keys = new KeyBlocker();
    bool gameModeChanged, clientAnimChanged, transparencyChanged, timerRaised, keptAwake;
    string origPlan; int[] mouseOrig; uint? stickyOrig, toggleOrig; int? minAnimOrig; object transparencyOrig;
    int gameId = -1; ProcessPriorityClass? gameOrig;
    List<string> chips = new List<string>();
    public List<string> Active = new List<string>();   // replaced, never modified: the window reads it while a boost is starting
    public volatile bool Running;
    // The boost runs in the background; the keyboard hook and the keep-awake request belong to the window thread.
    public Action<Action> Ui = a => a();

    public void Start(Process game, Settings s, Action<string, int> log) {
        lock (this) {
        chips = new List<string>(); Running = true;
        bool pc = game == null; gameId = pc ? -1 : game.Id;
        int pct0; long free0, total0; Sys.Ram(out pct0, out free0, out total0); int count0 = ProcessCount();

        if (!pc && s.Priority) {
            bool high = s.GamePriority != "AboveNormal";
            try {
                gameOrig = game.PriorityClass;
                game.PriorityClass = high ? ProcessPriorityClass.High : ProcessPriorityClass.AboveNormal;
                log("  Game CPU priority: " + (high ? "high" : "above normal"), 1);
                chips.Add(high ? "Game at high priority" : "Game at above-normal priority");
                Native.SetThrottling(game.Handle, 5, 0);   // never slowed to save power, and its timer requests are always honored
            } catch { log("  Game priority can't be changed (anti-cheat?)", 0); }
        }
        if (s.Plan) {
            string cur = Native.ActivePlan(); int minAc, minDc;
            // A plan that already keeps the processor at 100% (Ultimate Performance, OEM plan…) is kept as-is.
            bool already = cur != null && Native.ReadPower(cur, Cpu, MinState, out minAc, out minDc) && minAc >= 100;
            string max;
            if (already) log("  Power plan: already set for performance", 1);   // an Ultimate/OEM plan already holds the CPU at 100%: leave it
            else if (s.MaxPlan && (max = UltimatePlan(s)) != null && cur != null && !cur.Equals(max, StringComparison.OrdinalIgnoreCase)) {
                origPlan = cur; Native.SetPlan(max);
                log("  Power plan: maximum performance", 1);
            } else if (cur != null && !cur.Equals(HighPerf, StringComparison.OrdinalIgnoreCase)) {
                origPlan = cur; Native.SetPlan(HighPerf);
                log("  Power plan: high performance", 1);
            } else log("  Power plan: already set for performance", 1);
            chips.Add(s.MaxPlan ? "Maximum performance" : "High performance");
        }
        if (s.CoreParking) { Tweak(Cpu, MinCores, 100, "  Processor cores: all active", "All cores active", log); Tweak(Cpu, MinCores1, 100, null, null, log); }   // 1: the performance cores of hybrid Intel chips
        if (s.CpuMax) Tweak(Cpu, MinState, 100, "  Processor minimum state: 100% (no down-clock)", "CPU at full speed", log);
        if (s.WifiPower) Tweak(WifiSub, WifiSetting, 0, "  Wi-Fi card: power saving turned off", "Wi-Fi without power saving", log);
        if (s.UsbPower) Tweak(Usb, UsbSuspend, 0, "  USB selective suspend: off", "USB always awake", log);
        if (s.BoostMode) { Tweak(Cpu, TurboMode, 2, "  Processor turbo: aggressive", "Aggressive turbo", log); Tweak(Cpu, EnergyPref, 0, "  Processor preference: performance over energy", null, log); }
        if (s.PciePower) { Tweak(Pcie, LinkState, 0, "  PCI Express link power saving: off", "PCIe at full power", log); Tweak(Disk, DiskIdle, 0, "  Drives: no spin-down", null, log); }
        if (tweaks.Count > 0) Native.SetPlan(tweaks[0].Scheme);   // applies them all at once
        if (s.Timer && !timerRaised && Native.timeBeginPeriod(1) == 0) { timerRaised = true; log("  Timer resolution: 1 ms", 1); chips.Add("1 ms timer"); }

        if (!pc && s.GameMode) {
            using (var k = Registry.CurrentUser.OpenSubKey(GameBarKey, true))
                if (k != null && 0.Equals(k.GetValue("AutoGameModeEnabled"))) {
                    k.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord); gameModeChanged = true;
                    log("  Windows Game Mode: turned on", 1);
                }
            chips.Add("Game Mode");
        }

        if (s.GameDvr) {   // the Xbox Game Bar's continuous background recording quietly costs FPS
            RegSet(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", 0);
            RegSet(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0);
            if (Sys.IsAdmin) RegSet(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0);
            log("  Background game recording (Game DVR): off", 1); chips.Add("Game DVR off");
        }

        if (s.BgApps) {   // Store (UWP) apps that keep working in the background: Weather, Mail, Xbox…
            RegSet(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1);
            log("  Background Windows apps: turned off", 1); chips.Add("Background apps off");
        }

        if (!pc && s.CloseApps) {   // asks the window to close, never kills: the app can still offer to save
            var closed = new List<string>();
            foreach (string name in s.SlowApps.Where(n => !Regex.IsMatch(n, "steam|launcher", RegexOptions.IgnoreCase)))   // the game may need its launcher
                foreach (var p in Process.GetProcessesByName(name))
                    using (p) { try { if (p.Id != gameId && p.CloseMainWindow()) closed.Add(name); } catch { } }
            if (closed.Count > 0) { log("  Apps asked to close: " + string.Join(", ", closed.Distinct()), 1); chips.Add("Apps closed"); }
        }

        if (s.Background) {
            var names = SlowDown(s);
            if (names.Count > 0) { log("  Background apps slowed down: " + string.Join(", ", names), 1); chips.Add("Background apps held back"); }
        }
        if (s.Ram) {
            int pct; long free, total; Sys.Ram(out pct, out free, out total);
            if (pct < 20) {
                foreach (var l in lowered) { try { Native.EmptyWorkingSet(l.P.Handle); } catch { } }
                int pct2; long free2, total2; Sys.Ram(out pct2, out free2, out total2);
                log(string.Format("  RAM freed: {0} MB ({1}% free left)", Math.Max(0, free2 - free), pct2), 1);
                chips.Add("RAM freed");
                foreach (var p in Process.GetProcesses().Where(p => p.Id != gameId && p.WorkingSet64 > 500L << 20 && p.SessionId != 0 && !ProcWatch.IsSystem(p.ProcessName) && !Games.IsGame(p.ProcessName, Sys.ProcessPath(p.Id), s.Games)).OrderByDescending(p => p.WorkingSet64).Take(3))
                    log(string.Format(Sys.Fr, "  -> {0} is using {1:0.0} GB: close it if you don't need it.", p.ProcessName, p.WorkingSet64 / 1073741824.0), 2);
            }
        }
        if (s.Standby && Sys.IsAdmin && Native.PurgeStandby()) { log("  Standby memory: cleared", 1); chips.Add("Standby memory cleared"); }
        if (Sys.IsAdmin) {
            if (s.Updates) Pause(new[] { "wuauserv", "BITS", "DoSvc" }, "  Windows Update and background downloads: paused", "Windows Update paused", log);
            if (s.Indexing) Pause(new[] { "WSearch", "SysMain" }, "  Indexing and SysMain: paused", "Indexing paused", log);
            // Telemetry, compatibility scans, link tracking, AI host, health reports, offline maps, media sharing, ASUS, Logitech and Adobe updaters. Nothing depends on them.
            if (s.Services) Pause(new[] { "DiagTrack", "dmwappushservice", "InventorySvc", "PcaSvc", "TrkWks", "WSAIFabricSvc", "whesvc", "MapsBroker", "WMPNetworkSvc",
                                        "ROG Live Service", "LGHUBUpdaterService", "AdobeARMservice" },
                "  Unneeded Windows services: paused", "Unneeded services paused", log);
            if (s.GameProfile) ApplyGameProfile(log);
            if (s.Nagle) ApplyNagle(log);
            if (s.PowerThrottle) {
                RegSet(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1);
                log("  Windows power throttling: off", 1); chips.Add("Power throttling off");
            }
        }

        if (!pc && s.MouseAccel) {
            var m = new int[3];
            if (Native.SystemParametersInfo(3, 0, m, 0) && m[2] != 0) {                      // SPI_GETMOUSE
                mouseOrig = m; Native.SystemParametersInfo(4, 0, new[] { 0, 0, 0 }, 2);      // SPI_SETMOUSE
                log("  Mouse acceleration: turned off", 1);
            }
            chips.Add("Mouse without acceleration");
        }
        if (!pc && s.StickyKeys) {
            stickyOrig = DropHotkey(0x3A, 0x3B);   // Sticky Keys (Shift x5)
            toggleOrig = DropHotkey(0x34, 0x35);   // Toggle Keys (Num Lock 5 s)
            if (stickyOrig != null || toggleOrig != null) log("  Sticky Keys shortcuts: blocked", 1);
            chips.Add("Sticky Keys blocked");
        }
        if (!pc && s.WinKey) { int id = game.Id; Ui(() => keys.Start(id)); log("  Windows key: blocked in game", 1); chips.Add("Windows key blocked"); }

        if (!pc && s.KeepAwake) {   // a gamepad doesn't count as activity for Windows: the screen could turn off mid-game
            keptAwake = true; Ui(() => Native.SetThreadExecutionState(0x80000003)); chips.Add("Screen stays on");   // CONTINUOUS | SYSTEM | DISPLAY
        }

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
            log("  Windows animations and transparency: turned off", 1); chips.Add("Animations off");
        }
        int pct1; long free1, total1; Sys.Ram(out pct1, out free1, out total1); int count1 = ProcessCount();
        log(string.Format("  Measured: {0:+0;-0;0} MB of free memory, {1:+0;-0;0} processes", free1 - free0, count1 - count0), 0);
        Active = chips;
        }
    }

    static int ProcessCount() { var all = Process.GetProcesses(); foreach (var p in all) p.Dispose(); return all.Length; }

    // Holds back the apps of the list that aren't already, once each: an app put back to normal by hand stays that way. Returns the names of the ones just slowed down.
    List<string> SlowDown(Settings s) {
        var names = new List<string>();
        foreach (string name in s.SlowApps.ToArray())
            foreach (var p in Process.GetProcessesByName(name)) {
                try {
                    var o = p.PriorityClass;
                    if (p.Id == gameId || lowered.Any(l => l.P.Id == p.Id) || o == ProcessPriorityClass.BelowNormal || o == ProcessPriorityClass.Idle) { p.Dispose(); continue; }
                    var h = new HeldBack { P = p, Priority = o, Eco = s.Eco };
                    p.PriorityClass = ProcessPriorityClass.BelowNormal; lowered.Add(h); names.Add(name);
                    if (!s.Eco) continue;
                    h.Throttling = Native.GetThrottling(p.Handle); h.Mem = Native.GetMemPriority(p.Handle); h.Io = Native.GetIoPriority(p.Handle);
                    Native.SetThrottling(p.Handle, 1, 1); Native.SetMemPriority(p.Handle, 2); Native.SetIoPriority(p.Handle, 1);   // efficiency mode, low memory and disk priority
                } catch { if (!lowered.Any(l => l.P == p)) p.Dispose(); }
            }
        return names.Distinct().ToList();
    }

    // Every 30 s during the boost: apps opened since are held back too, services Windows restarted are paused again,
    // and the standby memory is cleared when free memory drops below 15%.
    public void Maintain(Settings s, Action<string, int> log) {
        lock (this) {
        if (!Running) return;
        if (s.Background) { var names = SlowDown(s); if (names.Count > 0) log(string.Format("[{0:HH:mm}] Also slowed down: {1}", DateTime.Now, string.Join(", ", names)), 1); }
        if (!Sys.IsAdmin) return;
        foreach (string name in stopped) { try { using (var sc = new ServiceController(name)) if (sc.Status == ServiceControllerStatus.Running) sc.Stop(); } catch { } }
        if (!s.Standby) return;
        int pct; long free, total; Sys.Ram(out pct, out free, out total);
        if (pct < 15 && Native.PurgeStandby()) log(string.Format("[{0:HH:mm}] Free memory below 15%: standby memory cleared", DateTime.Now), 1);
        }
    }

    public void Stop() {
        lock (this) {
        Ui(keys.Stop);
        if (keptAwake) { Ui(() => Native.SetThreadExecutionState(0x80000000)); keptAwake = false; }
        if (gameOrig != null) {
            try { using (var p = Process.GetProcessById(gameId)) { p.PriorityClass = gameOrig.Value; Native.SetThrottling(p.Handle, 0, 0); } } catch { }   // the game has usually closed already
            gameOrig = null;
        }
        if (timerRaised) { Native.timeEndPeriod(1); timerRaised = false; }
        if (mouseOrig != null) { Native.SystemParametersInfo(4, 0, mouseOrig, 2); mouseOrig = null; }
        if (stickyOrig != null) { RestoreHotkey(0x3B, stickyOrig.Value); stickyOrig = null; }
        if (toggleOrig != null) { RestoreHotkey(0x35, toggleOrig.Value); toggleOrig = null; }
        if (clientAnimChanged) { Native.SystemParametersInfo(0x1043, 0, (IntPtr)1, 2); clientAnimChanged = false; }
        if (minAnimOrig != null) { var ai = new Native.ANIMATIONINFO { cbSize = 8, iMinAnimate = minAnimOrig.Value }; Native.SystemParametersInfo(0x49, 8, ref ai, 2); minAnimOrig = null; }
        if (transparencyChanged) {
            using (var k = Registry.CurrentUser.OpenSubKey(ThemeKey, true)) if (k != null) k.SetValue("EnableTransparency", transparencyOrig, RegistryValueKind.DWord);
            Native.BroadcastSettingChange("ImmersiveColorSet"); transparencyChanged = false;
        }
        foreach (var l in lowered) {
            try {
                if (!l.P.HasExited) {
                    l.P.PriorityClass = l.Priority;
                    if (l.Eco) { Native.SetThrottling(l.P.Handle, l.Throttling.Control, l.Throttling.State); Native.SetMemPriority(l.P.Handle, l.Mem); Native.SetIoPriority(l.P.Handle, l.Io); }
                }
            } catch { }
            l.P.Dispose();
        }
        lowered.Clear();
        foreach (string name in stopped) { try { using (var sc = new ServiceController(name)) {
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(3));   // Start fails while it is still stopping
            sc.Start();
        } } catch { } }
        stopped.Clear();
        if (gameModeChanged) {
            using (var k = Registry.CurrentUser.OpenSubKey(GameBarKey, true)) if (k != null) k.SetValue("AutoGameModeEnabled", 0, RegistryValueKind.DWord);
            gameModeChanged = false;
        }
        for (int i = tweaks.Count - 1; i >= 0; i--) Native.WritePower(tweaks[i].Scheme, tweaks[i].Sub, tweaks[i].Setting, tweaks[i].Ac, tweaks[i].Dc);
        string plan = origPlan ?? (tweaks.Count > 0 ? Native.ActivePlan() : null);   // activating a plan is what applies its values
        if (plan != null) Native.SetPlan(plan);
        tweaks.Clear(); origPlan = null;
        for (int i = regSnaps.Count - 1; i >= 0; i--) {
            var r = regSnaps[i];
            try { using (var k = r.Root.OpenSubKey(r.Path, true)) if (k != null) { if (r.Existed) k.SetValue(r.Name, r.Old, r.Kind); else k.DeleteValue(r.Name, false); } } catch { }
        }
        regSnaps.Clear();
        Active = new List<string>(); Running = false;
        }
    }

    static void SetDword(RegistryKey root, string path, string name, int val) { try { using (var k = root.CreateSubKey(path)) k.SetValue(name, val, RegistryValueKind.DWord); } catch { } }
    static void DelVal(RegistryKey root, string path, string name) { try { using (var k = root.OpenSubKey(path, true)) if (k != null) k.DeleteValue(name, false); } catch { } }

    // Safety net: put every performance tweak BrainUp can apply back to Windows' default, even if a crash left one on.
    // Does not touch privacy, DNS, hibernation, reserved storage or the cleanup. Stop any boost before calling it.
    public static void ResetTweaks(Action<string, int> log) {
        Sys.Run(Sys.PowerCfg, "/setactive SCHEME_BALANCED");
        Native.SystemParametersInfo(4, 0, new[] { 6, 10, 1 }, 2);              // mouse acceleration back on (Windows default)
        Native.SystemParametersInfo(0x1043, 0, (IntPtr)1, 2);                  // client-area animations back on
        var ai = new Native.ANIMATIONINFO { cbSize = 8, iMinAnimate = 1 }; Native.SystemParametersInfo(0x49, 8, ref ai, 2);
        SetDword(Registry.CurrentUser, ThemeKey, "EnableTransparency", 1); Native.BroadcastSettingChange("ImmersiveColorSet");
        SetDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", 1);
        SetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 1);
        DelVal(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled");
        using (var k = Registry.CurrentUser.OpenSubKey(GameBarKey, true)) if (k != null) k.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
        if (Sys.IsAdmin) {
            DelVal(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff");
            DelVal(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR");
            DelVal(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");   // HAGS back to the driver default
            DelVal(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests");
            SetDword(Registry.LocalMachine, Privacy.SplitKey, Privacy.SplitValue, Privacy.SplitDefault);
            SetDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 20);
            SetDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", 10);
            SetDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 2);
            try {
                using (var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", true))
                    if (root != null) foreach (string g in root.GetSubKeyNames())
                        using (var k = root.OpenSubKey(g, true)) if (k != null) { k.DeleteValue("TcpAckFrequency", false); k.DeleteValue("TCPNoDelay", false); }
            } catch { }
        }
        log("  Tweaks reset to Windows defaults", 1);
    }

    void Pause(string[] services, string line, string chip, Action<string, int> log) {
        int n = 0;
        foreach (string name in services) {
            try { using (var sc = new ServiceController(name)) if (sc.Status == ServiceControllerStatus.Running) { sc.Stop(); stopped.Add(name); n++; } }
            catch { }
        }
        if (n > 0) { log(line, 1); chips.Add(chip); }
    }

    // Changes a setting of the active power plan (AC and battery), recording the old value.
    // The caller activates the plan afterward. A null chip or line: nothing to show.
    void Tweak(string sub, string setting, int value, string line, string chip, Action<string, int> log) {
        string scheme = Native.ActivePlan(); int ac, dc;
        if (scheme == null || !Native.ReadPower(scheme, sub, setting, out ac, out dc)) return;   // setting absent (e.g. no Wi-Fi)
        if (ac != value || dc != value) {
            if (!Native.WritePower(scheme, sub, setting, value, value)) return;
            tweaks.Add(new PowerTweak { Scheme = scheme, Sub = sub, Setting = setting, Ac = ac, Dc = dc });
            if (line != null) log(line, 1);
        }
        if (chip != null) chips.Add(chip);
    }

    // Minimum processor state of the active plan, in %.
    public static int CpuFloor() { string p = Native.ActivePlan(); int ac, dc; return p != null && Native.ReadPower(p, Cpu, MinState, out ac, out dc) ? ac : 0; }

    // Sets a DWORD value while recording the old one. If it already equals the target (another boost already ran), leave it alone.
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

    // "Multimedia/game" profile: priority to the foreground app, network not throttled for games.
    void ApplyGameProfile(Action<string, int> log) {
        const string mm = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        RegSet(Registry.LocalMachine, mm, "SystemResponsiveness", 0);
        RegSet(Registry.LocalMachine, mm, "NetworkThrottlingIndex", unchecked((int)0xffffffff));
        RegSet(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 0x26);
        log("  Windows 'game' profile: foreground priority, network not throttled", 1);
        chips.Add("Game profile");
    }

    // The "Ultimate Performance" plan is hidden on most PCs. Use the built-in one if present, otherwise the
    // copy we made before, otherwise duplicate it once and remember its GUID (so we don't pile up copies).
    static string UltimatePlan(Settings s) {
        const string baseGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        string list = Sys.Run(Sys.PowerCfg, "/list");
        if (list.IndexOf(baseGuid, StringComparison.OrdinalIgnoreCase) >= 0) return baseGuid;
        if (!string.IsNullOrEmpty(s.MaxPlanGuid) && list.IndexOf(s.MaxPlanGuid, StringComparison.OrdinalIgnoreCase) >= 0) return s.MaxPlanGuid;
        var m = Regex.Match(Sys.Run(Sys.PowerCfg, "-duplicatescheme " + baseGuid), @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        if (!m.Success) return null;
        s.MaxPlanGuid = m.Value; s.Save();
        return m.Value;
    }

    // Turns off Nagle's algorithm on the network adapter(s) that reach the internet: less latency in game.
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
        if (n > 0) { log("  Network latency: Nagle's algorithm turned off", 1); chips.Add("Nagle off"); }
    }

    static bool HasGateway(RegistryKey k) {
        foreach (string name in new[] { "DhcpDefaultGateway", "DefaultGateway" }) {
            var v = k.GetValue(name) as string[];
            if (v != null && v.Any(g => !string.IsNullOrEmpty(g) && g != "0.0.0.0")) return true;
        }
        return false;
    }

    // Removes the keyboard shortcut of an accessibility feature, if it isn't already on. Returns the old setting.
    static uint? DropHotkey(uint get, uint set) {
        var a = new Native.ACCESSFLAGS { cbSize = 8 };
        if (!Native.SystemParametersInfo(get, 8, ref a, 0) || (a.dwFlags & 4) == 0 || (a.dwFlags & 1) != 0) return null;   // 4: shortcut active, 1: feature on
        uint orig = a.dwFlags; a.dwFlags &= ~4u;
        Native.SystemParametersInfo(set, 8, ref a, 2);
        return orig;
    }
    static void RestoreHotkey(uint set, uint flags) { var a = new Native.ACCESSFLAGS { cbSize = 8, dwFlags = flags }; Native.SystemParametersInfo(set, 8, ref a, 2); }
}

// Blocks the Windows keys while the game is in the foreground (keyboard hook, on the window thread).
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

// Apps launched with Windows: same mechanism as Task Manager (StartupApproved keys).
public class StartupItem {
    public string Name, Display, Command, Where, ApprovedSub; public RegistryKey Root; public bool Enabled, CanChange;
}

static class StartupApps {
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static List<StartupItem> List() {
        var l = new List<StartupItem>();
        AddRun(l, Registry.CurrentUser, Run, "Run", "Your account", true);
        AddRun(l, Registry.LocalMachine, Run, "Run", "All accounts", Sys.IsAdmin);
        AddRun(l, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32", "All accounts", Sys.IsAdmin);
        AddFolder(l, Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Startup folder", true);
        AddFolder(l, Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Common Startup folder", Sys.IsAdmin);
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

    // Readable name: the .exe description ("Discord", "Steam Client Bootstrapper"…) otherwise the entry name.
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

// After one launch as administrator, a scheduled task lets every later launch be elevated with no Windows prompt.
static class AdminTask {
    const string Task = "BrainUp";
    static string Schtasks { get { return Path.Combine(Environment.SystemDirectory, "schtasks.exe"); } }

    // XML rather than schtasks switches: those would stop the app after 72 h or on battery, lower its priority, and refuse a second launch.
    public static string Xml(string exe, string user) {
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">"
            + "<Principals><Principal id=\"Author\"><UserId>" + System.Security.SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>"
            + "<Settings><MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>"
            + "<AllowStartOnDemand>true</AllowStartOnDemand><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority></Settings>"
            + "<Actions Context=\"Author\"><Exec><Command>" + System.Security.SecurityElement.Escape(exe) + "</Command><Arguments>--elevated</Arguments></Exec></Actions></Task>";
    }

    // The task only ever opens this copy: Program Files can't be written without administrator rights,
    // so no other program can swap the exe and get elevated for free.
    public static readonly string Installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BrainUp", "BrainUp.exe");
    public static bool IsNewer(string exe, string installed) { return !File.Exists(installed) || File.GetLastWriteTimeUtc(exe) > File.GetLastWriteTimeUtc(installed); }

    public static string Error;   // why Install() failed, shown in Settings

    // Elevated launch: installs or updates the protected copy, and registers the task that opens it.
    public static void Install() {
        try {
            string old = Sys.Run(Schtasks, "/Query /XML /TN \"" + Task + "\""); bool exists = Sys.LastExit == 0;
            if (exists && Sys.ExePath.Equals(Installed, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Installed));
            if (IsNewer(Sys.ExePath, Installed)) {
                byte[] exe = File.ReadAllBytes(Sys.ExePath);   // not File.Copy: it would keep the "downloaded from the internet" mark
                for (int i = 0; ; i++) {
                    try { File.WriteAllBytes(Installed, exe); break; }
                    catch (IOException) { if (i == 20) throw; System.Threading.Thread.Sleep(200); }   // the previous BrainUp is still closing
                }
                File.SetLastWriteTimeUtc(Installed, File.GetLastWriteTimeUtc(Sys.ExePath));
            }
            string file = Path.Combine(Path.GetDirectoryName(Installed), "task.xml");
            File.WriteAllText(file, Xml(Installed, WindowsIdentity.GetCurrent().Name), Encoding.Unicode);
            Sys.Run(Schtasks, "/Create /F /TN \"" + Task + "\" /XML \"" + file + "\""); bool ok = Sys.LastExit == 0;
            File.Delete(file);
            if (!ok) { Error = "Windows refused the scheduled task"; return; }
            using (var k = Registry.CurrentUser.CreateSubKey(MainUi.RunKey))   // LogonTrigger: the previous version's task started BrainUp at sign-in
                if (k.GetValue("BrainUp") != null || old.Contains("<LogonTrigger>")) k.SetValue("BrainUp", "\"" + Installed + "\"");
        } catch (Exception e) { Error = e.Message; }   // BrainUp still opens, and tries again next time
    }

    // Normal launch: opens the elevated copy instead. False if there is none, and the app opens without administrator rights.
    public static bool Launch() {
        try {
            if (!File.Exists(Installed)) {   // very first launch: ask once, never insist (the button in Settings stays)
                var s = Settings.Load(); if (s.AdminAsked) return false;
                s.AdminAsked = true; s.Save();
            }
            if (IsNewer(Sys.ExePath, Installed))   // first launch or update: Windows asks once, then Install() writes the copy
                try { Process.Start(new ProcessStartInfo(Sys.ExePath) { UseShellExecute = true, Verb = "runas" }); return true; }
                catch (System.ComponentModel.Win32Exception) { }   // declined: open the installed version, if any
            Sys.Run(Schtasks, "/Run /TN \"" + Task + "\""); return Sys.LastExit == 0;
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
            if (head) w.WriteLine("Game,Start,Minutes,AvgPing,MaxPing,LossPct");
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

// Fast DNS: switches the connected network adapters to Cloudflare (1.1.1.1), then restores EXACTLY
// the previous DNS configuration (the user's own static, or automatic/DHCP) — not just a reset to DHCP.
static class FastDns {
    static readonly string[] V4 = { "1.1.1.1", "1.0.0.1" };
    static readonly string[] V6 = { "2606:4700:4700::1111", "2606:4700:4700::1001" };
    const string Tcpip4 = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    const string Tcpip6 = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces";
    static string Backup { get { return Path.Combine(App.DataDir, "dns-backup.ini"); } }

    // "Up" adapters, non-loopback, with a real gateway (the ones that carry internet traffic).
    static List<NetworkInterface> Active() {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                     && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                     && n.GetIPProperties().GatewayAddresses.Any(g => g.Address != null && !g.Address.ToString().StartsWith("0."))).ToList();
    }

    // Is fast DNS already active? (at least one adapter on 1.1.1.1)
    public static bool IsOn() {
        try {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().DnsAddresses)
                .Any(a => a.ToString() == V4[0]);
        } catch { return false; }
    }

    // DNS fixed by the user on an adapter (registry NameServer). Empty = provided by DHCP (automatic).
    static string StaticDns(string tcpip, string guid) {
        var v = Sys.RegValue(Registry.LocalMachine, tcpip + "\\" + guid, "NameServer") as string;
        return v == null ? "" : v.Trim();
    }

    // Toggle (true = Cloudflare, false = restores the saved config). Returns the number of adapters changed.
    public static int Set(bool on) {
        int n = 0;
        if (on) {
            var lines = new List<string>();
            foreach (var nic in Active()) {
                lines.Add(nic.Name + "\t" + StaticDns(Tcpip4, nic.Id) + "\t" + StaticDns(Tcpip6, nic.Id));   // record the previous state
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
            } else {   // no backup (e.g. enabled before this version): back to automatic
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

    // Restores the recorded config: a list of static servers, or automatic (DHCP) if the record is empty.
    static void Restore(string fam, string name, string servers) {
        if (string.IsNullOrEmpty(servers)) { Sys.Run(Sys.Netsh, string.Format("interface {0} set dnsservers name=\"{1}\" dhcp", fam, name)); return; }
        var list = servers.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        Apply(fam, name, list);
    }
}

static class Tools {
    // Clears unused memory from open apps (except the game). Returns the MB freed.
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
    public static bool EmptyRecycleBin() { return Native.SHEmptyRecycleBin(IntPtr.Zero, null, 7) == 0; }   // no Windows confirmation: the app already asked

    public static long TempSize() {
        long n = 0;
        foreach (var f in Files(Path.GetTempPath())) { try { n += new FileInfo(f).Length; } catch { } }
        return n;
    }

    // Deletes the user's temporary files; open ones are skipped. Returns the bytes deleted.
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
