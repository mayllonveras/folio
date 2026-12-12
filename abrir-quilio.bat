@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

where dotnet >nul 2>&1 || set "PATH=%PATH%;C:\Program Files\dotnet"

tasklist /FI "IMAGENAME eq Quilio.exe" 2>nul | find /I "Quilio.exe" >nul
if not errorlevel 1 (
    echo O Quilio ja esta aberto. Feche o app primeiro para atualizar e recompilar.
    pause
    exit /b 1
)

echo Atualizando do GitHub...
git pull --ff-only
if errorlevel 1 (
    echo.
    echo Aviso: nao foi possivel atualizar do GitHub ^(sem internet ou alteracoes locais^).
    echo Continuando com a versao local...
)

echo.
echo Compilando Quilio ^(Release^)...
dotnet build src\Quilio.App\Quilio.App.csproj -c Release
if errorlevel 1 (
    echo.
    echo Erro ao compilar o Quilio.
    pause
    exit /b 1
)

start "" "%~dp0src\Quilio.App\bin\Release\net8.0-windows\Quilio.exe" %*
endlocal
