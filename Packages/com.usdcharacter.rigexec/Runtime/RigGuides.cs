// Control guides drawn as usdRig's own viewport draws them: unit shapes of half-extent 1 placed by plane turn, scale, orient, offset and then the
// control's evaluated frame, made rigid with its axis lengths folded into the scale (a custom shape
// keeps the whole frame). Built in rig space and converted point by point through RigSpace.

using System.Collections.Generic;
using UnityEngine;

namespace RigExec
{
    public static class RigGuides
    {
        const int CircleSegments = 48;
        static readonly Dictionary<string, Vector3[]> shapes = new Dictionary<string, Vector3[]>();

        static void Ring(List<Vector3> into, int a, int b)
        {
            for (int i = 0; i < CircleSegments; i++)
                for (int step = i; step <= i + 1; step++)
                {
                    float angle = 2 * Mathf.PI * step / CircleSegments;
                    var p = Vector3.zero;
                    p[a] = Mathf.Cos(angle);
                    p[b] = Mathf.Sin(angle);
                    into.Add(p);
                }
        }

        static void Edges(List<Vector3> into, Vector3[] corners, int[] pairs)
        {
            for (int i = 0; i < pairs.Length; i += 2)
            {
                into.Add(corners[pairs[i]]);
                into.Add(corners[pairs[i + 1]]);
            }
        }

        /// <summary>Segment endpoints of a built-in shape, the plane turn applied.</summary>
        public static Vector3[] Shape(string shape, string planeNormal)
        {
            bool planar = shape == "circle" || shape == "box";
            string key = planar ? shape + "/" + planeNormal : shape;
            if (shapes.TryGetValue(key, out var found))
                return found;
            var list = new List<Vector3>();
            switch (shape)
            {
                case "circle": Ring(list, 0, 2); break;
                case "sphere": Ring(list, 0, 2); Ring(list, 0, 1); Ring(list, 1, 2); break;
                case "box":
                    Edges(list, new[] { new Vector3(-1, 0, -1), new Vector3(1, 0, -1), new Vector3(1, 0, 1), new Vector3(-1, 0, 1) },
                          new[] { 0, 1, 1, 2, 2, 3, 3, 0 });
                    break;
                case "cube":
                {
                    var c = new List<Vector3>();
                    foreach (int x in new[] { -1, 1 })
                        foreach (int y in new[] { -1, 1 })
                            foreach (int z in new[] { -1, 1 })
                                c.Add(new Vector3(x, y, z));
                    Edges(list, c.ToArray(), new[] { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 });
                    break;
                }
                case "diamond":
                    Edges(list, new[] { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back },
                          new[] { 0, 2, 0, 3, 0, 4, 0, 5, 1, 2, 1, 3, 1, 4, 1, 5, 2, 4, 2, 5, 3, 4, 3, 5 });
                    break;
                case "pyramid":
                    Edges(list, new[] { new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(1, -1, 1),
                                        new Vector3(-1, -1, 1), new Vector3(0, 1, 0) },
                          new[] { 0, 1, 1, 2, 2, 3, 3, 0, 0, 4, 1, 4, 2, 4, 3, 4 });
                    break;
            }
            if (planar && planeNormal != "Y")
            {
                // The planar shapes are built with their normal on +Y; turn it onto the named axis.
                var turn = planeNormal == "X" ? Quaternion.Euler(0, 0, -90) : Quaternion.Euler(90, 0, 0);
                for (int i = 0; i < list.Count; i++)
                    list[i] = turn * list[i];
            }
            var made = list.ToArray();
            shapes[key] = made;
            return made;
        }

        static readonly List<Vector3> drawing = new List<Vector3>();

        /// <summary>Draw the guide at the frame frames[at .. at + 16] (rig space, row-major for row vectors)
        /// with Gizmos, in the character's own space.</summary>
        public static void Draw(RigGuide guide, float[] customPoints, int[] customCounts, double[] frames, int at)
        {
            drawing.Clear();
            Segments(guide, customPoints, customCounts, frames, at, drawing);
            for (int i = 0; i + 1 < drawing.Count; i += 2)
                Gizmos.DrawLine(drawing[i], drawing[i + 1]);
        }

        /// <summary>The guide's line segments (pairs of end points, the character's own space, metres) at the
        /// frame frames[at .. at + 16], appended to `into`.</summary>
        public static void Segments(RigGuide guide, float[] customPoints, int[] customCounts, double[] frames, int at,
                                    List<Vector3> into)
        {
            var x = new Vector3((float)frames[at], (float)frames[at + 1], (float)frames[at + 2]);
            var y = new Vector3((float)frames[at + 4], (float)frames[at + 5], (float)frames[at + 6]);
            var z = new Vector3((float)frames[at + 8], (float)frames[at + 9], (float)frames[at + 10]);
            var origin = new Vector3((float)frames[at + 12], (float)frames[at + 13], (float)frames[at + 14]);
            var orient = new Quaternion(guide.orient[1], guide.orient[2], guide.orient[3], guide.orient[0]);
            float n = orient.x * orient.x + orient.y * orient.y + orient.z * orient.z + orient.w * orient.w;
            orient = n < 1e-24f ? Quaternion.identity : Quaternion.Normalize(orient);
            var scale = new Vector3(guide.scale[0], guide.scale[1], guide.scale[2]);
            var offset = new Vector3(guide.offset[0], guide.offset[1], guide.offset[2]);
            bool custom = guide.shape == "custom";
            if (!custom)
            {
                var lengths = new Vector3(x.magnitude, y.magnitude, z.magnitude);
                if (!(lengths.x > 1e-12f && lengths.y > 1e-12f && lengths.z > 1e-12f))
                    return;
                x /= lengths.x;
                y = (y - Vector3.Dot(y, x) * x).normalized;
                z = Vector3.Cross(x, y);
                scale = Vector3.Scale(scale, lengths);
                offset = Vector3.Scale(offset, lengths);
            }
            Vector3 Place(Vector3 p)
            {
                var q = orient * Vector3.Scale(scale, p) + offset;
                var w = origin + q.x * x + q.y * y + q.z * z;
                return RigSpace.Point(w.x, w.y, w.z);
            }
            if (custom)
            {
                if (customPoints == null || customCounts == null)
                    return;
                int start = 0, total = 0;
                foreach (int count in customCounts)
                    total += count;
                if (total * 3 != customPoints.Length)
                    return;
                foreach (int count in customCounts)
                {
                    for (int i = start; i < start + count - 1; i++)
                    {
                        into.Add(Place(new Vector3(customPoints[3 * i], customPoints[3 * i + 1], customPoints[3 * i + 2])));
                        into.Add(Place(new Vector3(customPoints[3 * i + 3], customPoints[3 * i + 4], customPoints[3 * i + 5])));
                    }
                    start += count;
                }
                return;
            }
            var segments = Shape(guide.shape, guide.planeNormal);
            for (int i = 0; i + 1 < segments.Length; i += 2)
            {
                into.Add(Place(segments[i]));
                into.Add(Place(segments[i + 1]));
            }
        }
    }
}
