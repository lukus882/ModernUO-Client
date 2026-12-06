@echo off
rem ===========================================================================
rem  ModernUO client - build helper
rem
rem  Build variants:
rem    Debug             JIT, dev tools on,  output bin\Debug
rem    Release           optimized JIT, dev tools on,  output bin\Release
rem    Release clean     optimized JIT, dev tools off, output bin\Release-clean
rem    NativeAOT         standalone exe, dev tools on,  output bin\dist
rem    NativeAOT clean   standalone exe, dev tools off, output bin\dist-release
rem    NativeAOT PGO     clean + a .mibc profile,      output bin\dist-pgo
rem    NativeAOT base    clean, baseline x86-64,       output bin\dist-baseline
rem
rem  Every build deploys the asset pack next to cuo.exe as the folder "pack".
rem  CUO_PACK wins, then the newest bin\packs\latest-* folder;
rem  otherwise the .7z volumes supply bin\packs\modernuo-client-assets.
rem
rem  A pack that predates the current pack revision (revision 1.2 needs
rem  skills.bin) is topped up before the build: Uo.Converter writes the
rem  missing sections from a UO install. The install is CUO_UO, else the
rem  manifest's sourcePath, else the Electronic Arts install folders.
rem
rem  Usage:  build.bat [debug|release|release-clean|aot|aot-clean|aot-pgo|
rem                     aot-baseline|test|clean|submodules|pack|all|settings]
rem          build.bat            (opens the menu)
rem
rem  Environment:
rem    CUO_NO_PAUSE=1   do not pause at the end
rem    CUO_YES=1        answer yes to the clean confirmation
rem    CUO_RID=<rid>    NativeAOT runtime identifier (default win-x64)
rem    CUO_PACK=<dir>   use this extracted pack folder instead of extracting
rem    CUO_UO=<dir>     UO install used to top up an outdated pack
rem    CUO_NOPACK=1     do not deploy the pack next to the build
rem    CUO_7Z=<exe>     use this 7-Zip or 7zr executable
rem ===========================================================================

setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0" || exit /b 1
title ModernUO client build

set "CHOICE="
set "FROM_CLI="
set "REPO=%CD%"
set "CLIENT=src\ClassicUO.Client\ClassicUO.Client.csproj"
set "CONVERTER=tools\Uo.Converter\Uo.Converter.csproj"
set "ASSETS_VOL=modernuo-client-assets.7z.001"
set "ASSETS_VOL2=modernuo-client-assets.7z.002"
set "PACK_CACHE=bin\packs\modernuo-client-assets"
if not defined CUO_PACK for /f "delims=" %%D in ('dir /b /ad /o-n "bin\packs\latest-*" 2^>nul') do if not defined CUO_PACK if exist "bin\packs\%%D\manifest.json" set "CUO_PACK=bin\packs\%%D"
if defined CUO_PACK set "CUO_PACK=%CUO_PACK:"=%"
if defined CUO_PACK set "PACK_CACHE=%CUO_PACK%"
if "%PACK_CACHE:~-1%"=="\" set "PACK_CACHE=%PACK_CACHE:~0,-1%"
if "%PACK_CACHE:~-1%"=="/" set "PACK_CACHE=%PACK_CACHE:~0,-1%"
if not defined CUO_RID set "CUO_RID=win-x64"

rem --- command line dispatch -------------------------------------------------
if not "%~1"=="" set "FROM_CLI=1"
if /i "%~1"=="debug"        set "CHOICE=1"
if /i "%~1"=="release"      set "CHOICE=2"
if /i "%~1"=="release-clean" set "CHOICE=3"
if /i "%~1"=="aot"          set "CHOICE=4"
if /i "%~1"=="aot-clean"    set "CHOICE=5"
if /i "%~1"=="aot-pgo"      set "CHOICE=6"
if /i "%~1"=="aot-baseline" set "CHOICE=7"
if /i "%~1"=="test"         set "CHOICE=8"
if /i "%~1"=="tests"        set "CHOICE=8"
if /i "%~1"=="clean"        set "CHOICE=9"
if /i "%~1"=="submodules"   set "CHOICE=S"
if /i "%~1"=="pack"         set "CHOICE=P"
if /i "%~1"=="all"          set "CHOICE=A"
if /i "%~1"=="settings"     set "CHOICE=L"

if defined CHOICE goto :dispatch
if defined FROM_CLI goto :usage
goto :menu

rem ===========================================================================
rem  Menu
rem ===========================================================================
:menu
cls
echo ===========================================================================
echo  ModernUO client - build
echo ===========================================================================
echo  Repo: "%REPO%"
echo.
echo   [1] Debug                 - JIT, dev tools,          bin\Debug
echo   [2] Release               - optimized JIT, dev tools, bin\Release
echo   [3] Release clean         - optimized JIT, no dev tools, bin\Release-clean
echo   [4] NativeAOT             - standalone exe, dev tools, bin\dist
echo   [5] NativeAOT clean       - standalone exe, no dev tools, bin\dist-release  [BEST]
echo   [6] NativeAOT + PGO       - clean + .mibc profile,  bin\dist-pgo
echo   [7] NativeAOT baseline    - clean, older CPUs without AVX2, bin\dist-baseline
echo   [8] Run tests
echo   [9] Clean build outputs
echo   [S] Init/update git submodules
echo   [P] Extract/update pack   - unpack the .7z volumes, top up an old pack
echo   [A] Build all             - Debug, Release, Release clean, NativeAOT clean
echo   [L] Client settings       - server IP, port and folder locations
echo   [Q] Quit
echo.
echo  Each build copies the asset pack next to cuo.exe as the folder "pack".
echo  NativeAOT needs the Visual Studio C++ build tools; they are found with vswhere.
echo.
set "CHOICE="
set /p "CHOICE=Select an option: "
if not defined CHOICE goto :menu
goto :dispatch

:dispatch
rem Every action routine returns 0 on success and 1 on failure, and helpers
rem pass that failure up with "if errorlevel 1 exit /b 1". Only this dispatcher
rem turns it into a script exit: a "goto :fail" inside a called label would
rem only leave that one call frame and resume the caller as if it had worked.
if /i "%CHOICE%"=="1" (
    call :build_debug
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="2" (
    call :build_release
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="3" (
    call :build_release_clean
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="4" (
    call :build_aot
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="5" (
    call :build_aot_clean
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="6" (
    call :build_aot_pgo
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="7" (
    call :build_aot_baseline
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="8" (
    call :run_tests
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="9" (
    call :clean_outputs
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="S" (
    call :setup_submodules
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="P" (
    call :prepare_pack
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="A" (
    call :build_all
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="L" (
    call :open_settings
    if errorlevel 1 goto :fail
    goto :after_action
)
if /i "%CHOICE%"=="Q" goto :quit

echo Unknown option: "%CHOICE%"
timeout /t 2 /nobreak >nul
goto :menu

:after_action
if defined FROM_CLI goto :done
goto :menu

:open_settings
powershell.exe -NoProfile -STA -ExecutionPolicy RemoteSigned -File "%REPO%\tools\ClientLauncher.ps1"
if not "%ERRORLEVEL%"=="0" exit /b 1
exit /b 0

rem ===========================================================================
rem  Builds
rem
rem  External tools are checked with a literal "%ERRORLEVEL%" comparison. dotnet
rem  exits with a negative HRESULT when it cannot resolve the SDK (global.json
rem  pins a version that is not installed), and "if errorlevel 1" reads that as
rem  success, which is how a build could once fail and still report "Output:".
rem ===========================================================================
:build_debug
call :preflight
if errorlevel 1 exit /b 1
call :build_output Debug true
if errorlevel 1 exit /b 1
call :check_output "%BUILD_OUT%"
if errorlevel 1 exit /b 1
call :pack_ready
if errorlevel 1 exit /b 1
echo.
echo === Debug build ===
dotnet build "%CLIENT%" -c Debug --nologo -p:CuoDevTools=true -fl -flp:"LogFile=bin\build-logs\debug.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" exit /b 1
call :deploy_pack "%BUILD_OUT%"
if errorlevel 1 exit /b 1
echo.
echo Output: "%BUILD_OUT%"
exit /b 0

:build_release
call :preflight
if errorlevel 1 exit /b 1
call :build_output Release true
if errorlevel 1 exit /b 1
call :check_output "%BUILD_OUT%"
if errorlevel 1 exit /b 1
call :pack_ready
if errorlevel 1 exit /b 1
echo.
echo === Release build - dev tools on ===
dotnet build "%CLIENT%" -c Release --nologo -p:CuoDevTools=true -fl -flp:"LogFile=bin\build-logs\release.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" exit /b 1
call :deploy_pack "%BUILD_OUT%"
if errorlevel 1 exit /b 1
echo.
echo Output: "%BUILD_OUT%"
exit /b 0

:build_release_clean
call :preflight
if errorlevel 1 exit /b 1
call :check_output "bin\Release-clean"
if errorlevel 1 exit /b 1
call :pack_ready
if errorlevel 1 exit /b 1
echo.
echo === Release build - dev tools off ===
dotnet build "%CLIENT%" -c Release --nologo -p:CuoDevTools=false -o "bin\Release-clean" -fl -flp:"LogFile=bin\build-logs\release-clean.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" exit /b 1
call :deploy_pack "bin\Release-clean"
if errorlevel 1 exit /b 1
echo.
echo Output: "%REPO%\bin\Release-clean"
exit /b 0

:build_aot
call :preflight
if errorlevel 1 exit /b 1
call :aot_prepare true "bin\dist"
if errorlevel 1 exit /b 1
call :pack_ready
if errorlevel 1 exit /b 1
echo.
echo === NativeAOT publish - dev tools on ===
echo Runtime: "%CUO_RID%"
dotnet publish "%CLIENT%" -c Release -r "%CUO_RID%" -o "bin\dist" --nologo -p:CuoDevTools=true %ILCENV% %MP3OPT% -fl -flp:"LogFile=bin\build-logs\aot.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" exit /b 1
call :deploy_pack "bin\dist"
if errorlevel 1 exit /b 1
echo.
echo Output: "%REPO%\bin\dist"
exit /b 0

:build_aot_clean
call :preflight
if errorlevel 1 exit /b 1
call :aot_prepare false "bin\dist-release"
if errorlevel 1 exit /b 1
call :pack_ready
if errorlevel 1 exit /b 1
echo.
echo === NativeAOT publish - dev tools off ===
echo Runtime: "%CUO_RID%"
dotnet publish "%CLIENT%" -c Release -r "%CUO_RID%" -o "bin\dist-release" --nologo -p:CuoDevTools=false %ILCENV% %MP3OPT% -fl -flp:"LogFile=bin\build-logs\aot-clean.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" exit /b 1
call :deploy_pack "bin\dist-release"
if errorlevel 1 exit /b 1
echo.
echo Output: "%REPO%\bin\dist-release"
exit /b 0

:build_aot_pgo
call :preflight
if errorlevel 1 exit /b 1
set "MIBC="
set /p "MIBC=Path to the .mibc profile (Enter to cancel): "
if not defined MIBC exit /b 0
set "MIBC=%MIBC:"=%"
if not exist "%MIBC%" (
    echo ERROR: profile not found: "%MIBC%"
    exit /b 1
)
call :aot_prepare false "bin\dist-pgo"
if errorlevel 1 exit /b 1
call :pack_ready
if errorlevel 1 exit /b 1
echo.
echo === NativeAOT publish - dev tools off, PGO profile ===
echo Runtime: "%CUO_RID%"
echo Profile: "%MIBC%"
dotnet publish "%CLIENT%" -c Release -r "%CUO_RID%" -o "bin\dist-pgo" --nologo -p:CuoDevTools=false -p:CuoMibcPath="%MIBC%" %ILCENV% %MP3OPT% -fl -flp:"LogFile=bin\build-logs\aot-pgo.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" exit /b 1
call :deploy_pack "bin\dist-pgo"
if errorlevel 1 exit /b 1
echo.
echo Output: "%REPO%\bin\dist-pgo"
exit /b 0

:build_aot_baseline
call :preflight
if errorlevel 1 exit /b 1
call :aot_prepare false "bin\dist-baseline"
if errorlevel 1 exit /b 1
call :pack_ready
if errorlevel 1 exit /b 1
echo.
echo === NativeAOT publish - dev tools off, baseline x86-64 ===
echo Runtime: "%CUO_RID%"
dotnet publish "%CLIENT%" -c Release -r "%CUO_RID%" -o "bin\dist-baseline" --nologo -p:CuoDevTools=false -p:IlcInstructionSet=x86-64 %ILCENV% %MP3OPT% -fl -flp:"LogFile=bin\build-logs\aot-baseline.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" exit /b 1
call :deploy_pack "bin\dist-baseline"
if errorlevel 1 exit /b 1
echo.
echo Output: "%REPO%\bin\dist-baseline"
exit /b 0

:build_all
call :build_debug
if errorlevel 1 exit /b 1
call :build_release
if errorlevel 1 exit /b 1
call :build_release_clean
if errorlevel 1 exit /b 1
call :build_aot_clean
if errorlevel 1 exit /b 1
echo.
echo All builds finished.
exit /b 0

rem ===========================================================================
rem  Helpers
rem ===========================================================================
:preflight
where dotnet >nul 2>nul
if errorlevel 1 (
    echo ERROR: dotnet was not found on PATH.
    echo        Install the SDK specified in global.json: https://dotnet.microsoft.com/download
    exit /b 1
)
if not exist "%CLIENT%" (
    echo ERROR: "%CLIENT%" was not found.
    echo        Run build.bat from the repository root.
    exit /b 1
)
echo Checking .NET SDK selected by global.json...
dotnet --version
if not "%ERRORLEVEL%"=="0" (
    echo ERROR: the SDK required by global.json is not available.
    echo        Install the requested SDK before building. Installed SDKs:
    dotnet --list-sdks
    exit /b 1
)
for %%P in ("external\FNA\FNA.Core.csproj" "external\FileEmbed\FileEmbed\FileEmbed.csproj") do (
    if not exist "%%~P" (
        echo ERROR: git submodule project "%%~P" is missing.
        echo        Run: git submodule update --init --recursive
        echo        or choose [S] in the menu.
        exit /b 1
    )
)
if not exist "bin\build-logs" mkdir "bin\build-logs"
if not exist "bin\build-logs" exit /b 1
exit /b 0

:build_output
set "BUILD_OUT="
set "OUTPUT_RID="
if not "%~3"=="" set "OUTPUT_RID=-p:RuntimeIdentifier=%~3"
set "OUTPUT_QUERY=%TEMP%\cuo-build-output-%RANDOM%-%RANDOM%.txt"
dotnet msbuild "%CLIENT%" -nologo -p:Configuration=%~1 -p:CuoDevTools=%~2 %OUTPUT_RID% -getProperty:TargetDir > "%OUTPUT_QUERY%"
if not "%ERRORLEVEL%"=="0" (
    type "%OUTPUT_QUERY%"
    del /q "%OUTPUT_QUERY%" >nul 2>nul
    exit /b 1
)
set /p "BUILD_OUT=" < "%OUTPUT_QUERY%"
del /q "%OUTPUT_QUERY%" >nul 2>nul
if not defined BUILD_OUT (
    echo ERROR: MSBuild did not return a client output directory.
    exit /b 1
)
exit /b 0

:check_output
if not exist "%~1\" exit /b 0
set "CHECK_OUTPUT=%~1"
powershell -NoProfile -Command "try { Get-ChildItem -LiteralPath $env:CHECK_OUTPUT -Recurse -File -ErrorAction Stop | Where-Object { $_.Extension -in '.exe', '.dll' } | ForEach-Object { $s = [IO.File]::Open($_.FullName, 'Open', 'ReadWrite', 'None'); $s.Dispose() }; exit 0 } catch { Write-Host ('ERROR: output is locked or not writable: ' + $_.Exception.Message); Write-Host 'Close the client using this folder, then try again. No files were changed by this check.'; exit 1 }"
if not "%ERRORLEVEL%"=="0" exit /b 1
exit /b 0

:aot_prepare
call :build_output Release %~1 "%CUO_RID%"
if errorlevel 1 exit /b 1
call :check_output "%BUILD_OUT%"
if errorlevel 1 exit /b 1
call :check_output "%~2"
if errorlevel 1 exit /b 1
set "ILCENV="
set "MP3OPT="
set "MP3LIB="
if /i "%CUO_RID%"=="win-x64" set "MP3LIB=external\x64-static\cuo_mp3.lib"
if /i "%CUO_RID%"=="linux-x64" set "MP3LIB=external\lib64-static\libcuo_mp3.a"
if /i "%CUO_RID:~0,4%"=="osx-" set "MP3LIB=external\osx-static\libcuo_mp3.a"

if defined MP3LIB if not exist "%MP3LIB%" (
    echo WARNING: static MP3 library not found: %MP3LIB%
    echo          Publishing without music. Build it with:
    echo            bash src/native/cuo_mp3/build-windows.sh
    set "MP3OPT=-p:CuoMp3Optional=true"
)

rem Give ILC some headroom without overriding an explicit user limit.
if not defined DOTNET_GCHeapHardLimit set "DOTNET_GCHeapHardLimit=0x200000000"

call :find_vcvars
if errorlevel 1 (
    echo ERROR: Visual Studio C++ tools were not found with vswhere.
    echo        Install Desktop development with C++ and a Windows SDK,
    echo        or choose Release for a JIT build that does not need them.
    exit /b 1
)
echo Using VC++ environment: "%VCVARS%"
call "%VCVARS%" >nul
if not "%ERRORLEVEL%"=="0" (
    echo ERROR: vcvars64.bat failed. NativeAOT was not started.
    exit /b 1
)
set "ILCENV=-p:IlcUseEnvironmentalTools=true"
exit /b 0

:find_vcvars
set "VCVARS="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" exit /b 1
for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS=%%i\VC\Auxiliary\Build\vcvars64.bat"
if not defined VCVARS exit /b 1
if not exist "%VCVARS%" exit /b 1
exit /b 0

:pack_ready
rem Builds deploy the pack, so settle it before compiling: extracting a stale
rem cache after a five-minute AOT publish helps nobody.
if /i "%CUO_NOPACK%"=="1" exit /b 0
call :prepare_pack quiet
if errorlevel 1 exit /b 1
exit /b 0

:prepare_pack
if exist "%PACK_CACHE%\manifest.json" (
    if /i not "%~1"=="quiet" echo Asset pack already extracted: "%PACK_CACHE%"
    call :ensure_pack_current
    if errorlevel 1 exit /b 1
    exit /b 0
)
if defined CUO_PACK (
    echo ERROR: selected pack has no manifest.json: "%PACK_CACHE%"
    echo        Point CUO_PACK at a complete pack folder. Nothing was changed.
    exit /b 1
)
echo.
echo === Asset pack ===
if not exist "%ASSETS_VOL%" (
    echo ERROR: "%ASSETS_VOL%" was not found in "%REPO%".
    echo        Put modernuo-client-assets.7z.001 and .002 in the repo root,
    echo        or set CUO_PACK to an already extracted pack folder.
    exit /b 1
)
if not exist "%ASSETS_VOL2%" (
    echo ERROR: "%ASSETS_VOL2%" was not found in "%REPO%".
    echo        The split archive needs both volumes in the repo root.
    exit /b 1
)
call :find_7zip
if errorlevel 1 (
    echo ERROR: no 7-Zip executable is available.
    echo        Install 7-Zip or set CUO_7Z to a 7z.exe/7zr.exe.
    exit /b 1
)
echo Extracting "%ASSETS_VOL%" to "%PACK_CACHE%" - one time, about 1.2 GB...
if not exist "%PACK_CACHE%" mkdir "%PACK_CACHE%"
if not exist "%PACK_CACHE%" exit /b 1
"%SEVENZIP%" x "%ASSETS_VOL%" -o"%PACK_CACHE%" -y
if not "%ERRORLEVEL%"=="0" (
    echo ERROR: 7-Zip extraction failed.
    exit /b 1
)
if not exist "%PACK_CACHE%\manifest.json" (
    echo ERROR: extraction finished but "%PACK_CACHE%\manifest.json" is missing.
    exit /b 1
)
echo Asset pack ready: "%PACK_CACHE%"
call :ensure_pack_current
if errorlevel 1 exit /b 1
exit /b 0

:ensure_pack_current
rem The cache came from the .7z volumes, which are only rebuilt when the pack
rem format changes. A cache that predates the current revision is topped up in
rem place: the client refuses a pack without skills.bin (revision 1.2).
if /i "%CUO_NOPACK%"=="1" exit /b 0
if not exist "%PACK_CACHE%\manifest.json" exit /b 0
call :pack_missing_stages
if not defined PACK_STAGES exit /b 0
echo.
echo Asset pack is out of date: missing %PACK_STAGES% in "%PACK_CACHE%".
if defined CUO_PACK (
    echo CUO_PACK is set, so the pack is left untouched: point it at a complete
    echo pack, or top it up yourself with the command below.
    goto :pack_update_failed
)
call :find_uo_install
if not defined UO_DIR goto :pack_no_install
echo Updating the pack from "%UO_DIR%" ...
dotnet run -c Release --project "%CONVERTER%" -- --uo "%UO_DIR%" --out "%PACK_CACHE%" --only %PACK_STAGES%
if "%ERRORLEVEL%"=="0" goto :pack_converted
echo WARNING: Uo.Converter reported failures. It verifies the whole pack against
echo          the source install, so sections this run did not touch can fail
echo          when that install differs in version from the one the pack came from.
:pack_converted
call :pack_missing_stages
if defined PACK_STAGES goto :pack_update_failed
echo Asset pack updated: "%PACK_CACHE%"
exit /b 0

:pack_missing_stages
rem Sets PACK_STAGES to the Uo.Converter sections needed to complete the pack,
rem empty when every required file is there. Keep in step with PackAssets.Open.
set "PACK_STAGES="
if not exist "%PACK_CACHE%\tiledata.bin" call :add_stage tiledata
if not exist "%PACK_CACHE%\hues_raw.bin" call :add_stage hues
if not exist "%PACK_CACHE%\radarcol.bin" call :add_stage hues
if not exist "%PACK_CACHE%\multis.bin" call :add_stage data
if not exist "%PACK_CACHE%\lights.bin" call :add_stage data
if not exist "%PACK_CACHE%\tileart.bin" call :add_stage data
if not exist "%PACK_CACHE%\equipconv.bin" call :add_stage data
if not exist "%PACK_CACHE%\art\sprites.bin" call :add_stage art
if not exist "%PACK_CACHE%\tex\texmaps.bin" call :add_stage tex
if not exist "%PACK_CACHE%\anim\anim.bin" call :add_stage anims
if not exist "%PACK_CACHE%\anim\palettes.bin" call :add_stage anims
if not exist "%PACK_CACHE%\anim\animdata.bin" call :add_stage anims
if not exist "%PACK_CACHE%\skills.bin" call :add_stage skills
exit /b 0

:add_stage
if not defined PACK_STAGES (
    set "PACK_STAGES=%~1"
    exit /b 0
)
echo ,%PACK_STAGES%, | findstr /i /c:",%~1," >nul
if errorlevel 1 set "PACK_STAGES=%PACK_STAGES%,%~1"
exit /b 0

:find_uo_install
rem Sets UO_DIR: CUO_UO, then the install the pack was converted from, then the
rem EA folders. A folder counts when it holds skills.mul or Skills.idx.
set "UO_DIR="
if defined CUO_UO set "CUO_UO=%CUO_UO:"=%"
if defined CUO_UO call :accept_uo_dir "%CUO_UO%"
if defined UO_DIR exit /b 0
if exist "%PACK_CACHE%\manifest.json" for /f "usebackq delims=" %%i in (`powershell -NoProfile -Command "try { (Get-Content -LiteralPath (Join-Path $env:PACK_CACHE 'manifest.json') -Raw ^| ConvertFrom-Json).sourcePath } catch { }"`) do call :accept_uo_dir "%%i"
if defined UO_DIR exit /b 0
call :accept_uo_dir "%ProgramFiles(x86)%\Electronic Arts\Ultima Online Classic"
if defined UO_DIR exit /b 0
call :accept_uo_dir "%ProgramFiles%\Electronic Arts\Ultima Online Classic"
if defined UO_DIR exit /b 0
call :accept_uo_dir "%ProgramFiles(x86)%\Electronic Arts\Ultima Online"
exit /b 0

:accept_uo_dir
if not defined UO_DIR if exist "%~1\skills.mul" set "UO_DIR=%~1"
if not defined UO_DIR if exist "%~1\Skills.idx" set "UO_DIR=%~1"
exit /b 0

:pack_no_install
echo ERROR: the asset pack cannot be completed without a UO install.
echo        Missing sections: %PACK_STAGES%
echo        Point CUO_UO at a UO client folder that has skills.mul and Skills.idx:
echo          set CUO_UO=C:\Ultima Online Classic
echo        or extract a newer pack. Nothing was deployed.
exit /b 1

:pack_update_failed
echo ERROR: the asset pack is incomplete: missing %PACK_STAGES% in "%PACK_CACHE%"
echo        Convert it by hand:
echo          dotnet run -c Release --project %CONVERTER% -- --uo ^<uo-install^> --out "%PACK_CACHE%" --only %PACK_STAGES%
echo        or set CUO_PACK to a complete pack folder.
exit /b 1

:find_7zip
set "SEVENZIP="
if defined CUO_7Z set "CUO_7Z=%CUO_7Z:"=%"
if defined CUO_7Z if exist "%CUO_7Z%" set "SEVENZIP=%CUO_7Z%"
if defined SEVENZIP exit /b 0
for /f "delims=" %%i in ('where 7z.exe 2^>nul') do if not defined SEVENZIP set "SEVENZIP=%%i"
for /f "delims=" %%i in ('where 7zr.exe 2^>nul') do if not defined SEVENZIP set "SEVENZIP=%%i"
if defined SEVENZIP exit /b 0
if exist "%ProgramFiles%\7-Zip\7z.exe" set "SEVENZIP=%ProgramFiles%\7-Zip\7z.exe"
if defined SEVENZIP exit /b 0
if exist "%ProgramFiles(x86)%\7-Zip\7z.exe" set "SEVENZIP=%ProgramFiles(x86)%\7-Zip\7z.exe"
if defined SEVENZIP exit /b 0
if exist "bin\.tools\7zr.exe" set "SEVENZIP=bin\.tools\7zr.exe"
if defined SEVENZIP exit /b 0
echo 7-Zip was not found; downloading the standalone 7zr.exe...
if not exist "bin\.tools" mkdir "bin\.tools"
powershell -NoProfile -Command "try { Invoke-WebRequest -Uri 'https://www.7-zip.org/a/7zr.exe' -OutFile (Join-Path $env:REPO 'bin\.tools\7zr.exe') -UseBasicParsing -ErrorAction Stop; exit 0 } catch { Write-Error $_; exit 1 }"
if errorlevel 1 (
    echo ERROR: could not download 7zr.exe.
    echo        Install 7-Zip or set CUO_7Z to a 7z.exe/7zr.exe.
    exit /b 1
)
if not exist "bin\.tools\7zr.exe" exit /b 1
set "SEVENZIP=bin\.tools\7zr.exe"
exit /b 0

:deploy_pack
set "PACK_OUT=%~1"
if not exist "%PACK_OUT%\cuo.exe" (
    echo ERROR: built executable not found: "%PACK_OUT%\cuo.exe"
    exit /b 1
)
if /i "%CUO_NOPACK%"=="1" exit /b 0
call :check_output "%PACK_OUT%"
if errorlevel 1 exit /b 1
call :prepare_pack quiet
if errorlevel 1 exit /b 1
for %%I in ("%PACK_CACHE%") do set "PACK_SRC_ABS=%%~fI"
for %%I in ("%PACK_OUT%\pack") do set "PACK_DST_ABS=%%~fI"
if /i "%PACK_SRC_ABS%"=="%PACK_DST_ABS%" exit /b 0
echo Deploying asset pack from "%PACK_CACHE%" to "%PACK_OUT%\pack" ...
robocopy "%PACK_CACHE%" "%PACK_OUT%\pack" /MIR /MT:16 /R:2 /W:1 /NFL /NDL /NJH /NJS /NP
if errorlevel 8 (
    echo ERROR: robocopy failed while deploying the asset pack.
    exit /b 1
)
if not exist "%PACK_OUT%\pack\skills.bin" (
    echo ERROR: the deployed pack has no skills.bin; the client refuses such a pack.
    exit /b 1
)
exit /b 0

:run_tests
call :preflight
if errorlevel 1 exit /b 1
if not defined CUO_TEST_PACK if exist "%PACK_CACHE%\manifest.json" for %%I in ("%PACK_CACHE%") do set "CUO_TEST_PACK=%%~fI"
set "TEST_FAILED="
echo.
echo === Tests ===
if defined CUO_TEST_PACK echo Test pack: "%CUO_TEST_PACK%"
dotnet test tests\ClassicUO.UnitTests -c Release --nologo -fl -flp:"LogFile=bin\build-logs\client-tests.log;Verbosity=normal"
if not "%ERRORLEVEL%"=="0" set "TEST_FAILED=1"
rem Converter test collections share the static Verify.Failures queue.
dotnet test tests\Uo.Converter.Tests -c Release --nologo -fl -flp:"LogFile=bin\build-logs\converter-tests.log;Verbosity=normal" -- xUnit.ParallelizeTestCollections=false
if not "%ERRORLEVEL%"=="0" set "TEST_FAILED=1"
powershell.exe -NoProfile -STA -ExecutionPolicy RemoteSigned -File "%REPO%\tests\ClientLauncher.Tests.ps1"
if not "%ERRORLEVEL%"=="0" set "TEST_FAILED=1"
if defined TEST_FAILED exit /b 1
echo.
echo Tests passed.
exit /b 0

:clean_outputs
if /i "%CUO_YES%"=="1" goto :clean_do
choice /c YN /n /m "Delete Debug, Release, nodev, Release-clean and NativeAOT build outputs? [Y/N] "
if errorlevel 2 exit /b 0
if not "%ERRORLEVEL%"=="1" exit /b 1
:clean_do
call :preflight
if errorlevel 1 exit /b 1
for %%D in ("bin\Debug" "bin\Debug-nodev" "bin\Release" "bin\Release-nodev" "bin\Release-clean" "bin\dist" "bin\dist-release" "bin\dist-pgo" "bin\dist-baseline") do (
    call :check_output "%%~D"
    if errorlevel 1 exit /b 1
)
call :clean_configuration Debug true
if errorlevel 1 exit /b 1
call :clean_configuration Release true
if errorlevel 1 exit /b 1
call :clean_configuration Debug false
if errorlevel 1 exit /b 1
call :clean_configuration Release false
if errorlevel 1 exit /b 1
for %%D in ("bin\Debug" "bin\Debug-nodev" "bin\Release" "bin\Release-nodev" "bin\Release-clean" "bin\dist" "bin\dist-release" "bin\dist-pgo" "bin\dist-baseline") do (
    if exist "%%~D" (
        echo Removing "%%~D"
        rmdir /s /q "%%~D"
        if exist "%%~D" (
            echo ERROR: could not remove "%%~D". Cleanup is incomplete.
            exit /b 1
        )
    )
)
echo Build outputs removed. The extracted pack cache was kept.
exit /b 0

:clean_configuration
dotnet clean "%CLIENT%" -c %~1 --nologo -p:CuoDevTools=%~2
if not "%ERRORLEVEL%"=="0" exit /b 1
exit /b 0

:setup_submodules
where git >nul 2>nul
if errorlevel 1 (
    echo ERROR: git was not found on PATH.
    exit /b 1
)
echo.
echo === Updating git submodules ===
git submodule update --init --recursive
if not "%ERRORLEVEL%"=="0" exit /b 1
echo.
echo Submodules updated.
exit /b 0

rem ===========================================================================
rem  Exit
rem ===========================================================================
:usage
echo.
echo Usage: build.bat [option]
echo.
echo   debug, release, release-clean, aot, aot-clean, aot-pgo,
echo   aot-baseline, test, clean, submodules, pack, all, settings
echo.
echo Run without an option for the menu.
goto :quit

:done
echo.
echo Completed successfully.
if not defined CUO_NO_PAUSE pause
goto :quit

:fail
rem Reached only from :dispatch, which runs without a call frame, so this exit
rem leaves the whole script rather than one subroutine.
echo.
echo Build failed.
if exist "bin\build-logs\" echo Build logs: "%REPO%\bin\build-logs"
if not defined CUO_NO_PAUSE pause
endlocal & exit /b 1

:quit
endlocal & exit /b 0
