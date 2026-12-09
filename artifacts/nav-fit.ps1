param([int]$W = 1080, [int]$H = 720)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName PresentationFramework
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetWindowPos(System.IntPtr h, System.IntPtr i, int x, int y, int cx, int cy, uint f); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c);'
Add-Type -MemberDefinition $sig -Name U32 -Namespace W
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$hwnd = $proc.MainWindowHandle
[W.U32]::ShowWindow($hwnd, 9) | Out-Null
[W.U32]::SetForegroundWindow($hwnd) | Out-Null
[W.U32]::SetWindowPos($hwnd, [System.IntPtr]::Zero, 60, 30, $W, $H, 0x0040) | Out-Null
Start-Sleep -Milliseconds 900

$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
$wr = $root.Current.BoundingRectangle
Write-Output "window: $([int]$wr.Width)x$([int]$wr.Height) @ $([int]$wr.Left),$([int]$wr.Top)  screen=$([System.Windows.SystemParameters]::PrimaryScreenHeight)h"

$items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)))
foreach ($it in $items) {
    $n = $it.Current.Name
    if ($n -match 'ViewModel') { continue }   # skip content tiles, nav items only
    $b = $it.Current.BoundingRectangle
    $visible = ($b.Bottom -le $wr.Bottom -and $b.Top -ge $wr.Top -and $b.Width -gt 0 -and $b.Left -lt $wr.Right)
    $tag = if ($visible) { "OK " } else { "CORTADO" }
    Write-Output ("{0,-8} {1,-28} y=[{2,4}..{3,4}] x=[{4,4}..{5,4}]" -f $tag, $n, [int]$b.Top, [int]$b.Bottom, [int]$b.Left, [int]$b.Right)
}
Write-Output ("(window bottom=" + [int]$wr.Bottom + " right=" + [int]$wr.Right + ")")
