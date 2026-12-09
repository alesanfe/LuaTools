Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Notificaciones')
$items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
$target = $null
foreach ($it in $items) {
    if ($it.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') { $target = $it; break }
}
if ($null -eq $target) { Write-Output 'not found'; exit 1 }
$r = $target.Current.BoundingRectangle
$cx = [int]($r.X + $r.Width/2); $cy = [int]($r.Y + $r.Height/2)
Write-Output "clicking $cx,$cy"
$sig = @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, System.IntPtr e);
'@
Add-Type -MemberDefinition $sig -Name M -Namespace W4
[W4.M]::SetCursorPos($cx, $cy) | Out-Null
Start-Sleep -Milliseconds 200
[W4.M]::mouse_event(0x0002, 0, 0, 0, [System.IntPtr]::Zero)  # LEFTDOWN
Start-Sleep -Milliseconds 60
[W4.M]::mouse_event(0x0004, 0, 0, 0, [System.IntPtr]::Zero)  # LEFTUP
Start-Sleep -Milliseconds 2500
