# HMI VNC Paneli ekran görüntülerini demo veriyle docs\screenshots klasörüne alır.
# Geliştirici aracı: tools\ klasörü CI'da derlenmez, kurulum paketine ve release'e girmez.
# Uygulamanın açılış/kapanış işleri (yönlendirme temizliği, ağ ayarı geri alma) çalışmaz; yönetici izni gerekmez.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'docs\screenshots'
$bin = Join-Path $env:TEMP 'myg-screenshots\HmiVncPanel'

# Gerçek ayarlar değişmesin diye ayar dosyası yedeklenip geri konur
$settings = Join-Path $env:APPDATA 'MYG TECH\HmiVncPanel\settings.json'
$backup = "$settings.screenshot-bak"
if (Test-Path $settings) { Copy-Item $settings $backup -Force }
try {
    $version = (git -C $root describe --tags --abbrev=0 2>$null)
    dotnet build (Join-Path $PSScriptRoot 'Screenshots\Screenshots.csproj') -c Release -o $bin --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Derleme başarısız' }
    & (Join-Path $bin 'MYG.HmiVncPanel.Screenshots.exe') $out $version
    if ($LASTEXITCODE -ne 0) { throw 'Ekran görüntüsü alınamadı' }
}
finally {
    if (Test-Path $backup) { Move-Item $backup $settings -Force }
}
Write-Host "Ekran görüntüleri: $out"
