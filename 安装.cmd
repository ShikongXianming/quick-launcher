@echo off
chcp 65001 >nul
rem 双击本文件即可安装 / 修复快捷启动器（绕开 PowerShell 脚本执行策略限制）
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
echo.
pause
