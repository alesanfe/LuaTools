param([int]$W = 1075, [int]$H = 700, [int]$WaitSec = 4)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetWindowPos(System.IntPtr h, System.IntPtr i, int x, int y, int cx, int cy, uint f); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int f,int x,int y,int d,int e);'
Add-Type -MemberDefinition $sig -Name U32 -Namespace W
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$hwnd = $proc.MainWindowHandle
[W.U32]::ShowWindow($hwnd, 9) | Out-Null
[W.U32]::SetForegroundWindow($hwnd) | Out-Null
[W.U32]::SetWindowPos($hwnd, [System.IntPtr]::Zero, 40, 20, $W, $H, 0x0040) | Out-Null
Start-Sleep -Milliseconds 800
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
$wr = $root.Current.BoundingRectangle
Write-Output "window: $([int]$wr.Width)x$([int]$wr.Height) @ $([int]$wr.Left),$([int]$wr.Top)"

$navNames = @('adir','Gestionar','Depots','Modo','Parches','Plugin','Descargas','Notificaciones','Ajustes','Inicio')
foreach ($nav in $navNames) {
    $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)))
    $hit = $null
    foreach ($it in $items) {
        $n = $it.Current.Name
        if ($n -notmatch 'ViewModel' -and $n -match $nav) { $hit = $it; break }
    }
    if (-not $hit) { Write-Output "page $nav : nav item not found"; continue }
    $b = $hit.Current.BoundingRectangle
    if ($b.Bottom -gt $wr.Bottom -or $b.Width -eq 0) { Write-Output "page $nav : NAV ITEM CORTADO y=$([int]$b.Top)..$([int]$b.Bottom) vs bottom=$([int]$wr.Bottom)"; continue }
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point([int]($b.X+$b.Width/2),[int]($b.Y+$b.Height/2))
    Start-Sleep -Milliseconds 200
    [W.U32]::mouse_event(2,0,0,0,0); Start-Sleep -Milliseconds 60; [W.U32]::mouse_event(4,0,0,0,0)
    Start-Sleep -Seconds $WaitSec

    # Measure overflow: rightmost element edge vs window right edge (exclude nav rail x<330)
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $maxRight = 0; $worst = ""
    foreach ($el in $all) {
        try {
            $bb = $el.Current.BoundingRectangle
            if ($bb.Width -gt 0 -and $bb.Left -gt 330 -and $bb.Left -lt $wr.Right + 400 -and $bb.Right -gt $maxRight -and $bb.Right -lt 5000) {
                $maxRight = $bb.Right; $worst = "$($el.Current.ControlType.ProgrammaticName) '$($el.Current.Name)'"
            }
        } catch {}
    }
    $over = [int]($maxRight - $wr.Right)
    $verdict = if ($over -gt 2) { "CLIPS ${over}px" } else { "OK" }
    Write-Output ("{0,-16} {1} (maxRight={2} winRight={3} worst={4})" -f $nav, $verdict, [int]$maxRight, [int]$wr.Right, $worst)
}
