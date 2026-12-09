Add-Type -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool MoveWindow(System.IntPtr h,int x,int y,int w,int ht,bool r);' -Name MVX -Namespace W47
$h=(Get-Process LuaTools|?{$_.MainWindowHandle -ne 0}|select -First 1).MainWindowHandle
[W47.MVX]::MoveWindow($h,-1700,20,820,860,$true)|Out-Null
Start-Sleep -Milliseconds 800
Add-Type -AssemblyName UIAutomationClient; Add-Type -AssemblyName UIAutomationTypes
$r=[System.Windows.Automation.AutomationElement]::FromHandle($h)
$wrc=$r.Current.BoundingRectangle
Write-Output ("window: "+$wrc)
$all=$r.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
$hits=@()
foreach($e in $all){ $rc=$e.Current.BoundingRectangle
  if($rc.Right -gt $wrc.Right -and $rc.Right -lt 50000 -and $rc.Width -gt 0 -and $rc.Height -gt 0){ $nm=$e.Current.Name; if($nm.Length -gt 25){$nm=$nm.Substring(0,25)}; $hits+=($e.Current.ControlType.ProgrammaticName+"|"+$nm+"|R="+$rc.Right+"|W="+$rc.Width) } }
Write-Output ("overflow="+$hits.Count)
$hits | Select-Object -First 12 | ForEach-Object { Write-Output $_ }
