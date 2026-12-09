Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$proc = Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { Write-Output 'no window'; exit 1 }
$wshell = New-Object -ComObject WScript.Shell
$ok = $wshell.AppActivate('LuaTools')
Write-Output "AppActivate: $ok"
Start-Sleep -Milliseconds 800
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
function Shot($name) {
    $bmp = New-Object System.Drawing.Bitmap $vs.Width, $vs.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($vs.Left, $vs.Top, 0, 0, $bmp.Size)
    $bmp.Save("C:\Users\alex0\Documents\Projects\LuaTools\artifacts\pages\$name.png", [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}
$wshell.SendKeys('^k')
Start-Sleep -Milliseconds 2000
Shot 'Palette2'
Write-Output 'shot Palette2'
$wshell.SendKeys('{ESC}')
Start-Sleep -Milliseconds 800
$wshell.SendKeys('{F1}')
Start-Sleep -Milliseconds 1500
Shot 'CheatSheet2'
Write-Output 'shot CheatSheet2'
$wshell.SendKeys('{ESC}')
