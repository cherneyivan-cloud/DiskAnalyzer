#requires -Version 5.1
<#
.SYNOPSIS
    Очистка диска от лишних файлов по правилам DiskAnalyzer.

.DESCRIPTION
    Без -Apply скрипт только строит и показывает подробный план: какие файлы
    и в каких объёмах будут удалены или перемещены в карантин. Диск не изменяется.

    С -Apply выполняется очистка:
      * безопасные правила (временные файлы, кэши, дампы, старые журналы)
        удаляются без возможности восстановления;
      * осторожные правила (например, старые файлы в «Загрузки») по умолчанию
        не выбираются; с -IncludeCaution они перемещаются в карантин
        (Backups\quarantine-<дата>\) с возможностью восстановления;
        кэш обновлений Windows удаляется, для него нужны права администратора);
      * правила «только вручную» (корзина, Windows.old, hiberfil.sys, pagefile.sys)
        никогда не изменяются, а только показываются в отчёте.

    Перед выполнением запрашивается подтверждение (YES). Флаг -Force отключает
    вопрос — используйте его только в осознанных сценариях/автоматизации.

.PARAMETER Apply
    Выполнить очистку. Без этого флага — только план.

.PARAMETER IncludeCaution
    Включить осторожные правила (кроме безопасных). Осторожные файлы
    перемещаются в карантин; кэш обновлений Windows удаляется (нужен админ).

.PARAMETER Rule
    Явно выбрать правила по идентификатору (через запятую или несколько раз).
    Список идентификаторов: user-temp, windows-temp, crash-dumps, thumbnails,
    browser-cache, gpu-caches, dev-caches, windows-logs, inetcache,
    downloads-old, windows-update-cache. Явный выбор осторожного правила
    равносилен согласию на его выполнение (подтверждение всё равно спросится).

.PARAMETER Force
    Не спрашивать подтверждение при -Apply.

.PARAMETER TempAgeDays
    Удалять временные файлы старше указанного числа дней (по умолчанию 1).

.PARAMETER DownloadsAgeDays
    Возраст файлов верхнего уровня в «Загрузки» для правила downloads-old (30).

.PARAMETER LogAgeDays
    Возраст журналов в %SystemRoot%\Logs для правила windows-logs (30).

.PARAMETER InetCacheAgeDays
    Возраст файлов кэша WinINet для правила inetcache (1).

.PARAMETER ReportDir
    Каталог для планов очистки (по умолчанию Reports рядом со скриптом).

.PARAMETER BackupDir
    Каталог для карантина (по умолчанию Backups рядом со скриптом).

.PARAMETER LogDir
    Каталог для журналов очистки (по умолчанию Logs рядом со скриптом).

.PARAMETER NoReport
    Не сохранять план очистки в Reports (при режиме без -Apply).

.PARAMETER HideItems
    В подробном плане не показывать списки крупнейших файлов.

.EXAMPLE
    .\Invoke-DiskCleanup.ps1
    Показать план очистки (безопасные правила), ничего не менять.

.EXAMPLE
    .\Invoke-DiskCleanup.ps1 -Apply
    Удалить безопасные временные и кэш-файлы (с подтверждением).

.EXAMPLE
    .\Invoke-DiskCleanup.ps1 -Apply -IncludeCaution
    Безопасные файлы удалить, осторожные (старые файлы «Загрузки») — в карантин.

.EXAMPLE
    .\Invoke-DiskCleanup.ps1 -Apply -Rule downloads-old
    Переместить в карантин только старые файлы из «Загрузки».
#>
[CmdletBinding()]
param(
    [switch]$Apply,
    [switch]$IncludeCaution,
    [string[]]$Rule = @(),
    [switch]$Force,
    [ValidateRange(0, 365)]
    [int]$TempAgeDays = 1,
    [ValidateRange(1, 3650)]
    [int]$DownloadsAgeDays = 30,
    [ValidateRange(1, 3650)]
    [int]$LogAgeDays = 30,
    [ValidateRange(0, 365)]
    [int]$InetCacheAgeDays = 1,
    [string]$ReportDir = '',
    [string]$BackupDir = '',
    [string]$LogDir = '',
    [switch]$NoReport,
    [switch]$HideItems
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DiskAnalyzerToolkit.ps1')

# Правила можно перечислять массивом (из PowerShell), несколько раз через -Rule
# или одной строкой через запятую/точку с запятой (удобно для .cmd-обёртки).
if ($Rule.Count -gt 0) {
    $Rule = @($Rule | ForEach-Object { ([string]$_ -split '[,;]') } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
}

if (-not $ReportDir) { $ReportDir = Join-Path $PSScriptRoot 'Reports' }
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

try {
    $allRules = @(Get-DefaultCleanupRules -TempAgeDays $TempAgeDays -DownloadsAgeDays $DownloadsAgeDays -LogAgeDays $LogAgeDays -InetCacheAgeDays $InetCacheAgeDays)
    $knownIds = @($allRules | ForEach-Object { $_.Id })
    $unknown = @($Rule | Where-Object { $knownIds -notcontains $_ })
    if ($unknown.Count -gt 0) {
        Write-Host ('ОШИБКА: неизвестные правила: {0}' -f ($unknown -join ', ')) -ForegroundColor Red
        Write-Host ('Доступные правила: {0}' -f ($knownIds -join ', ')) -ForegroundColor Yellow
        exit 1
    }

    $explicit = $false
    if ($Rule.Count -gt 0) {
        $manualSelected = @($allRules | Where-Object { ($Rule -contains $_.Id) -and $_.Category -eq 'Manual' } | ForEach-Object { $_.Id })
        $selectedIds = @($allRules | Where-Object { ($Rule -contains $_.Id) -and $_.Category -ne 'Manual' } | ForEach-Object { $_.Id })
        if ($selectedIds.Count -eq 0) {
            Write-Host ('ОШИБКА: правила {0} относятся к категории «только вручную» и не удаляются автоматически.' -f ($manualSelected -join ', ')) -ForegroundColor Red
            exit 1
        }
        if ($manualSelected.Count -gt 0) {
            Write-Host ('Примечание: правила {0} относятся к категории «только вручную» и пропущены.' -f ($manualSelected -join ', ')) -ForegroundColor Yellow
        }
        $explicit = $true
    } else {
        $selectedIds = @($allRules | Where-Object { $_.Category -eq 'Safe' -or ($IncludeCaution -and $_.Category -eq 'Caution') } | ForEach-Object { $_.Id })
    }
    $selectedRules = @($allRules | Where-Object { $selectedIds -contains $_.Id })
    if ($selectedRules.Count -eq 0) { throw 'Не выбрано ни одного правила очистки.' }

    $modeText = if ($Apply) { 'ВЫПОЛНЕНИЕ ОЧИСТКИ' } else { 'ПЛАН ОЧИСТКИ (ПРОСМОТР)' }
    Add-Line ('=' * 100) -Color Cyan
    Add-Line (' ОЧИСТКА ДИСКА ОТ ЛИШНИХ ФАЙЛОВ — ' + $modeText) -Color Cyan
    Add-Line ('=' * 100) -Color Cyan
    Add-Line (" Компьютер: {0}   Пользователь: {1}   Администратор: {2}   Дата: {3}" -f $env:COMPUTERNAME, $env:USERNAME, $adminText, $now.ToString('dd.MM.yyyy HH:mm:ss'))
    $safeCount = @($selectedRules | Where-Object { $_.Category -eq 'Safe' }).Count
    $cautionCount = @($selectedRules | Where-Object { $_.Category -eq 'Caution' }).Count
    Add-Line (" Правил выбрано: {0} (безопасных: {1}, осторожных: {2}): {3}" -f $selectedRules.Count, $safeCount, $cautionCount, (($selectedRules | ForEach-Object { $_.Id }) -join ', '))
    Add-Line ' Правила «только вручную» (корзина, Windows.old и т.п.) не удаляются; для них см. отчёт анализа.'

    Write-Host ' Построение плана ...' -NoNewline -ForegroundColor Yellow
    $plan = Get-CleanupPlan -Rules $selectedRules -CollectItems -SampleSize 10
    Write-Host ' готово' -ForegroundColor Green

    foreach ($l in (Format-CleanupPlanLines -Plan $plan -Detailed -TopItems 10 -HideItems:$HideItems)) { Add-Line $l }

    # Что будет сделано
    $actionGroups = @($plan.Groups | Where-Object { $_.Category -ne 'Manual' -and $_.FileCount -gt 0 })
    $toDeleteBytes = [long]0; $toDeleteFiles = [long]0
    $toQuarBytes = [long]0; $toQuarFiles = [long]0
    $adminBlocked = New-Object System.Collections.Generic.List[object]
    foreach ($g in $actionGroups) {
        if ($g.NeedsAdmin -and -not $isAdmin) { $adminBlocked.Add($g); continue }
        if ($g.Action -eq 'Quarantine') { $toQuarBytes += [long]$g.TotalBytes; $toQuarFiles += [long]$g.FileCount }
        else { $toDeleteBytes += [long]$g.TotalBytes; $toDeleteFiles += [long]$g.FileCount }
    }

    Add-Line ''
    if ($adminBlocked.Count -gt 0) {
        Add-Line (" Внимание: правила {0} требуют прав администратора и будут пропущены. Запустите скрипт из консоли от имени администратора." -f (($adminBlocked | ForEach-Object { $_.Id }) -join ', ')) -Color Yellow
    }

    if (-not $Apply) {
        if ($actionGroups.Count -eq 0) {
            Add-Line ' Нет файлов, которые можно очистить автоматически выбранными правилами.' -Color Yellow
        }
        Add-Line ''
        Add-Line ' Режим: ПРЕДВАРИТЕЛЬНЫЙ ПРОСМОТР — ничего не изменено.' -Color Yellow
        Add-Line ' Чтобы выполнить очистку, запустите:  Clean-Disk.cmd -Apply'
        if (-not $IncludeCaution -and -not $explicit) {
            Add-Line ' Осторожные категории (например, старые файлы в «Загрузки») в план не входят:  Clean-Disk.cmd -IncludeCaution'
        }
        Add-Line ' Интерактивное меню:  Start-DiskAnalyzer.cmd  (или disk-menu)'
        if (-not $NoReport) {
            $planPath = Join-Path $ReportDir ("cleanup-plan-{0}.txt" -f $stamp)
            Write-TextFile -Path $planPath -Text (($lines.ToArray() -join "`r`n") + "`r`n") -Bom
            Write-Host ''
            Write-Host (' План сохранён: ' + $planPath) -ForegroundColor Green
        }
        exit 0
    }

    if ($toDeleteFiles + $toQuarFiles -eq 0) {
        if ($adminBlocked.Count -gt 0) {
            Add-Line ' Все выбранные файлы относятся к правилам, требующим прав администратора. Ничего не изменено.' -Color Yellow
        } else {
            Add-Line ' Нет файлов для очистки. Ничего не изменено.' -Color Yellow
        }
        exit 0
    }

    Add-Line (" Будет удалено: {0} ({1} файлов)" -f (Format-ByteSize $toDeleteBytes), (Format-Number $toDeleteFiles))
    if ($toQuarFiles -gt 0) {
        Add-Line (" Будет перемещено в карантин: {0} ({1} файлов)" -f (Format-ByteSize $toQuarBytes), (Format-Number $toQuarFiles))
    }

    if (-not $Force) {
        Write-Host ''
        $answer = Read-Host ' Введите YES для продолжения (Enter — отмена)'
        if ($null -eq $answer -or $answer.Trim() -notmatch '^(?i:yes|да)$') {
            Write-Host ' Отменено. Ничего не изменено.' -ForegroundColor Yellow
            exit 0
        }
    }

    Write-Host ''
    Write-Host ' Очистка ...' -ForegroundColor Yellow
    $result = Invoke-CleanupApply -Plan $plan -BackupRoot $BackupDir -LogDir $LogDir

    Write-Host ''
    Write-Host ' РЕЗУЛЬТАТЫ ОЧИСТКИ' -ForegroundColor Cyan
    Add-Line ''
    Add-Line ('=' * 100) -Color Cyan
    Add-Line ' РЕЗУЛЬТАТЫ ОЧИСТКИ' -Color Cyan
    Add-Line ('=' * 100) -Color Cyan
    Add-Line (" Удалено: {0}, файлов: {1}" -f (Format-ByteSize $result.DeletedBytes), (Format-Number $result.DeletedFiles)) -Color Green
    if ($result.QuarantineFiles -gt 0) {
        Add-Line (" Перемещено в карантин: {0}, файлов: {1}" -f (Format-ByteSize $result.QuarantineBytes), (Format-Number $result.QuarantineFiles))
        Add-Line ('   Карантин: ' + $result.QuarantineDir)
        Add-Line '   Восстановление:  Restore-DiskCleanup.cmd -Apply   (или disk-restore -Apply)'
        Add-Line '   Карантин занимает место на диске; после проверки его можно удалить вручную.'
    }
    if ($result.PrunedDirs -gt 0) {
        Add-Line (" Удалено пустых каталогов: {0}" -f (Format-Number $result.PrunedDirs))
    }
    if ($result.SkippedFiles -gt 0) {
        Add-Line (" Пропущено: {0} файлов, {1} (заняты, нет прав или ошибка)" -f (Format-Number $result.SkippedFiles), (Format-ByteSize $result.SkippedBytes)) -Color Yellow
        $n = 0
        foreach ($s in $result.Skipped) {
            if ($n -ge 10) { break }
            Write-Host ('   {0} — {1}' -f $s.Path, $s.Reason) -ForegroundColor DarkYellow
            $lines.Add(('   {0} — {1}' -f $s.Path, $s.Reason))
            $n++
        }
        if ($result.SkippedFiles -gt $n) { Add-Line ('   ... ещё {0} (см. журнал)' -f (Format-Number ($result.SkippedFiles - $n))) }
    }

    Add-Line ''
    Add-Line ' По правилам:'
    foreach ($rr in $result.RuleResults) {
        $parts = @()
        if ($rr.DeletedFiles -gt 0) { $parts += ('удалено {0} ({1} ф.)' -f (Format-ByteSize $rr.DeletedBytes), (Format-Number $rr.DeletedFiles)) }
        if ($rr.QuarantineFiles -gt 0) { $parts += ('в карантин {0} ({1} ф.)' -f (Format-ByteSize $rr.QuarantineBytes), (Format-Number $rr.QuarantineFiles)) }
        if ($rr.SkippedFiles -gt 0) {
            $why = if ($rr.Note) { ' — ' + $rr.Note } else { '' }
            $parts += ('пропущено {0} ({1} ф.){2}' -f (Format-ByteSize $rr.SkippedBytes), (Format-Number $rr.SkippedFiles), $why)
        }
        Add-Line ('   {0,-22} {1}' -f $rr.Id, ($parts -join '; '))
    }

    # Журнал: текстовая сводка + CSV с построчными операциями
    $logTxt = Join-Path $LogDir ("cleanup-{0}.txt" -f $result.Stamp)
    if (-not [System.IO.Directory]::Exists($LogDir)) { [void][System.IO.Directory]::CreateDirectory($LogDir) }
    Write-TextFile -Path $logTxt -Text (($lines.ToArray() -join "`r`n") + "`r`n") -Bom
    Write-Host ''
    Write-Host (' Журнал: ' + $logTxt) -ForegroundColor Green
    if ($result.LogCsv) { Write-Host (' Журнал: ' + $result.LogCsv) -ForegroundColor Green }
    exit 0
} catch {
    Write-Host ('ОШИБКА: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
