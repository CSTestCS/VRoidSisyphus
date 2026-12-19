# VRoid Sisyphus

A mod for **The Game of Sisyphus** (Steam) that swaps Sisyphus for your own VRoid / VRM avatar.

- The avatar plays Sisyphus' animations (walking, pushing, falling, kneeling...).
- It keeps its **own body proportions**. Animation is retargeted, not stretched.
- It is **scaled to Sisyphus' height** automatically. A multiplier is in the config.
- Hair, skirts and accessories move with the model's VRM spring-bone physics.
- VRM 0.x and VRM 1.0 files work, including straight exports from VRoid Studio.

## Download & install

**[release/VRoidSisyphus-v1.0.0.zip](release/VRoidSisyphus-v1.0.0.zip)** is the finished mod. The loader (BepInEx 5) is included.

1. Steam → right-click *The Game of Sisyphus* → **Manage → Browse local files**.
2. Extract **everything** in the zip into that folder, next to `The Game of Sisyphus.exe`.
3. Put your `.vrm` into the new **`VRoidAvatars`** folder.
4. Start the game from Steam.

In game: **F9** switches the avatar on or off, **F8** reloads the `.vrm`, and **F7** moves to the next `.vrm`.
Settings are in `BepInEx\config\vroidsisyphus.avatar.cfg`, which is created on the first start.
See [package/README.txt](package/README.txt) (shipped in the zip) for all details.

## How it works

| Part | File |
|---|---|
| Finds the local Sisyphus (`GameManager.instance.Player → MyPersonController.sisyphusController.anim`) by reflection, with fallbacks | `Plugin.cs` |
| Reads the `.vrm` (glTF 2.0 binary) without UniVRM: meshes, skins, textures, materials, humanoid map | `Glb.cs`, `Json.cs`, `VrmLoader.cs` |
| Recreates materials with the game's own shaders (URP or Built-in Lit/Unlit) because MToon is not in the game | `MaterialFactory.cs` |
| Retargeting: Unity humanoid muscle space (`HumanPoseHandler`) when Sisyphus has a Humanoid rig. Otherwise a direct world-space bone copy with rest-pose alignment and name-based bone matching | `AvatarDriver.cs`, `BoneGuesser.cs` |
| Height matching: bind-pose mesh bounds of Sisyphus vs. rest-pose bounds of the avatar | `AvatarDriver.cs` |
| VRM 0.x / 1.0 spring bones and colliders | `SpringBones.cs` |

The original Sisyphus keeps animating, and his gameplay and collisions are unchanged. His renderers are only hidden (`forceRenderingOff`).

## Building

Requires the .NET SDK (8.0 works). Then run `tools/package.sh`. It builds `VRoidSisyphus.dll` against the Unity 2021.3 reference assemblies and BepInEx 5.4, and puts the zip into `release/`.

`tests/GlbTest` is a small console check for the VRM parser: `dotnet run --project tests/GlbTest -- path/to/model.vrm`.

## Limitations

- Facial expressions and blinking are not animated, because Sisyphus has no face animation.
- Materials are approximations of VRoid's toon shading.
- Only use avatars whose VRM license allows it.
