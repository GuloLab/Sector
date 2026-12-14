@echo off
rem Ferme SplitScreen, compile + teste + publie (scripts\build.ps1), puis relance publish\SplitScreen.exe.
rem Les options sont transmises au script : build.bat -SkipTests   ou   build.bat -Smoke
setlocal
chcp 65001 >nul
cd /d "%~dp0"
set "EXE=%~dp0publish\SplitScreen.exe"

call :running || goto build
echo Fermeture de SplitScreen...
if exist "%EXE%" "%EXE%" --exit
for /l %%i in (1,1,10) do (
    call :running || goto build
    ping -n 2 127.0.0.1 >nul
)
echo.
echo SplitScreen tourne toujours (lancé en administrateur ?) : quittez-le depuis son icône, puis relancez build.bat.
pause
exit /b 1

:build
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build.ps1" %*
if errorlevel 1 (
    echo.
    echo ÉCHEC du build : voir les messages ci-dessus.
    pause
    exit /b 1
)
start "" "%EXE%"
echo.
echo SplitScreen relancé depuis publish\SplitScreen.exe.
timeout /t 5 >nul
exit /b 0

rem Code 0 si SplitScreen.exe est en cours d'exécution.
:running
tasklist /fi "imagename eq SplitScreen.exe" /nh 2>nul | find /i "SplitScreen.exe" >nul
exit /b %errorlevel%
