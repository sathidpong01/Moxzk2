@echo off
setlocal EnableExtensions EnableDelayedExpansion
chcp 65001 >nul
title Moxzk Rust - Dev Runner

cd /d "%~dp0"

rem Ensure cargo is available even when double-clicked from Explorer
where cargo >nul 2>&1
if errorlevel 1 (
    if exist "%USERPROFILE%\.cargo\bin\cargo.exe" (
        set "PATH=%USERPROFILE%\.cargo\bin;%PATH%"
    ) else (
        echo [ERROR] Cargo not found in PATH or %USERPROFILE%\.cargo\bin
        echo Please install Rust toolchain from https://rustup.rs/
        pause
        exit /b 1
    )
)

rem Parse optional --release flag while preserving any .mzk or extra args
set "BUILD_PROFILE=debug"
set "CARGO_FLAGS="
set "APP_ARGS="
:parse_args
if "%~1"=="" goto done_args
if /I "%~1"=="--release" (
    set "BUILD_PROFILE=release"
    set "CARGO_FLAGS=--release"
) else (
    set "APP_ARGS=!APP_ARGS! "%~1""
)
shift
goto parse_args
:done_args

rem Close any existing moxzk.exe so Cargo can replace the binary cleanly
tasklist /FI "IMAGENAME eq moxzk.exe" 2>nul | find /I "moxzk.exe" >nul
if not errorlevel 1 (
    echo [INFO] Closing running moxzk.exe...
    taskkill /F /IM moxzk.exe >nul 2>&1
    timeout /t 1 /nobreak >nul
)

rem Auto-detect Moxzk.DetectWorker.exe if MOXZK_RUST_DETECT_WORKER is not already set
if not defined MOXZK_RUST_DETECT_WORKER (
    for /d %%D in ("artifacts\windows\Moxzk-Rust-*") do (
        if exist "%%~fD\detect-worker\Moxzk.DetectWorker.exe" (
            set "MOXZK_RUST_DETECT_WORKER=%%~fD\detect-worker\Moxzk.DetectWorker.exe"
        )
    )
)
if not defined MOXZK_RUST_DETECT_WORKER (
    for /d %%D in ("..\Moxzk Rust\artifacts\windows\Moxzk-Rust-*") do (
        if exist "%%~fD\detect-worker\Moxzk.DetectWorker.exe" (
            set "MOXZK_RUST_DETECT_WORKER=%%~fD\detect-worker\Moxzk.DetectWorker.exe"
        )
    )
)

echo ==================================================
echo  Moxzk Rust Dev Runner (%BUILD_PROFILE%)
echo  Dir: %CD%
if defined MOXZK_RUST_DETECT_WORKER (
    echo  Worker: %MOXZK_RUST_DETECT_WORKER%
) else (
    echo  Worker: not detected (UI/editor/Google still work)
)
echo ==================================================
echo.
echo [1/2] Building latest changes...
cargo build %CARGO_FLAGS%
if errorlevel 1 (
    echo.
    echo [ERROR] Build failed! Check the compiler output above.
    pause
    exit /b 1
)

set "EXE_PATH=%CD%\target\%BUILD_PROFILE%\moxzk.exe"
if not exist "%EXE_PATH%" (
    echo [ERROR] Binary not found at "%EXE_PATH%"
    pause
    exit /b 1
)

echo.
echo [2/2] Launching Moxzk Rust...
start "" "%EXE_PATH%" %APP_ARGS%
exit /b 0
