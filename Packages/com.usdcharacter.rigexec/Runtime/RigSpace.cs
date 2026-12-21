// Where the rig's space meets Unity's: the one place units and handedness are converted.
//
//   rig space    Y-up, centimetres, right-handed, faces wound counter-clockwise seen from outside
//                (usdRig's asset space as baked; the .rigexec and the .rigmesh sidecar both use it)
//   Unity space  Y-up, metres, left-handed, faces wound clockwise seen from outside
//
// The map is a mirror across the YZ plane and a scale: (x, y, z) in rig space is
// (-x, y, z) / 100 in Unity space. A mirror turns every face over, so winding is reversed with it.
// Values going out (points, normals, frames) and values coming in (translations, rotations) all
// pass through here; nothing else in the package converts.

using UnityEngine;

namespace RigExec
{
    public static class RigSpace
    {
        /// <summary>Unity metres per rig unit (the rig is in centimetres).</summary>
        public const float MetresPerUnit = 0.01f;

        /// <summary>Rig units per Unity metre, exact, for values held in doubles.</summary>
        public const double UnitsPerMetre = 100.0;

        public static Vector3 Point(float x, float y, float z) =>
            new Vector3(-x * MetresPerUnit, y * MetresPerUnit, z * MetresPerUnit);

        public static Vector3 Direction(float x, float y, float z) => new Vector3(-x, y, z);

        /// <summary>A quad's corners a, b, c, d in rig winding, as Unity winds them.</summary>
        public static void Quad(int a, int b, int c, int d, int[] output, int at)
        {
            output[at] = a;
            output[at + 1] = d;
            output[at + 2] = c;
            output[at + 3] = b;
        }

        public static void Triangle(int a, int b, int c, int[] output, int at)
        {
            output[at] = a;
            output[at + 1] = c;
            output[at + 2] = b;
        }

        /// <summary>A rig frame (16 numbers, row-major for row vectors, as rigexec_c and the sidecar
        /// give them) as a Unity matrix: transposed to column vectors, mirrored on both sides, the
        /// translation scaled to metres.</summary>
        public static Matrix4x4 Frame(double[] values, int offset = 0)
        {
            var m = new Matrix4x4();
            for (int row = 0; row < 3; row++)
                for (int column = 0; column < 3; column++)
                    m[column, row] = (float)(values[offset + row * 4 + column] * (row == 0 ^ column == 0 ? -1.0 : 1.0));
            m[0, 3] = (float)(-values[offset + 12] * MetresPerUnit);
            m[1, 3] = (float)(values[offset + 13] * MetresPerUnit);
            m[2, 3] = (float)(values[offset + 14] * MetresPerUnit);
            m[3, 3] = 1f;
            return m;
        }

        /// <summary>A translation in rig centimetres as Unity metres.</summary>
        public static Vector3 TranslationOut(double x, double y, double z) =>
            new Vector3((float)(-x / UnitsPerMetre), (float)(y / UnitsPerMetre), (float)(z / UnitsPerMetre));

        /// <summary>A translation in Unity metres as the rig's centimetres (x, y, z written to `rig`).</summary>
        public static void TranslationIn(Vector3 metres, double[] rig)
        {
            rig[0] = -(double)metres.x * UnitsPerMetre;
            rig[1] = (double)metres.y * UnitsPerMetre;
            rig[2] = (double)metres.z * UnitsPerMetre;
        }

        /// <summary>A rig rotation as Unity's: the mirror keeps a turn about x and reverses turns about y and z.</summary>
        public static Quaternion RotationOut(RigQuaternion q) => new Quaternion((float)q.x, (float)-q.y, (float)-q.z, (float)q.w);

        public static RigQuaternion RotationIn(Quaternion q) => new RigQuaternion(q.w, q.x, -q.y, -q.z);
    }
}
