@echo off
setlocal
cd /d "%~dp0"

echo ==============================================
echo       Compilando WinNoDisk (App e Terminal)
echo ==============================================

set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set COMUM=/nologo /platform:anycpu /optimize+ /win32manifest:src\app.manifest /win32icon:assets\WinNoDisk.ico

echo [1/2] Compilando Aplicativo Principal (WinNoDisk.exe)...
%CSC% /target:winexe %COMUM% /resource:assets\WinNoDisk.ico,WinNoDisk.ico /r:System.Windows.Forms.dll,System.Drawing.dll /out:WinNoDisk.exe src\WinNoDisk.cs src\AssemblyInfo.cs
if %ERRORLEVEL% neq 0 (
    echo [ERRO] Falha ao compilar WinNoDisk.exe
    exit /b 1
)

echo [2/2] Compilando Utilitario de Terminal (WinNoDisk-Terminal.exe)...
%CSC% /target:exe %COMUM% /out:WinNoDisk-Terminal.exe src\WinNoDiskCLI.cs src\AssemblyInfo.cs
if %ERRORLEVEL% neq 0 (
    echo [ERRO] Falha ao compilar WinNoDisk-Terminal.exe
    exit /b 1
)

echo.
echo [SUCESSO] Todos os binarios compilados com sucesso!
echo - WinNoDisk.exe          (Aplicativo Principal com Interface Grafica)
echo - WinNoDisk-Terminal.exe (Utilitario de Terminal para usuarios avancados)
