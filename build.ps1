# Builds HallowRemote.exe with the C# compiler that ships with Windows (.NET Framework 4.8) - nothing to install.
#   .\build.ps1 -Tests   also tests\RemoteTests.exe (v1.39: made-up Guard / Assist data on the test pipes, and the built exe in test mode on 127.0.0.1)
param([switch]$Tests)
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
$src = Join-Path $PSScriptRoot 'src'
$out = Join-Path $PSScriptRoot 'HallowRemote.exe'
$refs = "$wpf\PresentationFramework.dll", "$wpf\PresentationCore.dll", "$wpf\WindowsBase.dll", "$wpf\UIAutomationProvider.dll", "$wpf\UIAutomationTypes.dll", "$fw\System.Xaml.dll",
    "$fw\System.Windows.Forms.dll", "$fw\System.Drawing.dll", "$fw\System.Runtime.Serialization.dll", "$fw\System.Core.dll", "$fw\System.IO.Compression.dll", "$fw\System.IO.Compression.FileSystem.dll", "$fw\System.Web.Extensions.dll", "$fw\System.Xml.dll", "$fw\System.Xml.Linq.dll", "$fw\System.Security.dll", "$fw\System.Runtime.dll", "$fw\System.Runtime.WindowsRuntime.dll", "$env:WINDIR\System32\WinMetadata\Windows.Media.winmd", "$env:WINDIR\System32\WinMetadata\Windows.Foundation.winmd"
$args = @('/nologo', '/target:winexe', '/optimize+', "/out:$out", "/win32icon:$src\hallow.ico", "/resource:$src\Theme.xaml,HallowRemote.Theme.xaml", "/resource:$src\web\index.html,HallowRemote.index.html", "/resource:$src\web\icon.png,HallowRemote.icon.png", "/resource:$src\web\sw.js,HallowRemote.sw.js", "/resource:$src\web\share.html,HallowRemote.share.html", "/resource:$src\web\argon2id.js,HallowRemote.argon2id.js") +
    (Get-ChildItem "$src\web\auth" -File | Where-Object Name -ne 'VERSION.txt' | ForEach-Object { "/resource:$($_.FullName),HallowRemote.auth.$($_.Name)" }) +   # v1.19: Hallow Authenticator (a copy of its release, see web\auth\VERSION.txt)
    ($refs | ForEach-Object { "/reference:$_" }) + (Get-ChildItem $src -Filter *.cs | ForEach-Object FullName)
# 1.30.1: questions and messages use Hallow's own dialog (src\Ask.cs) - the build stops if Windows' MessageBox.Show comes back into src
$mb = Get-ChildItem $src -Filter *.cs | Select-String -SimpleMatch ('MessageBox' + '.Show')
if ($mb) { throw ("MessageBox.Show is back in src - use Ask.Confirm / Ask.Tell instead:`n" + (($mb | ForEach-Object { '  ' + $_.Filename + ':' + $_.LineNumber }) -join "`n")) }
& "$fw\csc.exe" @args
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
"Built $out ($([math]::Round((Get-Item $out).Length / 1KB)) KB)"
if ($Tests) {
    $t = Join-Path $PSScriptRoot 'tests\RemoteTests.exe'
    $targs = @($args | ForEach-Object { if ($_ -eq '/target:winexe') { '/target:exe' } elseif ($_ -eq "/out:$out") { "/out:$t" } else { $_ } }) + @('/main:HallowRemote.Tests.Run') + @(Get-ChildItem (Join-Path $PSScriptRoot 'tests') -Filter *.cs | ForEach-Object FullName)
    & "$fw\csc.exe" @targs
    if ($LASTEXITCODE -ne 0) { throw "Test build failed" }
    "Built $t"
}
