using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Persist;
using Il2CppMonomiPark.SlimeRancher.Regions;
using Il2CppMonomiPark.SlimeRancher.SceneManagement;
using Il2CppMonomiPark.SlimeRancher.Slime;
using Il2CppMonomiPark.SlimeRancher.Slime.SquashWobble;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// Manages Classic Island's lively 5-biome Classic Slime ecosystem, zero-fallthrough valley &amp; Quicksilver track
    /// containment, loose wild plort hygiene, Quicksilver boost gates, and 100% save-clean PreGameSaving cleanup.
    /// Wild food spawning &amp; regrowth is delegated cleanly to <see cref="ClassicIslandGroves"/>.
    /// </summary>
    public static class ClassicIslandSpawns
    {
        sealed class TrackedActor
        {
            public GameObject Go;
            public IntPtr Ptr;
            public string Tag; // e.g. "Rad", "Quantum", "Mosaic", "Quicksilver", "Glitch"
            public Vector3 HomePos;
            public float SoftLeash;
            public float HardLeash;
            public Vector2 LastCheckXZ;
            public float StuckSeconds;
            public bool Hibernated;
        }

        sealed class GateNode
        {
            public string Name;
            public Vector3 Pos;
            public Vector3 Forward;
            public float PlayerCooldownUntil;
            public readonly Dictionary<IntPtr, float> SlimeCooldown = new();
        }

        struct PlortCandidate
        {
            public GameObject Go;
            public IntPtr Ptr;
            public float SeenAt;
            public float DistSqToPlayer;
        }

        const float SectorWakeRadius = 165f;
        const float SectorSleepRadius = 185f;
        const float QuicksilverSoftTrackDist = 7.5f;
        const float QuicksilverHardTrackDist = 16.0f;
        const float QuicksilverHardTrackVert = 5.0f;
        const int MaxWildPlorts = 35;
        const int MaxWildLargos = 12;
        const int MaxTotalIslandSlimes = 72;

        static readonly List<TrackedActor> _actors = new();
        static readonly HashSet<IntPtr> _actorPtrs = new();
        static readonly List<GateNode> _gates = new();
        static readonly Dictionary<IntPtr, float> _plortFirstSeen = new();
        static readonly List<PlortCandidate> _plortScanBuf = new();
        static readonly List<(GameObject Go, float DistSq)> _largoScanBuf = new();
        static readonly HashSet<IntPtr> _alivePlortPtrs = new();
        static readonly List<IntPtr> _pruneKeysBuf = new();

        static float _nextMaintain;
        static float _nextContain;
        static float _lastContainTime;
        static float _nextGateCheck;
        static float _nextHibernateCheck;
        static bool _populatedOnce;
        static int _rescueCount;
        static int _qsRescueCount;
        static int _lastWildPlortCount;
        static int _lastTotalIslandSlimes;
        static int _plortsTrimmed;
        static int _seaFallCleaned;
        static int _lastSaveCleanFrame = -1;

        static bool IsDead(GameObject go) => ReferenceEquals(go, null) || go.WasCollected || go == null;

        public static void RegisterGate(Vector3 worldPos, Vector3 forward, string name)
        {
            var f = forward;
            f.y = 0f;
            if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
            _gates.Add(new GateNode { Name = name, Pos = worldPos, Forward = f.normalized });
        }

        public static void ClearAll()
        {
            DestroyTrackedWildActors(false);
            _gates.Clear();
            _plortFirstSeen.Clear();
            _plortScanBuf.Clear();
            _largoScanBuf.Clear();
            _alivePlortPtrs.Clear();
            _pruneKeysBuf.Clear();
            _populatedOnce = false;
            _nextMaintain = 0f;
            _nextContain = 0f;
            _lastContainTime = 0f;
            _nextGateCheck = 0f;
            _nextHibernateCheck = 0f;
            _rescueCount = 0;
            _qsRescueCount = 0;
            _lastWildPlortCount = 0;
            _lastTotalIslandSlimes = 0;
            _plortsTrimmed = 0;
            _seaFallCleaned = 0;
            _lastSaveCleanFrame = -1;
            _cachedHostSceneGroup = null;
        }

        internal static void ClearSession()
        {
            _relocatedRestoredForSave = "";
            _relocatedFileLoaded = false;
            _relocatedIoFailed = false;
            _relocatedBySave.Clear();
        }

        internal static void ResetRelocatedRestoreFlag() => _relocatedRestoredForSave = "";

        /// <summary>Respawns wild island slimes &amp; grove foods while preserving all registered Quicksilver boost gates.</summary>
        public static void RespawnWildActorsOnly()
        {
            DestroyTrackedWildActors(false);
            for (int i = 0; i < _gates.Count; i++)
                _gates[i].SlimeCooldown.Clear();
            _plortFirstSeen.Clear();
            _nextMaintain = 0f;
            _nextContain = 0f;
            _lastContainTime = 0f;
            _nextHibernateCheck = 0f;
            _rescueCount = 0;
            _qsRescueCount = 0;
            ClassicIslandGroves.RespawnAll();
            MaintainSlimes();
            _populatedOnce = true;
            var p = U.Player;
            if (p != null) UpdateHibernationImmediate(p.transform.position);
        }

        public static void TrackWildActor(GameObject go, string tag)
        {
            if (go == null || !_actorPtrs.Add(go.Pointer)) return;
            PrepareIslandActor(go);
            Vector3 pos = go.transform.position;
            Vector3 homePos = pos;
            bool isQs = string.Equals(tag, "Quicksilver", StringComparison.OrdinalIgnoreCase);
            if (isQs && TryProjectOntoTrack(pos, out var trackPt, out _, out _, out _))
                homePos = trackPt;

            ComputeLeashRadii(tag, out float softLeash, out float hardLeash);
            _actors.Add(new TrackedActor
            {
                Go = go,
                Ptr = go.Pointer,
                Tag = tag,
                HomePos = homePos,
                SoftLeash = softLeash,
                HardLeash = hardLeash,
                LastCheckXZ = new Vector2(pos.x, pos.z),
                StuckSeconds = 0f,
                Hibernated = false,
            });
        }

        static void ComputeLeashRadii(string tag, out float softLeash, out float hardLeash)
        {
            bool xl = ClassicIsland.WorldRadius >= 200f;
            float baseR = xl ? 32f : 18f;
            if (!string.IsNullOrEmpty(tag))
            {
                string key = tag.ToLowerInvariant();
                for (int i = 0; i < ClassicIsland.Biomes.Length; i++)
                {
                    var b = ClassicIsland.Biomes[i];
                    if (b != null && string.Equals(b.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        baseR = b.Radius;
                        break;
                    }
                }
            }
            if (xl)
            {
                softLeash = Mathf.Clamp(baseR * 0.90f, 24f, 38f);
                hardLeash = Mathf.Clamp(baseR + 18f, 44f, 60f);
            }
            else
            {
                softLeash = Mathf.Clamp(baseR * 0.95f, 16f, 22f);
                hardLeash = Mathf.Clamp(baseR + 12f, 28f, 36f);
            }
        }

        static void PrepareIslandActor(GameObject go)
        {
            if (go == null) return;
            try
            {
                var rm = go.GetComponent<RegionMember>();
                if (rm != null) rm.CanHibernate = false;
            }
            catch { }
            RefreshSquashWobbleRenderers(go);
        }

        static void RestoreNativeHibernation(GameObject go)
        {
            if (go == null) return;
            bool woke = false;
            try
            {
                var rm = go.GetComponent<RegionMember>();
                if (rm != null)
                {
                    if (rm._hibernating)
                    {
                        rm.Unhibernate();
                        woke = true;
                    }
                    rm.CanHibernate = true;
                }
            }
            catch { }
            if (woke) RefreshSquashWobbleRenderers(go);
        }

        internal static void PrepareFoodActor(GameObject go)
        {
            if (go == null) return;
            try
            {
                // Remove any stray Joint components that could pin a freshly spawned produce item
                foreach (var j in go.GetComponentsInChildren<Joint>(true))
                    if (j != null) Object.Destroy(j);
            }
            catch { }
            try
            {
                var rc = go.GetComponent<ResourceCycle>();
                if (rc != null && rc.GetState() != ResourceCycle.State.EDIBLE)
                    rc.MakeEdible();
            }
            catch { }
            try
            {
                var rb = go.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    rb.isKinematic = false;
                    rb.useGravity = true;
                    rb.detectCollisions = true;
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            catch { }
            try
            {
                var vac = go.GetComponent<Vacuumable>();
                if (vac != null)
                {
                    vac.enabled = true;
                    if (vac.IsHeld()) vac.SetHeld(false);
                }
            }
            catch { }
            try
            {
                foreach (var c in go.GetComponentsInChildren<Collider>(true))
                {
                    if (c == null) continue;
                    if (!c.isTrigger) c.enabled = true;
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ population, sector hibernation & maintenance

        public static void EnsurePopulated(bool immediate)
        {
            if (!ClassicIsland.Built) return;
            if (immediate)
            {
                _nextMaintain = 0f;
                _nextHibernateCheck = 0f;
            }
            MaintainSlimes();
            ClassicIslandGroves.EnsurePopulated(immediate);
            _populatedOnce = true;
            var p = U.Player;
            if (p != null) UpdateHibernationImmediate(p.transform.position);
            else if (CoopCompat.IsRemotePlayerNearIsland()) UpdateHibernationImmediate(CoopCompat.NearestPlayerPos(ClassicIsland.IslandOrigin));
        }

        public static void UpdateHibernationImmediate(Vector3 refPos)
        {
            _nextHibernateCheck = Time.time + 0.5f;
            UpdateSectorHibernation(refPos, ClassicIsland.IsOnIsland(refPos) || CoopCompat.IsRemotePlayerNearIsland());
        }

        static void SetActorHibernated(TrackedActor a, bool sleep)
        {
            if (a == null || a.Go == null || a.Hibernated == sleep) return;
            ClearTrails(a.Go);
            bool usedNative = false;
            try
            {
                var rm = a.Go.GetComponent<RegionMember>();
                if (rm != null)
                {
                    if (sleep)
                    {
                        rm.CanHibernate = true;
                        rm.Hibernate();
                        rm.CanHibernate = false;
                        usedNative = rm._hibernating;
                    }
                    else
                    {
                        rm.CanHibernate = false;
                        rm.Unhibernate();
                        usedNative = !rm._hibernating;
                    }
                }
            }
            catch { }
            if (!usedNative)
            {
                try { a.Go.SetActive(!sleep); } catch { }
            }
            a.Hibernated = sleep;
            if (!sleep && a.Go != null)
            {
                RefreshSquashWobbleRenderers(a.Go);
                var p = a.Go.transform.position;
                a.LastCheckXZ = new Vector2(p.x, p.z);
                a.StuckSeconds = 0f;
            }
        }

        static void UpdateSectorHibernation(Vector3 playerPos, bool anyPlayerHere)
        {
            float wake2 = SectorWakeRadius * SectorWakeRadius;
            float sleep2 = SectorSleepRadius * SectorSleepRadius;
            bool isCoop = CoopCompat.IsCoopActive;

            for (int i = _actors.Count - 1; i >= 0; i--)
            {
                var a = _actors[i];
                if (IsDead(a.Go))
                {
                    _actorPtrs.Remove(a.Ptr);
                    _actors.RemoveAt(i);
                    continue;
                }

                var pos = a.Go.transform.position;

                // CRITICAL (B-02): If Beatrix carried a wild island slime/food off-island (e.g. through Return Portal to her
                // Conservatory ranch), IMMEDIATELY release it from island tracking & restore vanilla hibernation so it is
                // NEVER frozen on her ranch and NEVER deleted on autosave!
                if (!ClassicIsland.IsOnIsland(pos))
                {
                    if (a.Hibernated) SetActorHibernated(a, false);
                    RestoreNativeHibernation(a.Go);
                    _actorPtrs.Remove(a.Ptr);
                    _actors.RemoveAt(i);
                    continue;
                }

                bool isFood = a.Tag != null && a.Tag.StartsWith("food:", StringComparison.Ordinal);
                if (isFood) continue;

                if (!a.Hibernated && IsPlayerControlledVac(a.Go))
                    continue;

                float d2;
                if (isCoop)
                {
                    float nd = CoopCompat.DistToNearestPlayer(pos);
                    d2 = nd * nd;
                }
                else
                {
                    float dx = pos.x - playerPos.x;
                    float dz = pos.z - playerPos.z;
                    d2 = dx * dx + dz * dz;
                }

                if (!anyPlayerHere || d2 > sleep2)
                    SetActorHibernated(a, true);
                else if (d2 <= wake2)
                    SetActorHibernated(a, false);
            }
        }

        public static void Tick()
        {
            if (!ClassicIsland.Built) return;
            var player = U.Player;
            bool localHere = player != null && ClassicIsland.IsOnIsland(player.transform.position);
            bool anyHere = localHere || CoopCompat.IsRemotePlayerNearIsland();

            if (Time.time >= _nextHibernateCheck && (player != null || anyHere))
            {
                _nextHibernateCheck = Time.time + 0.5f;
                Vector3 refPos = player != null ? player.transform.position : CoopCompat.NearestPlayerPos(ClassicIsland.IslandOrigin);
                UpdateSectorHibernation(refPos, anyHere);
            }

            if (Time.time >= _nextGateCheck)
            {
                _nextGateCheck = Time.time + 0.08f;
                if (anyHere) UpdateQuicksilverGates(localHere);
            }

            // Frame-deduped in ClassicIslandGroves (safe if also ticked from ClassicIsland.Tick)
            ClassicIslandGroves.Tick();

            if (!anyHere) return;

            if (Time.time >= _nextContain)
            {
                _nextContain = Time.time + 0.25f;
                ContainWildActors();
            }

            if (Time.time >= _nextMaintain)
            {
                _nextMaintain = Time.time + 10f;
                PruneDeadOrCaptured();
                PruneGateCooldowns();
                MaintainIslandEcosystemHygiene();
                MaintainSlimes();
            }
        }

        static void ClearTrails(GameObject go)
        {
            if (go == null) return;
            try
            {
                foreach (var tr in go.GetComponentsInChildren<TrailRenderer>(true))
                    if (tr != null) tr.Clear();
            }
            catch { }
        }

        static bool IsPlayerControlledVac(GameObject go)
        {
            if (IsDead(go)) return false;
            if (CoopCompat.IsHeldByRemotePlayer(go)) return true;
            try
            {
                var vac = go.GetComponent<Vacuumable>();
                if (vac != null && (vac.IsHeld() || vac.IsCaptive() || vac.IsLaunched() || vac.Pending))
                    return true;
            }
            catch { }
            return false;
        }

        static bool TryProjectOntoTrack(Vector3 worldPos, out Vector3 segPoint, out Vector3 tangent, out float horizDist, out float vertDelta)
        {
            segPoint = worldPos;
            tangent = Vector3.forward;
            horizDist = float.MaxValue;
            vertDelta = 0f;
            var pts = ClassicIsland.QuicksilverTrackWaypoints;
            int n = pts != null ? pts.Length : 0;
            if (!ClassicIsland.Built || n < 3) return false;

            float bestD2 = float.MaxValue;
            int bestIdx = -1;
            float bestT = 0f;
            Vector3 bestPt = worldPos;

            for (int i = 0; i < n; i++)
            {
                Vector3 a = pts[i];
                Vector3 b = pts[(i + 1) % n];
                float abx = b.x - a.x, abz = b.z - a.z;
                float abLen2 = abx * abx + abz * abz;
                float t = abLen2 > 1e-4f
                    ? Mathf.Clamp01(((worldPos.x - a.x) * abx + (worldPos.z - a.z) * abz) / abLen2)
                    : 0f;
                float px = a.x + abx * t;
                float pz = a.z + abz * t;
                float dx = worldPos.x - px;
                float dz = worldPos.z - pz;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    bestIdx = i;
                    bestT = t;
                    bestPt = new Vector3(px, Mathf.Lerp(a.y, b.y, t), pz);
                }
            }
            if (bestIdx < 0) return false;

            segPoint = bestPt;
            horizDist = Mathf.Sqrt(bestD2);
            vertDelta = worldPos.y - bestPt.y;

            var tans = ClassicIsland.QuicksilverTrackTangents;
            if (tans != null && tans.Length == n)
            {
                Vector3 t0 = tans[bestIdx];
                Vector3 t1 = tans[(bestIdx + 1) % n];
                Vector3 blend = Vector3.Lerp(t0, t1, bestT);
                blend.y = 0f;
                if (blend.sqrMagnitude > 1e-4f)
                {
                    tangent = blend.normalized;
                    return true;
                }
            }
            Vector3 seg = pts[(bestIdx + 1) % n] - pts[bestIdx];
            seg.y = 0f;
            tangent = seg.sqrMagnitude > 1e-4f ? seg.normalized : Vector3.forward;
            return true;
        }

        static Vector3 GetSafeGroundedPos(Vector3 targetWorld, float lift = 0.45f)
        {
            var origin = ClassicIsland.IslandOrigin;
            Vector3 localXZ = new Vector3(targetWorld.x - origin.x, 0f, targetWorld.z - origin.z);
            if (ClassicIsland.SampleIslandGround(localXZ, out var hit, out _) && hit.y > origin.y + 1.5f)
                return hit + Vector3.up * lift;
            return targetWorld + Vector3.up * lift;
        }

        static void SnapActorTo(GameObject go, Vector3 safePos, Vector3 newVel)
        {
            if (IsDead(go) || !QuicksilverGlideHelpers.IsFinite(safePos)) return;
            if (!QuicksilverGlideHelpers.IsFinite(newVel)) newVel = Vector3.zero;
            var rb = go.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.position = safePos;
                if (!rb.isKinematic)
                {
                    rb.linearVelocity = newVel;
                    rb.angularVelocity = Vector3.zero;
                }
            }
            go.transform.position = safePos;
            ClearTrails(go);
        }

        static int CountIslandRadiants()
        {
            int n = 0;
            for (int i = 0; i < _actors.Count; i++)
            {
                var a = _actors[i];
                if (a.Go == null) continue;
                try
                {
                    var sr = a.Go.GetComponent<SlimeRadiant>();
                    if (sr != null && sr.IsRadiant) n++;
                }
                catch { }
            }
            return n;
        }

        /// <summary>
        /// Fast (4 Hz) zero-fallthrough, Quicksilver circuit deck, and biome valley/terrace containment so wild island
        /// slimes stay comfortably in their natural habitats with 0 Slime Sea KillOnTrigger deaths, 0 outer-hill track
        /// strays, and 0 cliff-wall stuck loops.
        /// </summary>
        static void ContainWildActors()
        {
            float now = Time.time;
            float dt = _lastContainTime > 0f ? Mathf.Clamp(now - _lastContainTime, 0.05f, 1.0f) : 0.25f;
            _lastContainTime = now;

            var origin = ClassicIsland.IslandOrigin;
            float islandR = Mathf.Max(95f, ClassicIsland.WorldRadius);
            float shoreHardR = Mathf.Max(82f, islandR - 12f);
            float shoreSoftR = Mathf.Max(75f, islandR - 22f);
            float shoreHardR2 = shoreHardR * shoreHardR;
            float shoreSoftR2 = shoreSoftR * shoreSoftR;

            for (int i = _actors.Count - 1; i >= 0; i--)
            {
                var a = _actors[i];
                if (IsDead(a.Go) || a.Hibernated) continue;
                if (IsPlayerControlledVac(a.Go))
                {
                    a.StuckSeconds = 0f;
                    continue;
                }
                if (CoopCompat.IsCoopActive && !CoopCompat.IsLocallySimulated(a.Go)) continue;

                bool isFood = a.Tag != null && a.Tag.StartsWith("food:", StringComparison.Ordinal);
                var pos = a.Go.transform.position;
                if (!QuicksilverGlideHelpers.IsFinite(pos))
                {
                    Vector3 safePos = GetSafeGroundedPos(a.HomePos, 0.45f);
                    SnapActorTo(a.Go, safePos, Vector3.zero);
                    a.StuckSeconds = 0f;
                    a.LastCheckXZ = new Vector2(safePos.x, safePos.z);
                    _rescueCount++;
                    continue;
                }
                float dx = pos.x - origin.x;
                float dz = pos.z - origin.z;
                float localY = pos.y - origin.y;
                float r2 = dx * dx + dz * dz;

                bool hasGround = ClassicIsland.SampleIslandGround(new Vector3(dx, 0f, dz), out var gHit, out var gNrm);
                bool fellBelowGround = hasGround && pos.y < gHit.y - 1.25f;
                float minY = isFood ? 0.85f : 1.85f;
                bool seaOrEdge = !hasGround || localY < minY || r2 > shoreHardR2;

                if (isFood)
                {
                    if (seaOrEdge || fellBelowGround)
                    {
                        Vector3 safeFood = GetSafeGroundedPos(a.HomePos, 0.40f);
                        SnapActorTo(a.Go, safeFood, Vector3.zero);
                        _rescueCount++;
                    }
                    continue;
                }

                // 1. Quicksilver wild slimes: bind HomePos to nearest QuicksilverTrackWaypoints segment & keep on the 10 m deck!
                if (string.Equals(a.Tag, "Quicksilver", StringComparison.OrdinalIgnoreCase))
                {
                    bool hasTrack = TryProjectOntoTrack(pos, out var segPt, out var segTan, out float hDist, out float vDelta);
                    if (hasTrack) a.HomePos = segPt;

                    bool trackStrayHard = hasTrack && (hDist > QuicksilverHardTrackDist || Mathf.Abs(vDelta) > QuicksilverHardTrackVert);
                    if (seaOrEdge || fellBelowGround || trackStrayHard)
                    {
                        Vector3 safeDeck = GetSafeGroundedPos(hasTrack ? segPt : a.HomePos, 0.45f);
                        Vector3 resumeVel = hasTrack ? segTan * 7.5f : Vector3.zero;
                        SnapActorTo(a.Go, safeDeck, resumeVel);
                        a.StuckSeconds = 0f;
                        a.LastCheckXZ = new Vector2(safeDeck.x, safeDeck.z);
                        _rescueCount++;
                        _qsRescueCount++;
                        continue;
                    }

                    if (hasTrack && hDist > QuicksilverSoftTrackDist)
                    {
                        var rb = a.Go.GetComponent<Rigidbody>();
                        if (rb != null && !rb.isKinematic)
                        {
                            Vector3 toDeck = segPt - pos;
                            toDeck.y = 0f;
                            if (toDeck.sqrMagnitude > 0.25f)
                            {
                                toDeck.Normalize();
                                float frac = Mathf.InverseLerp(QuicksilverSoftTrackDist, QuicksilverHardTrackDist, hDist);
                                Vector3 steerDir = (toDeck * Mathf.Lerp(0.45f, 0.85f, frac) + segTan * Mathf.Lerp(0.75f, 0.35f, frac)).normalized;
                                float curSpd = new Vector2(rb.linearVelocity.x, rb.linearVelocity.z).magnitude;
                                float wantSpd = Mathf.Clamp(Mathf.Max(curSpd, 10.5f), 8.5f, 16.5f);
                                float vy = Mathf.Clamp(rb.linearVelocity.y, -4.0f, 0.35f);
                                Vector3 targetVel = steerDir * wantSpd + Vector3.up * vy;
                                rb.linearVelocity = Vector3.Lerp(rb.linearVelocity, targetVel, Mathf.Lerp(0.28f, 0.65f, frac));
                            }
                        }
                    }

                    a.LastCheckXZ = new Vector2(pos.x, pos.z);
                    a.StuckSeconds = 0f;
                    continue;
                }

                // 2. Non-Quicksilver wild slimes (Rad, Quantum, Mosaic, Glitch): valley/terrace & anti-cliff-stuck containment
                var posXZ = new Vector2(pos.x, pos.z);
                float homeDist = Vector2.Distance(posXZ, new Vector2(a.HomePos.x, a.HomePos.z));
                float homeDy = pos.y - a.HomePos.y;
                float softLeash = a.SoftLeash > 1f ? a.SoftLeash : (islandR >= 200f ? 32f : 18f);
                float hardLeash = a.HardLeash > 1f ? a.HardLeash : (islandR >= 200f ? 52f : 32f);

                bool droppedOffTerrace = Mathf.Abs(homeDy) > 15f && homeDist > 22f;
                if (seaOrEdge || fellBelowGround || homeDist > hardLeash || droppedOffTerrace)
                {
                    Vector3 safePos = GetSafeGroundedPos(a.HomePos, 0.45f);
                    SnapActorTo(a.Go, safePos, Vector3.zero);
                    a.StuckSeconds = 0f;
                    a.LastCheckXZ = new Vector2(safePos.x, safePos.z);
                    _rescueCount++;
                    continue;
                }

                bool nearShore = localY < 3.0f || r2 > shoreSoftR2;
                bool strayBiome = homeDist > softLeash;
                bool onSteepCliff = hasGround && gNrm.y < 0.64f && Mathf.Abs(pos.y - gHit.y) < 1.8f;

                if (nearShore || strayBiome || onSteepCliff)
                {
                    float moved = Vector2.Distance(posXZ, a.LastCheckXZ);
                    if (moved < 0.32f) a.StuckSeconds += dt;
                    else a.StuckSeconds = Mathf.Max(0f, a.StuckSeconds - dt * 1.5f);

                    // Break cliff-wall / rock-crevice stuck loops cleanly
                    if (a.StuckSeconds >= 3.5f)
                    {
                        Vector3 safePos = GetSafeGroundedPos(a.HomePos, 0.45f);
                        SnapActorTo(a.Go, safePos, Vector3.zero);
                        a.StuckSeconds = 0f;
                        a.LastCheckXZ = new Vector2(safePos.x, safePos.z);
                        _rescueCount++;
                        continue;
                    }

                    var rb = a.Go.GetComponent<Rigidbody>();
                    if (rb != null && !rb.isKinematic)
                    {
                        Vector3 toHome = a.HomePos - pos;
                        toHome.y = 0f;
                        if (toHome.sqrMagnitude > 0.25f)
                        {
                            toHome.Normalize();
                            Vector3 steer = toHome;
                            if (onSteepCliff)
                            {
                                var downhill = new Vector3(gNrm.x, 0f, gNrm.z);
                                if (downhill.sqrMagnitude > 1e-4f)
                                {
                                    downhill.Normalize();
                                    // Avoid pushing straight into a sheer uphill cliff wall: skirt around along contour instead
                                    if (Vector3.Dot(toHome, downhill) < -0.25f)
                                    {
                                        var tanL = new Vector3(-downhill.z, 0f, downhill.x);
                                        var contour = Vector3.Dot(tanL, toHome) >= 0f ? tanL : -tanL;
                                        steer = (contour * 0.72f + downhill * 0.28f).normalized;
                                    }
                                    else
                                    {
                                        steer = (toHome * 0.65f + downhill * 0.35f).normalized;
                                    }
                                }
                            }
                            float speed = nearShore ? 6.0f : (onSteepCliff ? 4.2f : 3.6f);
                            var targetVel = steer * speed + Vector3.up * Mathf.Clamp(rb.linearVelocity.y, -2.5f, 1.5f);
                            rb.linearVelocity = Vector3.Lerp(rb.linearVelocity, targetVel, nearShore ? 0.65f : 0.38f);
                        }
                    }
                }
                else
                {
                    a.StuckSeconds = Mathf.Max(0f, a.StuckSeconds - dt * 2f);
                }

                a.LastCheckXZ = posXZ;
            }
        }

        static void PruneDeadOrCaptured()
        {
            for (int i = _actors.Count - 1; i >= 0; i--)
            {
                var a = _actors[i];
                if (IsDead(a.Go))
                {
                    _actorPtrs.Remove(a.Ptr);
                    _actors.RemoveAt(i);
                    continue;
                }
                if (a.Hibernated)
                {
                    if (!ClassicIsland.IsOnIsland(a.Go.transform.position))
                    {
                        SetActorHibernated(a, false);
                        RestoreNativeHibernation(a.Go);
                        _actorPtrs.Remove(a.Ptr);
                        _actors.RemoveAt(i);
                    }
                    continue;
                }
                // If Beatrix vacuumed/held it or carried it off the island, release from wild island tracking!
                bool held = false;
                try
                {
                    var vac = a.Go.GetComponent<Vacuumable>();
                    held = vac != null && (vac.IsHeld() || vac.IsCaptive());
                }
                catch { }
                if (held || !ClassicIsland.IsOnIsland(a.Go.transform.position))
                {
                    RestoreNativeHibernation(a.Go);
                    _actorPtrs.Remove(a.Ptr);
                    _actors.RemoveAt(i);
                    continue;
                }
                // Gentle rescue if a wild slime slipped off a cliff into the Slime Sea
                if (a.Go.transform.position.y < ClassicIsland.IslandOrigin.y + 1.2f)
                {
                    Vector3 safePos = GetSafeGroundedPos(a.HomePos, 0.55f);
                    SnapActorTo(a.Go, safePos, Vector3.zero);
                    _rescueCount++;
                }
            }
        }

        static void PruneGateCooldowns()
        {
            float now = Time.time;
            for (int g = 0; g < _gates.Count; g++)
            {
                var cdMap = _gates[g].SlimeCooldown;
                if (cdMap.Count == 0) continue;
                _pruneKeysBuf.Clear();
                foreach (var kv in cdMap)
                    if (now >= kv.Value || !_actorPtrs.Contains(kv.Key))
                        _pruneKeysBuf.Add(kv.Key);
                for (int k = 0; k < _pruneKeysBuf.Count; k++)
                    cdMap.Remove(_pruneKeysBuf[k]);
            }
        }

        static int CountTag(string tag)
        {
            int n = 0;
            for (int i = 0; i < _actors.Count; i++)
            {
                var a = _actors[i];
                if (!IsDead(a.Go) && string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase)) n++;
            }
            return n;
        }

        static void MaintainSlimes()
        {
            if (!CoopCompat.IsIslandSpawnAuthority) return;
            if (_lastTotalIslandSlimes >= MaxTotalIslandSlimes) return;

            bool xl = ClassicIsland.WorldRadius >= 200f || ClassicIsland.ManifestSlimeClusters.Count >= 15;
            var targets = new (string Slime, string Biome, int Target)[]
            {
                ("Rad", "rad", xl ? 10 : 5),
                ("Quantum", "quantum", xl ? 10 : 5),
                ("Mosaic", "mosaic", xl ? 10 : 5),
                ("Quicksilver", "quicksilver", xl ? 12 : 6),
                ("Glitch", "glitch", xl ? 10 : 5),
            };

            const int MaxIslandRadiants = 1;
            float radChance = Mathf.Clamp(Cfg.IslandRadiantChance != null ? Cfg.IslandRadiantChance.Value : 0.006f, 0f, 0.25f);
            int totalRadiants = CountIslandRadiants();
            var trackPts = ClassicIsland.QuicksilverTrackWaypoints;
            var trackTans = ClassicIsland.QuicksilverTrackTangents;
            bool hasTrackLoop = trackPts != null && trackPts.Length >= 3;

            foreach (var spec in targets)
            {
                var ss = SlimeFactory.Spec(spec.Slime);
                if (ss == null || ss.Def == null || ss.Def.prefab == null) continue;
                int have = CountTag(spec.Slime);
                int need = spec.Target - have;
                if (need <= 0) continue;

                bool isQs = string.Equals(spec.Slime, "Quicksilver", StringComparison.OrdinalIgnoreCase);

                // Collect cluster centers + radii for non-track slimes (or fallback when no track waypoints exist)
                var centers = new List<(Vector3 pos, float rad)>();
                if (!isQs || !hasTrackLoop)
                {
                    foreach (var cl in ClassicIsland.ManifestSlimeClusters)
                    {
                        if (string.Equals(cl.Kind, spec.Slime, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(cl.Biome, spec.Biome, StringComparison.OrdinalIgnoreCase))
                            centers.Add((cl.LocalPos, Mathf.Clamp(cl.Radius, 2.5f, 12.0f)));
                    }
                    if (centers.Count == 0 && isQs && _gates.Count > 0)
                    {
                        foreach (var g in _gates)
                            centers.Add((g.Pos - ClassicIsland.IslandOrigin + g.Forward * 4.5f, 3.5f));
                    }
                    if (centers.Count == 0)
                    {
                        var b = ClassicIsland.Biomes.FirstOrDefault(x => x.Key == spec.Biome);
                        centers.Add((b != null ? b.LocalCenter : Vector3.zero, xl ? 12f : 5.5f));
                    }
                }

                for (int i = 0; i < need; i++)
                {
                    Vector3 spawnPos;
                    Quaternion rot;

                    if (isQs && hasTrackLoop)
                    {
                        // Spawn wild Quicksilvers squarely on the 10 m raceway deck, evenly distributed around the circuit!
                        int wpIdx = ((have + i) * trackPts.Length / Math.Max(1, spec.Target)) % trackPts.Length;
                        Vector3 wp = trackPts[wpIdx];
                        Vector3 tan = (trackTans != null && trackTans.Length == trackPts.Length && trackTans[wpIdx].sqrMagnitude > 1e-4f)
                            ? trackTans[wpIdx]
                            : (trackPts[(wpIdx + 1) % trackPts.Length] - wp);
                        tan.y = 0f;
                        tan = tan.sqrMagnitude > 1e-4f ? tan.normalized : Vector3.forward;
                        var right = Vector3.Cross(Vector3.up, tan);
                        if (right.sqrMagnitude > 1e-4f) right.Normalize(); else right = Vector3.right;

                        if (!FindSafeTrackSpawnPoint(wp, right, out spawnPos))
                            continue;
                        rot = Quaternion.LookRotation(tan, Vector3.up);
                    }
                    else
                    {
                        var (baseLocal, rad) = centers[(have + i) % centers.Count];
                        if (!FindSafeSpawnPoint(baseLocal, 0.8f, rad, out spawnPos))
                            continue;
                        rot = Quaternion.Euler(0f, U.Rand(0f, 360f), 0f);
                    }

                    if (!QuicksilverGlideHelpers.IsFinite(spawnPos)) continue;
                    var go = Foods.SpawnActor(ss.Def, spawnPos, rot);
                    if (go == null) continue;
                    _lastTotalIslandSlimes++;

                    bool alreadyRadiant = false;
                    try
                    {
                        var srCheck = go.GetComponent<SlimeRadiant>();
                        alreadyRadiant = srCheck != null && srCheck.IsRadiant;
                    }
                    catch { }

                    if (alreadyRadiant)
                    {
                        totalRadiants++;
                    }
                    else if (totalRadiants < MaxIslandRadiants && ss.Def.RadiantBase != null && radChance > 0f && U.Rng.NextDouble() < radChance)
                    {
                        try
                        {
                            var sr = go.GetComponent<SlimeRadiant>();
                            if (sr != null) sr.SetRadiant(ss.Def);
                            var app = go.GetComponent<SlimeAppearanceApplicator>();
                            if (app != null && ss.Def.RadiantBase != null && app.Appearance != ss.Def.RadiantBase)
                            {
                                app.Appearance = ss.Def.RadiantBase;
                                app.ApplyAppearance();
                                RefreshSquashWobbleRenderers(go, clearAndRescan: true);
                            }
                            totalRadiants++;
                        }
                        catch { }
                    }

                    TrackWildActor(go, spec.Slime);
                }
            }
        }

        static bool FindSafeTrackSpawnPoint(Vector3 wpWorld, Vector3 rightXZ, out Vector3 worldPos)
        {
            var origin = ClassicIsland.IslandOrigin;
            float maxLat = Mathf.Clamp(ClassicIsland.QuicksilverTrackWidth * 0.24f, 1.4f, 2.6f);
            for (int attempt = 0; attempt < 6; attempt++)
            {
                float lat = attempt == 0 ? U.Rand(-maxLat, maxLat) : U.Rand(-maxLat * 0.5f, maxLat * 0.5f);
                Vector3 cand = wpWorld + rightXZ * lat;
                Vector3 local = new Vector3(cand.x - origin.x, 0f, cand.z - origin.z);
                if (!ClassicIsland.SampleIslandGround(local, out var hit, out var nrm)) continue;
                if (hit.y < origin.y + 2.0f || nrm.y < 0.80f) continue;
                worldPos = hit + Vector3.up * 0.45f;
                return true;
            }
            worldPos = GetSafeGroundedPos(wpWorld, 0.45f);
            return true;
        }

        static bool FindSafeSpawnPoint(Vector3 localCenter, float minR, float maxR, out Vector3 worldPos)
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                float ang = U.Rand(0f, Mathf.PI * 2f);
                float r = attempt == 0 ? minR * 0.5f : U.Rand(minR, maxR);
                var probe = new Vector3(localCenter.x + Mathf.Cos(ang) * r, 0f, localCenter.z + Mathf.Sin(ang) * r);
                if (!ClassicIsland.SampleIslandGround(probe, out var hit, out var nrm)) continue;
                float minNrmY = attempt < 8 ? 0.86f : 0.72f;
                if (hit.y < ClassicIsland.IslandOrigin.y + 2.2f || nrm.y < minNrmY) continue;
                worldPos = hit + Vector3.up * 0.45f;
                return true;
            }
            if (ClassicIsland.SampleIslandGround(localCenter, out var fallback, out _) && fallback.y > ClassicIsland.IslandOrigin.y + 1.8f)
            {
                worldPos = fallback + Vector3.up * 0.50f;
                return true;
            }
            worldPos = ClassicIsland.IslandOrigin + localCenter + Vector3.up * 0.8f;
            return false;
        }

        /// <summary>
        /// Single-pass 0.1 Hz island ecosystem hygiene: purges Tarrs (sanctuary rule), cleans untracked actors that fell
        /// below the Slime Sea kill-height, caps excess untracked wild largos (<see cref="MaxWildLargos"/>), and caps loose
        /// uncollected wild plorts at <see cref="MaxWildPlorts"/> (despawning excess oldest plorts gently away from players).
        /// </summary>
        static void MaintainIslandEcosystemHygiene()
        {
            if (!CoopCompat.IsIslandSpawnAuthority) return;
            _plortScanBuf.Clear();
            _largoScanBuf.Clear();
            _alivePlortPtrs.Clear();
            float now = Time.time;
            var origin = ClassicIsland.IslandOrigin;
            var player = U.Player;
            Vector3 playerPos = player != null ? player.transform.position : origin;
            bool isCoop = CoopCompat.IsCoopActive;
            int totalIslandSlimes = 0;

            try
            {
                foreach (var ia in Object.FindObjectsOfType<IdentifiableActor>())
                {
                    if (ia == null || ia.identType == null || ia.identType.IsPlayer) continue;
                    var go = ia.gameObject;
                    if (IsDead(go)) continue;
                    var pos = go.transform.position;
                    bool invalidPos = !QuicksilverGlideHelpers.IsFinite(pos);
                    if (!invalidPos && !ClassicIsland.IsOnIsland(pos) && !ClassicIsland.IsInOffshoreZone(pos)) continue;

                    IntPtr ptr = go.Pointer;
                    bool isTracked = _actorPtrs.Contains(ptr);
                    bool held = IsPlayerControlledVac(go);

                    // Slime Sea kill-height cleanup for untracked actors (fallen slimes, largos, foods, plorts)
                    if (!held && !isTracked && (invalidPos || pos.y < origin.y - 1.5f))
                    {
                        _plortFirstSeen.Remove(ptr);
                        SafeDestroyActor(go, "ClassicSlimes.IslandSeaFallthrough", true);
                        _seaFallCleaned++;
                        continue;
                    }
                    if (invalidPos || !ClassicIsland.IsOnIsland(pos)) continue;

                    string name = ia.identType.name ?? "";
                    if (name.IndexOf("Tarr", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        SafeDestroyActor(go, "ClassicSlimes.IslandSanctuaryNoTarr", true);
                        continue;
                    }

                    var sd = ia.identType.TryCast<SlimeDefinition>();
                    if (sd != null)
                    {
                        totalIslandSlimes++;
                        if (sd.IsLargo && !isTracked && !held)
                        {
                            float d2;
                            if (isCoop) { float nd = CoopCompat.DistToNearestPlayer(pos); d2 = nd * nd; }
                            else { float dpx = pos.x - playerPos.x, dpz = pos.z - playerPos.z; d2 = dpx * dpx + dpz * dpz; }
                            _largoScanBuf.Add((go, d2));
                        }
                        continue;
                    }

                    bool isPlort = ia.identType.IsPlort || name.EndsWith("Plort", StringComparison.OrdinalIgnoreCase);
                    if (!isPlort || held) continue;

                    // Immediately clean any plort that tumbled below the shoreline into the Slime Sea
                    if (pos.y < origin.y + 0.8f)
                    {
                        _plortFirstSeen.Remove(ptr);
                        SafeDestroyActor(go, "ClassicSlimes.IslandPlortSeaClean", true);
                        _plortsTrimmed++;
                        continue;
                    }

                    _alivePlortPtrs.Add(ptr);
                    if (!_plortFirstSeen.TryGetValue(ptr, out float seenAt))
                    {
                        seenAt = now;
                        _plortFirstSeen[ptr] = seenAt;
                    }

                    float distSq;
                    if (isCoop) { float nd = CoopCompat.DistToNearestPlayer(pos); distSq = nd * nd; }
                    else { float dpx = pos.x - playerPos.x, dpz = pos.z - playerPos.z; distSq = dpx * dpx + dpz * dpz; }
                    _plortScanBuf.Add(new PlortCandidate
                    {
                        Go = go,
                        Ptr = ptr,
                        SeenAt = seenAt,
                        DistSqToPlayer = distSq,
                    });
                }
            }
            catch { }

            // Cap untracked wild largos so feeding cascades cannot snowball island population across long sessions
            if (_largoScanBuf.Count > MaxWildLargos)
            {
                _largoScanBuf.Sort((a, b) => b.DistSq.CompareTo(a.DistSq));
                int excessLargos = _largoScanBuf.Count - MaxWildLargos;
                for (int i = 0; i < excessLargos; i++)
                {
                    var (lgo, ldistSq) = _largoScanBuf[i];
                    if (IsDead(lgo) || ldistSq < 20f * 20f || IsPlayerControlledVac(lgo)) continue;
                    SafeDestroyActor(lgo, "ClassicSlimes.IslandLargoCap", true);
                    totalIslandSlimes--;
                }
            }
            _lastTotalIslandSlimes = Math.Max(0, totalIslandSlimes);

            // Prune dead/collected/off-island entries from _plortFirstSeen
            if (_plortFirstSeen.Count > _alivePlortPtrs.Count)
            {
                _pruneKeysBuf.Clear();
                foreach (var kv in _plortFirstSeen)
                    if (!_alivePlortPtrs.Contains(kv.Key))
                        _pruneKeysBuf.Add(kv.Key);
                for (int i = 0; i < _pruneKeysBuf.Count; i++)
                    _plortFirstSeen.Remove(_pruneKeysBuf[i]);
            }

            int totalPlorts = _plortScanBuf.Count;
            if (totalPlorts > MaxWildPlorts)
            {
                // Prefer despawning plorts >= 5 m away from Beatrix first, then oldest first, tie-breaking farthest away
                const float nearPlayerSq = 5.0f * 5.0f;
                _plortScanBuf.Sort((a, b) =>
                {
                    int aNear = a.DistSqToPlayer < nearPlayerSq ? 1 : 0;
                    int bNear = b.DistSqToPlayer < nearPlayerSq ? 1 : 0;
                    if (aNear != bNear) return aNear.CompareTo(bNear);
                    int cmpTime = a.SeenAt.CompareTo(b.SeenAt);
                    if (cmpTime != 0) return cmpTime;
                    return b.DistSqToPlayer.CompareTo(a.DistSqToPlayer);
                });

                int excess = totalPlorts - MaxWildPlorts;
                int removed = 0;
                for (int i = 0; i < excess; i++)
                {
                    var cand = _plortScanBuf[i];
                    if (cand.Go == null || IsPlayerControlledVac(cand.Go)) continue;
                    SafeDestroyActor(cand.Go, "ClassicSlimes.IslandPlortCap", true);
                    _plortFirstSeen.Remove(cand.Ptr);
                    _plortsTrimmed++;
                    removed++;
                }
                totalPlorts -= removed;
            }

            _lastWildPlortCount = totalPlorts;
        }

        // ------------------------------------------------------------------ Quicksilver Circuit boost gates

        static void PlayBoostSound(Vector3 pos)
        {
            var cue = ClassicIsland.CueQsBoost;
            if (cue != null) { Snd.PlayThrottled(cue, pos, "islandQsBoost", 0.35f); return; }
            var clip = Res.Clip("island_qs_boost");
            if (clip != null) try { AudioSource.PlayClipAtPoint(clip, pos, 0.85f); } catch { }
        }

        static void UpdateQuicksilverGates(bool localHere)
        {
            if (_gates.Count == 0) return;
            var player = U.Player;
            Vector3 pPos = player != null ? player.transform.position + Vector3.up * 1.0f : Vector3.zero;
            float now = Time.time;

            foreach (var g in _gates)
            {
                Vector3 aperture = g.Pos + Vector3.up * 2.4f;

                // 1. Beatrix running through an energy gate (widened 6.4x5.2 m arch opening)
                if (localHere && player != null && now >= g.PlayerCooldownUntil)
                {
                    if ((pPos - aperture).sqrMagnitude <= 3.45f * 3.45f)
                    {
                        g.PlayerCooldownUntil = now + 2.5f;
                        PlayBoostSound(g.Pos);
                        Fx.Play("FX HyperSlimeCharge", aperture, 1.05f);
                        ClassicIsland.ApplySpeedBoost(3.2f);

                        // Energize nearby Quicksilver slimes so the circuit lights up with Beatrix!
                        foreach (var a in _actors)
                        {
                            if (IsDead(a.Go) || a.Hibernated || a.Tag != "Quicksilver") continue;
                            if ((a.Go.transform.position - g.Pos).sqrMagnitude <= 22f * 22f)
                            {
                                var qsNear = a.Go.GetComponent<QuicksilverSlime>();
                                if (qsNear != null) qsNear.Overcharge(16f);
                            }
                        }
                    }
                }

                // 2. Quicksilver slimes racing through the energy arches
                foreach (var a in _actors)
                {
                    if (IsDead(a.Go) || a.Hibernated || a.Tag != "Quicksilver") continue;
                    if (IsPlayerControlledVac(a.Go)) continue;
                    if (CoopCompat.IsCoopActive && !CoopCompat.IsLocallySimulated(a.Go)) continue;
                    if (g.SlimeCooldown.TryGetValue(a.Ptr, out float cd) && now < cd) continue;
                    if ((a.Go.transform.position - aperture).sqrMagnitude > 4.6f * 4.6f) continue;

                    g.SlimeCooldown[a.Ptr] = now + 4.0f;
                    var qs = a.Go.GetComponent<QuicksilverSlime>();
                    if (qs != null) qs.Overcharge(14f);
                    var rb = a.Go.GetComponent<Rigidbody>();
                    if (rb != null && !rb.isKinematic)
                    {
                        // Steer Quicksilvers cleanly along the circuit centerline tangent (handles S-curves & banked turns)
                        Vector3 boostDir = g.Forward;
                        if (ClassicIsland.TryGetNearestTrackFlow(a.Go.transform.position, out var trackCenter, out var flowTan, 24f))
                        {
                            Vector3 toCenter = trackCenter - a.Go.transform.position;
                            toCenter.y = 0f;
                            if (toCenter.sqrMagnitude > 1f) toCenter = toCenter.normalized * Mathf.Clamp01(toCenter.magnitude / 8f);
                            var blend = flowTan * 0.90f + toCenter * 0.25f;
                            if (blend.sqrMagnitude > 1e-4f) boostDir = blend.normalized;
                        }
                        var curV = rb.linearVelocity;
                        if (!QuicksilverGlideHelpers.IsFinite(curV)) curV = Vector3.zero;
                        float curSpd = new Vector2(curV.x, curV.z).magnitude;
                        float targetSpd = Mathf.Clamp(Mathf.Max(curSpd, 16.5f), 16.5f, 20.5f);
                        var nv = boostDir * targetSpd + Vector3.up * Mathf.Clamp(curV.y, -1.5f, 0.25f);
                        if (QuicksilverGlideHelpers.IsFinite(nv)) rb.linearVelocity = nv;
                    }
                    if (player != null && (pPos - g.Pos).sqrMagnitude < 48f * 48f)
                    {
                        PlayBoostSound(g.Pos);
                        Fx.Play("FX HyperSlimeCharge", aperture, 0.75f);
                    }
                }
            }
        }

        // ------------------------------------------------------------------ Save-clean cleanup

        /// <summary>
        /// Destroys uncaptured wild actors (slimes, grove foods, and loose plorts) inside Classic Island before
        /// GameModelPullHelpers.PullActors serializes the save so zero island actors remain floating over the Slime Sea
        /// if the mod is later removed. Anything Beatrix vacuumed into her Vacpack or carried back to her Ranch is untouched!
        /// </summary>
        public static void CleanupForSave()
        {
            if (CoopCompat.IsCoopClient) return;
            if (_lastSaveCleanFrame == Time.frameCount) return;
            _lastSaveCleanFrame = Time.frameCount;

            try { ClassicIslandGroves.CleanupForSave(); } catch { }
            DestroyTrackedWildActors(true);
            _plortFirstSeen.Clear();
            _lastWildPlortCount = 0;
            _lastTotalIslandSlimes = 0;
        }

        static void DestroyTrackedWildActors(bool includeStrayInsideIsland)
        {
            int removed = 0;
            var destroyed = new HashSet<IntPtr>();

            for (int i = _actors.Count - 1; i >= 0; i--)
            {
                var a = _actors[i];
                if (IsDead(a.Go))
                {
                    _actorPtrs.Remove(a.Ptr);
                    _actors.RemoveAt(i);
                    continue;
                }
                // ALWAYS check off-island/held FIRST even when a.Hibernated is true (protects Beatrix's Conservatory ranch slimes!)
                if (IsHeldOrOffIsland(a.Go))
                {
                    _actorPtrs.Remove(a.Ptr);
                    _actors.RemoveAt(i);
                    if (a.Hibernated) SetActorHibernated(a, false);
                    RestoreNativeHibernation(a.Go);
                    continue;
                }
                // Protect active-sector rare Radiant classic slimes on background autosave so Beatrix never sees a visible Radiant vanish!
                // Far-end hibernated wild Radiants are still cleaned so they are never exported to the Conservatory pad.
                if (includeStrayInsideIsland && !a.Hibernated)
                {
                    bool isRad = false;
                    try { var sr = a.Go.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant>(); isRad = U.Alive(sr) && sr.IsRadiant; } catch { }
                    if (isRad) continue;
                }
                _actorPtrs.Remove(a.Ptr);
                _actors.RemoveAt(i);
                destroyed.Add(a.Go.Pointer);
                SafeDestroyActor(a.Go, "ClassicSlimes.IslandSaveClean", true);
                removed++;
            }

            if (includeStrayInsideIsland && ClassicIsland.Built)
            {
                try
                {
                    var sc = SceneContext.Instance;
                    var gm = sc != null ? sc.GameModel : null;
                    var liveModels = gm != null ? gm.AllActors() : null;

                    // Only clean stray wild plorts and stray non-radiant classic-only wild largos inside the island.
                    // Never destroy player-brought pure classic slimes, vanilla-classic largos, hens, toys, resources, or any Radiant slime!
                    foreach (var ia in Object.FindObjectsOfType<IdentifiableActor>(true))
                    {
                        if (!U.Alive(ia) || !U.Alive(ia.identType) || ia.identType.IsPlayer) continue;
                        var go = ia.gameObject;
                        if (IsDead(go) || !go.scene.IsValid()) continue;
                        if (IsHeldOrOffIsland(go)) continue;
                        if (destroyed.Contains(go.Pointer)) continue;
                        bool isWildPlort = ia.identType.IsPlort;
                        bool isUntrackedWildClassicLargo = false;
                        if (!isWildPlort)
                        {
                            var sd = ia.identType.TryCast<SlimeDefinition>();
                            if (U.Alive(sd) && IsWildClassicOnlyLargo(sd))
                            {
                                bool isRad = false;
                                try { var sr = go.GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant>(); isRad = U.Alive(sr) && sr.IsRadiant; } catch { }
                                isUntrackedWildClassicLargo = !isRad;
                            }
                        }
                        if (!isWildPlort && !isUntrackedWildClassicLargo) continue;
                        // Skip actors already removed from GameModel earlier this frame (e.g. by ClassicIslandGroves.CleanupForSave)
                        if (liveModels != null && ia._model != null && !liveModels.ContainsKey(ia._model.actorId))
                            continue;
                        destroyed.Add(go.Pointer);
                        SafeDestroyActor(go, "ClassicSlimes.IslandSaveClean", true);
                        removed++;
                    }
                }
                catch { }
            }

            if (removed > 0 && Diag.Enabled)
                ClassicSlimesMod.Log.Msg($"[island] save-clean destroyed {removed} wild island actors");
        }

        /// <summary>
        /// Post-PullActors save-safety net (B-03): if any actor remains on Classic Island when autosave fires
        /// (e.g. Beatrix's held/dropped items or an active Radiant slime), rewrite ONLY its serialized ActorDataV04
        /// position to Beatrix's safe Conservatory Portal pad (strictly scoped to ConservatoryFields's SceneGroup)
        /// while recording its island local position in UserData/ClassicSlimes/island_actors_state.json so reloading
        /// with the mod restores it back onto Classic Island without disturbing uninstall safety.
        /// </summary>
        static SceneGroup _cachedHostSceneGroup;

        const string IslandActorsFileName = "island_actors_state.json";
        const int IslandActorsSchemaVersion = 1;
        sealed class RelocatedActorEntry
        {
            public long ActorId;
            public float LocalX, LocalY, LocalZ;
        }
        static readonly Dictionary<string, List<RelocatedActorEntry>> _relocatedBySave = new(StringComparer.OrdinalIgnoreCase);
        static bool _relocatedFileLoaded;
        static bool _relocatedIoFailed;
        static string _relocatedRestoredForSave = "";

        static string IslandActorsFilePath => Path.Combine(Diag.Dir, IslandActorsFileName);

        static void LoadRelocatedActorsFile(bool forceReload)
        {
            if (_relocatedFileLoaded && !forceReload) return;
            _relocatedFileLoaded = true;
            _relocatedIoFailed = false;
            _relocatedBySave.Clear();
            try
            {
                string path = IslandActorsFilePath;
                if (!File.Exists(path)) return;
                string json = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return;
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (!root.TryGetProperty("saves", out var savesEl) || savesEl.ValueKind != JsonValueKind.Object) return;
                foreach (var prop in savesEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                    var list = new List<RelocatedActorEntry>();
                    foreach (var el in prop.Value.EnumerateArray())
                    {
                        if (el.ValueKind != JsonValueKind.Object) continue;
                        if (!el.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out long aid)) continue;
                        float lx = el.TryGetProperty("lx", out var lxEl) && lxEl.TryGetSingle(out float v1) ? v1 : 0f;
                        float ly = el.TryGetProperty("ly", out var lyEl) && lyEl.TryGetSingle(out float v2) ? v2 : 0f;
                        float lz = el.TryGetProperty("lz", out var lzEl) && lzEl.TryGetSingle(out float v3) ? v3 : 0f;
                        list.Add(new RelocatedActorEntry { ActorId = aid, LocalX = lx, LocalY = ly, LocalZ = lz });
                    }
                    if (list.Count > 0)
                        _relocatedBySave[prop.Name] = list;
                }
            }
            catch (Exception e)
            {
                _relocatedIoFailed = true;
                ClassicSlimesMod.Log.Warning("[island] island_actors_state load failed: " + e.Message);
            }
        }

        static void SaveRelocatedActorsFile()
        {
            if (_relocatedIoFailed) return;
            try
            {
                Directory.CreateDirectory(Diag.Dir);
                var ic = CultureInfo.InvariantCulture;
                var sb = new StringBuilder(1024);
                sb.Append("{\"version\":").Append(IslandActorsSchemaVersion).Append(",\"saves\":{");
                bool firstSave = true;
                foreach (var kv in _relocatedBySave)
                {
                    if (kv.Value == null || kv.Value.Count == 0) continue;
                    if (!firstSave) sb.Append(',');
                    firstSave = false;
                    sb.Append('"').Append(kv.Key.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\":[");
                    for (int i = 0; i < kv.Value.Count; i++)
                    {
                        var e = kv.Value[i];
                        if (i > 0) sb.Append(',');
                        sb.Append("{\"id\":").Append(e.ActorId)
                          .Append(",\"lx\":").Append(e.LocalX.ToString("0.###", ic))
                          .Append(",\"ly\":").Append(e.LocalY.ToString("0.###", ic))
                          .Append(",\"lz\":").Append(e.LocalZ.ToString("0.###", ic)).Append('}');
                    }
                    sb.Append(']');
                }
                sb.Append("}}");
                string path = IslandActorsFilePath;
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log.Warning("[island] island_actors_state save failed: " + e.Message);
            }
        }

        static bool IsWildClassicOnlyLargo(SlimeDefinition sd)
        {
            if (!U.Alive(sd) || !sd.IsLargo || sd.BaseSlimes == null || sd.BaseSlimes.Length == 0) return false;
            for (int i = 0; i < sd.BaseSlimes.Length; i++)
            {
                var b = sd.BaseSlimes[i];
                if (!U.Alive(b)) return false;
                bool isClassic = false;
                foreach (var s in SlimeFactory.Specs)
                {
                    if (s != null && U.Alive(s.Def) && s.Def.Pointer == b.Pointer) { isClassic = true; break; }
                }
                if (!isClassic) return false;
            }
            return true;
        }

        static int ResolveHostSceneGroupPersistenceId(ISaveReferenceTranslation saveReferenceTranslation)
        {
            int TryId(SceneGroup sg)
            {
                if (!U.Alive(sg)) return -1;
                if (!string.Equals(sg.name, ClassicIsland.HostSceneGroup, StringComparison.OrdinalIgnoreCase)) return -1;
                try
                {
                    int id = saveReferenceTranslation.GetPersistenceId(sg);
                    if (id >= 0) { _cachedHostSceneGroup = sg; return id; }
                }
                catch { }
                return -1;
            }

            try
            {
                var loader = SystemContext.Instance != null ? SystemContext.Instance.SceneLoader : null;
                var cur = loader != null ? loader.CurrentSceneGroup : null;
                int id = TryId(cur);
                if (id >= 0) return id;
            }
            catch { }

            if (U.Alive(_cachedHostSceneGroup))
            {
                int id = TryId(_cachedHostSceneGroup);
                if (id >= 0) return id;
            }

            try
            {
                foreach (var sg in Resources.FindObjectsOfTypeAll<SceneGroup>())
                {
                    int id = TryId(sg);
                    if (id >= 0) return id;
                }
            }
            catch { }

            return -1;
        }

        internal static void RelocateSavedIslandActors(Il2CppSystem.Collections.Generic.List<ActorDataV04> actors, ISaveReferenceTranslation saveReferenceTranslation)
        {
            try
            {
                if (CoopCompat.IsCoopClient || !ClassicIsland.IsIslandEnabled || actors == null || actors.Count == 0 || saveReferenceTranslation == null) return;

                int hostGroupId = ResolveHostSceneGroupPersistenceId(saveReferenceTranslation);
                if (hostGroupId < 0) return;

                var fwd = Quaternion.Euler(0f, ClassicIsland.SafeConservatoryReturnYaw, 0f) * Vector3.forward;
                var safeBase = ClassicIsland.SafeConservatoryReturnPos + fwd * 1.3f + Vector3.up * 0.55f;

                List<RelocatedActorEntry> entries = null;
                int relocated = 0;
                for (int i = 0; i < actors.Count; i++)
                {
                    var ad = actors[i];
                    if (ad == null || ad.Pos == null || ad.SceneGroup != hostGroupId) continue;
                    Vector3 origPos = ad.Pos.Value;
                    if (!ClassicIsland.IsInOffshoreZone(origPos)) continue;

                    Vector3 lp = origPos - ClassicIsland.IslandOrigin;
                    entries ??= new List<RelocatedActorEntry>();
                    entries.Add(new RelocatedActorEntry { ActorId = ad.ActorId, LocalX = lp.x, LocalY = lp.y, LocalZ = lp.z });

                    float ox = ((relocated % 3) - 1) * 0.30f;
                    float oz = (relocated / 3) * 0.30f;
                    ad.Pos.Value = safeBase + new Vector3(ox, 0f, oz);
                    relocated++;
                }

                string saveKey = ClassicRadiantSidecar.GetActiveSaveKey();
                if (!string.IsNullOrEmpty(saveKey))
                {
                    LoadRelocatedActorsFile(false);
                    if (!_relocatedIoFailed)
                    {
                        if (entries != null && entries.Count > 0)
                        {
                            _relocatedBySave[saveKey] = entries;
                            _relocatedRestoredForSave = saveKey;
                            SaveRelocatedActorsFile();
                        }
                        else if (ClassicIsland.Built
                            && string.Equals(_relocatedRestoredForSave, saveKey, StringComparison.OrdinalIgnoreCase)
                            && _relocatedBySave.Remove(saveKey))
                        {
                            SaveRelocatedActorsFile();
                        }
                    }
                }

                if (relocated > 0)
                    ClassicSlimesMod.Log.Msg($"[island] save-safety: relocated {relocated} island actor(s) to Conservatory portal pad");
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log.Warning("[island] PullActors held-relocate: " + e.Message);
            }
        }

        internal static void RestoreRelocatedIslandActors()
        {
            try
            {
                if (CoopCompat.IsCoopClient || !ClassicIsland.IsIslandEnabled || !ClassicIsland.Built) return;
                string saveKey = ClassicRadiantSidecar.GetActiveSaveKey();
                if (string.IsNullOrEmpty(saveKey) || string.Equals(_relocatedRestoredForSave, saveKey, StringComparison.OrdinalIgnoreCase))
                    return;

                LoadRelocatedActorsFile(true);
                _relocatedRestoredForSave = saveKey;
                if (!_relocatedBySave.TryGetValue(saveKey, out var entries) || entries == null || entries.Count == 0)
                    return;

                var sc = SceneContext.Instance;
                var gm = sc != null ? sc.GameModel : null;
                var allActors = gm != null ? gm.AllActors() : null;
                if (allActors == null) return;

                var fwd = Quaternion.Euler(0f, ClassicIsland.SafeConservatoryReturnYaw, 0f) * Vector3.forward;
                var safeBase = ClassicIsland.SafeConservatoryReturnPos + fwd * 1.3f + Vector3.up * 0.55f;

                int restored = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    var aid = new ActorId(e.ActorId);
                    if (!allActors.TryGetValue(aid, out var model) || model == null) continue;
                    // Only restore actors still sitting near the Conservatory portal pad (not moved elsewhere in vanilla)
                    Vector3 curPos = U.Alive(model.Transform) ? model.Transform.position : model.lastPosition;
                    if ((curPos - safeBase).sqrMagnitude > 10f * 10f) continue;

                    Vector3 targetPos = ClassicIsland.IslandOrigin + new Vector3(e.LocalX, e.LocalY, e.LocalZ);
                    if (!ClassicIsland.IsInOffshoreZone(targetPos)) continue;
                    if (U.Alive(ClassicIsland.TerrainCollider))
                    {
                        var ray = new Ray(new Vector3(targetPos.x, targetPos.y + 40f, targetPos.z), Vector3.down);
                        if (ClassicIsland.TerrainCollider.Raycast(ray, out var thit, 120f))
                            targetPos.y = Mathf.Max(targetPos.y, thit.point.y + 0.35f);
                    }

                    model.lastPosition = targetPos;
                    var tr = model.Transform;
                    if (U.Alive(tr))
                    {
                        var go = tr.gameObject;
                        var rm = go.GetComponent<RegionMember>();
                        if (U.Alive(rm) && rm._hibernating)
                        {
                            try { rm.Unhibernate(); } catch { }
                            if (!go.activeSelf) go.SetActive(true);
                        }
                        tr.position = targetPos;
                        var rb = tr.GetComponent<Rigidbody>();
                        if (U.Alive(rb))
                        {
                            rb.position = targetPos;
                            if (!rb.isKinematic)
                            {
                                rb.linearVelocity = Vector3.zero;
                                rb.angularVelocity = Vector3.zero;
                            }
                        }
                        if (U.Alive(rm))
                        {
                            try
                            {
                                rm.UpdateRegionMembership(true, new Vector4(targetPos.x, targetPos.y, targetPos.z, 0f));
                                if (rm._hibernating) rm.Unhibernate();
                            }
                            catch { }
                            if (!go.activeSelf) go.SetActive(true);
                        }
                        RefreshSquashWobbleRenderers(go);
                    }
                    restored++;
                }

                if (restored > 0)
                    ClassicSlimesMod.Log.Msg($"[island] save-resume: restored {restored} island actor(s) back onto Classic Island");
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log.Warning("[island] RestoreRelocatedIslandActors: " + e.Message);
            }
        }

        static void RefreshSquashWobbleRenderers(GameObject go, bool clearAndRescan = false)
        {
            if (go == null) return;
            try
            {
                var sws = go.GetComponentsInChildren<SquashWobbleViaShader>(true);
                if (sws == null) return;
                for (int i = 0; i < sws.Length; i++)
                {
                    var sw = sws[i];
                    if (sw == null) continue;
                    try
                    {
                        bool needsConfirm = clearAndRescan;
                        var list = sw.renderers;
                        if (list == null)
                        {
                            needsConfirm = true;
                        }
                        else if (clearAndRescan)
                        {
                            list.Clear();
                        }
                        else
                        {
                            for (int j = list.Count - 1; j >= 0; j--)
                            {
                                var r = list[j];
                                if (!U.Alive(r))
                                {
                                    list.RemoveAt(j);
                                    needsConfirm = true;
                                }
                            }
                            if (list.Count == 0) needsConfirm = true;
                        }

                        if (needsConfirm)
                        {
                            sw.ConfirmRenderers();
                            list = sw.renderers;
                            if (list != null)
                            {
                                for (int j = list.Count - 1; j >= 0; j--)
                                {
                                    var r = list[j];
                                    if (!U.Alive(r)) list.RemoveAt(j);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        static void SafeDestroyActor(GameObject go, string source, bool okIfNonActor)
        {
            if (IsDead(go)) return;
            if (CoopCompat.IsHeldByRemotePlayer(go)) return;
            // Release SquashWobbleViaShader slots BEFORE DestroyActor/SetActive(false) to guarantee 0 LateUpdate NREs
            try
            {
                var sws = go.GetComponentsInChildren<SquashWobbleViaShader>(true);
                if (sws != null)
                {
                    for (int i = 0; i < sws.Length; i++)
                    {
                        var sw = sws[i];
                        if (sw == null) continue;
                        try
                        {
                            var list = sw.renderers;
                            if (list != null)
                            {
                                for (int j = list.Count - 1; j >= 0; j--)
                                {
                                    var r = list[j];
                                    if (!U.Alive(r)) list.RemoveAt(j);
                                }
                            }
                            sw.ClearGlobalArrayIndex();
                            sw.enabled = false;
                        }
                        catch { }
                    }
                }
            }
            catch { }
            ClearTrails(go);
            try { CoopCompat.DestroySharedActor(go, source, okIfNonActor); }
            catch { try { Object.Destroy(go); } catch { } }
            try { if (go != null) go.SetActive(false); } catch { }
        }

        static bool IsHeldOrOffIsland(GameObject go)
        {
            if (IsDead(go)) return true;
            if (CoopCompat.IsHeldByRemotePlayer(go)) return true;
            try
            {
                var vac = go.GetComponent<Vacuumable>();
                if (vac != null && (vac.IsHeld() || vac.IsCaptive() || vac.IsLaunched() || vac.Pending)) return true;
            }
            catch { }
            return !ClassicIsland.IsOnIsland(go.transform.position);
        }

        // ------------------------------------------------------------------ diagnostics

        public static string Summary()
        {
            PruneDeadOrCaptured();
            var counts = new SortedDictionary<string, int>();
            int radiant = 0, activeSlimes = 0, sleepSlimes = 0;
            for (int i = 0; i < _actors.Count; i++)
            {
                var a = _actors[i];
                if (a.Go == null) continue;
                counts[a.Tag] = counts.TryGetValue(a.Tag, out int c) ? c + 1 : 1;
                bool isFood = a.Tag != null && a.Tag.StartsWith("food:", StringComparison.Ordinal);
                if (!isFood)
                {
                    if (a.Hibernated) sleepSlimes++; else activeSlimes++;
                    var sr = a.Go.GetComponent<SlimeRadiant>();
                    if (sr != null && sr.IsRadiant) radiant++;
                }
            }
            return $"actors={_actors.Count}(rad={radiant},slimes={activeSlimes}act/{sleepSlimes}slp,plorts={_lastWildPlortCount}/{MaxWildPlorts}[-{_plortsTrimmed}]) [" + string.Join(", ", counts.Select(kv => $"{kv.Key}x{kv.Value}")) + $"] {ClassicIslandGroves.SummaryFragment()} gates={_gates.Count} pop={_populatedOnce}";
        }

        public static string FoodCheckReport() => ClassicIslandGroves.FoodCheckReport();

        public static string GroundedReport()
        {
            int qsTot = 0, qsGnd = 0, glTot = 0, glGnd = 0, othTot = 0, othGnd = 0;
            for (int i = 0; i < _actors.Count; i++)
            {
                var a = _actors[i];
                if (a.Go == null || a.Hibernated || (a.Tag != null && a.Tag.StartsWith("food:", StringComparison.Ordinal))) continue;
                bool gnd = U.Grounded(a.Go.transform, Mathf.Max(0.3f, a.Go.transform.lossyScale.x));
                if (a.Tag == "Quicksilver") { qsTot++; if (gnd) qsGnd++; }
                else if (a.Tag == "Glitch") { glTot++; if (gnd) glGnd++; }
                else { othTot++; if (gnd) othGnd++; }
            }
            return $"grounded qs={qsGnd}/{qsTot} glitch={glGnd}/{glTot} other={othGnd}/{othTot} rescued={_rescueCount}(qs={_qsRescueCount})";
        }
    }

    [HarmonyPatch(typeof(GameModelPullHelpers), nameof(GameModelPullHelpers.PullActors))]
    static class PullActorsIslandHeldRelocatePatch
    {
        static void Postfix(Il2CppSystem.Collections.Generic.List<ActorDataV04> actors, ISaveReferenceTranslation saveReferenceTranslation)
        {
            ClassicIslandSpawns.RelocateSavedIslandActors(actors, saveReferenceTranslation);
        }
    }
}
