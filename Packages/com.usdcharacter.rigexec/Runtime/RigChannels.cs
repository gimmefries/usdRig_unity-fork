// How a control's channels make its local transform, as usdRig composes them (docs/nodes/control.md):
// scale first, then the rotate channels as Euler angles in the control's rotation order (the first
// letter turns first) each multiplied by the control's sign for that axis (how a mirrored limb is
// declared), then the translate channels times the unit scale factor. All in rig space; the
// conversion to Unity is RigSpace's.
//
// Rotations here are Hamilton quaternions (w, x, y, z) acting on column vectors, in doubles. Turning
// a rotation back into channels picks, of the two Euler solutions and every whole turn of each,
// the one nearest the channels it had, so a rotation keyed or dragged through 180 degrees keeps
// going rather than flipping.

using System;

namespace RigExec
{
    public struct RigQuaternion
    {
        public double w, x, y, z;

        public RigQuaternion(double w, double x, double y, double z)
        {
            this.w = w;
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public static RigQuaternion operator *(RigQuaternion a, RigQuaternion b) => new RigQuaternion(
            a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z,
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w);

        public static RigQuaternion Axis(int axis, double degrees)
        {
            double half = degrees * Math.PI / 360.0, s = Math.Sin(half);
            return new RigQuaternion(Math.Cos(half), axis == 0 ? s : 0, axis == 1 ? s : 0, axis == 2 ? s : 0);
        }

        public RigQuaternion Conjugate => new RigQuaternion(w, -x, -y, -z);

        public RigQuaternion Normalized
        {
            get
            {
                double n = Math.Sqrt(w * w + x * x + y * y + z * z);
                return n > 0 ? new RigQuaternion(w / n, x / n, y / n, z / n) : new RigQuaternion(1, 0, 0, 0);
            }
        }

        public static double Dot(RigQuaternion a, RigQuaternion b) => a.w * b.w + a.x * b.x + a.y * b.y + a.z * b.z;

        /// <summary>The angle in degrees between two rotations.</summary>
        public static double Angle(RigQuaternion a, RigQuaternion b) =>
            2 * Math.Acos(Math.Min(1.0, Math.Abs(Dot(a.Normalized, b.Normalized)))) * 180.0 / Math.PI;

        /// <summary>v turned by this (unit) rotation: v, written over.</summary>
        public void Rotate(double[] v, int at = 0)
        {
            double vx = v[at], vy = v[at + 1], vz = v[at + 2];
            double tx = 2 * (y * vz - z * vy), ty = 2 * (z * vx - x * vz), tz = 2 * (x * vy - y * vx);
            v[at] = vx + w * tx + (y * tz - z * ty);
            v[at + 1] = vy + w * ty + (z * tx - x * tz);
            v[at + 2] = vz + w * tz + (x * ty - y * tx);
        }

        /// <summary>The rotation of a 3x3 rotation matrix for column vectors, row-major: m[3 * row + column].</summary>
        public static RigQuaternion FromMatrix(double[] m)
        {
            double trace = m[0] + m[4] + m[8];
            RigQuaternion q;
            if (trace > 0)
            {
                double s = 2 * Math.Sqrt(trace + 1);
                q = new RigQuaternion(s / 4, (m[7] - m[5]) / s, (m[2] - m[6]) / s, (m[3] - m[1]) / s);
            }
            else if (m[0] > m[4] && m[0] > m[8])
            {
                double s = 2 * Math.Sqrt(1 + m[0] - m[4] - m[8]);
                q = new RigQuaternion((m[7] - m[5]) / s, s / 4, (m[1] + m[3]) / s, (m[2] + m[6]) / s);
            }
            else if (m[4] > m[8])
            {
                double s = 2 * Math.Sqrt(1 + m[4] - m[0] - m[8]);
                q = new RigQuaternion((m[2] - m[6]) / s, (m[1] + m[3]) / s, s / 4, (m[5] + m[7]) / s);
            }
            else
            {
                double s = 2 * Math.Sqrt(1 + m[8] - m[0] - m[4]);
                q = new RigQuaternion((m[3] - m[1]) / s, (m[2] + m[6]) / s, (m[5] + m[7]) / s, s / 4);
            }
            return q.Normalized;
        }

        /// <summary>The smallest rotation that turns direction a onto direction b (neither need be unit).</summary>
        public static RigQuaternion Between(double ax, double ay, double az, double bx, double by, double bz)
        {
            double la = Math.Sqrt(ax * ax + ay * ay + az * az), lb = Math.Sqrt(bx * bx + by * by + bz * bz);
            if (la < 1e-12 || lb < 1e-12)
                return new RigQuaternion(1, 0, 0, 0);
            ax /= la; ay /= la; az /= la; bx /= lb; by /= lb; bz /= lb;
            double d = ax * bx + ay * by + az * bz;
            if (d < -1 + 1e-12)
            {
                // Opposite: half a turn about any axis square to a.
                double px = Math.Abs(ax) < 0.9 ? 0 : -ay, py = Math.Abs(ax) < 0.9 ? -az : ax, pz = Math.Abs(ax) < 0.9 ? ay : 0;
                return new RigQuaternion(0, px, py, pz).Normalized;
            }
            return new RigQuaternion(1 + d, ay * bz - az * by, az * bx - ax * bz, ax * by - ay * bx).Normalized;
        }

        /// <summary>The rotation as a 3x3 matrix for column vectors, row-major: m[3 * row + column].</summary>
        public void ToMatrix(double[] m)
        {
            double n = w * w + x * x + y * y + z * z, s = n > 0 ? 2.0 / n : 0;
            m[0] = 1 - s * (y * y + z * z); m[1] = s * (x * y - w * z); m[2] = s * (x * z + w * y);
            m[3] = s * (x * y + w * z); m[4] = 1 - s * (x * x + z * z); m[5] = s * (y * z - w * x);
            m[6] = s * (x * z - w * y); m[7] = s * (y * z + w * x); m[8] = 1 - s * (x * x + y * y);
        }
    }

    public static class RigChannels
    {
        /// <summary>The axes of a rotation order ("XYZ", "ZXY", ...), first-turning first.</summary>
        public static void Order(string order, int[] axes)
        {
            if (order == null || order.Length != 3)
                order = "XYZ";
            for (int i = 0; i < 3; i++)
                axes[i] = order[i] - 'X';
        }

        /// <summary>The rotation the rotate channels (rx, ry, rz in degrees) make.</summary>
        public static RigQuaternion Rotation(int[] axes, double sx, double sy, double sz, double rx, double ry, double rz)
        {
            double Angle(int axis) => axis == 0 ? sx * rx : axis == 1 ? sy * ry : sz * rz;
            return RigQuaternion.Axis(axes[2], Angle(axes[2])) * RigQuaternion.Axis(axes[1], Angle(axes[1]))
                   * RigQuaternion.Axis(axes[0], Angle(axes[0]));
        }

        /// <summary>The rotate channels that make `rotation`, nearest `previous` (rx, ry, rz in degrees,
        /// overwritten with the answer). `scratch` holds at least 9 doubles.</summary>
        public static void Angles(RigQuaternion rotation, int[] axes, double sx, double sy, double sz, double[] previous,
                                  double[] scratch)
        {
            rotation.ToMatrix(scratch);
            int i = axes[0], j = axes[1], k = axes[2];
            double e = ((j - i + 3) % 3 == 1) ? 1.0 : -1.0;   // +1 when i, j, k run in cyclic order
            double sinB = Math.Max(-1.0, Math.Min(1.0, -e * scratch[3 * k + i]));
            double b = Math.Asin(sinB);
            double a, c;
            if (Math.Abs(sinB) < 1.0 - 1e-12)
            {
                a = Math.Atan2(e * scratch[3 * k + j], scratch[3 * k + k]);
                c = Math.Atan2(e * scratch[3 * j + i], scratch[3 * i + i]);
            }
            else
            {
                // Gimbal lock: only a sum of the outer angles is known. Keep the first turn as it was
                // and find the last from what remains, Rk(c) Rj(b), which carries axis j to Rk(c) e_j.
                double kept = Signed(i, previous, sx, sy, sz);
                a = kept * Math.PI / 180.0;
                (rotation * RigQuaternion.Axis(i, -kept)).ToMatrix(scratch);
                c = Math.Atan2(-e * scratch[3 * i + j], scratch[3 * j + j]);
            }
            const double D = 180.0 / Math.PI;
            double pa = Signed(i, previous, sx, sy, sz), pb = Signed(j, previous, sx, sy, sz), pc = Signed(k, previous, sx, sy, sz);
            double a1 = Near(a * D, pa), b1 = Near(b * D, pb), c1 = Near(c * D, pc);
            double a2 = Near(a * D + 180, pa), b2 = Near(180 - b * D, pb), c2 = Near(c * D + 180, pc);
            bool second = Math.Abs(a2 - pa) + Math.Abs(b2 - pb) + Math.Abs(c2 - pc)
                          < Math.Abs(a1 - pa) + Math.Abs(b1 - pb) + Math.Abs(c1 - pc);
            Put(i, second ? a2 : a1, previous, sx, sy, sz);
            Put(j, second ? b2 : b1, previous, sx, sy, sz);
            Put(k, second ? c2 : c1, previous, sx, sy, sz);
        }

        static double Signed(int axis, double[] channels, double sx, double sy, double sz) =>
            channels[axis] * (axis == 0 ? sx : axis == 1 ? sy : sz);

        static void Put(int axis, double angle, double[] channels, double sx, double sy, double sz) =>
            channels[axis] = angle * (axis == 0 ? sx : axis == 1 ? sy : sz);

        /// <summary>`angle` plus the whole turns that bring it nearest `near`.</summary>
        static double Near(double angle, double near) => angle + 360.0 * Math.Round((near - angle) / 360.0);
    }
}
