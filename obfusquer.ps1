# Obfusque BrainUp.exe (avec ConfuserEx) et le JavaScript du site.
# - L'exe : obfusqué puis TESTÉ (--selftest) ; remplace BrainUp.exe seulement s'il démarre encore.
#   Pas de renommage : l'app charge son XAML et ses contrôles par leur nom (réflexion), le renommage casserait tout.
# - Le site : le script lisible de index.src.html est obfusqué et écrit dans index.html (le fichier publié).
# Recompile d'abord (Recompiler.bat), puis lance :  powershell -ExecutionPolicy Bypass -File obfusquer.ps1
$root = $PSScriptRoot
$out = Join-Path $root '.obf-out'; New-Item -ItemType Directory -Force $out | Out-Null

function Section($t) { Write-Host "`n==== $t ====" -ForegroundColor Cyan }

# ---------- L'application (.exe) ----------
Section "Application : ConfuserEx"
$cx = Join-Path $root '.obf-tools\confuser'
$cli = Join-Path $cx 'Confuser.CLI.exe'
if (-not (Test-Path $cli)) {
    New-Item -ItemType Directory -Force $cx | Out-Null
    $zip = Join-Path $cx 'ConfuserEx.zip'
    Write-Host "Téléchargement de ConfuserEx..."
    Invoke-WebRequest -UseBasicParsing 'https://github.com/mkaring/ConfuserEx/releases/download/v1.6.0/ConfuserEx-CLI.zip' -OutFile $zip
    Expand-Archive -Force $zip $cx
}
$exe = Join-Path $root 'BrainUp.exe'
$cxOut = Join-Path $out 'confuser'
if (-not (Test-Path $exe)) {
    Write-Host "BrainUp.exe absent : recompile d'abord (Recompiler.bat). On passe au site." -ForegroundColor Red
}
elseif (-not (Test-Path $cli)) {
    Write-Host "ConfuserEx ne s'est pas installé : on passe au site." -ForegroundColor Red
}
else {
    $crproj = Join-Path $out 'brainup.crproj'
    # Protections sûres uniquement (pas de renommage, ni resources/anti-tamper qui cassent le WPF).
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
    # ConfuserEx résout les dépendances depuis baseDir : les DLL embarquées (app\lib) y sont copiées
    # le temps de l'obfuscation, puis retirées (l'exe publié reste un seul fichier, DLL incluses).
    $libDlls = Get-ChildItem (Join-Path $root 'app\lib') -Filter *.dll
    $copied = @()
    foreach ($d in $libDlls) { $dest = Join-Path $root $d.Name; if (-not (Test-Path $dest)) { Copy-Item $d.FullName $dest -Force; $copied += $dest } }
    try { & $cli -n $crproj }
    finally { foreach ($c in $copied) { Remove-Item $c -Force -ErrorAction SilentlyContinue } }
    $obf = Join-Path $cxOut 'BrainUp.exe'
    if (-not (Test-Path $obf)) {
        Write-Host "L'obfuscation de l'exe a échoué (voir ci-dessus)." -ForegroundColor Red
    }
    else {
        # On ne remplace BrainUp.exe que si l'exe obfusqué démarre encore.
        & $obf --selftest
        if ($LASTEXITCODE -eq 0) {
            Copy-Item $obf $exe -Force
            Write-Host ("OK  -> BrainUp.exe obfusqué ({0:N0} octets), --selftest réussi." -f (Get-Item $exe).Length) -ForegroundColor Green
        } else {
            Write-Host "L'exe obfusqué ne démarre pas (--selftest a échoué) : BrainUp.exe laissé tel quel." -ForegroundColor Red
        }
    }
}

# ---------- Le site (JavaScript) ----------
Section "Site : obfuscation du script de index.src.html -> index.html"
$src = Join-Path $root 'index.src.html'
if (-not (Test-Path $src)) { $src = Join-Path $root 'index.html' }   # 1re fois : pas encore de source séparée
$html = [IO.File]::ReadAllText($src)
$a = $html.IndexOf('<script>'); $b = $html.IndexOf('</script>', $a)
$open = $a + '<script>'.Length
$js = $html.Substring($open, $b - $open)
[IO.File]::WriteAllText("$out\site.js", $js, (New-Object Text.UTF8Encoding $false))

# Obfuscation légère : pas de control-flow-flattening ni de dead-code, qui ralentiraient l'animation 60 i/s.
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
    Write-Host ("OK  -> index.html publié (obfusqué, {0:N0} octets)" -f (Get-Item (Join-Path $root 'index.html')).Length) -ForegroundColor Green
} else {
    Write-Host "L'obfuscation du site a échoué (voir le message ci-dessus)." -ForegroundColor Red
}

Section "Terminé"
Write-Host "Dis à Claude que c'est fait : il envoie le site obfusqué sur GitHub." -ForegroundColor Yellow
