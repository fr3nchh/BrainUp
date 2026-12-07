# Obfusque le JavaScript du site : le script lisible de index.src.html est
# obfusqué et écrit dans index.html (le fichier publié).
# Lancer depuis le dossier BrainUp :  powershell -ExecutionPolicy Bypass -File obfusquer.ps1
#
# L'exe (BrainUp.exe) n'est PAS obfusqué : le seul outil installable ici (Obfuscar
# via .NET 10) réécrit le programme pour .NET 10 et casse l'app .NET Framework 4.8.
# L'exe reste protégé par la licence et par sa forme compilée.
$root = $PSScriptRoot
$out = Join-Path $root '.obf-out'; New-Item -ItemType Directory -Force $out | Out-Null

function Section($t) { Write-Host "`n==== $t ====" -ForegroundColor Cyan }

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
