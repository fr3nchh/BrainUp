// Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
// Temperatures and graphics card load via LibreHardwareMonitorLib (embedded). The processor needs a kernel
// driver, so administrator rights; the graphics card doesn't. If a read fails, Temps switches to a fallback.
using System;
using LibreHardwareMonitor.Hardware;

namespace BrainUp {

static class Lhm {
    static Computer computer;
    static bool failed;
    static DateTime last;
    static readonly object gate = new object();   // LHM is not thread-safe
    public static string Error;   // for diagnostics (--iatest)
    public static int CpuTemp, GpuTemp, GpuLoad = -1;   // °C (0: unknown) and % (-1: unknown)

    // Refreshes the values above, at most once a second. False if the library can't be used on this PC.
    public static bool Read() {
        lock (gate) {
            if (failed) return false;
            if ((DateTime.UtcNow - last).TotalSeconds < 1) return true;
            try {
                if (computer == null) { computer = new Computer { IsCpuEnabled = Sys.IsAdmin, IsGpuEnabled = true }; computer.Open(); }
                int cpu = 0, gpu = 0, load = -1;
                foreach (var hw in computer.Hardware) {
                    if (hw.HardwareType == HardwareType.GpuIntel && gpu > 0) continue;   // the dedicated card wins over the integrated one
                    hw.Update();
                    if (hw.HardwareType == HardwareType.Cpu) cpu = Temperature(hw, "Package", "Tctl", "Tdie");   // the "global" sensor: Intel, then AMD
                    else {
                        int t = Temperature(hw, "GPU Core");
                        if (t < gpu) continue;
                        gpu = t;
                        foreach (var s in hw.Sensors) if (s.SensorType == SensorType.Load && s.Name == "GPU Core" && s.Value.HasValue) load = (int)Math.Round(s.Value.Value);
                    }
                }
                if (cpu == 0) Error = "no CPU temperature sensor (kernel driver not loaded?)";
                CpuTemp = cpu; GpuTemp = gpu; GpuLoad = load; last = DateTime.UtcNow;
                return true;
            } catch (Exception ex) { failed = true; Error = ex.GetType().Name + ": " + ex.Message; Close(); return false; }
        }
    }

    // The first sensor with one of these names, otherwise the hottest. 0 if there is none.
    static int Temperature(IHardware hw, params string[] names) {
        double max = 0;
        foreach (var s in hw.Sensors) {
            if (s.SensorType != SensorType.Temperature || !s.Value.HasValue || s.Value <= 0 || s.Value >= 125) continue;
            foreach (string n in names) if ((s.Name ?? "").IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return (int)Math.Round(s.Value.Value);
            max = Math.Max(max, s.Value.Value);
        }
        return (int)Math.Round(max);
    }

    public static void Close() { try { if (computer != null) { computer.Close(); computer = null; } } catch { } }
}
}
