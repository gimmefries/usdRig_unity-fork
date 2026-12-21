// The rigexec_c C API (unity/Native/include/rigexec_c.h, API version 3) as P/Invoke declarations.
// Everything here is a direct call; NativeRig.cs is the managed face of it.

using System;
using System.Runtime.InteropServices;

namespace RigExec
{
    /// <summary>An open rxc_rig, closed exactly once when released.</summary>
    public sealed class RigHandle : SafeHandle
    {
        public RigHandle() : base(IntPtr.Zero, true) { }

        public override bool IsInvalid => handle == IntPtr.Zero;

        protected override bool ReleaseHandle()
        {
            Native.rxc_close(handle);
            return true;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void DispatchFn(IntPtr user, IntPtr run, IntPtr task);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void WaitFn(IntPtr user);

    internal static class Native
    {
        const string Lib = "rigexec_c";
        const CallingConvention Cdecl = CallingConvention.Cdecl;

        public const int ApiVersion = 3;

        public const int IntArray = 8;
        public const int BoolArray = 16;

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_api_version();
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_version();
        // What the library was built against (RigBuild): absent from libraries built before they could say.
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_usdrig_commit();
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_rigexec_format();

        [DllImport(Lib, CallingConvention = Cdecl)]
        public static extern RigHandle rxc_open_file(byte[] utf8Path, byte[] err, UIntPtr errCapacity);

        [DllImport(Lib, CallingConvention = Cdecl)]
        public static extern RigHandle rxc_open(byte[] bytes, UIntPtr size, byte[] err, UIntPtr errCapacity);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern void rxc_close(IntPtr rig);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_last_error(RigHandle rig);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_input_count(RigHandle rig);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_input_name(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_input_type(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_find_input(RigHandle rig, byte[] utf8Name);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern double rxc_input_default(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_set_input(RigHandle rig, int index, double value);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern void rxc_reset_inputs(RigHandle rig);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_input_array_size(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)]
        public static extern int rxc_input_int_array(RigHandle rig, int index, int[] output, int capacity);

        [DllImport(Lib, CallingConvention = Cdecl)]
        public static extern int rxc_set_task_dispatch(RigHandle rig, IntPtr dispatch, IntPtr wait, IntPtr user);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_execute(RigHandle rig);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_points_count(RigHandle rig);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_points_path(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_points_size(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_points_data(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_points_changed(RigHandle rig, int index);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_joint_count(RigHandle rig);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_joint_path(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)]
        public static extern int rxc_joint_matrices(RigHandle rig, int kind, double[] output, int capacity);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_control_count(RigHandle rig);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_control_path(RigHandle rig, int index);
        [DllImport(Lib, CallingConvention = Cdecl)]
        public static extern unsafe int rxc_control_matrices(RigHandle rig, double* output, int capacity);

        [DllImport(Lib, CallingConvention = Cdecl)] public static extern int rxc_diagnostic_count(RigHandle rig);
        [DllImport(Lib, CallingConvention = Cdecl)] public static extern IntPtr rxc_diagnostic(RigHandle rig, int index);

        public static string Text(IntPtr utf8) => utf8 == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(utf8);

        public static byte[] Utf8(string text)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            Array.Resize(ref bytes, bytes.Length + 1);
            return bytes;
        }
    }
}
