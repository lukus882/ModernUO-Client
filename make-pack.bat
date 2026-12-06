@echo off
rem ===========================================================================
rem  ModernUO client - asset pack builder
rem
rem  Converts a UO client folder into a complete asset pack under bin\packs and
rem  prints the manifest provenance when it finishes. The pack is the client's
rem  only source of art, texmaps, maps, statics, tiledata and hues at runtime;
rem  the UO folder itself is never read. A pack converted from a shard's files
rem  therefore carries that shard's map edits into every server the client
rem  connects to, whatever the client's file settings say. sourcePath in the
rem  printed manifest is the receipt that the pack is what its name claims.
rem
rem  Usage:  make-pack.bat [uo-dir] [pack-dir]
rem          make-pack.bat verify [pack-dir] [uo-dir]
rem
rem  verify checks an existing pack. Conversion records the client folder and the
rem  client version in the manifest, and --verify-only re-reads the client folder
rem  to resolve the version and the tiledata layout again, so a pack can only be
rem  verified against an install. verify takes the manifest's own sourcePath
rem  first, so it checks the pack against the files it claims to come from; pass
rem  an install as the third argument (or set CUO_UO) to check it against
rem  different files instead - that is how a pack built from one client but
rem  labelled another shows up.
rem
rem  Environment:
rem    CUO_UO=<dir>              UO install to convert (argument 1 wins)
rem    CUO_PACK=<dir>            output folder (argument 2 wins)
rem    CUO_PACK_VERSION=x.y.z.w  client version to convert for, overriding the
rem                              version read from client.exe (argument: --client-version).
rem                              Accepted as 3 or 4 dotted numbers, each 0-255,
rem                              with optional trailing letters such as 4.0.11c.
rem                              4.0.11c is the oldest the converter supports.
rem                              Below 7.0.9.0 the static diffs are not baked and
rem                              tiledata.mul is read in its 32-bit flag layout,
rem                              below 6.0.0.0 the land diffs are not baked and
rem                              facet 1 uses the older file index - so a version
rem                              has to match the files that are really there.
rem                              The check is on the file sizes: tiledata.mul is
rem                              3,188,736 bytes in current official installs,
rem                              which fits only the 7.0.9+ layout, so declaring
rem                              an older version against such a folder is refused.
rem    CUO_PACK_SETTINGS=<file>  settings.json whose "clientversion" key sets the
rem                              version, for when client.exe is not the reference.
rem    CUO_PACK_YES=1            do not ask before converting
rem    CUO_PACK_NO_DIFFS=1       skip mapdif/stadif, i.e. no legacy Ultima Live diffs
rem    CUO_PACK_ALLOW_SHARD=1    convert a source that holds raw map*.mul land files
rem
rem  build.bat takes the newest bin\packs\latest-* folder that has a
rem  manifest.json, so a pack written under that name is picked up by the next
rem  build without any setting. Default output is bin\packs\latest-<yyyymmdd>.
rem ===========================================================================

setlocal EnableExtensions DisableDelayedExpansion
cd /d "%~dp0" || exit /b 1
title ModernUO asset pack

set "REPO=%CD%"
set "CONVERTER=tools\Uo.Converter\Uo.Converter.csproj"

if exist "%CONVERTER%" goto :have_dotnet_check
echo ERROR: converter project not found: "%CONVERTER%"
echo        Run this script from the repository root.
exit /b 1

:have_dotnet_check
where dotnet >nul 2>nul
if not errorlevel 1 goto :pick_mode
echo ERROR: dotnet was not found on PATH.
echo        Install the SDK specified in global.json.
exit /b 1

:pick_mode
if /i "%~1"=="verify" goto :verify_mode
goto :resolve_uo

rem ---------------------------------------------------------------------------
rem  verify
rem ---------------------------------------------------------------------------

:verify_mode
set "PACK_DIR=%~2"
if not defined PACK_DIR if defined CUO_PACK set "PACK_DIR=%CUO_PACK:"=%"
if not defined PACK_DIR set "PACK_DIR=bin\packs\modernuo-client-assets"
if exist "%PACK_DIR%\" goto :verify_manifest
echo ERROR: no pack folder at "%PACK_DIR%".
exit /b 1

:verify_manifest
if exist "%PACK_DIR%\manifest.json" goto :verify_source
echo ERROR: no manifest.json in "%PACK_DIR%" - nothing to verify.
exit /b 1

:verify_source
set "UO_DIR="
if not "%~3"=="" goto :verify_source_arg
if defined CUO_UO call :accept_uo_dir "%CUO_UO%"
if defined UO_DIR goto :verify_run
for /f "usebackq delims=" %%i in (`powershell -NoProfile -Command "try { (Get-Content -LiteralPath (Join-Path $env:PACK_DIR 'manifest.json') -Raw ^| ConvertFrom-Json).sourcePath } catch { }"`) do call :accept_uo_dir "%%i"
if defined UO_DIR goto :verify_run
call :accept_uo_dir "%ProgramFiles(x86)%\Electronic Arts\Ultima Online Classic"
if defined UO_DIR goto :verify_run
call :accept_uo_dir "%ProgramFiles%\Electronic Arts\Ultima Online Classic"
if defined UO_DIR goto :verify_run
echo ERROR: verification needs a UO install, to resolve the client version and the
echo        tiledata layout the pack was built against. Point CUO_UO at one:
echo          set CUO_UO=C:\Program Files (x86)\Electronic Arts\Ultima Online Classic
echo        or pass it as the third argument: make-pack.bat verify pack-dir uo-dir
exit /b 1

:verify_source_arg
call :accept_uo_dir "%~3"
if defined UO_DIR goto :verify_run
echo ERROR: "%~3" is not a UO client folder: it has neither skills.mul nor Skills.idx.
exit /b 1

:verify_run
call :receipt "%PACK_DIR%"
echo.
echo === Verifying pack "%PACK_DIR%" against "%UO_DIR%" ===
dotnet run -c Release --project "%CONVERTER%" -- --uo "%UO_DIR%" --out "%PACK_DIR%" --verify-only
if not errorlevel 1 goto :verify_ok
echo.
echo ERROR: verification failed for "%PACK_DIR%" - do not ship this pack.
exit /b 1

:verify_ok
echo.
echo Pack verified: "%PACK_DIR%"
goto :finish

rem ---------------------------------------------------------------------------
rem  convert
rem ---------------------------------------------------------------------------

:resolve_uo
rem A folder counts as a UO install when it holds skills.mul or Skills.idx.
set "UO_DIR="
if not "%~1"=="" goto :accept_arg
goto :uo_auto

:accept_arg
call :accept_uo_dir "%~1"
if defined UO_DIR goto :check_source
echo ERROR: "%~1" is not a UO client folder: it has neither skills.mul nor Skills.idx.
echo        A shard export folder is not a client install; point this script at the
echo        client the pack should be built from.
exit /b 1

:uo_auto
if defined CUO_UO call :accept_uo_dir "%CUO_UO%"
if defined UO_DIR goto :check_source
call :accept_uo_dir "%ProgramFiles(x86)%\Electronic Arts\Ultima Online Classic"
if defined UO_DIR goto :check_source
call :accept_uo_dir "%ProgramFiles%\Electronic Arts\Ultima Online Classic"
if defined UO_DIR goto :check_source
call :accept_uo_dir "%ProgramFiles(x86)%\Electronic Arts\Ultima Online"
if defined UO_DIR goto :check_source
echo ERROR: no UO install found.
echo        Set CUO_UO to a client folder that has skills.mul and Skills.idx:
echo          set CUO_UO=C:\Program Files (x86)\Electronic Arts\Ultima Online Classic
echo        or pass it as the first argument: make-pack.bat "C:\Ultima Online Classic"
exit /b 1

:accept_uo_dir
if defined UO_DIR exit /b 0
if exist "%~1\skills.mul" goto :accept_uo_yes
if exist "%~1\Skills.idx" goto :accept_uo_yes
exit /b 0
:accept_uo_yes
set "UO_DIR=%~1"
exit /b 0

:check_source
rem Modern official installs ship mapNLegacyMUL.uop; raw map*.mul land files mean
rem the folder was filled from a shard, whose maps hold that shard's edits.
set "RAW_LAND="
for %%F in (map0.mul map1.mul map2.mul) do if exist "%UO_DIR%\%%F" set "RAW_LAND=1"
set "SNAPSHOTS="
if exist "%UO_DIR%\UltimaLive" set "SNAPSHOTS=1"
for %%F in ("%UO_DIR%\*.live") do set "SNAPSHOTS=1"
if not defined RAW_LAND if not defined SNAPSHOTS goto :plan
if /i "%CUO_PACK_ALLOW_SHARD%"=="1" goto :plan
echo WARNING: "%UO_DIR%" does not look like a clean official install.
if defined RAW_LAND echo          It has raw land files - map0.mul and friends. Modern official
if defined RAW_LAND echo          installs ship map0LegacyMUL.uop instead, so these are shard maps
if defined RAW_LAND echo          with the shard's terrain and static edits baked in.
if defined SNAPSHOTS echo          It also holds UltimaLive data an export would have left behind.
echo.
echo          Converting it bakes those edits into the pack, and the pack is the only
echo          map source the client has - every server you connect to then shows them.
echo          Set CUO_PACK_ALLOW_SHARD=1 to convert this folder anyway.
exit /b 1

:plan
set "PACK_DIR=%~2"
if not defined PACK_DIR if defined CUO_PACK set "PACK_DIR=%CUO_PACK:"=%"
if defined PACK_DIR goto :plan_target
for /f %%i in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd"') do set "STAMP=%%i"
set "PACK_DIR=bin\packs\latest-%STAMP%"

:plan_target
if "%PACK_DIR:~-1%"=="\" set "PACK_DIR=%PACK_DIR:~0,-1%"
if exist "%PACK_DIR%\manifest.json" goto :plan_clobber
if exist "%PACK_DIR%\" goto :plan_notempty
goto :plan_opts

:plan_clobber
echo ERROR: "%PACK_DIR%" is already a converted pack.
echo        A pack is never rebuilt over its own name: pass a fresh folder as
echo        argument 2, or set CUO_PACK. Use "make-pack.bat verify" to check this one.
exit /b 1

:plan_notempty
dir /b "%PACK_DIR%" 2>nul | findstr /r "." >nul
if errorlevel 1 goto :plan_opts
echo ERROR: "%PACK_DIR%" is not empty and has no manifest.json.
echo        The converter refuses such a folder rather than delete unknown files.
exit /b 1

:plan_opts
set "VEROPT="
if defined CUO_PACK_VERSION set "VEROPT=--client-version %CUO_PACK_VERSION%"
set "SETOPT="
if defined CUO_PACK_SETTINGS set "SETOPT=--cuo-settings "%CUO_PACK_SETTINGS%""
set "DIFFOPT="
if /i "%CUO_PACK_NO_DIFFS%"=="1" set "DIFFOPT=--no-map-diffs"

echo.
echo === Asset pack for a fresh install ===
echo   UO install : "%UO_DIR%"
echo   Pack output: "%PACK_DIR%"
if defined CUO_PACK_VERSION goto :plan_ver_declared
echo   Client ver : auto-detected from client.exe
goto :plan_ver_done
:plan_ver_declared
echo   Client ver : %CUO_PACK_VERSION% (declared, so client.exe is not consulted)
:plan_ver_done
if defined CUO_PACK_SETTINGS echo   Settings   : "%CUO_PACK_SETTINGS%"
echo   Diffs      : legacy mapdif/stadif applied, as ModernUO does
if defined DIFFOPT echo   Diffs      : mapdif/stadif skipped
echo   Stages     : full conversion
echo.
echo A full conversion reads the whole client and takes a while on a spinning disk.
if /i "%CUO_PACK_YES%"=="1" goto :convert
choice /c YN /n /m "Convert now? [Y/N] "
if errorlevel 2 exit /b 1

:convert
echo.
dotnet run -c Release --project "%CONVERTER%" -- --uo "%UO_DIR%" --out "%PACK_DIR%" %VEROPT% %SETOPT% %DIFFOPT%
if not errorlevel 1 goto :convert_verify
echo.
echo ERROR: conversion failed. "%PACK_DIR%" was not completed.
exit /b 1

:convert_verify
echo.
echo === Verifying ===
dotnet run -c Release --project "%CONVERTER%" -- --uo "%UO_DIR%" --out "%PACK_DIR%" %VEROPT% %SETOPT% --verify-only
if not errorlevel 1 goto :convert_done
echo.
echo ERROR: the pack was written but does not verify. Do not ship it.
exit /b 1

:convert_done
echo.
call :receipt "%PACK_DIR%"
echo.
echo Pack ready: "%REPO%\%PACK_DIR%"
echo   build.bat uses it automatically as the newest bin\packs\latest-* folder,
echo   or point an install at it with "pack" in that folder's settings.json.
goto :finish

rem ---------------------------------------------------------------------------
rem  receipt: what a pack was built from, so a name can be checked against its source
rem ---------------------------------------------------------------------------

:receipt
set "RECEIPT_DIR=%~f1"
powershell -NoProfile -Command "try { $d = Get-Content -LiteralPath (Join-Path $env:RECEIPT_DIR 'manifest.json') -Raw | ConvertFrom-Json; Write-Host '  built from : ' $d.sourcePath; Write-Host '  client     : ' $d.sourceClientVersion; Write-Host '  created    : ' $d.created; Write-Host '  entries    : ' $d.files.Count } catch { Write-Host '  ERROR: manifest.json unreadable: ' $_.Exception.Message; exit 1 }"
if not "%ERRORLEVEL%"=="0" exit /b 1
set "REQ=tiledata.bin,hues_raw.bin,radarcol.bin,multis.bin,lights.bin,tileart.bin,equipconv.bin,art/sprites.bin,tex/texmaps.bin,anim/anim.bin,anim/palettes.bin,anim/animdata.bin,skills.bin"
powershell -NoProfile -Command "$req = $env:REQ -split ','; $miss = @(); foreach ($r in $req) { if (-not (Test-Path -LiteralPath (Join-Path $env:RECEIPT_DIR $r.Replace('/','\')))) { $miss += $r } }; if ($miss.Count) { Write-Host '  MISSING    : ' ($miss -join ', ') } else { Write-Host '  required   : all present' }; $sum = (Get-ChildItem -LiteralPath $env:RECEIPT_DIR -Recurse -File | Measure-Object Length -Sum).Sum; Write-Host '  size       : ' ([math]::Round($sum/1GB, 2)) 'GiB'"
exit /b 0

:finish
if /i "%CUO_NO_PAUSE%"=="1" exit /b 0
echo.
pause
exit /b 0
