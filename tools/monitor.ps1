param(
    [double]$Minutes = 50,
    [int]$IntervalSec = 15
)

try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$dir = Join-Path $env:APPDATA "daydaystart\diag"
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$out = Join-Path $dir ("monitor-{0}.log" -f (Get-Date -Format "yyyyMMdd_HHmmss"))
$end = (Get-Date).AddMinutes($Minutes)

"# monitor started $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') for $Minutes min, interval ${IntervalSec}s -> $out" | Out-File -FilePath $out -Encoding utf8 -Append

while ((Get-Date) -lt $end) {
    $now = Get-Date
    $bj = $now.ToUniversalTime().AddHours(8).ToString("MM-dd HH:mm:ss")
    $parts = @()
    $parts += "[$bj BJ / $($now.ToString('HH:mm:ss')) local]"

    # --- WLAN raw (compact) ---
    $w = ""
    try { $w = (netsh wlan show interfaces 2>$null | Out-String) } catch { }
    $w = ($w -replace "`r`n", " | " -replace "\s+", " ").Trim()
    $parts += "wlan={$w}"

    # --- adapters + IPv4 ---
    $ips = @()
    try {
        foreach ($a in (Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Status -ne 'Disabled' })) {
            $ip = (Get-NetIPAddress -InterfaceIndex $a.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Select-Object -First 1).IPAddress
            $ips += "$($a.Name)=$($a.Status):$ip"
        }
    } catch { }
    $parts += "nic={" + ($ips -join '; ') + "}"

    # --- default route ---
    $rs = @()
    try { $rs = @(Get-NetRoute -DestinationPrefix 0.0.0.0/0 -ErrorAction SilentlyContinue | ForEach-Object { "$($_.InterfaceAlias)->$($_.NextHop)(m$($_.RouteMetric))" }) } catch { }
    $parts += "route={" + ($rs -join ', ') + "}"

    # --- direct online probe (no system proxy) ---
    $on = "?"
    try {
        $req = [System.Net.HttpWebRequest]::Create("http://www.msftconnecttest.com/connecttest.txt")
        $req.Proxy = $null; $req.Timeout = 4000
        $resp = $req.GetResponse()
        $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
        $body = $sr.ReadToEnd(); $sr.Close(); $resp.Close()
        $on = if ($body -match "Microsoft Connect Test") { "1" } else { "0" }
    } catch { $on = "err" }
    $parts += "online=$on"

    # --- processes ---
    $dr = @()
    foreach ($n in @('DrMain','DrClient','DrUpdate','DrTray','daydaystart')) {
        $p = Get-Process -Name $n -ErrorAction SilentlyContinue
        if ($p) { $dr += "$n=$($p.Id -join '+')" }
    }
    $parts += "proc={" + ($dr -join ',') + "}"

    ($parts -join ' ') | Out-File -FilePath $out -Encoding utf8 -Append
    Start-Sleep -Seconds $IntervalSec
}
