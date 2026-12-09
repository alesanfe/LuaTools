param([string]$Nav, [string]$Out, [int]$WaitSec = 4)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr h); [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int f,int x,int y,int d,int e);'
Add-Type -MemberDefinition $sig -Name U32 -Namespace W
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$hwnd = $proc.MainWindowHandle
[W.U32]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 300
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
$items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)))
foreach ($it in $items) {
    $n = $it.Current.Name
    if ($n -notmatch 'ViewModel' -and $n -match $Nav) {
        $b = $it.Current.BoundingRectangle
        [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point([int]($b.X+$b.Width/2),[int]($b.Y+$b.Height/2))
        Start-Sleep -Milliseconds 200
        [W.U32]::mouse_event(2,0,0,0,0); Start-Sleep -Milliseconds 60; [W.U32]::mouse_event(4,0,0,0,0)
        break
    }
}
Start-Sleep -Seconds $WaitSec
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
$r = $root.Current.BoundingRectangle
$bmp = New-Object System.Drawing.Bitmap ([int]$r.Width), ([int]$r.Height)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen([int]$r.Left, [int]$r.Top, 0, 0, $bmp.Size)
$bmp.Save($Out)
$g.Dispose(); $bmp.Dispose()
Write-Output "saved $Out"
