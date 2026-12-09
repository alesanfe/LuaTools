Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
# find ScrollBar/ScrollViewer with ScrollPattern
$sc = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ScrollBar)
$bars = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $sc)
Write-Output "scrollbars: $($bars.Count)"
foreach ($b in $bars) {
    $sp=$null
    if ($b.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern,[ref]$sp)) {
        Write-Output "bar $($b.Current.Name) range=$($sp.Current.VerticallyScrollable) v=$($sp.Current.VerticalScrollPercent)"
    }
}
# try ScrollPattern on any element
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
function FindScroll($el,$depth){
  if($depth -gt 40){return $null}
  $sp=$null
  try { if($el.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern,[ref]$sp)){ if($sp.Current.VerticallyScrollable){ return $el } } } catch {}
  $c=$walker.GetFirstChild($el)
  while($null -ne $c){ $r=FindScroll $c ($depth+1); if($r){return $r}; $c=$walker.GetNextSibling($c) }
  return $null
}
$sv = FindScroll $root 0
if($sv){
  $sp=$null; $sv.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern,[ref]$sp)
  Write-Output "scrollviewer found, scrollable=$($sp.Current.VerticallyScrollable) pct=$($sp.Current.VerticalScrollPercent)"
  $sp.Scroll([System.Windows.Automation.ScrollAmount]::LargeIncrement)
  Start-Sleep -Milliseconds 1200
  $sp.Scroll([System.Windows.Automation.ScrollAmount]::LargeIncrement)
  Start-Sleep -Milliseconds 1200
  Write-Output "now pct=$($sp.Current.VerticalScrollPercent)"
} else { Write-Output 'no scrollviewer' }
