param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\ZkpsPlugin\ZkpsPlugin.csproj'
$workspace = Split-Path -Parent $root
$dist = Join-Path $workspace 'Плагин'
$versions = @('2021','2022','2023','2024')
$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet-cli'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

foreach ($version in $versions) {
    $api = "C:\Program Files\Autodesk\Revit $version\RevitAPI.dll"
    if (-not (Test-Path -LiteralPath $api)) { throw "Revit API $version не найден: $api" }

    dotnet build $project -c $Configuration -p:RevitVersion=$version
    if ($LASTEXITCODE -ne 0) { throw "Сборка Revit $version завершилась с ошибкой." }

    $package = Join-Path $dist "Revit$version"
    $plugin = Join-Path $package 'ZkpsPlugin'
    New-Item -ItemType Directory -Force -Path $plugin | Out-Null
    Copy-Item -LiteralPath (Join-Path $root "artifacts\Revit$version\ZkpsPlugin\ZkpsPlugin.dll") -Destination $plugin -Force
    Copy-Item -LiteralPath (Join-Path $root "artifacts\Revit$version\ZkpsPlugin\ZkpsPlugin.pdb") -Destination $plugin -Force
    Copy-Item -LiteralPath (Join-Path $root 'resources\М_ЗКПС.rfa') -Destination $plugin -Force

    $manifest = @"
<?xml version="1.0" encoding="utf-8" standalone="no"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>ЗКПС</Name>
    <Assembly>ZkpsPlugin\ZkpsPlugin.dll</Assembly>
    <AddInId>D8D98F13-B603-4A79-8370-73E6EE56BDF2</AddInId>
    <FullClassName>ZkpsPlugin.App</FullClassName>
    <VendorId>UNI</VendorId>
    <VendorDescription>Создание объединённого контура помещений и марки ЗКПС</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
    Set-Content -LiteralPath (Join-Path $package 'ZkpsPlugin.addin') -Value $manifest -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $package 'version.txt') -Value $version -Encoding ASCII
    Copy-Item -LiteralPath (Join-Path $root 'install.ps1') -Destination (Join-Path $package 'Установить.ps1') -Force
}

foreach ($version in $versions) {
    $archive = Join-Path $dist "ZkpsPlugin-Revit$version.zip"
    Compress-Archive -Path (Join-Path $dist "Revit$version\*") -DestinationPath $archive -Force
}

Write-Host "Готово: $dist"
