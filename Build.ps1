# Windows x64, .NET Framework 4.8. No downloads, no installation.
[CmdletBinding()]
param([switch] $Live)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'Install .NET Framework 4.8 (x64) first.'
}

$build = Join-Path $PSScriptRoot 'build'
$sources = @(Get-ChildItem -LiteralPath "$PSScriptRoot\src" -File -Filter '*.cs' |
    Sort-Object Name | ForEach-Object { $_.FullName })
if (!$sources.Count) { throw 'No source files found.' }

New-Item -ItemType Directory -Path $build -Force | Out-Null
$options = @(
    '/nologo', '/codepage:65001', '/platform:x64', '/optimize+', '/debug-', '/warnaserror+',
    '/reference:System.Core.dll', '/reference:System.Xml.dll'
)

function Build-RecorderTarget([string] $Name, [string] $EntryPoint) {
    $target = Join-Path $build "$Name.exe"
    [string[]] $extra = if ($EntryPoint) {
        @('/target:exe', "/main:$EntryPoint", "$PSScriptRoot\tests\$Name.cs")
    } else {
        @('/target:winexe')
    }
    & $compiler @options "/out:$target" @extra @sources
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed for $Name." }
}

Build-RecorderTarget 'GameDisplayRecorder'
Build-RecorderTarget 'Smoke' 'Smoke'
Build-RecorderTarget 'DiagnosticsTest' 'DiagnosticsTest'

& "$build\Smoke.exe"
if ($LASTEXITCODE -ne 0) { throw 'Smoke tests failed.' }
if ($Live) {
    & "$build\DiagnosticsTest.exe" --live
} else {
    & "$build\DiagnosticsTest.exe"
}
if ($LASTEXITCODE -ne 0) { throw 'Diagnostic tests failed.' }
Write-Output "Built and tested $build\GameDisplayRecorder.exe"
