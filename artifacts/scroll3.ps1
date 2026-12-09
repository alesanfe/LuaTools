Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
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
$sp=$null; $sv.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern,[ref]$sp)
$SA=[System.Windows.Automation.ScrollAmount]
$sp.Scroll($SA::NoAmount,$SA::LargeDecrement); Start-Sleep -Milliseconds 900
$sp.Scroll($SA::NoAmount,$SA::SmallDecrement); Start-Sleep -Milliseconds 700
$sp.Scroll($SA::NoAmount,$SA::SmallDecrement); Start-Sleep -Milliseconds 700
Write-Output "pct=$($sp.Current.VerticalScrollPercent)"
