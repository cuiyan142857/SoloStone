using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

internal static class ClassicVersusIntro
{
    // At this point the native intro has both hero actors and has presented the versus screen.
    // The local game may already be waiting for its opening hand while a presentation cue never finishes.
    private const float MaxWaitSeconds = 15f;
    private static readonly ConditionalWeakTable<object, Wait> waits = new ConditionalWeakTable<object, Wait>();
    private static ManualLogSource log;

    private sealed class Wait
    {
        public int Cue = -1;
        public float Since;
    }

    internal static void Initialize(Harmony harmony, ManualLogSource logger)
    {
        log = logger;
        var intro = AccessTools.Method(typeof(MulliganManager), "WaitForHeroesAndStartAnimations");
        harmony.Patch(AccessTools.EnumeratorMoveNext(intro),
            transpiler: new HarmonyMethod(typeof(ClassicVersusIntro), nameof(BoundPresentationWaits)));
    }

    private static IEnumerable<CodeInstruction> BoundPresentationWaits(IEnumerable<CodeInstruction> instructions)
    {
        var loading = AccessTools.Method(typeof(LoadingScreen), "IsTransitioning", Type.EmptyTypes);
        var audio = AccessTools.Method(typeof(SoundManager), "IsActive", new[] { GameTypes.ByName("UnityEngine.AudioSource") });
        var wait = AccessTools.Method(typeof(ClassicVersusIntro), nameof(StillWaiting));
        int transitions = 0, voices = 0;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            int cue;
            if (instruction.Calls(loading)) { transitions++; cue = 0; }
            else if (instruction.Calls(audio)) cue = ++voices;
            else continue;
            // Keep the native condition on the stack. Each iterator owns its own deadlines.
            yield return new CodeInstruction(OpCodes.Ldarg_0);
            yield return new CodeInstruction(OpCodes.Ldc_I4, cue);
            yield return new CodeInstruction(OpCodes.Call, wait);
        }
        if (transitions != 1 || voices != 3)
            throw new InvalidOperationException("Unsupported versus intro presentation waits.");
    }

    private static bool StillWaiting(bool pending, object intro, int cue)
    {
        if (!pending || !ClientBridge.OwnsClassicMatch) return pending;
        var scene = SceneMgr.Get();
        if (scene == null || scene.IsTransitioning() || scene.GetMode() != SceneMgr.Mode.GAMEPLAY
            || NativeMatchmaking.Visible || GameState.Get()?.GetResponseMode() != GameState.ResponseMode.CHOICE)
        {
            waits.Remove(intro);
            return true;
        }

        float now = Time.time;
        var wait = waits.GetValue(intro, _ => new Wait());
        if (wait.Cue != cue)
        {
            wait.Cue = cue;
            wait.Since = now;
        }
        if (now - wait.Since < MaxWaitSeconds) return true;
        log.LogWarning("Classic versus intro continued after a stalled " + (cue == 0 ? "scene reveal" : "announcer cue " + cue));
        return false;
    }
}
