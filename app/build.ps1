# Copyright (c) 2026 fr3nchh - Tous droits réservés. Logiciel propriétaire, voir LICENSE.
# Compile BrainUp.exe avec le compilateur C# fourni avec Windows (.NET Framework 4.8) : rien à installer.
# Usage : powershell -ExecutionPolicy Bypass -File app\build.ps1
param([string]$Out)
$app = $PSScriptRoot; $root = Split-Path $app; if (-not $Out) { $Out = "$root\BrainUp.exe" }
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path "$app\BrainUp.ico")) { & "$app\make_icon.ps1" }
# Le cerveau de l'écran de démarrage : les données de brain-data.js (le site), décodées et compressées.
if (-not (Test-Path "$app\brain.bin.gz") -or (Get-Item "$app\brain.bin.gz").Length -eq 0) {
    $b64 = [regex]::Match([IO.File]::ReadAllText("$root\brain-data.js"), 'BRAIN_B64="([^"]+)"').Groups[1].Value
    $raw = [Convert]::FromBase64String($b64); $fs = [IO.File]::Create("$app\brain.bin.gz")
    $gz = [IO.Compression.GZipStream]::new($fs, [IO.Compression.CompressionMode]::Compress); $gz.Write($raw, 0, $raw.Length); $gz.Close(); $fs.Close()
}
$refs = 'WPF\PresentationFramework.dll', 'WPF\PresentationCore.dll', 'WPF\WindowsBase.dll', 'System.Xaml.dll',
        'System.ServiceProcess.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Management.dll' | ForEach-Object { "/r:$fw\$_" }
# Températures du CPU : LibreHardwareMonitorLib (+ HidSharp), embarquées dans l'exe et chargées à l'exécution (voir App.Main).
$refs += "/r:$app\lib\LibreHardwareMonitorLib.dll", "/r:$app\lib\HidSharp.dll"
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /optimize /out:"$Out" "/win32icon:$app\BrainUp.ico" `
    "/resource:$app\MainWindow.xaml,MainWindow.xaml" "/resource:$app\logo.png,logo.png" "/resource:$app\brain.bin.gz,brain.bin.gz" `
    "/resource:$app\lib\LibreHardwareMonitorLib.dll,LibreHardwareMonitorLib.dll" "/resource:$app\lib\HidSharp.dll,HidSharp.dll" `
    "/resource:$app\lib\System.Memory.dll,System.Memory.dll" "/resource:$app\lib\System.Buffers.dll,System.Buffers.dll" `
    "/resource:$app\lib\System.Runtime.CompilerServices.Unsafe.dll,System.Runtime.CompilerServices.Unsafe.dll" "/resource:$app\lib\System.Numerics.Vectors.dll,System.Numerics.Vectors.dll" `
    @refs "$app\Engine.cs" "$app\Extra.cs" "$app\Advisor.cs" "$app\Sensors.cs" "$app\Brain.cs" "$app\App.cs"
if ($LASTEXITCODE) { throw 'Compilation échouée' }
Get-Item $Out | Select-Object Name, Length
