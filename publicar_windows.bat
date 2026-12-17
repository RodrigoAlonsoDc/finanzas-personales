@echo off
cd /d "%~dp0"
echo Generando ejecutable portable para Windows (no requiere .NET instalado)...
dotnet publish FinanzasApp\FinanzasApp.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o Dist_Windows
if %ERRORLEVEL% NEQ 0 (
    echo Error al compilar el paquete portable.
    pause
    exit /b 1
)
echo.
echo Listo! El programa portable esta en la carpeta Dist_Windows\FinanzasApp.exe
pause
