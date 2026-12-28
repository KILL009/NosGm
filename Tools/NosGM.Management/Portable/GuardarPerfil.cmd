@echo off
setlocal
cd /d "%~dp0"
"%~dp0NosGM.Management.exe" --save-setup
if errorlevel 1 echo Consulta LEEME.txt para diagnosticar el problema.
pause
