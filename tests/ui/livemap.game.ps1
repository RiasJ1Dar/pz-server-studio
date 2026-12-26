# A stand-in for a server with the LiveMap mods, for livemap.js: writes what the mod writes and answers what it answers.
# An item "Host.<op>" given to a player becomes a request from the admin tablet, so the test can ask for one.
param([string]$Dir, [switch]$Prepare)
$ErrorActionPreference = 'Stop'
$store = Join-Path $Dir 'profile\mod_storage\livemapadmin'
$data = Join-Path $Dir 'data\LiveMap\data'
if ($Prepare) {
    # A port of its own, on this computer only: setup keeps an address set by hand, and Windows asks nothing about the firewall.
    New-Item -ItemType Directory -Force $store, $data | Out-Null
    '{"listen":["127.0.0.1:18790"]}' | Set-Content "$data\config.json" -Encoding utf8NoBOM
    '[{"id":"Base.Axe","n":"Fire Axe"},{"id":"Base.HandAxe","n":"Hand Axe"},{"id":"Base.Apple","n":"Apple"}]' | Set-Content "$store\items.json" -Encoding utf8NoBOM
    return
}
$all = 'map.view', 'map.see_all', 'map.see_invisible', 'roles.manage', 'tp.self', 'tp.others', 'cheats.self', 'cheats.others', 'items.give',
    'players.kick', 'health.self', 'health.others', 'vehicles.edit', 'vehicles.others', 'server.host'
$players = foreach ($p in ('Boss', 10600, 9700, 'owner'), ('Olena', 10900, 10100, 'self'), ('Max', 11700, 8300, 'self')) {
    [ordered]@{ u = $p[0]; x = $p[1]; y = $p[2]; z = 0; role = $p[3]; inv = $false; god = $false; noclip = $false }
}
$put = { param($path, $value)
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    [IO.File]::WriteAllText("$path.tmp", ($value | ConvertTo-Json -Depth 8 -Compress))
    try { [IO.File]::Move("$path.tmp", $path, $true) } catch [IO.IOException], [UnauthorizedAccessException] { }  # being read right now
}
for ($n = 1; ; $n++) {
    & $put "$store\state.json" ([ordered]@{
        v = 1; t = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds(); seq = $n; server = 'main'; mod = 'test'; players = @($players)
        roles = 'owner', 'admin', 'viewer', 'self'; bindings = @(@{ u = 'Boss'; role = 'owner' }); modules = 'core', 'cheats', 'health', 'vehicles', 'minimap'
        access = @{ users = @{ boss = $all }; default = @('map.view'); top = @('boss') }
    })
    foreach ($f in Get-ChildItem "$store\inbox\*.json" -ErrorAction Ignore) {
        $q = [IO.File]::ReadAllText($f.FullName) | ConvertFrom-Json
        Remove-Item $f.FullName
        $who = $players | Where-Object u -eq $q.target
        if ($q.action -eq 'cheat') { $who[@{ invisible = 'inv'; god = 'god'; noclip = 'noclip' }[$q.what]] = $q.on }
        if ($q.action -eq 'tp_to') { $to = $players | Where-Object u -eq $q.to; $who.x = $to.x; $who.y = $to.y }
        if ($q.item -like 'Host.*') {
            $id = 'test' + (Get-Random -Minimum 10000000 -Maximum 99999999)
            & $put "$store\host\$id.json" @{ id = $id; by = $q.target; op = $q.item.Substring(5); x = 10900.4; y = 10100.7; z = 0; minutes = 1 }
        }
        & $put "$store\outbox\$($q.id).json" $(if ($q.item -eq 'Base.Apple') { @{ ok = $false; error = 'bad_item' } } else { @{ ok = $true; info = 'done' } })
    }
    Start-Sleep -Milliseconds 400
}
