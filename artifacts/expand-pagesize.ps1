Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$cc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox)
$combos = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cc)
foreach ($c in $combos) {
    if ($c.Current.Name -match 'p.gina|page') {
        $ep=$null
        $c.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ep) | Out-Null
        if($ep){ $ep.Expand(); Write-Output "expanded: $($c.Current.Name)"; Start-Sleep -Milliseconds 1500 }
    }
}
