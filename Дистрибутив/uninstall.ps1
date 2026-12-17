param(
    [ValidateSet('2021', '2022', '2023', '2024')]
    [string[]]$RevitVersion = @('2021', '2022', '2023', '2024'),
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
$pluginNames = @('TaskExchange', 'HiddenElementsViewer', 'ZkpsPlugin', 'CopyRoomTags', 'NonModeledSchedules', 'FireAudit')

if ($ValidateOnly) {
    & (Join-Path $PSScriptRoot 'install.ps1') -ValidateOnly
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Output 'UNINSTALLER_VALID'
    exit 0
}

try {
    if (@(Get-Process -Name 'Revit' -ErrorAction SilentlyContinue).Count -gt 0) {
        throw 'Close Revit completely before uninstalling.'
    }

    $appDataRoot = [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($env:APPDATA))
    if ($appDataRoot.StartsWith('\\') -or [IO.DriveInfo]::new($appDataRoot).DriveType -eq [IO.DriveType]::Network) {
        throw 'Network paths and drives are not allowed.'
    }

    foreach ($version in $RevitVersion) {
        $targetRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$version"
        $packageRoot = Join-Path $PSScriptRoot "Revit$version"
        foreach ($plugin in $pluginNames) {
            $pluginPath = Join-Path $targetRoot $plugin
            $manifestPath = Join-Path $targetRoot "$plugin.addin"
            if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
                continue
            }

            [xml]$expected = Get-Content -LiteralPath (Join-Path $packageRoot "$plugin.addin") -Raw -Encoding UTF8
            [xml]$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8
            $entries = @($manifest.RevitAddIns.AddIn)
            $entry = $entries[0]
            if ($entries.Count -ne 1 -or $entry.AddInId -ne $expected.RevitAddIns.AddIn.AddInId -or
                $entry.Assembly -ne $expected.RevitAddIns.AddIn.Assembly) {
                Write-Warning "Skipping an installation not managed by this suite: $manifestPath"
                continue
            }

            if (Test-Path -LiteralPath $pluginPath -PathType Container) {
                if ((Get-Item -LiteralPath $pluginPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                    throw "Unexpected directory link: $pluginPath"
                }
                $packageFiles = @(Get-ChildItem -LiteralPath (Join-Path $packageRoot $plugin) -File | Select-Object -ExpandProperty Name)
                $packageFiles += "$plugin.pdb"
                foreach ($name in ($packageFiles | Select-Object -Unique)) {
                    $installedFile = Join-Path $pluginPath $name
                    if (Test-Path -LiteralPath $installedFile -PathType Leaf) {
                        Remove-Item -LiteralPath $installedFile -Force
                    }
                }
                if (-not (Get-ChildItem -LiteralPath $pluginPath -Force)) {
                    Remove-Item -LiteralPath $pluginPath
                }
            }
            Remove-Item -LiteralPath $manifestPath -Force
        }
        Write-Host "Revit ${version}: plugin suite removed."
    }
    exit 0
}
catch {
    Write-Host 'Could not uninstall the plugin suite:' -ForegroundColor Red
    Write-Host $_.Exception.Message
    exit 1
}
