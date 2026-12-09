$wshell = New-Object -ComObject WScript.Shell
$wshell.AppActivate('LuaTools') | Out-Null
Start-Sleep -Milliseconds 600
$wshell.SendKeys('^k')
Start-Sleep -Milliseconds 1800
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bmp = New-Object System.Drawing.Bitmap $vs.Width, $vs.Height
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($vs.Left, $vs.Top, 0, 0, $bmp.Size)
$bmp.Save('C:\Users\alex0\Documents\Projects\LuaTools\artifacts\pages\Palette3.png', [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output 'shot'
