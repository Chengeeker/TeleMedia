[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet publish (Join-Path $root 'TeleMedia.csproj') -c Release -r win-x64 --self-contained true -o (Join-Path $root 'publish')
    if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (!(Test-Path $csc)) { throw 'Windows .NET Framework C# compiler missing.' }
    & $csc /nologo /target:winexe /optimize+ /platform:anycpu /r:System.Windows.Forms.dll ("/out:" + (Join-Path $root 'TeleMedia.exe')) (Join-Path $PSScriptRoot 'Launcher.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed.' }
    Write-Host "Launcher: $(Join-Path $root 'TeleMedia.exe')"
} finally { Pop-Location }
