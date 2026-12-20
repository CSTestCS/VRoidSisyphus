using BepInEx.Configuration;
using UnityEngine;

namespace VRoidSisyphus
{
    public sealed class Config
    {
        readonly ConfigEntry<bool> enabled;
        readonly ConfigEntry<string> avatarFile;
        readonly ConfigEntry<float> heightMultiplier;
        readonly ConfigEntry<float> targetHeight;
        readonly ConfigEntry<ShadingMode> shading;
        readonly ConfigEntry<float> smoothness;
        readonly ConfigEntry<RetargetMode> retarget;
        readonly ConfigEntry<bool> allPlayers;
        readonly ConfigEntry<bool> showOriginal;
        readonly ConfigEntry<string> boneOverrides;
        readonly ConfigEntry<KeyCode> toggleKey;
        readonly ConfigEntry<KeyCode> reloadKey;
        readonly ConfigEntry<KeyCode> nextAvatarKey;
        readonly ConfigEntry<KeyCode> shadingKey;
        readonly ConfigEntry<bool> showMessages;

        public Config(ConfigFile f)
        {
            enabled = f.Bind("General", "Enabled", true, "Turn the avatar replacement on or off.");
            avatarFile = f.Bind("General", "AvatarFile", "",
                "File name of the .vrm to use, inside the 'VRoidAvatars' folder next to the game's .exe. Leave empty to use the first .vrm found there.");
            allPlayers = f.Bind("General", "ReplaceOtherPlayers", false,
                "Online co-op: also show the avatar on the other players' Sisyphus (only on your screen).");
            showMessages = f.Bind("General", "ShowOnScreenMessages", true, "Show short status messages in the top-left corner.");

            heightMultiplier = f.Bind("Size", "HeightMultiplier", 1.0f,
                "The avatar is scaled so its height matches Sisyphus. Multiply that by this value (e.g. 0.9 = 10% smaller).");
            targetHeight = f.Bind("Size", "OverrideHeightMeters", 0f,
                "Set above 0 to use this exact height (in metres) instead of Sisyphus' measured height.");

            shading = f.Bind("Look", "Shading", ShadingMode.Lit,
                "Lit = uses the game's lighting. Unlit = flat anime look like VRoid Studio. CopySisyphusMaterial = uses Sisyphus' own shader.");
            smoothness = f.Bind("Look", "Smoothness", 0.1f, new ConfigDescription("Shininess of the avatar in Lit mode.", new AcceptableValueRange<float>(0f, 1f)));
            showOriginal = f.Bind("Look", "ShowOriginalSisyphus", false, "Keep the original Sisyphus visible too (useful to compare poses).");

            retarget = f.Bind("Advanced", "RetargetMode", RetargetMode.Auto,
                "Auto/Humanoid = use Unity's humanoid retargeting when possible. DirectBones = copy bone rotations directly.");
            boneOverrides = f.Bind("Advanced", "BoneOverrides", "",
                "Only for DirectBones mode when a bone is matched wrongly: 'LeftUpperArm=BoneName; Hips=OtherBone'. Bone names are written to BepInEx/LogOutput.log.");

            toggleKey = f.Bind("Keys", "ToggleAvatar", KeyCode.F9, "Switch between the avatar and the original Sisyphus.");
            reloadKey = f.Bind("Keys", "ReloadAvatar", KeyCode.F8, "Reload the .vrm file (and this config) without restarting the game.");
            shadingKey = f.Bind("Keys", "CycleShading", KeyCode.F6, "Try the next shading mode (Lit, Unlit, CopySisyphusMaterial) and write a diagnostics report to BepInEx/LogOutput.log.");
            nextAvatarKey = f.Bind("Keys", "NextAvatar", KeyCode.F7, "Cycle through the .vrm files in the VRoidAvatars folder.");
        }

        public bool Enabled { get { return enabled.Value; } }
        public string AvatarFile { get { return avatarFile.Value; } set { avatarFile.Value = value; } }
        public float HeightMultiplier { get { return heightMultiplier.Value > 0.01f ? heightMultiplier.Value : 1f; } }
        public float TargetHeight { get { return targetHeight.Value; } }
        public ShadingMode Shading { get { return shading.Value; } }
        public float Smoothness { get { return smoothness.Value; } }
        public RetargetMode Retarget { get { return retarget.Value; } }
        public bool AllPlayers { get { return allPlayers.Value; } }
        public bool ShowOriginal { get { return showOriginal.Value; } }
        public string BoneOverrides { get { return boneOverrides.Value; } }
        public KeyCode ToggleKey { get { return toggleKey.Value; } }
        public KeyCode ReloadKey { get { return reloadKey.Value; } }
        public KeyCode ShadingKey { get { return shadingKey.Value; } }
        public KeyCode NextAvatarKey { get { return nextAvatarKey.Value; } }
        public bool ShowMessages { get { return showMessages.Value; } }
    }
}
