Add-Type -AssemblyName System.Windows.Forms
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(int f,int x,int y,int d,int e);'
Add-Type -MemberDefinition $sig -Name MR -Namespace WR
# right-click at screen coords passed as args (virtual screen coords)
$x=[int]$args[0]; $y=[int]$args[1]
[System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point($x,$y)
Start-Sleep -Milliseconds 300
[WR.MR]::mouse_event(0x204,0,0,0,0); Start-Sleep -Milliseconds 60; [WR.MR]::mouse_event(0x205,0,0,0,0)
Write-Output "right-clicked $x,$y"
