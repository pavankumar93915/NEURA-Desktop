@echo off
rem Opens NEURA. If it is already open, this brings its cockpit back.
cd /d "%~dp0"
if not exist "dist\v2\NeuraSpatial.exe" (echo NEURA is not built yet. Run setup.ps1 first. & pause & exit /b 1)
tasklist /fi "imagename eq Neura.exe" | find /i "Neura.exe" >nul && "dist\app\neura-cli.exe" quit >nul
start "" "dist\v2\NeuraSpatial.exe"
