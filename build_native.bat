@echo off
rem Builds the native library the package loads, rigexec_c.dll (and the console tool rigexec_dump.exe),
rem from Native\ with CMake and Visual Studio 2022, into build\native\Release, and copies the dll into
rem Packages\com.usdcharacter.rigexec\Plugins\x86_64 (a build product: it is not committed).
rem
rem Needs CMake 3.26 or later, Visual Studio 2022 with the C++ workload, and a usdRig main checkout.
rem Builds only usdRig's USD-free runtime: no OpenUSD, Python or usdRig build is needed.
rem   RIGEXEC_ROOT                 the usdRig checkout (default: ..\usdRig beside this repository)
rem   RIGEXEC_FLATC                flatc 25.12.19 (flatc.exe), which usdRig's build runs on its schema
rem   RIGEXEC_FLATBUFFERS_SOURCE   or a FlatBuffers v25.12.19 checkout, to build flatc from
rem                                (with neither, usdRig's CMake uses a flatc 25.12.19 on PATH, else
rem                                downloads FlatBuffers from GitHub)
rem   USDRIG_COMMIT                the checkout's commit, when it is not a git checkout (the library
rem                                reports it, and the package checks a character's files against it)
rem   RIGEXEC_NATIVE_BUILD         the build folder (default: build\native)
setlocal
if not defined RIGEXEC_ROOT (for %%I in ("%~dp0..\usdRig") do set "RIGEXEC_ROOT=%%~fI")
if not defined RIGEXEC_NATIVE_BUILD set "RIGEXEC_NATIVE_BUILD=%~dp0build\native"
where cmake >nul 2>&1
if errorlevel 1 (
    echo no cmake on PATH: install CMake 3.26 or later
    exit /b 1
)
if not exist "%RIGEXEC_ROOT%\libs\rigExecRuntime\runtime.h" (
    echo no usdRig checkout at %RIGEXEC_ROOT%: clone https://github.com/usdCharacter/usdRig beside this repository, or set RIGEXEC_ROOT
    exit /b 1
)
if not exist "%RIGEXEC_ROOT%\libs\rigExecEvalCore\kinds.cpp" (
    echo %RIGEXEC_ROOT% is not usdRig main ^(no libs\rigExecEvalCore^): this package needs main, .rigexec format 80
    exit /b 1
)
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" (
    echo no Visual Studio found ^(no vswhere.exe^): install Visual Studio 2022 with the C++ workload
    exit /b 1
)
set "VS="
for /f "usebackq delims=" %%V in (`"%VSWHERE%" -version [17.0^,18.0^) -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%V"
if not defined VS (
    echo no Visual Studio 2022 with the C++ workload: install it, with "Desktop development with C++"
    exit /b 1
)

set "EXTRA="
if defined RIGEXEC_FLATC (
    if not exist "%RIGEXEC_FLATC%" (
        echo no flatc at %RIGEXEC_FLATC%
        exit /b 1
    )
    set EXTRA=%EXTRA% "-DRIGEXEC_FLATC=%RIGEXEC_FLATC%"
)
if defined RIGEXEC_FLATBUFFERS_SOURCE set EXTRA=%EXTRA% "-DRIGEXEC_FLATBUFFERS_SOURCE_DIR=%RIGEXEC_FLATBUFFERS_SOURCE%"
if defined USDRIG_COMMIT set EXTRA=%EXTRA% "-DUSDRIG_COMMIT=%USDRIG_COMMIT%"

echo configuring %~dp0Native against %RIGEXEC_ROOT%
cmake -S "%~dp0Native" -B "%RIGEXEC_NATIVE_BUILD%" -G "Visual Studio 17 2022" -A x64 "-DUSDRIG_SOURCE_DIR=%RIGEXEC_ROOT%" %EXTRA%
if errorlevel 1 (
    echo cmake could not configure the build; the message above says why
    exit /b 1
)
cmake --build "%RIGEXEC_NATIVE_BUILD%" --config Release --parallel
if errorlevel 1 (
    echo the build failed; the messages above say why
    exit /b 1
)
set "PLUGIN=%~dp0Packages\com.usdcharacter.rigexec\Plugins\x86_64"
if not exist "%PLUGIN%" mkdir "%PLUGIN%"
copy /y "%RIGEXEC_NATIVE_BUILD%\Release\rigexec_c.dll" "%PLUGIN%\" >nul || exit /b 1
echo built %RIGEXEC_NATIVE_BUILD%\Release\rigexec_c.dll and copied it into %PLUGIN%
echo close and reopen Unity if it had the package open: Unity keeps a loaded native library until it quits
exit /b 0
