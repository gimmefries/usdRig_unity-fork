# Building

The package's C# compiles in Unity like any package. The one thing to build is the native library,
`rigexec_c.dll`, which the package loads through P/Invoke. It is a build product and is not
committed.

## What you need

| | |
| --- | --- |
| Platform | Windows x64 |
| Compiler | Visual Studio 2022 with the C++ workload |
| CMake | 3.26 or later, on `PATH` |
| usdRig | A checkout of usdRig `main` at `d9d84d0` (`.rigexec` format 80). Beside this repository (`..\usdRig`) by default |
| flatc | 25.12.19, the FlatBuffers release usdRig vendors. Optional: without it, usdRig's CMake fetches FlatBuffers from GitHub during the build, which needs git and a network connection |

No OpenUSD and no Python are needed. Only usdRig's runtime and what it rests on are compiled.

```bat
git clone https://github.com/usdCharacter/usdRig ..\usdRig
git -C ..\usdRig checkout d9d84d0
```

## `build_native.bat`

```bat
build_native.bat
```

This configures `Native\` with CMake and the Visual Studio 2022 generator into `build\native`,
builds it in Release, and copies `rigexec_c.dll` into
`Packages\com.usdcharacter.rigexec\Plugins\x86_64\`. It stops with a plain message when CMake, the
usdRig checkout or Visual Studio is missing.

| Variable | Default | Meaning |
| --- | --- | --- |
| `RIGEXEC_ROOT` | `..\usdRig` beside this repository | The usdRig checkout to build against |
| `RIGEXEC_FLATC` | none | A `flatc.exe` of FlatBuffers 25.12.19 |
| `RIGEXEC_FLATBUFFERS_SOURCE` | none | A FlatBuffers v25.12.19 checkout; flatc is built from it during the build |
| `USDRIG_COMMIT` | from the checkout's git `HEAD` | The usdRig commit, when the sources are not a git checkout (an extracted archive) |

With neither `RIGEXEC_FLATC` nor `RIGEXEC_FLATBUFFERS_SOURCE`, a matching `flatc` on `PATH` is used,
else FlatBuffers is fetched from GitHub. Offline, give one of the two.

`build\` is build output and is git-ignored, as is the copied dll.

Unity loads a native plugin once per editor session and holds it. Close Unity before building
over a dll it has loaded, then open the project again.

## Building by hand

`build_native.bat` runs the equivalent of:

```bat
cmake -S Native -B build\native -G "Visual Studio 17 2022" -A x64 -DUSDRIG_SOURCE_DIR=..\usdRig
cmake --build build\native --config Release --parallel
copy build\native\Release\rigexec_c.dll Packages\com.usdcharacter.rigexec\Plugins\x86_64\
```

| CMake option | Meaning |
| --- | --- |
| `USDRIG_SOURCE_DIR` | The usdRig checkout. Default: `third_party/usdRig` of the repository holding `Native/` when it is there, else `../usdRig` beside that repository |
| `RIGEXEC_FLATC` | A flatc 25.12.19 binary (usdRig's own option) |
| `RIGEXEC_FLATBUFFERS_SOURCE_DIR` | A FlatBuffers v25.12.19 checkout to build flatc from (usdRig's own option) |
| `USDRIG_COMMIT` | The commit to record when the sources are not a git checkout; `unknown` otherwise |

The configure stops, naming the reason, when the sources are not found, or when they are not
usdRig `main` (no `libs/rigExecEvalCore`, as in v0.2.0).

## What is compiled in

`Native/cmake/usdRigMain.cmake` adds usdRig's top-level CMake project as a subdirectory with
OpenUSD, tests, Python and Vulkan off. That defines usdRig's targets and generates the `.rigexec`
FlatBuffers headers. `rigexec_c` then links static copies of `rigExecRuntime`, `rigExecBuiltins`
and everything they link, rather than the targets themselves:

- usdRig builds its op core as a shared library; linking it would put a second dll beside
  `rigexec_c.dll` for Unity to find;
- a copy takes the original's sources, include directories, definitions and options (usdRig's
  exact floating-point flags among them), so moving to another usdRig commit needs no source list
  here.

The result is one self-contained `rigexec_c.dll`. The configure lists the usdRig targets it
compiled in. Results are compared bit for bit with usdRig's own evaluator, so the floating-point
flags follow usdRig's (`/fp:precise`, on `rigexec_c` itself too).

The bundled third-party code usdRig compiles in (the LZMA SDK, the FlatBuffers headers) carries its
own notices; see `NOTICE`.

## Which usdRig a library plays

`Native/SOURCE.txt` pins the usdRig commit and `.rigexec` format that the library and the example's
files are made from. The configure warns when the checkout is at another commit.

The build records the commit it was really built from. The library reports it:

| Call | Gives |
| --- | --- |
| `rxc_version()` | `rigexec_c 0.3.0 (usdRig d9d84d0)`. The version is the package's: CMake reads it from `Packages/com.usdcharacter.rigexec/package.json`, the only place it is written |
| `rxc_usdrig_commit()` | The full hash, or `unknown` when the sources were not a git checkout and `USDRIG_COMMIT` was not given |
| `rxc_rigexec_format()` | The `.rigexec` format it plays: 80 for `d9d84d0` |

In Unity, `RigBuild` asks the library, and the player's and the importer's inspectors show it as
"usdRig d9d84d0, .rigexec format 80". Give `USDRIG_COMMIT` when building from an archive: a library
that does not know its commit cannot tell a `.rigmesh` of another usdRig from its own.

## `rigexec_dump`

The build also makes `rigexec_dump.exe`, a console tool written in C against the C API:

```
rigexec_dump <file.rigexec> [--set <input>=<value>]... [--threads <n>] [--out <dir>]
             [--bench <input>|@none|@sets <steps>] [--stress <readers> <executes>]
```

It plays a `.rigexec`, optionally through a thread pool of its own, and writes the points and joint
frames it computed (`--out`), times executes (`--bench`), or runs several rigs at once and compares
threaded against serial results (`--stress`). It needs `rigexec_c.dll` beside it.

## Moving to another usdRig commit

1. Check out the commit in the usdRig checkout and run `build_native.bat`.
2. Make every character's `.rigexec` and `.rigmesh` again with the same usdRig (`prepare_biped.bat`
   for the example; see [rig-preparation.md](rig-preparation.md)). The package refuses files from
   another usdRig.
3. Write the new commit and format in `Native/SOURCE.txt`, and in the pages that name `d9d84d0`.
4. Check the C API's version: the package needs `RXC_API_VERSION` 3 and says so when it is lower.

## Using the package in a project

1. Build the native library, as above.
2. In Unity: Window > Package Manager > + > Add package from disk, and pick
   `Packages/com.usdcharacter.rigexec/package.json`. Or reference it in the project's
   `Packages/manifest.json`:

   ```json
   "com.usdcharacter.rigexec": "file:<path to this repository>/Packages/com.usdcharacter.rigexec"
   ```

3. The package has no dependencies. It draws in URP and in the built-in pipeline. Its runtime
   assembly uses unsafe code; that is set in its own assembly definition.

A built player needs only the package: the imported character carries both files' bytes, and the
dll ships with the build. The dll is marked for Windows x64 only.

## Running the tests

The package's EditMode tests (`Tests/Editor`, assembly `RigExec.Tests`) run from the example
project, whose manifest lists the package under `testables`:

- in the editor: Window > General > Test Runner, EditMode;
- in batch mode:

  ```bat
  Unity.exe -batchmode -nographics -projectPath Examples\RigExecBiped -runTests -testPlatform EditMode -testResults results.xml
  ```

Build the native library first.

### Tests that need data from outside

Many tests compare against reference data this repository does not include or make: usdRig's own
evaluator's results for a character, written by scripts outside the repository. They read a folder
named by the environment variable `RIGEXEC_TEST_DATA` (default `<project>/RigData`). When that data
is not there they are marked ignored, with the reason. What they need:

| Data | Tests |
| --- | --- |
| A **battery** (`battery.json`): a character's `.rigexec` and `.rigmesh`, imported into the project, and a set of poses, each with the input values, the points usdRig's own evaluator gave for it, and every control's frame | `RigExecPlayerTests`, `RigExecFrameTests`, `RigGpuNormalsTests` (points through the player, threaded and serial, CPU and GPU normals); `RigControlTests` (posing through the control Transforms gives the same points and puts every control on its frame); `RigHumanoidTests` (the Avatar); `RigFilesTests` (the refusals, made from the battery's files) |
| The battery, with the motion table `humanoid_proxy.json` read from the data folder, else from this repository's `MotionTables` | `RigHumanoidMotionTests` (a Humanoid clip baked through the proxy onto the battery's character) |
| An **export from usdRig v0.2.0** (`older/older.rigexec` and `older.rigmesh`) | `RigFilesTests.APlayerGivenAnOlderRigexecSaysItsFormat`, `RigFilesTests.AnOlderExportImportsWithoutItsControlsAndSaysWhy` |

A test whose data is missing is reported as ignored, with the file it is missing.

### The last recorded run

2026-12-21, Unity 6000.3.28f1, Windows x64, in batch mode with `-nographics`, usdRig `d9d84d0`: 44 tests,
44 passed, none failed, none ignored.

| Test class (one file each) | Passed |
| --- | --- |
| `RigControlTests` | 9 |
| `RigExecFrameTests` | 10 |
| `RigExecPlayerTests` | 7 |
| `RigFilesTests` | 12 |
| `RigGpuNormalsTests` | 1 |
| `RigHumanoidMotionTests` | 2 |
| `RigHumanoidTests` | 3 |
| **Total** | **44** |

All the reference data above was there: the battery and its import are a fitted character on the
Biped template, not the committed example, and the older files are an export of usdRig v0.2.0. That
data is not in this repository, so a run from a plain clone reports the tests that need it as
ignored. Without a graphics device, as here, `RigGpuNormalsTests` only checks that the player falls
back to the CPU path; it compares the compute shader with the CPU where Unity has a graphics device.

The battery's JSON gives the paths of the `.rigexec`, the `.rigmesh` and the imported asset, the
points array compared, the control paths, and per pose a name, the inputs and values set, a file of
float32 xyz points and a file of float64 4×4 control frames, both in rig space.

`Tests/Editor/RigExecBatch.cs` is a batch-mode driver (pictures of posed characters, per-frame
costs, motion baked and played back, an imported clip played on its character) used by those
scripts through `-executeMethod`. It is not needed to use the package.
