@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

where dotnet >nul 2>&1 || set "PATH=%PATH%;C:\Program Files\dotnet"

tasklist /FI "IMAGENAME eq Quillio.exe" 2>nul | find /I "Quillio.exe" >nul
if not errorlevel 1 (
    echo O Quillio ja esta aberto. Feche o app primeiro para atualizar e recompilar.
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
echo Compilando Quillio ^(Release^)...
dotnet build src\Quillio.App\Quillio.App.csproj -c Release
if errorlevel 1 (
    echo.
    echo Erro ao compilar o Quillio.
    pause
    exit /b 1
)

start "" "%~dp0src\Quillio.App\bin\Release\net8.0-windows\Quillio.exe" %*
endlocal
