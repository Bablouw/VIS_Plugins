param(
    [ValidateSet('2020', '2021', '2022', '2023', '2024', '2026')]
    [string[]]$RevitVersion = @('2020', '2021', '2022', '2023', '2024', '2026')
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\CopyRoomTags.csproj'
$dotnetRoot = Split-Path -Parent (Get-Command dotnet -CommandType Application).Source
$packRoot = Join-Path $dotnetRoot 'packs'
$net8Pack = Get-ChildItem -LiteralPath (Join-Path $packRoot 'Microsoft.NETCore.App.Ref') -Directory -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^8\.0\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending |
    Where-Object {
        (Test-Path -LiteralPath (Join-Path $packRoot "Microsoft.WindowsDesktop.App.Ref\$($_.Name)")) -and
        (Test-Path -LiteralPath (Join-Path $packRoot "Microsoft.AspNetCore.App.Ref\$($_.Name)"))
    } |
    Select-Object -First 1 -ExpandProperty Name
$built = 0
foreach ($year in $RevitVersion) {
    $revitDir = "C:\Program Files\Autodesk\Revit $year"
    if (-not (Test-Path -LiteralPath (Join-Path $revitDir 'RevitAPI.dll') -PathType Leaf)) {
        continue
    }

    $output = Join-Path (Split-Path -Parent $PSScriptRoot) "Плагин\Revit$year\CopyRoomTags"
    $buildArgs = @('build', $project, '--configuration', 'Release', '--output', $output, '--nologo',
        "-p:RevitYear=$year", "-p:RevitDir=$revitDir", '-p:NuGetAudit=false', "-p:RestoreSources=$PSScriptRoot")
    if ([int]$year -ge 2025 -and $net8Pack) {
        $buildArgs += "-p:LocalNet8Pack=$net8Pack"
    }
    & dotnet @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "Ошибка сборки для Revit $year."
    }
    $built++
}

if ($built -eq 0) {
    throw 'Revit указанных версий не найден в C:\Program Files\Autodesk.'
}
