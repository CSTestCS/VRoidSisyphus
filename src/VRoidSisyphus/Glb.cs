using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VRoidSisyphus
{
    /// <summary>
    /// Reads the binary glTF container (.glb / .vrm) and decodes accessors.
    /// Contains no Unity code so it can be tested outside the game.
    /// </summary>
    public sealed class Glb
    {
        public Dictionary<string, object> Root;
        public byte[] Bin;

        public List<object> Nodes { get { return Json.Arr(Root, "nodes") ?? new List<object>(); } }
        public List<object> Meshes { get { return Json.Arr(Root, "meshes") ?? new List<object>(); } }
        public List<object> Skins { get { return Json.Arr(Root, "skins") ?? new List<object>(); } }
        public List<object> Materials { get { return Json.Arr(Root, "materials") ?? new List<object>(); } }
        public List<object> Textures { get { return Json.Arr(Root, "textures") ?? new List<object>(); } }
        public List<object> Images { get { return Json.Arr(Root, "images") ?? new List<object>(); } }
        public List<object> Samplers { get { return Json.Arr(Root, "samplers") ?? new List<object>(); } }
        public List<object> Accessors { get { return Json.Arr(Root, "accessors") ?? new List<object>(); } }
        public List<object> BufferViews { get { return Json.Arr(Root, "bufferViews") ?? new List<object>(); } }

        public Dictionary<string, object> Extensions { get { return Json.Obj(Root, "extensions"); } }

        public static Glb Load(string path)
        {
            return Parse(File.ReadAllBytes(path));
        }

        public static Glb Parse(byte[] data)
        {
            if (data.Length < 20) throw new InvalidDataException("File too small to be a VRM/GLB.");
            uint magic = BitConverter.ToUInt32(data, 0);
            if (magic != 0x46546C67) throw new InvalidDataException("Not a binary glTF / VRM file (bad magic).");
            uint version = BitConverter.ToUInt32(data, 4);
            if (version != 2) throw new InvalidDataException("Only glTF 2.0 is supported (file says version " + version + ").");
            int total = (int)Math.Min(BitConverter.ToUInt32(data, 8), (uint)data.Length);

            var glb = new Glb();
            int offset = 12;
            while (offset + 8 <= total)
            {
                int len = (int)BitConverter.ToUInt32(data, offset);
                uint type = BitConverter.ToUInt32(data, offset + 4);
                offset += 8;
                if (offset + len > total) throw new InvalidDataException("Truncated GLB chunk.");
                if (type == 0x4E4F534A) // JSON
                {
                    string json = Encoding.UTF8.GetString(data, offset, len);
                    glb.Root = Json.Parse(json) as Dictionary<string, object>;
                }
                else if (type == 0x004E4942) // BIN
                {
                    glb.Bin = new byte[len];
                    Buffer.BlockCopy(data, offset, glb.Bin, 0, len);
                }
                offset += (len + 3) & ~3;
            }
            if (glb.Root == null) throw new InvalidDataException("GLB has no JSON chunk.");
            if (glb.Bin == null) glb.Bin = new byte[0];
            return glb;
        }

        // ---------------------------------------------------------------------------------

        public static int ComponentCount(string type)
        {
            switch (type)
            {
                case "SCALAR": return 1;
                case "VEC2": return 2;
                case "VEC3": return 3;
                case "VEC4": return 4;
                case "MAT2": return 4;
                case "MAT3": return 9;
                case "MAT4": return 16;
                default: throw new InvalidDataException("Unknown accessor type " + type);
            }
        }

        static int ComponentSize(int componentType)
        {
            switch (componentType)
            {
                case 5120: case 5121: return 1;
                case 5122: case 5123: return 2;
                case 5125: case 5126: return 4;
                default: throw new InvalidDataException("Unknown componentType " + componentType);
            }
        }

        double ReadComponent(int componentType, bool normalized, int pos)
        {
            byte[] b = Bin;
            switch (componentType)
            {
                case 5120: { sbyte v = (sbyte)b[pos]; return normalized ? Math.Max(v / 127.0, -1.0) : v; }
                case 5121: { byte v = b[pos]; return normalized ? v / 255.0 : v; }
                case 5122: { short v = BitConverter.ToInt16(b, pos); return normalized ? Math.Max(v / 32767.0, -1.0) : v; }
                case 5123: { ushort v = BitConverter.ToUInt16(b, pos); return normalized ? v / 65535.0 : v; }
                case 5125: return BitConverter.ToUInt32(b, pos);
                case 5126: return BitConverter.ToSingle(b, pos);
            }
            return 0;
        }

        public int AccessorCount(int accessorIndex)
        {
            return Json.Int(Accessors[accessorIndex], "count", 0);
        }

        /// <summary>Returns accessor data as a flat double array (count * components).</summary>
        public double[] ReadAccessor(int accessorIndex, out int components)
        {
            var acc = Accessors[accessorIndex];
            int count = Json.Int(acc, "count", 0);
            components = ComponentCount(Json.Str(acc, "type", "SCALAR"));
            int compType = Json.Int(acc, "componentType", 5126);
            bool normalized = Json.Bool(acc, "normalized", false);
            var result = new double[count * components];

            if (Json.Has(acc, "bufferView"))
            {
                var view = BufferViews[Json.Int(acc, "bufferView", 0)];
                if (Json.Int(view, "buffer", 0) != 0)
                    throw new InvalidDataException("External buffers are not supported (VRM files are self contained).");
                int viewOffset = Json.Int(view, "byteOffset", 0);
                int accOffset = Json.Int(acc, "byteOffset", 0);
                int csize = ComponentSize(compType);
                int stride = Json.Int(view, "byteStride", 0);
                if (stride == 0) stride = csize * components;
                // Matrices of 1/2-byte components have column padding; VRM never uses those.
                int basePos = viewOffset + accOffset;
                for (int e = 0; e < count; e++)
                {
                    int p = basePos + e * stride;
                    for (int c = 0; c < components; c++)
                        result[e * components + c] = ReadComponent(compType, normalized, p + c * csize);
                }
            }

            var sparse = Json.Obj(acc, "sparse");
            if (sparse != null)
            {
                int scount = Json.Int(sparse, "count", 0);
                var idx = Json.Obj(sparse, "indices");
                var val = Json.Obj(sparse, "values");
                var idxView = BufferViews[Json.Int(idx, "bufferView", 0)];
                var valView = BufferViews[Json.Int(val, "bufferView", 0)];
                int idxType = Json.Int(idx, "componentType", 5125);
                int idxPos = Json.Int(idxView, "byteOffset", 0) + Json.Int(idx, "byteOffset", 0);
                int valPos = Json.Int(valView, "byteOffset", 0) + Json.Int(val, "byteOffset", 0);
                int isz = ComponentSize(idxType);
                int vsz = ComponentSize(compType);
                for (int s = 0; s < scount; s++)
                {
                    int target = (int)ReadComponent(idxType, false, idxPos + s * isz);
                    for (int c = 0; c < components; c++)
                        result[target * components + c] = ReadComponent(compType, normalized, valPos + (s * components + c) * vsz);
                }
            }
            return result;
        }

        public float[] ReadFloats(int accessorIndex, out int components)
        {
            var d = ReadAccessor(accessorIndex, out components);
            var f = new float[d.Length];
            for (int i = 0; i < d.Length; i++) f[i] = (float)d[i];
            return f;
        }

        public int[] ReadInts(int accessorIndex, out int components)
        {
            var d = ReadAccessor(accessorIndex, out components);
            var r = new int[d.Length];
            for (int i = 0; i < d.Length; i++) r[i] = (int)d[i];
            return r;
        }

        public byte[] ReadImageBytes(int imageIndex)
        {
            var img = Images[imageIndex];
            if (Json.Has(img, "bufferView"))
            {
                var view = BufferViews[Json.Int(img, "bufferView", 0)];
                int off = Json.Int(view, "byteOffset", 0);
                int len = Json.Int(view, "byteLength", 0);
                var bytes = new byte[len];
                Buffer.BlockCopy(Bin, off, bytes, 0, len);
                return bytes;
            }
            string uri = Json.Str(img, "uri", null);
            if (uri != null && uri.StartsWith("data:", StringComparison.Ordinal))
            {
                int comma = uri.IndexOf(',');
                return Convert.FromBase64String(uri.Substring(comma + 1));
            }
            return null;
        }

        // ---- VRM metadata helpers ---------------------------------------------------------

        public bool IsVrm1 { get { return Extensions != null && Extensions.ContainsKey("VRMC_vrm"); } }
        public bool IsVrm0 { get { return Extensions != null && Extensions.ContainsKey("VRM"); } }

        /// <summary>
        /// Humanoid bone map. Keys are Unity HumanBodyBones enum names (e.g. "LeftUpperArm",
        /// "LeftThumbProximal"), values are glTF node indices.
        /// </summary>
        public Dictionary<string, int> HumanBones()
        {
            var map = new Dictionary<string, int>();
            var ext = Extensions;
            if (ext == null) return map;

            var vrm1 = Json.Obj(ext, "VRMC_vrm");
            if (vrm1 != null)
            {
                var hb = Json.Obj(Json.Obj(vrm1, "humanoid"), "humanBones");
                if (hb != null)
                {
                    foreach (var kv in hb)
                    {
                        int node = Json.Int(kv.Value, "node", -1);
                        if (node < 0) continue;
                        map[Vrm1ToUnityName(kv.Key)] = node;
                    }
                }
                return map;
            }

            var vrm0 = Json.Obj(ext, "VRM");
            if (vrm0 != null)
            {
                var list = Json.Arr(Json.Obj(vrm0, "humanoid"), "humanBones");
                if (list != null)
                {
                    foreach (var b in list)
                    {
                        string bone = Json.Str(b, "bone", null);
                        int node = Json.Int(b, "node", -1);
                        if (bone == null || node < 0) continue;
                        map[Capitalize(bone)] = node;
                    }
                }
            }
            return map;
        }

        static string Capitalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        static string Vrm1ToUnityName(string vrm1)
        {
            // VRM 1.0 renamed the thumb bones.
            switch (vrm1)
            {
                case "leftThumbMetacarpal": return "LeftThumbProximal";
                case "leftThumbProximal": return "LeftThumbIntermediate";
                case "leftThumbDistal": return "LeftThumbDistal";
                case "rightThumbMetacarpal": return "RightThumbProximal";
                case "rightThumbProximal": return "RightThumbIntermediate";
                case "rightThumbDistal": return "RightThumbDistal";
            }
            return Capitalize(vrm1);
        }

        public string Title()
        {
            var ext = Extensions;
            if (ext == null) return null;
            var vrm1 = Json.Obj(ext, "VRMC_vrm");
            if (vrm1 != null) return Json.Str(Json.Obj(vrm1, "meta"), "name", null);
            var vrm0 = Json.Obj(ext, "VRM");
            if (vrm0 != null) return Json.Str(Json.Obj(vrm0, "meta"), "title", null);
            return null;
        }
    }
}
