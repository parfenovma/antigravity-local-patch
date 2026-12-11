param([string]$Version = '0.1.0', [string]$SourceCommit = '')
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$binDir = Join-Path $repoRoot 'artifacts\bin'
$releaseDir = Join-Path $repoRoot 'artifacts\release'
New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
if (!$SourceCommit) { $SourceCommit = (git -C $repoRoot rev-parse HEAD).Trim() }
$exe = Join-Path $binDir 'antigravity-local-patch.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$record = [ordered]@{
    version = $Version
    source_commit = $SourceCommit
    compiler_version = (Get-Item -LiteralPath $compiler).VersionInfo.FileVersion
    runner_image = $env:ImageVersion
    exe_sha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
    profiles_sha256 = (Get-FileHash -LiteralPath (Join-Path $binDir 'profiles.json') -Algorithm SHA256).Hash.ToLowerInvariant()
}
$record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $binDir 'build-record.json') -Encoding utf8
$files = @('antigravity-local-patch.exe', 'profiles.json', 'Create-shortcut.cmd', 'README.md', 'LICENSE', 'build-record.json') | ForEach-Object { Join-Path $binDir $_ }
$zip = Join-Path $releaseDir "antigravity-local-patch-$Version-windows-x64.zip"
Compress-Archive -LiteralPath $files -DestinationPath $zip -Force
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
@("$zipHash  $([IO.Path]::GetFileName($zip))", "$($record.exe_sha256)  antigravity-local-patch.exe") | Set-Content -LiteralPath (Join-Path $releaseDir 'SHA256SUMS.txt') -Encoding ascii
Copy-Item -LiteralPath (Join-Path $binDir 'build-record.json') -Destination $releaseDir
Write-Output $zip
