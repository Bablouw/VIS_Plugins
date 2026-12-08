param(
    [ValidateSet('2021','2022','2023','2024')]
    [string]$RevitVersion
)

$ErrorActionPreference = 'Stop'
$source = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $RevitVersion) {
    $versionFile = Join-Path $source 'version.txt'
    if (-not (Test-Path -LiteralPath $versionFile)) { throw 'Не удалось определить версию Revit.' }
    $RevitVersion = (Get-Content -LiteralPath $versionFile -Raw).Trim()
}

$target = "C:\ProgramData\Autodesk\Revit\Addins\$RevitVersion"
$targetPlugin = Join-Path $target 'ZkpsPlugin'
New-Item -ItemType Directory -Force -Path $targetPlugin | Out-Null
Copy-Item -LiteralPath (Join-Path $source 'ZkpsPlugin\ZkpsPlugin.dll') -Destination $targetPlugin -Force
Copy-Item -LiteralPath (Join-Path $source 'ZkpsPlugin\ZkpsPlugin.pdb') -Destination $targetPlugin -Force
Copy-Item -LiteralPath (Join-Path $source 'ZkpsPlugin\М_ЗКПС.rfa') -Destination $targetPlugin -Force
Copy-Item -LiteralPath (Join-Path $source 'ZkpsPlugin.addin') -Destination $target -Force
Write-Host "ЗКПС установлен для Revit $RevitVersion."
