@echo off
cd /d "%~dp0"
if exist "FinanzasApp\bin\Release\net10.0-windows\FinanzasApp.exe" (
    start "" "FinanzasApp\bin\Release\net10.0-windows\FinanzasApp.exe"
) else (
    dotnet run --project FinanzasApp\FinanzasApp.csproj
)
