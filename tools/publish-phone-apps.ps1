# Hallow Remote 1.26 - builds the signed app catalog that Hallow Hub for Android installs and updates from (HUB-CONTRACT.md, section 2).
# For each Hallow phone app it takes the newest signed APK in C:\Users\<you>\<Repo>\package\*.apk, reads its package, versionCode,
# versionName, minSdk, permissions, label and icon (aapt2) and its signing certificate (apksigner verify - an APK that doesn't verify is
# skipped), copies it into package\android\hub\<package>.apk, and writes catalog.json + catalog.sig there:
#   catalog.json  {"contract":1,"generated":<ms>,"apps":[{"package","name","versionCode","versionName","size","sha256","signerSha256","notes",
#                  "minSdk","icon"(data URL, optional),"permissions"(optional)}]}
#   catalog.sig   base64 DER ECDSA P-256 / SHA-256 over catalog.json's exact bytes, with Hallow Hub's catalog key (PKCS#8 PEM, kept outside
#                 every repo: %USERPROFILE%\Android\keys\hallow-hub-catalog-private.pem). Hallow Hub checks it with the public key in its assets.
# Remote serves the folder as it is (api/phone/catalog, api/phone/apk/<package>, /<code>/hub). An app whose signer differs from the one
# in the catalog already there is refused (a changed release key would make every phone refuse the update) unless -AllowSignerChange.
#   powershell -File tools\publish-phone-apps.ps1 [-Out <folder>] [-Root <folder with the repos>] [-Key <catalog key .pem>] [-Sdk <Android SDK>]
param(
    [string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'package\android\hub'),
    [string]$Root = $env:USERPROFILE,
    [string]$Key = (Join-Path $env:USERPROFILE 'Android\keys\hallow-hub-catalog-private.pem'),
    [string]$Sdk = (Join-Path $env:USERPROFILE 'Android\sdk'),
    [switch]$AllowSignerChange
)
$ErrorActionPreference = 'Stop'
$apps = @(
    @{ pkg = 'com.hallow.hub'; repo = 'HallowHubAndroid'; name = 'Hallow Hub' },
    @{ pkg = 'com.hallow.keys'; repo = 'HallowKeysAndroid'; name = 'Hallow Keys' },
    @{ pkg = 'com.hallow.remote'; repo = 'HallowRemoteAndroid'; name = 'Hallow Remote' },
    @{ pkg = 'com.hallow.photos'; repo = 'HallowPhotosAndroid'; name = 'Hallow Photos' },
    @{ pkg = 'com.hallow.places'; repo = 'HallowPlacesAndroid'; name = 'Hallow Places' },
    @{ pkg = 'com.hallow.financials'; repo = 'HallowFinancialsAndroid'; name = 'Hallow Financials' },
    @{ pkg = 'com.hallow.assist'; repo = 'HallowAssistAndroid'; name = 'Hallow Assist' },
    @{ pkg = 'com.hallow.nas'; repo = 'HallowNASAndroid'; name = 'Hallow NAS' },
    @{ pkg = 'com.hallow.calculator'; repo = 'HallowCalculatorAndroid'; name = 'Hallow Calculator' },
    @{ pkg = 'com.hallow.email'; repo = 'HallowEmailAndroid'; name = 'Hallow Email' },
    @{ pkg = 'com.hallow.phone'; repo = 'HallowPhoneAndroid'; name = 'Hallow Phone' },
    @{ pkg = 'com.hallow.messages'; repo = 'HallowMessagesAndroid'; name = 'Hallow Messages' },
    @{ pkg = 'com.hallow.guard'; repo = 'HallowGuardAndroid'; name = 'Hallow Guard' }
)
# never into an installed Hallow Remote: that copy is updated by its installer, not by hand
$full = [IO.Path]::GetFullPath($Out)
foreach ($no in @((Join-Path $env:LOCALAPPDATA 'Programs'), (Join-Path $env:ProgramFiles ''))) { if ($no -and $full.StartsWith([IO.Path]::GetFullPath($no), [StringComparison]::OrdinalIgnoreCase)) { throw "Not publishing into an installed program ($full) - use the repo's package\android\hub" } }
if (-not (Test-Path -LiteralPath $Key)) { throw "No catalog key at $Key" }
$bt = Get-ChildItem (Join-Path $Sdk 'build-tools') -Directory | Sort-Object { [version]($_.Name -replace '[^0-9.]', '') } -Descending | Select-Object -First 1
if (-not $bt) { throw "No Android build-tools under $Sdk" }
$aapt2 = Join-Path $bt.FullName 'aapt2.exe'; $apksigner = Join-Path $bt.FullName 'apksigner.bat'
if (-not $env:JAVA_HOME -and (Test-Path (Join-Path $env:USERPROFILE 'Android\jdk\bin\java.exe'))) { $env:JAVA_HOME = Join-Path $env:USERPROFILE 'Android\jdk' }
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Badging([string]$apk) {
    $ErrorActionPreference = 'Continue'   # the tools write warnings to stderr
    $lines = & $aapt2 dump badging $apk 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $lines) { return $null }
    $b = @{ perms = New-Object System.Collections.Generic.List[string]; icons = @{} }
    foreach ($l in $lines) {
        if ($l -match "^package: name='([^']+)' versionCode='(\d+)' versionName='([^']*)'") { $b.pkg = $Matches[1]; $b.code = [int]$Matches[2]; $b.ver = $Matches[3] }
        elseif ($l -match "^(min)?[sS]dkVersion:'(\d+)'") { $b.minSdk = [int]$Matches[2] }
        elseif ($l -match "^uses-permission: name='([^']+)'") { if (-not $b.perms.Contains($Matches[1])) { $b.perms.Add($Matches[1]) } }
        elseif ($l -match "^application-label:'([^']*)'") { $b.label = $Matches[1] }
        elseif ($l -match "^application-icon-(\d+):'([^']+)'") { $b.icons[[int]$Matches[1]] = $Matches[2] }
    }
    if (-not $b.pkg) { return $null }; return $b
}
function Signer([string]$apk) {
    $ErrorActionPreference = 'Continue'
    $o = & $apksigner verify --print-certs -v $apk 2>&1
    if ($LASTEXITCODE -ne 0) { return $null }
    $d = @($o | Where-Object { $_ -match '^Signer #\d+ certificate SHA-256 digest: ([0-9a-f]{64})' } | ForEach-Object { ([regex]::Match($_, '([0-9a-f]{64})')).Groups[1].Value })
    if ($d.Count -ne 1) { return $null }   # exactly one signer
    return $d[0].ToUpperInvariant()
}
# the launcher icon as a PNG data URL, or $null. An adaptive icon (an XML file) has the legacy PNG of the same resource beside it:
# found through aapt2's resource table (the names are shortened in release builds), xxhdpi (144 px) first, at most 64 KB
function Icon([string]$apk, $icons) {
    $ErrorActionPreference = 'Continue'
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($d in @(480, 640, 320, 240, 160, 65534, 65535)) { if ($icons[$d] -like '*.png') { $paths.Add($icons[$d]) } }
    $xml = @($icons.Values | Where-Object { $_ -like '*.xml' }) | Select-Object -First 1
    if ($xml) {
        $cur = @{}; $found = $null
        foreach ($l in (& $aapt2 dump resources $apk 2>$null)) {
            if ($l -match '^\s+resource 0x[0-9a-f]+ ') { if ($cur.Values -contains $xml) { $found = $cur; break }; $cur = @{} }
            elseif ($l -match '^\s+\(([a-z0-9-]*)\) \(file\) (\S+) type=') { $cur[$Matches[1]] = $Matches[2] }
        }
        if (-not $found -and $cur.Values -contains $xml) { $found = $cur }
        if ($found) { foreach ($q in @('xxhdpi', 'xxxhdpi', 'xhdpi', 'hdpi')) { if ($found[$q] -like '*.png') { $paths.Add($found[$q]) } } }
    }
    $z = [IO.Compression.ZipFile]::OpenRead($apk)
    try {
        foreach ($p in $paths) {
            $e = $z.GetEntry($p); if (-not $e -or $e.Length -gt 65536) { continue }
            $ms = New-Object IO.MemoryStream; $s = $e.Open(); $s.CopyTo($ms); $s.Dispose(); $b = $ms.ToArray()
            if ($b.Length -gt 8 -and $b[0] -eq 0x89 -and $b[1] -eq 0x50) { return 'data:image/png;base64,' + [Convert]::ToBase64String($b) }
        }
    }
    finally { $z.Dispose() }
    return $null
}
# What's new for that version: package\README.txt's "NEW IN <ver>" lines, else README.md's first "What's new in <ver>" point
function Notes([string]$dir, [string]$ver) {
    $t = Join-Path $dir 'package\README.txt'; $parts = @()
    if (Test-Path $t) {
        $on = $false
        foreach ($l in (Get-Content $t -Encoding UTF8)) {
            if ($l -match ('^NEW IN ' + [regex]::Escape($ver) + '\b')) { $on = $true; continue }
            if ($on) { if ($l.Trim() -eq '' -or $l -match '^[A-Z ]{4,}$') { break }; $parts += $l.Trim() }
        }
    }
    if (-not $parts.Count) {
        $m = Join-Path $dir 'README.md'
        if (Test-Path $m) {
            $on = $false
            foreach ($l in (Get-Content $m -Encoding UTF8)) {
                if ($l -match ("^## What's new in " + [regex]::Escape($ver) + '\b')) { $on = $true; continue }
                if ($on) { if ($l -match '^#' -or ($parts.Count -and ($l.Trim() -eq '' -or $l -match '^- '))) { break }; if ($l.Trim()) { $parts += $l.Trim() } }
            }
        }
    }
    $n = ($parts | ForEach-Object { $_ -replace '^- ', '' }) -join ' '
    $n = ($n -replace '\*\*', '' -replace '`', '' -replace '\s+', ' ').Trim()
    if ($n.Length -gt 500) {   # at most 500 characters (what Hub shows), ending at a sentence where one ends late enough
        $cut = $n.Substring(0, 500); $end = [Math]::Max($cut.LastIndexOf('. '), $cut.LastIndexOf('; '))
        $n = if ($end -gt 200) { $cut.Substring(0, $end + 1) } else { $n.Substring(0, 497).TrimEnd() + '...' }
    }
    return $n
}
function Sha([string]$f) { $s = [IO.File]::OpenRead($f); try { -join ([Security.Cryptography.SHA256]::Create().ComputeHash($s) | ForEach-Object { $_.ToString('x2') }) } finally { $s.Dispose() } }

# the signers in the catalog already there (a changed release key is refused)
$old = @{}
$oj = Join-Path $Out 'catalog.json'
if (Test-Path $oj) { try { foreach ($a in ((Get-Content $oj -Raw -Encoding UTF8) | ConvertFrom-Json).apps) { $old[$a.package] = $a.signerSha256 } } catch { } }

New-Item -ItemType Directory -Force $Out | Out-Null
$list = @(); $report = @()
foreach ($app in $apps) {
    $dir = Join-Path $Root $app.repo
    $cands = @(Get-ChildItem (Join-Path $dir 'package') -Filter *.apk -File -ErrorAction SilentlyContinue)
    if (-not $cands.Count) { $report += "  skipped $($app.name): no APK in $($app.repo)\package"; continue }
    $best = $null
    foreach ($c in $cands) {
        $b = Badging $c.FullName
        if (-not $b -or $b.pkg -ne $app.pkg) { $report += "  ignored $($c.Name): not $($app.pkg)"; continue }
        if (-not $best -or $b.code -gt $best.b.code -or ($b.code -eq $best.b.code -and $c.LastWriteTimeUtc -gt $best.f.LastWriteTimeUtc)) { $best = @{ f = $c; b = $b } }
    }
    if (-not $best) { $report += "  skipped $($app.name): no APK of $($app.pkg)"; continue }
    $f = $best.f.FullName; $b = $best.b
    $signer = Signer $f
    if (-not $signer) { $report += "  skipped $($app.name): $($best.f.Name) doesn't verify (apksigner) or has more than one signer"; continue }
    if ($old[$app.pkg] -and $old[$app.pkg] -ne $signer -and -not $AllowSignerChange) { throw "$($app.name): $($best.f.Name) is signed with a different key ($signer) than the published one ($($old[$app.pkg])). Phones would refuse it. Use -AllowSignerChange only if that is really meant." }
    $dest = Join-Path $Out ($app.pkg + '.apk')
    Copy-Item -LiteralPath $f ($dest + '.tmp') -Force; Move-Item -Force ($dest + '.tmp') $dest
    $size = (Get-Item $dest).Length; $sha = Sha $dest
    $e = [ordered]@{ package = $app.pkg; name = $app.name; versionCode = $b.code; versionName = $b.ver; size = $size; sha256 = $sha; signerSha256 = $signer
        notes = (Notes $dir $b.ver); minSdk = $(if ($b.minSdk) { $b.minSdk } else { 28 }) }
    $ic = Icon $f $b.icons; if ($ic) { $e.icon = $ic }
    $e.permissions = [string[]]@($b.perms)
    $list += $e
    $report += "  $($app.name) $($b.ver) ($($b.code)) - $([math]::Round($size / 1MB, 1)) MB, signer $($signer.Substring(0, 8))..., from $($app.repo)\package\$($best.f.Name)"
}
if (-not $list.Count) { throw 'No apps to publish' }

$cat = [ordered]@{ contract = 1; generated = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds(); apps = $list }
$json = $cat | ConvertTo-Json -Depth 6 -Compress
$bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($json)

# sign the exact bytes with the catalog key (PKCS#8 PEM) through Windows' own crypto (CNG) - nothing to install
$b64 = ((Get-Content -LiteralPath $Key -Raw) -replace '-----[^-]+-----', '' -replace '\s', '')
$cng = [Security.Cryptography.CngKey]::Import([Convert]::FromBase64String($b64), [Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
$ec = New-Object Security.Cryptography.ECDsaCng($cng); $ec.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
if ($ec.KeySize -ne 256) { throw 'The catalog key must be EC P-256' }
$raw = $ec.SignData($bytes)   # r || s -> DER, as Java's SHA256withECDSA expects
function DerInt([byte[]]$v) { $i = 0; while ($i -lt $v.Length - 1 -and $v[$i] -eq 0) { $i++ }; $v = $v[$i..($v.Length - 1)]; if ($v[0] -band 0x80) { $v = @([byte]0) + $v }; return @([byte]2, [byte]$v.Length) + $v }
$seq = (DerInt ($raw[0..31])) + (DerInt ($raw[32..63]))
$sig = [Convert]::ToBase64String([byte[]](@([byte]0x30, [byte]$seq.Length) + $seq))
$ec.Dispose(); $cng.Dispose()

[IO.File]::WriteAllBytes((Join-Path $Out 'catalog.json.tmp'), $bytes); [IO.File]::WriteAllText((Join-Path $Out 'catalog.sig.tmp'), $sig, (New-Object Text.UTF8Encoding($false)))
Move-Item -Force (Join-Path $Out 'catalog.json.tmp') (Join-Path $Out 'catalog.json'); Move-Item -Force (Join-Path $Out 'catalog.sig.tmp') (Join-Path $Out 'catalog.sig')
# APKs this script put there earlier for apps no longer on the list
$keep = $list | ForEach-Object { $_.package + '.apk' }
Get-ChildItem $Out -File | Where-Object { $_.Name -match '^com\.hallow\.[a-z0-9_]+\.apk$' -and $keep -notcontains $_.Name } | Remove-Item -Force
"Published $($list.Count) apps to ${Out}:"
$report
"catalog.json $($bytes.Length) bytes, signed (catalog.sig)"
