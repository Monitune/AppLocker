@echo off
chcp 65001 >nul
title AppLock 构建

where dotnet >nul 2>nul
if errorlevel 1 (
  echo [×] 没有找到 dotnet。请先安装 .NET 8 SDK： https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)

echo [1/2] 正在发布单文件 exe ...
dotnet publish -c Release -o publish
if errorlevel 1 (
  echo [×] 构建失败，请把上面的报错发给我。
  pause
  exit /b 1
)

echo.
echo [2/2] 完成： publish\AppLock.exe
dir /b publish\AppLock.exe
echo.
echo 直接双击 publish\AppLock.exe 即可使用。
pause
