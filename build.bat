@echo off
echo ==============================================
echo       Compilando WinNoDisk (CLI e GUI)
echo ==============================================

set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe

echo [1/2] Compilando versao Console (WinNoDisk.exe)...
%CSC% /target:exe /platform:anycpu /optimize+ /win32manifest:app.manifest /out:WinNoDisk.exe WinNoDisk.cs
if %ERRORLEVEL% neq 0 (
    echo [ERRO] Falha ao compilar WinNoDisk.exe
    exit /b %ERRORLEVEL%
)

echo [2/2] Compilando versao Grafica (WinNoDiskGUI.exe)...
%CSC% /target:winexe /platform:anycpu /optimize+ /win32manifest:app.manifest /r:System.Windows.Forms.dll,System.Drawing.dll /out:WinNoDiskGUI.exe WinNoDiskGUI.cs
if %ERRORLEVEL% neq 0 (
    echo [ERRO] Falha ao compilar WinNoDiskGUI.exe
    exit /b %ERRORLEVEL%
)

echo.
echo [SUCESSO] Todos os binarios compilados com sucesso!
echo - WinNoDisk.exe    (Linha de Comando)
echo - WinNoDiskGUI.exe (Interface Grafica Moderna)
