// Copyright (c) 2026 fr3nchh - Tous droits réservés. Logiciel propriétaire, voir LICENSE.
// Température du processeur via LibreHardwareMonitorLib (embarquée). Installe un pilote noyau :
// demande les droits administrateur. Sans eux, ou si la lecture échoue, Temps.Cpu bascule sur un repli.
using System;
using LibreHardwareMonitor.Hardware;

namespace BrainUp {

class UpdateVisitor : IVisitor {
    public void VisitComputer(IComputer computer) { computer.Traverse(this); }
    public void VisitHardware(IHardware hardware) { hardware.Update(); foreach (IHardware sub in hardware.SubHardware) sub.Accept(this); }
    public void VisitSensor(ISensor sensor) { }
    public void VisitParameter(IParameter parameter) { }
}

static class Lhm {
    static Computer computer;
    static readonly UpdateVisitor visitor = new UpdateVisitor();
    static bool failed;
    static readonly object gate = new object();   // LHM n'est pas thread-safe
    public static string Error;   // pour le diagnostic (--iatest)

    // Température du processeur en °C. Faux si indisponible (pas d'admin, pilote refusé, capteur absent).
    public static bool TryCpu(out int c) {
        c = 0;
        lock (gate) {
        if (failed) return false;
        try {
            if (computer == null) { computer = new Computer { IsCpuEnabled = true }; computer.Open(); }
            computer.Accept(visitor);
            double best = 0, max = 0; bool hasBest = false, any = false;
            foreach (var hw in computer.Hardware) {
                if (hw.HardwareType != HardwareType.Cpu) continue;
                foreach (var s in hw.Sensors) {
                    if (s.SensorType != SensorType.Temperature || !s.Value.HasValue) continue;
                    double v = s.Value.Value; any = true; if (v > max) max = v;
                    string n = s.Name ?? "";
                    // Capteur « global » du CPU selon le fabricant : Intel = Package, AMD = Tctl/Tdie.
                    if (!hasBest && (n.IndexOf("Package", StringComparison.OrdinalIgnoreCase) >= 0
                                  || n.IndexOf("Tctl", StringComparison.OrdinalIgnoreCase) >= 0
                                  || n.IndexOf("Tdie", StringComparison.OrdinalIgnoreCase) >= 0)) { best = v; hasBest = true; }
                }
            }
            double pick = hasBest ? best : max;
            if ((hasBest || any) && pick > 0 && pick < 125) { c = (int)Math.Round(pick); return true; }
            Error = any ? "capteurs présents mais valeur hors plage" : "aucun capteur de température CPU (pilote noyau non chargé ?)";
            return false;
        } catch (Exception ex) { failed = true; Error = ex.GetType().Name + ": " + ex.Message; Close(); return false; }
        }
    }

    public static void Close() { try { if (computer != null) { computer.Close(); computer = null; } } catch { } }
}
}
