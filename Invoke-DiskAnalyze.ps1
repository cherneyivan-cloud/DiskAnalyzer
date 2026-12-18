#requires -Version 5.1
<#
.SYNOPSIS
    Анализ каталогов локального диска по размеру и поиск лишних файлов.

.DESCRIPTION
    Скрипт только читает диск и ничего не изменяет. Для каждого корневого
    каталога он считает размеры всех вложенных каталогов, собирает топ
    крупнейших каталогов и файлов, распределение по расширениям и возрасту
    файлов, а также оценивает, сколько места можно освободить стандартной
    очисткой (временные файлы, кэши, корзина, Windows.old и т.п.).

    Результаты выводятся в консоль и сохраняются в Reports:
      disk-report-<дата>.txt   — текстовый отчёт;
      disk-report-<дата>.json  — тот же отчёт в машиночитаемом виде;
      disk-report-<дата>.csv   — все каталоги с размерами (для Excel).

.PARAMETER Path
    Один или несколько каталогов (или корней дисков) для анализа.
    По умолчанию анализируется системный диск (обычно C:\).

.PARAMETER AllDrives
    Проанализировать все локальные фиксированные диски (если -Path не задан).

.PARAMETER Top
    Сколько строк показывать в топах каталогов, файлов и расширений (5..200).

.PARAMETER MaxDepth
    До какой глубины показывать топ каталогов (1..5, по умолчанию 2).

.PARAMETER TempAgeDays
    Возраст временных файлов (дней), после которого они считаются лишними.

.PARAMETER DownloadsAgeDays
    Возраст файлов в «Загрузки» для осторожной категории очистки.

.PARAMETER LogAgeDays
    Возраст старых журналов Windows для категории очистки.

.PARAMETER InetCacheAgeDays
    Возраст файлов кэша WinINet для категории очистки.

.PARAMETER OutputDir
    Каталог для отчётов. По умолчанию: Reports рядом со скриптом.

.PARAMETER NoReport
    Не сохранять файлы отчётов (только вывод в консоль).

.PARAMETER NoCsv
    Не сохранять CSV со списком всех каталогов.

.PARAMETER NoCleanupInfo
    Не искать кандидатов на очистку (быстрее; только анализ размеров).

.EXAMPLE
    .\Invoke-DiskAnalyze.ps1

.EXAMPLE
    .\Invoke-DiskAnalyze.ps1 -Path D:\ -Top 30

.EXAMPLE
    .\Invoke-DiskAnalyze.ps1 -AllDrives -MaxDepth 1
#>
[CmdletBinding()]
param(
    [string[]]$Path = @(),
    [switch]$AllDrives,
    [ValidateRange(5, 200)]
    [int]$Top = 20,
    [ValidateRange(1, 5)]
    [int]$MaxDepth = 2,
    [ValidateRange(0, 365)]
    [int]$TempAgeDays = 1,
    [ValidateRange(1, 3650)]
    [int]$DownloadsAgeDays = 30,
    [ValidateRange(1, 3650)]
    [int]$LogAgeDays = 30,
    [ValidateRange(0, 365)]
    [int]$InetCacheAgeDays = 1,
    [string]$OutputDir = '',
    [switch]$NoReport,
    [switch]$NoCsv,
    [switch]$NoCleanupInfo
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DiskAnalyzerToolkit.ps1')
if (-not $OutputDir) { $OutputDir = Join-Path $PSScriptRoot 'Reports' }

$now = Get-Date
$stamp = $now.ToString('yyyyMMdd-HHmmss')
$isAdmin = Test-IsAdmin
$adminText = if ($isAdmin) { 'да' } else { 'нет' }
$computer = $env:COMPUTERNAME
$user = $env:USERNAME
$lines = New-Object System.Collections.Generic.List[string]

function Add-ReportLine {
    param([string]$Text = '', [string]$Color = '')
    $lines.Add($Text)
    if ($Color) { Write-Host $Text -ForegroundColor $Color } else { Write-Host $Text }
}

try {
    $rootsList = New-Object System.Collections.Generic.List[string]
    if ($Path.Count -gt 0) {
        # Пути можно перечислять массивом (из PowerShell) или через ';' в одной
        # строке (удобно при запуске через .cmd-обёртку и powershell.exe -File).
        foreach ($p in $Path) {
            foreach ($part in ([string]$p -split ';')) {
                if (-not [string]::IsNullOrWhiteSpace($part)) { $rootsList.Add((Resolve-ScanRoot -Path $part.Trim())) }
            }
        }
    } elseif ($AllDrives) {
        foreach ($d in (Get-LocalFixedDrives)) { $rootsList.Add((Resolve-ScanRoot -Path $d.RootDirectory.FullName)) }
    } else {
        $rootsList.Add((Resolve-ScanRoot -Path ($env:SystemDrive + '\')))
    }
    $roots = @($rootsList.ToArray() | Select-Object -Unique)
    if ($roots.Count -eq 0) { throw 'Не найдено ни одного локального диска для анализа.' }
} catch {
    Write-Host ('ОШИБКА: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}

# ---------------------------------------------------------------------------
# Заголовок и тома
# ---------------------------------------------------------------------------
Add-ReportLine ('=' * 100) -Color Cyan
Add-ReportLine ' АНАЛИЗ ДИСКОВОГО ПРОСТРАНСТВА' -Color Cyan
Add-ReportLine ('=' * 100) -Color Cyan
Add-ReportLine (" Компьютер: {0}   Пользователь: {1}   Администратор: {2}   Дата: {3}" -f $computer, $user, $adminText, $now.ToString('dd.MM.yyyy HH:mm:ss'))
Add-ReportLine ' Режим: только чтение (ничего не изменяется и не удаляется).'

$volumes = @(Get-DriveSpaceInfo)
Add-ReportLine ''
Add-ReportLine ('-' * 100) -Color DarkCyan
Add-ReportLine ' ЛОКАЛЬНЫЕ ДИСКИ' -Color Cyan
Add-ReportLine ('-' * 100) -Color DarkCyan
Add-ReportLine ('   {0,-5} {1,-6} {2,12} {3,12} {4,12} {5,10}' -f 'Диск', 'ФС', 'Всего', 'Занято', 'Свободно', 'Свободно %') -Color DarkGray
foreach ($v in $volumes) {
    Add-ReportLine ('   {0,-5} {1,-6} {2,12} {3,12} {4,12} {5,9:0.0}%' -f $v.Name, $v.Format, (Format-ByteSize $v.TotalBytes), (Format-ByteSize $v.UsedBytes), (Format-ByteSize $v.FreeBytes), $v.FreePercent)
}

# ---------------------------------------------------------------------------
# Сканирование
# ---------------------------------------------------------------------------
$scanResults = New-Object System.Collections.Generic.List[object]
$ageLabels = @('до 30 дней', '30-180 дней', '180 дней - 1 год', '1-3 года', 'старше 3 лет')

foreach ($root in $roots) {
    Write-Host (" Сканирование {0} ..." -f $root) -NoNewline -ForegroundColor Yellow
    $scanRoot = $root
    $progressAction = [Action[long, long, string]]{
        param($filesSeen, $dirsSeen, $currentPath)
        $status = 'Файлов: {0}; каталогов: {1}; {2}' -f (Format-Number $filesSeen), (Format-Number $dirsSeen), $currentPath
        if ($status.Length -gt 140) { $status = $status.Substring(0, 137) + '...' }
        Write-Progress -Activity ('Сканирование ' + $scanRoot) -Status $status -PercentComplete -1
    }
    $scan = [DiskScanNative]::Scan($root, $Top, $progressAction)
    Write-Progress -Activity ('Сканирование ' + $scanRoot) -Completed
    $scanResults.Add($scan)
    Write-Host (" готово за {0:0.0} с" -f [double]$scan.DurationSeconds) -ForegroundColor Green

    Add-ReportLine ''
    Add-ReportLine ('=' * 100) -Color Cyan
    Add-ReportLine (" КАТАЛОГ: {0}" -f $scan.Root) -Color Cyan
    Add-ReportLine ('=' * 100) -Color Cyan
    Add-ReportLine (" Общий размер: {0}   Файлов: {1}   Каталогов: {2}   Время сканирования: {3:0.0} с" -f (Format-ByteSize $scan.TotalSize), (Format-Number $scan.TotalFiles), (Format-Number $scan.TotalDirs), [double]$scan.DurationSeconds)
    Add-ReportLine (" Ссылки и точки монтирования (reparse points), не обойдены: {0}   Ошибок доступа/чтения: {1}" -f (Format-Number $scan.ReparseSkipped), (Format-Number $scan.Errors))

    $rootBytes = [long]$scan.TotalSize

    # --- Топ каталогов по уровням (сортировка и выборка выполняются в C#) ---
    for ($level = 1; $level -le $MaxDepth; $level++) {
        $lvInfo = [DiskScanNative]::GetLevelSummary($scan, $level, $Top)
        if ($lvInfo.DirectoryCount -eq 0) { continue }
        $title = if ($level -eq 1) { 'Крупнейшие каталоги верхнего уровня' } else { "Крупнейшие каталоги уровня $level" }
        Add-ReportLine ''
        Add-ReportLine (" {0} (всего на уровне: {1} кат., {2}):" -f $title, (Format-Number $lvInfo.DirectoryCount), (Format-ByteSize $lvInfo.TotalBytes))
        Add-ReportLine ("   {0,4}  {1,10}  {2,7}  {3,10}  {4,-24}  {5}" -f '#', 'Размер', 'Доля', 'Файлов', 'Диаграмма', 'Каталог') -Color DarkGray
        $i = 0
        foreach ($d in $lvInfo.Top) {
            $i++
            $pct = if ($rootBytes -gt 0) { 100.0 * [double]$d.Size / $rootBytes } else { 0.0 }
            $barLen = [int][math]::Round($pct / 100.0 * 24)
            if ($barLen -lt 1 -and $d.Size -gt 0) { $barLen = 1 }
            Add-ReportLine ("   {0,4}  {1,10}  {2,6:0.0}%  {3,10}  {4,-24}  {5}" -f $i, (Format-ByteSize $d.Size), $pct, (Format-Number $d.FileCount), ('#' * $barLen), $d.Path)
        }
        if ($lvInfo.RestCount -gt 0) {
            Add-ReportLine ("   ... ещё {0} каталогов на сумму {1}" -f (Format-Number $lvInfo.RestCount), (Format-ByteSize $lvInfo.RestBytes))
        }
    }

    # --- Крупнейшие файлы ---
    Add-ReportLine ''
    Add-ReportLine (" Крупнейшие файлы (топ-{0}):" -f $Top)
    $topFiles = @($scan.TopFiles | Select-Object -First $Top)
    if ($topFiles.Count -eq 0) {
        Add-ReportLine '   Файлы не найдены.'
    } else {
        Add-ReportLine ("   {0,4}  {1,10}  {2,16}  {3}" -f '#', 'Размер', 'Изменён', 'Файл') -Color DarkGray
        $i = 0
        foreach ($f in $topFiles) {
            $i++
            Add-ReportLine ("   {0,4}  {1,10}  {2,16}  {3}" -f $i, (Format-ByteSize $f.Size), ([datetime]$f.LastWrite).ToString('dd.MM.yyyy HH:mm'), $f.Path)
        }
    }

    # --- Расширения ---
    Add-ReportLine ''
    Add-ReportLine ' Распределение по типам файлов (топ-15 по размеру):'
    $extTop = @($scan.Extensions | Select-Object -First 15)
    if ($extTop.Count -eq 0) {
        Add-ReportLine '   Файлы не найдены.'
    } else {
        $maxExtLen = 12
        foreach ($e in $extTop) {
            $n = Get-ExtensionDisplayName $e.Extension
            if ($n.Length -gt $maxExtLen) { $maxExtLen = [Math]::Min(26, $n.Length) }
        }
        Add-ReportLine ("   {0,-$maxExtLen}  {1,10}  {2,7}  {3,10}" -f 'Тип', 'Размер', 'Доля', 'Файлов') -Color DarkGray
        foreach ($e in $extTop) {
            $name = Get-ExtensionDisplayName $e.Extension
            if ($name.Length -gt $maxExtLen) { $name = $name.Substring(0, $maxExtLen - 3) + '...' }
            $pct = if ($rootBytes -gt 0) { 100.0 * [double]$e.Size / $rootBytes } else { 0.0 }
            Add-ReportLine ("   {0,-$maxExtLen}  {1,10}  {2,6:0.0}%  {3,10}" -f $name, (Format-ByteSize $e.Size), $pct, (Format-Number $e.Count))
        }
    }

    # --- Возраст файлов ---
    Add-ReportLine ''
    Add-ReportLine ' Возраст файлов (по дате изменения):'
    Add-ReportLine ("   {0,-18}  {1,10}  {2,7}  {3,12}" -f 'Возраст', 'Размер', 'Доля', 'Файлов') -Color DarkGray
    foreach ($b in $scan.AgeBuckets) {
        $label = $ageLabels[[int]$b.Index]
        $pct = if ($rootBytes -gt 0) { 100.0 * [double]$b.Size / $rootBytes } else { 0.0 }
        Add-ReportLine ("   {0,-18}  {1,10}  {2,6:0.0}%  {3,12}" -f $label, (Format-ByteSize $b.Size), $pct, (Format-Number $b.Count))
    }

    # --- Недоступные пути ---
    if (@($scan.ErrorSamples).Count -gt 0) {
        Add-ReportLine ''
        Add-ReportLine (" Недоступные пути (показаны первые {0} из {1} ошибок):" -f @($scan.ErrorSamples).Count, (Format-Number $scan.Errors)) -Color Yellow
        foreach ($s in $scan.ErrorSamples) { Add-ReportLine ('   ' + $s) }
    }
}

# ---------------------------------------------------------------------------
# Кандидаты на очистку
# ---------------------------------------------------------------------------
$plan = $null
if (-not $NoCleanupInfo) {
    Write-Host ' Поиск кандидатов на очистку ...' -NoNewline -ForegroundColor Yellow
    $rules = @(Get-DefaultCleanupRules -TempAgeDays $TempAgeDays -DownloadsAgeDays $DownloadsAgeDays -LogAgeDays $LogAgeDays -InetCacheAgeDays $InetCacheAgeDays)
    $plan = Get-CleanupPlan -Rules $rules -SampleSize 5
    Write-Host ' готово' -ForegroundColor Green

    Add-ReportLine ''
    Add-ReportLine ('=' * 100) -Color Cyan
    Add-ReportLine ' КАНДИДАТЫ НА ОЧИСТКУ (лишние и временные файлы)' -Color Cyan
    Add-ReportLine ('=' * 100) -Color Cyan
    Add-ReportLine ' Оценка по стандартным местам Windows и профиля пользователя; файлы не изменяются.'
    foreach ($l in (Format-CleanupPlanLines -Plan $plan)) { Add-ReportLine $l }
    Add-ReportLine ''
    $safeBytes = [long]$plan.Totals.Safe.Bytes
    Add-ReportLine (" Можно безопасно освободить: {0} ({1} файлов)" -f (Format-ByteSize $safeBytes), (Format-Number $plan.Totals.Safe.Files)) -Color Green
    Add-ReportLine ' Что делать дальше:'
    Add-ReportLine '   - подробный план и безопасная очистка:  Clean-Disk.cmd  (или disk-clean)'
    Add-ReportLine '   - очистка вместе с осторожными категориями (в карантин):  Clean-Disk.cmd -Apply -IncludeCaution'
    Add-ReportLine '   - интерактивное меню:  Start-DiskAnalyzer.cmd  (или disk-menu)'
}

# ---------------------------------------------------------------------------
# Сохранение отчётов
# ---------------------------------------------------------------------------
$txtPath = ''
$jsonPath = ''
$csvPath = ''
if (-not $NoReport) {
    if (-not [System.IO.Directory]::Exists($OutputDir)) { [void][System.IO.Directory]::CreateDirectory($OutputDir) }

    $txtPath = Join-Path $OutputDir ("disk-report-{0}.txt" -f $stamp)
    $jsonPath = Join-Path $OutputDir ("disk-report-{0}.json" -f $stamp)

    # --- JSON ---
    $jsonRoots = New-Object System.Collections.Generic.List[object]
    foreach ($scan in $scanResults) {
        $rootBytes = [long]$scan.TotalSize
        $levels = New-Object System.Collections.Generic.List[object]
        for ($level = 1; $level -le $MaxDepth; $level++) {
            $lvInfo = [DiskScanNative]::GetLevelSummary($scan, $level, $Top)
            if ($lvInfo.DirectoryCount -eq 0) { continue }
            $topDirItems = New-Object System.Collections.Generic.List[object]
            foreach ($d in $lvInfo.Top) {
                $pct = if ($rootBytes -gt 0) { [math]::Round(100.0 * [double]$d.Size / $rootBytes, 2) } else { 0.0 }
                $topDirItems.Add([pscustomobject]@{ Path = $d.Path; SizeBytes = [long]$d.Size; Size = (Format-ByteSize $d.Size); Files = [long]$d.FileCount; PercentOfRoot = $pct })
            }
            $levels.Add([pscustomobject]@{ Depth = $level; DirectoryCount = [int]$lvInfo.DirectoryCount; TotalBytes = [long]$lvInfo.TotalBytes; TotalSize = (Format-ByteSize $lvInfo.TotalBytes); Top = $topDirItems.ToArray() })
        }
        $jsonTopFiles = New-Object System.Collections.Generic.List[object]
        foreach ($f in @($scan.TopFiles | Select-Object -First $Top)) {
            $jsonTopFiles.Add([pscustomobject]@{ Path = $f.Path; SizeBytes = [long]$f.Size; Size = (Format-ByteSize $f.Size); Modified = ([datetime]$f.LastWrite).ToString('yyyy-MM-dd HH:mm:ss') })
        }
        $jsonExtensions = New-Object System.Collections.Generic.List[object]
        foreach ($e in @($scan.Extensions | Select-Object -First 30)) {
            $jsonExtensions.Add([pscustomobject]@{ Extension = (Get-ExtensionDisplayName $e.Extension); SizeBytes = [long]$e.Size; Size = (Format-ByteSize $e.Size); Files = [long]$e.Count })
        }
        $jsonAges = New-Object System.Collections.Generic.List[object]
        foreach ($b in $scan.AgeBuckets) {
            $jsonAges.Add([pscustomobject]@{ Label = $ageLabels[[int]$b.Index]; SizeBytes = [long]$b.Size; Size = (Format-ByteSize $b.Size); Files = [long]$b.Count })
        }
        $jsonRoots.Add([pscustomobject]@{
                Root                = $scan.Root
                TotalBytes          = [long]$scan.TotalSize
                TotalSize           = (Format-ByteSize $scan.TotalSize)
                Files               = [long]$scan.TotalFiles
                Directories         = [long]$scan.TotalDirs
                ReparsePointsSkipped = [int]$scan.ReparseSkipped
                Errors              = [int]$scan.Errors
                ErrorSamples        = @($scan.ErrorSamples)
                DurationSeconds     = [double]$scan.DurationSeconds
                DirectoryLevels     = $levels.ToArray()
                TopFiles            = $jsonTopFiles.ToArray()
                Extensions          = $jsonExtensions.ToArray()
                AgeBuckets          = $jsonAges.ToArray()
            })
    }

    $jsonVolumes = New-Object System.Collections.Generic.List[object]
    foreach ($v in $volumes) {
        $jsonVolumes.Add([pscustomobject]@{ Name = $v.Name; Root = $v.Root; Format = $v.Format; TotalBytes = [long]$v.TotalBytes; TotalSize = (Format-ByteSize $v.TotalBytes); UsedBytes = [long]$v.UsedBytes; UsedSize = (Format-ByteSize $v.UsedBytes); FreeBytes = [long]$v.FreeBytes; FreeSize = (Format-ByteSize $v.FreeBytes); FreePercent = [double]$v.FreePercent })
    }

    $jsonCleanup = $null
    if ($plan) {
        $cleanupRules = New-Object System.Collections.Generic.List[object]
        foreach ($g in @($plan.Groups)) {
            if ($g.FileCount -le 0 -and $g.AccessDenied -le 0 -and -not $g.PresenceOnly) { continue }
            $cleanupRules.Add([pscustomobject]@{ Id = $g.Id; Title = $g.Title; Category = $g.Category; Action = $g.Action; NeedsAdmin = [bool]$g.NeedsAdmin; Bytes = [long]$g.TotalBytes; Size = (Format-ByteSize $g.TotalBytes); Files = [long]$g.FileCount; AccessDenied = [int]$g.AccessDenied; PresenceOnly = [bool]$g.PresenceOnly; Notes = $g.Notes })
        }
        $jsonCleanup = [pscustomobject]@{
            CreatedAt = $now.ToString('yyyy-MM-dd HH:mm:ss')
            Totals    = [pscustomobject]@{
                Safe    = [pscustomobject]@{ Bytes = [long]$plan.Totals.Safe.Bytes; Size = (Format-ByteSize $plan.Totals.Safe.Bytes); Files = [long]$plan.Totals.Safe.Files }
                Caution = [pscustomobject]@{ Bytes = [long]$plan.Totals.Caution.Bytes; Size = (Format-ByteSize $plan.Totals.Caution.Bytes); Files = [long]$plan.Totals.Caution.Files }
                Manual  = [pscustomobject]@{ Bytes = [long]$plan.Totals.Manual.Bytes; Size = (Format-ByteSize $plan.Totals.Manual.Bytes); Files = [long]$plan.Totals.Manual.Files }
            }
            Rules     = $cleanupRules.ToArray()
        }
    }

    $jsonDoc = [pscustomobject]@{
        Tool        = 'DiskAnalyzer'
        GeneratedAt = $now.ToString('yyyy-MM-dd HH:mm:ss')
        Computer    = $computer
        User        = $user
        IsAdmin     = [bool]$isAdmin
        Parameters  = [pscustomobject]@{ Top = $Top; MaxDepth = $MaxDepth; TempAgeDays = $TempAgeDays; DownloadsAgeDays = $DownloadsAgeDays; LogAgeDays = $LogAgeDays; InetCacheAgeDays = $InetCacheAgeDays }
        Volumes     = $jsonVolumes.ToArray()
        Roots       = $jsonRoots.ToArray()
        Cleanup     = $jsonCleanup
    }

    # --- CSV со всеми каталогами (пишется напрямую из C#, без промежуточных объектов PS) ---
    if (-not $NoCsv) {
        $csvPath = Join-Path $OutputDir ("disk-report-{0}.csv" -f $stamp)
        $firstCsv = $true
        foreach ($scan in $scanResults) {
            [DiskScanNative]::WriteDirectoriesCsv($scan, $csvPath, (-not $firstCsv))
            $firstCsv = $false
        }
    }

    $footer = New-Object System.Collections.Generic.List[string]
    $footer.Add('')
    $footer.Add(' Файлы отчёта:')
    $footer.Add(('   TXT : {0}' -f $txtPath))
    if ($jsonPath) { $footer.Add(('   JSON: {0}' -f $jsonPath)) }
    if ($csvPath) { $footer.Add(('   CSV : {0}' -f $csvPath)) }
    foreach ($l in $footer) { $lines.Add($l) }

    # TXT пишем в конце, чтобы в него попали и строки с путями к отчётам
    Write-JsonFile -Path $jsonPath -Object $jsonDoc -Depth 12
    Write-TextFile -Path $txtPath -Text (($lines.ToArray() -join "`r`n") + "`r`n") -Bom

    Write-Host ''
    Write-Host (' Отчёт TXT : ' + $txtPath) -ForegroundColor Green
    Write-Host (' Отчёт JSON: ' + $jsonPath) -ForegroundColor Green
    if ($csvPath) { Write-Host (' Отчёт CSV : ' + $csvPath) -ForegroundColor Green }
}

exit 0
