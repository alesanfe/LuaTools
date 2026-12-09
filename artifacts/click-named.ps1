param([Parameter(Mandatory=$true)][string]$Pattern, [int]$WaitMs = 3000, [string]$Shot = "")
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int f,int x,int y,int d,int e);'
Add-Type -MemberDefinition $sig -Name MCN -Namespace WCN
$root.SetFocus(); Start-Sleep -Milliseconds 300
# Match clickable cards of any control type by name, but skip tiny inner elements:
# click the biggest matching element under 900px wide (the card, not the window).
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.Condition]::TrueCondition)
$best = $null
foreach ($el in $all) {
    try {
        $n = $el.Current.Name
        if ($n -match $Pattern) {
            $r = $el.Current.BoundingRectangle
            if ($r.Width -gt 30 -and $r.Width -lt 900 -and $r.Height -gt 20 -and $r.Height -lt 500) {
                if ($best -eq $null -or $r.Width -lt $best.Current.BoundingRectangle.Width) { $best = $el }
            }
        }
    } catch {}
}
if ($best -ne $null) {
    $r = $best.Current.BoundingRectangle
    Write-Output "clicking '$($best.Current.Name)' ($($best.Current.ControlType.ProgrammaticName)) @ $r"
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point([int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
    Start-Sleep -Milliseconds 300
    [WCN.MCN]::mouse_event(2,0,0,0,0); Start-Sleep -Milliseconds 60; [WCN.MCN]::mouse_event(4,0,0,0,0)
} else {
    Write-Output "no element matching '$Pattern'"
}
Start-Sleep -Milliseconds $WaitMs
if ($Shot -ne "") {
    $proc2 = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
    $root2 = [System.Windows.Automation.AutomationElement]::FromHandle($proc2.MainWindowHandle)
    $rr = $root2.Current.BoundingRectangle
    $bmp = New-Object System.Drawing.Bitmap ([int]$rr.Width), ([int]$rr.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen([int]$rr.Left, [int]$rr.Top, 0, 0, $bmp.Size)
    $bmp.Save($Shot)
    $g.Dispose(); $bmp.Dispose()
    Write-Output "saved $Shot"
}
