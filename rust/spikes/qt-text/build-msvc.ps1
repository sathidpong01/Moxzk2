# Run from repository root after the portable SDKs described in README are extracted.
$ErrorActionPreference = 'Stop'
$qtProbeRoot = (Resolve-Path "$PSScriptRoot/../../..").Path
$qtMsvcSdk = "$qtProbeRoot/build/qt-text-sdk/qt-6.11.2-msvc"
$qtMsvcRoot = "$qtProbeRoot/build/qt-text-sdk/msvc-winsysroot"
$qtCrtRoot = "$qtMsvcRoot/VC/Tools/MSVC/14.44.17.14"
$qtWinInclude = "$qtMsvcRoot/Windows Kits/10/Include/10.0.26100"
$qtWinLib = "$qtMsvcRoot/Windows Kits/10/Lib/10.0.26100"
$qtCompilerBin = "$qtProbeRoot/build/rust-tools/llvm-mingw-20261006-msvcrt-x86_64/bin"
$qtNativeOutput = "$qtProbeRoot/build/qt-text-native-msvc"
New-Item -ItemType Directory -Force $qtNativeOutput | Out-Null
$qtCompileArgs = @('--target=x86_64-pc-windows-msvc', '-fms-compatibility-version=19.44', '-fms-runtime-lib=dll', '-std=c++17', '-O2', '-Wall', '-Wextra', '-Werror', '-DNDEBUG', '-DQT_NO_DEBUG', '-DQT_WIDGETS_LIB', '-DQT_GUI_LIB', '-DQT_CORE_LIB', '-isystem', "$qtCrtRoot/include", '-isystem', "$qtWinInclude/ucrt", '-isystem', "$qtWinInclude/shared", '-isystem', "$qtWinInclude/um", '-isystem', "$qtMsvcSdk/include", '-isystem', "$qtMsvcSdk/include/QtCore", '-isystem', "$qtMsvcSdk/include/QtGui", '-isystem', "$qtMsvcSdk/include/QtWidgets")
foreach ($qtSource in @('bridge', 'editor', 'credentials', 'settings')) {
    & "$qtCompilerBin/clang++.exe" @qtCompileArgs -c "$PSScriptRoot/native/$qtSource.cpp" -o "$qtNativeOutput/$qtSource.obj"
    if ($LASTEXITCODE -ne 0) { throw "Native Qt MSVC-compatible compilation failed: $qtSource" }
}
& "$qtCompilerBin/ld.lld.exe" -flavor link /dll "/out:$qtNativeOutput/libmoxzk_qt_text.dll" "/implib:$qtNativeOutput/moxzk_qt_text.lib" /machine:x64 "/libpath:$qtCrtRoot/lib/x64" "/libpath:$qtWinLib/ucrt/x64" "/libpath:$qtWinLib/um/x64" "/libpath:$qtMsvcSdk/lib" "$qtNativeOutput/bridge.obj" "$qtNativeOutput/editor.obj" "$qtNativeOutput/credentials.obj" "$qtNativeOutput/settings.obj" Qt6Core.lib Qt6Gui.lib Qt6Widgets.lib kernel32.lib advapi32.lib /defaultlib:msvcrt /defaultlib:msvcprt /defaultlib:oldnames
if ($LASTEXITCODE -ne 0) { throw 'Native Qt MSVC-compatible link failed' }
'LIBRARY libmoxzk_qt_text.dll','EXPORTS','moxzk_qt_render','moxzk_qt_compose','moxzk_qt_encode','moxzk_qt_translation_labels','moxzk_qt_search','moxzk_qt_decode_jpeg','moxzk_qt_shutdown','moxzk_qt_format','moxzk_qt_prepare_translation','moxzk_editor_run','moxzk_editor_update','moxzk_editor_status','moxzk_editor_models','moxzk_editor_search','moxzk_editor_uuid','moxzk_editor_renderable','moxzk_editor_export_progress' | Set-Content "$qtNativeOutput/exports.def"
& "$qtCompilerBin/llvm-dlltool.exe" -m i386:x86-64 -d "$qtNativeOutput/exports.def" -l "$qtNativeOutput/libmoxzk_qt_text.dll.a"
if ($LASTEXITCODE -ne 0) { throw 'GNU C ABI import library generation failed' }


