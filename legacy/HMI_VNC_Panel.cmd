<# :
@echo off
setlocal
set "HMIVNC_SCRIPT=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s=[IO.File]::ReadAllText($env:HMIVNC_SCRIPT,[Text.Encoding]::UTF8); Invoke-Expression $s"
exit /b
#>
# =====================================================================
#  HMI_VNC_Panel.cmd — tek dosya: VNC pencere paylaşımı + HMI port yönlendirme
#
#  Çift tıkla. Yönetici olarak açılır (UAC sorar).
#  Açılışta 5900'deki eski yönlendirmeleri ve kalmış TightVNC'yi temizler.
#  Menü:
#    1  Bu PC'den bir pencereyi paylaş (TightVNC, yalnız seçilen pencere)
#    2  HMI'ye yönlendir (telefon -> bu PC:5900 -> HMI:5900)
#    3  Yönlendirmeyi ve firewall kuralını iptal et
#    4  Yönlendirmeleri listele
#    5  HMI'ye ping + VNC port testi
#    0  Çıkış
#  Çıkışta (ya da pencere X ile kapatılınca) paylaşım ve yönlendirme kapatılır;
#  arkada hiçbir şey çalışır kalmaz, otomatik başlamaz.
#
#  Paylaşım için: TightVNC 2.x, "system service" seçeneği KAPALI kurulu olmalı.
# =====================================================================

# Native komutların (netsh, tvnserver) stderr çıktısı betiği durdurmasın
$ErrorActionPreference = 'Continue'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch {}

$Port     = 5900
$FwRule   = 'HMI_VNC'
$Script   = $env:HMIVNC_SCRIPT
$IpFile   = Join-Path (Split-Path -Parent $Script) 'HMI_VNC_Panel_sonIP.txt'

# ---------------- Yönetici olarak yeniden aç ----------------
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
           ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host 'Yönetici yetkisi alınıyor...'
    try { Start-Process -FilePath $Script -Verb RunAs -ErrorAction Stop } catch {
        Write-Host 'Yönetici onayı verilmedi.' -ForegroundColor Red
        Start-Sleep -Seconds 2
    }
    return
}

$Host.UI.RawUI.WindowTitle = 'HMI VNC Paneli'

$VncExe = @(
    "$env:ProgramFiles\TightVNC\tvnserver.exe",
    "${env:ProgramFiles(x86)}\TightVNC\tvnserver.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

# ---------------- Yardımcılar ----------------
function Pause-Key([string]$msg = '  Devam için Enter') { [void](Read-Host $msg) }

function Get-Forwards {
    @(netsh interface portproxy show v4tov4 | ForEach-Object {
        if ($_ -match "^\s*(\S+)\s+$Port\s+(\S+)\s+(\d+)\s*$") {
            [pscustomobject]@{ ListenAddr = $Matches[1]; Target = $Matches[2]; TargetPort = $Matches[3] }
        }
    })
}

function Remove-Forwards([switch]$Quiet) {
    $f = Get-Forwards
    foreach ($x in $f) {
        netsh interface portproxy delete v4tov4 listenaddress=$($x.ListenAddr) listenport=$Port | Out-Null
        if (-not $Quiet) { Write-Host "  Yönlendirme iptal edildi: $($x.ListenAddr):$Port -> $($x.Target):$($x.TargetPort)" -ForegroundColor Yellow }
    }
    netsh advfirewall firewall delete rule name=$FwRule 2>$null | Out-Null
    return $f.Count
}

function Stop-Vnc {
    if (-not (Get-Process -Name 'tvnserver' -ErrorAction SilentlyContinue)) { return }
    if ($VncExe) {
        try { & $VncExe -controlapp -disconnectall 2>$null | Out-Null } catch {}
        try { & $VncExe -controlapp -shutdown 2>$null | Out-Null } catch {}
        Start-Sleep -Milliseconds 800
    }
    Get-Process -Name 'tvnserver' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

function Get-WifiSsids {
    # Kablosuz bağdaştırıcı adı -> bağlı olduğu ağ (SSID)
    $map = @{}; $name = $null
    netsh wlan show interfaces 2>$null | ForEach-Object {
        if ($_ -match '^\s*(Name|Ad)\s*:\s*(.+)$') { $name = $Matches[2].Trim() }
        elseif ($_ -match '^\s*SSID\s*:\s*(.+)$' -and $name) { $map[$name] = $Matches[1].Trim() }
    }
    return $map
}

function Get-MyIps {
    $ssids = Get-WifiSsids
    @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
      Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } |
      ForEach-Object {
          $a = Get-NetAdapter -InterfaceIndex $_.InterfaceIndex -ErrorAction SilentlyContinue
          $tur = 'Diğer'
          if ($a) {
              if ($a.Virtual -or -not $a.HardwareInterface)            { $tur = 'Sanal' }
              elseif ($a.PhysicalMediaType -match '802\.11|Wireless') { $tur = 'Kablosuz' }
              elseif ($a.PhysicalMediaType -match '802\.3')           { $tur = 'Kablolu' }
          }
          $ag = ''
          if ($ssids.ContainsKey($_.InterfaceAlias)) { $ag = "  ağ: $($ssids[$_.InterfaceAlias])" }
          [pscustomobject]@{
              Ip    = $_.IPAddress
              Alias = $_.InterfaceAlias
              Tur   = $tur
              Desc  = if ($a) { $a.InterfaceDescription } else { '' }
              Ag    = $ag
          }
      })
}

function Show-MyIps {
    Write-Host '  Telefondan bağlanılacak adres(ler):'
    foreach ($x in Get-MyIps) {
        Write-Host ('     {0,-15}' -f $x.Ip) -ForegroundColor Cyan -NoNewline
        Write-Host ('  {0,-9} {1}{2}' -f $x.Tur, $x.Alias, $x.Ag) -NoNewline
        Write-Host ('   ' + $x.Desc) -ForegroundColor DarkGray
    }
}

function Get-PortOwner {
    $c = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $c) { return $null }
    $p = Get-Process -Id $c.OwningProcess -ErrorAction SilentlyContinue
    return "$($p.ProcessName) (PID $($c.OwningProcess))"
}

# ---------------- 1: Pencere paylaş ----------------
function Start-Share {
    Clear-Host
    Write-Host ''
    Write-Host '  BU PC''DEN PENCERE PAYLAŞ' -ForegroundColor Cyan
    Write-Host ''
    if (-not $VncExe) {
        Write-Host '  TightVNC kurulu değil (Program Files\TightVNC\tvnserver.exe).' -ForegroundColor Red
        Pause-Key; return
    }
    $svc = Get-Service -Name 'tvnserver' -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -eq 'Running') {
        $ans = Read-Host '  TightVNC servis olarak çalışıyor (her açılışta başlar). Durdurulup devre dışı bırakılsın mı? (E/H)'
        if ($ans -notmatch '^[eE]') { return }
        try {
            Stop-Service -Name 'tvnserver' -Force -ErrorAction Stop
            Set-Service -Name 'tvnserver' -StartupType Disabled -ErrorAction Stop
        } catch {
            Write-Host "  Servis durdurulamadı: $($_.Exception.Message)" -ForegroundColor Red
            Pause-Key; return
        }
        Write-Host '  Servis durduruldu ve devre dışı bırakıldı.' -ForegroundColor Green
    }

    if ((Get-Forwards).Count -gt 0) {
        Write-Host '  HMI yönlendirmesi açık; paylaşım için kapatılıyor.' -ForegroundColor Yellow
        [void](Remove-Forwards)
        Start-Sleep -Milliseconds 800
    }
    Stop-Vnc

    $owner = Get-PortOwner
    if ($owner) {
        Write-Host "  $Port portunu başka bir program kullanıyor: $owner" -ForegroundColor Red
        Pause-Key; return
    }

    $wins = @(Get-Process | Where-Object { $_.MainWindowTitle -and $_.MainWindowHandle -ne 0 -and $_.Id -ne $PID } |
              Sort-Object ProcessName, MainWindowTitle)
    if ($wins.Count -eq 0) {
        Write-Host '  Paylaşılacak açık pencere yok.' -ForegroundColor Yellow
        Pause-Key; return
    }
    Write-Host '  Açık pencereler:'
    for ($i = 0; $i -lt $wins.Count; $i++) {
        Write-Host ('   {0,2}) {1}   [{2}]' -f ($i + 1), $wins[$i].MainWindowTitle, $wins[$i].ProcessName)
    }
    Write-Host ''
    $sel = Read-Host '  Pencere numarası (boş = geri)'
    if (-not $sel) { return }
    $n = 0
    if (-not [int]::TryParse($sel, [ref]$n) -or $n -lt 1 -or $n -gt $wins.Count) {
        Write-Host '  Geçersiz numara.' -ForegroundColor Red
        Pause-Key; return
    }
    $title = $wins[$n - 1].MainWindowTitle

    Start-Process -FilePath $VncExe -ArgumentList '-run' -WindowStyle Hidden
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 500
        if (Get-Process -Name 'tvnserver' -ErrorAction SilentlyContinue) { break }
    }
    Start-Sleep -Milliseconds 1500
    & $VncExe -controlapp -sharewindow $title | Out-Null

    Clear-Host
    Write-Host ''
    Write-Host "  PAYLAŞIM AÇIK: $title" -ForegroundColor Green
    Write-Host ''
    Show-MyIps
    Write-Host ''
    Write-Host '  Şifre sorulmuyor ya da bağlanamıyorsan: görev çubuğundaki TightVNC simgesi >' -ForegroundColor DarkGray
    Write-Host '  ayarlar > Primary password tanımlı olmalı.' -ForegroundColor DarkGray
    Write-Host ''
    Pause-Key '  Paylaşımı kapatıp menüye dönmek için Enter'
    Stop-Vnc
    Write-Host '  Paylaşım kapatıldı.' -ForegroundColor Green
    Start-Sleep -Milliseconds 700
}

# ---------------- 2: HMI'ye yönlendir ----------------
function Start-Forward {
    Clear-Host
    Write-Host ''
    Write-Host '  HMI''YE YÖNLENDİR' -ForegroundColor Cyan
    Write-Host ''
    $last = $null
    try { if (Test-Path $IpFile) { $last = (Get-Content $IpFile -ErrorAction Stop | Select-Object -First 1).Trim() } } catch {}
    $prompt = '  HMI IP adresi (ör. 192.168.1.5)'
    if ($last) { $prompt += " [Enter = $last]" }
    $ip = Read-Host $prompt
    if (-not $ip) { $ip = $last }
    if (-not $ip) { return }
    $parsed = $null
    if (-not [System.Net.IPAddress]::TryParse($ip, [ref]$parsed) -or $parsed.AddressFamily -ne 'InterNetwork') {
        Write-Host '  Geçersiz IP adresi.' -ForegroundColor Red
        Pause-Key; return
    }

    if (Get-Process -Name 'tvnserver' -ErrorAction SilentlyContinue) {
        Write-Host '  TightVNC açık; yönlendirme için kapatılıyor.' -ForegroundColor Yellow
        Stop-Vnc
    }
    [void](Remove-Forwards -Quiet)

    netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=$Port connectaddress=$ip connectport=$Port | Out-Null
    netsh advfirewall firewall add rule name=$FwRule dir=in action=allow protocol=TCP localport=$Port | Out-Null
    try { Set-Content -Path $IpFile -Value $ip -ErrorAction Stop } catch {}

    Write-Host ''
    Write-Host "  YÖNLENDİRME AÇIK: bu PC:$Port -> $ip`:$Port" -ForegroundColor Green
    Write-Host ''
    Show-MyIps
    Write-Host ''
    Write-Host '  Yönlendirme panel açık kaldıkça sürer; çıkışta kapatılır.' -ForegroundColor DarkGray
    Pause-Key
}

# ---------------- 4: Listele ----------------
function Show-Forwards {
    Clear-Host
    Write-Host ''
    Write-Host '  MEVCUT YÖNLENDİRMELER' -ForegroundColor Cyan
    Write-Host '  -------------------------------------------'
    netsh interface portproxy show all
    Write-Host '  -------------------------------------------'
    Pause-Key
}

# ---------------- 5: Ping + port testi ----------------
function Test-Hmi {
    Clear-Host
    Write-Host ''
    Write-Host '  HMI BAĞLANTI TESTİ' -ForegroundColor Cyan
    $last = $null
    try { if (Test-Path $IpFile) { $last = (Get-Content $IpFile | Select-Object -First 1).Trim() } } catch {}
    $prompt = '  HMI IP adresi'
    if ($last) { $prompt += " [Enter = $last]" }
    $ip = Read-Host $prompt
    if (-not $ip) { $ip = $last }
    if (-not $ip) { return }
    Write-Host ''
    ping.exe -n 4 $ip
    Write-Host ''
    Write-Host "  VNC portu ($Port) kontrol ediliyor..."
    $ok = $false
    try {
        $tcp = New-Object System.Net.Sockets.TcpClient
        $ar = $tcp.BeginConnect($ip, $Port, $null, $null)
        $ok = $ar.AsyncWaitHandle.WaitOne(2000) -and $tcp.Connected
        $tcp.Close()
    } catch {}
    if ($ok) { Write-Host "  $ip`:$Port AÇIK (HMI'de VNC çalışıyor)." -ForegroundColor Green }
    else     { Write-Host "  $ip`:$Port cevap vermiyor (HMI'de VNC kapalı ya da ağ yok)." -ForegroundColor Red }
    Pause-Key
}

function Show-Status {
    $f = Get-Forwards
    $v = [bool](Get-Process -Name 'tvnserver' -ErrorAction SilentlyContinue)
    if ($f.Count -gt 0) {
        foreach ($x in $f) { Write-Host "  Durum: YÖNLENDİRME AÇIK -> $($x.Target):$($x.TargetPort)" -ForegroundColor Green }
    } elseif ($v) {
        Write-Host '  Durum: TightVNC çalışıyor' -ForegroundColor Green
    } else {
        Write-Host '  Durum: kapalı (paylaşım ve yönlendirme yok)' -ForegroundColor DarkGray
    }
}

# ---------------- Açılış temizliği ----------------
Write-Host ''
Write-Host '  Açılış temizliği...' -ForegroundColor DarkGray
$removed = Remove-Forwards
Stop-Vnc
if ($removed -gt 0) { Start-Sleep -Seconds 1 }

# Pencere X ile kapatılırsa da her şey kapansın: bu panelin bitmesini bekleyen
# gizli bekçi (yönetici yetkisiyle çalışır, iş bitince kendi de kapanır).
$exeArg = if ($VncExe) { $VncExe } else { '' }
$watch = @"
Wait-Process -Id $PID -ErrorAction SilentlyContinue
if ('$exeArg') { & '$exeArg' -controlapp -shutdown 2>`$null; Start-Sleep -Milliseconds 800 }
Get-Process -Name tvnserver -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
netsh interface portproxy show v4tov4 | ForEach-Object { if (`$_ -match '^\s*(\S+)\s+$Port\s+') { netsh interface portproxy delete v4tov4 listenaddress=`$(`$Matches[1]) listenport=$Port | Out-Null } }
netsh advfirewall firewall delete rule name=$FwRule | Out-Null
"@
$enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($watch))
Start-Process -FilePath 'powershell.exe' -WindowStyle Hidden `
    -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $enc

# ---------------- Menü ----------------
while ($true) {
    Clear-Host
    Write-Host '  ==========================================='
    Write-Host '        HMI VNC PANELİ' -ForegroundColor Cyan
    Write-Host '  ==========================================='
    Show-Status
    Write-Host ''
    Write-Host '   [1] Bu PC''den pencere paylaş (TightVNC)'
    Write-Host '   [2] HMI''ye yönlendir (port forward)'
    Write-Host '   [3] Yönlendirmeyi ve firewall kuralını iptal et'
    Write-Host '   [4] Mevcut yönlendirmeleri listele'
    Write-Host '   [5] HMI''ye ping + VNC port testi'
    Write-Host '   [0] Çıkış (her şeyi kapatır)'
    Write-Host ''
    Write-Host '  -------------------------------------------'
    Show-MyIps
    Write-Host '  -------------------------------------------'
    $c = Read-Host '  Seçim'
    switch ($c) {
        '1' { Start-Share }
        '2' { Start-Forward }
        '3' { Clear-Host; Write-Host ''
              $k = Remove-Forwards
              if ($k -eq 0) { Write-Host '  Açık yönlendirme yoktu (firewall kuralı da temizlendi).' -ForegroundColor DarkGray }
              Pause-Key }
        '4' { Show-Forwards }
        '5' { Test-Hmi }
        '0' { break }
        default { }
    }
    if ($c -eq '0') { break }
}

Write-Host ''
Write-Host '  Kapatılıyor...' -ForegroundColor DarkGray
Stop-Vnc
[void](Remove-Forwards -Quiet)
Write-Host '  Paylaşım ve yönlendirme kapatıldı.' -ForegroundColor Green
Start-Sleep -Milliseconds 800
