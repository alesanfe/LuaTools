$roots = @()
$steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
if (-not $steam) { $steam = 'C:\Program Files (x86)\Steam' }
$roots += $steam
$sp = Join-Path $steam 'steamapps\libraryfolders.vdf'
if (Test-Path $sp) {
    [regex]::Matches((Get-Content $sp -Raw), '"path"\s*"([^"]+)"') | ForEach-Object {
        $roots += ($_.Groups[1].Value -replace '\\\\', '\')
    }
}
$roots = $roots | Sort-Object -Unique
Write-Output "LIBRARIES: $($roots -join ' | ')"
foreach ($r in $roots) {
    $sa = Join-Path $r 'steamapps'
    if (Test-Path $sa) {
        Get-ChildItem $sa -Filter 'appmanifest_*.acf' | ForEach-Object {
            $t = Get-Content $_ -Raw
            $id = [regex]::Match($t, '"appid"\s*"(\d+)"').Groups[1].Value
            $n = [regex]::Match($t, '"name"\s*"([^"]*)"').Groups[1].Value
            Write-Output "$id`t$n"
        }
    }
}
Write-Output '--- luas in stplug-in ---'
$lua = Join-Path $steam 'config\stplug-in'
if (Test-Path $lua) { Get-ChildItem $lua -Filter *.lua | Select-Object -ExpandProperty Name }
