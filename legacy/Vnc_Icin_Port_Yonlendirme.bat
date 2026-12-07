@echo off
setlocal enabledelayedexpansion

:: --- YÖNETİCİ KONTROLÜ VE OTOMATİK YÜKSELTME ---
net session >nul 2>&1
if %errorLevel% == 0 (
    goto :ADMIN_OK
) else (
    echo Yonetici yetkileri aliniyor...
    powershell -Command "Start-Process '%~f0' -Verb runAs"
    exit /b
)
:ADMIN_OK
:: ----------------------------------------------

title HMI VNC Yonetici Paneli

:MENU
cls
echo ===========================================
echo     MYG HMI VNC PORT YONLENDIRME PANELI
echo ===========================================
echo.
echo  [1] Yonlendirmeyi Baslat (Port Forward)
echo  [2] Yonlendirmeyi ve Firewalli Iptal Et
echo  [3] Mevcut Yonlendirmeleri Listele
echo  [4] Ping At
echo  [5] Cikis
echo.
echo -------------------------------------------
echo Telefondan baglanirken kullanacaginiz IP'ler:
ipconfig | findstr /i "IPv4"
echo -------------------------------------------
set /p secim="Seciminizi yapin (1-4): "

if "%secim%"=="1" goto YONLENDIR
if "%secim%"=="2" goto IPTAL
if "%secim%"=="3" goto LISTELE
if "%secim%"=="4" goto PING_TEST
if "%secim%"=="5" exit
goto MENU

:YONLENDIR
cls
echo.
set /p hmi_ip="Hedef HMI IP adresini girin (orn: 192.168.1.5): "
echo.
echo Islem yapiliyor...

:: Eski kuralı temizle ve yenisini ekle
netsh interface portproxy delete v4tov4 listenaddress=0.0.0.0 listenport=5900 >nul 2>&1
netsh interface portproxy add v4tov4 listenaddress=0.0.0.0 listenport=5900 connectaddress=%hmi_ip% connectport=5900

:: Firewall kuralını ekle
netsh advfirewall firewall delete rule name="HMI_VNC" >nul 2>&1
netsh advfirewall firewall add rule name="HMI_VNC" dir=in action=allow protocol=TCP localport=5900

echo.
echo [TAMAMLANDI] 5900 portu %hmi_ip% adresine yonlendirildi.
echo -------------------------------------------
echo Telefondan baglanirken kullanacaginiz IP'ler:
ipconfig | findstr /i "IPv4"
echo -------------------------------------------
pause
goto MENU

:PING_TEST
cls
set /p ping_ip="Ping atilacak HMI IP: "
ping %ping_ip%
pause
goto MENU

:IPTAL
cls
echo.
echo Ayarlar sifirlaniyor...
netsh interface portproxy delete v4tov4 listenaddress=0.0.0.0 listenport=5900
netsh advfirewall firewall delete rule name="HMI_VNC"
echo.
echo [IPTAL EDILDI] Yonlendirme ve Firewall kurallari kaldirildi.
pause
goto MENU

:LISTELE
cls
echo.
echo Mevcut Aktif Yonlendirmeler:
echo -------------------------------------------
netsh interface portproxy show all
echo -------------------------------------------
pause
goto MENU