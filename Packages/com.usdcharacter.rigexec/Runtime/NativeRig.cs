// One baked rig played by rigexec_c: open, inputs, execute, deformed points. Values here are in
// the rig's own space (see RigSpace.cs); nothing is converted.
//
// Threading follows rigexec_c.h: every call on one NativeRig from one thread at a time. With
// threaded on, an execute fans out over TaskPool.Shared and returns when all of it is done.

using System;
using System.Collections.Generic;

namespace RigExec
{
    public sealed class NativeRig : IDisposable
    {
        readonly RigHandle rig;
        TaskGroup group;   // kept once made, so switching back and forth allocates nothing
        bool threaded;
        readonly Dictionary<string, int> inputs = new Dictionary<string, int>();

        public string Path { get; }
        public int InputCount { get; }
        public int PointsCount { get; }
        public bool Threaded => threaded;

        public static string Version => Native.Text(Native.rxc_version());

        /// <summary>Open a .rigexec file.</summary>
        public NativeRig(string path, bool threaded = false) : this(path, null, threaded) { }

        /// <summary>Open a .rigexec image held in memory (an imported asset's bytes); `name` names it in errors.</summary>
        public NativeRig(byte[] bytes, string name, bool threaded = false) : this(name, bytes, threaded) { }

        NativeRig(string path, byte[] bytes, bool threaded)
        {
            int api = Native.rxc_api_version();
            if (api < Native.ApiVersion)
                throw new InvalidOperationException($"rigexec_c is API version {api}; this package needs {Native.ApiVersion}");
            var error = new byte[2048];
            rig = bytes != null
                ? Native.rxc_open(bytes, (UIntPtr)bytes.Length, error, (UIntPtr)error.Length)
                : Native.rxc_open_file(Native.Utf8(path), error, (UIntPtr)error.Length);
            if (rig.IsInvalid)
            {
                int end = Array.IndexOf(error, (byte)0);
                string reason = System.Text.Encoding.UTF8.GetString(error, 0, end < 0 ? error.Length : end);
                // A file of another usdRig's format is said so, in words, rather than as a failure to open.
                string stale = RigFiles.FormatProblem(reason, System.IO.Path.GetFileNameWithoutExtension(path));
                if (stale != null)
                    throw new RigFilesException(stale);
                throw new InvalidOperationException($"could not open {path}: {reason}");
            }
            Path = path;
            InputCount = Native.rxc_input_count(rig);
            PointsCount = Native.rxc_points_count(rig);
            ControlCount = Native.rxc_control_count(rig);
            for (int i = 0; i < InputCount; i++)
                inputs[Native.Text(Native.rxc_input_name(rig, i))] = i;
            SetThreaded(threaded);
        }

        public int ControlCount { get; }

        /// <summary>The path of control `index` (the order rxc_control_matrices writes them in).</summary>
        public string ControlPath(int index) => Native.Text(Native.rxc_control_path(rig, index));

        /// <summary>Every control's frame from the last execute: 16 doubles each, rig space, row-major for row vectors.</summary>
        public unsafe int ControlMatrices(double[] output)
        {
            fixed (double* to = output)
                return Native.rxc_control_matrices(rig, to, output.Length / 16);
        }

        public int JointCount => Native.rxc_joint_count(rig);

        /// <summary>The path of joint `index` (the order rxc_joint_matrices writes them in).</summary>
        public string JointPath(int index) => Native.Text(Native.rxc_joint_path(rig, index));

        /// <summary>Every joint's frame: kind 0 posed (from the last execute), 1 rest, 2 rest-to-pose skinning;
        /// 16 doubles each, rig space, row-major for row vectors.</summary>
        public int JointMatrices(int kind, double[] output) =>
            Native.rxc_joint_matrices(rig, kind, output, output.Length / 16);

        /// <summary>Hand executes to the shared pool (true) or run them on the calling thread.</summary>
        public void SetThreaded(bool threaded)
        {
            if (threaded == this.threaded)
                return;
            if (threaded)
            {
                group ??= new TaskGroup(TaskPool.Shared);
                Check(Native.rxc_set_task_dispatch(rig, TaskGroup.DispatchPointer, TaskGroup.WaitPointer, group.User));
            }
            else
                Check(Native.rxc_set_task_dispatch(rig, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
            this.threaded = threaded;
        }

        public string InputName(int index) => Native.Text(Native.rxc_input_name(rig, index));
        public int InputType(int index) => Native.rxc_input_type(rig, index);
        public double InputDefault(int index) => Native.rxc_input_default(rig, index);

        /// <summary>The input's index, -1 when the rig has no such input.</summary>
        public int FindInput(string name) => inputs.TryGetValue(name, out int index) ? index : -1;

        public bool SetInput(int index, double value) => Native.rxc_set_input(rig, index, value) != 0;
        public void ResetInputs() => Native.rxc_reset_inputs(rig);

        /// <summary>An int array input at its bake-time value (a mesh's faceVertexIndices, say).</summary>
        public int[] IntArray(int index)
        {
            int size = Native.rxc_input_array_size(rig, index);
            var values = new int[Math.Max(size, 0)];
            if (size > 0)
                Native.rxc_input_int_array(rig, index, values, size);
            return values;
        }

        public bool Execute() => Native.rxc_execute(rig) != 0;

        public string LastError => Native.Text(Native.rxc_last_error(rig));

        public string PointsPath(int index) => Native.Text(Native.rxc_points_path(rig, index));
        public int PointsSize(int index) => Native.rxc_points_size(rig, index);
        public bool PointsChanged(int index) => Native.rxc_points_changed(rig, index) != 0;

        /// <summary>The runtime's own buffer of xyz floats, valid until the next execute or dispose.</summary>
        public unsafe float* PointsData(int index) => (float*)Native.rxc_points_data(rig, index);

        public int PointsIndex(string path)
        {
            for (int i = 0; i < PointsCount; i++)
                if (PointsPath(i) == path)
                    return i;
            return -1;
        }

        public string[] Diagnostics()
        {
            var lines = new string[Native.rxc_diagnostic_count(rig)];
            for (int i = 0; i < lines.Length; i++)
                lines[i] = Native.Text(Native.rxc_diagnostic(rig, i));
            return lines;
        }

        void Check(int ok)
        {
            if (ok == 0)
                throw new InvalidOperationException(LastError);
        }

        public void Dispose()
        {
            rig.Dispose();
            group?.Dispose();
            group = null;
        }
    }
}
