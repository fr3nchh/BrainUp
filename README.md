# BrainUp

Une app Windows qui optimise ton PC pour jouer, et son site.

- **L'app** (`BrainUp.exe`) : elle repère le jeu que tu lances, le fait passer devant le reste de Windows, trouve d'où vient ton lag et remet tout comme avant à la fin. Elle donne aussi une note sur 100 à ton PC et propose un nettoyage, la liste des processus, le démarrage de Windows et des réglages de confidentialité. À l'ouverture, un cerveau en 3D dessiné en chiffres : clique dessus pour entrer.
- **Le site** (`index.html`) : la page de présentation, avec le même cerveau en chiffres (WebGL2).

## Recompiler l'app

Double-clique sur `Recompiler.bat`. Il montre les fichiers changés depuis le dernier `BrainUp.exe`, puis le recompile avec le compilateur C# fourni avec Windows (.NET Framework 4.8) : rien à installer.

Ou en ligne de commande :

```
powershell -ExecutionPolicy Bypass -File app\build.ps1
```

`CHANGEMENTS.txt` liste ce qui a changé, le plus récent en haut.

## Fichiers

- `app\` : le code de l'app (C# et WPF) : `App.cs` (la fenêtre), `Engine.cs` (le boost, le réseau, l'historique), `Extra.cs` (la note, le nettoyage, les processus), `Brain.cs` (le cerveau de l'écran d'ouverture), `MainWindow.xaml` (l'interface).
- `index.html`, `brain-data.js` : le site et les données du cerveau.
- `tools\pack_brain.py` : convertit le modèle 3D en `brain-data.js`.

## Licence

Code libre sous licence **MIT**. Copyright © 2026 fr3nchh. Tu peux utiliser, copier, modifier et redistribuer le code, le site et le design, à condition de conserver la mention de copyright et le texte de la licence. Voir [LICENSE](LICENSE). Le modèle 3D du cerveau garde sa propre licence (voir Crédits).

## Crédits

Modèle 3D du cerveau : [« Detailed Human Brain Model (3D) »](https://3d.nih.gov/entries/21161), Johnson J, NIH 3D (3DPX-021161), licence [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), converti et redessiné en chiffres.
