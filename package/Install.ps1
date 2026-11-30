# Hallow Remote installer: copies the app to your user folder (no admin needed) and adds Start menu + Desktop shortcuts.
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Hallow Remote'
New-Item -ItemType Directory -Force $dest | Out-Null
Get-Process HallowRemote -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Copy-Item (Join-Path $PSScriptRoot 'HallowRemote.exe') $dest -Force
Copy-Item (Join-Path $PSScriptRoot 'README.txt') $dest -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $PSScriptRoot 'Uninstall.ps1') $dest -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $PSScriptRoot 'FontAwesome-LICENSE.txt') $dest -Force -ErrorAction SilentlyContinue
# 1.23: Hallow Remote for Android - its signed update (latest.json + the APK), served to the app and to the phone's first download
if (Test-Path (Join-Path $PSScriptRoot 'android\latest.json')) { New-Item -ItemType Directory -Force (Join-Path $dest 'android') | Out-Null; Get-ChildItem (Join-Path $dest 'android') -Filter 'HallowRemote-*.apk' -ErrorAction SilentlyContinue | Remove-Item -Force; Get-ChildItem (Join-Path $PSScriptRoot 'android') -File | Copy-Item -Destination (Join-Path $dest 'android') -Force }   # 1.24: files only (photos\ below has its own line)
# 1.24: Hallow Photos for Android - its signed update in android\photos (latest.json + the APK), passed on the same way
if (Test-Path (Join-Path $PSScriptRoot 'android\photos\latest.json')) { New-Item -ItemType Directory -Force (Join-Path $dest 'android\photos') | Out-Null; Get-ChildItem (Join-Path $dest 'android\photos') -Filter 'HallowPhotos-*.apk' -ErrorAction SilentlyContinue | Remove-Item -Force; Copy-Item (Join-Path $PSScriptRoot 'android\photos\*') (Join-Path $dest 'android\photos') -Force }
# 1.26: the signed app list for Hallow Hub for Android (catalog.json + catalog.sig + <package>.apk), made by tools\publish-phone-apps.ps1
if (Test-Path (Join-Path $PSScriptRoot 'android\hub\catalog.json')) { New-Item -ItemType Directory -Force (Join-Path $dest 'android\hub') | Out-Null; Get-ChildItem (Join-Path $dest 'android\hub') -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^(com\.hallow\.[a-z0-9_]+\.apk|catalog\.(json|sig))$' } | Remove-Item -Force; Copy-Item (Join-Path $PSScriptRoot 'android\hub\*') (Join-Path $dest 'android\hub') -Force }
$exe = Join-Path $dest 'HallowRemote.exe'
# Windows Settings > Apps entry (per user, no admin)
$u = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\HallowRemote'
New-Item $u -Force | Out-Null
$ver = (Get-Item $exe).VersionInfo.FileVersion -replace '\.0\.0$', ''
$vals = @{ DisplayName = 'Hallow Remote'; DisplayVersion = $ver; Publisher = 'Hallow'; DisplayIcon = $exe; InstallLocation = $dest
    UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$(Join-Path $dest 'Uninstall.ps1')`""
    URLInfoAbout = 'https://github.com/Dom428/hallow-remote' }
foreach ($k in $vals.Keys) { Set-ItemProperty $u -Name $k -Value $vals[$k] }
Set-ItemProperty $u -Name NoModify -Value 1 -Type DWord; Set-ItemProperty $u -Name NoRepair -Value 1 -Type DWord
Set-ItemProperty $u -Name EstimatedSize -Value ([int]((Get-Item $exe).Length / 1KB)) -Type DWord
$w = New-Object -ComObject WScript.Shell
foreach ($dir in [Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop')) {
    $s = $w.CreateShortcut((Join-Path $dir 'Hallow Remote.lnk'))
    $s.TargetPath = $exe; $s.WorkingDirectory = $dest; $s.Description = 'Your phone as a remote for the Hallow apps'; $s.Save()
}
Start-Process $exe
Write-Host "Hallow Remote is installed and open. It's in your Start menu and on your Desktop."
