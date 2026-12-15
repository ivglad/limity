# Windows 11 interactive smoke test. Run with Limity visible and Start closed.
# powershell.exe -NoProfile -File .\tests\TaskbarStrip.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StripProbe {
    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(System.Drawing.Point point);
}
'@
$element = [System.Windows.Automation.AutomationElement]
$taskbar = $element::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children,
    [System.Windows.Automation.PropertyCondition]::new($element::ClassNameProperty, 'Shell_TrayWnd'))
$descendants = [System.Windows.Automation.TreeScope]::Descendants
$button = $taskbar.FindFirst($descendants,
    [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty, 'StartButton'))
$toggle = $button.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($toggle.Current.ToggleState -ne 'Off') { throw 'Close Start before running this test.' }

$appId = (Get-Process Limity).Id
$strip = $taskbar.FindFirst($descendants,
    [System.Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty, $appId))
if (!$strip) { throw 'Cannot find the quota strip in the taskbar.' }
$bounds = $strip.Current.BoundingRectangle
$point = [System.Drawing.Point]::new($bounds.X + $bounds.Width / 2, $bounds.Y + $bounds.Height / 2)
$handle = [IntPtr]$strip.Current.NativeWindowHandle

function Assert-Strip {
    # A covered window still reports IsWindowVisible=true and its original bounds.
    $hit = [StripProbe]::WindowFromPoint($point)
    if ($hit -ne $handle) { throw "Quota strip covered at $point by HWND $hit (expected $handle)." }
    if (!$bounds.Equals($strip.Current.BoundingRectangle)) { throw 'Quota strip moved.' }
}

Assert-Strip
try {
    foreach ($state in 'On', 'Off', 'On', 'Off') {
        $toggle.Toggle()
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            Assert-Strip
            Start-Sleep -Milliseconds 20
        } while ($timer.ElapsedMilliseconds -lt 1200)
        if ($toggle.Current.ToggleState -ne $state) { throw "Expected Start toggle state: $state" }
    }
} finally {
    if ($toggle.Current.ToggleState -eq 'On') { $toggle.Toggle() }
}
'PASS: quota strip stayed in place and remained clickable.'
