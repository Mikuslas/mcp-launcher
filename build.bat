@echo off
chcp 65001 >nul
setlocal enabledelayedexpansion

echo.
echo ========================================
echo   MCP Launcher - Сборка
echo ========================================
echo.

:: Primary path to C# compiler
set CSC_PATH=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe

:: Fallback to 32-bit Framework if 64-bit not found
if not exist "%CSC_PATH%" (
    set CSC_PATH=C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe
)

:: Check if compiler exists
if not exist "%CSC_PATH%" (
    echo ОШИБКА: Компилятор C# не найден!
    echo Проверьте наличие .NET Framework 4.x
    echo Ожидаемые пути:
    echo   - C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
    echo   - C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe
    exit /b 1
)

echo Используется компилятор: %CSC_PATH%
echo.

:: Output file
set OUTPUT=MCPLauncher.exe

:: Source files
set SOURCES=src\*.cs

:: Required framework assemblies
set REFS=/r:System.dll
set REFS=%REFS% /r:System.Windows.Forms.dll
set REFS=%REFS% /r:System.Drawing.dll
set REFS=%REFS% /r:System.Web.Extensions.dll
set REFS=%REFS% /r:Microsoft.CSharp.dll

:: Compiler options
:: /target:winexe - Windows GUI app (no console window)
:: /nologo - suppress banner
:: /optimize - optimize code
:: /utf8output - UTF-8 console output
set OPTIONS=/target:winexe /nologo /optimize /utf8output

echo Компиляция...
echo.

"%CSC_PATH%" %OPTIONS% %REFS% /out:%OUTPUT% %SOURCES%

if errorlevel 1 (
    echo.
    echo ========================================
    echo   ОШИБКА КОМПИЛЯЦИИ
    echo ========================================
    exit /b 1
)

echo.
echo ========================================
echo   Сборка успешно завершена!
echo   Файл: %OUTPUT%
echo ========================================
echo.

exit /b 0
