<#
  Genera el instalador de Liquidacion de Fletes.
  Uso (desde la carpeta de la solucion, en PowerShell):
      .\publicar.ps1 -Version 1.0.1
  Resultado: dist\GyTFletes_Setup_<version>.exe
  Requisitos: .NET 10 SDK e Inno Setup 6 (https://jrsoftware.org/isdl.php).
#>
param([string]$Version = "1.0.0")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

Write-Host "1/2 Publicando la app (Release, win-x64, self-contained)..." -ForegroundColor Cyan
if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish src\GyT.Fletes\GyT.Fletes.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:PublishReadyToRun=true -p:Version=$Version -o publish
if ($LASTEXITCODE -ne 0) { throw "Fallo dotnet publish." }

Write-Host "2/2 Armando el instalador..." -ForegroundColor Cyan
$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "No encontre Inno Setup 6. Instalalo desde https://jrsoftware.org/isdl.php" }
& $iscc "/DAppVersion=$Version" installer\GyTFletes.iss
if ($LASTEXITCODE -ne 0) { throw "Fallo Inno Setup." }

Write-Host "Listo: dist\GyTFletes_Setup_$Version.exe" -ForegroundColor Green
