#requires -Version 5.1
<#
    Start-DiskAnalyzer.ps1 — интерактивное меню DiskAnalyzer.
    Запускается двойным щелчком по Start-DiskAnalyzer.cmd.
#>
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DiskAnalyzerToolkit.ps1')

$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
if (-not (Test-Path -LiteralPath $ps)) { $ps = 'powershell.exe' }

function Invoke-ChildScript {
    param([string]$ScriptName, [string[]]$ScriptArgs = @())
    $path = Join-Path $PSScriptRoot $ScriptName
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $path) + $ScriptArgs
    & $ps @argList
}

function Test-IsAdminLocal {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $pr = New-Object Security.Principal.WindowsPrincipal($id)
    return $pr.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-SystemDriveLine {
    try {
        $sys = ($env:SystemDrive + '\')
        foreach ($v in @(Get-DriveSpaceInfo)) {
            if ($v.Root -eq $sys) {
                return ('{0} — свободно {1} из {2} ({3:0.0}%)' -f $v.Name, (Format-ByteSize $v.FreeBytes), (Format-ByteSize $v.TotalBytes), $v.FreePercent)
            }
        }
    } catch { }
    return ''
}

$reportsDir = Join-Path $PSScriptRoot 'Reports'
$backupsDir = Join-Path $PSScriptRoot 'Backups'
$logsDir = Join-Path $PSScriptRoot 'Logs'

while ($true) {
    Clear-Host
    Write-Host '====================================================================' -ForegroundColor Cyan
    Write-Host '  DiskAnalyzer - анализ диска по размеру и очистка лишних файлов' -ForegroundColor Cyan
    Write-Host '====================================================================' -ForegroundColor Cyan
    Write-Host ("  Компьютер: {0}   Пользователь: {1}   Администратор: {2}" -f $env:COMPUTERNAME, $env:USERNAME, (Test-IsAdminLocal))
    $sysLine = Get-SystemDriveLine
    if ($sysLine) { Write-Host ("  Системный диск: {0}" -f $sysLine) }
    Write-Host ''
    Write-Host '  Анализ (только чтение, ничего не изменяется):'
    Write-Host '    1. Анализ системного диска (обычно C:), отчёт в Reports\  [может занять несколько минут]'
    Write-Host '    2. Анализ выбранного диска или каталога'
    Write-Host '    3. Анализ всех локальных дисков'
    Write-Host ''
    Write-Host '  Графическое приложение (отдельное окно):'
    Write-Host '    A. Открыть DiskAnalyzer.exe — анализ, открытие папок, удаление по одной и пакетно'
    Write-Host ''
    Write-Host '  Очистка:'
    Write-Host '    4. План безопасной очистки (без удаления)'
    Write-Host '    5. План очистки с осторожными категориями (без удаления)'
    Write-Host '    6. Безопасная очистка: временные файлы, кэш (с подтверждением)'
    Write-Host '    7. Очистка + осторожные категории (осторожные файлы — в карантин)'
    Write-Host '    8. Восстановить файлы из карантина'
    Write-Host ''
    Write-Host '    9. Открыть папку отчётов'
    Write-Host '    0. Выход'
    Write-Host ''
    $choice = [string](Read-Host '  Выберите пункт')

    switch ($choice.Trim()) {
        '1' {
            Write-Host ''
            Invoke-ChildScript -ScriptName 'Invoke-DiskAnalyze.ps1'
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        '2' {
            Write-Host ''
            $target = [string](Read-Host '  Введите путь к диску или каталогу (например, D:\ или C:\Users)')
            if ([string]::IsNullOrWhiteSpace($target)) {
                Write-Host '  Путь не указан.' -ForegroundColor Yellow
            } else {
                Write-Host ''
                Invoke-ChildScript -ScriptName 'Invoke-DiskAnalyze.ps1' -ScriptArgs @('-Path', $target.Trim().Trim('"'))
            }
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        '3' {
            Write-Host ''
            Invoke-ChildScript -ScriptName 'Invoke-DiskAnalyze.ps1' -ScriptArgs @('-AllDrives')
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        '4' {
            Write-Host ''
            Invoke-ChildScript -ScriptName 'Invoke-DiskCleanup.ps1'
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        '5' {
            Write-Host ''
            Invoke-ChildScript -ScriptName 'Invoke-DiskCleanup.ps1' -ScriptArgs @('-IncludeCaution')
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        '6' {
            Write-Host ''
            Invoke-ChildScript -ScriptName 'Invoke-DiskCleanup.ps1' -ScriptArgs @('-Apply')
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        '7' {
            Write-Host ''
            Invoke-ChildScript -ScriptName 'Invoke-DiskCleanup.ps1' -ScriptArgs @('-Apply', '-IncludeCaution')
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        '8' {
            Write-Host ''
            Invoke-ChildScript -ScriptName 'Restore-DiskCleanup.ps1' -ScriptArgs @('-Apply')
            Write-Host ''
            Read-Host '  Нажмите Enter для возврата в меню' | Out-Null
        }
        'A' {
            $appExe = Join-Path $PSScriptRoot 'DiskAnalyzer.exe'
            if (Test-Path -LiteralPath $appExe) {
                Start-Process -FilePath $appExe
            } else {
                Write-Host '  DiskAnalyzer.exe не найден (соберите его через App\build.cmd).' -ForegroundColor Yellow
                Start-Sleep -Milliseconds 1200
            }
        }
        '9' {
            if (-not (Test-Path -LiteralPath $reportsDir)) { [void](New-Item -ItemType Directory -Path $reportsDir -Force) }
            Start-Process -FilePath 'explorer.exe' -ArgumentList @($reportsDir)
        }
        '0' { break }
        default {
            Write-Host '  Неизвестный пункт меню.' -ForegroundColor Yellow
            Start-Sleep -Milliseconds 900
        }
    }
    if ($choice.Trim() -eq '0') { break }
}
