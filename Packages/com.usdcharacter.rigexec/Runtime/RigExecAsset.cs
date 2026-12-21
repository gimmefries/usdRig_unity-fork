// An imported character: the baked rig's bytes and its sidecar's bytes, kept in the project so a
// player opens them from memory, in the editor and in a built player alike (no file paths).

using UnityEngine;

namespace RigExec
{
    public sealed class RigExecAsset : ScriptableObject
    {
        [HideInInspector] public byte[] rigexec;
        [HideInInspector] public byte[] sidecar;
        // Why the import could not play these files (made with another usdRig: RigFiles), null when it could.
        [HideInInspector] public string problem;

        public RigMeshFile ReadSidecar() => RigMeshFile.Read(sidecar, name);
    }
}
