@echo off
rem Rebuilds the example project's rig data from usdRig's examples\biped\Biped_stack.usda, into
rem Examples\RigExecBiped\Assets\Biped:
rem   Biped.rigexec        rigExecBake
rem   Biped.rigmesh        Scripts\prepare_rig.py: the meshes, materials and control table, stamped with
rem                        the usdRig commit (USDRIG_COMMIT)
rem   Biped.humanoid.json  MotionTables\unity_humanoid.json
rem Unity imports them again when the project is next opened (then Tools > RigExec > Rebuild Example
rem Scene). The package's native library must be built from the same usdRig commit (build_native.bat).
rem
rem Needs a usdRig main build on this machine: a checkout beside this repository (..\usdRig, or
rem RIGEXEC_ROOT) built with its bin\build_rigexec.bat, or RIGEXEC_BUNDLE naming a bundle built from
rem main. See Scripts\usdrig_env.bat and docs\rig-preparation.md.
setlocal
call "%~dp0Scripts\usdrig_env.bat" || exit /b 1
set "STAGE=%RIGEXEC_ROOT%\examples\biped\Biped_stack.usda"
set "DATA=%~dp0Examples\RigExecBiped\Assets\Biped"
if not exist "%DATA%" mkdir "%DATA%"
echo baking %STAGE% with usdRig %USDRIG_COMMIT%
pushd "%BAKE_DIR%"
set "KEEP=%PXR_PLUGINPATH_NAME%"
set "PXR_PLUGINPATH_NAME=%BAKE_PLUGINS%"
"%BAKE%" "%STAGE%" --rig /Biped/Rig -o "%DATA%\Biped.rigexec"
set "BAKED=%ERRORLEVEL%"
set "PXR_PLUGINPATH_NAME=%KEEP%"
popd
if not "%BAKED%"=="0" (
    echo rigExecBake failed ^(%BAKED%^); if it says "no schema plugin at", see docs\troubleshooting.md
    exit /b 1
)
"%PY%" "%~dp0Scripts\prepare_rig.py" "%STAGE%" "%DATA%" --rig /Biped/Rig --name Biped ^
    --humanoid "%~dp0MotionTables\unity_humanoid.json" --usdrig %USDRIG_COMMIT% || exit /b 1
exit /b 0
