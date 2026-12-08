[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('2021', '2022', '2023', '2024')]
    [string[]]$RevitVersion = @('2021', '2022', '2023', '2024')
)

$ErrorActionPreference = 'Stop'

function Assert-LocalPath {
    param([Parameter(Mandatory)][string]$Path)

    $drive = [System.IO.Path]::GetPathRoot($Path)
    if (-not $drive -or $drive.StartsWith('\\') -or [System.IO.DriveInfo]::new($drive).DriveType -eq 'Network') {
        throw 'Для удаления нужна локальная папка профиля пользователя.'
    }
    $current = $Path
    while ($current) {
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            throw "Путь содержит перенаправление: $current"
        }
        $current = [System.IO.Path]::GetDirectoryName($current)
    }
}

function Remove-NonModeledSchedulesVersion {
    param([Parameter(Mandatory)][string]$Root)

    $manifestPath = Join-Path $Root 'NonModeledSchedules.addin'
    $modulePath = Join-Path $Root 'NonModeledSchedules'
    Assert-LocalPath $manifestPath
    Assert-LocalPath $modulePath

    $hasManifest = Test-Path -LiteralPath $manifestPath -PathType Leaf
    if ($hasManifest) {
        $manifest = New-Object System.Xml.XmlDocument
        $manifest.XmlResolver = $null
        $manifest.Load($manifestPath)
        $entries = $manifest.SelectNodes('/RevitAddIns/AddIn')
        $entry = $entries.Item(0)
        $type = if ($entry) { $entry.GetAttribute('Type') }
        $knownEntry = ($type -eq 'Application' -and $entry.FullClassName -eq 'NonModeled.ScheduleEdition.App') -or
            ($type -eq 'Command' -and $entry.FullClassName -eq 'NonModeled.ScheduleEdition.OpenScheduleCommand')
        if ($entries.Count -ne 1 -or $entry.AddInId -ne '6438B67C-F993-4A02-863B-FE2F06837CD0' -or -not $knownEntry) {
            throw "Манифест не совпадает с манифестом плагина: $manifestPath"
        }
    }

    $generations = @()
    $folders = @()
    if (Test-Path -LiteralPath $modulePath -PathType Container) {
        $generations = @(Get-ChildItem -LiteralPath $modulePath -Directory -Force |
            Where-Object { $_.Name -match '^[a-f0-9]{10}-[a-f0-9]{10}(-[a-f0-9]{10})?$' } |
            Select-Object -ExpandProperty FullName)
        $folders = $generations + @($modulePath)
    }
    $files = @(
        foreach ($folder in $folders) {
            Assert-LocalPath $folder
            foreach ($name in @('NonModeledSchedules.dll', '999_Пустышка.rfa', 'ScheduleIcon.png')) {
                $path = Join-Path $folder $name
                Assert-LocalPath $path
                if (Test-Path -LiteralPath $path -PathType Leaf) { $path }
            }
        }
    )
    if (-not $hasManifest -and $files.Count -eq 0) { return $false }

    if ($hasManifest) { Remove-Item -LiteralPath $manifestPath -Force }
    foreach ($file in $files) { Remove-Item -LiteralPath $file -Force }
    foreach ($folder in $folders) {
        if (@(Get-ChildItem -LiteralPath $folder -Force).Count -eq 0) {
            [System.IO.Directory]::Delete($folder, $false)
        }
    }
    return $true
}

$addinRoot = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Autodesk\Revit\Addins'
$failed = $false
foreach ($year in $RevitVersion) {
    $yearRoot = Join-Path $addinRoot $year
    if (-not $PSCmdlet.ShouldProcess("Revit $year", 'Удалить плагин «Немоделируемые элементы — Спецификации»')) { continue }
    try {
        if (Remove-NonModeledSchedulesVersion -Root $yearRoot) {
            Write-Host "Revit $year — плагин удалён."
        }
        else {
            Write-Host "Revit $year — плагин не установлен."
        }
    }
    catch {
        Write-Warning "Revit ${year}: $($_.Exception.Message)"
        $failed = $true
    }
}
if ($failed) {
    Write-Warning 'Если файлы надстройки заняты, закройте Revit и запустите удаление повторно.'
    exit 1
}
