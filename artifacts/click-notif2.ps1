Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
# try AutomationId first
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'Nav_Page_Notifications')
$el = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
if ($null -eq $el) {
    # fall back: DataItem named Notificaciones -> find descendant button/listitem
    $cond2 = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Notificaciones')
    $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond2)
    foreach ($it in $items) {
        $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
        # check self and children for invoke/select
        foreach ($cand in @($it)) {
            $ip=$null;$sp=$null
            if ($cand.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$ip)) { $ip.Invoke(); Write-Output "invoked $($cand.Current.ControlType.ProgrammaticName)"; break }
            if ($cand.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$sp)) { $sp.Select(); Write-Output "selected $($cand.Current.ControlType.ProgrammaticName)"; break }
        }
        $ch = $walker.GetFirstChild($it)
        while ($null -ne $ch) {
            $ip=$null;$sp=$null
            if ($ch.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$ip)) { $ip.Invoke(); Write-Output "invoked child $($ch.Current.ControlType.ProgrammaticName) name=$($ch.Current.Name)"; break }
            if ($ch.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$sp)) { $sp.Select(); Write-Output "selected child $($ch.Current.ControlType.ProgrammaticName) name=$($ch.Current.Name)"; break }
            $ch = $walker.GetNextSibling($ch)
        }
    }
} else {
    $ip=$null;$sp=$null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$ip)) { $ip.Invoke(); Write-Output 'invoked by aid' }
    elseif ($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$sp)) { $sp.Select(); Write-Output 'selected by aid' }
}
Start-Sleep -Milliseconds 2500
