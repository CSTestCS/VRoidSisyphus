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

        readonly VrmAsset asset;
        readonly Config cfg;
        readonly float attachTime;
        bool checkedOnce, loggedLate;
        float srcWorldHeightLocal; // Sisyphus' height in srcRoot local units

        public AvatarDriver(Animator source, LoadedModel model, VrmAsset asset, Config cfg)
        {
            Source = source;
            Model = model;
            this.asset = asset;
            this.cfg = cfg;
            srcRoot = source.transform;
            originalCulling = source.cullingMode;

            // --- measure Sisyphus and the avatar (before attaching: the model is at rest) -------
            float srcMin, srcMax;
            MeasureSource(out srcMin, out srcMax);
            float boundsSrc = srcMax - srcMin;
            float boundsDst = model.RestHeight;
            float boneSrc = SourceBoneHeight();
            float boneDst = AvatarBoneHeight();
            float ratio;
            string how;
            if (boneSrc > 1e-4f && boneDst > 1e-4f)
            {
                // feet-to-head distance at rest; ignores hair, hats, props and capes
                ratio = boneSrc / boneDst;
                how = "skeleton (feet to head)";
            }
            else if (boundsSrc > 1e-4f && boundsDst > 1e-4f)
            {
                ratio = boundsSrc / boundsDst;
                how = "mesh bounds";
            }
            else { ratio = 1f; how = "nothing measurable, using 1"; }
            if (cfg.TargetHeight > 0.01f && boundsDst > 1e-4f)
            {
                float rootScale = Mathf.Abs(srcRoot.lossyScale.y);
                ratio = cfg.TargetHeight / (rootScale > 1e-6f ? rootScale : 1f) / boundsDst;
                how = "OverrideHeightMeters";
            }
            if (float.IsNaN(ratio) || float.IsInfinity(ratio) || ratio <= 0f) { ratio = 1f; how += " (invalid, reset to 1)"; }
            Scale = ratio * cfg.HeightMultiplier;
            srcFloor = srcMin;
            srcWorldHeightLocal = boundsSrc > 1e-4f ? boundsSrc : (boneSrc > 0 ? boneSrc * 1.1f : 1.8f);

            Plugin.Log.LogInfo(string.Format(
                "Sisyphus '{0}': bounds height {1:0.###}, skeleton height {2:0.###} (local units; his world scale {3:0.###}). " +
                "Avatar: bounds height {4:0.###} m, skeleton height {5:0.###} m. Scale {6:0.####} from {7}.",
                source.name, boundsSrc, boneSrc, Mathf.Abs(srcRoot.lossyScale.y), boundsDst, boneDst, Scale, how));

            // --- attach ----------------------------------------------------------------------
            var t = model.Root.transform;
            t.SetParent(srcRoot, false);
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one * Scale;
            SetLayer(model.Root, VisibleLayer());

            SetupRetarget(cfg.Retarget);

            springs = new SpringSimulator(model);
            Plugin.Log.LogInfo("Spring bones (hair/cloth): " + springs.Count + " joints.");

            source.cullingMode = AnimatorCullingMode.AlwaysAnimate; // keep animating although his mesh is hidden
            SetOriginalVisible(cfg.ShowOriginal);
            ApplyPose();
            springs.Reset();
            attachTime = Time.unscaledTime;
        }

        void SetupRetarget(RetargetMode mode)
        {
            DisposeHandlers();
            pairs.Clear();
            srcHips = dstHips = null;
            Model.RestoreRest();
            if (mode != RetargetMode.DirectBones && Source.isHuman && Source.avatar != null && Model.HumanAvatar != null)
            {
                try
                {
                    srcHandler = new HumanPoseHandler(Source.avatar, srcRoot);
                    dstHandler = new HumanPoseHandler(Model.HumanAvatar, Model.Root.transform);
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
                if (mode == RetargetMode.Humanoid)
                    Plugin.Log.LogWarning("RetargetMode=Humanoid but it is not possible here; using direct bone copy.");
                SetupDirect(cfg);
            }
        }

        // ---- measuring ------------------------------------------------------------------------

        Dictionary<HumanBodyBones, Transform> srcBoneMap;

        Dictionary<HumanBodyBones, Transform> SourceBones()
        {
            if (srcBoneMap != null) return srcBoneMap;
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
            srcBoneMap = src;
            return src;
        }

        Dictionary<Transform, Matrix4x4> srcRestCache;

        /// <summary>A bone's rest (bind) pose in Sisyphus' root space, from his skin data.</summary>
        Matrix4x4 SrcRest(Transform tr)
        {
            if (srcRestCache == null)
            {
                srcRestCache = new Dictionary<Transform, Matrix4x4>();
                var toRoot = srcRoot.worldToLocalMatrix;
                foreach (var smr in srcRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (Model.Renderers.Contains(smr) || smr.sharedMesh == null) continue;
                    var bones = smr.bones;
                    var bind = smr.sharedMesh.bindposes;
                    var meshToRoot = toRoot * smr.transform.localToWorldMatrix;
                    for (int i = 0; i < bones.Length && i < bind.Length; i++)
                    {
                        if (bones[i] == null || srcRestCache.ContainsKey(bones[i])) continue;
                        srcRestCache[bones[i]] = meshToRoot * bind[i].inverse;
                    }
                }
            }
            Matrix4x4 m;
            if (srcRestCache.TryGetValue(tr, out m)) return m;
            if (tr == srcRoot || tr.parent == null) return Matrix4x4.identity;
            // not skinned: its current local transform under the parent's rest transform
            m = SrcRest(tr.parent) * Matrix4x4.TRS(tr.localPosition, tr.localRotation, tr.localScale);
            srcRestCache[tr] = m;
            return m;
        }

        float SourceBoneHeight()
        {
            try
            {
                var b = SourceBones();
                Transform head, lf, rf;
                if (!b.TryGetValue(HumanBodyBones.Head, out head)) return 0f;
                float headY = SrcRest(head).GetColumn(3).y;
                float footY = float.MaxValue;
                if (b.TryGetValue(HumanBodyBones.LeftFoot, out lf)) footY = Mathf.Min(footY, SrcRest(lf).GetColumn(3).y);
                if (b.TryGetValue(HumanBodyBones.RightFoot, out rf)) footY = Mathf.Min(footY, SrcRest(rf).GetColumn(3).y);
                if (footY == float.MaxValue) return 0f;
                return headY - footY;
            }
            catch (Exception e) { Plugin.Log.LogWarning("Skeleton measure failed: " + e.Message); return 0f; }
        }

        float AvatarBoneHeight()
        {
            Transform head, lf, rf;
            var root = Model.Root.transform;
            if (!Model.Bones.TryGetValue(HumanBodyBones.Head, out head)) return 0f;
            float footY = float.MaxValue;
            if (Model.Bones.TryGetValue(HumanBodyBones.LeftFoot, out lf)) footY = Mathf.Min(footY, root.InverseTransformPoint(lf.position).y);
            if (Model.Bones.TryGetValue(HumanBodyBones.RightFoot, out rf)) footY = Mathf.Min(footY, root.InverseTransformPoint(rf.position).y);
            if (footY == float.MaxValue) return 0f;
            return root.InverseTransformPoint(head.position).y - footY;
        }

        /// <summary>The layer Sisyphus' visible mesh is drawn on (his Animator object can be on a hidden layer).</summary>
        int VisibleLayer()
        {
            int fallback = Source.gameObject.layer;
            SkinnedMeshRenderer best = null;
            foreach (var smr in srcRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (Model.Renderers.Contains(smr) || smr.sharedMesh == null) continue;
                if (best == null || smr.sharedMesh.vertexCount > best.sharedMesh.vertexCount) best = smr;
            }
            int layer = best != null ? best.gameObject.layer : fallback;
            var cam = MainCamera();
            if (cam != null && (cam.cullingMask & (1 << layer)) == 0)
            {
                Plugin.Log.LogWarning("Layer " + LayerMask.LayerToName(layer) + " is not drawn by the main camera; using Default.");
                layer = 0;
            }
            return layer;
        }

        static Camera MainCamera()
        {
            var c = Camera.main;
            if (c != null && c.isActiveAndEnabled) return c;
            Camera best = null;
            foreach (var cam in Camera.allCameras)
                if (cam.targetTexture == null && (best == null || cam.depth > best.depth)) best = cam;
            return best ?? c;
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

        void KeepVisible()
        {
            // Some games switch off every renderer under the player (camera too close, fades...).
            if (!Model.Root.activeSelf) Model.Root.SetActive(true);
            foreach (var r in Model.Renderers)
            {
                if (r == null) continue;
                if (!r.enabled) r.enabled = true;
                if (r.forceRenderingOff) r.forceRenderingOff = false;
                if (!r.gameObject.activeSelf) r.gameObject.SetActive(true);
            }
        }

        /// <summary>Looks for the usual reasons an avatar cannot be seen and fixes them.</summary>
        void SelfCheck()
        {
            try
            {
                LogDiagnostics("self check");

                // 1. retargeting put the body somewhere else
                Transform sh = null, dh;
                SourceBones().TryGetValue(HumanBodyBones.Hips, out sh);
                Model.Bones.TryGetValue(HumanBodyBones.Hips, out dh);
                float worldH = srcWorldHeightLocal * Mathf.Abs(srcRoot.lossyScale.y);
                if (sh != null && dh != null)
                {
                    float dist = Vector3.Distance(sh.position, dh.position);
                    bool bad = float.IsNaN(dh.position.x) || dist > 0.5f * worldH;
                    if (bad && srcHandler != null)
                    {
                        Plugin.Log.LogWarning(string.Format("Avatar hips are {0:0.##} away from Sisyphus' hips (his height {1:0.##}); switching to direct bone copy.", dist, worldH));
                        SetupRetarget(RetargetMode.DirectBones);
                        ApplyPose();
                        springs.Reset();
                    }
                }

                // 2. layer not drawn by the camera
                var cam = MainCamera();
                if (cam != null && Model.Renderers.Count > 0)
                {
                    int layer = Model.Renderers[0].gameObject.layer;
                    if ((cam.cullingMask & (1 << layer)) == 0)
                    {
                        Plugin.Log.LogWarning("Camera '" + cam.name + "' does not draw layer " + layer + "; moving the avatar to Default.");
                        SetLayer(Model.Root, 0);
                    }
                }

                // 3. shaders the game cannot run
                bool badShader = false;
                foreach (var r in Model.Renderers)
                    if (r != null)
                        foreach (var m in r.sharedMaterials)
                            if (m == null || m.shader == null || !m.shader.isSupported || m.shader.name == "Hidden/InternalErrorShader") badShader = true;
                if (badShader && asset.Shading != ShadingMode.CopySisyphusMaterial)
                {
                    Plugin.Log.LogWarning("Some avatar materials use a shader this game cannot draw; switching to Sisyphus' own shader.");
                    ReplaceMaterials(asset.SwitchShading(ShadingMode.CopySisyphusMaterial));
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("Self check failed: " + e); }
        }

        void ReplaceMaterials(Dictionary<Material, Material> map)
        {
            foreach (var r in Model.Renderers)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material n;
                    if (mats[i] != null && map.TryGetValue(mats[i], out n)) mats[i] = n;
                }
                r.sharedMaterials = mats;
            }
        }

        /// <summary>Applies a shading mode chosen with a hotkey.</summary>
        public void UseShading(Dictionary<Material, Material> map) { ReplaceMaterials(map); }

        public void LogDiagnostics(string when)
        {
            var sb = new StringBuilder();
            var root = Model.Root.transform;
            sb.AppendLine("---- VRoid Sisyphus diagnostics (" + when + ") ----");
            sb.AppendLine("Retarget: " + (srcHandler != null ? "humanoid" : "direct (" + pairs.Count + " bones)") + ", scale " + Scale.ToString("0.####") +
                          ", root lossyScale " + root.lossyScale.y.ToString("0.####") + ", shading " + asset.Shading);
            sb.AppendLine("Sisyphus animator '" + Source.name + "' layer " + Source.gameObject.layer + " active " + Source.isActiveAndEnabled +
                          " human " + Source.isHuman + " at " + srcRoot.position + " lossyScale " + srcRoot.lossyScale);
            Transform sh, dh;
            if (SourceBones().TryGetValue(HumanBodyBones.Hips, out sh)) sb.AppendLine("Sisyphus hips " + sh.position);
            if (Model.Bones.TryGetValue(HumanBodyBones.Hips, out dh)) sb.AppendLine("Avatar hips   " + dh.position);
            Transform hh;
            if (Model.Bones.TryGetValue(HumanBodyBones.Head, out hh)) sb.AppendLine("Avatar head   " + hh.position);
            var cam = MainCamera();
            if (cam != null)
                sb.AppendLine("Camera '" + cam.name + "' at " + cam.transform.position + " near " + cam.nearClipPlane + " mask 0x" + cam.cullingMask.ToString("X8") +
                              (dh != null ? " distance to avatar " + Vector3.Distance(cam.transform.position, dh.position).ToString("0.##") : ""));
            else sb.AppendLine("No camera found.");
            foreach (var r in Model.Renderers)
            {
                if (r == null) continue;
                var smr = r as SkinnedMeshRenderer;
                var mesh = smr != null ? smr.sharedMesh : (r.GetComponent<MeshFilter>() != null ? r.GetComponent<MeshFilter>().sharedMesh : null);
                int tris = 0;
                if (mesh != null) for (int i = 0; i < mesh.subMeshCount; i++) tris += (int)mesh.GetIndexCount(i) / 3;
                sb.Append("  " + r.name + ": enabled " + r.enabled + " active " + r.gameObject.activeInHierarchy + " visible " + r.isVisible +
                          " layer " + r.gameObject.layer + " bounds " + r.bounds.center + " size " + r.bounds.size +
                          " verts " + (mesh != null ? mesh.vertexCount : 0) + " tris " + tris + " materials:");
                foreach (var m in r.sharedMaterials)
                    sb.Append(" [" + (m == null ? "null" : m.name + " / " + (m.shader != null ? m.shader.name + (m.shader.isSupported ? "" : " UNSUPPORTED") : "no shader") + " q" + m.renderQueue) + "]");
                sb.AppendLine();
            }
            Plugin.Log.LogInfo(sb.ToString());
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
            KeepVisible();
            ApplyPose();
            lastPoseFrame = Time.frameCount;
            if (!checkedOnce && Time.unscaledTime - attachTime > 1.5f) { checkedOnce = true; SelfCheck(); }
            if (!loggedLate && Time.unscaledTime - attachTime > 6f) { loggedLate = true; LogDiagnostics("6 s after loading"); }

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
            var src = SourceBones();
            var sb = new StringBuilder("Sisyphus bone mapping: ");
            foreach (var kv in src) sb.Append(kv.Key).Append('=').Append(kv.Value.name).Append("; ");
            Plugin.Log.LogInfo(sb.ToString());

            Func<Transform, Matrix4x4> restOf = SrcRest;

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
