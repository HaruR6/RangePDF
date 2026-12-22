@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:RangePDF.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:RangePDF.exe RangePDF.cs
if errorlevel 1 (echo Build failed.) else (echo Build OK: RangePDF.exe)
pause
