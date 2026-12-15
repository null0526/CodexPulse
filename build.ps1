#requires -Version 7.0
param([switch]$Test, [switch]$Capture)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Codex Pulse needs Windows with .NET Framework WPF.' }
$src = Join-Path $PSScriptRoot 'src'
$tests = Join-Path $PSScriptRoot 'tests'
$build = Join-Path $PSScriptRoot 'build'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw "Missing .NET Framework compiler: $compiler" }
$python = (Get-Command python.exe -CommandType Application | Select-Object -First 1).Source
if (-not $python) { throw 'Install Python for Windows and add it to PATH.' }
& $python -E -s -B -c "import sys, pathlib, sqlite3; sys.exit(0 if sys.version_info >= (3,10) and pathlib.Path(sys.executable).with_name('pythonw.exe').is_file() else 1)"
if ($LASTEXITCODE -ne 0) { throw 'Install Python 3.13 for Windows with pythonw.exe and SQLite.' }

New-Item -ItemType Directory -Path $build -Force | Out-Null
$ui = Join-Path $src 'PulseUI.cs'
$exe = Join-Path $build 'PulseUI.exe'
$refs = @('/nologo', '/codepage:65001', '/optimize+', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
    "/r:$framework/WPF/PresentationFramework.dll", "/r:$framework/WPF/PresentationCore.dll",
    "/r:$framework/WPF/WindowsBase.dll", "/r:$framework/System.Xaml.dll", "/r:$framework/System.Web.Extensions.dll")
& $compiler @refs /target:winexe "/out:$exe" $ui
if ($LASTEXITCODE -ne 0) { throw 'UI build failed. Close Pulse before rebuilding.' }
foreach ($file in 'pulse.py','tracepulse.py','lifecycle.py','CodexPulse.pyw','说明.txt') {
    Copy-Item -LiteralPath (Join-Path $src $file) -Destination $build -Force
}
if ($Test -or $Capture) {
    $nav = Join-Path $build 'NavTest.exe'
    & $compiler @refs /target:exe /main:NavTest "/out:$nav" $ui (Join-Path $tests 'navtest.cs')
    if ($LASTEXITCODE -ne 0) { throw 'UI tests build failed' }
    if ($Capture) { & $nav --capture } else { & $nav }
    if ($LASTEXITCODE -ne 0) { throw 'UI tests failed' }
    foreach ($name in 'test_pulse.py','test_transfer.py','test_startup.py','test_alerts.py','test_lifecycle.py','check_focus.py') {
        & $python -E -s -B -X utf8 (Join-Path $tests $name)
        if ($LASTEXITCODE -ne 0) { throw "$name failed" }
    }
    Write-Output 'Pulse checks passed'
}
Write-Output "Ready: $build/CodexPulse.pyw"
