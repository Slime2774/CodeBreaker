@echo off
setlocal
cd /d "%~dp0"
dotnet run --project CodeBreaker.Client -c Release
if errorlevel 1 pause
