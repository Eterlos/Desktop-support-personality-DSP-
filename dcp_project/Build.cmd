@echo off
setlocal

dotnet --version >nul 2>nul
if errorlevel 1 (
    echo Install the .NET 10 SDK before building DSP.
    exit /b 1
)

rem Recompute project.assets.json instead of using an outdated NuGet dependency graph.
dotnet restore "%~dp0dcp_project.csproj" --force --no-http-cache
if errorlevel 1 (
    echo NuGet restore failed. Fix the package source or network error above and try again.
    exit /b 1
)

dotnet build "%~dp0dcp_project.csproj" --configuration Debug --no-restore --no-incremental
exit /b %errorlevel%
