using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace VRoidSisyphus
{
    /// <summary>
    /// Finds humanoid bones on a rig that is not set up as a Unity "Humanoid" by looking
    /// at bone names (Mixamo, Blender/Rigify, 3ds Max Biped, Unreal, VRoid, ...).
    /// </summary>
    public static class BoneGuesser
    {
        enum Side { None, Left, Right }

        static readonly Regex LeftRx = new Regex(@"(^|[^a-z])(l|left|lft)([^a-z]|$)|left|^l(?=[A-Z])|(?<=[a-z])L$", RegexOptions.Compiled);
        static readonly Regex RightRx = new Regex(@"(^|[^a-z])(r|right|rgt)([^a-z]|$)|right|^r(?=[A-Z])|(?<=[a-z])R$", RegexOptions.Compiled);

        static Side SideOf(string raw)
        {
            // test on the raw name for "L"/"R" suffixes, then on lower case for words
            string lower = raw.ToLowerInvariant();
            bool l = LeftRx.IsMatch(lower) || Regex.IsMatch(raw, @"(^|[^A-Za-z])L([^A-Za-z]|$)|Left|(?<=[a-z])L(?=[A-Z_.\d]|$)");
            bool r = RightRx.IsMatch(lower) || Regex.IsMatch(raw, @"(^|[^A-Za-z])R([^A-Za-z]|$)|Right|(?<=[a-z])R(?=[A-Z_.\d]|$)");
            if (l && !r) return Side.Left;
            if (r && !l) return Side.Right;
            return Side.None;
        }

        static string Clean(string raw)
        {
            string s = raw.ToLowerInvariant();
            int colon = s.LastIndexOf(':');
            if (colon >= 0) s = s.Substring(colon + 1);
            var sb = new StringBuilder();
            foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(c);
            s = sb.ToString();
            foreach (var p in new[] { "mixamorig", "bip001", "bip01", "valvebiped", "bip", "def", "org", "jbipc", "jbipl", "jbipr", "jbip", "ccbase", "armature" })
                if (s.StartsWith(p)) { s = s.Substring(p.Length); break; }
            return s;
        }

        static bool Has(string s, params string[] keys)
        {
            foreach (var k in keys) if (s.Contains(k)) return true;
            return false;
        }

        public static Dictionary<HumanBodyBones, Transform> Guess(Transform root, string overrides)
        {
            var result = new Dictionary<HumanBodyBones, Transform>();
            var all = root.GetComponentsInChildren<Transform>(true);

            // depth for "pick the highest in the hierarchy" decisions
            Func<Transform, int> depth = t => { int d = 0; while (t != null && t != root) { d++; t = t.parent; } return d; };

            var candidates = new Dictionary<HumanBodyBones, List<Transform>>();
            Action<HumanBodyBones, Transform> add = (b, t) =>
            {
                List<Transform> l;
                if (!candidates.TryGetValue(b, out l)) candidates[b] = l = new List<Transform>();
                l.Add(t);
            };

            var spines = new List<Transform>();
            var fingers = new Dictionary<string, List<Transform>>();

            foreach (var t in all)
            {
                if (t == root) continue;
                string raw = t.name;
                string s = Clean(raw);
                if (s.Length == 0 || Has(s, "end", "nub", "tip", "twist", "roll", "ik", "pole", "target", "helper", "socket", "weapon", "prop", "collider")) continue;
                if (t.GetComponent<Renderer>() != null && t.childCount == 0) continue;
                var side = SideOf(raw);
                // remove side words so they do not pollute matching
                string n = Regex.Replace(s, "left|right", "");

                bool L = side == Side.Left, R = side == Side.Right;

                string finger = null;
                if (Has(n, "thumb")) finger = "Thumb";
                else if (Has(n, "index", "pointer")) finger = "Index";
                else if (Has(n, "middle")) finger = "Middle";
                else if (Has(n, "ring")) finger = "Ring";
                else if (Has(n, "pinky", "little", "small")) finger = "Little";
                if (finger != null && side != Side.None)
                {
                    string key = (L ? "Left" : "Right") + finger;
                    List<Transform> l;
                    if (!fingers.TryGetValue(key, out l)) fingers[key] = l = new List<Transform>();
                    l.Add(t);
                    continue;
                }
                if (finger != null) continue;

                if (side == Side.None)
                {
                    if (Has(n, "hips", "pelvis") || n == "hip" || n == "root1") add(HumanBodyBones.Hips, t);
                    else if (Has(n, "upperchest")) add(HumanBodyBones.UpperChest, t);
                    else if (Has(n, "chest", "thorax", "ribcage")) add(HumanBodyBones.Chest, t);
                    else if (Has(n, "spine", "torso", "abdomen")) spines.Add(t);
                    else if (Has(n, "neck")) add(HumanBodyBones.Neck, t);
                    else if (Has(n, "head") && !Has(n, "headtop", "forehead")) add(HumanBodyBones.Head, t);
                    else if (Has(n, "jaw")) add(HumanBodyBones.Jaw, t);
                    continue;
                }

                if (Has(n, "shoulder", "clavicle", "collar")) add(L ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder, t);
                else if (Has(n, "forearm", "lowerarm", "loarm", "elbow")) add(L ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm, t);
                else if (Has(n, "upperarm", "uparm") || (Has(n, "arm") && !Has(n, "fore", "lower"))) add(L ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm, t);
                else if (Has(n, "hand", "wrist", "palm")) add(L ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand, t);
                else if (Has(n, "upleg", "thigh", "upperleg", "femur")) add(L ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg, t);
                else if (Has(n, "calf", "shin", "knee", "lowerleg", "loleg", "crus") || (Has(n, "leg") && !Has(n, "up"))) add(L ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg, t);
                else if (Has(n, "toe", "ball")) add(L ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes, t);
                else if (Has(n, "foot", "ankle")) add(L ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot, t);
                else if (Has(n, "eye") && !Has(n, "brow", "lid", "lash")) add(L ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye, t);
            }

            foreach (var kv in candidates)
            {
                Transform best = null;
                int bestDepth = int.MaxValue;
                foreach (var t in kv.Value)
                {
                    int d = depth(t);
                    if (d < bestDepth) { bestDepth = d; best = t; }
                }
                if (best != null) result[kv.Key] = best;
            }

            // spine chain: ordered by depth; Spine, Chest, UpperChest
            spines.Sort((a, b) => depth(a).CompareTo(depth(b)));
            var spineSlots = new List<HumanBodyBones> { HumanBodyBones.Spine };
            if (!result.ContainsKey(HumanBodyBones.Chest)) spineSlots.Add(HumanBodyBones.Chest);
            if (!result.ContainsKey(HumanBodyBones.UpperChest)) spineSlots.Add(HumanBodyBones.UpperChest);
            for (int i = 0; i < spines.Count && i < spineSlots.Count; i++) result[spineSlots[i]] = spines[i];
            if (!result.ContainsKey(HumanBodyBones.Hips) && spines.Count > 0 && spines[0].parent != null && spines[0].parent != root)
                result[HumanBodyBones.Hips] = spines[0].parent;

            // finger chains: 3 deepest-ordered joints each
            foreach (var kv in fingers)
            {
                var l = kv.Value;
                l.Sort((a, b) => depth(a).CompareTo(depth(b)));
                string[] seg = { "Proximal", "Intermediate", "Distal" };
                // Mixamo / many rigs have a metacarpal "0" joint for non-thumb fingers; skip extra leading joints
                int skip = Math.Max(0, l.Count - 3);
                if (kv.Key.EndsWith("Thumb")) skip = Math.Max(0, l.Count - 3);
                for (int i = 0; i < 3 && skip + i < l.Count; i++)
                {
                    HumanBodyBones hb;
                    if (VrmBuilder.TryParseBone(kv.Key + seg[i], out hb)) result[hb] = l[skip + i];
                }
            }

            ApplyOverrides(root, all, result, overrides);
            return result;
        }

        /// <summary>"LeftUpperArm=Bone.012; Hips=pelvis" style overrides from the config file.</summary>
        public static void ApplyOverrides(Transform root, Transform[] all, Dictionary<HumanBodyBones, Transform> map, string overrides)
        {
            if (string.IsNullOrEmpty(overrides)) return;
            foreach (var part in overrides.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                if (kv.Length != 2) continue;
                HumanBodyBones hb;
                if (!VrmBuilder.TryParseBone(kv[0].Trim(), out hb)) continue;
                string name = kv[1].Trim();
                if (name.Length == 0 || name == "-") { map.Remove(hb); continue; }
                foreach (var t in all)
                    if (t.name == name) { map[hb] = t; break; }
            }
        }
    }
}
