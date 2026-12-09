Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$proc = Get-Process LuaTools -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if (-not $proc) { Write-Output '{"error":"no window"}'; exit 1 }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
$all = New-Object System.Collections.ArrayList
$script:count = 0
function Walk($el, $depth) {
    if ($null -eq $el -or $depth -gt 80) { return }
    $script:count++
    if ($script:count -gt 8000) { return }
    try {
        $ct = $el.Current.ControlType.ProgrammaticName
        $r = $el.Current.BoundingRectangle
        if ($r.Width -gt 0 -and $r.Height -gt 0) {
            [void]$all.Add([pscustomobject]@{
                ct = $ct
                name = $el.Current.Name
                aid = $el.Current.AutomationId
                cls = $el.Current.ClassName
                x = [int]$r.X; y = [int]$r.Y; w = [int]$r.Width; h = [int]$r.Height
            })
        }
    } catch {}
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $child = $walker.GetFirstChild($el)
    while ($null -ne $child) { Walk $child ($depth + 1); $child = $walker.GetNextSibling($child) }
}
Walk $root 0
Add-Type -AssemblyName System.Windows.Forms
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
@{ vsLeft = $vs.Left; vsTop = $vs.Top; count = $script:count; items = $all } | ConvertTo-Json -Depth 4 -Compress | Out-File 'C:\Users\alex0\Documents\Projects\LuaTools\artifacts\uia-tree.json' -Encoding utf8
Write-Output "dumped $($all.Count) elements (visited $($script:count)), vs=$($vs.Left),$($vs.Top)"
