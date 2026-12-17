@echo off
setlocal
cd /d "%~dp0"
if /i not "%~1"=="--smoke" if not exist ".env" copy /Y ".env.example" ".env" >nul
cd renderer
where node >nul 2>&1 || goto neednode
node --experimental-sqlite -e "const [x,y]=process.versions.node.split('.').map(Number);process.exit((x>22||x===22&&y>=12)&&require('node:sqlite').DatabaseSync?0:1)" || goto neednode
node companion\build.cjs
if errorlevel 1 goto failed
if /i "%~1"=="--smoke" goto smoke
powershell.exe -NoProfile -NonInteractive -Command "Start-Process -FilePath node.exe -ArgumentList '--experimental-sqlite','companion\main.cjs' -WindowStyle Hidden"
if errorlevel 1 goto failed
exit /b
:smoke
powershell.exe -NoProfile -NonInteractive -Command "$p = Start-Process -FilePath node.exe -ArgumentList '--experimental-sqlite','companion\main.cjs','--smoke' -WindowStyle Hidden -Wait -PassThru; exit $p.ExitCode"
exit /b %errorlevel%
:neednode
echo Please install 64-bit Node.js 22.12+ to use Monika.
:failed
echo Monika setup failed. Check the errors above.
pause
exit /b 1
