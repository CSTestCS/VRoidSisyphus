using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRoidSisyphus
{
    /// <summary>The result of building a VRM model into the scene.</summary>
    public sealed class LoadedModel
    {
        public GameObject Root;
        public Transform[] Nodes;
        public readonly Dictionary<HumanBodyBones, Transform> Bones = new Dictionary<HumanBodyBones, Transform>();
        public Avatar HumanAvatar;
        public float RestMinY;
        public float RestMaxY;
        public float RestHeight { get { return RestMaxY - RestMinY; } }
        public readonly List<Renderer> Renderers = new List<Renderer>();
        public readonly List<SpringJoint> SpringJoints = new List<SpringJoint>();
        public readonly List<SpringCollider> SpringColliders = new List<SpringCollider>();

        Transform[] restT;
        Vector3[] restP;
        Quaternion[] restR;
        Vector3[] restS;

        /// <summary>Remembers the T-pose so retargeting can be set up again later.</summary>
        public void CaptureRest()
        {
            restT = Root.GetComponentsInChildren<Transform>(true);
            restP = new Vector3[restT.Length];
            restR = new Quaternion[restT.Length];
            restS = new Vector3[restT.Length];
            for (int i = 0; i < restT.Length; i++)
            {
                restP[i] = restT[i].localPosition;
                restR[i] = restT[i].localRotation;
                restS[i] = restT[i].localScale;
            }
        }

        public void RestoreRest()
        {
            if (restT == null) return;
            for (int i = 0; i < restT.Length; i++)
            {
                if (restT[i] == null || restT[i] == Root.transform) continue;
                restT[i].localPosition = restP[i];
                restT[i].localRotation = restR[i];
                restT[i].localScale = restS[i];
            }
        }
    }

    /// <summary>
    /// Shared, per-file data (parsed glTF, textures and materials) so a model can be
    /// built several times (e.g. for several players) without re-decoding images.
    /// </summary>
    public sealed class VrmAsset : IDisposable
    {
        public readonly string Path;
        public readonly Glb Glb;
        public readonly bool Vrm0;
        public readonly Dictionary<string, int> HumanBones;
        readonly Texture2D[] textures;
        readonly AlphaMap[] alphaMaps;
        MaterialFactory materials;
        readonly List<UnityEngine.Object> owned = new List<UnityEngine.Object>();

        public VrmAsset(string path, MaterialFactory materialFactory)
        {
            Path = path;
            Glb = Glb.Load(path);
            Vrm0 = Glb.IsVrm0 && !Glb.IsVrm1;
            HumanBones = Glb.HumanBones();
            textures = new Texture2D[Glb.Textures.Count];
            alphaMaps = new AlphaMap[Glb.Textures.Count];
            materials = materialFactory;
        }

        public string Title { get { return Glb.Title(); } }

        // glTF is right handed. VRM 0.x models face -Z and are converted by mirroring Z
        // (this is what UniVRM does); VRM 1.0 / plain glTF models face +Z and are converted
        // by mirroring X. Either way the model ends up facing +Z in Unity.
        public Vector3 ConvPos(float x, float y, float z)
        {
            return Vrm0 ? new Vector3(x, y, -z) : new Vector3(-x, y, z);
        }

        public Quaternion ConvRot(float x, float y, float z, float w)
        {
            return Vrm0 ? new Quaternion(-x, -y, z, w) : new Quaternion(x, -y, -z, w);
        }

        public Matrix4x4 ConvMatrix(Matrix4x4 m)
        {
            var c = Matrix4x4.identity;
            if (Vrm0) c.m22 = -1; else c.m00 = -1;
            return c * m * c;
        }

        public Texture2D GetTexture(int textureIndex, bool linear)
        {
            if (textureIndex < 0 || textureIndex >= textures.Length) return null;
            if (textures[textureIndex] != null) return textures[textureIndex];

            var texDef = Glb.Textures[textureIndex];
            int source = Json.Int(texDef, "source", -1);
            // Some exporters store the image in an extension (e.g. KHR_texture_basisu); we only read PNG/JPG.
            if (source < 0) return null;
            byte[] bytes = Glb.ReadImageBytes(source);
            if (bytes == null) return null;

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
            if (!ImageConversion.LoadImage(tex, bytes, false))
            {
                UnityEngine.Object.Destroy(tex);
                return null;
            }
            tex.name = Json.Str(Glb.Images[source], "name", "vrm_tex_" + textureIndex);

            int samplerIndex = Json.Int(texDef, "sampler", -1);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            if (samplerIndex >= 0 && samplerIndex < Glb.Samplers.Count)
            {
                var s = Glb.Samplers[samplerIndex];
                tex.wrapModeU = Wrap(Json.Int(s, "wrapS", 10497));
                tex.wrapModeV = Wrap(Json.Int(s, "wrapT", 10497));
                int mag = Json.Int(s, "magFilter", 9729);
                if (mag == 9728) tex.filterMode = FilterMode.Point;
            }
            tex.anisoLevel = 4;
            try { alphaMaps[textureIndex] = AlphaMap.From(tex); } catch (Exception e) { Plugin.Log.LogWarning("alpha map: " + e.Message); }
            tex.Apply(true, true); // upload + free CPU copy
            textures[textureIndex] = tex;
            owned.Add(tex);
            return tex;
        }

        static TextureWrapMode Wrap(int gl)
        {
            switch (gl)
            {
                case 33071: return TextureWrapMode.Clamp;
                case 33648: return TextureWrapMode.Mirror;
                default: return TextureWrapMode.Repeat;
            }
        }

        Material[] builtMaterials;
        MaterialDesc[] descs;

        public Material GetMaterial(int index)
        {
            var mats = Glb.Materials;
            if (builtMaterials == null) builtMaterials = new Material[mats.Count + 1];
            if (index < 0 || index >= mats.Count) index = mats.Count; // default material slot
            if (builtMaterials[index] != null) return builtMaterials[index];

            if (descs == null) descs = new MaterialDesc[mats.Count + 1];
            MaterialDesc d = DescribeMaterial(index < mats.Count ? mats[index] : null);
            descs[index] = d;
            var m = materials.Create(d);
            builtMaterials[index] = m;
            owned.Add(m);
            return m;
        }

        /// <summary>Alpha coverage of a material's base texture, or null when it is opaque.</summary>
        public AlphaMap AlphaFor(int materialIndex, out float threshold)
        {
            threshold = 0f;
            var mats = Glb.Materials;
            if (materialIndex < 0 || materialIndex >= mats.Count) return null;
            GetMaterial(materialIndex);
            var d = descs[materialIndex];
            if (d == null || d.Alpha == AlphaKind.Opaque) return null;
            int ti = d.MainTexIndex;
            if (ti < 0 || ti >= alphaMaps.Length || alphaMaps[ti] == null) return null;
            float factor = Mathf.Max(d.Color.a, 1e-4f);
            // triangles whose texture is (almost) fully transparent everywhere are invisible anyway
            threshold = (d.Alpha == AlphaKind.Cutout ? d.Cutoff : 0.02f) / factor;
            return alphaMaps[ti];
        }

        public ShadingMode Shading { get { return materials.Mode; } }

        /// <summary>Rebuilds every material with another shading mode. Returns old -> new.</summary>
        public Dictionary<Material, Material> SwitchShading(ShadingMode mode)
        {
            var map = new Dictionary<Material, Material>();
            materials = new MaterialFactory(mode, materials.Template, materials.Smoothness);
            if (builtMaterials == null) return map;
            var old = builtMaterials;
            builtMaterials = null;
            for (int i = 0; i < old.Length; i++)
            {
                if (old[i] == null) continue;
                var m = GetMaterial(i < Glb.Materials.Count ? i : -1);
                map[old[i]] = m;
            }
            return map;
        }

        public bool MaterialNeedsBackfaces(int index)
        {
            var m = GetMaterial(index);
            var mats = Glb.Materials;
            bool doubleSided = index >= 0 && index < mats.Count && Json.Bool(mats[index], "doubleSided", false);
            return doubleSided && !materials.SupportsCulling(m);
        }

        MaterialDesc DescribeMaterial(object mat)
        {
            var d = new MaterialDesc();
            d.Name = mat != null ? Json.Str(mat, "name", "vrm_material") : "vrm_default";
            d.Color = Color.white;
            if (mat == null) return d;

            var pbr = Json.Obj(mat, "pbrMetallicRoughness");
            var cf = Json.Floats(pbr, "baseColorFactor");
            if (cf != null && cf.Length >= 4) d.Color = new Color(cf[0], cf[1], cf[2], cf[3]).gamma; // glTF factors are linear
            var bct = Json.Obj(pbr, "baseColorTexture");
            if (bct != null)
            {
                d.MainTexIndex = Json.Int(bct, "index", -1);
                d.MainTex = GetTexture(d.MainTexIndex, false);
            }

            var et = Json.Obj(mat, "emissiveTexture");
            if (et != null) d.EmissionTex = GetTexture(Json.Int(et, "index", -1), false);
            var ef = Json.Floats(mat, "emissiveFactor");
            if (ef != null && ef.Length >= 3) d.Emission = new Color(ef[0], ef[1], ef[2]).gamma;

            string alphaMode = Json.Str(mat, "alphaMode", "OPAQUE");
            d.Alpha = alphaMode == "MASK" ? AlphaKind.Cutout : alphaMode == "BLEND" ? AlphaKind.Blend : AlphaKind.Opaque;
            d.Cutoff = (float)Json.Num(mat, "alphaCutoff", 0.5);
            d.DoubleSided = Json.Bool(mat, "doubleSided", false);

            // VRM 0.x keeps the original MToon settings in its own extension; they are more
            // reliable than the glTF fallback values for transparency.
            if (Vrm0)
            {
                var props = Json.Arr(Json.Obj(Glb.Extensions, "VRM"), "materialProperties");
                string name = Json.Str(mat, "name", null);
                if (props != null && name != null)
                {
                    foreach (var p in props)
                    {
                        if (Json.Str(p, "name", null) != name) continue;
                        var fp = Json.Obj(p, "floatProperties");
                        if (fp != null && fp.ContainsKey("_BlendMode"))
                        {
                            int bm = (int)Json.Num(fp, "_BlendMode", 0);
                            d.Alpha = bm == 0 ? AlphaKind.Opaque : bm == 1 ? AlphaKind.Cutout : AlphaKind.Blend;
                            if (fp.ContainsKey("_Cutoff")) d.Cutoff = (float)Json.Num(fp, "_Cutoff", d.Cutoff);
                            if (fp.ContainsKey("_CullMode")) d.DoubleSided = Json.Num(fp, "_CullMode", 2) == 0;
                        }
                        break;
                    }
                }
            }

            // VRM 1.0 MToon has a "transparentWithZWrite" flag; treat it as blend as well.
            return d;
        }

        public void Dispose()
        {
            foreach (var o in owned) if (o != null) UnityEngine.Object.Destroy(o);
            owned.Clear();
        }
    }

    /// <summary>
    /// Low resolution "maximum alpha" picture of a texture. Used to delete triangles that are
    /// completely transparent, so they stay invisible even if the game's build of the shader
    /// has no transparency support.
    /// </summary>
    public sealed class AlphaMap
    {
        const int Size = 128;
        readonly byte[] max = new byte[Size * Size];
        public bool HasTransparency;

        public static AlphaMap From(Texture2D tex)
        {
            var px = tex.GetPixels32();
            int w = tex.width, h = tex.height;
            var m = new AlphaMap();
            for (int y = 0; y < h; y++)
            {
                int cy = y * Size / h;
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    byte a = px[row + x].a;
                    if (a < 255) m.HasTransparency = true;
                    int c = cy * Size + x * Size / w;
                    if (a > m.max[c]) m.max[c] = a;
                }
            }
            return m.HasTransparency ? m : null;
        }

        bool Visible(Vector2 a, Vector2 b, Vector2 c, byte limit)
        {
            float minU = Mathf.Min(a.x, Mathf.Min(b.x, c.x)), maxU = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float minV = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), maxV = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
            if (maxU - minU >= 1f || maxV - minV >= 1f) return true; // wraps the whole texture: keep
            // conservative: any texel in the bounding box that is visible keeps the triangle
            int u0 = (int)Mathf.Floor(minU * Size), u1 = (int)Mathf.Floor(maxU * Size);
            int v0 = (int)Mathf.Floor(minV * Size), v1 = (int)Mathf.Floor(maxV * Size);
            for (int v = v0 - 1; v <= v1 + 1; v++)
                for (int u = u0 - 1; u <= u1 + 1; u++)
                {
                    int cu = ((u % Size) + Size) % Size, cv = ((v % Size) + Size) % Size;
                    if (max[cv * Size + cu] > limit) return true;
                }
            return false;
        }

        public int[] RemoveInvisible(int[] tris, List<Vector2> uvs, float threshold)
        {
            byte limit = (byte)Mathf.Clamp(Mathf.FloorToInt(threshold * 255f), 0, 254);
            var keep = new List<int>(tris.Length);
            for (int k = 0; k + 2 < tris.Length; k += 3)
            {
                if (Visible(uvs[tris[k]], uvs[tris[k + 1]], uvs[tris[k + 2]], limit))
                {
                    keep.Add(tris[k]); keep.Add(tris[k + 1]); keep.Add(tris[k + 2]);
                }
            }
            return keep.ToArray();
        }
    }

    /// <summary>Builds a scene hierarchy from a <see cref="VrmAsset"/>.</summary>
    public static class VrmBuilder
    {
        public static LoadedModel Build(VrmAsset asset)
        {
            var glb = asset.Glb;
            var model = new LoadedModel();
            var root = new GameObject("VRoidSisyphus_Avatar");
            model.Root = root;
            var nodes = glb.Nodes;
            var transforms = new Transform[nodes.Count];
            model.Nodes = transforms;
            var usedNames = new HashSet<string>();
            usedNames.Add(root.name);

            for (int i = 0; i < nodes.Count; i++)
            {
                string name = Json.Str(nodes[i], "name", null);
                if (string.IsNullOrEmpty(name)) name = "node_" + i;
                string unique = name;
                int n = 1;
                while (!usedNames.Add(unique)) unique = name + "_" + (n++);
                transforms[i] = new GameObject(unique).transform;
            }

            // parenting
            var hasParent = new bool[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                var children = Json.Arr(nodes[i], "children");
                if (children == null) continue;
                foreach (var c in children)
                {
                    int ci = (int)(double)c;
                    if (ci < 0 || ci >= nodes.Count) continue;
                    transforms[ci].SetParent(transforms[i], false);
                    hasParent[ci] = true;
                }
            }
            for (int i = 0; i < nodes.Count; i++)
                if (!hasParent[i]) transforms[i].SetParent(root.transform, false);

            // local TRS
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                var t = transforms[i];
                var m = Json.Floats(node, "matrix");
                if (m != null && m.Length == 16)
                {
                    var mat = new Matrix4x4();
                    for (int k = 0; k < 16; k++) mat[k % 4, k / 4] = m[k]; // column major
                    mat = asset.ConvMatrix(mat);
                    t.localPosition = mat.GetColumn(3);
                    t.localRotation = mat.rotation;
                    t.localScale = mat.lossyScale;
                }
                else
                {
                    var tr = Json.Floats(node, "translation");
                    var r = Json.Floats(node, "rotation");
                    var s = Json.Floats(node, "scale");
                    if (tr != null && tr.Length == 3) t.localPosition = asset.ConvPos(tr[0], tr[1], tr[2]);
                    if (r != null && r.Length == 4) t.localRotation = Normalize(asset.ConvRot(r[0], r[1], r[2], r[3]));
                    if (s != null && s.Length == 3) t.localScale = new Vector3(s[0], s[1], s[2]);
                }
            }

            // humanoid bones
            foreach (var kv in asset.HumanBones)
            {
                HumanBodyBones hb;
                if (!TryParseBone(kv.Key, out hb)) continue;
                if (kv.Value < 0 || kv.Value >= transforms.Length) continue;
                model.Bones[hb] = transforms[kv.Value];
            }

            // meshes
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < nodes.Count; i++)
            {
                int meshIndex = Json.Int(nodes[i], "mesh", -1);
                if (meshIndex < 0) continue;
                int skinIndex = Json.Int(nodes[i], "skin", -1);
                try
                {
                    BuildMesh(asset, model, transforms, transforms[i], meshIndex, skinIndex, root.transform, ref minY, ref maxY);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("Skipping mesh " + meshIndex + ": " + e.Message);
                }
            }
            if (minY > maxY) { minY = 0; maxY = 1.6f; }
            model.RestMinY = minY;
            model.RestMaxY = maxY;

            // humanoid avatar (model must be at rest pose, root at identity)
            model.CaptureRest();
            model.HumanAvatar = BuildAvatar(model);

            // spring bones
            try { SpringSetup.Read(asset, model); }
            catch (Exception e) { Plugin.Log.LogWarning("Hair/cloth physics disabled, could not read spring bones: " + e.Message); }

            return model;
        }

        static Quaternion Normalize(Quaternion q)
        {
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (m < 1e-8f) return Quaternion.identity;
            return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }

        public static bool TryParseBone(string name, out HumanBodyBones bone)
        {
            try
            {
                bone = (HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), name, false);
                return bone != HumanBodyBones.LastBone;
            }
            catch
            {
                bone = HumanBodyBones.LastBone;
                return false;
            }
        }

        sealed class PrimInfo
        {
            public int Material;
            public int[] Indices; // already offset into the combined vertex list
        }

        static void BuildMesh(VrmAsset asset, LoadedModel model, Transform[] nodes, Transform node, int meshIndex, int skinIndex,
                              Transform root, ref float minY, ref float maxY)
        {
            var glb = asset.Glb;
            var meshDef = glb.Meshes[meshIndex];
            var prims = Json.Arr(meshDef, "primitives");
            if (prims == null || prims.Count == 0) return;

            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var weights = new List<BoneWeight>();
            bool anyNormals = true;
            var vertexOffsetByAccessor = new Dictionary<int, int>();
            var primInfos = new List<PrimInfo>();

            foreach (var prim in prims)
            {
                int mode = Json.Int(prim, "mode", 4);
                if (mode != 4) continue; // triangles only
                var attrs = Json.Obj(prim, "attributes");
                if (attrs == null || !attrs.ContainsKey("POSITION")) continue;
                int posAcc = Json.Int(attrs, "POSITION", -1);

                int offset;
                if (!vertexOffsetByAccessor.TryGetValue(posAcc, out offset))
                {
                    offset = positions.Count;
                    vertexOffsetByAccessor[posAcc] = offset;
                    int c;
                    var p = glb.ReadFloats(posAcc, out c);
                    int count = p.Length / 3;
                    for (int v = 0; v < count; v++) positions.Add(asset.ConvPos(p[v * 3], p[v * 3 + 1], p[v * 3 + 2]));

                    if (attrs.ContainsKey("NORMAL"))
                    {
                        var nn = glb.ReadFloats(Json.Int(attrs, "NORMAL", -1), out c);
                        for (int v = 0; v < count; v++) normals.Add(asset.ConvPos(nn[v * 3], nn[v * 3 + 1], nn[v * 3 + 2]));
                    }
                    else
                    {
                        anyNormals = false;
                        for (int v = 0; v < count; v++) normals.Add(Vector3.up);
                    }

                    if (attrs.ContainsKey("TEXCOORD_0"))
                    {
                        var uv = glb.ReadFloats(Json.Int(attrs, "TEXCOORD_0", -1), out c);
                        for (int v = 0; v < count; v++) uvs.Add(new Vector2(uv[v * 2], 1f - uv[v * 2 + 1]));
                    }
                    else
                    {
                        for (int v = 0; v < count; v++) uvs.Add(Vector2.zero);
                    }

                    if (skinIndex >= 0 && attrs.ContainsKey("JOINTS_0") && attrs.ContainsKey("WEIGHTS_0"))
                    {
                        int jc, wc;
                        var j = glb.ReadInts(Json.Int(attrs, "JOINTS_0", -1), out jc);
                        var w = glb.ReadFloats(Json.Int(attrs, "WEIGHTS_0", -1), out wc);
                        int jointCount = Json.Arr(glb.Skins[skinIndex], "joints").Count;
                        var pi4 = new int[4];
                        var pw4 = new float[4];
                        for (int v = 0; v < count; v++)
                        {
                            // Unity wants valid indices and weights sorted from largest to smallest.
                            float sum = 0f;
                            for (int k = 0; k < 4; k++)
                            {
                                int ji = j[v * 4 + k];
                                float wi = w[v * 4 + k];
                                if (ji < 0 || ji >= jointCount || !(wi > 0f)) { ji = 0; wi = 0f; }
                                pi4[k] = ji; pw4[k] = wi; sum += wi;
                            }
                            if (sum > 1e-6f) for (int k = 0; k < 4; k++) pw4[k] /= sum;
                            else { pw4[0] = 1f; pw4[1] = pw4[2] = pw4[3] = 0f; }
                            Array.Sort(pw4, pi4);
                            weights.Add(new BoneWeight
                            {
                                boneIndex0 = pi4[3], boneIndex1 = pi4[2], boneIndex2 = pi4[1], boneIndex3 = pi4[0],
                                weight0 = pw4[3], weight1 = pw4[2], weight2 = pw4[1], weight3 = pw4[0]
                            });
                        }
                    }
                    else if (skinIndex >= 0)
                    {
                        for (int v = 0; v < count; v++) weights.Add(new BoneWeight { boneIndex0 = 0, weight0 = 1 });
                    }
                }

                int[] idx;
                if (Json.Has(prim, "indices"))
                {
                    int c;
                    idx = glb.ReadInts(Json.Int(prim, "indices", -1), out c);
                }
                else
                {
                    idx = new int[glb.AccessorCount(posAcc)];
                    for (int k = 0; k < idx.Length; k++) idx[k] = k;
                }
                // offset and flip winding (the axis conversion mirrors the model)
                var tris = new int[idx.Length - idx.Length % 3];
                for (int k = 0; k + 2 < idx.Length; k += 3)
                {
                    tris[k] = idx[k] + offset;
                    tris[k + 1] = idx[k + 2] + offset;
                    tris[k + 2] = idx[k + 1] + offset;
                }
                int matIndex = Json.Int(prim, "material", -1);
                float threshold;
                var alpha = asset.AlphaFor(matIndex, out threshold);
                if (alpha != null) tris = alpha.RemoveInvisible(tris, uvs, threshold);
                primInfos.Add(new PrimInfo { Material = matIndex, Indices = tris });
            }
            if (primInfos.Count == 0) return;

            // Fake double sided rendering with extra geometry when the chosen shader
            // cannot turn back face culling off.
            foreach (var pi in primInfos)
            {
                if (!asset.MaterialNeedsBackfaces(pi.Material)) continue;
                var remap = new Dictionary<int, int>();
                var back = new int[pi.Indices.Length];
                for (int k = 0; k < pi.Indices.Length; k++)
                {
                    int src = pi.Indices[k];
                    int dst;
                    if (!remap.TryGetValue(src, out dst))
                    {
                        dst = positions.Count;
                        positions.Add(positions[src]);
                        normals.Add(-normals[src]);
                        uvs.Add(uvs[src]);
                        if (weights.Count > 0) weights.Add(weights[src]);
                        remap[src] = dst;
                    }
                    back[k] = dst;
                }
                for (int k = 0; k + 2 < back.Length; k += 3) { int tmp = back[k + 1]; back[k + 1] = back[k + 2]; back[k + 2] = tmp; }
                var combined = new int[pi.Indices.Length * 2];
                Array.Copy(pi.Indices, combined, pi.Indices.Length);
                Array.Copy(back, 0, combined, pi.Indices.Length, back.Length);
                pi.Indices = combined;
            }

            var mesh = new Mesh();
            mesh.name = Json.Str(meshDef, "name", "vrm_mesh_" + meshIndex);
            if (positions.Count > 65000) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = primInfos.Count;
            for (int k = 0; k < primInfos.Count; k++) mesh.SetTriangles(primInfos[k].Indices, k, false);

            var mats = new Material[primInfos.Count];
            for (int k = 0; k < primInfos.Count; k++) mats[k] = asset.GetMaterial(primInfos[k].Material);

            if (skinIndex >= 0 && skinIndex < glb.Skins.Count && weights.Count == positions.Count)
            {
                var skin = glb.Skins[skinIndex];
                var jointList = Json.Arr(skin, "joints");
                var bones = new Transform[jointList.Count];
                for (int k = 0; k < bones.Length; k++) bones[k] = nodes[(int)(double)jointList[k]];

                var bindposes = new Matrix4x4[bones.Length];
                if (Json.Has(skin, "inverseBindMatrices"))
                {
                    int c;
                    var ibm = glb.ReadFloats(Json.Int(skin, "inverseBindMatrices", -1), out c);
                    for (int k = 0; k < bones.Length; k++)
                    {
                        var m = new Matrix4x4();
                        for (int e = 0; e < 16; e++) m[e % 4, e / 4] = ibm[k * 16 + e];
                        bindposes[k] = asset.ConvMatrix(m);
                    }
                }
                else
                {
                    for (int k = 0; k < bones.Length; k++)
                        bindposes[k] = bones[k].worldToLocalMatrix * root.localToWorldMatrix;
                }

                mesh.boneWeights = weights.ToArray();
                mesh.bindposes = bindposes;
                if (!anyNormals) mesh.RecalculateNormals();
                mesh.RecalculateBounds();

                // glTF ignores the transform of a skinned mesh node: vertices live in model space.
                var go = new GameObject(node.name + "_skin");
                go.transform.SetParent(root, false);
                var smr = go.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = mesh;
                smr.bones = bones;
                Transform rootBone = null;
                Transform hips;
                if (model.Bones.TryGetValue(HumanBodyBones.Hips, out hips)) rootBone = hips;
                else if (bones.Length > 0) rootBone = bones[0];
                smr.rootBone = rootBone;
                smr.sharedMaterials = mats;
                smr.updateWhenOffscreen = true;
                smr.quality = SkinQuality.Bone4;
                model.Renderers.Add(smr);

                // model space bounds at rest
                foreach (var p in positions)
                {
                    if (p.y < minY) minY = p.y;
                    if (p.y > maxY) maxY = p.y;
                }
            }
            else
            {
                if (!anyNormals) mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                var mf = node.gameObject.AddComponent<MeshFilter>();
                mf.sharedMesh = mesh;
                var mr = node.gameObject.AddComponent<MeshRenderer>();
                mr.sharedMaterials = mats;
                model.Renderers.Add(mr);
                var toRoot = root.worldToLocalMatrix * node.localToWorldMatrix;
                foreach (var p in positions)
                {
                    float y = toRoot.MultiplyPoint3x4(p).y;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        static Avatar BuildAvatar(LoadedModel model)
        {
            if (!model.Bones.ContainsKey(HumanBodyBones.Hips)) return null;
            try
            {
                var human = new List<HumanBone>();
                var boneNames = HumanTrait.BoneName;
                foreach (var kv in model.Bones)
                {
                    int i = (int)kv.Key;
                    if (i < 0 || i >= boneNames.Length) continue;
                    var hb = new HumanBone();
                    hb.boneName = kv.Value.name;
                    hb.humanName = boneNames[i];
                    hb.limit.useDefaultValues = true;
                    human.Add(hb);
                }

                var skeleton = new List<SkeletonBone>();
                foreach (var t in model.Root.GetComponentsInChildren<Transform>(true))
                {
                    skeleton.Add(new SkeletonBone
                    {
                        name = t.name,
                        position = t.localPosition,
                        rotation = t.localRotation,
                        scale = t.localScale
                    });
                }

                var desc = new HumanDescription
                {
                    human = human.ToArray(),
                    skeleton = skeleton.ToArray(),
                    upperArmTwist = 0.5f,
                    lowerArmTwist = 0.5f,
                    upperLegTwist = 0.5f,
                    lowerLegTwist = 0.5f,
                    armStretch = 0.05f,
                    legStretch = 0.05f,
                    feetSpacing = 0f,
                    hasTranslationDoF = false
                };
                var avatar = AvatarBuilder.BuildHumanAvatar(model.Root, desc);
                avatar.name = "VRoidSisyphusAvatar";
                if (!avatar.isValid || !avatar.isHuman)
                {
                    Plugin.Log.LogWarning("Unity rejected the VRM humanoid description; falling back to direct bone copying.");
                    UnityEngine.Object.Destroy(avatar);
                    return null;
                }
                return avatar;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Could not build humanoid avatar: " + e.Message);
                return null;
            }
        }
    }
}
