param(
    [ValidateSet('2021', '2022', '2023', '2024')]
    [string[]]$RevitVersion,
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
$supportedVersions = @('2021', '2022', '2023', '2024')
$pluginNames = @('TaskExchange', 'HiddenElementsViewer', 'ZkpsPlugin', 'CopyRoomTags', 'NonModeledSchedules', 'FireAudit')
$requiredResources = @(
    'FireAudit\FireAudit.Host.dll'
    'FireAudit\LICENSE.txt'
    'TaskExchange\UNI_Задание.rfa'
    'ZkpsPlugin\М_ЗКПС.rfa'
    'NonModeledSchedules\999_Пустышка.rfa'
    'NonModeledSchedules\ScheduleIcon.png'
)

function Assert-LocalPath {
    param([Parameter(Mandatory = $true)][string]$Path)

    $fullPath = [System.IO.Path]::GetFullPath($Path)
    if ($fullPath.StartsWith('\\')) {
        throw "Network paths are not allowed: $fullPath"
    }

    $root = [System.IO.Path]::GetPathRoot($fullPath)
    $drive = New-Object System.IO.DriveInfo($root)
    if ($drive.DriveType -eq [System.IO.DriveType]::Network) {
        throw "Network drives are not allowed: $root"
    }
}

function Test-Distribution {
    param([Parameter(Mandatory = $true)][string]$Root)

    Assert-LocalPath -Path $Root
    foreach ($version in $supportedVersions) {
        $versionRoot = Join-Path $Root "Revit$version"
        foreach ($resource in $requiredResources) {
            $resourcePath = Join-Path $versionRoot $resource
            if (-not (Test-Path -LiteralPath $resourcePath -PathType Leaf)) {
                throw "Distribution file not found: $resourcePath"
            }
        }
        foreach ($plugin in $pluginNames) {
            $manifest = Join-Path $versionRoot "$plugin.addin"
            $assembly = Join-Path (Join-Path $versionRoot $plugin) "$plugin.dll"
            if (-not (Test-Path -LiteralPath $manifest)) {
                throw "Distribution file not found: $manifest"
            }
            if (-not (Test-Path -LiteralPath $assembly)) {
                throw "Distribution file not found: $assembly"
            }
        }
    }
}

$packageRoot = Split-Path -Parent $PSCommandPath
Test-Distribution -Root $packageRoot

if ($ValidateOnly) {
    Write-Output 'INSTALLER_VALID'
    exit 0
}

try {
    if (@(Get-Process -Name 'Revit' -ErrorAction SilentlyContinue).Count -gt 0) {
        throw 'Close Revit completely before installation.'
    }

    if (-not $RevitVersion -or $RevitVersion.Count -eq 0) {
        $RevitVersion = @($supportedVersions | Where-Object {
            Test-Path -LiteralPath "C:\Program Files\Autodesk\Revit $_\Revit.exe"
        })
    }
    if ($RevitVersion.Count -eq 0) {
        throw 'Revit 2021-2024 was not found on this computer.'
    }

    foreach ($version in $RevitVersion) {
        $sourceRoot = Join-Path $packageRoot "Revit$version"
        $targetRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$version"
        Assert-LocalPath -Path $sourceRoot
        Assert-LocalPath -Path $targetRoot
        New-Item -ItemType Directory -Path $targetRoot -Force | Out-Null

        foreach ($plugin in $pluginNames) {
            $sourcePlugin = Join-Path $sourceRoot $plugin
            $sourceManifest = Join-Path $sourceRoot "$plugin.addin"
            $targetPlugin = Join-Path $targetRoot $plugin
            $targetManifest = Join-Path $targetRoot "$plugin.addin"
            $temporaryPlugin = Join-Path $targetRoot ("$plugin.install-" + [Guid]::NewGuid().ToString('N'))

            try {
                Copy-Item -LiteralPath $sourcePlugin -Destination $temporaryPlugin -Recurse -Force
                if (-not (Test-Path -LiteralPath (Join-Path $temporaryPlugin "$plugin.dll"))) {
                    throw "Could not prepare $plugin for Revit $version."
                }
                if (Test-Path -LiteralPath $targetPlugin) {
                    Remove-Item -LiteralPath $targetPlugin -Recurse -Force
                }
                Move-Item -LiteralPath $temporaryPlugin -Destination $targetPlugin -Force
                Copy-Item -LiteralPath $sourceManifest -Destination $targetManifest -Force
                Get-ChildItem -LiteralPath $targetPlugin -Recurse -File |
                    Unblock-File -ErrorAction SilentlyContinue
                Unblock-File -LiteralPath $targetManifest -ErrorAction SilentlyContinue
            }
            finally {
                if (Test-Path -LiteralPath $temporaryPlugin) {
                    Remove-Item -LiteralPath $temporaryPlugin -Recurse -Force -ErrorAction SilentlyContinue
                }
            }
        }

        Write-Host "Revit ${version}: all plugins installed." -ForegroundColor Green
    }

    Write-Host
    Write-Host 'Revit ribbon tab: VIS' -ForegroundColor Cyan
    Write-Host 'Panel Common: Task Exchange, Hidden Elements, Copy Room Tags, Schedule Items'
    Write-Host 'Panel SS: Create ZKPS, Fire Alarm Audit'
    exit 0
}
catch {
    Write-Host
    Write-Host 'Could not install the plugin suite:' -ForegroundColor Red
    Write-Host $_.Exception.Message
    exit 1
}
