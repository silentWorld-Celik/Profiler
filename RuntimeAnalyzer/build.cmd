@echo off
setlocal
echo =======================================================
echo Building Runtime Analyzer VSIX Extension (Release)
echo =======================================================

where dotnet >nul 2>&1
if %ERRORLEVEL% neq 0 (
    echo [ERROR] dotnet CLI was not found in PATH.
    pause
    exit /b 1
)

dotnet build RuntimeAnalyzer.csproj -c Release -p:DeployExtension=false
if %ERRORLEVEL% neq 0 (
    echo [ERROR] Build failed.
    pause
    exit /b %ERRORLEVEL%
)

echo.
echo =======================================================
echo Build Successful!
echo VSIX is ready in: dist\RuntimeAnalyzer.vsix
echo Double-click dist\RuntimeAnalyzer.vsix to install into Visual Studio.
echo =======================================================
if "%1"=="" pause
