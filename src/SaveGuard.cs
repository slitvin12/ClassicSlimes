using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Persist;

namespace ClassicSlimes
{
    /// <summary>
    /// Stores classic-slime RadiantSlimesModel progress (collected counts & lost-radiant queue) in a sidecar file
    /// under UserData/ClassicSlimes/radiants_state.json so GameV11.RadiantSlimesData NEVER contains modded
    /// IdentifiableType keys. Removing ClassicSlimes leaves every .sav 100% loadable in vanilla SR2 1.3.0!
    /// </summary>
    static class ClassicRadiantSidecar
    {
        const string FileName = "radiants_state.json";
        const int SchemaVersion = 1;

        sealed class SaveRecord
        {
            public readonly Dictionary<string, int> Collected = new(StringComparer.Ordinal);
            public readonly Dictionary<string, (int Cur, int Target, int Size)> Bags = new(StringComparer.Ordinal);
            public readonly List<(string RefId, double Time)> Lost = new();
        }

        static readonly Dictionary<string, SaveRecord> _records = new(StringComparer.Ordinal);
        static bool _loaded, _ioFailed;
        static string _pushingGameName = "";
        static IntPtr _restoredModelPtr;

        internal static void SetPushingGameName(string gameName)
        {
            _pushingGameName = NormalizeKey(gameName);
            if (!string.IsNullOrEmpty(_pushingGameName))
            {
                _restoredModelPtr = IntPtr.Zero;
                ClassicDroneCloudSidecar.ResetRestoredPtr();
            }
        }

        internal static void ClearSession()
        {
            _pushingGameName = "";
            _restoredModelPtr = IntPtr.Zero;
        }

        static string FilePath => Path.Combine(Diag.Dir, FileName);

        static string RefIdOf(IdentifiableType t) =>
            !string.IsNullOrEmpty(t.ReferenceId) ? t.ReferenceId : ("SlimeDefinition." + t.name);

        internal static bool IsClassicSlime(IdentifiableType t)
        {
            if (!U.Alive(t)) return false;
            try
            {
                IntPtr ptr = t.Pointer;
                foreach (var s in SlimeFactory.Specs)
                    if (s != null && U.Alive(s.Def) && s.Def.Pointer == ptr) return true;
                string rid = t.ReferenceId;
                if (!string.IsNullOrEmpty(rid))
                {
                    foreach (var s in SlimeFactory.Specs)
                        if (s != null && string.Equals(rid, "SlimeDefinition." + s.Name, StringComparison.Ordinal))
                            return true;
                }
                var sd = t.TryCast<SlimeDefinition>();
                if (U.Alive(sd) && sd.IsLargo && sd.BaseSlimes != null)
                {
                    for (int i = 0; i < sd.BaseSlimes.Length; i++)
                    {
                        var b = sd.BaseSlimes[i];
                        if (!U.Alive(b)) continue;
                        IntPtr bp = b.Pointer;
                        foreach (var s in SlimeFactory.Specs)
                            if (s != null && U.Alive(s.Def) && s.Def.Pointer == bp) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static IdentifiableType FindClassicByRefId(string refId)
        {
            if (string.IsNullOrEmpty(refId)) return null;
            foreach (var s in SlimeFactory.Specs)
            {
                if (s == null || !U.Alive(s.Def)) continue;
                if (string.Equals(s.Def.ReferenceId, refId, StringComparison.Ordinal)
                    || string.Equals("SlimeDefinition." + s.Name, refId, StringComparison.Ordinal))
                    return s.Def;
            }
            return null;
        }

        internal static string GetActiveSaveKey()
        {
            try
            {
                // During PushGame(gameState), the loading GameV11.GameName is strictly authoritative over stale _currentGameMetadata
                if (!string.IsNullOrEmpty(_pushingGameName)) return _pushingGameName;
                var gc = GameContext.Instance;
                var asd = U.Alive(gc) ? gc.AutoSaveDirector : null;
                if (U.Alive(asd))
                {
                    try
                    {
                        string n = asd.CurrentSaveGameName();
                        if (!string.IsNullOrWhiteSpace(n)) return NormalizeKey(n);
                    }
                    catch { }
                    try
                    {
                        var meta = asd._currentGameMetadata;
                        if (meta != null && meta.HasValue && !string.IsNullOrWhiteSpace(meta.Value.GameName))
                            return NormalizeKey(meta.Value.GameName);
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }

        static string NormalizeKey(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = s.Trim();
            if (s.EndsWith(".sav", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            return s.Length > 96 ? s.Substring(0, 96) : s;
        }

        static string JsonEsc(string s) =>
            (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");

        static void LoadFile(bool force = false)
        {
            if (_loaded && !force) return;
            _ioFailed = false;
            try
            {
                string path = FilePath;
                if (!File.Exists(path))
                {
                    _records.Clear();
                    _loaded = true;
                    return;
                }
                string json = File.ReadAllText(path, Encoding.UTF8);
                var parsed = new Dictionary<string, SaveRecord>(StringComparer.Ordinal);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object
                        && root.TryGetProperty("saves", out var savesEl)
                        && savesEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in savesEl.EnumerateObject())
                        {
                            if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                            var rec = new SaveRecord();
                            if (prop.Value.TryGetProperty("collected", out var colEl) && colEl.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var c in colEl.EnumerateObject())
                                    if (c.Value.ValueKind == JsonValueKind.Number && c.Value.TryGetInt32(out int cnt) && cnt > 0)
                                        rec.Collected[c.Name] = cnt;
                            }
                            if (prop.Value.TryGetProperty("bags", out var bagsEl) && bagsEl.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var b in bagsEl.EnumerateObject())
                                {
                                    if (b.Value.ValueKind != JsonValueKind.Object) continue;
                                    if (b.Value.TryGetProperty("c", out var cEl) && cEl.TryGetInt32(out int cur)
                                        && b.Value.TryGetProperty("t", out var tEl) && tEl.TryGetInt32(out int tgt)
                                        && b.Value.TryGetProperty("s", out var sEl) && sEl.TryGetInt32(out int sz)
                                        && sz > 0 && cur >= 0 && cur <= sz && tgt >= 0 && tgt < sz)
                                    {
                                        rec.Bags[b.Name] = (cur, tgt, sz);
                                    }
                                }
                            }
                            if (prop.Value.TryGetProperty("lost", out var lostEl) && lostEl.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in lostEl.EnumerateArray())
                                {
                                    if (item.ValueKind != JsonValueKind.Object) continue;
                                    if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                                        && item.TryGetProperty("t", out var tEl) && tEl.ValueKind == JsonValueKind.Number
                                        && tEl.TryGetDouble(out double tm) && double.IsFinite(tm))
                                    {
                                        string rid = idEl.GetString();
                                        if (!string.IsNullOrEmpty(rid)) rec.Lost.Add((rid, tm));
                                    }
                                }
                            }
                            string k = NormalizeKey(prop.Name);
                            if (!string.IsNullOrEmpty(k)) parsed[k] = rec;
                        }
                    }
                }
                _records.Clear();
                foreach (var kv in parsed) _records[kv.Key] = kv.Value;
                _loaded = true;
            }
            catch (Exception e)
            {
                _ioFailed = true;
                ClassicSlimesMod.Log?.Warning("ClassicRadiantSidecar load failed (preserving existing file): " + e.Message);
            }
        }

        static void SaveFile()
        {
            if (_ioFailed) return;
            try
            {
                Directory.CreateDirectory(Diag.Dir);
                var ic = CultureInfo.InvariantCulture;
                var sb = new StringBuilder(512);
                sb.Append("{\n  \"version\": ").Append(SchemaVersion).Append(",\n  \"saves\": {");
                bool firstSave = true;
                foreach (var kv in _records)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    if (!firstSave) sb.Append(',');
                    firstSave = false;
                    sb.Append("\n    \"").Append(JsonEsc(kv.Key)).Append("\": {\n      \"collected\": {");
                    bool firstCol = true;
                    foreach (var c in kv.Value.Collected)
                    {
                        if (c.Value <= 0 || string.IsNullOrEmpty(c.Key)) continue;
                        if (!firstCol) sb.Append(',');
                        firstCol = false;
                        sb.Append(" \"").Append(JsonEsc(c.Key)).Append("\": ").Append(c.Value);
                    }
                    sb.Append(" },\n      \"bags\": {");
                    bool firstBag = true;
                    foreach (var b in kv.Value.Bags)
                    {
                        if (string.IsNullOrEmpty(b.Key) || b.Value.Size <= 0) continue;
                        if (!firstBag) sb.Append(',');
                        firstBag = false;
                        sb.Append(" \"").Append(JsonEsc(b.Key)).Append("\": { \"c\": ").Append(b.Value.Cur)
                          .Append(", \"t\": ").Append(b.Value.Target).Append(", \"s\": ").Append(b.Value.Size).Append(" }");
                    }
                    sb.Append(" },\n      \"lost\": [");
                    for (int i = 0; i < kv.Value.Lost.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        var l = kv.Value.Lost[i];
                        sb.Append(" { \"id\": \"").Append(JsonEsc(l.RefId)).Append("\", \"t\": ")
                          .Append(l.Time.ToString("R", ic)).Append(" }");
                    }
                    sb.Append(" ]\n    }");
                }
                if (!firstSave) sb.Append("\n  ");
                sb.Append("}\n}\n");

                string path = FilePath;
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                try { File.Move(tmp, path, true); }
                catch
                {
                    File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("ClassicRadiantSidecar save failed: " + e.Message); }
        }

        internal static void SaveClassicState(
            List<(IdentifiableType Key, int Val)> collected,
            List<(IdentifiableType Key, Il2CppMonomiPark.SlimeRancher.Slime.RadiantShuffleBag Val)> bags,
            List<(IdentifiableType Key, double Time)> lost)
        {
            if (CoopCompat.IsCoopClient) return;
            string key = GetActiveSaveKey();
            if (string.IsNullOrEmpty(key)) return;
            LoadFile(false);
            if (_ioFailed) return;

            var rec = new SaveRecord();
            if (collected != null)
            {
                foreach (var (t, v) in collected)
                {
                    if (!U.Alive(t) || v <= 0) continue;
                    rec.Collected[RefIdOf(t)] = v;
                }
            }
            if (bags != null)
            {
                foreach (var (t, b) in bags)
                {
                    if (!U.Alive(t) || b == null || b.WasCollected) continue;
                    int sz = b.Size, cur = b.CurrentIndex, tgt = b.RadiantSpawnIndex;
                    if (sz > 0 && cur >= 0 && cur <= sz && tgt >= 0 && tgt < sz)
                        rec.Bags[RefIdOf(t)] = (cur, tgt, sz);
                }
            }
            if (lost != null)
            {
                foreach (var (t, tm) in lost)
                {
                    if (!U.Alive(t) || !double.IsFinite(tm)) continue;
                    rec.Lost.Add((RefIdOf(t), tm));
                }
            }
            if (rec.Collected.Count == 0 && rec.Bags.Count == 0 && rec.Lost.Count == 0)
            {
                if (_records.Remove(key)) SaveFile();
            }
            else
            {
                _records[key] = rec;
                SaveFile();
            }
        }

        internal static void RestoreIntoCurrentModel()
        {
            try
            {
                var sc = SceneContext.Instance;
                var gm = U.Alive(sc) ? sc.GameModel : null;
                var rm = U.Alive(gm) ? gm.GetRadiantSlimesModel() : null;
                if (rm != null && !rm.WasCollected) RestoreIntoModel(rm);
            }
            catch { }
        }

        internal static void RestoreIntoModel(RadiantSlimesModel model)
        {
            if (model == null || model.WasCollected || CoopCompat.IsCoopClient) return;
            if (model.Pointer == _restoredModelPtr) return;
            string key = GetActiveSaveKey();
            if (string.IsNullOrEmpty(key)) return;
            LoadFile(true);
            if (_ioFailed) return;
            _restoredModelPtr = model.Pointer;
            if (!_records.TryGetValue(key, out var rec) || rec == null) return;
            try
            {
                if (model.RadiantsCollected != null)
                {
                    foreach (var kv in rec.Collected)
                    {
                        var def = FindClassicByRefId(kv.Key);
                        if (!U.Alive(def)) continue;
                        int existing = 0;
                        try { if (model.RadiantsCollected.ContainsKey(def)) existing = model.RadiantsCollected[def]; } catch { }
                        if (kv.Value > existing) model.RadiantsCollected[def] = kv.Value;
                    }
                }
                if (model.RadiantShuffleBags != null && rec.Bags.Count > 0)
                {
                    foreach (var kv in rec.Bags)
                    {
                        var def = FindClassicByRefId(kv.Key);
                        if (!U.Alive(def)) continue;
                        var b = kv.Value;
                        if (b.Size > 0 && b.Cur >= 0 && b.Cur <= b.Size && b.Target >= 0 && b.Target < b.Size)
                        {
                            try
                            {
                                Il2CppMonomiPark.SlimeRancher.Slime.RadiantShuffleBag existingBag = null;
                                if (model.RadiantShuffleBags.ContainsKey(def)) existingBag = model.RadiantShuffleBags[def];
                                if (existingBag == null || existingBag.WasCollected || existingBag.CurrentIndex == 0)
                                    model.RadiantShuffleBags[def] = new Il2CppMonomiPark.SlimeRancher.Slime.RadiantShuffleBag(b.Cur, b.Target, b.Size);
                            }
                            catch { }
                        }
                    }
                }
                if (model.LostRadiantIdQueue != null && model.LostRadiantTimeQueue != null && rec.Lost.Count > 0)
                {
                    // Drain via Dequeue (avoids stripped Queue<double>.ToArray), track exact multiplicity, and preserve chronological FIFO order
                    var merged = new List<(IdentifiableType Key, double Time, int Order)>();
                    var existingCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                    int n = Math.Min(model.LostRadiantIdQueue.Count, model.LostRadiantTimeQueue.Count);
                    int ord = 0;
                    for (int i = 0; i < n; i++)
                    {
                        var tid = model.LostRadiantIdQueue.Dequeue();
                        double tm = model.LostRadiantTimeQueue.Dequeue();
                        if (!U.Alive(tid) || !double.IsFinite(tm)) continue;
                        merged.Add((tid, tm, ord++));
                        string sig = RefIdOf(tid) + "@" + tm.ToString("R", CultureInfo.InvariantCulture);
                        existingCounts.TryGetValue(sig, out int c);
                        existingCounts[sig] = c + 1;
                    }
                    model.LostRadiantIdQueue.Clear();
                    model.LostRadiantTimeQueue.Clear();

                    var sidecarNeeded = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var (rid, tm) in rec.Lost)
                    {
                        string sig = rid + "@" + tm.ToString("R", CultureInfo.InvariantCulture);
                        sidecarNeeded.TryGetValue(sig, out int seen);
                        existingCounts.TryGetValue(sig, out int have);
                        if (seen < have) { sidecarNeeded[sig] = seen + 1; continue; }
                        var def = FindClassicByRefId(rid);
                        if (!U.Alive(def)) continue;
                        merged.Add((def, tm, ord++));
                        sidecarNeeded[sig] = seen + 1;
                    }
                    merged.Sort((a, b) =>
                    {
                        int cmp = a.Time.CompareTo(b.Time);
                        return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                    });
                    for (int i = 0; i < merged.Count; i++)
                    {
                        model.LostRadiantIdQueue.Enqueue(merged[i].Key);
                        model.LostRadiantTimeQueue.Enqueue(merged[i].Time);
                    }
                }
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("ClassicRadiantSidecar restore failed: " + e.Message); }
        }
    }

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
                return U.Alive(t);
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

        static void Postfix(RadiantSlimesModel __instance)
        {
            try { ClassicRadiantSidecar.RestoreIntoModel(__instance); } catch { }
        }

        static Exception Finalizer(RadiantSlimesModel __instance, Exception __exception)
        {
            if (__exception != null)
            {
                ClassicSlimesMod.Log?.Warning("RadiantSlimesModel.Push suppressed exception: " + __exception.Message);
                try
                {
                    if (__instance != null && !__instance.WasCollected)
                    {
                        var idQ = __instance.LostRadiantIdQueue;
                        var timeQ = __instance.LostRadiantTimeQueue;
                        if (idQ != null && timeQ != null)
                        {
                            while (idQ.Count > timeQ.Count) idQ.Dequeue();
                            while (timeQ.Count > idQ.Count) timeQ.Dequeue();
                        }
                        else
                        {
                            idQ?.Clear();
                            timeQ?.Clear();
                        }
                    }
                }
                catch { }
            }
            return null;
        }
    }

    /// <summary>
    /// Guard RadiantSlimesModel.Pull on save (including co-op Guest dummy autosaves after RadiantDirectorSync):
    /// 1) Prunes null/WasCollected/untranslatable IdentifiableType keys, invalid shuffle bags, and mismatched
    ///    lost-radiant queues so serialization never aborts with KeyNotFoundException or NullReferenceException.
    /// 2) Temporarily extracts ClassicSlimes slime entries into ClassicRadiantSidecar during Pull and restores them
    ///    immediately afterwards so GameV11.RadiantSlimesData stays 100% vanilla-compatible if the mod is removed.
    /// 3) Guarantees RadiantSlimesV03 collections are non-null and synced even if an exception occurs.
    /// </summary>
    [HarmonyPatch(typeof(RadiantSlimesModel), nameof(RadiantSlimesModel.Pull))]
    static class RadiantPullGuard
    {
        sealed class ClassicStash
        {
            public readonly List<(IdentifiableType Key, int Val)> Collected = new();
            public readonly List<(IdentifiableType Key, Il2CppMonomiPark.SlimeRancher.Slime.RadiantShuffleBag Val)> Bags = new();
            public readonly List<(IdentifiableType Key, double Time)> Lost = new();
            public readonly List<(IdentifiableType Key, double Time)> OriginalLost = new();
            public bool HadLostSplit;
            public bool Restored;
        }

        static bool CanSave(ISaveReferenceTranslation lookups, IdentifiableType t)
        {
            if (!U.Alive(t)) return false;
            try
            {
                return lookups.GetPersistenceId(t) >= 0;
            }
            catch { return false; }
        }

        static void RestoreStash(RadiantSlimesModel model, ClassicStash stash)
        {
            if (model == null || model.WasCollected || stash == null || stash.Restored) return;
            stash.Restored = true;
            try
            {
                if (model.RadiantsCollected != null)
                    foreach (var (k, v) in stash.Collected)
                        if (U.Alive(k)) model.RadiantsCollected[k] = v;
                if (model.RadiantShuffleBags != null)
                    foreach (var (k, v) in stash.Bags)
                        if (U.Alive(k) && v != null && !v.WasCollected) model.RadiantShuffleBags[k] = v;
                if (stash.HadLostSplit && model.LostRadiantIdQueue != null && model.LostRadiantTimeQueue != null)
                {
                    // Restore exact original chronological FIFO order so classic lost radiants never get pushed behind newer vanilla ones
                    model.LostRadiantIdQueue.Clear();
                    model.LostRadiantTimeQueue.Clear();
                    foreach (var (k, tm) in stash.OriginalLost)
                        if (U.Alive(k))
                        {
                            model.LostRadiantIdQueue.Enqueue(k);
                            model.LostRadiantTimeQueue.Enqueue(tm);
                        }
                }
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("Radiant stash restore: " + e.Message); }
        }

        static void Prefix(RadiantSlimesModel __instance, ISaveReferenceTranslation lookups, out ClassicStash __state)
        {
            __state = new ClassicStash();
            if (__instance == null || __instance.WasCollected || lookups == null) return;
            int pruned = 0;

            try
            {
                var collected = __instance.RadiantsCollected;
                if (collected != null && collected.Count > 0)
                {
                    var bad = new List<IdentifiableType>();
                    foreach (var kv in collected)
                    {
                        if (ClassicRadiantSidecar.IsClassicSlime(kv.Key))
                        {
                            __state.Collected.Add((kv.Key, kv.Value));
                            bad.Add(kv.Key);
                        }
                        else if (!CanSave(lookups, kv.Key))
                        {
                            bad.Add(kv.Key);
                            pruned++;
                        }
                    }
                    foreach (var k in bad)
                    {
                        try { collected.Remove(k); } catch { }
                    }
                }
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("Radiant save pull guard (collected): " + e.Message); }

            try
            {
                var bags = __instance.RadiantShuffleBags;
                if (bags != null && bags.Count > 0)
                {
                    var bad = new List<IdentifiableType>();
                    foreach (var kv in bags)
                    {
                        if (ClassicRadiantSidecar.IsClassicSlime(kv.Key))
                        {
                            if (kv.Value != null && !kv.Value.WasCollected && kv.Value.Size > 0)
                                __state.Bags.Add((kv.Key, kv.Value));
                            bad.Add(kv.Key);
                        }
                        else if (!CanSave(lookups, kv.Key) || kv.Value == null || kv.Value.WasCollected || kv.Value.Size <= 0)
                        {
                            bad.Add(kv.Key);
                            pruned++;
                        }
                    }
                    foreach (var k in bad)
                    {
                        try { bags.Remove(k); } catch { }
                    }
                }
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("Radiant save pull guard (bags): " + e.Message); }

            try
            {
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
                        if (ClassicRadiantSidecar.IsClassicSlime(tid))
                        {
                            __state.Lost.Add((tid, tm));
                            __state.OriginalLost.Add((tid, tm));
                            __state.HadLostSplit = true;
                        }
                        else if (CanSave(lookups, tid))
                        {
                            keepIds.Add(tid);
                            keepTimes.Add(tm);
                            __state.OriginalLost.Add((tid, tm));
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
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("Radiant save pull guard (lost): " + e.Message); }

            try
            {
                ClassicRadiantSidecar.SaveClassicState(__state.Collected, __state.Bags, __state.Lost);
            }
            catch (Exception e) { ClassicSlimesMod.Log?.Warning("Radiant save pull guard (sidecar): " + e.Message); }

            if (pruned > 0)
                ClassicSlimesMod.Log?.Warning($"Radiant-slime save pull pruned {pruned} invalid/untranslatable entry(s)");
        }

        static void Postfix(RadiantSlimesModel __instance, ClassicStash __state)
        {
            RestoreStash(__instance, __state);
        }

        static Exception Finalizer(RadiantSlimesModel __instance, RadiantSlimesV03 persistence, ClassicStash __state, Exception __exception)
        {
            RestoreStash(__instance, __state);
            if (__exception != null)
            {
                ClassicSlimesMod.Log?.Warning("RadiantSlimesModel.Pull suppressed exception: " + __exception.Message);
                try
                {
                    if (persistence != null && !persistence.WasCollected)
                    {
                        persistence.RadiantsCollected ??= new Il2CppSystem.Collections.Generic.Dictionary<int, int>();
                        persistence.RadiantShuffleBags ??= new Il2CppSystem.Collections.Generic.Dictionary<int, RadiantShuffleBagV01>();
                        persistence.LostRadiantIdQueue ??= new Il2CppSystem.Collections.Generic.List<int>();
                        persistence.LostRadiantTimeQueue ??= new Il2CppSystem.Collections.Generic.List<double>();
                        while (persistence.LostRadiantIdQueue.Count > persistence.LostRadiantTimeQueue.Count)
                            persistence.LostRadiantIdQueue.RemoveAt(persistence.LostRadiantIdQueue.Count - 1);
                        while (persistence.LostRadiantTimeQueue.Count > persistence.LostRadiantIdQueue.Count)
                            persistence.LostRadiantTimeQueue.RemoveAt(persistence.LostRadiantTimeQueue.Count - 1);
                    }
                }
                catch { }
            }
            return null;
        }
    }

    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Slime.RadiantSlimeDirector), nameof(Il2CppMonomiPark.SlimeRancher.Slime.RadiantSlimeDirector.UnlockRadiantPediaEntry))]
    static class RadiantUnlockPediaGuard
    {
        static Exception Finalizer(Exception __exception)
        {
            if (__exception != null && Diag.Enabled)
                ClassicSlimesMod.Log?.Warning("UnlockRadiantPediaEntry suppressed: " + __exception.Message);
            return null;
        }
    }

    /// <summary>
    /// Clears all per-session caches when SR2 actually ends the session (Main Menu, direct reload, New Game, or fallback)
    /// without destroying live scenes/terrain before unload, and prepares persistence tables + save key right before PushGame.
    /// </summary>
    [HarmonyPatch]
    static class SessionResetOnLoadPatch
    {
        [HarmonyPostfix, HarmonyPatch(typeof(SceneContext), nameof(SceneContext.OnSessionEnded))]
        static void PostSessionEnded()
        {
            try { ClassicSlimesMod.ClearAllSessions(); }
            catch { }
        }

        // Capture GameName from GameV11 (reference class, safe in Il2CppInterop Harmony) and ensure SR1 growers / phase lemon
        // are ready in SaveReferenceTranslation & GameModel BEFORE PushGame populates LandPlots, Actors, and RadiantSlimes.
        [HarmonyPrefix, HarmonyPatch(typeof(GameModelPushHelpers), nameof(GameModelPushHelpers.PushGame))]
        static void PrePushGame(GameV11 gameState, Il2CppMonomiPark.SlimeRancher.DataModel.GameModel gameModel)
        {
            try
            {
                ClassicRadiantSidecar.SetPushingGameName(gameState != null ? gameState.GameName : "");
                Foods.EnsureResourceGrowerPersistence();
                Foods.ClearPhaseFromIgnoreOnLoad(gameModel);
            }
            catch { }
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(GameModelPushHelpers), nameof(GameModelPushHelpers.PushGame))]
        static Exception FinPushGame(Exception __exception)
        {
            ClassicRadiantSidecar.SetPushingGameName("");
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant), nameof(Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant.SetRadiantAppearance))]
    static class SlimeRadiantAppearanceSaveGuard
    {
        static bool Prefix(Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant __instance, ref SlimeDefinition radiantBaseSlimeDef)
        {
            try
            {
                if (!U.Alive(__instance)) return false;
                var ident = __instance.GetComponent<Identifiable>();
                var it = U.Alive(ident) ? ident.identType : null;
                var def = U.Alive(it) ? it.TryCast<SlimeDefinition>() : null;
                if (!U.Alive(def)) return true;
                if (!def.IsLargo)
                {
                    if (U.Alive(def.RadiantBase))
                    {
                        if (!U.Alive(radiantBaseSlimeDef))
                        {
                            radiantBaseSlimeDef = def;
                            if (__instance._slimeModel != null) __instance._slimeModel.RadiantBaseType = def;
                        }
                        return true;
                    }
                    if (__instance._slimeModel != null) __instance._slimeModel.RadiantBaseType = null;
                    return false;
                }
                if (U.Alive(radiantBaseSlimeDef))
                {
                    SlimeAppearance cur = null;
                    try { cur = def.GetRadiantAppearance(radiantBaseSlimeDef); } catch { }
                    if (U.Alive(cur)) return true;
                }
                var bases = def.BaseSlimes;
                if (bases != null)
                {
                    for (int i = 0; i < bases.Length; i++)
                    {
                        var bs = bases[i];
                        if (!U.Alive(bs)) continue;
                        SlimeAppearance alt = null;
                        try { alt = def.GetRadiantAppearance(bs); } catch { }
                        if (U.Alive(alt))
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
                if (U.Alive(__instance) && __instance._slimeModel != null)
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

    /// <summary>
    /// Stores ClassicSlimes items (classic plorts, SR1 foods, classic slimes) held inside SR2's Drone Quantum Cloud
    /// in UserData/ClassicSlimes/drone_cloud_state.json and strips them from DroneCloudV01 before serialization.
    /// Vanilla SR2 1.3.0's GameStateRemoveDataWithMissingTypes forgets to prune DroneCloudV01, so any removed modded
    /// item inside DroneCloudV01 causes DroneCloudModel.Push to throw ArgumentNullException(key) mid-PushGame!
    /// Also strips any unresolved/removed third-party mod IDs during DroneCloudModel.Push so existing saves recover cleanly.
    /// </summary>
    static class ClassicDroneCloudSidecar
    {
        const string FileName = "drone_cloud_state.json";
        const int SchemaVersion = 1;

        static readonly Dictionary<string, Dictionary<string, int>> _records = new(StringComparer.Ordinal);
        static bool _loaded, _ioFailed;
        static IntPtr _restoredModelPtr;

        static string FilePath => Path.Combine(Diag.Dir, FileName);

        internal static void ResetRestoredPtr() => _restoredModelPtr = IntPtr.Zero;

        internal static void ClearSession() => _restoredModelPtr = IntPtr.Zero;

        static string RefIdOf(IdentifiableType t) =>
            !string.IsNullOrEmpty(t.ReferenceId) ? t.ReferenceId : ("IdentifiableType." + t.name);

        internal static bool IsClassicCloudItem(IdentifiableType t)
        {
            if (!U.Alive(t)) return false;
            try
            {
                IntPtr ptr = t.Pointer;
                foreach (var s in SlimeFactory.Specs)
                {
                    if (s == null) continue;
                    if (U.Alive(s.Plort) && s.Plort.Pointer == ptr) return true;
                    if (U.Alive(s.Def) && s.Def.Pointer == ptr) return true;
                }
                foreach (var f in Foods.All)
                {
                    if (f != null && U.Alive(f.Type) && f.Type.Pointer == ptr) return true;
                }
                if (ClassicRadiantSidecar.IsClassicSlime(t)) return true;
            }
            catch { }
            return false;
        }

        static IdentifiableType FindClassicCloudItem(string refId)
        {
            if (string.IsNullOrEmpty(refId)) return null;
            foreach (var s in SlimeFactory.Specs)
            {
                if (s == null) continue;
                if (U.Alive(s.Plort) && string.Equals(RefIdOf(s.Plort), refId, StringComparison.Ordinal)) return s.Plort;
                if (U.Alive(s.Def) && string.Equals(RefIdOf(s.Def), refId, StringComparison.Ordinal)) return s.Def;
            }
            foreach (var f in Foods.All)
            {
                if (f != null && U.Alive(f.Type) && string.Equals(RefIdOf(f.Type), refId, StringComparison.Ordinal)) return f.Type;
            }
            return null;
        }

        static void LoadFile(bool force)
        {
            if (_loaded && !force) return;
            _loaded = true;
            _ioFailed = false;
            _records.Clear();
            try
            {
                string path = FilePath;
                if (!File.Exists(path)) return;
                string txt = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(txt)) return;
                using var doc = JsonDocument.Parse(txt);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (!root.TryGetProperty("saves", out var savesEl) || savesEl.ValueKind != JsonValueKind.Object) return;
                foreach (var sp in savesEl.EnumerateObject())
                {
                    if (sp.Value.ValueKind != JsonValueKind.Object) continue;
                    var map = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var ip in sp.Value.EnumerateObject())
                    {
                        if (ip.Value.TryGetInt32(out int amt) && amt > 0)
                            map[ip.Name] = amt;
                    }
                    if (map.Count > 0) _records[sp.Name] = map;
                }
            }
            catch (Exception e)
            {
                _ioFailed = true;
                ClassicSlimesMod.Log?.Warning("[save] drone_cloud_state load failed: " + e.Message);
            }
        }

        static void SaveFile()
        {
            if (_ioFailed) return;
            try
            {
                Directory.CreateDirectory(Diag.Dir);
                var sb = new StringBuilder(512);
                sb.Append("{\"version\":").Append(SchemaVersion).Append(",\"saves\":{");
                bool firstSave = true;
                foreach (var kv in _records)
                {
                    if (kv.Value == null || kv.Value.Count == 0) continue;
                    if (!firstSave) sb.Append(',');
                    firstSave = false;
                    sb.Append('"').Append(kv.Key.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\":{");
                    bool firstItem = true;
                    foreach (var ikv in kv.Value)
                    {
                        if (ikv.Value <= 0) continue;
                        if (!firstItem) sb.Append(',');
                        firstItem = false;
                        sb.Append('"').Append(ikv.Key.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\":").Append(ikv.Value);
                    }
                    sb.Append('}');
                }
                sb.Append("}}");
                string path = FilePath;
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log?.Warning("[save] drone_cloud_state save failed: " + e.Message);
            }
        }

        internal static void StripAndSave(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel model, DroneCloudV01 persistence, ISaveReferenceTranslation lookups)
        {
            if (CoopCompat.IsCoopClient || model == null || model.WasCollected || persistence == null || persistence.WasCollected || lookups == null) return;
            try
            {
                var classicAmts = new Dictionary<string, int>(StringComparer.Ordinal);
                var classicPids = new HashSet<int>();
                var map = model._amounts;
                if (map != null)
                {
                    foreach (var kv in map)
                    {
                        var t = kv.Key;
                        if (!IsClassicCloudItem(t)) continue;
                        if (kv.Value > 0) classicAmts[RefIdOf(t)] = kv.Value;
                        try
                        {
                            int pid = lookups.GetPersistenceId(t);
                            if (pid >= 0) classicPids.Add(pid);
                        }
                        catch { }
                    }
                }

                var ids = persistence.IDs;
                var amts = persistence.Amounts;
                if (ids != null && amts != null && classicPids.Count > 0)
                {
                    while (ids.Count > amts.Count) ids.RemoveAt(ids.Count - 1);
                    while (amts.Count > ids.Count) amts.RemoveAt(amts.Count - 1);
                    for (int i = ids.Count - 1; i >= 0; i--)
                    {
                        if (classicPids.Contains(ids[i]))
                        {
                            ids.RemoveAt(i);
                            amts.RemoveAt(i);
                        }
                    }
                }

                string key = ClassicRadiantSidecar.GetActiveSaveKey();
                if (string.IsNullOrEmpty(key)) return;
                LoadFile(false);
                if (_ioFailed) return;
                if (classicAmts.Count > 0)
                {
                    _records[key] = classicAmts;
                    SaveFile();
                }
                else if (_records.Remove(key))
                {
                    SaveFile();
                }
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log?.Warning("[save] DroneCloud Pull strip: " + e.Message);
            }
        }

        internal static void RestoreIntoModel(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel model)
        {
            if (CoopCompat.IsCoopClient || model == null || model.WasCollected) return;
            if (model.Pointer == _restoredModelPtr) return;
            string key = ClassicRadiantSidecar.GetActiveSaveKey();
            if (string.IsNullOrEmpty(key)) return;
            LoadFile(true);
            if (_ioFailed) return;
            _restoredModelPtr = model.Pointer;
            if (!_records.TryGetValue(key, out var items) || items == null || items.Count == 0) return;
            try
            {
                var map = model._amounts;
                if (map == null) return;
                int restored = 0;
                foreach (var kv in items)
                {
                    var t = FindClassicCloudItem(kv.Key);
                    if (!U.Alive(t) || kv.Value <= 0) continue;
                    int cur = map.ContainsKey(t) ? map[t] : 0;
                    if (kv.Value > cur)
                    {
                        map[t] = kv.Value;
                        restored++;
                    }
                }
                if (restored > 0 && Diag.Enabled)
                    ClassicSlimesMod.Log?.Msg($"[save] restored {restored} classic DroneCloud item type(s) for '{key}'");
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log?.Warning("[save] DroneCloud restore: " + e.Message);
            }
        }
    }

    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel), nameof(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel.Push))]
    static class DroneCloudPushGuard
    {
        static void Prefix(DroneCloudV01 persistence, ILoadReferenceTranslation lookups)
        {
            try
            {
                if (persistence == null || persistence.WasCollected || lookups == null) return;
                var ids = persistence.IDs;
                var amts = persistence.Amounts;
                if (ids == null || amts == null) return;
                while (ids.Count > amts.Count) ids.RemoveAt(ids.Count - 1);
                while (amts.Count > ids.Count) amts.RemoveAt(amts.Count - 1);
                int dropped = 0;
                for (int i = ids.Count - 1; i >= 0; i--)
                {
                    IdentifiableType t = null;
                    try { t = lookups.GetIdentifiableType(ids[i]); } catch { }
                    if (!U.Alive(t))
                    {
                        ids.RemoveAt(i);
                        amts.RemoveAt(i);
                        dropped++;
                    }
                }
                if (dropped > 0)
                    ClassicSlimesMod.Log?.Warning($"[save] DroneCloudModel.Push: skipped {dropped} missing/removed modded item(s) to prevent PushGame crash");
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log?.Warning("[save] DroneCloudPushGuard prefix: " + e.Message);
            }
        }

        static void Postfix(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel __instance)
        {
            try { ClassicDroneCloudSidecar.RestoreIntoModel(__instance); }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel), nameof(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel.Pull))]
    static class DroneCloudPullGuard
    {
        static void Postfix(Il2CppMonomiPark.SlimeRancher.Drone.Cloud.DroneCloudModel __instance, DroneCloudV01 persistence, ISaveReferenceTranslation lookups)
        {
            try { ClassicDroneCloudSidecar.StripAndSave(__instance, persistence, lookups); }
            catch { }
        }
    }
}
