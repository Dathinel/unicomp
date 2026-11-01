@echo off
rem Publica Unicomp con Native AOT en dist\Unicomp (si cambió algo en src\) y lo abre.
rem   Unicomp.bat                 publica si hace falta y abre la app
rem   Unicomp.bat -SoloPublicar   publica si hace falta y no abre
rem   Unicomp.bat -Publicar       recompila aunque no haya cambios
rem   Unicomp.bat -SinPublicar    abre el exe ya publicado
rem   Unicomp.bat -Autoprueba     corre la autoprueba (dist\autoprueba.png y .txt) y se cierra sola
rem   Unicomp.bat -Medir          mide fps, ediciones y pulsador con 20 piezas y 30 cables (dist\medir.txt) y se cierra sola
rem Variables: UNICOMP_ENTORNO (otro entorno), UNICOMP_SIN_PAUSA=1 (sin pausa final).
setlocal
chcp 65001 >nul
title Unicomp
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0build\app.ps1" %*
set "CODIGO=%errorlevel%"
if not "%UNICOMP_SIN_PAUSA%"=="1" if not "%CODIGO%"=="0" pause
exit /b %CODIGO%
