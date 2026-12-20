VRoid Sisyphus  v1.0.1
======================
Swap Sisyphus for your own VRoid / VRM avatar in "The Game of Sisyphus" (Steam).
The avatar plays Sisyphus' animations, keeps its own body proportions, and is
scaled to Sisyphus' height automatically. Hair and skirts swing with VRM physics.


INSTALL (one time)
------------------
1. In Steam: right-click "The Game of Sisyphus" > Manage > Browse local files.
   A folder opens that contains "The Game of Sisyphus.exe".
2. Copy EVERYTHING from this zip into that folder (say "Yes" if Windows asks to
   replace files). You should now see "winhttp.dll", "BepInEx" and "VRoidAvatars"
   next to the game's .exe.
3. Put your avatar's .vrm file into the "VRoidAvatars" folder.
   (VRoid Studio: Camera/Exporter > Export as VRM. VRM 0.x and VRM 1.0 both work.)
4. Start the game from Steam as usual. When you are in the level, Sisyphus is your avatar.

The first start with BepInEx takes a few seconds longer. That is normal.


KEYS (in game)
--------------
F9  Avatar on/off (compare with the original Sisyphus)
F8  Reload the .vrm (after you replace the file, no restart needed)
F7  Next avatar (if you put several .vrm files into VRoidAvatars)
F6  Next shading mode (Lit / Unlit / Sisyphus shader) + writes a report to BepInEx\LogOutput.log


SETTINGS (optional)
-------------------
After the first start, edit  BepInEx\config\vroidsisyphus.avatar.cfg  with Notepad:
  HeightMultiplier      1.0 = exactly Sisyphus' height. 0.9 = 10% smaller, etc.
  OverrideHeightMeters  Force a height in metres instead of matching Sisyphus.
  Shading               Lit (game lighting), Unlit (flat anime look), CopySisyphusMaterial
  ReplaceOtherPlayers   Online co-op: show the avatar on the other players too (your screen only).
  ShowOriginalSisyphus  true = draw both (for checking poses).
  AvatarFile            Pick a specific file in VRoidAvatars (default: the first one).
Press F8 in game to apply changes.


UNINSTALL
---------
Delete winhttp.dll from the game folder (that alone switches all BepInEx mods off),
or delete BepInEx\plugins\VRoidSisyphus to remove only this mod.
Steam > Properties > Installed Files > "Verify integrity" restores the original game.


TROUBLESHOOTING
---------------
* Nothing changes / no "VRoid Sisyphus" message in the top-left corner:
  check that winhttp.dll is next to "The Game of Sisyphus.exe" and that the
  file BepInEx\LogOutput.log is created after starting the game.
* "no .vrm file": the .vrm must be directly inside the VRoidAvatars folder.
* Some parts look see-through or have hard edges: VRoid's own MToon toon shader is not in the
  game, so the mod rebuilds the materials with the game's shaders. Try Shading = Unlit.
* Facial expressions and blinking are not animated (Sisyphus has no face animations).
* Anything else: send BepInEx\LogOutput.log. Every step of the mod is written there.

Only use avatars you have the rights to use (check the VRM license of downloaded models).
This mod includes BepInEx 5 (LGPL-2.1, https://github.com/BepInEx/BepInEx), see licenses folder.
