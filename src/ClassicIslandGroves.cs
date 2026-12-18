using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CottonLibrary;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Regions;
using Il2CppMonomiPark.SlimeRancher.Slime;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// Authentic SR2 wild food groves for Classic Island:
    /// - Preserves real native SR2 tree &amp; soil-mound visuals (harvesting genuine SpawnJoint offsets before stripping).
    /// - Holds ripe veggies upright in collider-free dirt mounds and ripe fruits hanging on tree branches using
    ///   dynamic zero-gravity soft sockets (rb.isKinematic = false) that eliminate downhill rolling on slopes
    ///   while releasing instantaneously to Beatrix's Vacpack suction (0-frame detach + vanilla ReleaseCue pop).
    /// - Drives smooth 35-50 s natural regrowth with 2.5 s 0.15 -&gt; 1.0 scale-up animations.
    /// - Drives Quantum Phase Lemon Tree crowns (3 harvestable hanging Phase Lemons + 2 shimmering phasing lemons
    ///   that drop a bonus shower of 2 ripe Phase Lemons when Beatrix shoots a PogoFruit or CuberryFruit into the crown).
    /// - Uses ZERO custom IL2CPP MonoBehaviours (100% static Tick-driven, IL2CPP-crash-proof &amp; save-clean).
    /// </summary>
    public static class ClassicIslandGroves
    {
        public sealed class FoodGrove
        {
            public string Id;
            public string FoodIdent;
            public string Biome;
            public Vector3 WorldPos;
            public bool IsPhaseLemonTree;
            public bool IsTree;
            public readonly List<Vector3> SpawnPoints = new();
        }

        enum SocketState
        {
            Empty,
            Growing,
            Socketed
        }

        sealed class FoodSocket
        {
            public string FoodIdent;
            public bool IsTreeSocket;
            public Vector3 WorldPos;
            public float GroundY;
            public float SlopeClear;
            public Quaternion RestRot;
            public SocketState State;
            public GameObject Actor;
            public IntPtr ActorPtr;
            public Rigidbody Rb;
            public Vacuumable Vac;
            public ResourceCycle Rc;
            public Vector3 DefaultScale = Vector3.one;
            public float OrigDrag = 0.2f;
            public float OrigAngDrag = 0.05f;
            public float RegrowAt;
            public float GrowStart;
            public float GrowDuration = 2.5f;
            public float SpawnGraceUntil;
            public float NextFreshRefresh;
            public bool HeightCalibrated;
            public bool NeedsImmediateRepop;
        }

        sealed class PhasingVisualSlot
        {
            public Vector3 WorldPos;
            public GameObject Root;
            public MeshRenderer SolidRenderer;
            public GameObject HoloObj;
            public float BaseScale = 0.25f;
            public float NextFlicker;
            public bool SolidOn;
        }

        sealed class GroveRuntime
        {
            public FoodGrove Info;
            public GameObject Host;
            public Collider[] TreeColliders;
            public Vector3 CrownCenter;
            public float CanopyHeight;
            public int RealJointsUsed;
            public float NextTick;
            public float NextSlimeCheck;
            public float PhaseCooldownUntil;
            public float PhaseRechargeUntil;
            public readonly List<FoodSocket> Sockets = new();
            public readonly List<PhasingVisualSlot> PhasingSlots = new();
        }

        sealed class LooseFoodEntry
        {
            public GameObject Go;
            public IntPtr Ptr;
            public string FoodIdent;
            public float DetachedAt;
            public GroveRuntime SourceTree;
            public bool RestoreTreeCol;
        }

        sealed class GrowerTemplate
        {
            public GameObject Prefab;
            public string SourceDefName;
            public float MinY;
            public float MaxY;
            public readonly List<(Vector3 pos, Quaternion rot)> JointLocals = new();
        }

        public static readonly List<FoodGrove> Groves = new();
        public static List<FoodGrove> FoodGroves => Groves;
        public static int GroveCount => Groves.Count;
        public static int PhaseCrownSwaps { get; private set; }

        const float NearDist = 28f;
        const float MidDist = 70f;
        const float RegrowMinSec = 35f;
        const float RegrowMaxSec = 50f;
        const float GrowAnimSec = 2.5f;
        const float DetachVelSq = 0.35f;
        const float DetachSoilVelSq = 1.20f;
        const float DetachDispSq = 0.28f * 0.28f;
        const float DetachSoilDispSq = 0.30f * 0.30f;
        const float SpawnGraceSec = 1.60f;
        const float RestingLinearDamping = 2.4f;
        const float RestingAngularDamping = 4.5f;
        const float PhaseRechargeSec = 14f;
        const int MaxLooseFoods = 40;

        static readonly List<GroveRuntime> _runtimes = new();
        static readonly List<LooseFoodEntry> _loose = new();
        static readonly HashSet<IntPtr> _socketedPtrs = new();
        static readonly HashSet<IntPtr> _managedPtrs = new();
        static readonly Dictionary<IntPtr, float> _recentConsumedFruits = new();
        static readonly Dictionary<string, GrowerTemplate> _templates = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, IdentifiableType> _foodIdentCache = new(StringComparer.OrdinalIgnoreCase);

        static readonly List<(GameObject go, float expireAt)> _tempBursts = new();
        static GameObject _templateHolder;
        static Material _phaseHoloMat;
        static Material _phaseBurstMat;
        static Material _lemonSolidMat;
        static SECTR_AudioCue _fallbackPopCue;
        static bool _fallbackPopLookedUp;
        static int _crownFruitMask = -1;
        static int _lastTickFrame = -1;
        static float _nextLooseCheck;
        static float _holoJump;
        static Vector2 _holoOfs;
        static bool _populated;

        static MelonLogger.Instance Log => ClassicSlimesMod.Log;

        /// <summary>Zero custom IL2CPP MonoBehaviours required; kept for lifecycle symmetry.</summary>
        public static void Register() { }

        public static bool IsManagedFood(IntPtr ptr) => ptr != IntPtr.Zero && _managedPtrs.Contains(ptr);

        public static void Clear()
        {
            DestroyAllManagedActors(preserveCooldowns: false);
            Groves.Clear();
            _runtimes.Clear();
            _loose.Clear();
            _socketedPtrs.Clear();
            _managedPtrs.Clear();
            _recentConsumedFruits.Clear();
            for (int i = _tempBursts.Count - 1; i >= 0; i--)
                if (_tempBursts[i].go != null) try { Object.Destroy(_tempBursts[i].go); } catch { }
            _tempBursts.Clear();
            _foodIdentCache.Clear();
            _fallbackPopCue = null;
            _fallbackPopLookedUp = false;
            _populated = false;
            _lastTickFrame = -1;
            _nextLooseCheck = 0f;
            PhaseCrownSwaps = 0;
        }

        // ------------------------------------------------------------------ build groves & harvest templates

        public static void Build(Transform parent)
        {
            Clear();
            if (parent == null) return;

            Transform container = parent;
            if (!string.Equals(parent.name, "FoodGroves", StringComparison.OrdinalIgnoreCase))
            {
                var go = new GameObject("FoodGroves");
                go.layer = 0;
                go.transform.SetParent(parent, false);
                container = go.transform;
            }

            var lemonSpots = new List<ClassicIsland.SpotEntry>();
            var placedLocals = new List<Vector3>();

            foreach (var sp in ClassicIsland.ManifestFoods)
            {
                string foodIdent = ResolveFoodIdent(sp.Kind, sp.Biome);
                if (string.IsNullOrEmpty(foodIdent)) continue;
                bool isLemon = string.Equals(foodIdent, "LemonFruit", StringComparison.OrdinalIgnoreCase);
                bool isTree = isLemon
                    || string.Equals(foodIdent, "PogoFruit", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(foodIdent, "CuberryFruit", StringComparison.OrdinalIgnoreCase);
                if (isLemon) lemonSpots.Add(sp);
                BuildSingleGrove(container, sp, foodIdent, isLemon, isTree);
                placedLocals.Add(sp.LocalPos);
            }

            // Place 4 companion PogoFruit / CuberryFruit trees right beside Quantum Ruins Phase Lemon trees
            // so Beatrix always has real hanging non-lemon fruit nearby to shoot into Phase Lemon crowns!
            if (lemonSpots.Count > 0)
            {
                string[] compIdents = { "PogoFruit", "CuberryFruit", "PogoFruit", "CuberryFruit" };
                int added = 0;
                for (int i = 0; i < lemonSpots.Count && added < compIdents.Length; i++)
                {
                    int idx = (i * Math.Max(1, lemonSpots.Count / compIdents.Length)) % lemonSpots.Count;
                    var lp = lemonSpots[idx];
                    bool placed = false;
                    float[] angOffsets = { 55f, -65f, 135f, -140f, 15f, 175f };
                    float[] radii = { 8.2f, 9.8f, 7.2f };
                    foreach (float rad in radii)
                    {
                        for (int a = 0; a < angOffsets.Length && !placed; a++)
                        {
                            float ang = lp.Yaw + angOffsets[(a + added) % angOffsets.Length];
                            Vector3 ofs = Quaternion.Euler(0f, ang, 0f) * new Vector3(rad, 0f, 0f);
                            Vector3 candLocal = lp.LocalPos + ofs;
                            if (!IsValidGroveSpot(candLocal, placedLocals, 5.8f, 0.84f)) continue;
                            var compSpot = new ClassicIsland.SpotEntry
                            {
                                Id = $"companion_{compIdents[added]}_{added + 1}",
                                Kind = compIdents[added],
                                Biome = "quantum",
                                LocalPos = candLocal,
                                Yaw = (ang + 120f) % 360f,
                                Scale = 1f,
                            };
                            BuildSingleGrove(container, compSpot, compIdents[added], false, true);
                            placedLocals.Add(candLocal);
                            added++;
                            placed = true;
                        }
                        if (placed) break;
                    }
                }
            }

            // Place 3 wild CarrotVeggie accent beds on scenic flat meadows (Arrival Cove / Crossroads / Mosaic rim)
            PlaceWildCarrotAccents(container, placedLocals);

            int soilSockets = 0, branchSockets = 0, phasingVisuals = 0;
            foreach (var r in _runtimes)
            {
                foreach (var s in r.Sockets)
                {
                    if (s.IsTreeSocket) branchSockets++;
                    else soilSockets++;
                }
                phasingVisuals += r.PhasingSlots.Count;
            }
            Log.Msg($"[island-groves] built groves={Groves.Count} sockets={soilSockets + branchSockets} (soil={soilSockets}, branch={branchSockets}, phaseVisuals={phasingVisuals})");
        }

        static void PlaceWildCarrotAccents(Transform container, List<Vector3> placedLocals)
        {
            // Candidate flat meadow clearings outside roads & plazas (scaled automatically for XL vs legacy manifest)
            float s = ClassicIsland.WorldRadius >= 200f ? 1f : 0.35f;
            var seeds = new (string Id, string Biome, Vector3 Local, float Yaw)[]
            {
                ("wild_carrot_cove_1", "cove", new Vector3(-24f * s, 8f, -172f * s), 35f),
                ("wild_carrot_crossroads_2", "rad", new Vector3(-46f * s, 12f, -92f * s), 145f),
                ("wild_carrot_mosaic_3", "mosaic", new Vector3(44f * s, 26f, 24f * s), 250f),
            };

            int added = 0;
            foreach (var seed in seeds)
            {
                bool placed = false;
                for (int ring = 0; ring < 4 && !placed; ring++)
                {
                    int steps = ring == 0 ? 1 : 8;
                    float dist = ring * 6.5f;
                    for (int k = 0; k < steps && !placed; k++)
                    {
                        float ang = k * (360f / steps) * Mathf.Deg2Rad;
                        Vector3 cand = seed.Local + new Vector3(Mathf.Cos(ang) * dist, 0f, Mathf.Sin(ang) * dist);
                        if (!IsValidGroveSpot(cand, placedLocals, 7.5f, 0.88f)) continue;
                        var sp = new ClassicIsland.SpotEntry
                        {
                            Id = seed.Id,
                            Kind = "CarrotVeggie",
                            Biome = seed.Biome,
                            LocalPos = cand,
                            Yaw = seed.Yaw,
                            Scale = 1f,
                        };
                        BuildSingleGrove(container, sp, "CarrotVeggie", false, false);
                        placedLocals.Add(cand);
                        added++;
                        placed = true;
                    }
                }
            }
            if (added > 0 && Diag.Enabled)
                Log.Msg($"[island-groves] placed {added} wild CarrotVeggie accent beds");
        }

        static bool IsValidGroveSpot(Vector3 candLocal, List<Vector3> existing, float minClearance, float minNormalY)
        {
            if (ClassicIsland.IsNearRoadOrPlaza(candLocal, 4.2f, 7.2f)) return false;
            if (!ClassicIsland.SampleIslandGround(candLocal, out var hit, out var nrm)) return false;
            if (hit.y < ClassicIsland.IslandOrigin.y + 1.8f || nrm.y < minNormalY) return false;

            // Keep clear of physical Map Nodes and placed landmarks (arches, monoliths, crystal bases, wayposts, QS gates)
            for (int m = 0; m < ClassicIsland.ManifestMapNodes.Count; m++)
            {
                var mn = ClassicIsland.ManifestMapNodes[m].LocalPos;
                float dx = candLocal.x - mn.x, dz = candLocal.z - mn.z;
                if (dx * dx + dz * dz < 5.8f * 5.8f) return false;
            }
            for (int l = 0; l < ClassicIslandProps.PlacedLandmarkFootprints.Count; l++)
            {
                var lm = ClassicIslandProps.PlacedLandmarkFootprints[l];
                float md = lm.rad + 2.6f;
                float dx = candLocal.x - lm.pos.x, dz = candLocal.z - lm.pos.y;
                if (dx * dx + dz * dz < md * md) return false;
            }

            // 8-point footprint flatness check so companion fruit trees & wild veggie beds never overhang steep slopes
            for (int k = 0; k < 8; k++)
            {
                float a = k * 45f * Mathf.Deg2Rad;
                var probe = new Vector3(candLocal.x + Mathf.Cos(a) * 1.45f, candLocal.y, candLocal.z + Mathf.Sin(a) * 1.45f);
                if (!ClassicIsland.SampleIslandGround(probe, out var ph, out _)) return false;
                if (ph.y < ClassicIsland.IslandOrigin.y + 1.6f) return false;
                if (hit.y - ph.y > 0.28f || ph.y - hit.y > 0.36f) return false;
            }

            float min2 = minClearance * minClearance;
            foreach (var ex in existing)
            {
                float dx = candLocal.x - ex.x;
                float dz = candLocal.z - ex.z;
                if (dx * dx + dz * dz < min2) return false;
            }
            return true;
        }

        static void BuildSingleGrove(Transform parent, ClassicIsland.SpotEntry sp, string foodIdent, bool isLemon, bool isTree)
        {
            Vector3 pos = ClassicIsland.IslandOrigin + sp.LocalPos;
            Vector3 avgNrm = Vector3.up;
            float minGY = pos.y;
            float maxGY = pos.y;
            if (ClassicIsland.SampleIslandGround(sp.LocalPos, out var hit, out var nrm))
            {
                pos = hit;
                minGY = hit.y;
                maxGY = hit.y;
                Vector3 nrmSum = nrm;
                float footR = isTree ? 0.90f : 1.65f;
                for (int k = 0; k < 8; k++)
                {
                    float a = k * 45f * Mathf.Deg2Rad;
                    var probe = new Vector3(sp.LocalPos.x + Mathf.Cos(a) * footR, sp.LocalPos.y, sp.LocalPos.z + Mathf.Sin(a) * footR);
                    if (ClassicIsland.SampleIslandGround(probe, out var ph, out var pn))
                    {
                        if (ph.y < minGY) minGY = ph.y;
                        if (ph.y > maxGY) maxGY = ph.y;
                        nrmSum += pn;
                    }
                }
                avgNrm = nrmSum.sqrMagnitude > 1e-4f ? nrmSum.normalized : nrm;
            }

            var tpl = GetGrowerTemplate(foodIdent, isTree);
            if (tpl == null && isTree) tpl = GetGrowerTemplate("PogoFruit", true);
            if (tpl == null && !isTree) tpl = GetGrowerTemplate("CarrotVeggie", false);

            var grove = new FoodGrove
            {
                Id = string.IsNullOrEmpty(sp.Id) ? $"FoodGrove_{foodIdent}_{Groves.Count + 1}" : sp.Id,
                FoodIdent = foodIdent,
                Biome = sp.Biome,
                WorldPos = pos,
                IsPhaseLemonTree = isLemon,
                IsTree = isTree,
            };

            var host = new GameObject(grove.Id);
            host.layer = 0;
            host.transform.SetParent(parent, false);

            float minY = tpl != null ? tpl.MinY : 0f;
            float maxY = tpl != null ? tpl.MaxY : (isTree ? 3.2f : 0.45f);
            float drop = Mathf.Max(0f, pos.y - minGY);
            Quaternion hostRot;
            float sink;
            float hostScale = 1f;
            if (isTree)
            {
                // Trees grow strictly upright (0 deg tilt); seat root base below minGY across the full 0.90 m collar so ZERO trunk hovers!
                hostRot = Quaternion.Euler(0f, sp.Yaw, 0f);
                if (isLemon && (maxY - minY) < 4.2f) hostScale = 1.20f;
                sink = Mathf.Clamp(Mathf.Max(0.05f, drop + minY * hostScale + 0.14f), 0.05f, 0.72f);
            }
            else
            {
                // Soil mounds hug the 9-point terrain plane gently (clamped <= 14 deg) and embed cleanly into minGY so ZERO corner floats!
                Vector3 moundUp = Vector3.Slerp(Vector3.up, avgNrm, 0.78f).normalized;
                Quaternion rawTilt = Quaternion.FromToRotation(Vector3.up, moundUp);
                Quaternion clampedTilt = Quaternion.RotateTowards(Quaternion.identity, rawTilt, 14f);
                hostRot = clampedTilt * Quaternion.Euler(0f, sp.Yaw, 0f);
                sink = Mathf.Clamp(Mathf.Max(0.05f, minY + 0.10f + drop * 0.65f), 0.05f, 0.42f);
            }

            host.transform.SetPositionAndRotation(pos - Vector3.up * sink, hostRot);
            if (Mathf.Abs(hostScale - 1f) > 0.01f)
                host.transform.localScale = Vector3.one * hostScale;

            GameObject visInst = null;
            if (tpl != null && tpl.Prefab != null)
            {
                visInst = Object.Instantiate(tpl.Prefab, host.transform);
                visInst.name = "Visual_" + foodIdent;
                visInst.transform.localPosition = Vector3.zero;
                visInst.transform.localRotation = Quaternion.identity;
                visInst.transform.localScale = Vector3.one;
                visInst.SetActive(true);
            }

            // Courtyard Stone Tree Planter: trees standing on ancient stone plazas (e.g. Quantum Ruins Phase Lemon trees)
            // receive a sculpted stone curb ring (solid MeshCollider) + rich dark soil bed so trunks never poke bare through yellow tiles!
            if (isTree && ClassicIsland.IsPointOnStonePlaza(sp.LocalPos.x, sp.LocalPos.z))
            {
                AttachCourtyardPlanter(host.transform, pos, minGY, sp.Yaw, hostScale);
            }

            // Measure actual world canopy top & radius from rendered visual (prevents any fruit from ever floating above its tree!)
            float canopyHeight = isTree ? Mathf.Max(1.8f, maxY * hostScale - sink) : 0.45f;
            float canopyRadius = 1.45f * hostScale;
            if (isTree && visInst != null)
                MeasureRenderedCanopy(visInst, pos, ref canopyHeight, ref canopyRadius);

            Collider[] treeCols = null;
            if (isTree)
            {
                var foundCols = new List<Collider>();
                foreach (var c in host.GetComponentsInChildren<Collider>(true))
                {
                    if (c == null || !c.enabled || c.isTrigger) continue;
                    var mc = c.TryCast<MeshCollider>();
                    if (mc != null && (mc.sharedMesh == null || mc.sharedMesh.vertexCount == 0)) continue;
                    foundCols.Add(c);
                }
                if (foundCols.Count > 0) treeCols = foundCols.ToArray();
            }

            var rt = new GroveRuntime
            {
                Info = grove,
                Host = host,
                TreeColliders = treeCols,
                CrownCenter = pos + Vector3.up * (canopyHeight * 0.68f),
                CanopyHeight = canopyHeight,
            };

            if (isTree)
                BuildTreeSockets(rt, tpl, pos, sp.Yaw, foodIdent, isLemon, canopyHeight, canopyRadius);
            else
                BuildSoilSockets(rt, tpl, host.transform, pos, sp.Yaw, foodIdent);

            Groves.Add(grove);
            _runtimes.Add(rt);
        }

        static void AttachCourtyardPlanter(Transform hostTr, Vector3 groundPos, float minGY, float yaw, float hostScale)
        {
            if (hostTr == null || Res.Bytes("island_planter_ring.csm") == null) return;
            var ringMesh = Res.Mesh("island_planter_ring");
            if (ringMesh == null) return;

            float invScale = hostScale > 0.01f ? (1f / hostScale) : 1f;
            Vector3 planterWorld = new Vector3(groundPos.x, Mathf.Min(groundPos.y, minGY + 0.04f), groundPos.z);
            Quaternion planterRot = Quaternion.Euler(0f, yaw, 0f);

            var ringGo = new GameObject("CourtyardPlanterRing");
            ringGo.layer = 0;
            ringGo.transform.SetParent(hostTr, false);
            ringGo.transform.SetPositionAndRotation(planterWorld, planterRot);
            ringGo.transform.localScale = Vector3.one * invScale;
            ringGo.AddComponent<MeshFilter>().sharedMesh = ringMesh;
            var rmr = ringGo.AddComponent<MeshRenderer>();
            rmr.sharedMaterial = ClassicIslandProps.RuinStoneMaterial();
            rmr.shadowCastingMode = ShadowCastingMode.On;
            rmr.receiveShadows = true;
            var rmc = ringGo.AddComponent<MeshCollider>();
            rmc.sharedMesh = ringMesh;
            rmc.convex = false;
            rmc.isTrigger = false;

            if (Res.Bytes("island_planter_soil.csm") != null)
            {
                var soilMesh = Res.Mesh("island_planter_soil");
                if (soilMesh != null)
                {
                    var soilGo = new GameObject("CourtyardPlanterSoil");
                    soilGo.layer = 0;
                    soilGo.transform.SetParent(hostTr, false);
                    soilGo.transform.SetPositionAndRotation(planterWorld, planterRot);
                    soilGo.transform.localScale = Vector3.one * invScale;
                    soilGo.AddComponent<MeshFilter>().sharedMesh = soilMesh;
                    var smr = soilGo.AddComponent<MeshRenderer>();
                    smr.sharedMaterial = ClassicIslandProps.PlanterSoilMaterial();
                    smr.shadowCastingMode = ShadowCastingMode.Off;
                    smr.receiveShadows = true;
                }
            }
        }

        static void MeasureRenderedCanopy(GameObject visRoot, Vector3 groundPos, ref float canopyHeight, ref float canopyRadius)
        {
            if (visRoot == null) return;
            float maxTop = float.MinValue;
            float maxRad = 0f;
            foreach (var mr in visRoot.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                string nl = mr.gameObject.name.ToLowerInvariant();
                if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3")) continue;
                var b = mr.bounds;
                if (b.size.sqrMagnitude < 1e-4f) continue;
                if (b.max.y > maxTop) maxTop = b.max.y;
                float rx = Mathf.Max(Mathf.Abs(b.min.x - groundPos.x), Mathf.Abs(b.max.x - groundPos.x));
                float rz = Mathf.Max(Mathf.Abs(b.min.z - groundPos.z), Mathf.Abs(b.max.z - groundPos.z));
                float r = Mathf.Max(rx, rz);
                if (r > maxRad) maxRad = r;
            }
            if (maxTop > groundPos.y + 0.9f)
                canopyHeight = Mathf.Clamp(maxTop - groundPos.y, 1.4f, 5.2f);
            if (maxRad > 0.6f)
                canopyRadius = Mathf.Clamp(maxRad, 0.9f, 2.8f);
        }

        static void BuildTreeSockets(GroveRuntime rt, GrowerTemplate tpl, Vector3 groundPos, float yaw, string foodIdent, bool isLemon, float canopyHeight, float canopyRadius)
        {
            const int TotalSlots = 5;
            var chosen = new List<Vector3>();
            float maxAllowedY = groundPos.y + canopyHeight * 0.88f;
            float minAllowedY = groundPos.y + Mathf.Min(0.85f, canopyHeight * 0.36f);

            // 1. Transform genuine SR2 branch SpawnJoint positions into world space & preserve ALL valid branch joints!
            if (tpl != null && tpl.JointLocals.Count > 0 && rt.Host != null)
            {
                var cands = new List<(Vector3 wp, float score)>();
                foreach (var (lp, _) in tpl.JointLocals)
                {
                    Vector3 wp = rt.Host.transform.TransformPoint(lp);
                    float dx = wp.x - groundPos.x;
                    float dz = wp.z - groundPos.z;
                    float hr = Mathf.Sqrt(dx * dx + dz * dz);
                    float relY = wp.y - groundPos.y;
                    // Accept ALL real Monomi-authored branch joints (above 0.85 m and clear of the lower 0.28 m trunk collider!)
                    if (relY < 0.85f || relY > 4.6f || (hr < 0.34f && relY < 1.85f)) continue;
                    // Strictly clamp inside rendered canopy ceiling so ZERO fruits can ever float above foliage!
                    if (wp.y > maxAllowedY) wp.y = maxAllowedY;
                    if (wp.y < minAllowedY) wp.y = minAllowedY;
                    float idealY = canopyHeight * 0.68f;
                    float yScore = 1f - Mathf.Clamp01(Mathf.Abs((wp.y - groundPos.y) - idealY) / Mathf.Max(0.8f, canopyHeight * 0.45f));
                    float rScore = Mathf.Clamp01((hr - 0.42f) / Mathf.Max(0.6f, canopyRadius * 0.65f));
                    cands.Add((wp, yScore * 0.6f + rScore * 0.4f));
                }

                if (cands.Count <= TotalSlots)
                {
                    // Use ALL real branch joints directly (e.g. TreeLemon02 / TreeCuberry02 have exactly 5 real joints!)
                    for (int i = 0; i < cands.Count; i++)
                        chosen.Add(cands[i].wp);
                }
                else
                {
                    // Greedy farthest-point spread around the canopy when a tree has > 5 joints (e.g. TreePogo02 has 7)
                    cands.Sort((a, b) => b.score.CompareTo(a.score));
                    chosen.Add(cands[0].wp);
                    while (chosen.Count < TotalSlots)
                    {
                        int bestIdx = -1;
                        float bestMetric = -1f;
                        for (int i = 0; i < cands.Count; i++)
                        {
                            Vector3 p = cands[i].wp;
                            float minD2 = float.MaxValue;
                            for (int j = 0; j < chosen.Count; j++)
                            {
                                float d2 = (p - chosen[j]).sqrMagnitude;
                                if (d2 < minD2) minD2 = d2;
                            }
                            if (minD2 < 0.48f * 0.48f) continue;
                            float metric = Mathf.Sqrt(minD2) * 0.75f + cands[i].score;
                            if (metric > bestMetric) { bestMetric = metric; bestIdx = i; }
                        }
                        if (bestIdx < 0) break;
                        chosen.Add(cands[bestIdx].wp);
                    }
                }
            }

            rt.RealJointsUsed = chosen.Count;

            // 2. Canopy-clamped fallback ring only if template had fewer than 5 real branch joints
            while (chosen.Count < TotalSlots)
            {
                int k = chosen.Count;
                float ang = (yaw + k * (360f / TotalSlots) + (k % 2 == 0 ? 14f : -14f)) * Mathf.Deg2Rad;
                float r = Mathf.Clamp(canopyRadius * ((k % 2 == 0) ? 0.70f : 0.56f), 0.58f, 1.75f);
                float fracY = 0.54f + (k % 3) * 0.14f; // strictly within [0.54..0.82] of actual canopy height!
                float y = Mathf.Clamp(canopyHeight * fracY, 0.95f, canopyHeight * 0.86f);
                chosen.Add(groundPos + new Vector3(Mathf.Cos(ang) * r, y, Mathf.Sin(ang) * r));
            }

            // Compute exact crown center from the chosen branch sockets (for Phase Lemon fruit-throw detection)
            Vector3 avgCrown = Vector3.zero;
            for (int i = 0; i < chosen.Count; i++) avgCrown += chosen[i];
            if (chosen.Count > 0) rt.CrownCenter = avgCrown / chosen.Count;

            // Phase Lemon trees: 3 real harvestable hanging LemonFruit sockets + 2 shimmering phasing lemon crown visuals
            int realCount = isLemon ? Math.Min(3, chosen.Count) : chosen.Count;
            for (int i = 0; i < realCount; i++)
            {
                Vector3 wp = chosen[i];
                var sock = new FoodSocket
                {
                    FoodIdent = foodIdent,
                    IsTreeSocket = true,
                    WorldPos = wp,
                    GroundY = groundPos.y,
                    RestRot = Quaternion.Euler(U.Rand(-10f, 10f), U.Rand(0f, 360f), U.Rand(-10f, 10f)),
                    State = SocketState.Empty,
                    HeightCalibrated = true,
                };
                rt.Sockets.Add(sock);
                rt.Info.SpawnPoints.Add(wp);
            }

            if (isLemon)
            {
                for (int i = realCount; i < chosen.Count; i++)
                    CreatePhasingVisualSlot(rt, chosen[i], i - realCount);
            }
        }

        static void BuildSoilSockets(GroveRuntime rt, GrowerTemplate tpl, Transform hostTr, Vector3 groundPos, float yaw, string foodIdent)
        {
            int wantCount = string.Equals(foodIdent, "CarrotVeggie", StringComparison.OrdinalIgnoreCase) ? 4 : 5;
            var chosenXZ = new List<Vector3>();

            // 1. Prefer real SpawnJoint XY offsets from the SR2 dirt patch template (within compact bed radius)
            if (tpl != null && tpl.JointLocals.Count > 0 && hostTr != null)
            {
                var cands = new List<Vector3>();
                foreach (var (lp, _) in tpl.JointLocals)
                {
                    Vector3 wp = hostTr.TransformPoint(lp);
                    float dx = wp.x - groundPos.x;
                    float dz = wp.z - groundPos.z;
                    float r2 = dx * dx + dz * dz;
                    if (r2 > 2.25f * 2.25f) continue;
                    cands.Add(wp);
                }

                // Pick well-spaced sockets (min spacing 0.68 m so adjacent veggie colliders never bump)
                for (int i = 0; i < cands.Count && chosenXZ.Count < wantCount; i++)
                {
                    Vector3 p = cands[i];
                    bool tooClose = false;
                    for (int j = 0; j < chosenXZ.Count; j++)
                    {
                        float dx = p.x - chosenXZ[j].x;
                        float dz = p.z - chosenXZ[j].z;
                        if (dx * dx + dz * dz < 0.68f * 0.68f) { tooClose = true; break; }
                    }
                    if (!tooClose) chosenXZ.Add(p);
                }
            }

            // 2. Fill any remaining sockets with organic nestled positions inside the dirt bed
            while (chosenXZ.Count < wantCount)
            {
                int k = chosenXZ.Count;
                float ang = (yaw + k * (360f / wantCount) + 18f) * Mathf.Deg2Rad;
                float r = k == 0 ? 0.32f : ((k % 2 == 0) ? 0.92f : 1.28f);
                Vector3 wp = groundPos + new Vector3(Mathf.Cos(ang) * r, 0f, Mathf.Sin(ang) * r);
                chosenXZ.Add(wp);
            }

            for (int i = 0; i < chosenXZ.Count; i++)
            {
                Vector3 pt = chosenXZ[i];
                Vector3 localPt = pt - ClassicIsland.IslandOrigin;
                float gy = groundPos.y;
                Vector3 gNrm = Vector3.up;
                if (ClassicIsland.SampleIslandGround(localPt, out var gHit, out var sNrm))
                {
                    gy = gHit.y;
                    gNrm = sNrm;
                }

                // Compute uphill terrain rise across a 0.24 m veggie collider radius so steep slopes (up to 22 deg)
                // NEVER cause PhysX depenetration pops while keeping the veggie bottom visually nestled in the dirt mound!
                float tanSlope = Mathf.Sqrt(Mathf.Max(0f, 1f - gNrm.y * gNrm.y)) / Mathf.Max(0.25f, gNrm.y);
                float slopeClear = Mathf.Clamp(0.24f * tanSlope, 0f, 0.16f);

                // Initial socket Y sits ~0.22 m above terrain collider (auto-refined to exact veggie collider bottom + 0.03 + slopeClear)
                Vector3 sockPos = new Vector3(pt.x, gy + 0.22f + slopeClear, pt.z);
                var sock = new FoodSocket
                {
                    FoodIdent = foodIdent,
                    IsTreeSocket = false,
                    WorldPos = sockPos,
                    GroundY = gy,
                    SlopeClear = slopeClear,
                    RestRot = Quaternion.Euler(U.Rand(-7f, 7f), U.Rand(0f, 360f), U.Rand(-7f, 7f)),
                    State = SocketState.Empty,
                    HeightCalibrated = false,
                };
                rt.Sockets.Add(sock);
                rt.Info.SpawnPoints.Add(sockPos);
            }
        }

        // ------------------------------------------------------------------ grower template harvesting & surgical stripping

        static GrowerTemplate GetGrowerTemplate(string foodIdent, bool isTree)
        {
            if (string.IsNullOrEmpty(foodIdent)) return null;
            if (_templates.TryGetValue(foodIdent, out var cached))
            {
                if (cached != null && cached.Prefab != null && HasHealthyMaterials(cached.Prefab))
                    return cached;
                if (cached != null && cached.Prefab != null)
                    try { Object.Destroy(cached.Prefab); } catch { }
                _templates.Remove(foodIdent);
            }

            // Collect and rank matching ResourceGrowerDefinitions:
            // Prefer wild variants (02 / 03, non-Onion) over wide 4-row garden LandPlot variants (01 / 04).
            var ranked = new List<(ResourceGrowerDefinition def, int score)>();
            foreach (var def in Resources.FindObjectsOfTypeAll<ResourceGrowerDefinition>())
            {
                if (def == null || def._primaryResourceType == null || def._prefab == null) continue;
                if (!string.Equals(def._primaryResourceType.name, foodIdent, StringComparison.OrdinalIgnoreCase)) continue;
                string dn = def.name ?? "";
                string pn = def._prefab.name ?? "";
                bool isOnionMix = dn.IndexOf("onion", StringComparison.OrdinalIgnoreCase) >= 0
                    || pn.IndexOf("onion", StringComparison.OrdinalIgnoreCase) >= 0;
                int score = 40;
                if (dn.EndsWith("02", StringComparison.OrdinalIgnoreCase) || pn.EndsWith("02", StringComparison.OrdinalIgnoreCase)) score = 100;
                else if (dn.EndsWith("03", StringComparison.OrdinalIgnoreCase) || pn.EndsWith("03", StringComparison.OrdinalIgnoreCase)) score = 95;
                else if (dn.EndsWith("01", StringComparison.OrdinalIgnoreCase) || pn.EndsWith("01", StringComparison.OrdinalIgnoreCase)) score = 80;
                else if (dn.EndsWith("04", StringComparison.OrdinalIgnoreCase) || pn.EndsWith("04", StringComparison.OrdinalIgnoreCase)) score = 55;
                if (isOnionMix) score -= 45;
                ranked.Add((def, score));
            }

            if (ranked.Count == 0) return null;
            ranked.Sort((a, b) => b.score.CompareTo(a.score));

            EnsureTemplateHolder();

            foreach (var (def, _) in ranked)
            {
                var tpl = TryCreateGrowerTemplate(foodIdent, def, isTree);
                if (tpl != null)
                {
                    _templates[foodIdent] = tpl;
                    Log.Msg($"[island-groves] template {foodIdent} -> {tpl.SourceDefName} (joints={tpl.JointLocals.Count}, y=[{tpl.MinY:F2}..{tpl.MaxY:F2}])");
                    return tpl;
                }
            }
            return null;
        }

        static void EnsureTemplateHolder()
        {
            if (_templateHolder != null) return;
            _templateHolder = new GameObject("ClassicSlimes_IslandGroveTemplates");
            _templateHolder.SetActive(false);
            Object.DontDestroyOnLoad(_templateHolder);
            _templateHolder.hideFlags = HideFlags.HideAndDontSave;
        }

        static GrowerTemplate TryCreateGrowerTemplate(string foodIdent, ResourceGrowerDefinition def, bool isTree)
        {
            GameObject copy = null;
            try
            {
                // Instantiate inside inactive holder so SpawnResource.Awake() NEVER runs (0 save pollution!)
                copy = Object.Instantiate(def._prefab, _templateHolder.transform);
                copy.name = "GroveTpl_" + foodIdent + "_" + def.name;
                copy.transform.localPosition = Vector3.zero;
                copy.transform.localRotation = Quaternion.identity;
                copy.transform.localScale = Vector3.one;

                // 1. Harvest genuine SpawnJoint local positions & rotations BEFORE stripping any components/children!
                var joints = new List<(Vector3 pos, Quaternion rot)>();
                var seenJoints = new HashSet<IntPtr>();
                var sr = copy.GetComponent<SpawnResource>();
                if (sr != null && sr.SpawnJoints != null)
                {
                    foreach (var j in sr.SpawnJoints)
                    {
                        if (j == null || !seenJoints.Add(j.transform.Pointer)) continue;
                        joints.Add((LocalPosIn(copy.transform, j.transform), LocalRotIn(copy.transform, j.transform)));
                    }
                }
                foreach (var tr in copy.GetComponentsInChildren<Transform>(true))
                {
                    if (tr == null || tr == copy.transform) continue;
                    string nl = tr.gameObject.name.ToLowerInvariant();
                    bool isJointNode = nl.StartsWith("spawnjoint", StringComparison.Ordinal)
                        || nl.Contains("spawn_joint")
                        || tr.GetComponent<Joint>() != null
                        || tr.GetComponent<HideOnStart>() != null;
                    if (!isJointNode || !seenJoints.Add(tr.Pointer)) continue;
                    joints.Add((LocalPosIn(copy.transform, tr), LocalRotIn(copy.transform, tr)));
                }

                // 2. If a 4-row garden LandPlot veggie patch (e.g. patchOcaoca01) was picked, prune outer Beds (|x| > 2.0 m)
                //    and compact the remaining 2 inner dirt beds to ~3.0 x 3.4 m so wild beds hug sloped hills cleanly!
                if (!isTree)
                {
                    var bedChildren = new List<Transform>();
                    for (int i = 0; i < copy.transform.childCount; i++)
                    {
                        var ch = copy.transform.GetChild(i);
                        if (ch != null && ch.name.IndexOf("bed", StringComparison.OrdinalIgnoreCase) >= 0)
                            bedChildren.Add(ch);
                    }
                    if (bedChildren.Count >= 3)
                    {
                        foreach (var b in bedChildren)
                        {
                            if (Mathf.Abs(b.localPosition.x) > 2.0f)
                            {
                                try { Object.DestroyImmediate(b.gameObject); } catch { }
                            }
                            else
                            {
                                b.localPosition = new Vector3(b.localPosition.x * 0.76f, b.localPosition.y, b.localPosition.z * 0.66f);
                                b.localScale = Vector3.Scale(b.localScale, new Vector3(0.78f, 1.0f, 0.66f));
                            }
                        }
                        joints.RemoveAll(j => Mathf.Abs(j.pos.x) > 2.05f || Mathf.Abs(j.pos.z) > 2.85f);
                        for (int i = 0; i < joints.Count; i++)
                        {
                            var jp = joints[i].pos;
                            joints[i] = (new Vector3(jp.x * 0.76f, jp.y, jp.z * 0.66f), joints[i].rot);
                        }
                    }
                }

                // 3. Surgical child stripping: destroy ONLY SpawnJoint/HideOnStart/Joint editor decoys & non-collider helper quads.
                //    For fruit trees, preserve any child carrying a genuine solid physics Collider (strip preview MeshRenderer only)!
                var allTrs = copy.GetComponentsInChildren<Transform>(true);
                for (int i = allTrs.Length - 1; i >= 0; i--)
                {
                    var tr = allTrs[i];
                    if (tr == null || tr == copy.transform) continue;
                    var go = tr.gameObject;
                    int layer = go.layer;
                    string nl = go.name.ToLowerInvariant();

                    bool isHelper = layer == Layers.EnvironmentInteraction || layer == Layers.GadgetPlacement
                        || layer == Layers.ActorTrigger || layer == Layers.VacCone || layer == Layers.UI3DElements
                        || nl.Contains("envint") || nl.Contains("environment interaction") || nl.Contains("interactionrenderer")
                        || nl.Contains("blocker") || nl.Contains("footprint") || nl.Contains("placement")
                        || nl.Contains("preview") || nl.Contains("overlay") || nl.Contains("trigger")
                        || nl.Contains("gadgetsite") || nl.Contains("shadowproxy");

                    bool isJointDecoy = nl.StartsWith("spawnjoint", StringComparison.Ordinal)
                        || nl.Contains("spawn_joint")
                        || go.GetComponent<HideOnStart>() != null
                        || go.GetComponent<Joint>() != null;

                    if (isJointDecoy)
                    {
                        try { Object.DestroyImmediate(go); } catch { }
                    }
                    else if (isHelper)
                    {
                        if (isTree && HasSolidColliderInSubtree(go))
                        {
                            var hmr = go.GetComponent<MeshRenderer>();
                            if (hmr != null) try { Object.DestroyImmediate(hmr); } catch { }
                            var hmf = go.GetComponent<MeshFilter>();
                            if (hmf != null) try { Object.DestroyImmediate(hmf); } catch { }
                            go.layer = 0;
                        }
                        else
                        {
                            try { Object.DestroyImmediate(go); } catch { }
                        }
                    }
                }

                // 4. Strip non-visual behaviours; preserve genuine solid physics Colliders on fruit trees (layer 0),
                //    while keeping veggie dirt mounds 100% collider-free so nestled veggies stay Vacpack-clear!
                var comps = copy.GetComponentsInChildren<Component>(true);
                for (int i = comps.Length - 1; i >= 0; i--)
                {
                    var c = comps[i];
                    if (c == null) continue;
                    if (c.TryCast<Transform>() != null) continue;
                    if (c.TryCast<MeshFilter>() != null) continue;
                    if (c.TryCast<MeshRenderer>() != null) continue;
                    if (c.TryCast<LODGroup>() != null) continue;
                    if (c.TryCast<ParticleSystem>() != null) continue;
                    if (c.TryCast<ParticleSystemRenderer>() != null) continue;
                    var lt = c.TryCast<Light>();
                    if (lt != null)
                    {
                        lt.shadows = LightShadows.None;
                        continue;
                    }
                    var col = c.TryCast<Collider>();
                    if (col != null)
                    {
                        var mc = col.TryCast<MeshCollider>();
                        bool emptyMeshCol = mc != null && (mc.sharedMesh == null || mc.sharedMesh.vertexCount == 0);
                        if (!isTree || col.isTrigger || emptyMeshCol)
                            try { Object.DestroyImmediate(col); } catch { }
                        else
                            col.enabled = true;
                        continue;
                    }
                    string tn = "";
                    try { tn = c.GetIl2CppType().Name; } catch { }
                    if (tn == "HDAdditionalLightData") continue;
                    try { Object.DestroyImmediate(c); } catch { }
                }

                foreach (var tr in copy.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != null && tr.gameObject.layer != 0)
                        tr.gameObject.layer = 0;
                }

                if (!HasHealthyMaterials(copy))
                {
                    Object.Destroy(copy);
                    return null;
                }

                // For veggie beds, ensure the template actually carries a real dirt/soil mound mesh (not just tiny sprouts!)
                if (!isTree && !HasSoilMoundVisual(copy))
                {
                    Object.Destroy(copy);
                    return null;
                }

                ComputeLocalYBounds(copy, out float minY, out float maxY, out float horizR);

                // 5. Guarantee every fruit tree (Phase Lemon / Pogo / Cuberry) has solid full-height trunk + inner canopy
                //    collision on layer 0 for Beatrix & slimes (hanging FoodSocket fruits ignore tree colliders while socketed!).
                if (isTree)
                {
                    EnsureSolidTreeColliders(copy, minY, maxY, horizR);
                }

                return new GrowerTemplate
                {
                    Prefab = copy,
                    SourceDefName = def.name ?? foodIdent,
                    MinY = minY,
                    MaxY = maxY,
                    JointLocals = { }
                }.WithJoints(joints);
            }
            catch (Exception e)
            {
                Log.Warning($"[island-groves] template {foodIdent}/{def.name}: {e.Message}");
                if (copy != null) try { Object.Destroy(copy); } catch { }
                return null;
            }
        }

        static GrowerTemplate WithJoints(this GrowerTemplate t, List<(Vector3 pos, Quaternion rot)> joints)
        {
            t.JointLocals.AddRange(joints);
            return t;
        }

        static Vector3 LocalPosIn(Transform root, Transform node)
        {
            var p = Vector3.zero;
            for (var cur = node; cur != null && cur != root; cur = cur.parent)
                p = cur.localPosition + cur.localRotation * Vector3.Scale(p, cur.localScale);
            return p;
        }

        static Quaternion LocalRotIn(Transform root, Transform node)
        {
            var r = Quaternion.identity;
            for (var cur = node; cur != null && cur != root; cur = cur.parent)
                r = cur.localRotation * r;
            return r;
        }

        static bool IsHealthyMaterial(Material m)
        {
            if (m == null) return false;
            var sh = m.shader;
            if (sh == null || !sh.isSupported) return false;
            string sn = sh.name ?? "";
            if (sn.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0
                || sn.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        static bool HasSoilMoundVisual(GameObject root)
        {
            if (root == null) return false;
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                string nl = mr.gameObject.name.ToLowerInvariant();
                if (nl.Contains("dirt") || nl.Contains("soil") || nl.Contains("mound") || nl.Contains("bed")
                    || nl.Contains("clod") || nl.Contains("patch") || nl.Contains("ground"))
                    return true;
                var sz = mf.sharedMesh.bounds.size;
                var sc = mr.transform.lossyScale;
                if (Mathf.Max(Mathf.Abs(sz.x * sc.x), Mathf.Abs(sz.z * sc.z)) >= 1.15f)
                    return true;
            }
            return false;
        }

        static bool HasHealthyMaterials(GameObject root)
        {
            if (root == null) return false;
            bool hasRenderer = false;
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var mats = mr.sharedMaterials;
                if (mats == null || mats.Length == 0) return false;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (!IsHealthyMaterial(mats[i])) return false;
                }
                hasRenderer = true;
            }
            return hasRenderer;
        }

        static bool HasSolidColliderInSubtree(GameObject go)
        {
            if (go == null) return false;
            var cols = go.GetComponentsInChildren<Collider>(true);
            if (cols == null) return false;
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (c == null || c.isTrigger) continue;
                var mc = c.TryCast<MeshCollider>();
                if (mc != null && (mc.sharedMesh == null || mc.sharedMesh.vertexCount == 0)) continue;
                return true;
            }
            return false;
        }

        static void EnsureSolidTreeColliders(GameObject copy, float minY, float maxY, float horizR)
        {
            if (copy == null) return;
            int solidCount = 0;
            float colTopY = float.MinValue;
            var rootInv = copy.transform.worldToLocalMatrix;
            foreach (var c in copy.GetComponentsInChildren<Collider>(true))
            {
                if (c == null || !c.enabled || c.isTrigger) continue;
                var mc = c.TryCast<MeshCollider>();
                if (mc != null && (mc.sharedMesh == null || mc.sharedMesh.vertexCount == 0)) continue;
                solidCount++;
                c.gameObject.layer = 0;
                if (mc != null && mc.sharedMesh != null)
                {
                    var m = rootInv * mc.transform.localToWorldMatrix;
                    var b = mc.sharedMesh.bounds;
                    for (int k = 0; k < 8; k++)
                    {
                        var pt = b.center + Vector3.Scale(b.extents, new Vector3((k & 1) == 0 ? -1f : 1f, (k & 2) == 0 ? -1f : 1f, (k & 4) == 0 ? -1f : 1f));
                        float y = m.MultiplyPoint3x4(pt).y;
                        if (y > colTopY) colTopY = y;
                    }
                }
                else
                {
                    var cap = c.TryCast<CapsuleCollider>();
                    if (cap != null)
                    {
                        float top = c.transform.localPosition.y + cap.center.y + cap.height * 0.5f;
                        if (top > colTopY) colTopY = top;
                    }
                    var sph = c.TryCast<SphereCollider>();
                    if (sph != null)
                    {
                        float top = c.transform.localPosition.y + sph.center.y + sph.radius;
                        if (top > colTopY) colTopY = top;
                    }
                    var box = c.TryCast<BoxCollider>();
                    if (box != null)
                    {
                        float top = c.transform.localPosition.y + box.center.y + box.size.y * 0.5f;
                        if (top > colTopY) colTopY = top;
                    }
                }
            }

            float treeH = Mathf.Max(2.2f, maxY - minY);
            if (solidCount > 0 && colTopY >= minY + treeH * 0.55f)
                return;

            float trunkH = Mathf.Clamp(treeH * 0.80f, 2.0f, 4.4f);
            float trunkR = Mathf.Clamp(horizR * 0.24f, 0.42f, 0.68f);
            var trunkCol = copy.AddComponent<CapsuleCollider>();
            trunkCol.center = new Vector3(0f, minY + trunkH * 0.5f, 0f);
            trunkCol.radius = trunkR;
            trunkCol.height = Mathf.Max(trunkH, trunkR * 2.1f);
            trunkCol.direction = 1;
            trunkCol.isTrigger = false;
            trunkCol.enabled = true;

            var canopyGo = new GameObject("TreeCanopyCollider");
            canopyGo.layer = 0;
            canopyGo.transform.SetParent(copy.transform, false);
            canopyGo.transform.localPosition = new Vector3(0f, minY + treeH * 0.72f, 0f);
            var canopyCol = canopyGo.AddComponent<SphereCollider>();
            canopyCol.radius = Mathf.Clamp(horizR * 0.46f, 0.72f, 1.25f);
            canopyCol.isTrigger = false;
            canopyCol.enabled = true;
        }

        static void SetIgnoreTreeCollisions(GroveRuntime rt, GameObject fruitGo, bool ignore)
        {
            if (rt == null || rt.TreeColliders == null || rt.TreeColliders.Length == 0 || fruitGo == null) return;
            try
            {
                var fCols = fruitGo.GetComponentsInChildren<Collider>(true);
                if (fCols == null || fCols.Length == 0) return;
                for (int i = 0; i < fCols.Length; i++)
                {
                    var fc = fCols[i];
                    if (fc == null || fc.isTrigger) continue;
                    for (int j = 0; j < rt.TreeColliders.Length; j++)
                    {
                        var tc = rt.TreeColliders[j];
                        if (tc == null || !tc.enabled) continue;
                        Physics.IgnoreCollision(fc, tc, ignore);
                    }
                }
            }
            catch { }
        }

        static void ComputeLocalYBounds(GameObject root, out float minY, out float maxY, out float maxHorizR)
        {
            minY = float.MaxValue;
            maxY = float.MinValue;
            maxHorizR = 1.4f;
            if (root == null) { minY = 0f; maxY = 0f; return; }
            float hr = 0f;
            var rootInv = root.transform.worldToLocalMatrix;
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var b = mf.sharedMesh.bounds;
                var m = rootInv * mr.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var c = b.center + Vector3.Scale(b.extents, new Vector3(
                        (i & 1) == 0 ? -1f : 1f,
                        (i & 2) == 0 ? -1f : 1f,
                        (i & 4) == 0 ? -1f : 1f));
                    var pt = m.MultiplyPoint3x4(c);
                    if (pt.y < minY) minY = pt.y;
                    if (pt.y > maxY) maxY = pt.y;
                    float r = Mathf.Sqrt(pt.x * pt.x + pt.z * pt.z);
                    if (r > hr) hr = r;
                }
            }
            if (minY > maxY) { minY = 0f; maxY = 0f; }
            if (hr > 0.25f) maxHorizR = hr;
        }

        // ------------------------------------------------------------------ Quantum Phase Lemon shimmering branch visuals

        static Material GetPhaseHoloMat()
        {
            if (_phaseHoloMat != null) return _phaseHoloMat;
            var src = Visuals.HoloMat;
            if (src == null) return null;
            var m = new Material(src)
            {
                name = "ClassicSlimes_IslandPhaseLemonHolo",
                hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
            m.Col("_UnlitColor", new Color(1.60f, 1.45f, 0.48f, 0.92f));
            if (m.HasProperty("_UnlitColorMap"))
                m.SetTextureScale("_UnlitColorMap", new Vector2(2f, 3f));
            _phaseHoloMat = Mat.Track(m);
            return _phaseHoloMat;
        }

        static Material GetLemonSolidMat()
        {
            if (IsHealthyMaterial(_lemonSolidMat)) return _lemonSolidMat;
            _lemonSolidMat = null;
            var lemonType = FindFoodIdentType("LemonFruit");
            if (lemonType != null && lemonType.prefab != null)
            {
                foreach (var mr in lemonType.prefab.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr == null || !IsHealthyMaterial(mr.sharedMaterial)) continue;
                    string mn = mr.sharedMaterial.name ?? "";
                    if (mn.StartsWith("phaseLemon", StringComparison.OrdinalIgnoreCase))
                    {
                        _lemonSolidMat = mr.sharedMaterial;
                        return _lemonSolidMat;
                    }
                }
            }
            return null;
        }

        static void CreatePhasingVisualSlot(GroveRuntime rt, Vector3 worldPos, int index)
        {
            var mesh = Res.Mesh("phaseLemon");
            var holoMat = GetPhaseHoloMat();
            if (mesh == null || rt.Host == null) return;

            var root = new GameObject($"PhaseLemonShimmer_{index + 1}");
            root.layer = 0;
            root.transform.SetParent(rt.Host.transform, false);
            root.transform.SetPositionAndRotation(worldPos, Quaternion.Euler(U.Rand(-12f, 12f), U.Rand(0f, 360f), U.Rand(-12f, 12f)));
            // Match fruitLemon's visual model_pogofruit world scale (0.25) regardless of host tree scale!
            float invParentScale = rt.Host.transform.localScale.x > 0.01f ? (1f / rt.Host.transform.localScale.x) : 1f;
            float baseScale = 0.25f * invParentScale;
            root.transform.localScale = Vector3.one * baseScale;

            MeshRenderer solidMr = null;
            var solidMat = GetLemonSolidMat();
            if (solidMat != null)
            {
                var solidGo = new GameObject("SolidFlicker");
                solidGo.layer = 0;
                solidGo.transform.SetParent(root.transform, false);
                solidGo.AddComponent<MeshFilter>().sharedMesh = mesh;
                solidMr = solidGo.AddComponent<MeshRenderer>();
                solidMr.sharedMaterial = solidMat;
                solidMr.shadowCastingMode = ShadowCastingMode.Off;
                solidMr.receiveShadows = false;
                solidMr.enabled = false;
            }

            GameObject holoGo = null;
            if (holoMat != null)
            {
                holoGo = new GameObject("HoloShell");
                holoGo.layer = 0;
                holoGo.transform.SetParent(root.transform, false);
                holoGo.transform.localScale = Vector3.one * 1.07f;
                holoGo.AddComponent<MeshFilter>().sharedMesh = mesh;
                var hmr = holoGo.AddComponent<MeshRenderer>();
                hmr.sharedMaterial = holoMat;
                hmr.shadowCastingMode = ShadowCastingMode.Off;
                hmr.receiveShadows = false;
            }

            rt.PhasingSlots.Add(new PhasingVisualSlot
            {
                WorldPos = worldPos,
                Root = root,
                SolidRenderer = solidMr,
                HoloObj = holoGo,
                BaseScale = baseScale,
                NextFlicker = Time.time + U.Rand(0.1f, 0.7f),
                SolidOn = false,
            });
        }

        // ------------------------------------------------------------------ population, regrowth & save lifecycle

        public static void EnsurePopulated(bool immediate)
        {
            if (!ClassicIsland.Built || !Cfg.EnableFoods.Value) return;
            if (!CoopCompat.IsIslandSpawnAuthority) return;

            float now = Time.time;
            for (int g = 0; g < _runtimes.Count; g++)
            {
                var rt = _runtimes[g];
                for (int s = 0; s < rt.Sockets.Count; s++)
                {
                    var sock = rt.Sockets[s];
                    if (sock.Actor != null) continue;
                    bool shouldSpawnNow = !_populated || sock.NeedsImmediateRepop || (immediate && sock.RegrowAt <= now);
                    if (!shouldSpawnNow) continue;
                    sock.NeedsImmediateRepop = false;
                    SpawnIntoSocket(rt, sock, animateGrowth: false);
                }
            }
            _populated = true;
        }

        public static void RespawnAll()
        {
            DestroyAllManagedActors(preserveCooldowns: false);
            _populated = false;
            EnsurePopulated(true);
        }

        /// <summary>
        /// Save-safe cleanup before GameModelPullHelpers.PullActors serializes the save:
        /// destroys all uncaptured wild grove &amp; loose foods inside Classic Island while leaving
        /// any item Beatrix holds, vacuums, or carries off-island 100% untouched. Preserves already-harvested
        /// regrowth timers across autosaves and flags unharvested sockets to repopulate immediately after save!
        /// </summary>
        public static void CleanupForSave()
        {
            if (CoopCompat.IsCoopClient) return;
            DestroyAllManagedActors(preserveCooldowns: true);
        }

        static void DestroyAllManagedActors(bool preserveCooldowns)
        {
            int removed = 0;
            for (int g = 0; g < _runtimes.Count; g++)
            {
                var rt = _runtimes[g];
                for (int s = 0; s < rt.Sockets.Count; s++)
                {
                    var sock = rt.Sockets[s];
                    var go = sock.Actor;
                    bool wasAliveInSocket = sock.State == SocketState.Socketed || sock.State == SocketState.Growing;
                    ClearSocketActorRefs(sock);

                    if (!IsDead(go))
                    {
                        if (IsHeldOrOffIsland(go))
                        {
                            // Beatrix is actively vacuuming/holding this fruit during autosave -> release cleanly & DO NOT destroy!
                            if (sock.IsTreeSocket) SetIgnoreTreeCollisions(rt, go, false);
                            RestoreDetachedPhysics(go, sock.DefaultScale, sock.OrigDrag, sock.OrigAngDrag);
                            RestoreNativeHibernation(go);
                            if (preserveCooldowns)
                            {
                                sock.State = SocketState.Empty;
                                sock.RegrowAt = Time.time + U.Rand(RegrowMinSec, RegrowMaxSec);
                                sock.NeedsImmediateRepop = false;
                            }
                        }
                        else
                        {
                            SafeDestroyActor(go, "ClassicSlimes.IslandGroveSaveClean");
                            removed++;
                            if (preserveCooldowns && wasAliveInSocket)
                            {
                                sock.State = SocketState.Empty;
                                sock.NeedsImmediateRepop = true;
                            }
                            else if (!preserveCooldowns)
                            {
                                sock.State = SocketState.Empty;
                                sock.RegrowAt = 0f;
                                sock.NeedsImmediateRepop = false;
                            }
                        }
                    }
                    else if (!preserveCooldowns)
                    {
                        sock.State = SocketState.Empty;
                        sock.RegrowAt = 0f;
                        sock.NeedsImmediateRepop = false;
                    }
                }
            }

            for (int i = _loose.Count - 1; i >= 0; i--)
            {
                var entry = _loose[i];
                _managedPtrs.Remove(entry.Ptr);
                _loose.RemoveAt(i);
                if (IsDead(entry.Go)) continue;
                if (entry.RestoreTreeCol) SetIgnoreTreeCollisions(entry.SourceTree, entry.Go, false);
                if (IsHeldOrOffIsland(entry.Go))
                {
                    RestoreNativeHibernation(entry.Go);
                    continue;
                }
                SafeDestroyActor(entry.Go, "ClassicSlimes.IslandGroveSaveClean");
                removed++;
            }

            _socketedPtrs.Clear();
            _managedPtrs.Clear();
            if (removed > 0 && Diag.Enabled)
                Log.Msg($"[island-groves] cleanup destroyed {removed} wild grove food actors (preserveCooldowns={preserveCooldowns})");
        }

        static void ClearSocketActorRefs(FoodSocket sock)
        {
            if (sock.ActorPtr != IntPtr.Zero)
            {
                _socketedPtrs.Remove(sock.ActorPtr);
                _managedPtrs.Remove(sock.ActorPtr);
            }
            sock.Actor = null;
            sock.ActorPtr = IntPtr.Zero;
            sock.Rb = null;
            sock.Vac = null;
            sock.Rc = null;
        }

        static bool SpawnIntoSocket(GroveRuntime rt, FoodSocket sock, bool animateGrowth)
        {
            var ident = FindFoodIdentType(sock.FoodIdent);
            if (ident == null || ident.prefab == null) return false;

            Vector3 spawnPos = sock.WorldPos;
            var go = Foods.SpawnActor(ident, spawnPos, sock.RestRot);
            if (go == null) return false;

            if (string.Equals(sock.FoodIdent, "LemonFruit", StringComparison.OrdinalIgnoreCase))
                Foods.FixLemon(go, false);

            PrepareGroveFoodActor(go, out var rb, out var vac, out var rc, out float origDrag, out float origAngDrag);

            // Capture true prefab/default scale (critical! OcaocaVeggie & ParsnipVeggie use 0.12, Fruits use 1.0!)
            Vector3 defScale = go.transform.localScale;
            if (rc != null && rc._defaultScale.sqrMagnitude > 1e-6f)
                defScale = rc._defaultScale;
            else if (ident.prefab != null && ident.prefab.transform.localScale.sqrMagnitude > 1e-6f)
                defScale = ident.prefab.transform.localScale;
            sock.DefaultScale = defScale;
            sock.OrigDrag = origDrag;
            sock.OrigAngDrag = origAngDrag;

            // Calibrate soil socket Y once using the real veggie's collider bottom + uphill slope clearance so tubers/roots
            // nestle snugly inside the dark collider-free dirt mound (Oca Oca sits ~0.12 m lower so tubers never hover!)
            if (!sock.IsTreeSocket && !sock.HeightCalibrated)
            {
                float colBottomOfs = MeasureColliderBottomOffset(go);
                float seatDrop = string.Equals(sock.FoodIdent, "OcaocaVeggie", StringComparison.OrdinalIgnoreCase) ? 0.12f
                    : string.Equals(sock.FoodIdent, "CarrotVeggie", StringComparison.OrdinalIgnoreCase) ? 0.06f
                    : 0.01f;
                float targetRelY = Mathf.Max(0.14f, colBottomOfs - seatDrop) + 0.025f + sock.SlopeClear * 0.65f;
                sock.WorldPos = new Vector3(sock.WorldPos.x, sock.GroundY + targetRelY, sock.WorldPos.z);
                sock.HeightCalibrated = true;
                go.transform.SetPositionAndRotation(sock.WorldPos, sock.RestRot);
                if (rb != null)
                {
                    rb.position = sock.WorldPos;
                    rb.rotation = sock.RestRot;
                }
            }

            if (sock.IsTreeSocket)
                SetIgnoreTreeCollisions(rt, go, true);

            // Hold dynamically in socket (rb.isKinematic == false, useGravity == false -> zero downhill rolling + instant Vacpack capture!)
            if (rb != null)
            {
                rb.isKinematic = false;
                rb.useGravity = false;
                rb.detectCollisions = true;
                rb.linearDamping = RestingLinearDamping;
                rb.angularDamping = RestingAngularDamping;
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }

            sock.Actor = go;
            sock.ActorPtr = go.Pointer;
            sock.Rb = rb;
            sock.Vac = vac;
            sock.Rc = rc;
            _socketedPtrs.Add(sock.ActorPtr);
            _managedPtrs.Add(sock.ActorPtr);

            float now = Time.time;
            sock.NextFreshRefresh = now + U.Rand(15f, 30f);
            sock.SpawnGraceUntil = now + SpawnGraceSec;

            if (animateGrowth)
            {
                sock.State = SocketState.Growing;
                sock.GrowStart = now;
                sock.GrowDuration = GrowAnimSec;
                go.transform.localScale = sock.DefaultScale * 0.15f;
                if (vac != null)
                {
                    try { vac.PreventCaptureFor(GrowAnimSec - 0.15f); } catch { }
                }
            }
            else
            {
                sock.State = SocketState.Socketed;
                go.transform.localScale = sock.DefaultScale;
            }

            return true;
        }

        static float MeasureColliderBottomOffset(GameObject go)
        {
            if (go == null) return 0.20f;
            float rootY = go.transform.position.y;
            float minY = float.MaxValue;
            try
            {
                foreach (var c in go.GetComponentsInChildren<Collider>(true))
                {
                    if (c == null || c.isTrigger || !c.enabled) continue;
                    float by = c.bounds.min.y;
                    if (by < minY) minY = by;
                }
            }
            catch { }
            if (minY > float.MaxValue * 0.5f) return 0.18f;
            float diff = rootY - minY;
            if (diff < 0.05f || diff > 0.60f) return 0.18f;
            return Mathf.Clamp(diff, 0.10f, 0.34f);
        }

        static void PrepareGroveFoodActor(GameObject go, out Rigidbody rb, out Vacuumable vac, out ResourceCycle rc, out float origDrag, out float origAngDrag)
        {
            rb = null;
            vac = null;
            rc = null;
            origDrag = 0.2f;
            origAngDrag = 0.05f;
            if (go == null) return;

            try
            {
                var rm = go.GetComponent<RegionMember>();
                if (rm != null) rm.CanHibernate = false;
            }
            catch { }
            try
            {
                foreach (var j in go.GetComponentsInChildren<Joint>(true))
                    if (j != null) Object.Destroy(j);
            }
            catch { }
            try
            {
                rc = go.GetComponent<ResourceCycle>();
                if (rc != null && rc.GetState() != ResourceCycle.State.EDIBLE)
                    rc.MakeEdible();
            }
            catch { }
            try
            {
                rb = go.GetComponent<Rigidbody>();
                if (rb != null)
                {
                    origDrag = Mathf.Clamp(rb.linearDamping, 0.05f, 1.0f);
                    origAngDrag = Mathf.Clamp(rb.angularDamping, 0.02f, 0.5f);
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
                vac = go.GetComponent<Vacuumable>();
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
                    if (c != null && !c.isTrigger) c.enabled = true;
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ main Tick (zero custom MonoBehaviours!)

        public static void Tick()
        {
            if (!ClassicIsland.Built || Time.timeScale <= 0f || _runtimes.Count == 0) return;
            if (_lastTickFrame == Time.frameCount) return;
            _lastTickFrame = Time.frameCount;

            var player = U.Player;
            if (player == null) return;
            bool playerHere = CoopCompat.IsAnyPlayerOnIsland();
            float now = Time.time;

            if (!playerHere)
            {
                if (now >= _nextLooseCheck)
                {
                    _nextLooseCheck = now + 2.0f;
                    MaintainLooseActors(now);
                    PruneTempBursts(now);
                }
                return;
            }

            // Animate shared holographic Phase Lemon scanline UV offset
            if (_phaseHoloMat != null)
            {
                if (now >= _holoJump)
                {
                    _holoJump = now + U.Rand(0.09f, 0.30f);
                    _holoOfs = new Vector2(U.Rand(0f, 1f), _holoOfs.y + U.Rand(-0.30f, 0.30f));
                }
                if (_phaseHoloMat.HasProperty("_UnlitColorMap"))
                    _phaseHoloMat.SetTextureOffset("_UnlitColorMap", new Vector2(_holoOfs.x, _holoOfs.y - now * 0.62f));
            }

            if (now >= _nextLooseCheck)
            {
                _nextLooseCheck = now + 0.5f;
                MaintainLooseActors(now);
                PruneConsumedFruitCache(now);
                PruneTempBursts(now);
            }

            bool isAuth = CoopCompat.IsIslandSpawnAuthority;
            const float NearDist2 = NearDist * NearDist;
            const float MidDist2 = MidDist * MidDist;

            for (int g = 0; g < _runtimes.Count; g++)
            {
                var rt = _runtimes[g];
                Vector3 nearPlayerPos = CoopCompat.NearestPlayerPos(rt.Info.WorldPos);
                float dx = rt.Info.WorldPos.x - nearPlayerPos.x;
                float dz = rt.Info.WorldPos.z - nearPlayerPos.z;
                float d2 = dx * dx + dz * dz;

                bool isNear = d2 <= NearDist2;
                bool isMid = !isNear && d2 <= MidDist2;

                if (!isNear)
                {
                    if (now < rt.NextTick) continue;
                    rt.NextTick = now + (isMid ? 0.085f : 1.0f);
                }

                bool doSlimeCheck = isNear && !rt.Info.IsTree && now >= rt.NextSlimeCheck;
                if (doSlimeCheck) rt.NextSlimeCheck = now + 0.25f;

                TickGroveSockets(rt, now, isNear, doSlimeCheck, isAuth);

                if (rt.Info.IsPhaseLemonTree && (isNear || d2 <= 38f * 38f))
                    TickPhaseLemonCrown(rt, now, isNear, isAuth);
            }
        }

        static void TickGroveSockets(GroveRuntime rt, float now, bool isNear, bool doSlimeCheck, bool isAuth)
        {
            for (int s = 0; s < rt.Sockets.Count; s++)
            {
                var sock = rt.Sockets[s];

                if (sock.State == SocketState.Empty)
                {
                    if (isAuth && Cfg.EnableFoods.Value && (sock.NeedsImmediateRepop || (sock.RegrowAt > 0f && now >= sock.RegrowAt)))
                    {
                        bool animate = !sock.NeedsImmediateRepop;
                        sock.NeedsImmediateRepop = false;
                        SpawnIntoSocket(rt, sock, animate);
                    }
                    continue;
                }

                var go = sock.Actor;
                if (go == null)
                {
                    // Captured directly into Beatrix's Vacpack or eaten by a slime
                    ClearSocketActorRefs(sock);
                    sock.State = SocketState.Empty;
                    sock.RegrowAt = now + U.Rand(RegrowMinSec, RegrowMaxSec);
                    continue;
                }

                var rb = sock.Rb;
                var vac = sock.Vac;
                var rc = sock.Rc;

                // --- Growing animation (0.15 -> 1.0 over 2.5 s) ---
                if (sock.State == SocketState.Growing)
                {
                    bool grabbedEarly = false;
                    if (vac != null)
                    {
                        try { grabbedEarly = vac.IsCaptive() || vac.IsHeld() || vac.IsLaunched(); } catch { }
                    }
                    if (grabbedEarly)
                    {
                        DetachSocket(rt, sock, vacPulled: true, now: now, isNear: isNear);
                        continue;
                    }

                    float t = Mathf.Clamp01((now - sock.GrowStart) / Mathf.Max(0.1f, sock.GrowDuration));
                    float smooth = t * t * (3f - 2f * t);
                    go.transform.localScale = sock.DefaultScale * Mathf.Lerp(0.15f, 1.0f, smooth);
                    HoldSteadyInSocket(go, rb, sock.WorldPos, sock.RestRot, hardPin: true);

                    if (t >= 1f)
                    {
                        go.transform.localScale = sock.DefaultScale;
                        sock.State = SocketState.Socketed;
                        sock.SpawnGraceUntil = now + 0.60f;
                        if (isNear)
                            Fx.Play("FX Slime Spawn", sock.WorldPos, 0.22f);
                    }
                    continue;
                }

                // --- Socketed (ripe & immediately harvestable!) ---
                bool vacPulled = false;
                if (vac != null)
                {
                    try { vacPulled = vac.IsCaptive() || vac.IsHeld() || vac.IsLaunched() || vac.Pending; } catch { }
                }

                if (vacPulled)
                {
                    DetachSocket(rt, sock, vacPulled: true, now: now, isNear: isNear);
                    continue;
                }

                // Far groves (> 28 m, unreachable by Vacpack!) and recently-spawned sockets stay hard-pinned
                // (still rb.isKinematic = false & vacOk!) so rebuilds/teleports/low-rate ticks NEVER cause mass detachment storms!
                bool inGrace = now < sock.SpawnGraceUntil;
                if (!isNear || inGrace)
                {
                    HoldSteadyInSocket(go, rb, sock.WorldPos, sock.RestRot, hardPin: true);
                    if (now >= sock.NextFreshRefresh)
                    {
                        sock.NextFreshRefresh = now + 25f;
                        RefreshUnharvestedFreshness(rc);
                    }
                    continue;
                }

                bool forcePulled = false;
                if (rb != null && !rb.isKinematic)
                {
                    float vel2 = rb.linearVelocity.sqrMagnitude;
                    float disp2 = (go.transform.position - sock.WorldPos).sqrMagnitude;
                    float velThresh = sock.IsTreeSocket ? DetachVelSq : DetachSoilVelSq;
                    float dispThresh = sock.IsTreeSocket ? DetachDispSq : DetachSoilDispSq;
                    forcePulled = vel2 > velThresh || disp2 > dispThresh;
                }

                bool slimeTouched = !forcePulled && doSlimeCheck && IsHungrySlimeTouching(sock.WorldPos);

                if (forcePulled || slimeTouched)
                {
                    DetachSocket(rt, sock, vacPulled: false, now: now, isNear: isNear);
                    continue;
                }

                // Keep resting gently in socket with zero gravity (eliminates downhill rolling & branch drops!)
                HoldSteadyInSocket(go, rb, sock.WorldPos, sock.RestRot, hardPin: false);

                // Keep unharvested foods fresh so they never rot while waiting on the tree/soil bed
                if (now >= sock.NextFreshRefresh)
                {
                    sock.NextFreshRefresh = now + 25f;
                    RefreshUnharvestedFreshness(rc);
                }
            }
        }

        static void HoldSteadyInSocket(GameObject go, Rigidbody rb, Vector3 targetPos, Quaternion targetRot, bool hardPin)
        {
            if (go == null || rb == null || rb.isKinematic) return;
            if (rb.useGravity) rb.useGravity = false;
            if (Mathf.Abs(rb.linearDamping - RestingLinearDamping) > 0.05f) rb.linearDamping = RestingLinearDamping;
            if (Mathf.Abs(rb.angularDamping - RestingAngularDamping) > 0.05f) rb.angularDamping = RestingAngularDamping;

            if (hardPin)
            {
                go.transform.SetPositionAndRotation(targetPos, targetRot);
                rb.position = targetPos;
                rb.rotation = targetRot;
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
                return;
            }

            Vector3 err = targetPos - go.transform.position;
            float errSq = err.sqrMagnitude;
            if (errSq > 0.0004f)
            {
                // Soft restoring velocity capped at 0.30 m/s (well below DetachVelSq = 0.35 -> 0.59 m/s!)
                Vector3 corr = err * 5.0f;
                if (corr.sqrMagnitude > 0.09f) corr = corr.normalized * 0.30f;
                rb.linearVelocity = Vector3.Lerp(rb.linearVelocity, corr, 0.35f);
            }
            else if (rb.linearVelocity.sqrMagnitude < 0.04f)
            {
                rb.linearVelocity *= 0.5f;
            }

            // Gently preserve upright soil stance / natural branch hang
            Quaternion curRot = go.transform.rotation;
            if (Quaternion.Angle(curRot, targetRot) > 2.5f)
                go.transform.rotation = Quaternion.Slerp(curRot, targetRot, 0.20f);
            rb.angularVelocity *= 0.45f;
        }

        static void DetachSocket(GroveRuntime rt, FoodSocket sock, bool vacPulled, float now, bool isNear)
        {
            var go = sock.Actor;
            var rb = sock.Rb;
            var rc = sock.Rc;
            Vector3 pos = go != null ? go.transform.position : sock.WorldPos;
            string foodIdent = sock.FoodIdent;
            IntPtr ptr = sock.ActorPtr;
            Vector3 defScale = sock.DefaultScale;
            float origDrag = sock.OrigDrag;
            float origAngDrag = sock.OrigAngDrag;

            ClearSocketActorRefs(sock);
            sock.State = SocketState.Empty;
            sock.RegrowAt = now + U.Rand(RegrowMinSec, RegrowMaxSec);

            if (go != null)
            {
                RestoreDetachedPhysics(go, defScale, origDrag, origAngDrag);
                if (!vacPulled && rb != null && !rb.isKinematic)
                {
                    // Gentle vanilla-style pop when nudged/plucked by a slime or impact
                    rb.linearVelocity += Vector3.up * (sock.IsTreeSocket ? 0.55f : 1.35f);
                    rb.angularVelocity += UnityEngine.Random.insideUnitSphere * 2.2f;
                }

                // Track detached food as loose island actor so CleanupForSave cleans it if Beatrix leaves it behind
                if (ptr != IntPtr.Zero && _managedPtrs.Add(ptr))
                {
                    _loose.Add(new LooseFoodEntry
                    {
                        Go = go,
                        Ptr = ptr,
                        FoodIdent = foodIdent,
                        DetachedAt = now,
                        SourceTree = sock.IsTreeSocket ? rt : null,
                        RestoreTreeCol = sock.IsTreeSocket,
                    });
                }
                else if (sock.IsTreeSocket)
                {
                    SetIgnoreTreeCollisions(rt, go, false);
                }
            }

            if (isNear)
            {
                PlayHarvestPop(rc, pos);
                Fx.Play("FX Slime Spawn", pos, 0.24f);
            }
        }

        static void RestoreNativeHibernation(GameObject go)
        {
            if (IsDead(go)) return;
            try
            {
                var rm = go.GetComponent<RegionMember>();
                if (U.Alive(rm))
                {
                    if (rm._hibernating) rm.Unhibernate();
                    rm.CanHibernate = true;
                }
            }
            catch { }
        }

        static void RestoreDetachedPhysics(GameObject go, Vector3 defaultScale, float origDrag, float origAngDrag)
        {
            if (IsDead(go)) return;
            try
            {
                if (defaultScale.sqrMagnitude > 1e-6f)
                    go.transform.localScale = defaultScale;
            }
            catch { }
            try
            {
                var vac = go.GetComponent<Vacuumable>();
                bool vacControlled = U.Alive(vac) && (vac.IsCaptive() || vac.IsHeld());
                var rb = go.GetComponent<Rigidbody>();
                if (U.Alive(rb))
                {
                    rb.isKinematic = false;
                    if (!vacControlled) rb.useGravity = true;
                    rb.linearDamping = origDrag;
                    rb.angularDamping = origAngDrag;
                    rb.WakeUp();
                }
            }
            catch { }
        }

        static void RefreshUnharvestedFreshness(ResourceCycle rc)
        {
            if (rc == null) return;
            try
            {
                var td = SceneContext.Instance != null ? SceneContext.Instance.TimeDirector : null;
                var model = rc._model;
                if (td == null || model == null) return;
                if (model.state == ResourceCycle.State.EDIBLE)
                    model.progressTime = td.HoursFromNow(Mathf.Max(6f, rc.EdibleGameHours));
            }
            catch { }
        }

        static bool IsHungrySlimeTouching(Vector3 socketPos)
        {
            try
            {
                var cols = Physics.OverlapSphere(socketPos, 0.78f, U.SlimeMask, QueryTriggerInteraction.Ignore);
                if (cols == null || cols.Length == 0) return false;
                for (int i = 0; i < cols.Length; i++)
                {
                    var c = cols[i];
                    if (c == null) continue;
                    var go = c.attachedRigidbody != null ? c.attachedRigidbody.gameObject : c.gameObject;
                    if (go == null) continue;
                    var emo = go.GetComponent<SlimeEmotions>();
                    if (emo != null && U.IsHungry(emo)) return true;
                }
            }
            catch { }
            return false;
        }

        static void PlayHarvestPop(ResourceCycle rc, Vector3 pos)
        {
            try
            {
                SECTR_AudioCue cue = (rc != null && rc.ReleaseCue != null) ? rc.ReleaseCue : GetFallbackPopCue();
                if (cue != null) Snd.PlayThrottled(cue, pos, "islandFoodPop", 0.08f);
            }
            catch { }
        }

        static SECTR_AudioCue GetFallbackPopCue()
        {
            if (_fallbackPopCue != null) return _fallbackPopCue;
            if (_fallbackPopLookedUp) return null;
            _fallbackPopLookedUp = true;
            foreach (var name in new[] { "CarrotVeggie", "PogoFruit", "OcaocaVeggie", "ParsnipVeggie" })
            {
                var it = FindFoodIdentType(name);
                var rc = (it != null && it.prefab != null) ? it.prefab.GetComponent<ResourceCycle>() : null;
                if (rc != null && rc.ReleaseCue != null)
                {
                    _fallbackPopCue = rc.ReleaseCue;
                    return _fallbackPopCue;
                }
            }
            return null;
        }

        // ------------------------------------------------------------------ Phase Lemon crown phasing gameplay

        static void TickPhaseLemonCrown(GroveRuntime rt, float now, bool isNear, bool isAuth)
        {
            bool recharging = now < rt.PhaseRechargeUntil;

            // 1. Animate the 2 shimmering phasing lemons on the branches (SR1-style solid flicker + holo shell)
            for (int i = 0; i < rt.PhasingSlots.Count; i++)
            {
                var slot = rt.PhasingSlots[i];
                if (slot.Root == null) continue;
                if (recharging)
                {
                    float remain = rt.PhaseRechargeUntil - now;
                    if (remain > 2.0f)
                    {
                        if (slot.Root.activeSelf) slot.Root.SetActive(false);
                    }
                    else
                    {
                        if (!slot.Root.activeSelf) slot.Root.SetActive(true);
                        float t = Mathf.Clamp01(1f - remain / 2.0f);
                        slot.Root.transform.localScale = Vector3.one * (slot.BaseScale * Mathf.Lerp(0.15f, 1.0f, t));
                        if (slot.SolidRenderer != null) slot.SolidRenderer.enabled = false;
                    }
                    continue;
                }

                if (!slot.Root.activeSelf)
                {
                    slot.Root.SetActive(true);
                    slot.Root.transform.localScale = Vector3.one * slot.BaseScale;
                }

                if (slot.SolidRenderer != null && now >= slot.NextFlicker)
                {
                    slot.SolidOn = !slot.SolidOn;
                    slot.NextFlicker = now + (slot.SolidOn ? U.Rand(0.05f, 0.16f) : U.Rand(0.35f, 1.35f));
                    slot.SolidRenderer.enabled = slot.SolidOn;
                }
            }

            if (!isNear || !isAuth || recharging || now < rt.PhaseCooldownUntil) return;

            // 2. Detect thrown non-lemon fruits (PogoFruit, CuberryFruit, etc.) entering the Phase Lemon tree crown!
            if (_crownFruitMask < 0)
                _crownFruitMask = (1 << Layers.Actor) | (1 << Layers.Launched) | (1 << 11);

            Collider[] hits = null;
            try { hits = Physics.OverlapSphere(rt.CrownCenter, 2.65f, _crownFruitMask, QueryTriggerInteraction.Ignore); }
            catch { return; }
            if (hits == null || hits.Length == 0) return;

            for (int i = 0; i < hits.Length; i++)
            {
                var col = hits[i];
                if (col == null || col.isTrigger) continue;
                var rb = col.attachedRigidbody;
                var go = rb != null ? rb.gameObject : col.gameObject;
                if (go == null) continue;

                IntPtr ptr = go.Pointer;
                if (_socketedPtrs.Contains(ptr)) continue; // never consume another tree's still-hanging fruit
                if (_recentConsumedFruits.TryGetValue(ptr, out float until) && now < until) continue;

                var ida = go.GetComponent<IdentifiableActor>();
                var t = ida != null ? ida.identType : null;
                if (t == null) continue;
                if (string.Equals(t.name, "LemonFruit", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.name, "LemonPhase", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool isFruit = false;
                try { isFruit = Library.fruits != null && Library.fruits.IsMember(t); } catch { }
                if (!isFruit) continue;

                var vac = go.GetComponent<Vacuumable>();
                if (vac != null)
                {
                    try { if (vac.IsHeld() || vac.IsCaptive()) continue; } catch { }
                }

                var rc = go.GetComponent<ResourceCycle>();
                if (rc != null)
                {
                    try { if (rc.GetState() == ResourceCycle.State.ROTTEN) continue; } catch { }
                }

                // Valid edible non-lemon fruit hit the crown -> phase it out & drop a bonus shower of 2 ripe Phase Lemons!
                TriggerPhaseLemonBonusShower(rt, go, ptr, now);
                break;
            }
        }

        static Material GetPhaseBurstMat()
        {
            if (Fx.HealthyMaterial(_phaseBurstMat)) return _phaseBurstMat;
            _phaseBurstMat = null;
            var m = Mat.Clone("IslandPhaseBurst", "Gold Slime Sparkle");
            if (m != null)
            {
                var starTex = Res.Tex("fx_star4", false, false);
                if (starTex != null) m.Tx("_MainTex", starTex);
                m.Col("_TintColor", new Color(1.00f, 0.90f, 0.36f, 0.92f));
                if (Fx.HealthyMaterial(m)) _phaseBurstMat = m;
            }
            return _phaseBurstMat;
        }

        static void PlayGoldenQuantumBurst(Transform hostParent, Vector3 worldPos, float scale, bool includeDespawn)
        {
            Fx.Play("FX Stars", worldPos, scale);
            Fx.Play(includeDespawn ? "FX Despawn" : "FX Slime Spawn", worldPos, scale * 0.65f);

            var burstMat = GetPhaseBurstMat();
            if (burstMat == null || hostParent == null) return;
            try
            {
                var holder = new GameObject("PhaseQuantumBurst");
                holder.transform.SetParent(hostParent, false);
                holder.transform.position = worldPos;
                var ps = Gfx.Sparkles("GoldenQuantumSparks", holder.transform, Vector3.zero, burstMat,
                    new Color(1.00f, 0.92f, 0.36f, 1f), new Color(0.50f, 0.96f, 1.00f, 1f),
                    0f, 0.75f, 0.10f * scale, 0.24f * scale, 0.55f * scale, 32, 2.4f);
                if (ps != null)
                {
                    var main = ps.main;
                    main.loop = false;
                    ps.Emit(22);
                    _tempBursts.Add((holder, Time.time + 1.15f));
                }
                else
                {
                    Object.Destroy(holder);
                }
            }
            catch { }
        }

        static void PruneTempBursts(float now)
        {
            for (int i = _tempBursts.Count - 1; i >= 0; i--)
            {
                var (go, exp) = _tempBursts[i];
                if (go == null || now >= exp)
                {
                    if (go != null) try { Object.Destroy(go); } catch { }
                    _tempBursts.RemoveAt(i);
                }
            }
        }

        static void TriggerPhaseLemonBonusShower(GroveRuntime rt, GameObject thrownFruit, IntPtr thrownPtr, float now)
        {
            rt.PhaseCooldownUntil = now + 1.5f;
            rt.PhaseRechargeUntil = now + PhaseRechargeSec;
            _recentConsumedFruits[thrownPtr] = now + 3.0f;

            Vector3 fruitPos = thrownFruit.transform.position;
            Transform burstParent = rt.Host != null ? rt.Host.transform : (ClassicIsland.IslandRoot != null ? ClassicIsland.IslandRoot.transform : null);
            PlayGoldenQuantumBurst(burstParent, fruitPos, 0.85f, includeDespawn: true);
            SafeDestroyActor(thrownFruit, "ClassicSlimes.IslandPhaseCrown");
            Snd.PlayThrottled(Snd.QuantumWarp, rt.CrownCenter, "islandPhaseSwap", 0.30f);

            var lemonType = FindFoodIdentType("LemonFruit");
            if (lemonType == null || lemonType.prefab == null) return;

            int dropCount = Math.Max(2, rt.PhasingSlots.Count);
            for (int i = 0; i < dropCount; i++)
            {
                Vector3 dropPos;
                if (i < rt.PhasingSlots.Count)
                    dropPos = rt.PhasingSlots[i].WorldPos;
                else
                    dropPos = rt.CrownCenter + new Vector3(U.Rand(-1.1f, 1.1f), U.Rand(-0.2f, 0.3f), U.Rand(-1.1f, 1.1f));

                var lemon = Foods.SpawnActor(lemonType, dropPos, Quaternion.Euler(0f, U.Rand(0f, 360f), 0f));
                if (lemon == null) continue;
                Foods.FixLemon(lemon, false);
                PrepareGroveFoodActor(lemon, out var lrb, out _, out _, out _, out _);
                SetIgnoreTreeCollisions(rt, lemon, true);

                Vector3 outward = dropPos - rt.Info.WorldPos;
                outward.y = 0f;
                outward = outward.sqrMagnitude > 0.04f ? outward.normalized : new Vector3(U.Rand(-1f, 1f), 0f, U.Rand(-1f, 1f)).normalized;

                if (lrb != null && !lrb.isKinematic)
                {
                    lrb.useGravity = true;
                    lrb.linearVelocity = outward * U.Rand(1.4f, 2.3f) + Vector3.up * U.Rand(1.3f, 2.1f);
                    lrb.angularVelocity = UnityEngine.Random.insideUnitSphere * 4.0f;
                }

                PlayGoldenQuantumBurst(burstParent, dropPos, 0.80f, includeDespawn: false);

                IntPtr lptr = lemon.Pointer;
                if (lptr != IntPtr.Zero && _managedPtrs.Add(lptr))
                {
                    _loose.Add(new LooseFoodEntry
                    {
                        Go = lemon,
                        Ptr = lptr,
                        FoodIdent = "LemonFruit",
                        DetachedAt = now,
                        SourceTree = rt,
                        RestoreTreeCol = true,
                    });
                }
            }

            PhaseCrownSwaps++;
            if (Diag.Enabled)
                Log.Msg($"[island-groves] Phase Lemon crown swap #{PhaseCrownSwaps} at {rt.Info.Id}: dropped {dropCount} ripe LemonFruit");
        }

        // ------------------------------------------------------------------ loose detached actor hygiene

        static void MaintainLooseActors(float now)
        {
            float seaFloorY = ClassicIsland.IslandOrigin.y + 0.55f;
            for (int i = _loose.Count - 1; i >= 0; i--)
            {
                var e = _loose[i];
                if (IsDead(e.Go))
                {
                    _managedPtrs.Remove(e.Ptr);
                    _loose.RemoveAt(i);
                    continue;
                }
                if (e.RestoreTreeCol && (now - e.DetachedAt >= 0.35f || IsHeldOrOffIsland(e.Go)))
                {
                    SetIgnoreTreeCollisions(e.SourceTree, e.Go, false);
                    e.RestoreTreeCol = false;
                }
                if (IsHeldOrOffIsland(e.Go))
                {
                    RestoreNativeHibernation(e.Go);
                    _managedPtrs.Remove(e.Ptr);
                    _loose.RemoveAt(i);
                    continue;
                }
                // Clean up loose fruits that tumbled into the Slime Sea below island shoreline (relative to IslandOrigin.y = -7.0!)
                if (e.Go.transform.position.y < seaFloorY)
                {
                    _managedPtrs.Remove(e.Ptr);
                    _loose.RemoveAt(i);
                    SafeDestroyActor(e.Go, "ClassicSlimes.IslandGroveSeaClean");
                }
            }

            // Cap uncollected loose detached foods so long sessions never accumulate hundreds of rigidbodies
            while (_loose.Count > MaxLooseFoods)
            {
                var oldest = _loose[0];
                _loose.RemoveAt(0);
                _managedPtrs.Remove(oldest.Ptr);
                if (oldest.Go != null && !IsHeldOrOffIsland(oldest.Go))
                    SafeDestroyActor(oldest.Go, "ClassicSlimes.IslandGroveLooseCap");
            }
        }

        static void PruneConsumedFruitCache(float now)
        {
            if (_recentConsumedFruits.Count == 0) return;
            List<IntPtr> drop = null;
            foreach (var kv in _recentConsumedFruits)
            {
                if (kv.Value <= now)
                {
                    drop ??= new List<IntPtr>();
                    drop.Add(kv.Key);
                }
            }
            if (drop != null)
            {
                for (int i = 0; i < drop.Count; i++)
                    _recentConsumedFruits.Remove(drop[i]);
            }
        }

        // ------------------------------------------------------------------ helpers & diagnostics

        static string ResolveFoodIdent(string kind, string biome)
        {
            string k = (kind ?? "").ToLowerInvariant();
            if (k.Contains("oca")) return "OcaocaVeggie";
            if (k.Contains("parsnip")) return "ParsnipVeggie";
            if (k.Contains("carrot")) return "CarrotVeggie";
            if (k.Contains("lemon")) return "LemonFruit";
            if (k.Contains("pogo")) return "PogoFruit";
            if (k.Contains("cuberry")) return "CuberryFruit";
            string b = (biome ?? "").ToLowerInvariant();
            if (b.Contains("rad")) return "OcaocaVeggie";
            if (b.Contains("quantum")) return "LemonFruit";
            if (b.Contains("mosaic")) return "ParsnipVeggie";
            return null;
        }

        static IdentifiableType FindFoodIdentType(string identName)
        {
            if (string.IsNullOrEmpty(identName)) return null;
            if (_foodIdentCache.TryGetValue(identName, out var cached) && cached != null) return cached;
            var spec = Foods.All.FirstOrDefault(f => string.Equals(f.Ident, identName, StringComparison.OrdinalIgnoreCase));
            if (spec != null && spec.Type != null)
            {
                _foodIdentCache[identName] = spec.Type;
                return spec.Type;
            }
            foreach (var it in Resources.FindObjectsOfTypeAll<IdentifiableType>())
            {
                if (it != null && string.Equals(it.name, identName, StringComparison.OrdinalIgnoreCase))
                {
                    _foodIdentCache[identName] = it;
                    return it;
                }
            }
            return null;
        }

        static bool IsDead(GameObject go) => ReferenceEquals(go, null) || go.WasCollected || go == null;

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

        static void SafeDestroyActor(GameObject go, string source)
        {
            if (IsDead(go)) return;
            try { CoopCompat.DestroySharedActor(go, source, true); }
            catch { try { Object.Destroy(go); } catch { } }
            try { if (!IsDead(go)) go.SetActive(false); } catch { }
        }

        public static string SummaryFragment()
        {
            int socketed = 0, growing = 0, loose = 0;
            for (int g = 0; g < _runtimes.Count; g++)
            {
                var rt = _runtimes[g];
                for (int s = 0; s < rt.Sockets.Count; s++)
                {
                    var sock = rt.Sockets[s];
                    if (sock.Actor == null) continue;
                    if (sock.State == SocketState.Socketed) socketed++;
                    else if (sock.State == SocketState.Growing) growing++;
                }
            }
            for (int i = 0; i < _loose.Count; i++)
                if (_loose[i].Go != null) loose++;
            return $"groves={Groves.Count} foods={socketed + growing + loose}(sock={socketed},grow={growing},loose={loose})";
        }

        public static bool TryGetNearestSocket(bool wantTree, Vector3 refPos, out Vector3 worldPos, out string foodIdent, out GameObject actor)
        {
            worldPos = Vector3.zero;
            foodIdent = null;
            actor = null;
            float bestD2 = float.MaxValue;
            for (int g = 0; g < _runtimes.Count; g++)
            {
                var rt = _runtimes[g];
                if (rt.Info.IsTree != wantTree) continue;
                for (int s = 0; s < rt.Sockets.Count; s++)
                {
                    var sock = rt.Sockets[s];
                    if (sock.State != SocketState.Socketed || sock.Actor == null) continue;
                    float d2 = (sock.WorldPos - refPos).sqrMagnitude;
                    if (d2 < bestD2)
                    {
                        bestD2 = d2;
                        worldPos = sock.WorldPos;
                        foodIdent = sock.FoodIdent;
                        actor = sock.Actor;
                    }
                }
            }
            return actor != null;
        }

        public static string FoodCheckReport()
        {
            int soilTot = 0, branchTot = 0, lemonTrees = 0, compTrees = 0, carrotBeds = 0, veggieBeds = 0;
            int tot = 0, edible = 0, vacOk = 0, nonKin = 0;
            int sockCount = 0, growCount = 0, emptyCount = 0, looseCount = 0, rolledCount = 0;
            float maxDrift = 0f;
            var byKind = new SortedDictionary<string, int>(StringComparer.Ordinal);

            void InspectFood(GameObject go, string ident, bool checkDrift, Vector3 socketPos)
            {
                if (go == null) return;
                tot++;
                byKind[ident] = byKind.TryGetValue(ident, out int c) ? c + 1 : 1;
                try
                {
                    var rc = go.GetComponent<ResourceCycle>();
                    if (rc == null || rc.GetState() == ResourceCycle.State.EDIBLE) edible++;
                    var vac = go.GetComponent<Vacuumable>();
                    if (vac != null && vac.enabled && !vac.IsHeld()) vacOk++;
                    var rb = go.GetComponent<Rigidbody>();
                    if (rb != null && !rb.isKinematic) nonKin++;
                    if (checkDrift)
                    {
                        float d = Vector3.Distance(go.transform.position, socketPos);
                        if (d > maxDrift) maxDrift = d;
                        if (d > 0.35f) rolledCount++;
                    }
                }
                catch { }
            }

            for (int g = 0; g < _runtimes.Count; g++)
            {
                var rt = _runtimes[g];
                if (rt.Info.IsPhaseLemonTree) lemonTrees++;
                else if (rt.Info.IsTree) compTrees++;
                else if (string.Equals(rt.Info.FoodIdent, "CarrotVeggie", StringComparison.OrdinalIgnoreCase)) carrotBeds++;
                else veggieBeds++;

                for (int s = 0; s < rt.Sockets.Count; s++)
                {
                    var sock = rt.Sockets[s];
                    if (sock.IsTreeSocket) branchTot++;
                    else soilTot++;

                    if (sock.Actor == null || sock.State == SocketState.Empty)
                    {
                        emptyCount++;
                        continue;
                    }
                    if (sock.State == SocketState.Growing) growCount++;
                    else sockCount++;
                    InspectFood(sock.Actor, sock.FoodIdent, sock.State == SocketState.Socketed, sock.WorldPos);
                }
            }

            for (int i = 0; i < _loose.Count; i++)
            {
                var e = _loose[i];
                if (e.Go == null || IsHeldOrOffIsland(e.Go)) continue;
                looseCount++;
                InspectFood(e.Go, e.FoodIdent, false, Vector3.zero);
            }

            var sb = new StringBuilder(256);
            sb.Append($"foodcheck groves={Groves.Count}(veg={veggieBeds},carrot={carrotBeds},lemon={lemonTrees},comp={compTrees})");
            sb.Append($" sockets={soilTot + branchTot}(soil={soilTot},branch={branchTot})");
            sb.Append($" foods={tot} edible={edible} vacOk={vacOk} dynRb={nonKin}");
            sb.Append($" state(sock={sockCount},grow={growCount},empty={emptyCount},loose={looseCount})");
            sb.Append($" maxDrift={maxDrift:F2}m rolled={rolledCount} phaseSwaps={PhaseCrownSwaps}");
            sb.Append(" [").Append(string.Join(", ", byKind.Select(kv => $"{kv.Key}x{kv.Value}"))).Append(']');
            string summary = sb.ToString();

            try
            {
                var detail = new StringBuilder(4096);
                detail.AppendLine(summary);
                for (int g = 0; g < _runtimes.Count; g++)
                {
                    var rt = _runtimes[g];
                    var gp = rt.Info.WorldPos;
                    detail.AppendLine($"  grove[{g}] {rt.Info.Id} ident={rt.Info.FoodIdent} biome={rt.Info.Biome} tree={rt.Info.IsTree} lemon={rt.Info.IsPhaseLemonTree} pos=({gp.x:F1},{gp.y:F2},{gp.z:F1}) sockets={rt.Sockets.Count} realJoints={rt.RealJointsUsed} canopyH={rt.CanopyHeight:F2}m phaseVis={rt.PhasingSlots.Count}");
                    for (int s = 0; s < rt.Sockets.Count; s++)
                    {
                        var sock = rt.Sockets[s];
                        float drift = sock.Actor != null ? Vector3.Distance(sock.Actor.transform.position, sock.WorldPos) : -1f;
                        bool kin = sock.Rb != null && sock.Rb.isKinematic;
                        bool grav = sock.Rb != null && sock.Rb.useGravity;
                        detail.AppendLine($"    sock[{s}] {(sock.IsTreeSocket ? "branch" : "soil")} {sock.State} pos=({sock.WorldPos.x:F1},{sock.WorldPos.y:F2},{sock.WorldPos.z:F1}) gY={sock.GroundY:F2} drift={drift:F2}m kin={kin} grav={grav}");
                    }
                }
                File.WriteAllText(Path.Combine(Diag.Dir, "islandfoods.txt"), detail.ToString());
            }
            catch { }

            return summary;
        }
    }
}
