param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [ValidateSet('2021', '2022', '2023', '2024')]
    [string[]]$RevitVersion = @('2021', '2022', '2023', '2024'),
    [string]$FamilyPath = (Join-Path (Split-Path -Parent $PSScriptRoot) '999_Пустышка.rfa'),
    [string]$PackagePath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'Плагин')
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $FamilyPath -PathType Leaf)) {
    throw "Не найдено семейство: $FamilyPath"
}
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.dotnet-cli'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

foreach ($year in $RevitVersion) {
    $api = Join-Path $env:ProgramFiles "Autodesk\Revit $year\RevitAPI.dll"
    if (-not (Test-Path -LiteralPath $api -PathType Leaf)) {
        throw "Не найдены библиотеки Revit ${year}: $api"
    }
    dotnet build (Join-Path $PSScriptRoot 'NonModeledSchedules.csproj') -c $Configuration -t:Rebuild "-p:RevitVersion=$year"
    if ($LASTEXITCODE -ne 0) { throw "Ошибка сборки Revit $year." }

    $package = Join-Path $PackagePath "Revit$year"
    $assemblyFolder = Join-Path $package 'NonModeledSchedules'
    New-Item -ItemType Directory -Force -Path $assemblyFolder | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "bin\Revit$year\NonModeledSchedules.dll") -Destination $assemblyFolder -Force
    Copy-Item -LiteralPath $FamilyPath -Destination (Join-Path $assemblyFolder '999_Пустышка.rfa') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ScheduleIcon.png') -Destination $assemblyFolder -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'NonModeledSchedules.addin') -Destination $package -Force
}

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install.ps1') -Destination $PackagePath -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install.bat') -Destination (Join-Path $PackagePath 'Установить.bat') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Uninstall.ps1') -Destination $PackagePath -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Uninstall.bat') -Destination (Join-Path $PackagePath 'Удалить.bat') -Force
Write-Host "Пакеты собраны: $PackagePath"
