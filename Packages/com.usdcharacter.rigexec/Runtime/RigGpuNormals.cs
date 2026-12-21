// A RigMeshDeformer's GPU path: the body points go up once per evaluation as a buffer, and a compute
// shader (Resources/RigNormals.compute) makes the normals from them and the target's polygons and
// writes positions and normals straight into the mesh's vertex buffer, so the vertex gather, the
// normals and the vertex upload leave the CPU. The mesh, its quads, UVs and materials are the same
// as on the CPU path, so it draws in any pipeline (URP, built-in). Normals are summed per body point
// in the CPU path's face order, so a UV seam shows no crease and the two paths agree to rounding.
// Where compute shaders are not supported (or the shader is missing) Create returns null and the
// deformer stays on the CPU path.

using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RigExec
{
    public sealed class RigGpuNormals : IDisposable
    {
        const int Group = 64;
        static ComputeShader shader;
        static int pointsKernel, facesKernel, normalsKernel, verticesKernel;

        static readonly int Previous = Shader.PropertyToID("_Previous"), Current = Shader.PropertyToID("_Current"),
            Shown = Shader.PropertyToID("_Shown"), ShownRead = Shader.PropertyToID("_ShownRead"),
            Corners = Shader.PropertyToID("_Corners"), FaceNormals = Shader.PropertyToID("_FaceNormals"),
            FaceNormalsRead = Shader.PropertyToID("_FaceNormalsRead"),
            PointFaceStart = Shader.PropertyToID("_PointFaceStart"), PointFaces = Shader.PropertyToID("_PointFaces"),
            PointNormals = Shader.PropertyToID("_PointNormals"), PointNormalsRead = Shader.PropertyToID("_PointNormalsRead"),
            VertexPoint = Shader.PropertyToID("_VertexPoint"), VertexBuffer = Shader.PropertyToID("_VertexBuffer"),
            PointCount = Shader.PropertyToID("_PointCount"), QuadCount = Shader.PropertyToID("_QuadCount"),
            TriangleCount = Shader.PropertyToID("_TriangleCount"), VertexCount = Shader.PropertyToID("_VertexCount"),
            Stride = Shader.PropertyToID("_Stride"), Blend = Shader.PropertyToID("_Blend"),
            MetresPerUnit = Shader.PropertyToID("_MetresPerUnit");

        readonly Mesh mesh;
        readonly int points, quads, triangles, vertices;
        GraphicsBuffer previous, current, shown, corners, faceNormals, pointFaceStart, pointFaces, pointNormals,
            vertexPoint, vertexBuffer;

        /// <summary>Whether this platform can take the GPU path at all.</summary>
        public static bool Supported => SystemInfo.supportsComputeShaders &&
                                        SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null && Kernels() != null;

        // The shader with its kernels found; null when it is missing or was not compiled for this device.
        static ComputeShader Kernels()
        {
            if (shader == null)
            {
                var loaded = Resources.Load<ComputeShader>("RigNormals");
                if (loaded != null && loaded.HasKernel("Points") && loaded.HasKernel("Faces") &&
                    loaded.HasKernel("Normals") && loaded.HasKernel("Vertices"))
                {
                    shader = loaded;
                    pointsKernel = shader.FindKernel("Points");
                    facesKernel = shader.FindKernel("Faces");
                    normalsKernel = shader.FindKernel("Normals");
                    verticesKernel = shader.FindKernel("Vertices");
                }
            }
            return shader;
        }

        /// <summary>The GPU path for `mesh` (stream 0 position and normal as float3, made with a raw vertex buffer),
        /// or null where compute shaders are not supported.</summary>
        public static RigGpuNormals Create(Mesh mesh, int pointCount, int[] quadPoints, int[] trianglePoints,
                                           int[] vertexPointIndices)
        {
            if (!Supported)
                return null;
            return new RigGpuNormals(mesh, pointCount, quadPoints, trianglePoints, vertexPointIndices);
        }

        RigGpuNormals(Mesh mesh, int pointCount, int[] quadPoints, int[] trianglePoints, int[] vertexPointIndices)
        {
            this.mesh = mesh;
            points = pointCount;
            quads = quadPoints.Length / 4;
            triangles = trianglePoints.Length / 3;
            vertices = vertexPointIndices.Length;
            int faces = quads + triangles;

            var cornerData = new int[quadPoints.Length + trianglePoints.Length];
            Array.Copy(quadPoints, cornerData, quadPoints.Length);
            Array.Copy(trianglePoints, 0, cornerData, quadPoints.Length, trianglePoints.Length);
            // Faces around each body point, in face order: the order the CPU path adds them in.
            var start = new int[points + 1];
            for (int f = 0; f < faces; f++)
                foreach (int p in FaceCorners(cornerData, f))
                    start[p + 1]++;
            for (int p = 0; p < points; p++)
                start[p + 1] += start[p];
            var fill = (int[])start.Clone();
            var around = new int[start[points]];
            for (int f = 0; f < faces; f++)
                foreach (int p in FaceCorners(cornerData, f))
                    around[fill[p]++] = f;

            previous = Buffer(points, 12);
            current = Buffer(points, 12);
            shown = Buffer(points, 12);
            corners = Buffer(Math.Max(1, cornerData.Length), 4);
            corners.SetData(cornerData);
            faceNormals = Buffer(Math.Max(1, faces), 12);
            pointFaceStart = Buffer(start.Length, 4);
            pointFaceStart.SetData(start);
            pointFaces = Buffer(Math.Max(1, around.Length), 4);
            pointFaces.SetData(around);
            pointNormals = Buffer(points, 12);
            vertexPoint = Buffer(Math.Max(1, vertices), 4);
            vertexPoint.SetData(vertexPointIndices);
            vertexBuffer = mesh.GetVertexBuffer(0);
        }

        int[] FaceCorners(int[] cornerData, int face)
        {
            if (face < quads)
                return new[] { cornerData[4 * face], cornerData[4 * face + 1], cornerData[4 * face + 2], cornerData[4 * face + 3] };
            int i = 4 * quads + 3 * (face - quads);
            return new[] { cornerData[i], cornerData[i + 1], cornerData[i + 2] };
        }

        static GraphicsBuffer Buffer(int count, int stride) =>
            new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, stride);

        /// <summary>A new evaluation's body points (xyz floats, rig space): the last ones become the previous.</summary>
        public void SetPoints(NativeArray<float> data)
        {
            (previous, current) = (current, previous);
            current.SetData(data);
        }

        /// <summary>Draw `blend` of the way from the previous evaluation's points to the last's (1: the last).</summary>
        public void Draw(float blend)
        {
            var cs = Kernels();
            cs.SetInt(PointCount, points);
            cs.SetInt(QuadCount, quads);
            cs.SetInt(TriangleCount, triangles);
            cs.SetInt(VertexCount, vertices);
            cs.SetInt(Stride, mesh.GetVertexBufferStride(0));
            cs.SetFloat(Blend, blend);
            cs.SetFloat(MetresPerUnit, RigSpace.MetresPerUnit);

            cs.SetBuffer(pointsKernel, Previous, previous);
            cs.SetBuffer(pointsKernel, Current, current);
            cs.SetBuffer(pointsKernel, Shown, shown);
            cs.Dispatch(pointsKernel, Groups(points), 1, 1);

            cs.SetBuffer(facesKernel, ShownRead, shown);
            cs.SetBuffer(facesKernel, Corners, corners);
            cs.SetBuffer(facesKernel, FaceNormals, faceNormals);
            cs.Dispatch(facesKernel, Groups(quads + triangles), 1, 1);

            cs.SetBuffer(normalsKernel, FaceNormalsRead, faceNormals);
            cs.SetBuffer(normalsKernel, PointFaceStart, pointFaceStart);
            cs.SetBuffer(normalsKernel, PointFaces, pointFaces);
            cs.SetBuffer(normalsKernel, PointNormals, pointNormals);
            cs.Dispatch(normalsKernel, Groups(points), 1, 1);

            cs.SetBuffer(verticesKernel, ShownRead, shown);
            cs.SetBuffer(verticesKernel, PointNormalsRead, pointNormals);
            cs.SetBuffer(verticesKernel, VertexPoint, vertexPoint);
            cs.SetBuffer(verticesKernel, VertexBuffer, vertexBuffer);
            cs.Dispatch(verticesKernel, Groups(vertices), 1, 1);
        }

        static int Groups(int count) => Math.Max(1, (count + Group - 1) / Group);

        public void Dispose()
        {
            foreach (var buffer in new[] { previous, current, shown, corners, faceNormals, pointFaceStart, pointFaces,
                                           pointNormals, vertexPoint, vertexBuffer })
                buffer?.Dispose();
            previous = current = shown = corners = faceNormals = pointFaceStart = pointFaces = pointNormals =
                vertexPoint = vertexBuffer = null;
        }
    }
}
