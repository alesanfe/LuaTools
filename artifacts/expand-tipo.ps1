Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$cc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox)
$combos = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cc)
foreach ($c in $combos) {
    if ($c.Current.Name -eq 'Tipo') {
        $ep=$null
        $c.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$ep) | Out-Null
        if($ep -and $ep.Current.ExpandCollapseState -ne 'Expanded'){ $ep.Expand() }
        Write-Output "state=$($ep.Current.ExpandCollapseState)"
    }
}
