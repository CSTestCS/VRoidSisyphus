using System.Collections.Generic;
using UnityEngine;

namespace VRoidSisyphus
{
    public sealed class SpringCollider
    {
        public Transform Node;
        public Vector3 Offset;
        public Vector3 Tail;      // capsule end (VRM 1.0 only)
        public bool Capsule;
        public float Radius;
        // per-frame world data
        public Vector3 WorldA, WorldB;
        public float WorldRadius;
    }

    public sealed class SpringJoint
    {
        public Transform Node;
        public Transform Tail;          // null => virtual tail at LocalTail
        public Vector3 LocalTail;       // tail position in Node's local space at rest
        public Quaternion RestLocalRotation;
        public Vector3 BoneAxis;
        public float Stiffness = 1f;
        public float GravityPower;
        public Vector3 GravityDir = Vector3.down;
        public float Drag = 0.4f;
        public float HitRadius = 0.02f;
        public List<SpringCollider> Colliders = new List<SpringCollider>();
        // state
        public Vector3 CurrentTail, PrevTail;
    }

    /// <summary>Reads VRM 0.x "secondaryAnimation" or VRM 1.0 "VRMC_springBone".</summary>
    public static class SpringSetup
    {
        public static void Read(VrmAsset asset, LoadedModel model)
        {
            var ext = asset.Glb.Extensions;
            if (ext == null) return;
            var v1 = Json.Obj(ext, "VRMC_springBone");
            if (v1 != null) { ReadVrm1(asset, model, v1); return; }
            var v0 = Json.Obj(Json.Obj(ext, "VRM"), "secondaryAnimation");
            if (v0 != null) ReadVrm0(model, v0);
        }

        static Transform NodeAt(LoadedModel model, int i)
        {
            return i >= 0 && i < model.Nodes.Length ? model.Nodes[i] : null;
        }

        static Vector3 Vec(object o, Vector3 def)
        {
            var d = o as Dictionary<string, object>;
            if (d == null) return def;
            return new Vector3((float)Json.Num(d, "x", def.x), (float)Json.Num(d, "y", def.y), (float)Json.Num(d, "z", def.z));
        }

        // VRM 0.x stores spring values in Unity (left handed) space already.
        static void ReadVrm0(LoadedModel model, Dictionary<string, object> sec)
        {
            var groups = new List<List<SpringCollider>>();
            var cgs = Json.Arr(sec, "colliderGroups");
            if (cgs != null)
            {
                foreach (var g in cgs)
                {
                    var list = new List<SpringCollider>();
                    var node = NodeAt(model, Json.Int(g, "node", -1));
                    var cols = Json.Arr(g, "colliders");
                    if (node != null && cols != null)
                    {
                        foreach (var c in cols)
                        {
                            var col = new SpringCollider
                            {
                                Node = node,
                                Offset = Vec(Json.Get(c, "offset"), Vector3.zero),
                                Radius = (float)Json.Num(c, "radius", 0.05)
                            };
                            list.Add(col);
                            model.SpringColliders.Add(col);
                        }
                    }
                    groups.Add(list);
                }
            }

            var boneGroups = Json.Arr(sec, "boneGroups");
            if (boneGroups == null) return;
            var claimed = new HashSet<Transform>();
            foreach (var bg in boneGroups)
            {
                float stiffness = (float)Json.Num(bg, "stiffiness", Json.Num(bg, "stiffness", 1.0));
                float gravityPower = (float)Json.Num(bg, "gravityPower", 0);
                Vector3 gravityDir = Vec(Json.Get(bg, "gravityDir"), Vector3.down);
                float drag = (float)Json.Num(bg, "dragForce", 0.4);
                float hit = (float)Json.Num(bg, "hitRadius", 0.02);
                var colliders = new List<SpringCollider>();
                var cg = Json.Arr(bg, "colliderGroups");
                if (cg != null)
                    foreach (var gi in cg)
                    {
                        int idx = (int)(double)gi;
                        if (idx >= 0 && idx < groups.Count) colliders.AddRange(groups[idx]);
                    }

                var bones = Json.Arr(bg, "bones");
                if (bones == null) continue;
                foreach (var b in bones)
                {
                    var t = NodeAt(model, (int)(double)b);
                    if (t == null) continue;
                    AddRecursive(model, t, stiffness, gravityPower, gravityDir, drag, hit, colliders, claimed);
                }
            }
        }

        static void AddRecursive(LoadedModel model, Transform t, float stiffness, float gravityPower, Vector3 gravityDir,
                                 float drag, float hit, List<SpringCollider> colliders, HashSet<Transform> claimed)
        {
            if (claimed.Add(t))
            {
                var j = new SpringJoint
                {
                    Node = t,
                    Stiffness = stiffness,
                    GravityPower = gravityPower,
                    GravityDir = gravityDir,
                    Drag = drag,
                    HitRadius = hit,
                    Colliders = colliders,
                    RestLocalRotation = t.localRotation
                };
                if (t.childCount > 0)
                {
                    j.Tail = t.GetChild(0);
                    j.LocalTail = j.Tail.localPosition;
                }
                else if (t.parent != null)
                {
                    var delta = t.position - t.parent.position;
                    var tailWorld = t.position + (delta.sqrMagnitude > 1e-10f ? delta.normalized : Vector3.down) * 0.07f;
                    j.LocalTail = t.InverseTransformPoint(tailWorld);
                }
                if (j.LocalTail.sqrMagnitude > 1e-10f)
                {
                    j.BoneAxis = j.LocalTail.normalized;
                    model.SpringJoints.Add(j);
                }
            }
            for (int i = 0; i < t.childCount; i++)
                AddRecursive(model, t.GetChild(i), stiffness, gravityPower, gravityDir, drag, hit, colliders, claimed);
        }

        static Vector3 V3(VrmAsset asset, float[] a, Vector3 def)
        {
            if (a == null || a.Length < 3) return def;
            return asset.ConvPos(a[0], a[1], a[2]);
        }

        static void ReadVrm1(VrmAsset asset, LoadedModel model, Dictionary<string, object> sb)
        {
            var colliders = new List<SpringCollider>();
            var cols = Json.Arr(sb, "colliders");
            if (cols != null)
            {
                foreach (var c in cols)
                {
                    var node = NodeAt(model, Json.Int(c, "node", -1));
                    var shape = Json.Obj(c, "shape");
                    SpringCollider col = null;
                    if (node != null && shape != null)
                    {
                        var sphere = Json.Obj(shape, "sphere");
                        var capsule = Json.Obj(shape, "capsule");
                        if (sphere != null)
                            col = new SpringCollider { Node = node, Offset = V3(asset, Json.Floats(sphere, "offset"), Vector3.zero), Radius = (float)Json.Num(sphere, "radius", 0) };
                        else if (capsule != null)
                            col = new SpringCollider
                            {
                                Node = node,
                                Capsule = true,
                                Offset = V3(asset, Json.Floats(capsule, "offset"), Vector3.zero),
                                Tail = V3(asset, Json.Floats(capsule, "tail"), Vector3.zero),
                                Radius = (float)Json.Num(capsule, "radius", 0)
                            };
                    }
                    colliders.Add(col);
                    if (col != null) model.SpringColliders.Add(col);
                }
            }
            var groups = new List<List<SpringCollider>>();
            var cgs = Json.Arr(sb, "colliderGroups");
            if (cgs != null)
            {
                foreach (var g in cgs)
                {
                    var list = new List<SpringCollider>();
                    var idx = Json.Arr(g, "colliders");
                    if (idx != null)
                        foreach (var i in idx)
                        {
                            int k = (int)(double)i;
                            if (k >= 0 && k < colliders.Count && colliders[k] != null) list.Add(colliders[k]);
                        }
                    groups.Add(list);
                }
            }

            var springs = Json.Arr(sb, "springs");
            if (springs == null) return;
            foreach (var s in springs)
            {
                var springCols = new List<SpringCollider>();
                var cg = Json.Arr(s, "colliderGroups");
                if (cg != null)
                    foreach (var gi in cg)
                    {
                        int k = (int)(double)gi;
                        if (k >= 0 && k < groups.Count) springCols.AddRange(groups[k]);
                    }
                var joints = Json.Arr(s, "joints");
                if (joints == null) continue;
                for (int i = 0; i < joints.Count; i++)
                {
                    var jd = joints[i];
                    var t = NodeAt(model, Json.Int(jd, "node", -1));
                    if (t == null) continue;
                    var j = new SpringJoint
                    {
                        Node = t,
                        Stiffness = (float)Json.Num(jd, "stiffness", 1.0),
                        GravityPower = (float)Json.Num(jd, "gravityPower", 0),
                        GravityDir = V3(asset, Json.Floats(jd, "gravityDir"), Vector3.down),
                        Drag = (float)Json.Num(jd, "dragForce", 0.5),
                        HitRadius = (float)Json.Num(jd, "hitRadius", 0),
                        Colliders = springCols,
                        RestLocalRotation = t.localRotation
                    };
                    if (i + 1 < joints.Count)
                    {
                        var tail = NodeAt(model, Json.Int(joints[i + 1], "node", -1));
                        if (tail == null) continue;
                        j.Tail = tail;
                        j.LocalTail = t.InverseTransformPoint(tail.position);
                    }
                    else
                    {
                        // The last joint of a VRM 1.0 chain is only a tail: it is not rotated.
                        continue;
                    }
                    if (j.LocalTail.sqrMagnitude < 1e-10f) continue;
                    j.BoneAxis = j.LocalTail.normalized;
                    model.SpringJoints.Add(j);
                }
            }
        }
    }

    /// <summary>Verlet spring simulation equivalent to UniVRM's spring bone.</summary>
    public sealed class SpringSimulator
    {
        readonly List<SpringJoint> joints;
        readonly List<SpringCollider> colliders;
        readonly Transform root;
        bool initialized;
        Vector3 lastRootPos;

        public SpringSimulator(LoadedModel model)
        {
            joints = model.SpringJoints;
            colliders = model.SpringColliders;
            root = model.Root.transform;
        }

        public int Count { get { return joints.Count; } }

        public void Reset()
        {
            foreach (var j in joints)
            {
                if (j.Node == null) continue;
                j.Node.localRotation = j.RestLocalRotation;
                j.CurrentTail = j.PrevTail = j.Node.TransformPoint(j.LocalTail);
            }
            if (root != null) lastRootPos = root.position;
            initialized = true;
        }

        public void Update(float dt)
        {
            if (joints.Count == 0 || root == null) return;
            float scale = Mathf.Abs(root.lossyScale.y);
            if (!initialized) { Reset(); return; }
            // teleport (respawn, cut-scene...) => restart instead of whipping the hair across the map
            if ((root.position - lastRootPos).sqrMagnitude > (2f * scale) * (2f * scale)) { Reset(); return; }
            lastRootPos = root.position;
            if (dt <= 0f) return;
            dt = Mathf.Min(dt, 1f / 20f);

            foreach (var c in colliders)
            {
                if (c.Node == null) continue;
                c.WorldA = c.Node.TransformPoint(c.Offset);
                c.WorldB = c.Capsule ? c.Node.TransformPoint(c.Tail) : c.WorldA;
                c.WorldRadius = c.Radius * scale;
            }

            foreach (var j in joints)
            {
                var t = j.Node;
                if (t == null) continue;
                var parentRot = t.parent != null ? t.parent.rotation : Quaternion.identity;
                var restRot = parentRot * j.RestLocalRotation;
                var pos = t.position;
                float length = (t.TransformPoint(j.LocalTail) - pos).magnitude;
                if (length < 1e-6f) continue;

                var inertia = (j.CurrentTail - j.PrevTail) * (1f - j.Drag);
                var stiff = restRot * j.BoneAxis * (j.Stiffness * dt * scale);
                var external = j.GravityDir * (j.GravityPower * dt * scale);
                var next = j.CurrentTail + inertia + stiff + external;
                next = pos + (next - pos).normalized * length;

                float hit = j.HitRadius * scale;
                foreach (var c in j.Colliders)
                {
                    if (c.Node == null) continue;
                    Vector3 center = c.WorldA;
                    if (c.Capsule)
                    {
                        var ab = c.WorldB - c.WorldA;
                        float denom = ab.sqrMagnitude;
                        float tt = denom > 1e-10f ? Mathf.Clamp01(Vector3.Dot(next - c.WorldA, ab) / denom) : 0f;
                        center = c.WorldA + ab * tt;
                    }
                    float r = hit + c.WorldRadius;
                    var d = next - center;
                    if (d.sqrMagnitude <= r * r)
                    {
                        var n = d.sqrMagnitude > 1e-12f ? d.normalized : Vector3.up;
                        var pushed = center + n * r;
                        next = pos + (pushed - pos).normalized * length;
                    }
                }

                j.PrevTail = j.CurrentTail;
                j.CurrentTail = next;

                var from = restRot * j.BoneAxis;
                t.rotation = Quaternion.FromToRotation(from, next - pos) * restRot;
            }
        }
    }
}
