Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int f,int x,int y,int d,int e);'
Add-Type -MemberDefinition $sig -Name M6 -Namespace W6
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Filtros')
$btns = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
foreach ($b in $btns) {
    $r=$b.Current.BoundingRectangle
    if ($r.Y -gt 150 -and $r.Y -lt 1050) {
        [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point([int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
        Start-Sleep -Milliseconds 300
        [W6.M6]::mouse_event(2,0,0,0,0); Start-Sleep -Milliseconds 60; [W6.M6]::mouse_event(4,0,0,0,0)
        Write-Output "clicked Filtros at $($r.X),$($r.Y)"
        break
    }
}
Start-Sleep -Milliseconds 1500
