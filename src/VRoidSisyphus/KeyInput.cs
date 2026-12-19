using System;
using System.Reflection;
using UnityEngine;

namespace VRoidSisyphus
{
    /// <summary>
    /// Key presses that work whether the game uses the old Input Manager or the new
    /// Input System package (the old API throws when only the new one is enabled).
    /// </summary>
    internal static class KeyInput
    {
        static bool legacyBroken;
        static bool newSearched;
        static PropertyInfo keyboardCurrent;
        static PropertyInfo keyboardIndexer;
        static PropertyInfo wasPressed;
        static Type keyEnum;

        public static bool Pressed(KeyCode key)
        {
            if (key == KeyCode.None) return false;
            if (!legacyBroken)
            {
                try { return Input.GetKeyDown(key); }
                catch (InvalidOperationException) { legacyBroken = true; }
                catch (Exception) { legacyBroken = true; }
            }
            return PressedNew(key);
        }

        static bool PressedNew(KeyCode key)
        {
            if (!newSearched)
            {
                newSearched = true;
                try
                {
                    Type kb = null;
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (asm.GetName().Name != "Unity.InputSystem") continue;
                        kb = asm.GetType("UnityEngine.InputSystem.Keyboard");
                        keyEnum = asm.GetType("UnityEngine.InputSystem.Key");
                        var keyControl = asm.GetType("UnityEngine.InputSystem.Controls.ButtonControl");
                        if (keyControl != null) wasPressed = keyControl.GetProperty("wasPressedThisFrame");
                        break;
                    }
                    if (kb != null && keyEnum != null)
                    {
                        keyboardCurrent = kb.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
                        keyboardIndexer = kb.GetProperty("Item", new[] { keyEnum });
                    }
                }
                catch (Exception e) { Plugin.Log.LogWarning("Input System lookup failed: " + e.Message); }
            }
            if (keyboardCurrent == null || keyboardIndexer == null || wasPressed == null) return false;
            try
            {
                var kbd = keyboardCurrent.GetValue(null, null);
                if (kbd == null) return false;
                string name = key.ToString();
                if (name.StartsWith("Alpha")) name = "Digit" + name.Substring(5);
                else if (name.StartsWith("Keypad") && name.Length == 7 && char.IsDigit(name[6])) name = "Numpad" + name.Substring(6);
                object k;
                try { k = Enum.Parse(keyEnum, name, true); } catch { return false; }
                var control = keyboardIndexer.GetValue(kbd, new[] { k });
                return control != null && (bool)wasPressed.GetValue(control, null);
            }
            catch { return false; }
        }
    }
}
