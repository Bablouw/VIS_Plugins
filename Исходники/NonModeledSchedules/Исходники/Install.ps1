param(
    [ValidateSet('2021', '2022', '2023', '2024')]
    [string[]]$RevitVersion
)

$ErrorActionPreference = 'Stop'
$supported = @('2021', '2022', '2023', '2024')
$installed = @($supported | Where-Object {
    Test-Path -LiteralPath (Join-Path $env:ProgramFiles "Autodesk\Revit $_\Revit.exe") -PathType Leaf
})
if (-not $RevitVersion) { $RevitVersion = $installed }
if (-not $RevitVersion) { throw 'Не обнаружен Revit 2021–2024.' }

foreach ($year in $RevitVersion) {
    if ($year -notin $installed) { throw "Revit $year не установлен." }
    $source = Join-Path $PSScriptRoot "Revit$year"
    $dll = Join-Path $source 'NonModeledSchedules\NonModeledSchedules.dll'
    $family = Join-Path $source 'NonModeledSchedules\999_Пустышка.rfa'
    $icon = Join-Path $source 'NonModeledSchedules\ScheduleIcon.png'
    $sourceManifest = Join-Path $source 'NonModeledSchedules.addin'
    foreach ($file in @($dll, $family, $icon, $sourceManifest)) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Не найден файл: $file" }
    }
    $root = Join-Path ([Environment]::GetFolderPath('ApplicationData')) "Autodesk\Revit\Addins\$year"
    $driveRoot = [System.IO.Path]::GetPathRoot($root)
    if ($driveRoot.StartsWith('\\') -or [System.IO.DriveInfo]::new($driveRoot).DriveType -eq 'Network') {
        throw 'Для установки нужна локальная папка профиля пользователя.'
    }
    $folderCheck = [System.IO.DirectoryInfo]::new($root)
    while ($null -ne $folderCheck) {
        if ($folderCheck.Exists -and ($folderCheck.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            throw 'Папка установки содержит перенаправление. Выберите локальный профиль.'
        }
        $folderCheck = $folderCheck.Parent
    }
    $assemblyHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash.Substring(0, 10)
    $familyHash = (Get-FileHash -LiteralPath $family -Algorithm SHA256).Hash.Substring(0, 10)
    $iconHash = (Get-FileHash -LiteralPath $icon -Algorithm SHA256).Hash.Substring(0, 10)
    $target = Join-Path $root "NonModeledSchedules\$assemblyHash-$familyHash-$iconHash"
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    foreach ($file in @($dll, $family, $icon)) {
        $out = Join-Path $target ([System.IO.Path]::GetFileName($file))
        if (-not (Test-Path -LiteralPath $out -PathType Leaf)) { Copy-Item -LiteralPath $file -Destination $out }
        Unblock-File -LiteralPath $out
    }
    $manifest = New-Object System.Xml.XmlDocument
    $manifest.Load($sourceManifest)
    $manifest.SelectSingleNode('/RevitAddIns/AddIn/Assembly').InnerText = Join-Path $target 'NonModeledSchedules.dll'
    $manifest.Save((Join-Path $root 'NonModeledSchedules.addin'))
    Write-Host "Revit $year — установлено."
}
Write-Host 'Для загрузки новой версии перезапустите Revit.'
