// Copyright (c) 2026 fr3nchh - Tous droits réservés. Logiciel propriétaire, voir LICENSE.
// BrainUp : la note du PC, le matériel, le nettoyage complet, la confidentialité, les applis préinstallées et les processus.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BrainUp {

// ---------- Matériel ----------
static class Hardware {
    [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
    public static TimeSpan Uptime { get { return TimeSpan.FromMilliseconds(GetTickCount64()); } }

    public static string Cpu() {
        var v = Sys.RegValue(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") as string;
        return v == null ? "Processeur inconnu" : System.Text.RegularExpressions.Regex.Replace(v, @"\(R\)|\(TM\)|\s+\d+-Core Processor|\s+CPU|\s+@.*", "").Trim();
    }

    // La carte graphique dédiée si elle existe (NVIDIA, AMD), sinon la première trouvée.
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
        return real.FirstOrDefault(n => System.Text.RegularExpressions.Regex.IsMatch(n, "NVIDIA|GeForce|Radeon|AMD|Arc")) ?? real.FirstOrDefault() ?? "Carte graphique inconnue";
    }

    public static string Board() {
        const string k = @"HARDWARE\DESCRIPTION\System\BIOS";
        string m = Sys.RegValue(Registry.LocalMachine, k, "BaseBoardManufacturer") as string, p = Sys.RegValue(Registry.LocalMachine, k, "BaseBoardProduct") as string;
        if (string.IsNullOrWhiteSpace(p)) return "Carte mère inconnue";
        return (string.IsNullOrWhiteSpace(m) || p.StartsWith(m.Split(' ')[0], StringComparison.OrdinalIgnoreCase) ? p : m.Split(' ')[0] + " " + p).Trim();
    }

    public static string Windows() {
        const string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        int build; int.TryParse(Sys.RegValue(Registry.LocalMachine, k, "CurrentBuildNumber") as string, out build);
        string ver = Sys.RegValue(Registry.LocalMachine, k, "DisplayVersion") as string;
        return (build >= 22000 ? "Windows 11" : "Windows 10") + (ver != null ? " " + ver : "");
    }

    public static string Ram() { int p; long f, t; Sys.Ram(out p, out f, out t); return Math.Round(t / 1024.0) + " Go de RAM"; }
}

// ---------- Températures ----------
// Sans pilote ni bibliothèque : GPU via nvidia-smi (fourni avec les pilotes NVIDIA),
// CPU via la zone thermique ACPI (WMI). Cette dernière n'est pas toujours exposée sur PC fixe.
public struct TempReading { public string Label; public int Celsius; public bool Ok; public string Note; }

static class Temps {
    static string PowerShell { get { return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"); } }

    static string Smi() {
        foreach (var p in new[] {
            Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe") })
            if (File.Exists(p)) return p;
        return null;
    }

    // "3032" (dixièmes de kelvin) -> 30 °C. Rejette les valeurs aberrantes.
    public static bool ParseAcpi(string raw, out int c) {
        c = 0; int k10;
        if (!int.TryParse((raw ?? "").Trim(), out k10) || k10 <= 0) return false;
        c = (int)Math.Round(k10 / 10.0 - 273.15);
        return c > 0 && c < 125;
    }

    // Première ligne numérique de la sortie de nvidia-smi (qui peut être décimale, ex. "46.77").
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

    public static TempReading Cpu() {
        int c;
        if (Lhm.TryCpu(out c)) return new TempReading { Label = "Processeur", Celsius = c, Ok = true };
        // Repli : la zone thermique ACPI de Windows (sans pilote), pas toujours exposée.
        string o = Sys.Run(PowerShell, "-NoProfile -NonInteractive -Command \"(Get-CimInstance -Namespace root/WMI -ClassName MSAcpi_ThermalZoneTemperature -ErrorAction SilentlyContinue | Select-Object -First 1).CurrentTemperature\"");
        if (ParseAcpi(o, out c)) return new TempReading { Label = "Processeur", Celsius = c, Ok = true };
        return new TempReading { Label = "Processeur", Ok = false,
            Note = Sys.IsAdmin ? "capteur non lisible sur ce PC" : "lance BrainUp en administrateur pour l'afficher" };
    }

    public static TempReading Gpu() {
        string smi = Smi();
        if (smi == null) return new TempReading { Label = "Carte graphique", Ok = false, Note = "nvidia-smi introuvable (carte non NVIDIA ?)" };
        string o = Sys.Run(smi, "--query-gpu=temperature.gpu --format=csv,noheader,nounits");
        int c;
        if (ParseSmi(o, out c)) return new TempReading { Label = "Carte graphique", Celsius = c, Ok = true };
        return new TempReading { Label = "Carte graphique", Ok = false, Note = "lecture impossible" };
    }
}

// ---------- Note du PC ----------
public class ScorePart { public string Name, Hint; public int Value; }

static class Score {
    // Une note sur 100 par domaine. Le conseil (Hint) dit quoi faire si la note n'est pas pleine.
    public static List<ScorePart> Run(IList<int> pings, string target) {
        var l = new List<ScorePart>();
        Func<string, int, string, ScorePart> add = (n, v, h) => { var p = new ScorePart { Name = n, Value = Math.Max(0, Math.Min(100, v)), Hint = h }; l.Add(p); return p; };

        // Jeux : les réglages Windows qui comptent pour les FPS
        int g = 0; var gh = new List<string>();
        if (!0.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"))) g += 25; else gh.Add("active le Mode jeu");
        if (!1.Equals(Sys.RegValue(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled"))) g += 25; else gh.Add("coupe l'enregistrement de la Game Bar");
        if (!1.Equals(Sys.RegValue(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"))) g += 25; else gh.Add("active la planification GPU");
        int[] hz = Native.RefreshRates();
        if (hz[0] >= hz[1]) g += 25; else gh.Add(string.Format("passe ton écran à {0} Hz", hz[1]));
        add("Jeux", g, string.Join(", ", gh));

        // Système : alimentation et redémarrage
        int s = 0; var sh = new List<string>(); int ac, dc;
        if (Booster.ReadPower("SUB_PROCESSOR", "PROCTHROTTLEMIN", out ac, out dc) && ac >= 100) s += 40; else sh.Add("allume le boost du PC");
        Native.POWER pw;
        if (!(Native.GetSystemPowerStatus(out pw) && pw.ACLineStatus == 0 && pw.BatteryFlag != 128)) s += 30; else sh.Add("branche le chargeur");
        if (Hardware.Uptime.TotalDays < 3) s += 30; else sh.Add(string.Format("redémarre ton PC (allumé depuis {0} jours)", (int)Hardware.Uptime.TotalDays));
        add("Système", s, string.Join(", ", sh));

        int pct; long free, total; Sys.Ram(out pct, out free, out total);
        add("Mémoire", (int)(pct * 2.5), "ferme des applis ou libère la RAM");

        var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        int diskFree = d.TotalSize > 0 ? (int)(100 * d.AvailableFreeSpace / d.TotalSize) : 100;
        add("Stockage", diskFree * 4, "fais de la place sur le disque " + d.Name.TrimEnd('\\', ':') + " (page Nettoyage)");

        int on = 0; try { on = StartupApps.List().Count(i => i.Enabled); } catch { }
        add("Démarrage", 100 - 8 * Math.Max(0, on - 3), string.Format("coupe des applis au démarrage ({0} actives)", on));

        if (!pings.Any(p => p >= 0)) pings = Net.PingMany(target, 4);   // au lancement : pas encore de mesure
        var st = PingStats.Of(pings);
        if (st.Has) add("Réseau", 100 - Math.Max(0, (st.Avg - 30) / 2) - st.Loss * 5 - Math.Max(0, st.Jitter - 10), "lance l'analyse du réseau");
        else add("Réseau", 0, "pas de connexion à Internet");

        var pr = Privacy.All; int done = pr.Count(t => t.IsOn);
        add("Confidentialité", 100 * done / pr.Count, "coupe le pistage dans la page Windows");
        return l;
    }
}

// ---------- Nettoyage ----------
public class CleanTarget {
    public string Name, Note; public bool Admin, Default; public long Size;
    public Func<IEnumerable<string>> Roots;   // dossiers dont le contenu est supprimé
    public string Pattern = "*";              // fichiers visés dans ces dossiers
    public bool Usable { get { return !Admin || Sys.IsAdmin; } }

    IEnumerable<string> Targets() {
        foreach (string r in Roots().Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)) {
            if (Pattern == "*") { foreach (var f in Tools.Files(r)) yield return f; }
            else { string[] fs; try { fs = Directory.GetFiles(r, Pattern); } catch { continue; } foreach (var f in fs) yield return f; }
        }
    }

    public long Measure() { long n = 0; foreach (var f in Targets()) { try { n += new FileInfo(f).Length; } catch { } } Size = n; return n; }

    // Les fichiers ouverts (navigateur lancé, jeu en cours…) sont ignorés.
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

    // Les profils d'un navigateur Chromium (Default, Profile 1…) et leurs caches.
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
            new CleanTarget { Name = "Fichiers temporaires de ton compte", Note = "Ce que tes applis et leurs installations laissent derrière elles.", Default = true,
                              Roots = () => new[] { Path.GetTempPath() } },
            new CleanTarget { Name = "Fichiers temporaires de Windows", Note = "Le dossier Temp de Windows.", Default = true, Admin = true,
                              Roots = () => new[] { Path.Combine(Win, "Temp") } },
            new CleanTarget { Name = "Téléchargements de Windows Update", Note = "Les mises à jour déjà installées. Windows les retélécharge s'il en a besoin.", Default = true, Admin = true,
                              Roots = () => new[] { Path.Combine(Win, @"SoftwareDistribution\Download") } },
            new CleanTarget { Name = "Rapports de plantage", Note = "Les rapports envoyés ou en attente quand une appli plante.", Default = true,
                              Roots = () => new[] { Path.Combine(Local, "CrashDumps"), Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(ProgData, @"Microsoft\Windows\WER\ReportQueue") } },
            new CleanTarget { Name = "Miniatures des images", Note = "Windows les recrée quand tu ouvres un dossier.", Default = true, Pattern = "thumbcache_*.db",
                              Roots = () => new[] { Path.Combine(Local, @"Microsoft\Windows\Explorer") } },
            new CleanTarget { Name = "Cache des navigateurs", Note = "Chrome, Edge, Brave, Opera et Firefox. Tu restes connecté à tes sites ; ferme le navigateur pour tout vider.", Default = true,
                              Roots = () => Chromium(@"Google\Chrome\User Data").Concat(Chromium(@"Microsoft\Edge\User Data"))
                                            .Concat(Chromium(@"BraveSoftware\Brave-Browser\User Data")).Concat(Firefox())
                                            .Concat(new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Opera Software\Opera GX Stable\Cache"),
                                                            Path.Combine(Local, @"Opera Software\Opera GX Stable\Cache"), Path.Combine(Local, @"Opera Software\Opera Stable\Cache") }) },
            new CleanTarget { Name = "Cache des shaders", Note = "DirectX, NVIDIA et AMD. Utile si un jeu saccade après une mise à jour du pilote, mais les jeux le reconstruisent : les premières minutes peuvent saccader.",
                              Roots = () => new[] { Path.Combine(Local, "D3DSCache"), Path.Combine(Local, @"NVIDIA\DXCache"), Path.Combine(Local, @"NVIDIA\GLCache"),
                                                    Path.Combine(Local, @"AMD\DxCache"), Path.Combine(Local, @"AMD\GLCache") } },
        };
    }
}

// ---------- Confidentialité ----------
public class PrivacyTweak {
    public string Name, Note, Path, Value; public RegistryKey Root; public int On; public object Off;   // Off null : la valeur est supprimée
    public bool Admin { get { return Root == Registry.LocalMachine; } }
    public bool IsOn { get { return On.Equals(Sys.RegValue(Root, Path, Value)); } }
    public bool Set(bool on) {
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

static class Privacy {
    const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    static PrivacyTweak T(string name, string note, RegistryKey root, string path, string value, int on, object off) {
        return new PrivacyTweak { Name = name, Note = note, Root = root, Path = path, Value = value, On = on, Off = off };
    }
    public static readonly List<PrivacyTweak> All = new List<PrivacyTweak> {
        T("Couper l'identifiant de publicité", "Les applis ne peuvent plus te suivre pour te montrer des pubs ciblées.", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1),
        T("Plus de suggestions dans le menu Démarrer", "Les applis « recommandées » par Microsoft disparaissent.", Registry.CurrentUser, Cdm, "SubscribedContent-338388Enabled", 0, 1),
        T("Plus d'astuces ni de pubs de Windows", "Les notifications « Tirez le meilleur parti de Windows ».", Registry.CurrentUser, Cdm, "SubscribedContent-338389Enabled", 0, 1),
        T("Plus d'applis installées sans te demander", "Windows n'ajoute plus de jeux et d'applis sponsorisés tout seul.", Registry.CurrentUser, Cdm, "SilentInstalledAppsEnabled", 0, 1),
        T("Couper les expériences personnalisées", "Microsoft n'utilise plus tes données de diagnostic pour ses suggestions.", Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1),
        T("Plus de résultats Bing dans la recherche", "La recherche du menu Démarrer cherche seulement sur ton PC. Après redémarrage.", Registry.CurrentUser, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
        T("Données de diagnostic au minimum", "Windows envoie seulement le strict nécessaire à Microsoft.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1, null),
        T("Couper l'historique d'activité", "Windows ne garde plus la liste de ce que tu fais.", Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, null),
    };
}

// ---------- Applis préinstallées (Microsoft Store) ----------
public class Bloat { public string Label, Note, Package; }

static class Bloatware {
    // Nom du paquet (début) -> nom affiché. Les applis Xbox ne sont pas dedans : elles servent aux jeux.
    static readonly string[,] Known = {
        { "Microsoft.BingNews", "Actualités" }, { "Microsoft.BingWeather", "Météo" }, { "Microsoft.BingSearch", "Recherche Bing" },
        { "Microsoft.GetHelp", "Obtenir de l'aide" }, { "Microsoft.Getstarted", "Astuces" }, { "Microsoft.MicrosoftSolitaireCollection", "Microsoft Solitaire Collection" },
        { "Microsoft.WindowsFeedbackHub", "Hub de commentaires" }, { "Microsoft.People", "Contacts" }, { "Clipchamp.Clipchamp", "Clipchamp" },
        { "Microsoft.MicrosoftOfficeHub", "Microsoft 365 (Office)" }, { "Microsoft.Todos", "Microsoft To Do" }, { "Microsoft.PowerAutomateDesktop", "Power Automate" },
        { "Microsoft.WindowsMaps", "Cartes" }, { "Microsoft.ZuneVideo", "Films et TV" }, { "Microsoft.549981C3F5F10", "Cortana" },
        { "MicrosoftCorporationII.QuickAssist", "Assistance rapide" }, { "Microsoft.Copilot", "Copilot" }, { "Microsoft.OutlookForWindows", "Outlook (nouveau)" },
        { "MSTeams", "Microsoft Teams" }, { "MicrosoftTeams", "Microsoft Teams" }, { "Microsoft.SkypeApp", "Skype" }, { "Microsoft.MixedReality.Portal", "Portail de réalité mixte" },
        { "Microsoft.Windows.DevHome", "Dev Home" }, { "Microsoft.YourPhone", "Lien avec le mobile" }, { "MicrosoftCorporationII.MicrosoftFamily", "Microsoft Family" },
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

    // Pour ton compte seulement ; elle se réinstalle depuis le Microsoft Store.
    public static bool Remove(Bloat b) {
        if (!System.Text.RegularExpressions.Regex.IsMatch(b.Package, @"^[\w.\-~]+$")) return false;   // nom de paquet seulement, rien d'autre dans la commande
        Sys.Run(PowerShell, "-NoProfile -NonInteractive -Command \"Remove-AppxPackage -Package '" + b.Package + "'\"");
        return Sys.LastExit == 0;
    }
}

// ---------- Processus ----------
public class ProcGroup { public string Name, Display, Why; public int Count; public long Memory; public double Cpu; public bool Protected; public List<int> Ids = new List<int>(); }

public class ProcWatch {
    // Ces processus font tourner Windows : on ne propose pas de les fermer.
    static readonly HashSet<string> System_ = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "explorer", "fontdrvhost",
        "Memory Compression", "sihost", "ctfmon", "audiodg", "spoolsv", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "RuntimeBroker",
        "TextInputHost", "conhost", "dllhost", "taskhostw", "WmiPrvSE", "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "LsaIso",
        "SgrmBroker", "WUDFHost", "dasHost", "smartscreen", "System Idle Process", "BrainUp", "GameBoost", "Secure System", "vmmem", "MpDefenderCoreService" };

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
                if (p.SessionId == 0 && !g.Protected) { g.Protected = true; g.Why = "service en fond"; }
                try {
                    var t = p.TotalProcessorTime; seen[p.Id] = t; TimeSpan before;
                    if (lastTime != DateTime.MinValue && lastCpu.TryGetValue(p.Id, out before)) g.Cpu += 100 * (t - before).TotalMilliseconds / span;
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

    public static int Kill(ProcGroup g) {
        int n = 0;
        foreach (int id in g.Ids) { try { using (var p = Process.GetProcessById(id)) { p.Kill(); n++; } } catch { } }
        return n;
    }

    public static int Lower(ProcGroup g) {
        int n = 0;
        foreach (int id in g.Ids) { try { using (var p = Process.GetProcessById(id)) { p.PriorityClass = ProcessPriorityClass.BelowNormal; n++; } } catch { } }
        return n;
    }
}
}
