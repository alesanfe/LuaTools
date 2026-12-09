Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { Write-Output 'no window'; exit 1 }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$wp = $null
if ($root.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$wp)) {
    # maximize instead of resize — simplest way to get max space
    $wp.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Maximized)
    Write-Output 'maximized'
} else { Write-Output 'no window pattern' }
Start-Sleep -Milliseconds 1500
# redump nav items
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
$names = @()
function Collect($el, $depth) {
    if ($null -eq $el -or $depth -gt 40) { return }
    try {
        if ($el.Current.ControlType.ProgrammaticName -eq 'ControlType.DataItem') {
            $nm = $el.Current.Name
            if ($nm -and $nm.Trim().Length -gt 0 -and $nm.Trim().Length -lt 40) { $script:names += $nm.Trim() }
        }
    } catch {}
    $c = $walker.GetFirstChild($el)
    while ($null -ne $c) { Collect $c ($depth+1); $c = $walker.GetNextSibling($c) }
}
Collect $root 0
Write-Output ("items: " + (($names | Select-Object -Unique) -join ' | '))
