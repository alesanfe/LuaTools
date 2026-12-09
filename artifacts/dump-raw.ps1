Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
$found = @()
function Walk($el, $depth) {
    if ($null -eq $el -or $depth -gt 60) { return }
    try {
        $ct = $el.Current.ControlType.ProgrammaticName
        $nm = $el.Current.Name
        $cls = $el.Current.ClassName
        if ($cls -match 'NavigationView' -or $nm -match 'otif|Ajustes|Descargas|Steam') {
            $r = $el.Current.BoundingRectangle
            $script:found += "[$ct] cls=$cls name='$nm' rect=$($r.X),$($r.Y) $($r.Width)x$($r.Height) offscreen=$($r.IsOffscreen)"
        }
    } catch {}
    $c = $walker.GetFirstChild($el)
    while ($null -ne $c) { Walk $c ($depth+1); $c = $walker.GetNextSibling($c) }
}
Walk $root 0
$found | ForEach-Object { Write-Output $_ }
Write-Output "total matches: $($found.Count)"
