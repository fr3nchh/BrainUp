# Obfuscates BrainUp.exe (with ConfuserEx) and the site's JavaScript.
# - The exe: obfuscated then TESTED (--selftest); replaces BrainUp.exe only if it still starts.
#   No renaming: the app loads its XAML and its controls by name (reflection), renaming would break everything.
# - The site: the readable script from index.src.html is obfuscated and written to index.html (the published file).
# Recompile first (Recompiler.bat), then run:  powershell -ExecutionPolicy Bypass -File obfusquer.ps1
$root = $PSScriptRoot
$out = Join-Path $root '.obf-out'; New-Item -ItemType Directory -Force $out | Out-Null

function Section($t) { Write-Host "`n==== $t ====" -ForegroundColor Cyan }

# ---------- The application (.exe) ----------
Section "Application: ConfuserEx"
$cx = Join-Path $root '.obf-tools\confuser'
$cli = Join-Path $cx 'Confuser.CLI.exe'
if (-not (Test-Path $cli)) {
    New-Item -ItemType Directory -Force $cx | Out-Null
    $zip = Join-Path $cx 'ConfuserEx.zip'
    Write-Host "Downloading ConfuserEx..."
    Invoke-WebRequest -UseBasicParsing 'https://github.com/mkaring/ConfuserEx/releases/download/v1.6.0/ConfuserEx-CLI.zip' -OutFile $zip
    Expand-Archive -Force $zip $cx
}
$exe = Join-Path $root 'BrainUp.exe'
$cxOut = Join-Path $out 'confuser'
if (-not (Test-Path $exe)) {
    Write-Host "BrainUp.exe missing: recompile first (Recompiler.bat). Moving on to the site." -ForegroundColor Red
}
elseif (-not (Test-Path $cli)) {
    Write-Host "ConfuserEx did not install: moving on to the site." -ForegroundColor Red
}
else {
    $crproj = Join-Path $out 'brainup.crproj'
    # Safe protections only (no renaming, no resources/anti-tamper that break WPF).
    @"
<project outputDir="$cxOut" baseDir="$root" xmlns="http://confuser.codeplex.com">
  <rule pattern="true" preset="none" inherit="false">
    <protection id="anti ildasm" />
    <protection id="constants" />
    <protection id="ctrl flow" />
    <protection id="ref proxy" />
    <protection id="anti debug" />
  </rule>
  <module path="BrainUp.exe" />
</project>
"@ | Set-Content -Path $crproj -Encoding UTF8
    # ConfuserEx resolves dependencies from baseDir: the embedded DLLs (app\lib) are copied there
    # for the duration of obfuscation, then removed (the published exe stays a single file, DLLs included).
    $libDlls = Get-ChildItem (Join-Path $root 'app\lib') -Filter *.dll
    $copied = @()
    foreach ($d in $libDlls) { $dest = Join-Path $root $d.Name; if (-not (Test-Path $dest)) { Copy-Item $d.FullName $dest -Force; $copied += $dest } }
    try { & $cli -n $crproj }
    finally { foreach ($c in $copied) { Remove-Item $c -Force -ErrorAction SilentlyContinue } }
    $obf = Join-Path $cxOut 'BrainUp.exe'
    if (-not (Test-Path $obf)) {
        Write-Host "Obfuscation of the exe failed (see above)." -ForegroundColor Red
    }
    else {
        # Only replace BrainUp.exe if the obfuscated exe still starts.
        & $obf --selftest
        if ($LASTEXITCODE -eq 0) {
            Copy-Item $obf $exe -Force
            Write-Host ("OK  -> BrainUp.exe obfuscated ({0:N0} bytes), --selftest passed." -f (Get-Item $exe).Length) -ForegroundColor Green
        } else {
            Write-Host "The obfuscated exe does not start (--selftest failed): BrainUp.exe left as is." -ForegroundColor Red
        }
    }
}

# ---------- The site (JavaScript) ----------
Section "Site: obfuscating the script from index.src.html -> index.html"
$src = Join-Path $root 'index.src.html'
if (-not (Test-Path $src)) { $src = Join-Path $root 'index.html' }   # first time: no separate source yet
$html = [IO.File]::ReadAllText($src)
$a = $html.IndexOf('<script>'); $b = $html.IndexOf('</script>', $a)
$open = $a + '<script>'.Length
$js = $html.Substring($open, $b - $open)
[IO.File]::WriteAllText("$out\site.js", $js, (New-Object Text.UTF8Encoding $false))

# Light obfuscation: no control-flow-flattening or dead-code, which would slow down the 60 fps animation.
npx --yes javascript-obfuscator "$out\site.js" --output "$out\site.min.js" `
    --compact true --rename-globals false `
    --identifier-names-generator hexadecimal `
    --string-array true --string-array-threshold 1 --string-array-encoding base64 `
    --transform-object-keys false --numbers-to-expressions true `
    --simplify true --self-defending false
if (Test-Path "$out\site.min.js") {
    $min = [IO.File]::ReadAllText("$out\site.min.js").TrimEnd()
    $pub = $html.Substring(0, $open) + "`n" + $min + "`n" + $html.Substring($b)
    [IO.File]::WriteAllText((Join-Path $root 'index.html'), $pub, (New-Object Text.UTF8Encoding $false))
    Write-Host ("OK  -> index.html published (obfuscated, {0:N0} bytes)" -f (Get-Item (Join-Path $root 'index.html')).Length) -ForegroundColor Green
} else {
    Write-Host "Obfuscation of the site failed (see the message above)." -ForegroundColor Red
}

Section "Done"
Write-Host "Tell Claude it's done: it pushes the obfuscated site to GitHub." -ForegroundColor Yellow
