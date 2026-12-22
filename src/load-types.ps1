# Loads the C# types (CallStrip.*). Dot-sourced by the bar itself and by tests/, so the reference list lives in one place.
# Add-Type in Windows PowerShell 5.1 uses a C# 5 compiler: no $"" strings, no ?. and no => members in callstrip.cs.
. (Join-Path $PSScriptRoot 'i18n.ps1')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, WindowsBase, UIAutomationClient, UIAutomationTypes, Accessibility
if (-not ('CallStrip.Bar' -as [type])) {
  $refs = @('System.Windows.Forms', 'System.Drawing',
    [Windows.Automation.AutomationElement].Assembly.Location, [Windows.Automation.ControlType].Assembly.Location,
    [System.Windows.Rect].Assembly.Location, [Accessibility.IAccessible].Assembly.Location)
  Add-Type -Path (Join-Path $PSScriptRoot 'callstrip.cs') -ReferencedAssemblies $refs
}
[CallStrip.Lang]::Zh = $CallStripZh
