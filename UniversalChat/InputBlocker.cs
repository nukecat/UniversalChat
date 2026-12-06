using System;
using System.Collections.Generic;
using System.Reflection;
using MelonLoader;
using UnityEngine;

namespace UniversalChat
{
    /// <summary>
    /// Hides input from the game while the chat is open, the way a focused InputField would if Unity let it:
    /// every legacy <c>UnityEngine.Input</c> query reports "nothing" while <see cref="ChatAPI.InputBlocked"/> is true.
    ///
    /// The chat itself never reads <c>Input</c>: it types from IMGUI key events, so blocking is invisible to it.
    /// Overloads are found by reflection, so this works with whatever Unity version the game ships.
    /// Every patch is optional: one that fails is logged and skipped, the chat keeps working.
    ///
    /// Not covered: the new Input System, Rewired and friends (use <see cref="ChatAPI.InputBlocked"/> in a patch).
    /// On IL2CPP the patch is a detour of the native method, which games may have inlined at some call sites.
    /// </summary>
    internal static class InputBlocker
    {
        // ---- prefixes: one per return type; "return false" skips the real method and uses __result ----

        static bool FalseBool(ref bool __result)       { if (!ChatAPI.InputBlocked) return true; __result = false; return false; }
        static bool ZeroFloat(ref float __result)      { if (!ChatAPI.InputBlocked) return true; __result = 0f; return false; }
        static bool ZeroInt(ref int __result)          { if (!ChatAPI.InputBlocked) return true; __result = 0; return false; }
        static bool EmptyString(ref string __result)   { if (!ChatAPI.InputBlocked) return true; __result = ""; return false; }
        static bool ZeroVector2(ref Vector2 __result)  { if (!ChatAPI.InputBlocked) return true; __result = Vector2.zero; return false; }

        // mousePosition is left alone on purpose: the cursor is still visible, the game's UI can still hover.
        // Clicks are blocked (GetMouseButton*), so nothing gets pressed.
        static readonly HashSet<string> BoolMethods = new HashSet<string>
        {
            "GetKey", "GetKeyDown", "GetKeyUp",
            "GetButton", "GetButtonDown", "GetButtonUp",
            "GetMouseButton", "GetMouseButtonDown", "GetMouseButtonUp",
            "get_anyKey", "get_anyKeyDown"
        };

        static readonly HashSet<string> FloatMethods = new HashSet<string> { "GetAxis", "GetAxisRaw" };

        static MethodInfo PrefixMethod(string name)
        {
            return typeof(InputBlocker).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
        }

        /// <summary>Harmony is used through reflection on purpose: MelonLoader.dll only forwards the HarmonyLib types to
        /// 0Harmony.dll, which the NuGet package does not hand to the compiler on every target (net6.0 fails with CS1069).
        /// MelonLoader has 0Harmony loaded at runtime anyway.</summary>
        sealed class HarmonyApi
        {
            readonly object harmony;
            readonly MethodInfo patch;
            readonly ConstructorInfo harmonyMethodCtor;
            readonly int paramCount;

            public HarmonyApi(string id)
            {
                Assembly asm = null;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name == "0Harmony") { asm = a; break; }
                if (asm == null) throw new InvalidOperationException("0Harmony is not loaded");

                Type harmonyType = asm.GetType("HarmonyLib.Harmony", true);
                Type methodType = asm.GetType("HarmonyLib.HarmonyMethod", true);

                harmony = Activator.CreateInstance(harmonyType, new object[] { id });
                harmonyMethodCtor = methodType.GetConstructor(new[] { typeof(MethodInfo) });
                if (harmonyMethodCtor == null) throw new MissingMethodException("HarmonyMethod(MethodInfo)");

                foreach (MethodInfo m in harmonyType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    ParameterInfo[] ps = m.GetParameters();
                    // Patch(MethodBase original, HarmonyMethod prefix = null, postfix, transpiler, finalizer, ...)
                    if (m.Name == "Patch" && ps.Length >= 2 && ps[0].ParameterType == typeof(MethodBase) && ps[1].ParameterType == methodType)
                    {
                        patch = m;
                        paramCount = ps.Length;
                        break;
                    }
                }
                if (patch == null) throw new MissingMethodException("Harmony.Patch(MethodBase, HarmonyMethod, ...)");
            }

            public void PatchPrefix(MethodBase original, MethodInfo prefix)
            {
                var args = new object[paramCount];   // every optional parameter stays null
                args[0] = original;
                args[1] = harmonyMethodCtor.Invoke(new object[] { prefix });
                patch.Invoke(harmony, args);
            }
        }

        public static void Install()
        {
            int patched = 0, failed = 0;
            try
            {
                var harmony = new HarmonyApi("UniversalChat.InputBlocker");

                foreach (MethodInfo m in typeof(Input).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    string prefix = null;
                    if (m.ReturnType == typeof(bool) && BoolMethods.Contains(m.Name)) prefix = "FalseBool";
                    else if (m.ReturnType == typeof(float) && FloatMethods.Contains(m.Name)) prefix = "ZeroFloat";
                    else if (m.ReturnType == typeof(int) && m.Name == "get_touchCount") prefix = "ZeroInt";
                    else if (m.ReturnType == typeof(string) && m.Name == "get_inputString") prefix = "EmptyString";
                    else if (m.ReturnType == typeof(Vector2) && m.Name == "get_mouseScrollDelta") prefix = "ZeroVector2";
                    if (prefix == null) continue;

                    try { harmony.PatchPrefix(m, PrefixMethod(prefix)); patched++; }
                    catch (Exception ex)
                    {
                        failed++;
                        Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                        MelonLogger.Warning("Input blocking: could not patch Input." + m.Name + " (" + inner.GetType().Name + ")");
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning("Input blocking is unavailable: " + ex.Message);
                return;
            }

            MelonLogger.Msg("Input blocking: patched " + patched + " UnityEngine.Input methods" + (failed > 0 ? ", " + failed + " failed." : "."));
        }
    }
}
