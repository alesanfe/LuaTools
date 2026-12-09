Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$sig = @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, System.IntPtr e);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h);
'@
Add-Type -MemberDefinition $sig -Name M -Namespace W5
[W5.M]::SetForegroundWindow($proc.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 500
# click window title area to ensure focus (center of title bar ~ y+15)
$wr = $root.Current.BoundingRectangle
[W5.M]::SetCursorPos([int]($wr.X + $wr.Width/2), [int]($wr.Y + 15)) | Out-Null
[W5.M]::mouse_event(0x0002,0,0,0,[System.IntPtr]::Zero); [W5.M]::mouse_event(0x0004,0,0,0,[System.IntPtr]::Zero)
Start-Sleep -Milliseconds 400
# find Notificaciones DataItem and click center
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Notificaciones')
$items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
foreach ($it in $items) {
    if ($it.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') {
        $r = $it.Current.BoundingRectangle
        $cx=[int]($r.X+$r.Width/2); $cy=[int]($r.Y+$r.Height/2)
        Write-Output "click nav at $cx,$cy"
        [W5.M]::SetCursorPos($cx,$cy) | Out-Null
        Start-Sleep -Milliseconds 200
        [W5.M]::mouse_event(0x0002,0,0,0,[System.IntPtr]::Zero)
        Start-Sleep -Milliseconds 60
        [W5.M]::mouse_event(0x0004,0,0,0,[System.IntPtr]::Zero)
        break
    }
}
Start-Sleep -Milliseconds 2500
