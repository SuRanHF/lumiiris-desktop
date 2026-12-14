@echo off
setlocal
pushd "%~dp0"

set "PUBLISHED_EXE=%~dp0publish\win-x64\LumiIrisStudio.exe"
if exist "%PUBLISHED_EXE%" (
    start "" "%PUBLISHED_EXE%"
    popd
    exit /b 0
)

if not exist "%~dp0src\LumiIris.Desktop\wwwroot\index.html" (
    echo [LumiIris Studio] WebUI assets not built yet. Building React WebUI...
    pushd "%~dp0src\LumiIris.WebUi"
    if not exist "node_modules" (
        call npm ci
        if errorlevel 1 (
            popd
            echo [ERROR] npm ci failed. Make sure Node.js 20+ is installed.
            pause
            popd
            exit /b 1
        )
    )
    call npm run build
    if errorlevel 1 (
        popd
        echo [ERROR] WebUI build failed.
        pause
        popd
        exit /b 1
    )
    popd
)

echo [LumiIris Studio] Building and launching .NET 10 Desktop App...
dotnet run --project "%~dp0src\LumiIris.Desktop\LumiIris.Desktop.csproj" -c Release
if errorlevel 1 (
    echo.
    echo [ERROR] Failed to launch LumiIris Studio. Make sure .NET 10 SDK is installed.
    pause
)
popd
endlocal
