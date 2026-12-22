# Interface language: Chinese on a Chinese Windows, English everywhere else.
# Set the environment variable CALLSTRIP_LANG to "en" or "zh" to override. Usage: T 'English' '中文'
# Get-UICulture is not used: Windows PowerShell falls back to en-US when the console code page is UTF-8, so it changes between runs.
$CallStripZh = if ($env:CALLSTRIP_LANG) { $env:CALLSTRIP_LANG -like 'zh*' } else {
  $ui = @((Get-ItemProperty 'HKCU:\Control Panel\Desktop' -Name PreferredUILanguages -ErrorAction SilentlyContinue).PreferredUILanguages)[0]
  if (-not $ui) { $ui = [Globalization.CultureInfo]::InstalledUICulture.Name }
  $ui -like 'zh*'
}
function T([string]$en, [string]$zh) { if ($CallStripZh) { $zh } else { $en } }
