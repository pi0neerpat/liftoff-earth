using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Liftoff's input layer returns 0 for every stick axis while <c>Application.isFocused</c> is false, so with the viewer
    /// in front the drone would drop out of the sky. Its classes are obfuscated, so every method in Assembly-CSharp that
    /// calls the isFocused getter is found by scanning IL, and the call is redirected to <see cref="IsFocused"/>, which
    /// reads true while the viewer's goggles heartbeat is fresh.
    /// </summary>
    internal static class FocusPatch
    {
        internal const float GogglesTimeoutSeconds = 2.0f;
        internal static bool Force;
        internal static int Patched;

        private static readonly MethodInfo Getter = AccessTools.PropertyGetter(typeof(Application), nameof(Application.isFocused));
        private static readonly MethodInfo Shim = AccessTools.Method(typeof(FocusPatch), nameof(IsFocused));

        public static bool IsFocused() => Force || Application.isFocused;

        public static void Install(Harmony harmony)
        {
            var sw = Stopwatch.StartNew();
            var asm = typeof(DroneSpawnPoint).Assembly;
            var module = asm.ManifestModule;
            var verdicts = new Dictionary<int, bool>();
            var found = new List<MethodBase>();
            int scanned = 0;
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, t => t != null); }

            foreach (var t in types)
            {
                if (t.ContainsGenericParameters) continue;   // Harmony can't patch open generics
                var methods = new List<MethodBase>();
                try { methods.AddRange(t.GetMethods(all)); methods.AddRange(t.GetConstructors(all)); }
                catch { continue; }
                foreach (var m in methods)
                {
                    if (m.IsAbstract || m.ContainsGenericParameters) continue;
                    byte[] il;
                    try { il = m.GetMethodBody()?.GetILAsByteArray(); }
                    catch { continue; }
                    if (il == null) continue;
                    scanned++;
                    if (CallsGetter(il, module, verdicts)) found.Add(m);
                }
            }

            foreach (var m in found)
            {
                try
                {
                    harmony.Patch(m, transpiler: new HarmonyMethod(typeof(FocusPatch), nameof(Transpiler)));
                    Patched++;
                }
                catch (Exception e) { LPlugin.Log.LogWarning($"isFocused patch failed on {m.DeclaringType?.Name}.{m.Name}: {e.Message}"); }
            }
            LPlugin.Log.LogInfo($"Background input: {Patched}/{found.Count} Liftoff methods that read Application.isFocused patched " +
                                $"({scanned} methods scanned in {sw.ElapsedMilliseconds} ms)");
        }

        // call / callvirt followed by a MemberRef token (the getter lives in another assembly).
        private static bool CallsGetter(byte[] il, Module module, Dictionary<int, bool> verdicts)
        {
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x28 && il[i] != 0x6F) continue;
                if (il[i + 4] != 0x0A) continue;
                int token = BitConverter.ToInt32(il, i + 1);
                if (!verdicts.TryGetValue(token, out bool hit))
                {
                    try { hit = module.ResolveMethod(token) == Getter; }
                    catch { hit = false; }
                    verdicts[token] = hit;
                }
                if (hit) return true;
            }
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            foreach (var ins in code)
            {
                if (ins.Calls(Getter)) { ins.opcode = System.Reflection.Emit.OpCodes.Call; ins.operand = Shim; }
                yield return ins;
            }
        }
    }
}
