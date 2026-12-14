@echo off
setlocal
pushd "%~dp0"

set "PUBLISHED_EXE=%~dp0publish\win-x64\LumiIrisStudio.exe"
if exist "%PUBLISHED_EXE%" (
    start "" "%PUBLISHED_EXE%"
    popd
    exit /b 0
)

echo [LumiIris Studio] Building and launching .NET 10 Native Desktop App...
dotnet run --project "%~dp0src\LumiIris.Desktop\LumiIris.Desktop.csproj" -c Release
if errorlevel 1 (
    echo.
    echo [ERROR] Failed to launch LumiIris Studio. Make sure .NET 10 SDK is installed.
    pause
)
popd
endlocal
