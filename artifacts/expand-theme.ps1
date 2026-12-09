Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$cc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox)
$combos = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cc)
$c = $combos.Item(1)  # Apariencia
Write-Output "combo: $($c.Current.Name)"
$ep=$null
$c.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ep) | Out-Null
if($ep){ $ep.Expand(); Start-Sleep -Milliseconds 1500 }
# find the popup list items
$ic = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
$items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $ic)
foreach ($li in $items) {
    $r=$li.Current.BoundingRectangle
    if ($r.Y -gt 800 -and $r.Y -lt 1200) { Write-Output "item '$($li.Current.Name)' rect $($r.X),$($r.Y) $($r.Width)x$($r.Height)" }
}
