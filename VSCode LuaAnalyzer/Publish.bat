@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "VSCODE=D:\Microsoft VS Code\bin\code.cmd"
if not exist "%VSCODE%" set "VSCODE=code.cmd"
set "SERVER=dist\server\win-x64"
set "PROJECT=..\LuaAnalyzer\LuaAnalyzer.csproj"
if not exist "%PROJECT%" goto failed
call "%VSCODE%" --version || goto failed
node --version || goto failed
python --version || goto failed
echo [1/5] Publishing self-contained C# Analyzer...
dotnet publish "%PROJECT%" -c Release -r win-x64 --self-contained true -p:Platform=x64 -p:PublishProfile=win-x64 -o "%CD%\%SERVER%" --nologo || goto failed
if not exist "%SERVER%\LuaAnalyzer.exe" goto failed
if not exist "node_modules\.bin\tsc.cmd" call npm.cmd ci
if errorlevel 1 goto failed
echo [2/5] Building LuaAnalyzer extension...
call npm.cmd run build || goto failed
echo [3/5] Packaging extension and Analyzer...
python package_vsix.py --release || goto failed
set "PKG="
for /f "delims=" %%V in ('node -p "require('./package.json').name+'-'+require('./package.json').version+'.vsix'"') do set "PKG=%%V"
if not defined PKG goto failed
if not exist "%PKG%" goto failed
echo [4/5] Installing %PKG%...
call "%VSCODE%" --install-extension "%CD%\%PKG%" --force || goto failed
echo [5/5] Checking installed version, frontend and Analyzer...
node -e "const fs=require('fs'),p=require('./package.json'),id=p.publisher+'.'+p.name+'@'+p.version,dir=process.env.USERPROFILE+'/.vscode/extensions/'+id.replace('@','-')+'/';for(const f of ['package.json','dist/extension.js','dist/server/win-x64/LuaAnalyzer.exe']){const a=fs.readFileSync(f),b=fs.readFileSync(dir+f);if(f==='package.json'?JSON.parse(b).version!==p.version:!a.equals(b))throw Error('Installed file mismatch: '+f)}console.log(id)" || goto failed
echo SUCCESS. In VS Code run Developer: Reload Window.
popd
if /i not "%~1"=="--no-pause" pause
exit /b 0
:failed
echo FAILED. Check the error above. No window reload was requested.
popd
if /i not "%~1"=="--no-pause" pause
exit /b 1
