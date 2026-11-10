@echo off
echo ==============================================
echo       Compilando WinNoDisk (App e CLI)
echo ==============================================

set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe

echo [1/2] Compilando Aplicativo Principal (WinNoDisk.exe)...
%CSC% /target:winexe /platform:anycpu /optimize+ /win32manifest:app.manifest /r:System.Windows.Forms.dll,System.Drawing.dll /out:WinNoDisk.exe WinNoDisk.cs
if %ERRORLEVEL% neq 0 (
    echo [ERRO] Falha ao compilar WinNoDisk.exe
    exit /b %ERRORLEVEL%
)

echo [2/2] Compilando Utilitario de Linha de Comando (WinNoDiskCLI.exe)...
%CSC% /target:exe /platform:anycpu /optimize+ /win32manifest:app.manifest /out:WinNoDiskCLI.exe WinNoDiskCLI.cs
if %ERRORLEVEL% neq 0 (
    echo [ERRO] Falha ao compilar WinNoDiskCLI.exe
    exit /b %ERRORLEVEL%
)

echo.
echo [SUCESSO] Todos os binarios compilados com sucesso!
echo - WinNoDisk.exe    (Aplicativo Principal com Interface Grafica)
echo - WinNoDiskCLI.exe (Utilitario de Linha de Comando / Terminal)
