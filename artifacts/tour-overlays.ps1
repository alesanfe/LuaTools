Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$sig = '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);'
Add-Type -MemberDefinition $sig -Name FG -Namespace W3
$proc = Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { Write-Output 'no window'; exit 1 }
[W3.FG]::SetForegroundWindow($proc.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 400
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
New-Item -ItemType Directory -Force 'C:\Users\alex0\Documents\Projects\LuaTools\artifacts\pages' | Out-Null
function Shot($name) {
    $bmp = New-Object System.Drawing.Bitmap $vs.Width, $vs.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($vs.Left, $vs.Top, 0, 0, $bmp.Size)
    $bmp.Save("C:\Users\alex0\Documents\Projects\LuaTools\artifacts\pages\$name.png", [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}
# 1) Añadir page — match by partial name (encoding-safe)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)
$items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
foreach ($it in $items) {
    $nm = $it.Current.Name
    if ($nm -match 'adir') {
        $pat = $null
        if ($it.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pat)) { $pat.Select() }
        else { $ip=$null; if ($it.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$ip)) { $ip.Invoke() } }
        Start-Sleep -Milliseconds 2500
        Shot 'Anadir'
        Write-Output "captured Anadir ($nm)"
        break
    }
}
# 2) Command palette Ctrl+K (or Ctrl+Shift+P)
$wshell = New-Object -ComObject WScript.Shell
$wshell.AppActivate($proc.Id) | Out-Null
Start-Sleep -Milliseconds 300
$wshell.SendKeys('^k')
Start-Sleep -Milliseconds 1500
Shot 'CommandPalette'
Write-Output 'captured CommandPalette'
$wshell.SendKeys('{ESC}')
Start-Sleep -Milliseconds 500
# 3) Cheat sheet F1
$wshell.SendKeys('{F1}')
Start-Sleep -Milliseconds 1200
Shot 'CheatSheet'
Write-Output 'captured CheatSheet'
$wshell.SendKeys('{ESC}')
