# RigExec

Plays a baked usdRig character in Unity (6000.3 or later, Windows x64). The `.rigexec` is evaluated
live through `rigexec_c.dll`, the native runtime in `Plugins/x86_64`. The character is drawn with its
own mesh from the `.rigmesh` sidecar beside it, and posed and keyed through its controls.

## Which usdRig it plays

`rigexec_c.dll` is built against one usdRig commit, and plays the `.rigexec` format of that commit.
The library reports both itself, so they cannot drift from what was built.

- **In the editor.** Two inspectors show it as "usdRig <commit>, .rigexec format <n>":
  - the `RigExecPlayer` component on a character in a scene;
  - the importer of a `.rigexec` asset in the Project window.
- **In code.** `RigBuild.UsdRigCommit` gives the full hash, or "unknown" when the library was
  built from sources that were not a git checkout. `RigBuild.RigexecFormat` and
  `RigBuild.Describe()` give the format and the one-line summary.

This package plays usdRig main from commit d9d84d0 on (`.rigexec` format 80). It does not play
usdRig v0.2.0 files (format 32).

## Files made with another usdRig

A `.rigmesh` names the usdRig commit its rig files were made with (`madeWith.usdRig` in its header).
Whatever makes the files writes it: `prepare_rig.py` in the plugin repository, or another exporter.
The package refuses, in words, files it cannot play. It does not log every frame, and it does not
throw from the scene:

- a `.rigmesh` that names no usdRig: every export from before files said, all of them usdRig v0.2.0;
- a `.rigmesh` that names another usdRig commit;
- a `.rigexec` of another format.

The sentences read like these, with the commit and format of the library in use:

> hero was made with an older usdRig (its .rigmesh does not say which); this package plays usdRig d9d84d0, .rigexec format 80. Make its .rigexec and .rigmesh again with this usdRig.

> hero was made with usdRig 0123456; this package plays usdRig d9d84d0, .rigexec format 80. Make its .rigexec and .rigmesh again with this usdRig.

> hero was made with an older usdRig (.rigexec format 32); this package plays usdRig d9d84d0, .rigexec format 80. Make its .rigexec and .rigmesh again with this usdRig.

What happens to such files:

- **On import,** the character comes in without its controls, and the import logs the sentence
  once, as a warning.
- **In the inspectors,** both show the sentence.
- **In a scene,** the player draws nothing. Its inspector shows the sentence, and the console shows
  it once per session.
- **In code,** `RigFiles.SidecarProblem` and `RigFiles.FormatProblem` return the sentence.
  `NativeRig` throws `RigFilesException` with it.

Make the character's `.rigexec` and `.rigmesh` again with the usdRig the package plays. A library
that does not know its own commit checks only that the `.rigmesh` names one.

## Motion table choices

A motion table can offer choices in `groups` and `options`, such as how the clavicles follow or how
the legs are carried over. An option can:

- set keys on named bones, such as `"match": "turn"`, where the rig's bone keeps its own rest and
  turns from there;
- leave controls out of the solve (`unsolved`);
- change or add held values (`holds`);
- set the table's own leg keys (`set`): `travel` (`hips`: the travel scaled by the ratio of hip
  heights; `legs`: by the ratio of leg lengths), `knee` (`points`: each knee's pole from the targets;
  `thigh`: carried by the thigh's turn), `feet` (`angles`: down the rig's own bones; `positions`: the
  source's ankle from its hip socket) and `footPin` (`rigid` or `roll`). Any other key or value is
  refused in a sentence, never ignored.

A group the bake names no option of takes its default option, applied in full. The bake window shows
one choice per group, with the table's default selected.
`RigMotionTable.WithOptions` applies the choices exactly as the reference Python bake does, and refuses
the same mistakes with the same sentences. A saved clip records what it was baked with in its
importer's `userData`, in the shape of the Python clip file's `options`, including `tableOptions`.
`RigMotionBake.ReadRecord` reads that record back. `RigMotionTable.Recorded` reads a record that
names no table options as each group's `before`.

## Other motion sources

The bake takes Unity Humanoid clips. Motion from another skeleton comes in through a motion reader
(`RigMotionReader`): it turns its files into a `RigMotionClip` on its table's skeleton
(`RigMotionClip.FromFrames`), and once registered (`RigMotionBake.Register`) the bake window, its
menu, `RigMotionBake.Bake` and `RigMotionBake.BakeToAsset` take those files. The plugin repository's
`docs/api.md` describes the API.

## Base colour images

Where the `.rigmesh` names a base colour image for a material slot (`materialTextures`, a file beside
it), the import sets it as that slot's material's main texture. Copy the image in with the two files.

## The native library

`rigexec_c` is a flat C API over usdRig's USD-free runtime. Its sources are `Native/`, beside the
package in the plugin repository. It builds with CMake against a usdRig main checkout:

- `-DUSDRIG_SOURCE_DIR=<checkout>`;
- flatc 25.12.19: `-DRIGEXEC_FLATC=<flatc>`, or a FlatBuffers checkout with
  `-DRIGEXEC_FLATBUFFERS_SOURCE_DIR`;
- `-DUSDRIG_COMMIT=<hash>`, when the sources are not a git checkout.

Copy the built `rigexec_c.dll` into `Plugins/x86_64`. It is a build product and is not committed.
