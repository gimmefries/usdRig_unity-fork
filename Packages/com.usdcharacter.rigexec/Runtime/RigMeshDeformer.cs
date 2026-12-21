// One render mesh from the sidecar, drawn in Unity and moved by one of the rig's points arrays.
//
// The mesh keeps the target's polygons: a submesh of topology Quads for each material's quads and
// one of Triangles for its triangles, wound for Unity by RigSpace. Each update gathers the moved
// body points into the render vertices (split at UV seams), converting each through RigSpace,
// and computes normals per body point from the polygons around it (area-weighted), so a UV seam
// never shows as a crease in the shading. Positions and normals live in one dynamic vertex
// stream, UVs in a second one written once. Nothing allocates per update.
//
// An update is two halves: Prepare (normals and the vertex gather, plain memory, safe on a worker
// thread) and Commit (the upload, main thread only). A player that evaluates less often than it
// draws can Blend the frames between its last two evaluations instead of holding the last one.
//
// With UseGpu, Prepare only copies the body points and their bounds, and Commit sends them to
// RigGpuNormals, which writes positions and normals into the mesh's vertex buffer on the GPU;
// Vertices then keeps the last CPU-made vertices, not what is drawn. Prepare writes a second buffer,
// which Commit swaps in, so Vertices stays the last uploaded while a worker prepares the next.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RigExec
{
    public sealed class RigMeshDeformer : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Vertex
        {
            public Vector3 position;
            public Vector3 normal;
        }

        const MeshUpdateFlags Quiet = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices |
                                      MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

        readonly int[] vertexPoint;
        readonly int[] quads;           // body points, 4 per quad, rig winding
        readonly int[] triangles;       // body points, 3 per triangle, rig winding
        readonly float[] pointNormals;  // xyz per body point, rig space
        NativeArray<Vertex> vertices, incoming;   // as last uploaded; as Prepare last gathered
        NativeArray<Vertex> held, shown;   // the evaluation before the last and a blend's output; made on first Blend
        Vector3 low, high, heldLow, heldHigh;
        bool prepared, settled;
        RigGpuNormals gpu;
        NativeArray<float> staged;   // the GPU path's copy of the last body points

        public Mesh Mesh { get; }
        public string PointsPath { get; }
        public int PointCount { get; }
        public int VertexCount => vertexPoint.Length;
        public string[] Materials { get; }

        /// <summary>The vertices as last uploaded, in Unity space.</summary>
        public NativeArray<Vertex> Vertices => vertices;

        /// <summary>Milliseconds the last update spent on normals and on gathering and uploading.</summary>
        public double NormalsMs { get; private set; }
        public double UploadMs { get; private set; }
        public int Updates { get; private set; }

        /// <summary>Whether normals are made on the GPU (see UseGpu).</summary>
        public bool OnGpu => gpu != null;

        public RigMeshDeformer(RigMeshEntry entry)
        {
            PointsPath = entry.points;
            PointCount = entry.pointCount;
            Materials = entry.materials;
            vertexPoint = entry.vertexPointIndices;
            pointNormals = new float[PointCount * 3];
            vertices = new NativeArray<Vertex>(vertexPoint.Length, Allocator.Persistent);
            incoming = new NativeArray<Vertex>(vertexPoint.Length, Allocator.Persistent);

            int quadCorners = 0, triangleCorners = 0;
            foreach (var sub in entry.submeshes)
            {
                if (sub.topology == "quads") quadCorners += sub.indices.Length;
                else if (sub.topology == "triangles") triangleCorners += sub.indices.Length;
                else throw new ArgumentException($"unknown topology {sub.topology}");
            }
            quads = new int[quadCorners];
            triangles = new int[triangleCorners];
            int q = 0, t = 0;
            foreach (var sub in entry.submeshes)
            {
                foreach (int vertex in sub.indices)
                {
                    if (sub.topology == "quads")
                        quads[q++] = vertexPoint[vertex];
                    else
                        triangles[t++] = vertexPoint[vertex];
                }
            }

            Mesh = new Mesh { name = entry.points, indexFormat = IndexFormat.UInt32 };
            Mesh.MarkDynamic();
            if (SystemInfo.supportsComputeShaders)
                Mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            Mesh.SetVertexBufferParams(vertexPoint.Length,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2, 1));
            Mesh.SetVertexBufferData(entry.uvs, 0, 0, entry.uvs.Length, 1);
            Mesh.subMeshCount = entry.submeshes.Length;
            for (int s = 0; s < entry.submeshes.Length; s++)
            {
                var sub = entry.submeshes[s];
                var wound = new int[sub.indices.Length];
                bool isQuads = sub.topology == "quads";
                int step = isQuads ? 4 : 3;
                for (int i = 0; i < wound.Length; i += step)
                {
                    if (isQuads)
                        RigSpace.Quad(sub.indices[i], sub.indices[i + 1], sub.indices[i + 2], sub.indices[i + 3], wound, i);
                    else
                        RigSpace.Triangle(sub.indices[i], sub.indices[i + 1], sub.indices[i + 2], wound, i);
                }
                Mesh.SetIndices(wound, isQuads ? MeshTopology.Quads : MeshTopology.Triangles, s, false);
            }
        }

        /// <summary>Which material slot submesh `index` draws with.</summary>
        public static int[] SubmeshMaterials(RigMeshEntry entry)
        {
            var slots = new int[entry.submeshes.Length];
            for (int s = 0; s < slots.Length; s++)
                slots[s] = entry.submeshes[s].material;
            return slots;
        }

        /// <summary>Make normals on the GPU (true) or the CPU (false). Main thread. Returns whether the GPU path is
        /// on: false where compute shaders are not supported, which keeps the CPU path.</summary>
        public bool UseGpu(bool on)
        {
            if (on == OnGpu)
                return OnGpu;
            if (on)
            {
                gpu = RigGpuNormals.Create(Mesh, PointCount, quads, triangles, vertexPoint);
                if (gpu != null && !staged.IsCreated)
                    staged = new NativeArray<float>(PointCount * 3, Allocator.Persistent);
            }
            else
            {
                gpu.Dispose();
                gpu = null;
            }
            return OnGpu;
        }

        /// <summary>Move the mesh to `points` (xyz floats per body point, rig space).</summary>
        public unsafe void Update(float* points)
        {
            Prepare(points);
            Commit();
        }

        /// <summary>Normals and the vertex gather for `points`, into this deformer's own memory. Touches no Unity
        /// object, so it may run on a worker thread while nothing else uses this deformer.</summary>
        public unsafe void Prepare(float* points)
        {
            long started = Stopwatch.GetTimestamp();
            if (gpu != null)
            {
                Stage(points);
                NormalsMs = 0;
                UploadMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                prepared = true;
                return;
            }
            if (held.IsCreated)
            {
                held.CopyFrom(vertices);
                heldLow = low;
                heldHigh = high;
            }
            Array.Clear(pointNormals, 0, pointNormals.Length);
            fixed (float* normals = pointNormals)
            fixed (int* quad = quads)
            fixed (int* triangle = triangles)
            {
                for (int i = 0; i < quads.Length; i += 4)
                {
                    // The cross product of the diagonals: twice the quad's area along its normal.
                    float* a = points + 3 * quad[i], b = points + 3 * quad[i + 1];
                    float* c = points + 3 * quad[i + 2], d = points + 3 * quad[i + 3];
                    float ux = c[0] - a[0], uy = c[1] - a[1], uz = c[2] - a[2];
                    float vx = d[0] - b[0], vy = d[1] - b[1], vz = d[2] - b[2];
                    float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                    for (int k = 0; k < 4; k++)
                    {
                        float* n = normals + 3 * quad[i + k];
                        n[0] += nx; n[1] += ny; n[2] += nz;
                    }
                }
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    float* a = points + 3 * triangle[i], b = points + 3 * triangle[i + 1], c = points + 3 * triangle[i + 2];
                    float ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2];
                    float vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
                    float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                    for (int k = 0; k < 3; k++)
                    {
                        float* n = normals + 3 * triangle[i + k];
                        n[0] += nx; n[1] += ny; n[2] += nz;
                    }
                }
                for (int p = 0; p < PointCount; p++)
                {
                    float* n = normals + 3 * p;
                    float length = Mathf.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]);
                    float scale = length > 0f ? 1f / length : 0f;
                    n[0] *= scale; n[1] *= scale; n[2] *= scale;
                }
                long gathered = Stopwatch.GetTimestamp();
                NormalsMs = (gathered - started) * 1000.0 / Stopwatch.Frequency;

                // RigSpace.Point and RigSpace.Direction, written out: Mono does not inline them.
                const float metres = RigSpace.MetresPerUnit;
                var target = (float*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(incoming);
                float lowX = float.MaxValue, lowY = float.MaxValue, lowZ = float.MaxValue;
                float highX = float.MinValue, highY = float.MinValue, highZ = float.MinValue;
                fixed (int* map = vertexPoint)
                {
                    for (int v = 0; v < vertexPoint.Length; v++)
                    {
                        float* p = points + 3 * map[v];
                        float* n = normals + 3 * map[v];
                        float* o = target + 6 * v;
                        float x = -p[0] * metres, y = p[1] * metres, z = p[2] * metres;
                        o[0] = x; o[1] = y; o[2] = z;
                        o[3] = -n[0]; o[4] = n[1]; o[5] = n[2];
                        if (x < lowX) lowX = x;
                        if (x > highX) highX = x;
                        if (y < lowY) lowY = y;
                        if (y > highY) highY = y;
                        if (z < lowZ) lowZ = z;
                        if (z > highZ) highZ = z;
                    }
                }
                low = new Vector3(lowX, lowY, lowZ);
                high = new Vector3(highX, highY, highZ);
                UploadMs = (Stopwatch.GetTimestamp() - gathered) * 1000.0 / Stopwatch.Frequency;
            }
            prepared = true;
        }

        // The GPU path's part of Prepare: the points copied, their bounds in Unity space.
        unsafe void Stage(float* points)
        {
            heldLow = low;
            heldHigh = high;
            settled = false;
            var to = (float*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(staged);
            Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCpy(to, points, (long)PointCount * 12);
            const float metres = RigSpace.MetresPerUnit;
            float lowX = float.MaxValue, lowY = float.MaxValue, lowZ = float.MaxValue;
            float highX = float.MinValue, highY = float.MinValue, highZ = float.MinValue;
            for (int p = 0; p < PointCount; p++)
            {
                float x = -points[3 * p] * metres, y = points[3 * p + 1] * metres, z = points[3 * p + 2] * metres;
                if (x < lowX) lowX = x;
                if (x > highX) highX = x;
                if (y < lowY) lowY = y;
                if (y > highY) highY = y;
                if (z < lowZ) lowZ = z;
                if (z > highZ) highZ = z;
            }
            low = new Vector3(lowX, lowY, lowZ);
            high = new Vector3(highX, highY, highZ);
        }

        void DrawGpu(float t, bool fresh)
        {
            if (fresh)
                gpu.SetPoints(staged);
            gpu.Draw(settled ? 1f : t);
            var bounds = new Bounds();
            if (t >= 1f || settled)
                bounds.SetMinMax(low, high);
            else
                bounds.SetMinMax(Vector3.Min(low, heldLow), Vector3.Max(high, heldHigh));
            Mesh.bounds = bounds;
        }

        /// <summary>Upload what Prepare gathered. Main thread.</summary>
        public void Commit()
        {
            if (!prepared)
                return;
            long started = Stopwatch.GetTimestamp();
            if (gpu != null)
                DrawGpu(1f, true);
            else
            {
                (vertices, incoming) = (incoming, vertices);
                Upload(vertices, low, high);
            }
            UploadMs += (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            prepared = false;
            Updates++;
        }

        void Upload(NativeArray<Vertex> data, Vector3 lowest, Vector3 highest)
        {
            Mesh.SetVertexBufferData(data, 0, 0, data.Length, 0, Quiet);
            if (data.Length > 0)
            {
                var bounds = new Bounds();
                bounds.SetMinMax(lowest, highest);
                Mesh.bounds = bounds;
            }
        }

        /// <summary>An evaluation that left these points as they were: nothing to blend from any more. Any thread.</summary>
        public void Settle()
        {
            settled = true;
            if (!held.IsCreated)
                return;
            held.CopyFrom(vertices);
            heldLow = low;
            heldHigh = high;
        }

        /// <summary>Like Commit, but draw `t` of the way from the evaluation before towards what Prepare gathered.</summary>
        public void BlendPrepared(float t)
        {
            if (!prepared)
                return;
            if (gpu != null)
                DrawGpu(t, true);
            else
            {
                (vertices, incoming) = (incoming, vertices);
                Blend(t);
            }
            prepared = false;
            Updates++;
        }

        /// <summary>Whether Blend has an earlier evaluation to blend from.</summary>
        public bool CanBlend => (held.IsCreated || gpu != null) && Updates > 1;

        /// <summary>Keep the evaluation before the last from now on, so Blend can draw between the two.</summary>
        public void KeepPrevious()
        {
            if (held.IsCreated || gpu != null)
                return;
            held = new NativeArray<Vertex>(vertices, Allocator.Persistent);
            shown = new NativeArray<Vertex>(vertices.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            heldLow = low;
            heldHigh = high;
        }

        /// <summary>Draw `t` of the way from the evaluation before the last (0) to the last (1): positions
        /// and normals blended linearly, normals renormalised. Main thread.</summary>
        public unsafe void Blend(float t)
        {
            if (!CanBlend)
                return;
            long started = Stopwatch.GetTimestamp();
            if (gpu != null)
            {
                DrawGpu(t, false);
                NormalsMs = 0;
                UploadMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                return;
            }
            float s = 1f - t;
            var from = (float*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(held);
            var to = (float*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(vertices);
            var o = (float*)Unity.Collections.LowLevel.Unsafe.NativeArrayUnsafeUtility.GetUnsafePtr(shown);
            int count = vertices.Length * 6;
            for (int i = 0; i < count; i += 6)
            {
                o[i] = from[i] * s + to[i] * t;
                o[i + 1] = from[i + 1] * s + to[i + 1] * t;
                o[i + 2] = from[i + 2] * s + to[i + 2] * t;
                float nx = from[i + 3] * s + to[i + 3] * t, ny = from[i + 4] * s + to[i + 4] * t;
                float nz = from[i + 5] * s + to[i + 5] * t;
                float length = Mathf.Sqrt(nx * nx + ny * ny + nz * nz);
                float scale = length > 0f ? 1f / length : 0f;
                o[i + 3] = nx * scale;
                o[i + 4] = ny * scale;
                o[i + 5] = nz * scale;
            }
            Upload(shown, Vector3.Min(low, heldLow), Vector3.Max(high, heldHigh));
            NormalsMs = 0;
            UploadMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        }

        public void Dispose()
        {
            if (vertices.IsCreated)
                vertices.Dispose();
            if (incoming.IsCreated)
                incoming.Dispose();
            if (held.IsCreated)
                held.Dispose();
            if (shown.IsCreated)
                shown.Dispose();
            if (staged.IsCreated)
                staged.Dispose();
            gpu?.Dispose();
            gpu = null;
            if (Mesh != null)
                UnityEngine.Object.DestroyImmediate(Mesh);
        }
    }
}
