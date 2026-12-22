// The .rigmesh sidecar beside a baked .rigexec (written by the rig preparation, prepare_rig.py, or by
// another exporter that writes this layout): the render meshes (polygons as the model has them, UVs, material
// slots, and for each render vertex the body point it shows) and the rig's control table. Read as
// stored, in rig space.
//
// Layout: b"RIGMESH1", uint32 header length, 4 zero bytes, the UTF-8 JSON header, then the arrays
// the header places by byte offset from the end of the header, little-endian.

using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace RigExec
{
    [Serializable]
    public class RigMeshBlob
    {
        public long offset;
        public int count;
    }

    [Serializable]
    public class RigMeshSubmesh
    {
        public int material;
        public string topology;       // "quads" or "triangles"
        public long offset;
        public int count;
        [NonSerialized] public int[] indices;     // render vertices, in rig winding
    }

    [Serializable]
    public class RigMeshEntry
    {
        public string points;         // the baked points array, e.g. /Biped/Geom/body_geo.points
        public int pointCount;
        public int vertexCount;
        public RigMeshBlob vertexPoint;
        public RigMeshBlob uv;
        public string[] materials;
        // Optional, per slot: colour (r, g, b, opacity, flat), roughness and metallic, from the source's
        // preview surfaces. Absent when the model gave none; the importer then leaves the pipeline's default.
        public float[] materialColors;
        public float[] materialRoughness;
        public float[] materialMetallic;
        // Optional, per slot: the file name of the slot's base colour image beside the .rigmesh ("" for none).
        public string[] materialTextures;
        public int polygonsSplit;
        public double[] xform;        // mesh to rig, row-major for row vectors
        public RigMeshSubmesh[] submeshes;
        [NonSerialized] public int[] vertexPointIndices;
        [NonSerialized] public Vector2[] uvs;
    }

    [Serializable]
    public class RigChannel
    {
        public string attr;
        public string input;          // the baked input it sets, "<control path>.<attr>"
        public string kind;
        public double @default;
        public bool driven;
        public bool hasMin, hasMax;   // the rig's hard range, where it states one
        public double min, max;
    }

    [Serializable]
    public class RigControlEntry
    {
        public string path;
        public string name;
        public string parent;
        public bool animator;
        public string guide;          // the control's guide shape, as JSON
        public string rotationOrder;  // "XYZ", ...: the first letter turns first
        public double[] rotationSign; // per rotate axis, -1 where a mirrored limb's channel turns backwards
        public double unitScaleFactor;
        public float[] guidePoints;   // a custom guide's polyline points, xyz flat
        public int[] guideCounts;
        public RigChannel[] channels;
        public double[] rest;         // rest frame, row-major for row vectors, rig space
    }

    /// <summary>A control's guide as the rig describes it (its shape, colour and opacity source).</summary>
    [Serializable]
    public class RigGuide
    {
        public string shape = "circle";
        public string planeNormal = "Y";
        public float[] scale = { 1, 1, 1 };
        public float[] offset = { 0, 0, 0 };
        public float[] orient = { 1, 0, 0, 0 };   // w, x, y, z
        public float[] color = { 1f, 0.85f, 0.2f };
        public bool drawn = true;
        public float opacity = 1;
        public string opacitySource;          // "<control path>.<attr>" whose value is the opacity, if connected
        public bool opacityInvert;            // the opacity is 1 - that value
        public float opacityMin = 0.15f;      // the faintest the guide is drawn while its source is connected
    }

    /// <summary>What a .rigmesh's rig files were made from: the usdRig commit, and for an export of a fitted
    /// character the fit's key. Absent from files written before they said (RigFiles refuses those).</summary>
    [Serializable]
    public class RigMeshMadeWith
    {
        public string usdRig;
        public string fit;
    }

    [Serializable]
    public class RigMeshUnits
    {
        public string length;
        public string up;
        public string handedness;
        public string winding;
    }

    [Serializable]
    public class RigMeshFile
    {
        public int version;
        public string rigexec;
        public RigMeshUnits units;
        public RigMeshEntry[] meshes;
        public RigControlEntry[] controls;
        public RigMeshMadeWith madeWith;

        static readonly byte[] Magic = Encoding.ASCII.GetBytes("RIGMESH1");

        public static RigMeshFile Read(string path) => Read(File.ReadAllBytes(path), path);

        const string Damaged = "the file is cut short or not a .rigmesh of this version. Copy it again whole, or make it again.";

        /// <summary>A sidecar held in memory; `path` names it in errors. Throws RigFilesException, saying what does not
        /// fit, for a file that is cut short, damaged, of another version or in another space.</summary>
        public static RigMeshFile Read(byte[] data, string path)
        {
            if (data.Length < 16)
                throw new RigFilesException($"{path}: a .rigmesh starts with 16 bytes and this file has {data.Length}; {Damaged}");
            for (int i = 0; i < Magic.Length; i++)
                if (data[i] != Magic[i])
                    throw new RigFilesException($"{path} is not a .rigmesh file (it does not start with RIGMESH1)");
            uint length = BitConverter.ToUInt32(data, 8);
            if (length > data.Length - 16)
                throw new RigFilesException($"{path}: the header should be {length} bytes and {data.Length - 16} are there; {Damaged}");
            RigMeshFile file;
            try
            {
                file = JsonUtility.FromJson<RigMeshFile>(Encoding.UTF8.GetString(data, 16, (int)length));
            }
            catch (ArgumentException error)
            {
                throw new RigFilesException($"{path}: the header is not readable JSON ({error.Message}); {Damaged}");
            }
            if (file == null)
                throw new RigFilesException($"{path}: the header is empty; {Damaged}");
            if (file.version != 1)
                throw new RigFilesException($"{path} is .rigmesh version {file.version}; this package reads 1");
            if (file.units == null || file.units.length != "centimetre" || file.units.handedness != "right" || file.units.up != "y")
                throw new RigFilesException($"{path} is not in the rig space RigSpace converts from (centimetres, Y-up, right-handed)");
            if (file.meshes == null)
                throw new RigFilesException($"{path}: the header lists no meshes; {Damaged}");
            int start = 16 + (int)length;
            foreach (var mesh in file.meshes)
            {
                if (mesh.vertexPoint == null || mesh.uv == null || mesh.submeshes == null)
                    throw new RigFilesException($"{path}: {mesh.points} lacks its vertexPoint, uv or submeshes; {Damaged}");
                mesh.vertexPointIndices = new int[Fits(data, start, mesh.vertexPoint.offset, mesh.vertexPoint.count, path, mesh.points, "vertexPoint")];
                Copy(data, start, mesh.vertexPoint.offset, mesh.vertexPointIndices);
                var uv = new float[Fits(data, start, mesh.uv.offset, mesh.uv.count, path, mesh.points, "uv")];
                Copy(data, start, mesh.uv.offset, uv);
                mesh.uvs = new Vector2[uv.Length / 2];
                for (int i = 0; i < mesh.uvs.Length; i++)
                    mesh.uvs[i] = new Vector2(uv[2 * i], uv[2 * i + 1]);
                for (int i = 0; i < mesh.submeshes.Length; i++)
                {
                    var sub = mesh.submeshes[i];
                    sub.indices = new int[Fits(data, start, sub.offset, sub.count, path, mesh.points, $"submeshes[{i}]")];
                    Copy(data, start, sub.offset, sub.indices);
                }
            }
            return file;
        }

        // `count`, once its four-byte elements are known to lie in the file at `offset` from the header's end.
        // Checked before anything is allocated, in 64 bits.
        static int Fits(byte[] data, int start, long offset, int count, string path, string mesh, string block)
        {
            long have = data.Length - start, bytes = 4L * count;
            if (offset < 0 || count < 0 || offset > have - bytes)
                throw new RigFilesException($"{path}: {mesh}'s {block} should be {count} values ({bytes} bytes) at byte {offset} after the "
                                            + $"header, and {have} bytes follow the header; {Damaged}");
            return count;
        }

        static void Copy(byte[] data, int start, long offset, Array to) =>
            Buffer.BlockCopy(data, (int)(start + offset), to, 0, Buffer.ByteLength(to));
    }
}
