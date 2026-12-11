param([switch]$Test)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '.NET Framework C# compiler not found.' }
$outputDir = Join-Path $repoRoot 'artifacts\bin'
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
$source = Join-Path $repoRoot 'src\Program.cs'
$references = @('/r:System.Runtime.Serialization.dll', '/r:System.Windows.Forms.dll')
$exe = Join-Path $outputDir 'antigravity-local-patch.exe'
& $compiler /nologo /optimize+ /platform:x64 /target:exe "/out:$exe" @references $source
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
Copy-Item -LiteralPath (Join-Path $repoRoot 'profiles.json') -Destination $outputDir
foreach ($name in @('README.md', 'LICENSE', 'Create-shortcut.cmd')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $name) -Destination $outputDir
}
if ($Test) {
    $testExe = Join-Path $outputDir 'tests.exe'
    & $compiler /nologo /optimize+ /platform:x64 /target:exe /main:AntigravityLocalPatch.Tests "/out:$testExe" @references $source (Join-Path $repoRoot 'tests\Tests.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
Write-Output "Built: $exe"
