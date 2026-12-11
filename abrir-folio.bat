@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

where dotnet >nul 2>&1 || set "PATH=%PATH%;C:\Program Files\dotnet"

tasklist /FI "IMAGENAME eq Folio.App.exe" 2>nul | find /I "Folio.App.exe" >nul
if not errorlevel 1 (
    echo O Folio ja esta aberto. Feche o app primeiro para atualizar e recompilar.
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
echo Compilando Folio ^(Release^)...
dotnet build src\Folio.App\Folio.App.csproj -c Release
if errorlevel 1 (
    echo.
    echo Erro ao compilar o Folio.
    pause
    exit /b 1
)

start "" "%~dp0src\Folio.App\bin\Release\net8.0-windows\Folio.App.exe" %*
endlocal
