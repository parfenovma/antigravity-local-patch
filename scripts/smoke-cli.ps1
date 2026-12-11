param([switch]$DesktopShortcut)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$smokeRoot = Join-Path $repoRoot ('artifacts\cli smoke-' + [guid]::NewGuid().ToString('N'))
$toolDir = Join-Path $smokeRoot 'tool'
$installDir = Join-Path $smokeRoot 'Antigravity'
$targetDir = Join-Path $installDir 'resources\bin'
New-Item -ItemType Directory -Force -Path $toolDir, $targetDir | Out-Null
$exe = Join-Path $toolDir 'antigravity-local-patch.exe'
Copy-Item -LiteralPath (Join-Path $repoRoot 'artifacts\bin\antigravity-local-patch.exe') -Destination $exe
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:exe (('/out:') + (Join-Path $installDir 'Antigravity.exe')) (Join-Path $repoRoot 'tests\SmokeApp.cs')
if ($LASTEXITCODE -ne 0) { throw 'Smoke app compilation failed.' }
$target = Join-Path $targetDir 'language_server.exe'
[IO.File]::WriteAllBytes($target, [Text.Encoding]::ASCII.GetBytes('synthetic ineligible field; https_proxy remains'))
$originalHash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
$profile = & $exe measure $target 'synthetic-cli-test'
if ($LASTEXITCODE -ne 0) { throw 'CLI measure failed.' }
$profile | Set-Content -LiteralPath (Join-Path $toolDir 'profiles.json') -Encoding utf8
& $exe status --install-dir $installDir
if ($LASTEXITCODE -ne 0) { throw 'CLI clean status failed.' }
$marker = Join-Path $smokeRoot 'launched.txt'
$env:ANTIGRAVITY_PATCH_SMOKE_MARKER = $marker
try {
    & $exe launch --install-dir $installDir
    if ($LASTEXITCODE -ne 0) { throw 'CLI launch failed.' }
    for ($i = 0; $i -lt 30 -and !(Test-Path -LiteralPath $marker); $i++) { Start-Sleep -Milliseconds 100 }
    if (!(Test-Path -LiteralPath $marker)) { throw 'Application did not launch after patching.' }
} finally { Remove-Item Env:\ANTIGRAVITY_PATCH_SMOKE_MARKER }
& $exe apply --install-dir $installDir
if ($LASTEXITCODE -ne 0) { throw 'Repeated CLI apply failed.' }
& $exe restore --install-dir $installDir
if ($LASTEXITCODE -ne 0) { throw 'CLI restore failed.' }
if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $originalHash) { throw 'CLI restore was not byte-exact.' }
if ($DesktopShortcut) {
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    New-Item -ItemType Directory -Force -Path $desktop | Out-Null
    $linkPath = Join-Path $desktop 'Antigravity (local patch).lnk'
    & $exe shortcut --install-dir $installDir
    if ($LASTEXITCODE -ne 0) { throw 'CLI shortcut failed.' }
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($linkPath)
    if ($link.TargetPath -ne $exe -or $link.Arguments -ne ('launch --install-dir "' + $installDir + '"')) { throw 'Shortcut has incorrect target or arguments.' }
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) | Out-Null
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null
    Remove-Item -LiteralPath $linkPath
}
[IO.File]::AppendAllText($target, ' external modification')
$foreignHash = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
& $exe apply --install-dir $installDir
if ($LASTEXITCODE -ne 1) { throw 'Unknown binary was not refused.' }
if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $foreignHash) { throw 'Unknown binary was changed.' }
Write-Output 'CLI smoke checks passed.'
exit 0
