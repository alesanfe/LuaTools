Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Notificaciones')
$items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
$target = $null
foreach ($it in $items) { if ($it.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') { $target = $it; break } }
if ($null -eq $target) { Write-Output 'not found'; exit 1 }
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
function Walk($el, $d) {
    if ($null -eq $el -or $d -gt 8) { return }
    $pats = @()
    foreach ($pn in 'InvokePattern','SelectionItemPattern','TogglePattern','ExpandCollapsePattern','LegacyIAccessiblePattern') {
        $pt = [System.Windows.Automation.AutomationPattern]::Lookup([System.Windows.Automation.AutomationPatternIdentifiers]::$pn)
        $o = $null
        if ($el.TryGetCurrentPattern($pt, [ref]$o)) { $pats += $pn }
    }
    Write-Output ("  " * $d) + "$($el.Current.ControlType.ProgrammaticName) cls=$($el.Current.ClassName) name='$($el.Current.Name)' aid='$($el.Current.AutomationId)' pats=$($pats -join ',')"
    $c = $walker.GetFirstChild($el)
    while ($null -ne $c) { Walk $c ($d+1); $c = $walker.GetNextSibling($c) }
}
Walk $target 0
