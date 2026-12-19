using System;
using System.Collections.Generic;
using System.Linq;
using VRoidSisyphus;

// Checks that every file given on the command line decodes the way the in-game loader needs it.
static class Program
{
    static int Main(string[] args)
    {
        int failures = 0;
        foreach (var path in args)
        {
            try { Check(path); }
            catch (Exception e) { failures++; Console.WriteLine("FAIL " + path + ": " + e); }
        }
        return failures;
    }

    static void Assert(bool ok, string what) { if (!ok) throw new Exception("assertion failed: " + what); }

    static void Check(string path)
    {
        var glb = Glb.Load(path);
        Console.WriteLine("== " + System.IO.Path.GetFileName(path) + " title=" + glb.Title() + " vrm0=" + glb.IsVrm0 + " vrm1=" + glb.IsVrm1);
        var bones = glb.HumanBones();
        Console.WriteLine("  humanoid bones: " + bones.Count + " (" + string.Join(",", bones.Keys.Take(8)) + ",...)");
        foreach (var req in new[] { "Hips", "Spine", "Head", "LeftUpperArm", "RightUpperArm", "LeftUpperLeg", "RightLowerLeg", "LeftHand", "RightFoot" })
            Assert(bones.ContainsKey(req), "has bone " + req);
        Assert(bones.Values.All(n => n >= 0 && n < glb.Nodes.Count), "bone nodes in range");

        float minY = float.MaxValue, maxY = float.MinValue;
        int verts = 0, tris = 0, prims = 0;
        foreach (var node in glb.Nodes)
        {
            int mi = Json.Int(node, "mesh", -1);
            if (mi < 0) continue;
            int si = Json.Int(node, "skin", -1);
            var seen = new HashSet<int>();
            foreach (var prim in Json.Arr(glb.Meshes[mi], "primitives"))
            {
                prims++;
                var attrs = Json.Obj(prim, "attributes");
                int posAcc = Json.Int(attrs, "POSITION", -1);
                int c;
                var p = glb.ReadFloats(posAcc, out c);
                Assert(c == 3, "positions vec3");
                int count = p.Length / 3;
                if (seen.Add(posAcc))
                {
                    verts += count;
                    if (si >= 0) for (int v = 0; v < count; v++) { minY = Math.Min(minY, p[v * 3 + 1]); maxY = Math.Max(maxY, p[v * 3 + 1]); }
                    if (attrs.ContainsKey("TEXCOORD_0")) { var uv = glb.ReadFloats(Json.Int(attrs, "TEXCOORD_0", -1), out c); Assert(c == 2 && uv.Length == count * 2, "uv"); }
                    if (attrs.ContainsKey("NORMAL")) { var n = glb.ReadFloats(Json.Int(attrs, "NORMAL", -1), out c); Assert(n.Length == count * 3, "normals"); }
                    if (si >= 0)
                    {
                        int jc, wc;
                        var j = glb.ReadInts(Json.Int(attrs, "JOINTS_0", -1), out jc);
                        var w = glb.ReadFloats(Json.Int(attrs, "WEIGHTS_0", -1), out wc);
                        int nj = Json.Arr(glb.Skins[si], "joints").Count;
                        Assert(jc == 4 && wc == 4 && j.Length == count * 4 && w.Length == count * 4, "skin attribute sizes");
                        for (int k = 0; k < j.Length; k++) Assert(j[k] >= 0 && (j[k] < nj || w[k] == 0), "joint index in range");
                    }
                }
                if (Json.Has(prim, "indices"))
                {
                    var idx = glb.ReadInts(Json.Int(prim, "indices", -1), out c);
                    Assert(idx.All(i => i >= 0 && i < count), "indices in range");
                    tris += idx.Length / 3;
                }
                var targets = Json.Arr(prim, "targets");
                if (targets != null && targets.Count > 0)
                {
                    // exercise sparse decoding used by morph targets
                    var t0 = Json.Obj(targets[0], "POSITION");
                    var tp = glb.ReadFloats(Json.Int(targets[0], "POSITION", -1), out c);
                    Assert(tp.Length == count * 3, "morph size");
                }
            }
            if (si >= 0 && Json.Has(glb.Skins[si], "inverseBindMatrices"))
            {
                int c;
                var ibm = glb.ReadFloats(Json.Int(glb.Skins[si], "inverseBindMatrices", -1), out c);
                Assert(c == 16 && ibm.Length == Json.Arr(glb.Skins[si], "joints").Count * 16, "IBM count");
            }
        }
        int images = 0;
        for (int i = 0; i < glb.Images.Count; i++)
        {
            var b = glb.ReadImageBytes(i);
            Assert(b != null && b.Length > 8, "image bytes");
            bool png = b[0] == 0x89 && b[1] == 0x50, jpg = b[0] == 0xFF && b[1] == 0xD8;
            Assert(png || jpg, "image is png/jpg");
            images++;
        }
        Console.WriteLine($"  meshes ok: {prims} primitives, {verts} vertices, {tris} triangles, {images} images, {glb.Materials.Count} materials");
        Console.WriteLine($"  skinned height: {maxY - minY:0.000} m (minY {minY:0.000})");
        Assert(maxY - minY > 0.5f && maxY - minY < 3f, "plausible human height");

        var ext = glb.Extensions;
        var sb1 = Json.Obj(ext, "VRMC_springBone");
        var sb0 = Json.Obj(Json.Obj(ext, "VRM"), "secondaryAnimation");
        if (sb1 != null) Console.WriteLine("  VRM1 springs: " + (Json.Arr(sb1, "springs")?.Count ?? 0) + ", colliders: " + (Json.Arr(sb1, "colliders")?.Count ?? 0));
        if (sb0 != null) Console.WriteLine("  VRM0 bone groups: " + (Json.Arr(sb0, "boneGroups")?.Count ?? 0) + ", collider groups: " + (Json.Arr(sb0, "colliderGroups")?.Count ?? 0));
        var mats = glb.Materials.Select(m => Json.Str(m, "alphaMode", "OPAQUE")).GroupBy(x => x).Select(g => g.Key + "x" + g.Count());
        Console.WriteLine("  alpha modes: " + string.Join(" ", mats));
        Console.WriteLine("  PASS");
    }
}
