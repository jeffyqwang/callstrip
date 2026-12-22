# Installs CallStrip for the current user. No administrator rights needed, no files are copied: it runs from this folder.
#   install.ps1             install and start (run it again after moving the folder or changing the code)
#   install.ps1 -Status     show the task state and the last log lines
#   install.ps1 -Uninstall  stop it and remove the scheduled task
# It registers one scheduled task, \CallStrip\CallStrip, that starts the bar at logon. A second trigger fires every minute
# as a watchdog: it does nothing while the bar is running and brings it back if it is not (killed, or stuck and exited).
param([switch]$Uninstall, [switch]$Status)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
. (Join-Path $PSScriptRoot 'src\i18n.ps1')
$TaskPath = '\CallStrip\'
$TaskName = 'CallStrip'
$Script   = Join-Path $PSScriptRoot 'src\callstrip.ps1'
$Log      = Join-Path $env:USERPROFILE '.config\callstrip\callstrip.log'

function Get-Task { Get-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -ErrorAction SilentlyContinue }
function Stop-Bar {
  $t = Get-Task
  if ($t) { Stop-ScheduledTask -InputObject $t -ErrorAction SilentlyContinue }
  # The powershell child sometimes outlives the task, so look for it by command line too (-Test instances are left alone)
  Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
    Where-Object { $_.CommandLine -like '*\src\callstrip.ps1*' -and $_.CommandLine -notlike '*-Test*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
}

if ($Status) {
  $t = Get-Task
  if (-not $t) { T 'Not installed' '没装' } else { "$(T 'Task state' '任务状态'): $($t.State)" }
  if (Test-Path $Log) { "--- $(T 'last log lines' '最近日志') ---"; Get-Content $Log -Tail 10 -Encoding UTF8 }
  return
}

if ($Uninstall) {
  Stop-Bar
  if (Get-Task) { Unregister-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -Confirm:$false }
  # Unregistering leaves the empty task folder behind
  try { $svc = New-Object -ComObject Schedule.Service; $svc.Connect(); $svc.GetFolder('\').DeleteFolder('CallStrip', 0) } catch { }
  T 'CallStrip is uninstalled. Settings and logs are still in %USERPROFILE%\.config\callstrip' 'CallStrip 已卸载。设置和日志还在 %USERPROFILE%\.config\callstrip'
  return
}

Stop-Bar
$user     = "$env:USERDOMAIN\$env:USERNAME"
$action   = New-ScheduledTaskAction -Execute 'conhost.exe' `
              -Argument "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File `"$Script`""
$logon    = New-ScheduledTaskTrigger -AtLogOn -User $user
$watchdog = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -Priority 5 `
              -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew `
              -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -Action $action -Trigger @($logon, $watchdog) `
  -Settings $settings -Principal $principal -Description 'CallStrip: microphone, camera and speaker state of your Zoom and Google Meet calls in one bar.' -Force | Out-Null
Start-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName
Start-Sleep -Seconds 4
if ((Get-Task).State -ne 'Running') { T "CallStrip was installed but is not running. Check $Log" "已安装，但没有运行起来。看日志：$Log"; exit 1 }
T 'CallStrip is installed and running. Join a Zoom or Google Meet call and it shows up at the top of the screen' 'CallStrip 已安装并启动：开着 Zoom / Meet 会时会出现在屏幕顶部'
