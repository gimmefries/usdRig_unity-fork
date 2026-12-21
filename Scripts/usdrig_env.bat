@echo off
rem Finds usdRig's environment for the rig preparation. Called, never run directly:
rem
rem   call "%~dp0usdrig_env.bat"
rem
rem Sets, for the caller:
rem   RIGEXEC_ROOT    the usdRig checkout (default: ..\usdRig beside this repository); its examples\
rem                   hold the Biped's stage
rem   PY              a Python with usdRig's OpenUSD build and its rigexec module
rem   BAKE            rigExecBake.exe
rem   BAKE_DIR        the directory to run rigExecBake from
rem   BAKE_PLUGINS    the PXR_PLUGINPATH_NAME to run it with
rem   USDRIG_COMMIT   the usdRig commit the tools were built from, which prepare_rig.py writes into the
rem                   .rigmesh (the Unity package refuses a .rigmesh of another commit than its library)
rem
rem The package plays usdRig main (.rigexec format 80), not the v0.2.0 release. usdRig publishes no
rem Windows build of main, so the tools come from one of two places, both built on this machine:
rem   - a usdRig checkout built with its own bin\build_rigexec.bat (OpenUSD installed beside it as
rem     ..\usd-install, see usdRig's README): its bin\_env.bat is used, and USDRIG_COMMIT is the
rem     checkout's HEAD, so build the checkout at the commit it is on;
rem   - a bundle built from main with usdRig's packaging scripts (packaging\README.md, "Building a
rem     bundle by hand"), extracted and named by RIGEXEC_BUNDLE: its Python and tools under app\, and
rem     USDRIG_COMMIT from its bundle-manifest.json. RIGEXEC_ROOT is still the checkout, for the stage.
rem RIGEXEC_BAKE overrides the rigExecBake to run.
rem
rem usdRig's rigExecBake has its build tree's schema folder compiled in and stops with "FATAL: no
rem schema plugin at <path>" where that folder is not (a bundle built on another machine, or a build
rem tree that was moved or deleted). See docs\troubleshooting.md.
if not defined RIGEXEC_ROOT (for %%I in ("%~dp0..\..\usdRig") do set "RIGEXEC_ROOT=%%~fI")
if not exist "%RIGEXEC_ROOT%\examples\biped\Biped_stack.usda" (
    echo no usdRig checkout at %RIGEXEC_ROOT%: clone https://github.com/usdCharacter/usdRig beside this repository, or set RIGEXEC_ROOT
    exit /b 1
)
if defined RIGEXEC_BUNDLE goto :bundle

if not exist "%RIGEXEC_ROOT%\bin\_env.bat" (
    echo %RIGEXEC_ROOT% has no bin\_env.bat; it is not a usdRig checkout
    exit /b 1
)
call "%RIGEXEC_ROOT%\bin\_env.bat" || exit /b 1
rem usdRig's OpenUSD build links its Python: put that Python's folder on PATH for rigExecBake too.
for %%P in ("%PY%") do if exist "%%~dpPpython3.dll" set "PATH=%%~dpP;%PATH%"
if not defined RIGEXEC_BAKE set "RIGEXEC_BAKE=%_RIGEXEC_BUILD%\rigExecBake.exe"
set "BAKE=%RIGEXEC_BAKE%"
set "BAKE_DIR=%CD%"
rem rigExecBake registers the schema folder it was built with itself, so the plug-in path need not
rem name it.
set "BAKE_PLUGINS=%_RIGEXEC_BUILD%\usd\rigExecImaging\resources;%_RIGEXEC_BUILD%\usd\rigExecOpPlugins"
set "USDRIG_COMMIT="
for /f "delims=" %%C in ('git -C "%RIGEXEC_ROOT%" rev-parse HEAD 2^>nul') do set "USDRIG_COMMIT=%%C"
if not defined USDRIG_COMMIT (
    echo cannot tell the commit of %RIGEXEC_ROOT% ^(git rev-parse HEAD^); set USDRIG_COMMIT to the commit it was built from
    exit /b 1
)
goto :check

:bundle
for %%I in ("%RIGEXEC_BUNDLE%") do set "RIGEXEC_BUNDLE=%%~fI"
set "APP=%RIGEXEC_BUNDLE%\app"
if not exist "%APP%\python\python.exe" (
    echo no usdRig bundle at %RIGEXEC_BUNDLE% ^(expected app\python\python.exe^)
    exit /b 1
)
set "PY=%APP%\python\python.exe"
set "PYTHONHOME=%APP%\python"
set "PYTHONNOUSERSITE=1"
set "PYTHONPATH=%APP%\rig\lib\python;%APP%\usd\Lib\site-packages"
set "PXR_PLUGINPATH_NAME=%APP%\rig\lib\usd\rigExecSchema\resources;%APP%\rig\lib\usd\rigExecImaging\resources"
set "PXR_USD_WINDOWS_DLL_PATH=%APP%\python;%APP%\rig\lib;%APP%\rig\bin;%APP%\usd\bin;%APP%\usd\lib"
set "PATH=%APP%\python;%APP%\rig\lib;%APP%\rig\bin;%APP%\usd\bin;%APP%\usd\lib;%PATH%"
if not defined RIGEXEC_BAKE set "RIGEXEC_BAKE=%APP%\rig\bin\rigExecBake.exe"
set "BAKE=%RIGEXEC_BAKE%"
rem rigExecBake registers the schema folder it was built with itself, so the plug-in path gives it
rem only the imaging plug-in.
set "BAKE_DIR=%CD%"
set "BAKE_PLUGINS=%APP%\rig\lib\usd\rigExecImaging\resources"
set "USDRIG_COMMIT="
rem The manifest's line  "git_sha": "<commit>",  split at colons, commas and spaces.
if exist "%RIGEXEC_BUNDLE%\bundle-manifest.json" for /f "usebackq tokens=1,2 delims=:, " %%A in ("%RIGEXEC_BUNDLE%\bundle-manifest.json") do if %%A=="git_sha" set "USDRIG_COMMIT=%%~B"
if not defined USDRIG_COMMIT (
    echo cannot read the usdRig commit from %RIGEXEC_BUNDLE%\bundle-manifest.json; set USDRIG_COMMIT to the commit the bundle was built from
    exit /b 1
)

:check
if not exist "%BAKE%" (
    echo no rigExecBake at %BAKE%
    exit /b 1
)
exit /b 0
