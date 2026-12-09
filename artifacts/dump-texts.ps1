param([string]$OutFile = "C:\Users\alex0\Documents\Projects\LuaTools\artifacts\uia-text.json")
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
$items = @()
foreach ($el in $all) {
    $ct = $el.Current.ControlType.ProgrammaticName
    if ($ct -ne 'ControlType.Text' -and $ct -ne 'ControlType.Edit' -and $ct -ne 'ControlType.Hyperlink') { continue }
    $r = $el.Current.BoundingRectangle
    if ($r.IsEmpty) { continue }
    $items += [pscustomobject]@{
        name = $el.Current.Name
        type = $ct
        x = [int]$r.X; y = [int]$r.Y; w = [int]$r.Width; h = [int]$r.Height
        aid = $el.Current.AutomationId
    }
}
$items | ConvertTo-Json -Depth 3 | Out-File -Encoding utf8 $OutFile
Write-Output "dumped $($items.Count) text-ish elements"
