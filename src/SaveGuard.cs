using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Persist;

namespace ClassicSlimes
{
    /// <summary>
    /// Guard against missing/corrupt slime types in radiant-slime save data on load: if a save references a slime type
    /// that is not registered (mod removed, a slime disabled in config, etc.), null keys, invalid shuffle bags, or
    /// mismatched lost-radiant queues break RadiantSlimesModel.Push. Prune and reconcile before Push runs.
    /// </summary>
    [HarmonyPatch(typeof(RadiantSlimesModel), nameof(RadiantSlimesModel.Push))]
    static class RadiantPushDiag
    {
        static bool Known(ILoadReferenceTranslation lookups, int id)
        {
            try
            {
                var t = lookups.GetIdentifiableType(id);
                return t != null && !t.WasCollected;
            }
            catch { return false; }
        }

        static string Name(ILoadReferenceTranslation lookups, int id)
        {
            try { return lookups.GetIdentifiableReferenceId(id) ?? ("#" + id); } catch { return "#" + id; }
        }

        static void Prefix(RadiantSlimesV03 persistence, ILoadReferenceTranslation lookups)
        {
            if (persistence == null || lookups == null) return;
            var unknown = new List<string>();
            var badCollected = new List<int>();
            var badBags = new List<int>();
            try
            {
                if (persistence.RadiantsCollected != null)
                {
                    foreach (var kv in persistence.RadiantsCollected)
                        if (!Known(lookups, kv.Key)) { badCollected.Add(kv.Key); unknown.Add("collected:" + Name(lookups, kv.Key)); }
                    foreach (var k in badCollected) persistence.RadiantsCollected.Remove(k);
                }
                if (persistence.RadiantShuffleBags != null)
                {
                    foreach (var kv in persistence.RadiantShuffleBags)
                    {
                        if (!Known(lookups, kv.Key))
                        {
                            badBags.Add(kv.Key);
                            unknown.Add("bag:" + Name(lookups, kv.Key));
                        }
                        else if (kv.Value == null || kv.Value.Size <= 0)
                        {
                            badBags.Add(kv.Key);
                            unknown.Add("bad-bag:" + Name(lookups, kv.Key));
                        }
                    }
                    foreach (var k in badBags) persistence.RadiantShuffleBags.Remove(k);
                }
                var lostIds = persistence.LostRadiantIdQueue;
                var lostTimes = persistence.LostRadiantTimeQueue;
                if (lostIds != null)
                {
                    if (lostTimes == null)
                    {
                        if (lostIds.Count > 0)
                        {
                            unknown.Add($"lost-null-times:{lostIds.Count}");
                            lostIds.Clear();
                        }
                    }
                    else
                    {
                        for (int i = lostIds.Count - 1; i >= 0; i--)
                        {
                            int id = lostIds[i];
                            if (Known(lookups, id)) continue;
                            unknown.Add("lost:" + Name(lookups, id));
                            lostIds.RemoveAt(i);
                            if (i < lostTimes.Count) lostTimes.RemoveAt(i);
                        }
                        while (lostIds.Count > lostTimes.Count)
                        {
                            lostIds.RemoveAt(lostIds.Count - 1);
                            unknown.Add("lost-id-mismatch");
                        }
                        while (lostTimes.Count > lostIds.Count)
                        {
                            lostTimes.RemoveAt(lostTimes.Count - 1);
                            unknown.Add("lost-time-mismatch");
                        }
                    }
                }
                else if (lostTimes != null && lostTimes.Count > 0)
                {
                    unknown.Add($"lost-orphan-times:{lostTimes.Count}");
                    lostTimes.Clear();
                }
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("Radiant save load guard: " + e.Message); }
            if (unknown.Count > 0)
                ClassicSlimesMod.Log?.Warning($"Radiant-slime save load pruned {unknown.Count} invalid entry(s): {string.Join(", ", unknown)}");
        }

        static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
                ClassicSlimesMod.Log?.Warning("RadiantSlimesModel.Push suppressed exception: " + __exception.Message);
            return null;
        }
    }

    /// <summary>
    /// Guard RadiantSlimesModel.Pull on save (including co-op Guest dummy autosaves after RadiantDirectorSync):
    /// prunes null/WasCollected/untranslatable IdentifiableType keys, invalid shuffle bags, and mismatched
    /// lost-radiant queues so serialization never aborts with KeyNotFoundException or NullReferenceException.
    /// </summary>
    [HarmonyPatch(typeof(RadiantSlimesModel), nameof(RadiantSlimesModel.Pull))]
    static class RadiantPullGuard
    {
        static bool CanSave(ISaveReferenceTranslation lookups, IdentifiableType t)
        {
            if (t == null || t.WasCollected) return false;
            try
            {
                lookups.GetPersistenceId(t);
                return true;
            }
            catch { return false; }
        }

        static void Prefix(RadiantSlimesModel __instance, ISaveReferenceTranslation lookups)
        {
            if (__instance == null || lookups == null) return;
            int pruned = 0;
            try
            {
                var collected = __instance.RadiantsCollected;
                if (collected != null && collected.Count > 0)
                {
                    var bad = new List<IdentifiableType>();
                    foreach (var kv in collected)
                        if (!CanSave(lookups, kv.Key)) bad.Add(kv.Key);
                    foreach (var k in bad)
                    {
                        try { if (collected.Remove(k)) pruned++; } catch { }
                    }
                }

                var bags = __instance.RadiantShuffleBags;
                if (bags != null && bags.Count > 0)
                {
                    var bad = new List<IdentifiableType>();
                    foreach (var kv in bags)
                        if (!CanSave(lookups, kv.Key) || kv.Value == null || kv.Value.Size <= 0)
                            bad.Add(kv.Key);
                    foreach (var k in bad)
                    {
                        try { if (bags.Remove(k)) pruned++; } catch { }
                    }
                }

                var idQ = __instance.LostRadiantIdQueue;
                var timeQ = __instance.LostRadiantTimeQueue;
                if (idQ != null && timeQ != null && (idQ.Count > 0 || timeQ.Count > 0))
                {
                    int nId = idQ.Count;
                    int nTime = timeQ.Count;
                    int pairCount = Math.Min(nId, nTime);
                    var keepIds = new List<IdentifiableType>(pairCount);
                    var keepTimes = new List<double>(pairCount);
                    bool changed = nId != nTime;

                    for (int i = 0; i < pairCount; i++)
                    {
                        var tid = idQ.Dequeue();
                        double tm = timeQ.Dequeue();
                        if (CanSave(lookups, tid))
                        {
                            keepIds.Add(tid);
                            keepTimes.Add(tm);
                        }
                        else
                        {
                            changed = true;
                            pruned++;
                        }
                    }
                    while (idQ.Count > 0) { idQ.Dequeue(); pruned++; }
                    while (timeQ.Count > 0) { timeQ.Dequeue(); pruned++; }

                    for (int i = 0; i < keepIds.Count; i++)
                    {
                        idQ.Enqueue(keepIds[i]);
                        timeQ.Enqueue(keepTimes[i]);
                    }
                    if (changed && pruned == 0) pruned++;
                }
                else if (idQ != null && timeQ == null && idQ.Count > 0)
                {
                    pruned += idQ.Count;
                    idQ.Clear();
                }
                else if (idQ == null && timeQ != null && timeQ.Count > 0)
                {
                    pruned += timeQ.Count;
                    timeQ.Clear();
                }
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("Radiant save pull guard: " + e.Message); }

            if (pruned > 0)
                ClassicSlimesMod.Log?.Warning($"Radiant-slime save pull pruned {pruned} invalid/untranslatable entry(s)");
        }

        static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
                ClassicSlimesMod.Log?.Warning("RadiantSlimesModel.Pull suppressed exception: " + __exception.Message);
            return null;
        }
    }

    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Slime.RadiantSlimeDirector), nameof(Il2CppMonomiPark.SlimeRancher.Slime.RadiantSlimeDirector.UnlockRadiantPediaEntry))]
    static class RadiantUnlockPediaGuard
    {
        static Exception Finalizer(Exception __exception) => null;
    }

    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant), nameof(Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant.SetRadiantAppearance))]
    static class SlimeRadiantAppearanceSaveGuard
    {
        static bool Prefix(Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant __instance, ref SlimeDefinition radiantBaseSlimeDef)
        {
            try
            {
                if (__instance == null || __instance.WasCollected) return false;
                var def = __instance.GetComponent<Identifiable>()?.identType?.TryCast<SlimeDefinition>();
                if (def == null || def.WasCollected) return true;
                if (!def.IsLargo)
                {
                    if (def.RadiantBase != null && !def.RadiantBase.WasCollected)
                    {
                        if (radiantBaseSlimeDef == null || radiantBaseSlimeDef.WasCollected)
                        {
                            radiantBaseSlimeDef = def;
                            if (__instance._slimeModel != null) __instance._slimeModel.RadiantBaseType = def;
                        }
                        return true;
                    }
                    if (__instance._slimeModel != null) __instance._slimeModel.RadiantBaseType = null;
                    return false;
                }
                if (radiantBaseSlimeDef != null && !radiantBaseSlimeDef.WasCollected)
                {
                    SlimeAppearance cur = null;
                    try { cur = def.GetRadiantAppearance(radiantBaseSlimeDef); } catch { }
                    if (cur != null && !cur.WasCollected) return true;
                }
                var bases = def.BaseSlimes;
                if (bases != null)
                {
                    for (int i = 0; i < bases.Length; i++)
                    {
                        var bs = bases[i];
                        if (bs == null || bs.WasCollected) continue;
                        SlimeAppearance alt = null;
                        try { alt = def.GetRadiantAppearance(bs); } catch { }
                        if (alt != null && !alt.WasCollected)
                        {
                            radiantBaseSlimeDef = bs;
                            if (__instance._slimeModel != null) __instance._slimeModel.RadiantBaseType = bs;
                            return true;
                        }
                    }
                }
                if (__instance._slimeModel != null) __instance._slimeModel.RadiantBaseType = null;
                return false;
            }
            catch { return true; }
        }

        static Exception Finalizer(Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant __instance, Exception __exception)
        {
            if (__exception == null) return null;
            try
            {
                if (__instance != null && !__instance.WasCollected && __instance._slimeModel != null)
                    __instance._slimeModel.RadiantBaseType = null;
            }
            catch { }
            return null;
        }
    }

    [HarmonyPatch(typeof(GameModelPullHelpers), nameof(GameModelPullHelpers.PullActors))]
    static class PullActorsGlitchRevertPatch
    {
        static void Prefix()
        {
            try { GlitchSlime.RevertAllForSave(); }
            catch (Exception e)
            {
                if (Diag.Enabled) ClassicSlimesMod.Log?.Warning("GlitchSlime.RevertAllForSave: " + e.Message);
            }
        }
    }
}
