@echo off
rem Duplo clique: gera publish\Quillio.exe a partir da main do GitHub. Ver publicar.ps1.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0publicar.ps1" %*
echo.
pause
