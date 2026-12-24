// Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
// BrainUp: the PC score, the hardware, the full cleanup, privacy, preinstalled apps and processes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BrainUp {

// ---------- Hardware ----------
static class Hardware {
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    public static TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }

    public static string Cpu() {
        var v = Sys.RegValue(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") as string;
        return v == null ? "Unknown processor" : System.Text.RegularExpressions.Regex.Replace(v, @"\(R\)|\(TM\)|\s+\d+-Core Processor|\s+CPU|\s+@.*", "").Trim();
    }

    // The dedicated graphics card if there is one (NVIDIA, AMD), otherwise the first found.
    public static string Gpu() {
        var names = new List<string>();
        using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}")) {
            if (cls != null)
                foreach (string sub in cls.GetSubKeyNames()) {
                    if (sub.Length != 4) continue;
                    try { using (var k = cls.OpenSubKey(sub)) { var d = k == null ? null : k.GetValue("DriverDesc") as string; if (d != null) names.Add(d); } } catch { }
                }
        }
        var real = names.Where(n => !n.StartsWith("Microsoft") && !n.Contains("Virtual") && !n.Contains("Parsec")).ToList();
        return real.FirstOrDefault(n => System.Text.RegularExpressions.Regex.IsMatch(n, "NVIDIA|GeForce|Radeon|AMD|Arc")) ?? real.FirstOrDefault() ?? "Unknown graphics card";
    }

    public static string Board() {
        const string k = @"HARDWARE\DESCRIPTION\System\BIOS";
        string m = Sys.RegValue(Registry.LocalMachine, k, "BaseBoardManufacturer") as string, p = Sys.RegValue(Registry.LocalMachine, k, "BaseBoardProduct") as string;
        if (string.IsNullOrWhiteSpace(p)) return "Unknown motherboard";
        return (string.IsNullOrWhiteSpace(m) || p.StartsWith(m.Split(' ')[0], StringComparison.OrdinalIgnoreCase) ? p : m.Split(' ')[0] + " " + p).Trim();
    }

    public static string Windows() {
        const string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        int build; int.TryParse(Sys.RegValue(Registry.LocalMachine, k, "CurrentBuildNumber") as string, out build);
        string ver = Sys.RegValue(Registry.LocalMachine, k, "DisplayVersion") as string;
        return (build >= 22000 ? "Windows 11" : "Windows 10") + (ver != null ? " " + ver : "");
    }

    public static string Ram() { int p; long f, t; Sys.Ram(out p, out f, out t); return Math.Round(t / 1024.0) + " GB of RAM"; }
}

// ---------- Temperatures ----------
// LibreHardwareMonitor first (Sensors.cs). Otherwise the GPU via nvidia-smi (ships with the NVIDIA drivers)
// and the CPU via the ACPI thermal zone (WMI), which isn't always exposed on desktops.
public struct TempReading { public int Celsius; public bool Ok; public string Note; }

static class Temps {
    static string PowerShell { get { return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"); } }

    static string Smi() {
        foreach (var p in new[] {
            Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe") })
            if (File.Exists(p)) return p;
        return null;
    }

    // "3032" (tenths of a kelvin) -> 30 °C. Rejects out-of-range values.
    public static bool ParseAcpi(string raw, out int c) {
        c = 0; int k10;
        if (!int.TryParse((raw ?? "").Trim(), out k10) || k10 <= 0) return false;
        c = (int)Math.Round(k10 / 10.0 - 273.15);
        return c > 0 && c < 125;
    }

    // First numeric line of nvidia-smi's output (which may be decimal, e.g. "46.77").
    public static bool ParseSmi(string outp, out int c) {
        c = 0;
        foreach (var line in (outp ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            double v;
            if (double.TryParse(line.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 0 && v < 150) {
                c = (int)Math.Round(v); return true;
            }
        }
        return false;
    }

    static bool acpiMissing;   // once the thermal zone failed, don't launch PowerShell again for nothing
    public static TempReading Cpu() {
        int c;
        if (Sys.IsAdmin && Lhm.Read() && Lhm.CpuTemp > 0) return new TempReading { Celsius = Lhm.CpuTemp, Ok = true };
        // Fallback: Windows' ACPI thermal zone (no driver), not always exposed.
        if (!acpiMissing) {
            string o = Sys.Run(PowerShell, "-NoProfile -NonInteractive -Command \"(Get-CimInstance -Namespace root/WMI -ClassName MSAcpi_ThermalZoneTemperature -ErrorAction SilentlyContinue | Select-Object -First 1).CurrentTemperature\"");
            if (ParseAcpi(o, out c)) return new TempReading { Celsius = c, Ok = true };
            acpiMissing = true;
        }
        return new TempReading { Note = Sys.IsAdmin ? "No temperature sensor" : "Temperature needs administrator" };
    }

    public static TempReading Gpu() {
        if (Lhm.Read() && Lhm.GpuTemp > 0) return new TempReading { Celsius = Lhm.GpuTemp, Ok = true };
        string smi = Smi(); int c;
        if (smi != null && ParseSmi(Sys.Run(smi, "--query-gpu=temperature.gpu --format=csv,noheader,nounits"), out c)) return new TempReading { Celsius = c, Ok = true };
        return new TempReading { Note = "No temperature sensor" };
    }
}

// ---------- Drive health (SMART) ----------
public struct DriveHealth {
    public string Name, Media, Health; public int TempC, WearPct, PowerOnHours;
    // Worth a warning: reports not-healthy, or (when readable) worn past 80% or running hot.
    public bool Bad { get {
        return (!string.IsNullOrWhiteSpace(Health) && !string.Equals(Health, "Healthy", StringComparison.OrdinalIgnoreCase))
            || WearPct >= 80 || TempC >= 70;
    } }
}

static class Disks {
    static string PowerShell { get { return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"); } }

    // What each physical disk reports about itself. HealthStatus needs no admin; wear and temperature often do.
    public static List<DriveHealth> All() {
        var r = new List<DriveHealth>();
        const string script = "Get-PhysicalDisk | ForEach-Object { $c = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue; ($_.FriendlyName,$_.MediaType,$_.HealthStatus,$c.Temperature,$c.Wear,$c.PowerOnHours) -join '|' }";
        foreach (var line in Sys.Run(PowerShell, "-NoProfile -NonInteractive -Command \"" + script + "\"").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            var p = line.Split('|'); if (p.Length < 3 || string.IsNullOrWhiteSpace(p[0])) continue;
            var h = new DriveHealth { Name = p[0].Trim(), Media = p[1].Trim(), Health = p[2].Trim() };
            int n;
            if (p.Length > 3 && int.TryParse(p[3].Trim(), out n)) h.TempC = n;
            if (p.Length > 4 && int.TryParse(p[4].Trim(), out n)) h.WearPct = n;
            if (p.Length > 5 && int.TryParse(p[5].Trim(), out n)) h.PowerOnHours = n;
            r.Add(h);
        }
        return r;
    }
}

// ---------- PC score ----------
public class ScorePart { public string Name, Hint; public int Value; }

static class Score {
    // A score out of 100 per area. The hint (Hint) says what to do if the score isn't full.
    public static List<ScorePart> Run(IList<int> pings, string target, bool boosting) {
        var l = new List<ScorePart>();
        Func<string, int, string, ScorePart> add = (n, v, h) => { var p = new ScorePart { Name = n, Value = Math.Max(0, Math.Min(100, v)), Hint = h }; l.Add(p); return p; };

        // Games: the Windows settings that count for FPS
        int g = 0; var gh = new List<string>();
        if (!0.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"))) g += 25; else gh.Add("turn on Game Mode");
        if (!1.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled"))) g += 25; else gh.Add("turn off Game Bar recording");
        if (!1.Equals(Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"))) g += 25; else gh.Add("turn on GPU scheduling");
        int[] hz = Native.RefreshRates();
        if (hz[0] >= hz[1]) g += 25; else gh.Add(string.Format("set your display to {0} Hz", hz[1]));
        add("Games", g, string.Join(", ", gh));

        // System: power and restart
        int s = 0; var sh = new List<string>();
        if (boosting || Booster.CpuFloor() >= 100) s += 40; else sh.Add("turn on the PC boost");
        Native.POWER pw;
        if (!(Native.GetSystemPowerStatus(out pw) && pw.ACLineStatus == 0 && pw.BatteryFlag != 128)) s += 30; else sh.Add("plug in the charger");
        if (Hardware.Uptime.TotalDays < 3) s += 30; else sh.Add(string.Format("restart your PC (on for {0} days)", (int)Hardware.Uptime.TotalDays));
        add("System", s, string.Join(", ", sh));

        int pct; long free, total; Sys.Ram(out pct, out free, out total);
        add("Memory", (int)(pct * 2.5), "close apps or free the RAM");

        var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        int diskFree = d.TotalSize > 0 ? (int)(100 * d.AvailableFreeSpace / d.TotalSize) : 100;
        add("Storage", diskFree * 4, "make room on drive " + d.Name.TrimEnd('\\', ':') + " (Cleanup page)");

        int on = 0; try { on = StartupApps.List().Count(i => i.Enabled); } catch { }
        add("Startup", 100 - 8 * Math.Max(0, on - 3), string.Format("turn off startup apps ({0} active)", on));

        if (!pings.Any(p => p >= 0)) pings = Net.PingMany(target, 4);   // at launch: no measurement yet
        var st = PingStats.Of(pings);
        if (st.Has) add("Network", 100 - Math.Max(0, (st.Avg - 30) / 2) - st.Loss * 5 - Math.Max(0, st.Jitter - 10), "run the network analysis");
        else add("Network", 0, "no connection to the internet");

        var pr = Privacy.All; int done = pr.Count(t => t.IsOn);
        add("Privacy", 100 * done / pr.Count, "turn off tracking on the Windows page");
        return l;
    }
}

// ---------- Cleanup ----------
public class CleanTarget {
    public string Name, Note; public bool Admin, Default; public long Size;
    public Func<IEnumerable<string>> Roots;   // folders whose contents are deleted
    public string Pattern = "*";              // files targeted in those folders
    public bool Usable { get { return !Admin || Sys.IsAdmin; } }

    IEnumerable<string> Targets() {
        foreach (string r in Roots().Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)) {
            if (Pattern == "*") { foreach (var f in Tools.Files(r)) yield return f; }
            else { string[] fs; try { fs = Directory.GetFiles(r, Pattern); } catch { continue; } foreach (var f in fs) yield return f; }
        }
    }

    public long Measure() { long n = 0; foreach (var f in Targets()) { try { n += new FileInfo(f).Length; } catch { } } Size = n; return n; }

    // Open files (browser running, game in progress…) are skipped.
    public long Clean() {
        long n = 0;
        foreach (var f in Targets().ToList()) { try { long len = new FileInfo(f).Length; File.Delete(f); n += len; } catch { } }
        if (Pattern == "*")
            foreach (string r in Roots().Where(Directory.Exists))
                foreach (var d in Tools.Dirs(r).OrderByDescending(x => x.Length)) { try { Directory.Delete(d, false); } catch { } }
        Measure();
        return n;
    }
}

static class Cleaner {
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string ProgData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    // The profiles of a Chromium browser (Default, Profile 1…) and their caches.
    static IEnumerable<string> Chromium(string userData) {
        string root = Path.Combine(Local, userData);
        if (!Directory.Exists(root)) yield break;
        string[] profiles; try { profiles = Directory.GetDirectories(root); } catch { yield break; }
        foreach (var p in profiles) {
            string n = Path.GetFileName(p);
            if (n != "Default" && !n.StartsWith("Profile ")) continue;
            yield return Path.Combine(p, @"Cache\Cache_Data"); yield return Path.Combine(p, "Code Cache"); yield return Path.Combine(p, "GPUCache");
        }
        yield return Path.Combine(root, "ShaderCache"); yield return Path.Combine(root, "GrShaderCache");
    }

    static IEnumerable<string> Firefox() {
        string root = Path.Combine(Local, @"Mozilla\Firefox\Profiles");
        if (!Directory.Exists(root)) return new string[0];
        try { return Directory.GetDirectories(root).Select(p => Path.Combine(p, "cache2")); } catch { return new string[0]; }
    }

    public static List<CleanTarget> All() {
        return new List<CleanTarget> {
            new CleanTarget { Name = "Your account's temporary files", Note = "What your apps and their installers leave behind.", Default = true,
                              Roots = () => new[] { Path.GetTempPath() } },
            new CleanTarget { Name = "Windows temporary files", Note = "The Windows Temp folder.", Default = true, Admin = true,
                              Roots = () => new[] { Path.Combine(Win, "Temp") } },
            new CleanTarget { Name = "Windows Update downloads", Note = "Updates already installed. Windows re-downloads them if it needs them.", Default = true, Admin = true,
                              Roots = () => new[] { Path.Combine(Win, @"SoftwareDistribution\Download") } },
            new CleanTarget { Name = "Crash reports", Note = "Reports sent or pending when an app crashes.", Default = true,
                              Roots = () => new[] { Path.Combine(Local, "CrashDumps"), Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportQueue") } },
            new CleanTarget { Name = "Image thumbnails", Note = "Windows recreates them when you open a folder.", Default = true, Pattern = "thumbcache_*.db",
                              Roots = () => new[] { Path.Combine(Local, @"Microsoft\Windows\Explorer") } },
            new CleanTarget { Name = "Browser caches", Note = "Chrome, Edge, Brave, Opera and Firefox. You stay signed in to your sites; close the browser to clear everything.", Default = true,
                              Roots = () => Chromium(@"Google\Chrome\User Data").Concat(Chromium(@"Microsoft\Edge\User Data"))
                                            .Concat(Chromium(@"BraveSoftware\Brave-Browser\User Data")).Concat(Firefox())
                                            .Concat(new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Opera Software\Opera GX Stable\Cache"),
                                                            Path.Combine(Local, @"Opera Software\Opera GX Stable\Cache"), Path.Combine(Local, @"Opera Software\Opera Stable\Cache") }) },
            new CleanTarget { Name = "Windows update sharing cache", Note = "Pieces of updates kept to be sent to other PCs.", Default = true, Admin = true,
                              Roots = () => new[] { Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache") } },
            new CleanTarget { Name = "Discord and Steam web caches", Note = "Images and pages already seen. You stay signed in; close both apps to clear everything.", Default = true,
                              Roots = () => new[] { "Cache", "Code Cache", "GPUCache" }.Select(d => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "discord", d))
                                            .Concat(new[] { "Cache", "Code Cache", "GPUCache" }.Select(d => Path.Combine(Local, @"Steam\htmlcache", d))) },
            new CleanTarget { Name = "Old NVIDIA installers", Note = "Drivers already installed, kept by the NVIDIA app. It downloads them again if needed.", Admin = true,
                              Roots = () => new[] { Path.Combine(ProgData, @"NVIDIA Corporation\Downloader"), Path.Combine(Path.GetPathRoot(Win), @"NVIDIA\DisplayDriver") } },
            new CleanTarget { Name = "Shader cache", Note = "DirectX, NVIDIA and AMD. Useful if a game stutters after a driver update, but games rebuild it: the first few minutes may stutter.",
                              Roots = () => new[] { Path.Combine(Local, "D3DSCache"), Path.Combine(Local, @"NVIDIA\DXCache"), Path.Combine(Local, @"NVIDIA\GLCache"),
                                                    Path.Combine(Local, @"AMD\DxCache"), Path.Combine(Local, @"AMD\GLCache") } },
        };
    }
}

// ---------- Privacy ----------
public class PrivacyTweak {
    public string Name, Note, Path, Value; public RegistryKey Root; public int On; public object Off;   // Off null: the value is deleted
    public bool Admin { get { return Root == Registry.LocalMachine; } }
    public virtual bool IsOn { get { return On.Equals(Sys.RegValue(Root, Path, Value)); } }
    public virtual bool Set(bool on) {
        try {
            using (var k = Root.CreateSubKey(Path)) {
                if (on) k.SetValue(Value, On, RegistryValueKind.DWord);
                else if (Off == null) k.DeleteValue(Value, false);
                else k.SetValue(Value, Off, RegistryValueKind.DWord);
            }
            return true;
        } catch { return false; }
    }
}

// Windows keeps its DirectX choices in one "Name=1;Name=0;" string: only our part changes.
public class DirectXTweak : PrivacyTweak {
    public static string Merge(string all, string name, int v) {
        var parts = (all ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Where(p => !p.Trim().StartsWith(name + "=")).ToList();
        parts.Add(name + "=" + v); return string.Join(";", parts) + ";";
    }
    public override bool IsOn { get { return (";" + Sys.RegValue(Root, Path, "DirectXUserGlobalSettings")).Contains(";" + Value + "=1;"); } }
    public override bool Set(bool on) {
        try { using (var k = Root.CreateSubKey(Path)) k.SetValue("DirectXUserGlobalSettings", Merge(k.GetValue("DirectXUserGlobalSettings") as string, Value, on ? 1 : 0)); return true; }
        catch { return false; }
    }
}

static class Privacy {
    const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    static PrivacyTweak T(string name, string note, RegistryKey root, string path, string value, int on, object off) {
        return new PrivacyTweak { Name = name, Note = note, Root = root, Path = path, Value = value, On = on, Off = off };
    }
    // Windows splits its services when the PC has more memory than this (in KB).
    public const string SplitKey = @"SYSTEM\CurrentControlSet\Control", SplitValue = "SvcHostSplitThresholdInKB"; public const int SplitDefault = 0x380000;
    // Lasting performance settings: they stay on without a boost, until turned off here.
    public static readonly List<PrivacyTweak> Performance = new List<PrivacyTweak> {
        T("Graphics card scheduling", "The graphics card manages its own queue: a little less latency on recent cards. After a restart.", Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, 1),
        new DirectXTweak { Name = "Optimizations for windowed games", Note = "Borderless and windowed games get the same low latency as fullscreen ones. Windows 11, at the game's next launch.", Root = Registry.CurrentUser, Path = @"Software\Microsoft\DirectX\UserGpuPreferences", Value = "SwapEffectUpgradeEnable" },
        T("Let the 1 ms timer reach your games", "Since 2020, Windows limits the precise timer to the app that asks for it. This lets the boost's timer benefit every app. Windows 11, after a restart.", Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", 1, null),
        T("Fewer Windows processes", "Windows gives each of its services its own process as soon as a PC has 3.5 GB of memory. This groups them again. If a service crashes, its whole group restarts. After a restart.", Registry.LocalMachine, SplitKey, SplitValue, int.MaxValue, SplitDefault),
        T("No uploads to other PCs", "Windows stops using your connection to send its updates to other PCs.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0, null),
        T("Edge no longer preloads itself", "Microsoft Edge stops starting in the background with Windows. Edge will say it is managed by an organization: that's this setting.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, null),
        T("Edge stops when you close it", "No more Edge processes left running once its window is closed.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, null),
        T("No widgets", "The widgets panel and its background processes no longer start. After a restart.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null),
    };

    public static readonly List<PrivacyTweak> All = new List<PrivacyTweak> {
        T("Turn off the advertising ID", "Apps can no longer track you to show you targeted ads.", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1),
        T("No more suggestions in the Start menu", "The apps Microsoft 'recommends' go away.", Registry.CurrentUser, Cdm, "SubscribedContent-338388Enabled", 0, 1),
        T("No more Windows tips or ads", "The 'Get the most out of Windows' notifications.", Registry.CurrentUser, Cdm, "SubscribedContent-338389Enabled", 0, 1),
        T("No more apps installed without asking", "Windows no longer adds sponsored games and apps on its own.", Registry.CurrentUser, Cdm, "SilentInstalledAppsEnabled", 0, 1),
        T("Turn off personalized experiences", "Microsoft no longer uses your diagnostic data for its suggestions.", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1),
        T("No more Bing results in search", "Start menu search looks only on your PC. After a restart.", Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
        T("Diagnostic data at the minimum", "Windows sends only the bare minimum to Microsoft.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, null),
        T("Turn off activity history", "Windows no longer keeps the list of what you do.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, null),
    };
}

// ---------- Preinstalled apps (Microsoft Store) ----------
public class Bloat { public string Label, Note, Package; }

static class Bloatware {
    // Package name (prefix) -> display name. The Xbox apps aren't in here: they're used by games.
    static readonly string[,] Known = {
        { "Microsoft.BingNews", "News" }, { "Microsoft.BingWeather", "Weather" }, { "Microsoft.BingSearch", "Bing Search" },
        { "Microsoft.GetHelp", "Get Help" }, { "Microsoft.Getstarted", "Tips" }, { "Microsoft.MicrosoftSolitaireCollection", "Microsoft Solitaire Collection" },
        { "Microsoft.WindowsFeedbackHub", "Feedback Hub" }, { "Microsoft.People", "People" }, { "Clipchamp.Clipchamp", "Clipchamp" },
        { "Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office)" }, { "Microsoft.Todos", "Microsoft To Do" }, { "Microsoft.PowerAutomateDesktop", "Power Automate" },
        { "Microsoft.WindowsMaps", "Maps" }, { "Microsoft.ZuneVideo", "Movies & TV" }, { "Microsoft.549981C3F5F10", "Cortana" },
        { "MicrosoftCorporationII.QuickAssist", "Quick Assist" }, { "Microsoft.Copilot", "Copilot" }, { "Microsoft.OutlookForWindows", "Outlook (new)" },
        { "MSTeams", "Microsoft Teams" }, { "MicrosoftTeams", "Microsoft Teams" }, { "Microsoft.SkypeApp", "Skype" }, { "Microsoft.MixedReality.Portal", "Mixed Reality Portal" },
        { "Microsoft.Windows.DevHome", "Dev Home" }, { "Microsoft.YourPhone", "Phone Link" }, { "MicrosoftCorporationII.MicrosoftFamily", "Microsoft Family" },
        { "king.com.", "Candy Crush" },
    };

    static string PowerShell { get { return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"); } }

    public static List<Bloat> List() {
        var r = new List<Bloat>();
        string o = Sys.Run(PowerShell, "-NoProfile -NonInteractive -Command \"Get-AppxPackage | ForEach-Object { $_.Name + '|' + $_.PackageFullName }\"");
        foreach (string line in o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            string[] p = line.Trim().Split('|'); if (p.Length != 2) continue;
            for (int i = 0; i < Known.GetLength(0); i++)
                if (p[0] == Known[i, 0] || (Known[i, 0].EndsWith(".") && p[0].StartsWith(Known[i, 0]))) {
                    if (!r.Any(b => b.Label == Known[i, 1])) r.Add(new Bloat { Label = Known[i, 1], Package = p[1], Note = p[0] });
                    break;
                }
        }
        return r.OrderBy(b => b.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // For your account only; it reinstalls from the Microsoft Store.
    public static bool Remove(Bloat b) {
        if (!System.Text.RegularExpressions.Regex.IsMatch(b.Package, @"^[\w.\-~]+$")) return false;   // package name only, nothing else in the command
        Sys.Run(PowerShell, "-NoProfile -NonInteractive -Command \"Remove-AppxPackage -Package '" + b.Package + "'\"");
        return Sys.LastExit == 0;
    }
}

// ---------- Processes ----------
public class ProcGroup { public string Name, Display, Why; public int Count; public long Memory; public double Cpu; public bool Protected, Slowed; public DateTime Oldest = DateTime.MaxValue; public List<int> Ids = new List<int>(); }

public class ProcWatch {
    // These processes keep Windows running: we don't offer to close them.
    static readonly HashSet<string> System_ = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "explorer", "fontdrvhost",
        "Memory Compression", "sihost", "ctfmon", "audiodg", "spoolsv", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "RuntimeBroker",
        "TextInputHost", "conhost", "dllhost", "taskhostw", "WmiPrvSE", "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "LsaIso",
        "SgrmBroker", "WUDFHost", "dasHost", "smartscreen", "System Idle Process", "BrainUp", "GameBoost", "Secure System", "vmmem", "MpDefenderCoreService", "DefenderSessionHelper", "TabTip" };

    public static bool IsSystem(string name) { return System_.Contains(name); }
    readonly Dictionary<int, TimeSpan> lastCpu = new Dictionary<int, TimeSpan>();
    readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    DateTime lastTime = DateTime.MinValue;

    public List<ProcGroup> Sample() {
        var now = DateTime.UtcNow; double span = (now - lastTime).TotalMilliseconds * Environment.ProcessorCount;
        var groups = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
        var seen = new Dictionary<int, TimeSpan>();
        foreach (var p in Process.GetProcesses()) {
            try {
                string n = p.ProcessName;
                ProcGroup g; if (!groups.TryGetValue(n, out g)) groups[n] = g = new ProcGroup { Name = n, Protected = System_.Contains(n), Why = System_.Contains(n) ? "Windows" : null };
                g.Count++; g.Ids.Add(p.Id); g.Memory += p.PrivateMemorySize64;
                if (p.SessionId == 0 && !g.Protected) { g.Protected = true; g.Why = "background service"; }
                try {
                    var t = p.TotalProcessorTime; seen[p.Id] = t; TimeSpan before;
                    if (lastTime != DateTime.MinValue && lastCpu.TryGetValue(p.Id, out before)) g.Cpu += 100 * (t - before).TotalMilliseconds / span;
                    // The app's first process decides: browsers change the priority of their tabs on their own.
                    if (p.StartTime < g.Oldest) { g.Oldest = p.StartTime; var pr = p.PriorityClass; g.Slowed = pr == ProcessPriorityClass.BelowNormal || pr == ProcessPriorityClass.Idle; }
                } catch { }
            } catch { } finally { p.Dispose(); }
        }
        lastCpu.Clear(); foreach (var kv in seen) lastCpu[kv.Key] = kv.Value;
        lastTime = now;
        foreach (var g in groups.Values) g.Display = Describe(g);
        return groups.Values.Where(g => g.Name != "Idle").OrderByDescending(g => g.Memory).ToList();
    }

    string Describe(ProcGroup g) {
        string d;
        if (names.TryGetValue(g.Name, out d)) return d;
        d = g.Name;
        try {
            string path = Sys.ProcessPath(g.Ids[0]);
            if (path != null) { string desc = FileVersionInfo.GetVersionInfo(path).FileDescription; if (!string.IsNullOrWhiteSpace(desc)) d = desc.Trim(); }
        } catch { }
        names[g.Name] = d; return d;
    }

    // Apps running without any window, that can be closed. Never Windows' own, a game, or the web engine other apps are drawn with.
    public static List<ProcGroup> Background(List<string> games) {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        return new ProcWatch().Sample().Where(g => {
            if (g.Protected || Regex.IsMatch(g.Name, "webview2|webhelper", RegexOptions.IgnoreCase)) return false;
            string path = Sys.ProcessPath(g.Ids[0]);
            if (path == null || path.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || Games.IsGame(g.Name, path, games)) return false;
            foreach (int id in g.Ids) { try { using (var p = Process.GetProcessById(id)) if (p.MainWindowHandle != IntPtr.Zero) return false; } catch { } }
            return true;
        }).ToList();
    }

    // Ticked in advance: only the apps of the slow-down list, update checkers and ASUS Armoury Crate (its fan control is a separate service). The rest may run the sound, a VPN or a mouse.
    public static bool SafeToClose(string name, List<string> slowApps, bool playing) {
        if (playing && Regex.IsMatch(name, "steam|launcher", RegexOptions.IgnoreCase)) return false;   // the game may need its launcher
        return slowApps.Contains(name, StringComparer.OrdinalIgnoreCase) || Regex.IsMatch(name, "update|^asus_framework$|^Armoury|^ASUS DriverHub$|^ADU$|^AcPowerNotification$", RegexOptions.IgnoreCase);
    }

    public static int Kill(ProcGroup g) {
        int n = 0;
        foreach (int id in g.Ids) { try { using (var p = Process.GetProcessById(id)) if (p.ProcessName == g.Name) { p.Kill(); n++; } } catch { } }   // the number may belong to another app by now
        return n;
    }

    // Lowers the app's priority, or puts it back to normal. Returns how many processes accepted (0: protected, e.g. by an anti-cheat).
    public static int SetSlow(ProcGroup g, bool slow) {
        int n = 0;
        foreach (int id in g.Ids) { try { using (var p = Process.GetProcessById(id)) { p.PriorityClass = slow ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal; n++; } } catch { } }
        return n;
    }
}
}
