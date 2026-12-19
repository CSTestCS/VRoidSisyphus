using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace VRoidSisyphus
{
    public enum RetargetMode { Auto, Humanoid, DirectBones }

    /// <summary>
    /// Puts a VRM model on top of one Sisyphus: hides his renderers, scales the model to his
    /// height and copies his pose onto it every frame.
    /// </summary>
    public sealed class AvatarDriver
    {
        public readonly Animator Source;
        public readonly LoadedModel Model;
        readonly Transform srcRoot;
        readonly List<Renderer> hidden = new List<Renderer>();
        readonly SpringSimulator springs;
        readonly AnimatorCullingMode originalCulling;
        bool showOriginal;
        int lastPoseFrame = -1, lastSpringFrame = -1;
        float lastSpringTime;

        // humanoid retargeting
        HumanPoseHandler srcHandler, dstHandler;
        HumanPose pose;

        // direct bone retargeting
        sealed class BonePair
        {
            public HumanBodyBones Bone;
            public Transform Src, Dst;
            public Quaternion SrcRest;       // in source root space
            public Quaternion DstRestAligned; // in avatar root space
        }
        readonly List<BonePair> pairs = new List<BonePair>();
        Transform srcHips, dstHips;
        Vector3 srcHipsRest;
        float hipsRatio = 1f;
        float srcFloor;

        public bool UsingHumanoid { get { return srcHandler != null; } }
        public float Scale { get; private set; }

        public AvatarDriver(Animator source, LoadedModel model, Config cfg)
        {
            Source = source;
            Model = model;
            srcRoot = source.transform;
            originalCulling = source.cullingMode;

            // --- measure Sisyphus ---------------------------------------------------------
            float srcMin, srcMax;
            MeasureSource(out srcMin, out srcMax);
            float srcHeight = srcMax - srcMin;
            float dstHeight = model.RestHeight;
            if (cfg.TargetHeight > 0.01f)
            {
                // TargetHeight is in metres in world space
                float rootScale = Mathf.Abs(srcRoot.lossyScale.y);
                srcHeight = cfg.TargetHeight / (rootScale > 1e-6f ? rootScale : 1f);
            }
            Scale = (dstHeight > 1e-4f && srcHeight > 1e-4f ? srcHeight / dstHeight : 1f) * cfg.HeightMultiplier;
            srcFloor = srcMin;

            // --- attach ----------------------------------------------------------------------
            var t = model.Root.transform;
            t.SetParent(srcRoot, false);
            t.localPosition = new Vector3(0f, 0f, 0f);
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one * Scale;
            SetLayer(model.Root, source.gameObject.layer);

            Plugin.Log.LogInfo(string.Format("Sisyphus '{0}' height {1:0.###} (local units, world x{2:0.###}); avatar height {3:0.###} m -> scale {4:0.####}",
                source.name, srcHeight, Mathf.Abs(srcRoot.lossyScale.y), dstHeight, Scale));

            // --- retarget setup --------------------------------------------------------------
            bool wantHumanoid = cfg.Retarget != RetargetMode.DirectBones;
            if (wantHumanoid && source.isHuman && source.avatar != null && model.HumanAvatar != null)
            {
                try
                {
                    srcHandler = new HumanPoseHandler(source.avatar, srcRoot);
                    dstHandler = new HumanPoseHandler(model.HumanAvatar, t);
                    pose = new HumanPose();
                    Plugin.Log.LogInfo("Retargeting with Unity humanoid muscles (Sisyphus has a Humanoid rig).");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("Humanoid retarget failed (" + e.Message + "), using direct bone copy.");
                    DisposeHandlers();
                }
            }
            if (srcHandler == null)
            {
                if (cfg.Retarget == RetargetMode.Humanoid)
                    Plugin.Log.LogWarning("RetargetMode=Humanoid but Sisyphus' rig is not Humanoid; using direct bone copy.");
                SetupDirect(cfg);
            }

            springs = new SpringSimulator(model);
            Plugin.Log.LogInfo("Spring bones (hair/cloth): " + springs.Count + " joints.");

            source.cullingMode = AnimatorCullingMode.AlwaysAnimate; // keep animating although his mesh is hidden
            SetOriginalVisible(cfg.ShowOriginal);
            ApplyPose();
            springs.Reset();
        }

        static void SetLayer(GameObject go, int layer)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
        }

        public bool Alive { get { return Source != null && Model.Root != null; } }

        public void SetOriginalVisible(bool visible)
        {
            showOriginal = visible;
            foreach (var r in hidden) if (r != null) r.forceRenderingOff = false;
            hidden.Clear();
            if (Source == null) return;
            var mine = new HashSet<Renderer>(Model.Renderers);
            foreach (var r in srcRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (mine.Contains(r)) continue;
                // leave effects alone (dust, trails...); checked by name to avoid extra engine module references
                string tn = r.GetType().Name;
                if (tn == "ParticleSystemRenderer" || tn == "TrailRenderer" || tn == "LineRenderer" || tn == "VFXRenderer") continue;
                if (!visible) r.forceRenderingOff = true;
                hidden.Add(r);
            }
        }

        public void SetAvatarVisible(bool visible)
        {
            foreach (var r in Model.Renderers) if (r != null) r.enabled = visible;
        }

        /// <summary>Called late in the frame (LateUpdate and right before rendering).</summary>
        public void Tick(bool beforeRender)
        {
            if (!Alive) return;
            if (!showOriginal)
            {
                // the game may re-enable or swap renderers (e.g. after respawning)
                if (Time.frameCount % 30 == 0) SetOriginalVisible(false);
            }
            ApplyPose();
            lastPoseFrame = Time.frameCount;

            if (beforeRender || lastSpringFrame < Time.frameCount - 1)
            {
                if (lastSpringFrame != Time.frameCount)
                {
                    float now = Time.time;
                    float dt = lastSpringFrame < 0 ? 0f : now - lastSpringTime;
                    springs.Update(dt);
                    lastSpringTime = now;
                    lastSpringFrame = Time.frameCount;
                }
            }
        }

        void ApplyPose()
        {
            if (srcHandler != null)
            {
                srcHandler.GetHumanPose(ref pose);
                dstHandler.SetHumanPose(ref pose);
                // HumanPoseHandler leaves the avatar root where it is; nothing else to do.
                return;
            }
            ApplyDirect();
        }

        // ----------------------------------------------------------------------------------
        // Direct bone copy: works for any rig as long as the bones can be identified.
        // Each target bone gets the same world-space rotation *change* (relative to the rest
        // pose) as the matching source bone. Rest poses are first lined up bone by bone, so an
        // A-posed Sisyphus still drives a T-posed VRoid model correctly.
        // ----------------------------------------------------------------------------------

        static readonly HumanBodyBones[][] ChildOf = BuildChildTable();

        static HumanBodyBones[][] BuildChildTable()
        {
            var t = new HumanBodyBones[(int)HumanBodyBones.LastBone][];
            for (int i = 0; i < t.Length; i++) t[i] = new HumanBodyBones[0];
            Action<HumanBodyBones, HumanBodyBones[]> s = (b, c) => t[(int)b] = c;
            s(HumanBodyBones.Hips, new[] { HumanBodyBones.Spine });
            s(HumanBodyBones.Spine, new[] { HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head });
            s(HumanBodyBones.Chest, new[] { HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head });
            s(HumanBodyBones.UpperChest, new[] { HumanBodyBones.Neck, HumanBodyBones.Head });
            s(HumanBodyBones.Neck, new[] { HumanBodyBones.Head });
            foreach (var side in new[] { "Left", "Right" })
            {
                Func<string, HumanBodyBones> B = n => (HumanBodyBones)Enum.Parse(typeof(HumanBodyBones), side + n);
                s(B("Shoulder"), new[] { B("UpperArm") });
                s(B("UpperArm"), new[] { B("LowerArm") });
                s(B("LowerArm"), new[] { B("Hand") });
                s(B("Hand"), new[] { B("MiddleProximal"), B("RingProximal"), B("IndexProximal") });
                s(B("UpperLeg"), new[] { B("LowerLeg") });
                s(B("LowerLeg"), new[] { B("Foot") });
                s(B("Foot"), new[] { B("Toes") });
                foreach (var f in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
                {
                    s(B(f + "Proximal"), new[] { B(f + "Intermediate") });
                    s(B(f + "Intermediate"), new[] { B(f + "Distal") });
                }
            }
            return t;
        }

        static HumanBodyBones ParentOf(HumanBodyBones b)
        {
            for (int i = 0; i < ChildOf.Length; i++)
                foreach (var c in ChildOf[i]) if (c == b) return (HumanBodyBones)i;
            return HumanBodyBones.LastBone;
        }

        void SetupDirect(Config cfg)
        {
            // source bone map
            Dictionary<HumanBodyBones, Transform> src;
            if (Source.isHuman)
            {
                src = new Dictionary<HumanBodyBones, Transform>();
                for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
                {
                    var tr = Source.GetBoneTransform((HumanBodyBones)i);
                    if (tr != null) src[(HumanBodyBones)i] = tr;
                }
                BoneGuesser.ApplyOverrides(srcRoot, srcRoot.GetComponentsInChildren<Transform>(true), src, cfg.BoneOverrides);
            }
            else
            {
                src = BoneGuesser.Guess(srcRoot, cfg.BoneOverrides);
            }

            var sb = new StringBuilder("Sisyphus bone mapping: ");
            foreach (var kv in src) sb.Append(kv.Key).Append('=').Append(kv.Value.name).Append("; ");
            Plugin.Log.LogInfo(sb.ToString());

            // source rest pose from skin bind poses (independent of the current animation frame)
            var srcRest = new Dictionary<Transform, Matrix4x4>();
            var toRoot = srcRoot.worldToLocalMatrix;
            foreach (var smr in srcRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (Model.Renderers.Contains(smr) || smr.sharedMesh == null) continue;
                var bones = smr.bones;
                var bind = smr.sharedMesh.bindposes;
                var meshToRoot = toRoot * smr.transform.localToWorldMatrix;
                for (int i = 0; i < bones.Length && i < bind.Length; i++)
                {
                    if (bones[i] == null || srcRest.ContainsKey(bones[i])) continue;
                    srcRest[bones[i]] = meshToRoot * bind[i].inverse;
                }
            }
            Func<Transform, Matrix4x4> restOf = null;
            restOf = tr =>
            {
                Matrix4x4 m;
                if (srcRest.TryGetValue(tr, out m)) return m;
                if (tr == srcRoot || tr.parent == null) return Matrix4x4.identity;
                // not skinned: use its current local transform under the parent's rest transform
                m = restOf(tr.parent) * Matrix4x4.TRS(tr.localPosition, tr.localRotation, tr.localScale);
                srcRest[tr] = m;
                return m;
            };

            // target rest pose (model is still at rest here, relative to its own root)
            var dstRoot = Model.Root.transform;
            Func<Transform, Quaternion> dstRestRot = tr => Quaternion.Inverse(dstRoot.rotation) * tr.rotation;
            Func<Transform, Vector3> dstRestPos = tr => dstRoot.InverseTransformPoint(tr.position);

            var align = new Dictionary<HumanBodyBones, Quaternion>();
            for (int i = 0; i < (int)HumanBodyBones.LastBone; i++)
            {
                var b = (HumanBodyBones)i;
                Transform s, d;
                if (!src.TryGetValue(b, out s) || !Model.Bones.TryGetValue(b, out d)) continue;

                Quaternion q = Quaternion.identity;
                bool found = false;
                foreach (var c in ChildOf[i])
                {
                    Transform sc, dc;
                    if (!src.TryGetValue(c, out sc) || !Model.Bones.TryGetValue(c, out dc)) continue;
                    Vector3 sDir = (Vector3)restOf(sc).GetColumn(3) - (Vector3)restOf(s).GetColumn(3);
                    Vector3 dDir = dstRestPos(dc) - dstRestPos(d);
                    if (sDir.sqrMagnitude < 1e-10f || dDir.sqrMagnitude < 1e-10f) continue;
                    q = Quaternion.FromToRotation(dDir, sDir);
                    found = true;
                    break;
                }
                if (!found)
                {
                    // leaf bones (head, hands without fingers, toes) follow their parent's alignment
                    var p = ParentOf(b);
                    Quaternion pq;
                    if (p != HumanBodyBones.LastBone && align.TryGetValue(p, out pq)) q = pq;
                }
                align[b] = q;

                pairs.Add(new BonePair
                {
                    Bone = b,
                    Src = s,
                    Dst = d,
                    SrcRest = restOf(s).rotation,
                    DstRestAligned = q * dstRestRot(d)
                });
            }
            // parents first so children are set after the bones above them
            pairs.Sort((a, b) => Depth(a.Dst).CompareTo(Depth(b.Dst)));

            src.TryGetValue(HumanBodyBones.Hips, out srcHips);
            Model.Bones.TryGetValue(HumanBodyBones.Hips, out dstHips);
            if (srcHips != null && dstHips != null)
            {
                srcHipsRest = restOf(srcHips).GetColumn(3);
                float srcHipH = srcHipsRest.y - srcFloor;
                float dstHipH = (dstRestPos(dstHips).y - Model.RestMinY) * Scale;
                hipsRatio = srcHipH > 1e-4f ? dstHipH / srcHipH : 1f;
            }
            Plugin.Log.LogInfo("Direct bone copy: " + pairs.Count + " bones matched.");
        }

        static int Depth(Transform t) { int d = 0; while (t != null) { d++; t = t.parent; } return d; }

        void ApplyDirect()
        {
            var dstRoot = Model.Root.transform;
            var srcRootRot = srcRoot.rotation;
            var invSrcRootRot = Quaternion.Inverse(srcRootRot);

            if (srcHips != null && dstHips != null)
            {
                // hips position in source root space, scaled to the avatar's leg length
                Vector3 p = srcRoot.InverseTransformPoint(srcHips.position);
                Vector3 floor = new Vector3(0f, srcFloor, 0f);
                Vector3 target = floor + (p - floor) * hipsRatio;
                dstHips.position = srcRoot.TransformPoint(target);
            }

            foreach (var bp in pairs)
            {
                if (bp.Src == null || bp.Dst == null) continue;
                var cur = invSrcRootRot * bp.Src.rotation;              // source bone, root space
                var delta = cur * Quaternion.Inverse(bp.SrcRest);         // change from rest
                bp.Dst.rotation = dstRoot.rotation * (delta * bp.DstRestAligned);
            }
        }

        // ----------------------------------------------------------------------------------

        void MeasureSource(out float minY, out float maxY)
        {
            minY = float.MaxValue; maxY = float.MinValue;
            var toRoot = srcRoot.worldToLocalMatrix;
            foreach (var smr in srcRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (Model.Renderers.Contains(smr) || smr.sharedMesh == null) continue;
                var b = smr.sharedMesh.bounds; // bind pose, mesh space; available even for non-readable meshes
                var m = toRoot * smr.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    float y = m.MultiplyPoint3x4(c).y;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (minY > maxY)
            {
                // no skinned mesh: fall back to the humanoid bones
                minY = 0f; maxY = 1.8f;
                if (Source.isHuman)
                {
                    var head = Source.GetBoneTransform(HumanBodyBones.Head);
                    if (head != null) maxY = srcRoot.InverseTransformPoint(head.position).y * 1.08f;
                }
            }
        }

        void DisposeHandlers()
        {
            if (srcHandler != null) { srcHandler.Dispose(); srcHandler = null; }
            if (dstHandler != null) { dstHandler.Dispose(); dstHandler = null; }
        }

        public void Destroy()
        {
            DisposeHandlers();
            if (Source != null)
            {
                Source.cullingMode = originalCulling;
                foreach (var r in hidden) if (r != null) r.forceRenderingOff = false;
            }
            hidden.Clear();
            if (Model.Root != null) UnityEngine.Object.Destroy(Model.Root);
            if (Model.HumanAvatar != null) UnityEngine.Object.Destroy(Model.HumanAvatar);
            foreach (var r in Model.Renderers)
            {
                var smr = r as SkinnedMeshRenderer;
                if (smr != null && smr.sharedMesh != null) UnityEngine.Object.Destroy(smr.sharedMesh);
                var mf = r != null ? r.GetComponent<MeshFilter>() : null;
                if (mf != null && mf.sharedMesh != null) UnityEngine.Object.Destroy(mf.sharedMesh);
            }
        }
    }
}
