#requires -Version 5.1
<#
.SYNOPSIS
    Восстановление файлов из карантина, созданного Invoke-DiskCleanup.ps1.

.DESCRIPTION
    Invoke-DiskCleanup.ps1 -Apply -IncludeCaution (или с явным выбором
    осторожного правила) не удаляет осторожные файлы, а перемещает их
    в Backups\quarantine-<дата>\ и записывает манифест manifest.json.

    Этот скрипт без -Apply только показывает, что и откуда будет восстановлено.
    С -Apply возвращает файлы на исходные места (подтверждение — YES; -Force
    отключает вопрос). Если исходный путь уже занят, файл не перезаписывается
    и остаётся в карантине; такие записи сохраняются в манифесте.

.PARAMETER ManifestPath
    Путь к manifest.json или к папке quarantine-*. По умолчанию берётся самый
    свежий карантин, в котором ещё остались файлы.

.PARAMETER All
    Обработать все карантины с оставшимися файлами (от нового к старому).

.PARAMETER Apply
    Выполнить восстановление. Без флага — только предпросмотр.

.PARAMETER Force
    Не спрашивать подтверждение при -Apply.

.PARAMETER BackupDir
    Каталог с карантином (по умолчанию Backups рядом со скриптом).

.PARAMETER LogDir
    Каталог для журналов восстановления (по умолчанию Logs рядом со скриптом).

.EXAMPLE
    .\Restore-DiskCleanup.ps1
    Показать, что будет восстановлено из самого свежего карантина.

.EXAMPLE
    .\Restore-DiskCleanup.ps1 -Apply
    Восстановить файлы из самого свежего карантина (с подтверждением).
#>
[CmdletBinding()]
param(
    [string]$ManifestPath = '',
    [switch]$All,
    [switch]$Apply,
    [switch]$Force,
    [string]$BackupDir = '',
    [string]$LogDir = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DiskAnalyzerToolkit.ps1')
if (-not $BackupDir) { $BackupDir = Join-Path $PSScriptRoot 'Backups' }
if (-not $LogDir) { $LogDir = Join-Path $PSScriptRoot 'Logs' }

$now = Get-Date
$stamp = $now.ToString('yyyyMMdd-HHmmss')
$isAdmin = Test-IsAdmin
$adminText = if ($isAdmin) { 'да' } else { 'нет' }
$lines = New-Object System.Collections.Generic.List[string]

function Add-Line {
    param([string]$Text = '', [string]$Color = '')
    $lines.Add($Text)
    if ($Color) { Write-Host $Text -ForegroundColor $Color } else { Write-Host $Text }
}

function Read-QuarantineManifest {
    param([Parameter(Mandatory)][string]$Path)
    $manifestFile = $Path
    if ([System.IO.Directory]::Exists($Path)) { $manifestFile = Join-Path $Path 'manifest.json' }
    if (-not [System.IO.File]::Exists($manifestFile)) { throw "Манифест не найден: $manifestFile" }
    $data = Read-JsonFile -Path $manifestFile
    $items = @($data.Items)
    $bytes = [long]0
    foreach ($it in $items) { $bytes += [long]$it.SizeBytes }
    return [pscustomobject]@{
        ManifestPath = $manifestFile
        Directory    = Split-Path -Parent $manifestFile
        Data         = $data
        Items        = $items
        TotalBytes   = $bytes
    }
}

try {
    $targets = New-Object System.Collections.Generic.List[object]
    if ($ManifestPath) {
        $targets.Add((Read-QuarantineManifest -Path $ManifestPath))
    } else {
        $dirs = @()
        if ([System.IO.Directory]::Exists($BackupDir)) {
            try {
                $backupInfo = New-Object System.IO.DirectoryInfo($BackupDir)
                $dirs = @($backupInfo.GetDirectories('quarantine-*') | Sort-Object -Property Name -Descending)
            } catch { $dirs = @() }
        }
        foreach ($d in $dirs) {
            $mf = Join-Path $d.FullName 'manifest.json'
            if (-not [System.IO.File]::Exists($mf)) { continue }
            try {
                $m = Read-QuarantineManifest -Path $mf
                if (@($m.Items).Count -gt 0) { $targets.Add($m) }
            } catch {
                Write-Host (' Предупреждение: не удалось прочитать {0}: {1}' -f $mf, $_.Exception.Message) -ForegroundColor Yellow
            }
        }
        if (-not $All -and $targets.Count -gt 1) {
            $first = $targets[0]
            $targets.Clear()
            $targets.Add($first)
        }
    }

    Add-Line ('=' * 100) -Color Cyan
    Add-Line ' ВОССТАНОВЛЕНИЕ ФАЙЛОВ ИЗ КАРАНТИНА' -Color Cyan
    Add-Line ('=' * 100) -Color Cyan
    Add-Line (" Компьютер: {0}   Пользователь: {1}   Администратор: {2}   Дата: {3}" -f $env:COMPUTERNAME, $env:USERNAME, $adminText, $now.ToString('dd.MM.yyyy HH:mm:ss'))

    $withItems = @($targets.ToArray() | Where-Object { @($_.Items).Count -gt 0 })
    if ($withItems.Count -eq 0) {
        Add-Line ''
        Add-Line ' В карантине нет файлов для восстановления.' -Color Yellow
        exit 0
    }

    $totalItems = 0
    $totalBytes = [long]0
    foreach ($t in $withItems) {
        $items = @($t.Items)
        $totalItems += $items.Count
        $totalBytes += [long]$t.TotalBytes
        Add-Line ''
        Add-Line ('-' * 100) -Color DarkCyan
        Add-Line (' Карантин: {0}' -f $t.Directory)
        Add-Line ('   Манифест: {0}' -f $t.ManifestPath)
        Add-Line ('   Создан: {0}   Файлов: {1}   Размер: {2}' -f ([string]$t.Data.CreatedAt), (Format-Number $items.Count), (Format-ByteSize $t.TotalBytes))
        $top = @($items | Sort-Object -Property @{ Expression = { [long]$_.SizeBytes }; Descending = $true } | Select-Object -First 10)
        Add-Line '   Крупнейшие файлы:'
        foreach ($it in $top) {
            Add-Line ('     {0,10}  {1}' -f (Format-ByteSize ([long]$it.SizeBytes)), $it.OriginalPath)
        }
        if ($items.Count -gt $top.Count) { Add-Line ('     ... ещё {0} файлов' -f (Format-Number ($items.Count - $top.Count))) }
    }

    Add-Line ''
    Add-Line (' Всего к восстановлению: {0} файлов, {1}' -f (Format-Number $totalItems), (Format-ByteSize $totalBytes))

    if (-not $Apply) {
        Add-Line ''
        Add-Line ' Режим: ПРЕДВАРИТЕЛЬНЫЙ ПРОСМОТР — ничего не изменено.' -Color Yellow
        Add-Line ' Чтобы восстановить файлы, запустите:  Restore-DiskCleanup.cmd -Apply'
        exit 0
    }

    if (-not $Force) {
        Write-Host ''
        $answer = Read-Host ' Введите YES для восстановления (Enter — отмена)'
        if ($null -eq $answer -or $answer.Trim() -notmatch '^(?i:yes|да)$') {
            Write-Host ' Отменено. Ничего не изменено.' -ForegroundColor Yellow
            exit 0
        }
    }

    Write-Host ''
    Write-Host ' Восстановление ...' -ForegroundColor Yellow
    $logRows = New-Object System.Collections.Generic.List[object]
    $restoredFiles = [long]0; $restoredBytes = [long]0
    $conflictFiles = [long]0; $conflictBytes = [long]0
    $missingFiles = [long]0
    $errorFiles = [long]0
    $conflictSamples = New-Object System.Collections.Generic.List[object]
    $missingSamples = New-Object System.Collections.Generic.List[object]
    $nowText = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')

    foreach ($t in $withItems) {
        $remaining = New-Object System.Collections.Generic.List[object]
        $remainingBytes = [long]0
        foreach ($it in @($t.Items)) {
            $orig = [string]$it.OriginalPath
            $quar = [string]$it.QuarantinePath
            $size = [long]$it.SizeBytes
            $ruleId = [string]$it.RuleId
            $action = ''; $status = ''; $msg = ''
            $done = $false
            if (-not [System.IO.File]::Exists($quar)) {
                $missingFiles++
                $action = 'Missing'; $status = 'Skipped'; $msg = 'файл отсутствует в карантине'
                if ($missingSamples.Count -lt 50) { $missingSamples.Add([pscustomobject]@{ Path = $orig; Reason = $msg }) }
                $done = $true
            } elseif ([System.IO.File]::Exists($orig) -or [System.IO.Directory]::Exists($orig)) {
                $conflictFiles++; $conflictBytes += $size
                $action = 'Conflict'; $status = 'Skipped'; $msg = 'исходный путь уже занят'
                if ($conflictSamples.Count -lt 50) { $conflictSamples.Add([pscustomobject]@{ Path = $orig; Reason = $msg }) }
            } else {
                $err = [DiskScanNative]::MoveFileSafe($quar, $orig)
                if ($null -eq $err) {
                    $restoredFiles++; $restoredBytes += $size
                    $action = 'Restore'; $status = 'Ok'; $msg = ''
                    $done = $true
                } else {
                    $errorFiles++
                    $action = 'Error'; $status = 'Failed'; $msg = $err
                    if ($conflictSamples.Count -lt 50) { $conflictSamples.Add([pscustomobject]@{ Path = $orig; Reason = ('ошибка: ' + $err) }) }
                }
            }
            if (-not $done) {
                $remaining.Add([pscustomobject]@{ OriginalPath = $orig; QuarantinePath = $quar; SizeBytes = $size; RuleId = $ruleId })
                $remainingBytes += $size
            }
            $logRows.Add([pscustomobject]@{ Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); Action = $action; RuleId = $ruleId; OriginalPath = $orig; QuarantinePath = $quar; SizeBytes = $size; Status = $status; Message = $msg })
        }

        $fullyRestored = ($remaining.Count -eq 0)
        $newManifest = [pscustomobject]@{
            Version         = 1
            CreatedAt       = $t.Data.CreatedAt
            Computer        = $t.Data.Computer
            User            = $t.Data.User
            Count           = $remaining.Count
            TotalBytes      = [long]$remainingBytes
            Items           = $remaining.ToArray()
            LastRestoreAt   = $nowText
            FullyRestoredAt = if ($fullyRestored) { $nowText } else { $null }
        }
        Write-JsonFile -Path $t.ManifestPath -Object $newManifest -Depth 8
        if ($fullyRestored) {
            try { [void][DiskScanNative]::PruneEmptyDirectories($t.Directory) } catch { }
        }
    }

    Write-Host ''
    Write-Host ' РЕЗУЛЬТАТЫ ВОССТАНОВЛЕНИЯ' -ForegroundColor Cyan
    Add-Line ''
    Add-Line ('=' * 100) -Color Cyan
    Add-Line ' РЕЗУЛЬТАТЫ ВОССТАНОВЛЕНИЯ' -Color Cyan
    Add-Line ('=' * 100) -Color Cyan
    Add-Line (" Восстановлено: {0}, файлов: {1}" -f (Format-ByteSize $restoredBytes), (Format-Number $restoredFiles)) -Color Green
    if ($conflictFiles -gt 0) {
        Add-Line (" Пропущено (исходный путь уже занят): {0}, файлов: {1} — остались в карантине" -f (Format-ByteSize $conflictBytes), (Format-Number $conflictFiles)) -Color Yellow
        $n = 0
        foreach ($s in $conflictSamples) { if ($n -ge 10) { break }; Write-Host ('   {0} — {1}' -f $s.Path, $s.Reason) -ForegroundColor DarkYellow; $lines.Add(('   {0} — {1}' -f $s.Path, $s.Reason)); $n++ }
    }
    if ($missingFiles -gt 0) {
        Add-Line (" Отсутствовало в карантине: {0} файлов (запись удалена из манифеста)" -f (Format-Number $missingFiles)) -Color Yellow
    }
    if ($errorFiles -gt 0) {
        Add-Line (" Ошибок перемещения: {0} файлов — остались в карантине" -f (Format-Number $errorFiles)) -Color Yellow
    }
    if ($restoredFiles -eq 0 -and $conflictFiles -eq 0 -and $errorFiles -eq 0) {
        Add-Line ' Ничего не восстановлено.' -Color Yellow
    }

    if ($logRows.Count -gt 0) {
        if (-not [System.IO.Directory]::Exists($LogDir)) { [void][System.IO.Directory]::CreateDirectory($LogDir) }
        $logTxt = Join-Path $LogDir ("restore-{0}.txt" -f $stamp)
        $logCsv = Join-Path $LogDir ("restore-{0}.csv" -f $stamp)
        Write-TextFile -Path $logTxt -Text (($lines.ToArray() -join "`r`n") + "`r`n") -Bom
        $logRows | Export-Csv -Path $logCsv -NoTypeInformation -Encoding UTF8
        Write-Host ''
        Write-Host (' Журнал: ' + $logTxt) -ForegroundColor Green
        Write-Host (' Журнал: ' + $logCsv) -ForegroundColor Green
    }
    exit 0
} catch {
    Write-Host ('ОШИБКА: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
