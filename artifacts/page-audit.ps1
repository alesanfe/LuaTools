param([int]$WaitMs = 3500)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int f,int x,int y,int d,int e);'
Add-Type -MemberDefinition $sig -Name U32 -Namespace W
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$hwnd = $proc.MainWindowHandle
[W.U32]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 300
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
$wr = $root.Current.BoundingRectangle
Write-Output "window: $([int]$wr.Width)x$([int]$wr.Height) phys @ $([int]$wr.Left),$([int]$wr.Top)"

$navNames = @('Inicio','adir','Gestionar','Depots','Modo','Parches','Plugin','Descargas','Notificaciones','Ajustes')
foreach ($nav in $navNames) {
    $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)))
    $hit = $null
    foreach ($it in $items) {
        $n = $it.Current.Name
        if ($n -notmatch 'ViewModel' -and $n -match $nav) { $hit = $it; break }
    }
    if (-not $hit) { Write-Output "page $nav : nav not found"; continue }
    $b = $hit.Current.BoundingRectangle
    $t0 = Get-Date
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point([int]($b.X+$b.Width/2),[int]($b.Y+$b.Height/2))
    Start-Sleep -Milliseconds 150
    [W.U32]::mouse_event(2,0,0,0,0); Start-Sleep -Milliseconds 50; [W.U32]::mouse_event(4,0,0,0,0)
    # wait until a new page renders: poll for pane content change (wait fixed WaitMs then measure)
    Start-Sleep -Milliseconds $WaitMs
    $elapsed = [int]((Get-Date) - $t0).TotalMilliseconds

    # ScrollViewer extents: does any content exceed its viewport horizontally?
    $svs = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Pane)))
    $report = ""
    foreach ($sv in $svs) {
        try {
            $sp = $sv.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
            $ew = $sp.Current.ExtentWidth; $vw = $sp.Current.ViewportWidth
            $eh = $sp.Current.ExtentHeight; $vh = $sp.Current.ViewportHeight
            if ($ew -gt 0 -and $vw -gt 0 -and $ew -gt $vw + 1) {
                $report += " [H-CLIP extent=${ew} vs view=${vw}]"
            }
        } catch {}
    }
    if (-not $report) { $report = " H-scroll OK" }
    Write-Output ("{0,-14} load~{1}ms{2}" -f $nav, $elapsed, $report)
}
