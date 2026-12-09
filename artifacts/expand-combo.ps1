Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$cc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox)
$combos = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cc)
Write-Output "combos: $($combos.Count)"
$i=0
foreach ($c in $combos) {
    $r=$c.Current.BoundingRectangle
    Write-Output "combo$i name='$($c.Current.Name)' rect=$($r.X),$($r.Y) $($r.Width)x$($r.Height)"
    $i++
}
# expand the FIRST combo (likely theme or language)
$c = $combos.Item(0)
$ep=$null
if ($c.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ep)) {
    $ep.Expand()
    Write-Output "expanded combo0"
    Start-Sleep -Milliseconds 1500
    # dump dropdown items
    $ic = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $ic)
    Write-Output "listitems: $($items.Count)"
    foreach ($li in $items) { Write-Output "  item: $($li.Current.Name)" }
} else { Write-Output "no ExpandCollapse pattern" }
