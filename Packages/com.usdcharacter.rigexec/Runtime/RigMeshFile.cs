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

        /// <summary>A sidecar held in memory; `path` names it in errors.</summary>
        public static RigMeshFile Read(byte[] data, string path)
        {
            for (int i = 0; i < Magic.Length; i++)
                if (data.Length < 16 || data[i] != Magic[i])
                    throw new InvalidDataException($"{path} is not a .rigmesh file");
            int length = BitConverter.ToInt32(data, 8);
            var file = JsonUtility.FromJson<RigMeshFile>(Encoding.UTF8.GetString(data, 16, length));
            if (file.version != 1)
                throw new InvalidDataException($"{path} is .rigmesh version {file.version}; this package reads 1");
            if (file.units.length != "centimetre" || file.units.handedness != "right" || file.units.up != "y")
                throw new InvalidDataException($"{path} is not in the rig space RigSpace converts from");
            int start = 16 + length;
            foreach (var mesh in file.meshes)
            {
                mesh.vertexPointIndices = Ints(data, start, mesh.vertexPoint.offset, mesh.vertexPoint.count);
                var uv = Floats(data, start, mesh.uv.offset, mesh.uv.count);
                mesh.uvs = new Vector2[uv.Length / 2];
                for (int i = 0; i < mesh.uvs.Length; i++)
                    mesh.uvs[i] = new Vector2(uv[2 * i], uv[2 * i + 1]);
                foreach (var sub in mesh.submeshes)
                    sub.indices = Ints(data, start, sub.offset, sub.count);
            }
            return file;
        }

        static int[] Ints(byte[] data, int start, long offset, int count)
        {
            var values = new int[count];
            Buffer.BlockCopy(data, checked((int)(start + offset)), values, 0, count * 4);
            return values;
        }

        static float[] Floats(byte[] data, int start, long offset, int count)
        {
            var values = new float[count];
            Buffer.BlockCopy(data, checked((int)(start + offset)), values, 0, count * 4);
            return values;
        }
    }
}
