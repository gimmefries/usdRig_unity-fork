// Reads NumPy's .npz archives: a zip (stored or deflated) of .npy arrays, one per name. Motion
// generators such as Kimodo write their clips this way. Only what such clips use is read:
// little-endian floats, integers and booleans in C order; anything else is refused by name.
//
// An .npy file is b"\x93NUMPY", a major and minor version byte, the header's length (2 bytes in
// version 1, 4 in versions 2 and 3), a Python dict literal giving descr, fortran_order and shape,
// then the raw values.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace RigExec
{
    public sealed class NpyArray
    {
        public string name;
        public string descr;      // e.g. "<f4", "|b1"
        public int[] shape;
        public double[] values;   // every element, C order; booleans as 0 and 1

        public int Length => values.Length;

        public int Dimension(int axis) => axis < shape.Length ? shape[axis] : 1;

        /// <summary>Elements per index of the first axis (a frame's worth).</summary>
        public int Stride
        {
            get
            {
                int stride = 1;
                for (int i = 1; i < shape.Length; i++)
                    stride *= shape[i];
                return stride;
            }
        }
    }

    public static class RigNpz
    {
        static readonly byte[] Magic = { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y' };

        public static Dictionary<string, NpyArray> Read(string path) => Read(File.ReadAllBytes(path), path);

        /// <summary>The arrays of an .npz held in memory, by name (the entry's name without ".npy").</summary>
        public static Dictionary<string, NpyArray> Read(byte[] bytes, string name)
        {
            var arrays = new Dictionary<string, NpyArray>();
            using (var zip = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read))
                foreach (var entry in zip.Entries)
                {
                    if (!entry.FullName.EndsWith(".npy", StringComparison.Ordinal))
                        continue;
                    var data = new MemoryStream();
                    using (var stream = entry.Open())
                        stream.CopyTo(data);
                    string key = entry.FullName.Substring(0, entry.FullName.Length - 4);
                    arrays[key] = ReadNpy(data.ToArray(), $"{name}: {entry.FullName}", key);
                }
            return arrays;
        }

        public static NpyArray ReadNpy(byte[] data, string where, string key = "")
        {
            for (int i = 0; i < Magic.Length; i++)
                if (data.Length < 10 || data[i] != Magic[i])
                    throw new InvalidDataException($"{where} is not an .npy array");
            int major = data[6];
            int length, start;
            if (major == 1)
            {
                length = BitConverter.ToUInt16(data, 8);
                start = 10;
            }
            else if (major == 2 || major == 3)
            {
                length = checked((int)BitConverter.ToUInt32(data, 8));
                start = 12;
            }
            else
                throw new InvalidDataException($"{where} is .npy version {major}, not 1, 2 or 3");
            string header = Encoding.UTF8.GetString(data, start, length);
            var descr = Regex.Match(header, @"'descr'\s*:\s*'([^']*)'");
            var fortran = Regex.Match(header, @"'fortran_order'\s*:\s*(True|False)");
            var shape = Regex.Match(header, @"'shape'\s*:\s*\(([^)]*)\)");
            if (!descr.Success || !fortran.Success || !shape.Success)
                throw new InvalidDataException($"{where}: cannot read the header {header.Trim()}");
            if (fortran.Groups[1].Value == "True")
                throw new InvalidDataException($"{where} is in Fortran order, which this reader does not take");
            var dims = new List<int>();
            foreach (var part in shape.Groups[1].Value.Split(','))
                if (part.Trim().Length > 0)
                    dims.Add(int.Parse(part.Trim()));
            int count = 1;
            foreach (int d in dims)
                count = checked(count * d);
            var array = new NpyArray { name = key, descr = descr.Groups[1].Value, shape = dims.ToArray(), values = new double[count] };
            int at = start + length;
            string type = array.descr;
            int size = type == "<f8" || type == "<i8" ? 8 : type == "<f4" || type == "<i4" ? 4 : type == "|b1" || type == "|u1" || type == "|i1" ? 1
                : throw new InvalidDataException($"{where}: element type {type} is not read (little-endian f4, f8, i4, i8, b1, u1, i1 are)");
            if (data.Length < at + (long)count * size)
                throw new InvalidDataException($"{where}: {count} values of {type} do not fit in {data.Length - at} bytes");
            for (int i = 0; i < count; i++, at += size)
                array.values[i] = type switch
                {
                    "<f8" => BitConverter.ToDouble(data, at),
                    "<f4" => (double)BitConverter.ToSingle(data, at),
                    "<i8" => (double)BitConverter.ToInt64(data, at),
                    "<i4" => (double)BitConverter.ToInt32(data, at),
                    "|i1" => (double)(sbyte)data[at],
                    _ => (double)data[at],
                };
            return array;
        }
    }
}
