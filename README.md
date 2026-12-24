# BrainUp

**🔗 Live site: https://fr3nchh.github.io/BrainUp/**

A Windows app that tunes your PC for gaming, and its website.

- **The app** (`BrainUp.exe`): it spots the game you launch, moves it ahead of the rest of Windows, finds where your lag comes from, and puts everything back when you're done. Three boost levels, for a game or for the whole PC: click the brain. It also scores your PC out of 100 and offers a cleanup, the process list, Windows startup, and privacy settings.
- **The website** (`index.html`): the landing page, with the same brain in digits (WebGL2).

## Rebuild the app

Double-click `Recompiler.bat`. It shows the files changed since the last `BrainUp.exe`, then rebuilds it with the C# compiler that ships with Windows (.NET Framework 4.8): nothing to install.

Or from the command line:

```
powershell -ExecutionPolicy Bypass -File app\build.ps1
```

`CHANGEMENTS.txt` lists what changed, most recent at the top.

## Files

- `app\`: the app's code (C# and WPF): `App.cs` (the window), `Engine.cs` (boost, network, history), `Extra.cs` (the score, cleanup, processes), `Brain.cs` (the opening-screen brain), `MainWindow.xaml` (the interface).
- `index.html`, `brain-data.js`: the website and the brain data.
- `tools\pack_brain.py`: converts the 3D model into `brain-data.js`.

## License

Free code under the **MIT** license. Copyright © 2026 fr3nchh. You may use, copy, modify, and redistribute the code, the site, and the design, provided you keep the copyright notice and the license text. See [LICENSE](LICENSE). The 3D brain model keeps its own license (see Credits).

## Credits

3D brain model: ["Detailed Human Brain Model (3D)"](https://3d.nih.gov/entries/21161), Johnson J, NIH 3D (3DPX-021161), licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), converted and redrawn in digits.
