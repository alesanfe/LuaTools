param([string]$AppId = "2272360")
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { Write-Output "no window"; exit }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int f,int x,int y,int d,int e); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);'
Add-Type -MemberDefinition $sig -Name MD -Namespace WD
[WD.MD]::SetForegroundWindow($proc.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 400

function Click-El($el) {
    $r = $el.Current.BoundingRectangle
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point([int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
    Start-Sleep -Milliseconds 250
    [WD.MD]::mouse_event(2,0,0,0,0); Start-Sleep -Milliseconds 60; [WD.MD]::mouse_event(4,0,0,0,0)
}

# 1. Navigate: find a DataItem/Nav item whose name contains 'adir' (Añadir)
$nav = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)))
$clicked = $false
foreach ($it in $nav) { if ($it.Current.Name -match 'adir') { Click-El $it; $clicked=$true; break } }
Write-Output "nav clicked=$clicked"
Start-Sleep -Seconds 2

# 2. Search box: first Edit on page
$edit = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
if ($edit) {
    $vp = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $vp.SetValue($AppId)
    Write-Output "typed appid"
} else { Write-Output "no edit found" }
Start-Sleep -Milliseconds 500

# 3. Press Enter or click search button
$edit.SetFocus()
[System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
Start-Sleep -Seconds 3

# 4. Dump all Text elements to see state
$texts = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
Write-Output "--- page text ---"
foreach ($t in $texts) { $n=$t.Current.Name; if ($n.Trim()) { Write-Output $n } }
