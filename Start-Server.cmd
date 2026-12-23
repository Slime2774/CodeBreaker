@echo off
setlocal
cd /d "%~dp0"
docker build -t codebreaker-sandbox-worker:v4 . || goto failed
dotnet run --project CodeBreaker.Server -c Release --no-launch-profile -- --urls http://127.0.0.1:5000 --Sandbox:Mode=Docker --Sandbox:StartupGraceMs=12000
if not errorlevel 1 exit /b 0
:failed
echo Check Docker Desktop and the .NET 10 SDK.
pause
exit /b 1
