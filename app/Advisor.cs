// Copyright (c) 2026 fr3nchh - Tous droits réservés. Logiciel propriétaire, voir LICENSE.
// BrainUp : l'assistant d'optimisation. Une IA locale, hors-ligne : elle lit l'état du PC
// (déjà mesuré par le reste de l'app) et en déduit, dans l'ordre, quoi régler et pourquoi.
using System;
using System.Collections.Generic;
using System.Linq;

namespace BrainUp {

// Les faits sur le PC, tels que l'app les a déjà mesurés. Rien ne sort d'ici.
public struct PcFacts {
    public int Note;          // note du PC sur 100
    public bool Boosting;     // le boost de tout le PC est-il actif ?
    public bool Admin;
    public long Junk;         // octets de fichiers inutiles sûrs à supprimer
    public int RamUsed;       // % de RAM utilisée
    public int PrivacyOff;    // réglages de pistage encore actifs
    public int StartupOn;     // applis lancées au démarrage de Windows
    public int HeavyProcs;    // applis qui mangent beaucoup de mémoire ou de CPU
    public double UptimeDays; // depuis combien de temps le PC est allumé
    public int CpuTemp, GpuTemp; // °C, 0 si inconnu
}

// Une recommandation : quoi, pourquoi, et l'action d'un clic (Fix) si elle existe.
public class Reco {
    public int Priority;              // plus c'est haut, plus c'est prioritaire
    public string Title, Why;
    public string Button;             // texte du bouton, null = conseil seulement
    public string Fix;                // action : "boost","ram","clean","privacy","go:Startup","go:Proc", null
}

static class Advisor {
    const long GB = 1L << 30, MB = 1L << 20;

    public static List<Reco> Plan(PcFacts f) {
        var r = new List<Reco>();
        Action<int, string, string, string, string> add = (prio, title, why, btn, fix) =>
            r.Add(new Reco { Priority = prio, Title = title, Why = why, Button = btn, Fix = fix });

        if (f.CpuTemp >= 85 || f.GpuTemp >= 85) {
            string who = f.CpuTemp >= 85 && f.GpuTemp >= 85 ? string.Format("Ton PC chauffe (processeur {0} °C, carte graphique {1} °C)", f.CpuTemp, f.GpuTemp)
                       : f.CpuTemp >= 85 ? "Le processeur chauffe (" + f.CpuTemp + " °C)"
                       : "La carte graphique chauffe (" + f.GpuTemp + " °C)";
            add(95, who,
                "Au-dessus de 85 °C, le PC se bride tout seul pour se protéger (donc moins de performances) et s'use plus vite. Vérifie que les ventilateurs tournent et que les aérations ne sont pas bouchées par la poussière ; ferme les applis lourdes.",
                null, null);
        }

        if (!f.Boosting)
            add(90, "Active le boost de tout le PC",
                "Windows reste réglé pour économiser l'énergie, pas pour la vitesse. Le boost met le processeur à pleine puissance et calme les tâches de fond : des performances plus stables, tout de suite.",
                "Activer le boost", "boost");

        if (f.RamUsed >= 80)
            add(85, string.Format("La mémoire est presque pleine ({0} %)", f.RamUsed),
                "Quand la RAM sature, Windows écrit sur le disque et tout ralentit. Je libère la mémoire que les applis gardent sans s'en servir.",
                "Libérer la RAM", "ram");
        else if (f.RamUsed >= 65)
            add(45, string.Format("La mémoire se remplit ({0} %)", f.RamUsed),
                "Encore de la marge, mais libérer la mémoire inutilisée évite les saccades quand tu lances un jeu.",
                "Libérer la RAM", "ram");

        if (f.Junk >= 300 * MB)
            add(50 + (int)Math.Min(40, f.Junk / (50 * MB)), "Récupère " + Sys.Size(f.Junk) + " d'espace",
                "Des caches et fichiers temporaires que Windows et tes applis gardent pour rien. Les supprimer libère le disque et le rend plus réactif. Tes documents et tes jeux ne sont pas touchés.",
                "Nettoyer", "clean");

        if (f.StartupOn > 4)
            add(55, f.StartupOn + " applis se lancent avec Windows",
                "Chaque appli au démarrage ralentit l'allumage et occupe de la mémoire en fond toute la journée. Désactive celles dont tu n'as pas besoin dès le départ.",
                "Voir le démarrage", "go:Startup");

        if (f.HeavyProcs > 0)
            add(48, f.HeavyProcs + (f.HeavyProcs > 1 ? " applis lourdes sont ouvertes" : " appli lourde est ouverte"),
                "Elles prennent beaucoup de mémoire ou de processeur. Ferme ou ralentis celles que tu n'utilises pas pour rendre la main à ton jeu.",
                "Voir les processus", "go:Proc");

        if (f.PrivacyOff > 0)
            add(40, f.PrivacyOff + " réglages de pistage encore actifs",
                "Windows envoie des données à Microsoft et affiche des pubs et des suggestions. Les couper protège ta vie privée et allège un peu le système.",
                "Tout couper", "privacy");

        if (f.UptimeDays >= 3)
            add(35, "PC allumé depuis " + (int)f.UptimeDays + " jours",
                "Un redémarrage vide la mémoire, termine les mises à jour en attente et remet Windows d'aplomb. C'est souvent le geste le plus efficace — fais-le quand tu peux.",
                null, null);

        return r.OrderByDescending(x => x.Priority).ToList();
    }

    // La phrase d'accueil de l'assistant.
    public static string Headline(int note, List<Reco> recos) {
        if (recos.Count == 0)
            return string.Format("Rien à signaler : ton PC est déjà bien réglé ({0}/100). Reviens après avoir installé des jeux ou des applis.", note);
        int fixable = recos.Count(x => x.Fix != null && !x.Fix.StartsWith("go:"));
        string lead = note >= 75 ? "Bon état" : note >= 55 ? "Ça peut mieux faire" : "Il y a du travail";
        return string.Format("{0} ({1}/100). {2} point{3} à régler{4} — commence par « {5} ».",
            lead, note, recos.Count, recos.Count > 1 ? "s" : "",
            fixable > 0 ? ", dont " + fixable + " en un clic" : "", recos[0].Title);
    }

    // Vérifie la logique : renvoie null si tout va bien, sinon le problème.
    public static string SelfCheck() {
        var bad = Plan(new PcFacts { Note = 40, Boosting = false, Admin = true, Junk = GB, RamUsed = 90, PrivacyOff = 3, StartupOn = 8, HeavyProcs = 2, UptimeDays = 10 });
        if (bad.Count == 0) return "aucune reco sur un PC en mauvais état";
        for (int i = 1; i < bad.Count; i++) if (bad[i].Priority > bad[i - 1].Priority) return "recos mal triées";
        if (bad[0].Fix != "boost") return "le boost devrait être la priorité";
        if (!bad.Any(x => x.Fix == "ram")) return "la RAM pleine devrait ressortir";
        var good = Plan(new PcFacts { Note = 95, Boosting = true, Admin = true, Junk = 0, RamUsed = 30, PrivacyOff = 0, StartupOn = 2, HeavyProcs = 0, UptimeDays = 0, CpuTemp = 50, GpuTemp = 45 });
        if (good.Count != 0) return "des recos sur un PC déjà réglé";
        var hot = Plan(new PcFacts { Note = 95, Boosting = true, Admin = true, Junk = 0, RamUsed = 30, PrivacyOff = 0, StartupOn = 2, HeavyProcs = 0, UptimeDays = 0, CpuTemp = 92, GpuTemp = 40 });
        if (hot.Count == 0 || hot[0].Priority < 95) return "l'alerte température ne ressort pas en premier";
        return null;
    }
}
}
