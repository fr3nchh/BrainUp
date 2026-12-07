// Copyright (c) 2026 fr3nchh - Licensed under MIT, see LICENSE.
// BrainUp: the optimization assistant. A local, offline AI: it reads the PC's state
// (already measured by the rest of the app) and works out, in order, what to tune and why.
using System;
using System.Collections.Generic;
using System.Linq;

namespace BrainUp {

// The facts about the PC, as the app has already measured them. Nothing leaves here.
public struct PcFacts {
    public int Note;          // PC score out of 100
    public bool Boosting;     // is the whole-PC boost active?
    public bool Admin;
    public long Junk;         // bytes of junk files safe to delete
    public int RamUsed;       // % of RAM used
    public int PrivacyOff;    // tracking settings still active
    public int StartupOn;     // apps launched at Windows startup
    public int HeavyProcs;    // apps eating a lot of memory or CPU
    public double UptimeDays; // how long the PC has been on
    public int CpuTemp, GpuTemp; // °C, 0 if unknown
}

// A recommendation: what, why, and the one-click action (Fix) if there is one.
public class Reco {
    public int Priority;              // the higher, the more important
    public string Title, Why;
    public string Button;             // button text, null = advice only
    public string Fix;                // action: "boost","ram","clean","privacy","go:Startup","go:Proc", null
}

static class Advisor {
    const long GB = 1L << 30, MB = 1L << 20;

    public static List<Reco> Plan(PcFacts f) {
        var r = new List<Reco>();
        Action<int, string, string, string, string> add = (prio, title, why, btn, fix) =>
            r.Add(new Reco { Priority = prio, Title = title, Why = why, Button = btn, Fix = fix });

        if (f.CpuTemp >= 85 || f.GpuTemp >= 85) {
            string who = f.CpuTemp >= 85 && f.GpuTemp >= 85 ? string.Format("Your PC is running hot (processor {0} °C, graphics card {1} °C)", f.CpuTemp, f.GpuTemp)
                       : f.CpuTemp >= 85 ? "The processor is running hot (" + f.CpuTemp + " °C)"
                       : "The graphics card is running hot (" + f.GpuTemp + " °C)";
            add(95, who,
                "Above 85 °C, the PC throttles itself to stay safe (so less performance) and wears out faster. Check that the fans are spinning and the vents aren't clogged with dust; close heavy apps.",
                null, null);
        }

        if (!f.Boosting)
            add(90, "Turn on the whole-PC boost",
                "Windows stays tuned to save energy, not for speed. The boost puts the processor at full power and calms background tasks: more stable performance, right away.",
                "Turn on boost", "boost");

        if (f.RamUsed >= 80)
            add(85, string.Format("Memory is almost full ({0}%)", f.RamUsed),
                "When the RAM maxes out, Windows writes to the disk and everything slows down. I free the memory apps hold on to without using it.",
                "Free the RAM", "ram");
        else if (f.RamUsed >= 65)
            add(45, string.Format("Memory is filling up ({0}%)", f.RamUsed),
                "Still some headroom, but freeing unused memory avoids stutter when you launch a game.",
                "Free the RAM", "ram");

        if (f.Junk >= 300 * MB)
            add(50 + (int)Math.Min(40, f.Junk / (50 * MB)), "Reclaim " + Sys.Size(f.Junk) + " of space",
                "Caches and temporary files that Windows and your apps keep for nothing. Deleting them frees the disk and makes it snappier. Your documents and your games are not touched.",
                "Clean", "clean");

        if (f.StartupOn > 4)
            add(55, f.StartupOn + " apps launch with Windows",
                "Each startup app slows down the boot and takes memory in the background all day. Turn off the ones you don't need from the start.",
                "See startup", "go:Startup");

        if (f.HeavyProcs > 0)
            add(48, f.HeavyProcs + (f.HeavyProcs > 1 ? " heavy apps are open" : " heavy app is open"),
                "They take a lot of memory or processor. Close or slow down the ones you aren't using to hand control back to your game.",
                "See processes", "go:Proc");

        if (f.PrivacyOff > 0)
            add(40, f.PrivacyOff + " tracking settings still active",
                "Windows sends data to Microsoft and shows ads and suggestions. Turning them off protects your privacy and lightens the system a little.",
                "Turn all off", "privacy");

        if (f.UptimeDays >= 3)
            add(35, "PC on for " + (int)f.UptimeDays + " days",
                "A restart clears the memory, finishes pending updates and sets Windows straight again. It's often the most effective move — do it when you can.",
                null, null);

        return r.OrderByDescending(x => x.Priority).ToList();
    }

    // The assistant's opening line.
    public static string Headline(int note, List<Reco> recos) {
        if (recos.Count == 0)
            return string.Format("Nothing to report: your PC is already well tuned ({0}/100). Come back after installing games or apps.", note);
        int fixable = recos.Count(x => x.Fix != null && !x.Fix.StartsWith("go:"));
        string lead = note >= 75 ? "Good shape" : note >= 55 ? "Could be better" : "There's work to do";
        return string.Format("{0} ({1}/100). {2} point{3} to fix{4} — start with \"{5}\".",
            lead, note, recos.Count, recos.Count > 1 ? "s" : "",
            fixable > 0 ? ", " + fixable + " of them one click away" : "", recos[0].Title);
    }

    // Checks the logic: returns null if all is well, otherwise the problem.
    public static string SelfCheck() {
        var bad = Plan(new PcFacts { Note = 40, Boosting = false, Admin = true, Junk = GB, RamUsed = 90, PrivacyOff = 3, StartupOn = 8, HeavyProcs = 2, UptimeDays = 10 });
        if (bad.Count == 0) return "no reco on a PC in bad shape";
        for (int i = 1; i < bad.Count; i++) if (bad[i].Priority > bad[i - 1].Priority) return "recos sorted wrong";
        if (bad[0].Fix != "boost") return "boost should be the priority";
        if (!bad.Any(x => x.Fix == "ram")) return "full RAM should show up";
        var good = Plan(new PcFacts { Note = 95, Boosting = true, Admin = true, Junk = 0, RamUsed = 30, PrivacyOff = 0, StartupOn = 2, HeavyProcs = 0, UptimeDays = 0, CpuTemp = 50, GpuTemp = 45 });
        if (good.Count != 0) return "recos on an already-tuned PC";
        var hot = Plan(new PcFacts { Note = 95, Boosting = true, Admin = true, Junk = 0, RamUsed = 30, PrivacyOff = 0, StartupOn = 2, HeavyProcs = 0, UptimeDays = 0, CpuTemp = 92, GpuTemp = 40 });
        if (hot.Count == 0 || hot[0].Priority < 95) return "the temperature alert doesn't come up first";
        return null;
    }
}
}
