param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root 'src\HiddenElementsViewer\HiddenElementsViewer.csproj'
$workspace = Split-Path -Parent $root
$dist = Join-Path $workspace 'Плагин'
$versions = @('2021','2022','2023','2024')
$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet-cli'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

foreach ($version in $versions) {
    $api = "C:\Program Files\Autodesk\Revit $version\RevitAPI.dll"
    if (-not (Test-Path -LiteralPath $api)) {
        throw "Revit API $version не найден: $api"
    }

    dotnet build $project -c $Configuration -p:RevitVersion=$version --nologo
    if ($LASTEXITCODE -ne 0) { throw "Сборка Revit $version завершилась с ошибкой." }

    $package = Join-Path $dist "Revit$version"
    $plugin = Join-Path $package 'HiddenElementsViewer'
    New-Item -ItemType Directory -Force -Path $plugin | Out-Null
    Copy-Item -LiteralPath (Join-Path $root "artifacts\Revit$version\HiddenElementsViewer\HiddenElementsViewer.dll") -Destination $plugin -Force
    Copy-Item -LiteralPath (Join-Path $root "artifacts\Revit$version\HiddenElementsViewer\HiddenElementsViewer.pdb") -Destination $plugin -Force

    $manifest = @"
<?xml version="1.0" encoding="utf-8" standalone="no"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>Скрытые элементы</Name>
    <Assembly>HiddenElementsViewer\HiddenElementsViewer.dll</Assembly>
    <AddInId>B0F6335F-BE4F-4D24-BC31-65942AB37DCF</AddInId>
    <FullClassName>HiddenElementsViewer.App</FullClassName>
    <VendorId>UNI</VendorId>
    <VendorDescription>Просмотр элементов, вручную скрытых на активном виде</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
    Set-Content -LiteralPath (Join-Path $package 'HiddenElementsViewer.addin') -Value $manifest -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $package 'version.txt') -Value $version -Encoding ASCII
}

Write-Host "Готово: $dist"
