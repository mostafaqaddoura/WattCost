# Tests, publishes, and with -Installer also builds the setup program (needs Inno Setup 6).
# -Previous is a folder with the WattCost-*-files.json of earlier releases. With it, a small update for them is built too.
param([string]$Version = '1.3.0', [switch]$Installer, [string]$Previous)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

function Invoke-Checked([scriptblock]$Command) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "Failed ($LASTEXITCODE): $Command" }
}

Invoke-Checked { dotnet test --project tests/WattCost.Tests -c Release }
Invoke-Checked { dotnet publish src/WattCost.Service -c Release -r win-x64 --self-contained -p:Version=$Version -o artifacts/publish/service }
Invoke-Checked { dotnet publish src/WattCost.App -c Release -r win-x64 -p:Platform=x64 -p:Version=$Version -o artifacts/publish/app }

foreach ($file in 'app/WattCost.exe', 'app/WattCost.pri', 'app/Views/MainWindow.xbf', 'service/WattCost.Service.exe') {
    if (-not (Test-Path "artifacts/publish/$file")) { throw "Missing from the published files: $file" }
}

if ($Installer) {
    # The official driver installer, pinned to one release so that a changed file is refused.
    $driver = 'artifacts/PawnIO_setup.exe'
    $hash = '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032'
    if (-not (Test-Path $driver)) { Invoke-WebRequest 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe' -OutFile $driver -UseBasicParsing }
    if ((Get-FileHash $driver -Algorithm SHA256).Hash -ne $hash) { throw 'PawnIO_setup.exe is not the expected file.' }
    Invoke-Checked { & "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" "/DAppVersion=$Version" installer/WattCost.iss }
    ./installer/update.ps1 -Version $Version -Previous $Previous
}
