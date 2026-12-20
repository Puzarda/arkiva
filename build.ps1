# Builds Arkiva and its installer.
#   .\build.ps1            publish + installer (needs Inno Setup 6)
#   .\build.ps1 -Test      also run the engine tests first
param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if ($Test) {
    dotnet run -c Release --project tests\Arkiva.EngineTests
    if ($LASTEXITCODE -ne 0) { throw "Engine tests failed" }
}

if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish src\Arkiva -c Release -o publish
if ($LASTEXITCODE -ne 0) { throw "Publish failed" }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found: winget install JRSoftware.InnoSetup" }
& $iscc /Q installer\Arkiva.iss
if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }
Get-ChildItem dist\*.exe | ForEach-Object { "Installer: $($_.FullName)" }
