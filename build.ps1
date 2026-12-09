# Builds Ignition.exe into the package's folder (next to bin\). Needs the .NET SDK (6 or later).
#   powershell -ExecutionPolicy Bypass -File launcher\build.ps1
#   -Arial builds a preview that always uses Arial (as on a PC without Helvetica Now) into out-arial\, not copied.
param([switch]$Arial)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$root = Split-Path -Parent $src

# The launcher's icon: icon.ico (made from mark.png); larp.exe's own if it is missing.
$ico = Join-Path $src 'icon.ico'
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $icon = [System.Drawing.Icon]::ExtractAssociatedIcon((Join-Path $root 'bin\larp.exe'))
    if ($icon) { $fs = [IO.File]::Create($ico); $icon.Save($fs); $fs.Close() }
}

if ($Arial) {
    $out = Join-Path $src 'out-arial'
    dotnet build (Join-Path $src 'Launcher.csproj') -c Release -o $out --nologo -v quiet "-p:DefineConstants=FORCE_ARIAL" "-p:IntermediateOutputPath=obj/arial/"
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    Write-Host "built $(Join-Path $out 'Ignition.exe') (Arial preview)"
    exit 0
}
$out = Join-Path $src 'out'
dotnet build (Join-Path $src 'Launcher.csproj') -c Release -o $out --nologo -v quiet
if ($LASTEXITCODE) { exit $LASTEXITCODE }

Copy-Item (Join-Path $out 'Ignition.exe') (Join-Path $root 'Ignition.exe') -Force
Copy-Item (Join-Path $out 'Ignition.exe.config') (Join-Path $root 'Ignition.exe.config') -Force
Write-Host "built $(Join-Path $root 'Ignition.exe')"
