@echo off
setlocal
if exist "%~dp0.tools\dotnet\dotnet.exe" (
    set "DOTNET_ROOT=%~dp0.tools\dotnet"
    set "PATH=%~dp0.tools\dotnet;%PATH%"
)
dotnet.exe %*
exit /b %ERRORLEVEL%
