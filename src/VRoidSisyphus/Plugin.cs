using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;

namespace VRoidSisyphus
{
    [BepInPlugin(Guid, Name, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "vroidsisyphus.avatar";
        public const string Name = "VRoid Sisyphus";
        public const string Version = "1.0.1";

        internal static ManualLogSource Log;
        internal static Config Cfg;
        internal static ConfigFileRef CfgFile;
        internal static string PluginDir;

        void Awake()
        {
            Log = Logger;
            Cfg = new Config(Config);
            CfgFile = new ConfigFileRef(Config);
            PluginDir = Path.GetDirectoryName(Info.Location);

            // Run from our own hidden object: some games destroy BepInEx's manager object.
            var go = new GameObject("VRoidSisyphus_Runner");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            go.AddComponent<Runner>();
            Log.LogInfo(Name + " " + Version + " loaded. Avatars folder: " + Runner.AvatarsDir);
        }
    }

    internal sealed class ConfigFileRef
    {
        readonly BepInEx.Configuration.ConfigFile file;
        public ConfigFileRef(BepInEx.Configuration.ConfigFile f) { file = f; }
        public void Reload() { try { file.Reload(); } catch (Exception e) { Plugin.Log.LogWarning("Config reload failed: " + e.Message); } }
    }

    internal sealed class Runner : MonoBehaviour
    {
        /// <summary>"VRoidAvatars" folder next to the game's .exe (easy to find).</summary>
        public static string AvatarsDir { get { return Path.Combine(Paths.GameRootPath ?? ".", "VRoidAvatars"); } }
        /// <summary>Also accepted: an "Avatars" folder next to the mod's .dll.</summary>
        static string PluginAvatarsDir { get { return Path.Combine(Plugin.PluginDir ?? ".", "Avatars"); } }

        readonly Dictionary<Animator, AvatarDriver> drivers = new Dictionary<Animator, AvatarDriver>();
        readonly HashSet<Animator> failed = new HashSet<Animator>();
        VrmAsset asset;
        string assetError;
        bool assetTried;
        bool avatarOn = true;
        float nextScan;
        string message;
        float messageUntil;
        GameHooks hooks;

        void Start()
        {
            try { Directory.CreateDirectory(AvatarsDir); } catch { }
            hooks = new GameHooks();
            Application.onBeforeRender += OnBeforeRender;
            var files = AvatarFiles();
            if (files.Length == 0)
                Notify("VRoid Sisyphus: put a .vrm file in " + AvatarsDir, 15f);
        }

        void OnDestroy()
        {
            Application.onBeforeRender -= OnBeforeRender;
            ClearDrivers();
            if (asset != null) asset.Dispose();
        }

        static string[] AvatarFiles()
        {
            var list = new List<string>();
            foreach (var dir in new[] { AvatarsDir, PluginAvatarsDir })
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    list.AddRange(Directory.GetFiles(dir)
                        .Where(f => f.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase));
                }
                catch { }
            }
            return list.ToArray();
        }

        string PickFile()
        {
            var files = AvatarFiles();
            if (files.Length == 0) return null;
            string wanted = Plugin.Cfg.AvatarFile;
            if (!string.IsNullOrEmpty(wanted))
            {
                foreach (var f in files)
                    if (string.Equals(Path.GetFileName(f), wanted, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Path.GetFileNameWithoutExtension(f), wanted, StringComparison.OrdinalIgnoreCase))
                        return f;
                Plugin.Log.LogWarning("AvatarFile '" + wanted + "' not found in " + AvatarsDir + "; using " + Path.GetFileName(files[0]));
            }
            return files[0];
        }

        void Update()
        {
            HandleKeys();

            if (!Plugin.Cfg.Enabled || !avatarOn)
            {
                if (drivers.Count > 0) ClearDrivers();
                return;
            }
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 0.5f;
                try { Scan(); }
                catch (Exception e) { Plugin.Log.LogError("Scan failed: " + e); nextScan = Time.unscaledTime + 5f; }
            }
        }

        void LateUpdate() { Tick(false); }
        void OnBeforeRender() { Tick(true); }

        void Tick(bool beforeRender)
        {
            if (drivers.Count == 0) return;
            List<Animator> dead = null;
            foreach (var kv in drivers)
            {
                if (!kv.Value.Alive) { (dead ?? (dead = new List<Animator>())).Add(kv.Key); continue; }
                try { kv.Value.Tick(beforeRender); }
                catch (Exception e)
                {
                    Plugin.Log.LogError("Avatar update failed, removing avatar: " + e);
                    (dead ?? (dead = new List<Animator>())).Add(kv.Key);
                }
            }
            if (dead != null)
                foreach (var a in dead) { drivers[a].Destroy(); drivers.Remove(a); }
        }

        void Scan()
        {
            var targets = hooks.FindSisyphus(Plugin.Cfg.AllPlayers);

            // remove drivers whose Sisyphus is gone or no longer wanted
            var gone = drivers.Keys.Where(a => a == null || !targets.Contains(a) || !drivers[a].Alive).ToList();
            foreach (var a in gone) { drivers[a].Destroy(); drivers.Remove(a); }

            foreach (var anim in targets)
            {
                if (anim == null || drivers.ContainsKey(anim) || failed.Contains(anim)) continue;
                if (!anim.gameObject.activeInHierarchy) continue;
                if (!EnsureAsset(anim)) return;
                try
                {
                    var model = VrmBuilder.Build(asset);
                    drivers[anim] = new AvatarDriver(anim, model, asset, Plugin.Cfg);
                    Notify("VRoid Sisyphus: " + (asset.Title ?? Path.GetFileNameWithoutExtension(asset.Path)) + " loaded", 4f);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("Could not put the avatar on " + anim.name + ": " + e);
                    Notify("VRoid Sisyphus: error, see BepInEx/LogOutput.log", 10f);
                    assetError = e.Message;
                    failed.Add(anim);
                    return;
                }
            }
        }

        bool EnsureAsset(Animator forTemplate)
        {
            if (asset != null) return true;
            if (assetTried) return false;
            assetTried = true;
            string file = PickFile();
            if (file == null)
            {
                Notify("VRoid Sisyphus: no .vrm file in " + AvatarsDir, 15f);
                return false;
            }
            try
            {
                Material template = null;
                foreach (var r in forTemplate.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (r.sharedMaterial != null) { template = r.sharedMaterial; break; }
                var factory = new MaterialFactory(Plugin.Cfg.Shading, template, Plugin.Cfg.Smoothness);
                var t0 = Time.realtimeSinceStartup;
                asset = new VrmAsset(file, factory);
                Plugin.Log.LogInfo("Loaded " + Path.GetFileName(file) + " (" + (asset.Vrm0 ? "VRM 0.x" : "VRM 1.0") + ", " +
                                   asset.HumanBones.Count + " humanoid bones) in " + (Time.realtimeSinceStartup - t0).ToString("0.00") + "s");
                if (asset.HumanBones.Count == 0)
                    Plugin.Log.LogWarning("This file has no VRM humanoid data. Export it from VRoid Studio as .vrm.");
                assetError = null;
                return true;
            }
            catch (Exception e)
            {
                assetError = e.Message;
                Plugin.Log.LogError("Failed to read " + file + ": " + e);
                Notify("VRoid Sisyphus: could not read " + Path.GetFileName(file) + " (" + e.Message + ")", 15f);
                asset = null;
                return false;
            }
        }

        void ClearDrivers()
        {
            foreach (var d in drivers.Values) d.Destroy();
            drivers.Clear();
        }

        void ReloadAll()
        {
            Plugin.CfgFile.Reload();
            ClearDrivers();
            failed.Clear();
            if (asset != null) asset.Dispose();
            asset = null;
            assetTried = false;
            assetError = null;
            nextScan = 0f;
        }

        void HandleKeys()
        {
            if (KeyInput.Pressed(Plugin.Cfg.ToggleKey))
            {
                avatarOn = !avatarOn;
                Notify(avatarOn ? "VRoid Sisyphus: avatar ON" : "VRoid Sisyphus: avatar OFF", 2f);
                nextScan = 0f;
            }
            if (KeyInput.Pressed(Plugin.Cfg.ReloadKey))
            {
                ReloadAll();
                Notify("VRoid Sisyphus: reloading avatar...", 2f);
            }
            if (KeyInput.Pressed(Plugin.Cfg.ShadingKey) && asset != null)
            {
                var next = (ShadingMode)(((int)asset.Shading + 1) % 3);
                var map = asset.SwitchShading(next);
                foreach (var d in drivers.Values) { d.UseShading(map); d.LogDiagnostics("F6, shading " + next); }
                Notify("VRoid Sisyphus: shading " + next + " (report written to BepInEx/LogOutput.log)", 4f);
            }
            if (KeyInput.Pressed(Plugin.Cfg.NextAvatarKey))
            {
                var files = AvatarFiles();
                if (files.Length > 0)
                {
                    string cur = asset != null ? asset.Path : PickFile();
                    int i = Array.FindIndex(files, f => string.Equals(f, cur, StringComparison.OrdinalIgnoreCase));
                    string next = files[(i + 1) % files.Length];
                    Plugin.Cfg.AvatarFile = Path.GetFileName(next);
                    ReloadAll();
                }
            }
        }

        void Notify(string text, float seconds)
        {
            message = text;
            messageUntil = Time.unscaledTime + seconds;
            Plugin.Log.LogInfo(text);
        }

        GUIStyle style;

        void OnGUI()
        {
            if (message == null || Time.unscaledTime > messageUntil || !Plugin.Cfg.ShowMessages) return;
            if (style == null)
            {
                style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(14, Screen.height / 50), wordWrap = true };
            }
            var rect = new Rect(12, 12, Screen.width * 0.6f, Screen.height * 0.2f);
            var shadow = new Rect(rect.x + 1, rect.y + 1, rect.width, rect.height);
            var old = GUI.color;
            GUI.color = Color.black;
            GUI.Label(shadow, message, style);
            GUI.color = Color.white;
            GUI.Label(rect, message, style);
            GUI.color = old;
        }
    }

    /// <summary>
    /// Finds Sisyphus without a compile-time dependency on the game's code, so a game update
    /// that renames something only disables the mod instead of crashing it.
    /// </summary>
    internal sealed class GameHooks
    {
        Type gameManager, personController, sisyphusController;
        bool typesSearched;
        bool warnedFallback;

        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        void FindTypes()
        {
            if (typesSearched) return;
            typesSearched = true;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = asm.GetName().Name;
                if (n != "Assembly-CSharp" && n != "Assembly-CSharp-firstpass") continue;
                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                foreach (var t in types)
                {
                    if (t.Name == "GameManager" && gameManager == null) gameManager = t;
                    else if (t.Name == "MyPersonController" && personController == null) personController = t;
                    else if (t.Name == "SisyphusController" && sisyphusController == null) sisyphusController = t;
                }
            }
            Plugin.Log.LogInfo("Game types: GameManager=" + (gameManager != null) + " MyPersonController=" + (personController != null) +
                               " SisyphusController=" + (sisyphusController != null));
        }

        static object Member(object obj, Type type, string name)
        {
            if (type == null) return null;
            for (var t = type; t != null; t = t.BaseType)
            {
                var f = t.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null) return f.GetValue(f.IsStatic ? null : obj);
                var p = t.GetProperty(name, All | BindingFlags.DeclaredOnly);
                if (p != null && p.GetIndexParameters().Length == 0)
                {
                    try { return p.GetValue(p.GetGetMethod(true).IsStatic ? null : obj, null); } catch { return null; }
                }
            }
            return null;
        }

        static Animator AnimatorOf(Component sisyphusController)
        {
            if (sisyphusController == null) return null;
            var a = Member(sisyphusController, sisyphusController.GetType(), "anim") as Animator;
            if (a == null) a = sisyphusController.GetComponentInChildren<Animator>(true);
            if (a == null) a = sisyphusController.GetComponentInParent<Animator>();
            return a;
        }

        GameObject LocalPlayer()
        {
            if (gameManager == null) return null;
            var gm = Member(null, gameManager, "instance") ?? Member(null, gameManager, "Instance");
            if (gm == null)
            {
                var found = UnityEngine.Object.FindObjectOfType(gameManager);
                gm = found;
            }
            if (gm == null) return null;
            var player = Member(gm, gameManager, "Player") ?? Member(gm, gameManager, "player");
            if (player is GameObject) return (GameObject)player;
            if (player is Component) return ((Component)player).gameObject;
            return null;
        }

        public HashSet<Animator> FindSisyphus(bool allPlayers)
        {
            FindTypes();
            var result = new HashSet<Animator>();

            var player = LocalPlayer();
            if (player != null)
            {
                Component sc = null;
                if (personController != null)
                {
                    var mpc = player.GetComponent(personController);
                    if (mpc != null) sc = Member(mpc, personController, "sisyphusController") as Component;
                }
                if (sc == null && sisyphusController != null)
                    sc = player.GetComponentInChildren(sisyphusController, true);
                var a = AnimatorOf(sc);
                if (a == null) a = player.GetComponentInChildren<Animator>(true);
                if (a != null) result.Add(a);
            }

            if (allPlayers && sisyphusController != null)
            {
                foreach (var o in UnityEngine.Object.FindObjectsOfType(sisyphusController))
                {
                    var a = AnimatorOf(o as Component);
                    if (a != null) result.Add(a);
                }
            }

            if (result.Count == 0 && gameManager == null && sisyphusController == null)
            {
                // The game changed so much that its classes are gone: look for a "Sisyphus" object.
                if (!warnedFallback)
                {
                    warnedFallback = true;
                    Plugin.Log.LogWarning("Game classes not found, searching for an animated object named 'Sisyphus' instead.");
                }
                foreach (var a in UnityEngine.Object.FindObjectsOfType<Animator>())
                {
                    if (a.name.StartsWith("VRoidSisyphus")) continue;
                    for (var t = a.transform; t != null; t = t.parent)
                    {
                        if (t.name.IndexOf("sisyphus", StringComparison.OrdinalIgnoreCase) >= 0) { result.Add(a); break; }
                    }
                }
            }
            return result;
        }
    }
}
