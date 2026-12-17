param(
    [string]$Version = "",
    [string]$Repo = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$csprojPath = Join-Path $root "FinanzasApp\FinanzasApp.csproj"
$xml = [xml](Get-Content -Path $csprojPath -Encoding UTF8)
$pg = $xml.Project.PropertyGroup[0]

$currentVersion = if ($pg.Version) { $pg.Version.Trim() } else { "1.0.0" }
$currentRepo = if ($pg.GitHubUpdateRepo) { $pg.GitHubUpdateRepo.Trim() } else { "" }

if ([string]::IsNullOrWhiteSpace($Version)) {
    Write-Host "Versión actual: $currentVersion" -ForegroundColor Cyan
    $Version = Read-Host "Nueva versión (ej. 1.0.1 o 1.1.0) [Enter para mantener $currentVersion]"
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = $currentVersion }
}
$Version = $Version.Trim().TrimStart('v', 'V')

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Formato de versión inválido '$Version'. Usa formato X.Y.Z (ejemplo: 1.1.0)."
}

if ([string]::IsNullOrWhiteSpace($Repo)) {
    $promptRepo = if ($currentRepo) { "Repositorio GitHub (usuario/repo) [Enter para mantener $currentRepo]" } else { "Repositorio GitHub (ej. tuusuario/finanzas-app)" }
    $Repo = Read-Host $promptRepo
    if ([string]::IsNullOrWhiteSpace($Repo)) { $Repo = $currentRepo }
}
$Repo = $Repo.Trim().Replace("https://github.com/", "").Replace("http://github.com/", "").Trim('/')
if ($Repo.EndsWith(".git")) { $Repo = $Repo.Substring(0, $Repo.Length - 4) }

Write-Host "`n1) Actualizando versión a v$Version (repo: $Repo) en FinanzasApp.csproj..." -ForegroundColor Yellow
$pg.Version = $Version
$pg.AssemblyVersion = "$Version.0"
$pg.FileVersion = "$Version.0"
$pg.InformationalVersion = $Version
if ($null -ne $pg.GitHubUpdateRepo) {
    $pg.GitHubUpdateRepo = $Repo
}
$xml.Save($csprojPath)

Write-Host "`n2) Ejecutando pruebas unitarias..." -ForegroundColor Yellow
dotnet test FinanzasNet.sln -c Release
if ($LASTEXITCODE -ne 0) { throw "Las pruebas unitarias fallaron. Release cancelado." }

Write-Host "`n3) Compilando ejecutable portable Windows (Dist_Windows\FinanzasApp.exe)..." -ForegroundColor Yellow
Stop-Process -Name FinanzasApp -Force -ErrorAction SilentlyContinue
if (Test-Path "Dist_Windows") { Remove-Item "Dist_Windows" -Recurse -Force }

dotnet publish FinanzasApp\FinanzasApp.csproj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o Dist_Windows
if ($LASTEXITCODE -ne 0) { throw "Error al compilar Dist_Windows." }
Remove-Item "Dist_Windows\*.pdb" -Force -ErrorAction SilentlyContinue

Write-Host "`n4) Empaquetando ZIP y generando firma SHA-256..." -ForegroundColor Yellow
$zipName = "FinanzasApp_Windows_Portable.zip"
$shaName = "$zipName.sha256"
if (Test-Path $zipName) { Remove-Item $zipName -Force }
Compress-Archive -Path "Dist_Windows\*" -DestinationPath $zipName -CompressionLevel Optimal

$hash = (Get-FileHash -Path $zipName -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path $shaName -Value "$hash  $zipName" -Encoding ASCII

Write-Host "`n============================================================" -ForegroundColor Green
Write-Host " RELEASE v$Version LISTO PARA SUBIR A GITHUB RELEASES" -ForegroundColor Green
Write-Host "============================================================" -ForegroundColor Green
Write-Host " Tag a crear : v$Version"
Write-Host " SHA-256     : $hash"
Write-Host " Archivos a adjuntar en el Release:"
Write-Host "   1) $zipName"
Write-Host "   2) $shaName"
if (-not [string]::IsNullOrWhiteSpace($Repo)) {
    Write-Host " Enlace      : https://github.com/$Repo/releases/new?tag=v$Version" -ForegroundColor Cyan
}
Write-Host "============================================================`n" -ForegroundColor Green
