@echo off
chcp 65001 >nul
setlocal

set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if not exist "%CSC%" (
    echo Не найден встроенный компилятор .NET Framework (csc.exe).
    pause
    exit /b 1
)

echo Сборка LayoutSpeaker.exe...
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 ^
    /reference:System.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Windows.Forms.dll ^
    /reference:System.Speech.dll ^
    /out:LayoutSpeaker.exe ^
    LayoutSpeaker.cs

if errorlevel 1 (
    echo Ошибка сборки.
    pause
    exit /b 1
)

echo Готово: LayoutSpeaker.exe
start "" LayoutSpeaker.exe
