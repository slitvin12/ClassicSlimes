using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using HarmonyLib;
using Il2Cpp;
using Il2CppKinematicCharacterController;
using Il2CppMonomiPark.KFC.FirstPerson;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Persist;
using Il2CppMonomiPark.SlimeRancher.Player;
using Il2CppMonomiPark.SlimeRancher.Player.CharacterController;
using Il2CppMonomiPark.SlimeRancher.SceneManagement;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// Classic Island (v1.4.0): a handcrafted multi-biome offshore sanctuary hosted inside ConservatoryFields
    /// with a two-way Ancient Portal linking the Conservatory to Arrival Cove, 5 Classic Slime biomes,
    /// harvestable SR1 food groves, Quicksilver energy boost arches, and 100% save-safe lifecycle.
    /// </summary>
    public static class ClassicIsland
    {
        public const string HostSceneGroup = "ConservatoryFields";
        public static float IslandRadius { get; private set; } = 320f;
        public static float IslandBoundSphere => IslandRadius + 90f;

        // Public reflection & interop surface (zero-dependency contract for Creator Toolkit / SlimeMap)
        public static bool IsIslandEnabled => Cfg.ClassicIsland != null && Cfg.ClassicIsland.Value;
        public static bool IsIslandBuilt => Built && IslandRoot != null && TerrainCollider != null;
        public static Vector3 WorldOrigin => IslandOrigin;
        public static float WorldRadius => IslandRadius;
        public static Vector3 ConservatoryPortalPosition => ConservatoryPortalPos;
        public static Vector3 ConservatoryPortalSafeLanding => SafeConservatoryReturnPos;
        public static float ConservatoryPortalLandingYaw => SafeConservatoryReturnYaw;
        public static string ActiveBiomeId => GetActiveBiomeId();

        // Public Quicksilver circuit flow API (world-space closed loop for QuicksilverSlime racing)
        public static Vector3[] QuicksilverTrackWaypoints { get; private set; } = Array.Empty<Vector3>();
        public static Vector3[] QuicksilverTrackTangents { get; private set; } = Array.Empty<Vector3>();
        public static float QuicksilverTrackWidth { get; private set; } = 10.0f;

        // Verified clean offshore origins for the 640x640 m (radius 320 m) island (459..538 m open-sea clearance from all vanilla zones).
        // Y is dynamically set to SR2's native Slime Sea level (SeaPlaneRender.position.y ≈ -7.0) at build time!
        static readonly Vector3[] OffshoreCandidates =
        {
            new Vector3(1560f, -7f, -160f),
            new Vector3(1600f, -7f, -240f),
            new Vector3(1520f, -7f, -240f),
            new Vector3(1640f, -7f, -120f),
            new Vector3(1450f, -7f, -220f),
        };

        // Verified scenic, minute-1 unlocked outdoor Conservatory coastal overlooks (outside the glass dome & >= 36 m from all LandPlots)
        static readonly (string Label, Vector3 Pos, float Yaw)[] ScenicConservatoryPortalSpots =
        {
            ("SW Ocean Cliff Promontory", new Vector3(466.5f, 17.2f, 272.0f), 48f),
            ("Conservatory Bluff Sanctuary", new Vector3(584.5f, 14.8f, 402.5f), 225f),
            ("South Teleporter Overlook", new Vector3(531.5f, 17.1f, 256.5f), 12f),
            ("Lower West Coastal Plateau", new Vector3(440.5f, 6.6f, 286.0f), 65f),
        };

        public sealed class SpotEntry
        {
            public string Id;
            public string Kind;
            public string Biome;
            public Vector3 LocalPos;
            public Vector3 Normal = Vector3.up;
            public Vector3 Tangent = Vector3.forward;
            public float Yaw;
            public float Scale = 1f;
            public float Radius = 4.5f;
        }

        public sealed class BiomeZone
        {
            public string Key;
            public string TitleRu;
            public string TitleEn;
            public string SubRu;
            public string SubEn;
            public Vector3 LocalCenter;
            public float Radius;
            public float DefaultYaw;
            public bool HasVantage;
            public Vector3 LocalVantage;
            public float VantageYaw;
            public Color Accent;
        }

        public static Vector3 IslandOrigin { get; private set; } = new Vector3(1560f, -7f, -160f);
        public static bool Built { get; private set; }
        public static GameObject IslandRoot { get; private set; }
        public static GameObject ConservatoryPortalRoot { get; private set; }
        public static MeshCollider TerrainCollider { get; private set; }
        public static int SurfaceMeshCount { get; private set; }

        public static Vector3 ConservatoryPortalPos { get; private set; }
        public static float ConservatoryPortalYaw { get; private set; }
        public static Vector3 SafeConservatoryReturnPos { get; private set; } = new Vector3(469.8f, 17.4f, 274.9f);
        public static float SafeConservatoryReturnYaw { get; private set; } = 48f;

        public static Vector3 IslandPortalPos { get; private set; }
        public static float IslandPortalYaw { get; private set; }
        public static Vector3 IslandArrivalPos { get; private set; }
        public static float IslandArrivalYaw { get; private set; }

        // Manifest data (populated from embedded classic_island_manifest.json with builtin defaults)
        public static Vector3 LocalArrivalPortal = new Vector3(0f, 3.8f, -64.5f);
        public static float LocalArrivalPortalYaw = 0f;
        public static Vector3 LocalArrivalSpawn = new Vector3(0f, 3.8f, -56.5f);
        public static float LocalArrivalSpawnYaw = 0f;
        public static readonly List<SpotEntry> ManifestProps = new();
        public static readonly List<SpotEntry> ManifestRuinArches = new();
        public static readonly List<SpotEntry> ManifestWayposts = new();
        public static readonly List<SpotEntry> ManifestFlora = new();
        public static readonly List<SpotEntry> ManifestCliffs = new();
        public static readonly List<SpotEntry> ManifestFoods = new();
        public static readonly List<SpotEntry> ManifestGates = new();
        public static readonly List<SpotEntry> ManifestSlimeClusters = new();
        public static readonly List<(Vector3 pos, Vector3 tan)> ManifestTrackWaypoints = new();
        public static readonly List<List<Vector3>> ManifestPaths = new();
        public static readonly List<SpotEntry> ManifestPathBorders = new();
        public static readonly List<SpotEntry> ManifestMapNodes = new();
        public static int MinimapGridSize { get; private set; } = 64;
        public static float MinimapMinY { get; private set; } = -20f;
        public static float MinimapMaxY { get; private set; } = 56f;
        public static float[] MinimapHeights { get; private set; } = Array.Empty<float>();
        static string _minimapHeightsJson = "[]";
        public static bool ManifestLoaded { get; private set; }
        public static string ManifestSource { get; private set; } = "builtin-defaults";

        public static readonly BiomeZone[] Biomes =
        {
            new BiomeZone
            {
                Key = "cove", TitleRu = "Остров Классики — Бухта Прибытия", TitleEn = "Classic Island — Arrival Cove",
                SubRu = "Древний портал и солнечный берег", SubEn = "Ancient Portal & Sunlit Shore",
                LocalCenter = new Vector3(0f, 3.8f, -58.5f), Radius = 16f, DefaultYaw = 0f,
                Accent = new Color(0.95f, 0.80f, 0.52f, 1f)
            },
            new BiomeZone
            {
                Key = "rad", TitleRu = "Изумрудный Рад-Кратер", TitleEn = "Emerald Rad Crater",
                SubRu = "Радиоактивные слаймы и грядки Ока-оки", SubEn = "Rad Slimes & Oca Oca Groves",
                LocalCenter = new Vector3(-31.5f, 6.61f, -14.0f), Radius = 16f, DefaultYaw = 270f,
                Accent = new Color(0.22f, 0.90f, 0.36f, 1f)
            },
            new BiomeZone
            {
                Key = "quantum", TitleRu = "Древние Квантовые Руины", TitleEn = "Quantum Ancient Ruins",
                SubRu = "Квантовые слаймы и деревья фазового лимона", SubEn = "Quantum Slimes & Phase Lemon Trees",
                LocalCenter = new Vector3(32.5f, 12.38f, -6.5f), Radius = 16f, DefaultYaw = 0f,
                Accent = new Color(0.98f, 0.80f, 0.25f, 1f)
            },
            new BiomeZone
            {
                Key = "mosaic", TitleRu = "Хрустальная Вершина Мозаики", TitleEn = "Mosaic Crystal Summit",
                SubRu = "Мозаичные слаймы, призмы и серебряный пастернак", SubEn = "Mosaic Slimes, Prisms & Silver Parsnips",
                LocalCenter = new Vector3(0f, 21.0f, 18.0f), Radius = 17f, DefaultYaw = 0f,
                Accent = new Color(0.98f, 0.64f, 0.84f, 1f)
            },
            new BiomeZone
            {
                Key = "quicksilver", TitleRu = "Каньонный Трек Ртути", TitleEn = "Quicksilver Canyon Circuit",
                SubRu = "Ртутные слаймы и скоростные энерговрата", SubEn = "Quicksilver Slimes & Speed Energy Gates",
                LocalCenter = new Vector3(0f, 13.10f, 68.0f), Radius = 14f, DefaultYaw = -90f,
                Accent = new Color(0.58f, 0.86f, 0.98f, 1f)
            },
            new BiomeZone
            {
                Key = "glitch", TitleRu = "Аномальное Ущелье Глитча", TitleEn = "Glitch Anomaly Gorge",
                SubRu = "Глючные слаймы и кристаллы аномалий", SubEn = "Glitch Slimes & Anomaly Crystals",
                LocalCenter = new Vector3(-31.0f, 10.57f, 34.0f), Radius = 15f, DefaultYaw = 325f,
                Accent = new Color(0.24f, 0.94f, 0.96f, 1f)
            },
        };

        static MelonLogger.Instance Log => ClassicSlimesMod.Log;

        // Runtime state
        static bool _setupRunning;
        static int _sessionGen;
        static float _nextWatchdog;
        static float _portalCooldownUntil;
        static float _boostUntil;
        static float _seaRescueCooldown;
        static float _repopulateAfterSave;
        static string _lastBiomeKey = "";
        static float _lastBiomeCheck;
        static bool _wasOnIsland;
        static bool _seaCloned;
        static int _killTriggerOverlaps;
        static string _seaCoverageNote = "unchecked";
        static string _pendingCrossGroupDest;
        static float _pendingCrossGroupUntil;

        // Smooth portal crossing & anti-re-trigger tracking
        static bool _hasLastPlayerPos;
        static Vector3 _lastPlayerPos;
        static bool _requireLeavePortal;
        static bool _pendingPortalWarp;
        static float _pendingPortalWarpAt;
        static Vector3 _pendingPortalDest;
        static float _pendingPortalYaw;
        static bool _pendingPortalEntering;

        // Post-warp 0.55 s ground safety guard (prevents rare stream-in fall-through)
        static float _postWarpSafeUntil;
        static Vector3 _postWarpSafePos;
        static float _postWarpSafeYaw;
        static bool _postWarpEnteringIsland;
        static int _postWarpGuardRescues;
        static int _lastCleanupFrame = -1;
        static SRCharacterController _cachedPlayerCc;

        // Per-save Classic Island resume state (UserData/ClassicSlimes/island_player_state.json)
        const string PlayerStateFileName = "island_player_state.json";
        const int PlayerStateSchemaVersion = 1;
        sealed class SavedPlayerState
        {
            public float X, Y, Z, Yaw, Pitch;
            public bool HasLocal;
            public float LocalX, LocalY, LocalZ;
            public Vector3 ResolveWorldPos() => HasLocal ? IslandOrigin + new Vector3(LocalX, LocalY, LocalZ) : new Vector3(X, Y, Z);
        }
        static readonly Dictionary<string, SavedPlayerState> _savedPlayerStates = new(StringComparer.OrdinalIgnoreCase);
        static bool _playerStateFileLoaded;
        static bool _playerStateIoFailed;
        static bool _savedGameLoadedForSession;
        static bool _saveResumeDoneForSession;
        static float _lastGadgetBlockToast;
        static int _resumeEnforceFrames;
        static float _resumeEnforceDeadline;
        static Vector3 _resumeEnforcePos;
        static float _resumeEnforceYaw;
        static float _resumeEnforcePitch;

        // Session-locked verified Conservatory Portal spot (prevents drift or y=23.00 elevation bug during remote `island rebuild`)
        static bool _hasVerifiedConsPortal;
        static Vector3 _verifiedConsPortalPos;
        static float _verifiedConsPortalYaw;
        static string _verifiedConsPortalLabel;

        // Cached portal particle materials (prevents Mat.Clone leak on rebuild/reload)
        static Material _portalSparkleMat, _portalBeaconMat;

        // 9-language localization table parsed once from embedded localized.csv
        static bool _locLoaded;
        static readonly Dictionary<string, int> _locCols = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string[]> _locRows = new(StringComparer.OrdinalIgnoreCase);
        static string _devLangOverride;

        static Transform _consVortexDisc, _islandVortexDisc;
        static SECTR_PointSource _consHumSectr, _islandHumSectr;
        static AudioSource _consHumFallback, _islandHumFallback;

        // Cues (lazy, built on first use via Snd)
        internal static SECTR_AudioCue CuePortalHum => Snd.Cue("islandPortalHum", true, 0.68f, 26f, "island_portal_hum");
        internal static SECTR_AudioCue CuePortalWarp => Snd.Cue("islandPortalWarp", false, 0.92f, 38f, "island_portal_warp");
        internal static SECTR_AudioCue CueQsBoost => Snd.Cue("islandQsBoost", false, 0.88f, 36f, "island_qs_boost");

        public static void Register()
        {
            ClassicIslandProps.Register();
            ClassicIslandGroves.Register();
        }

        public static bool IsOnIsland(Vector3 worldPos)
        {
            if (!Built || IslandRoot == null) return false;
            var d = worldPos - IslandOrigin;
            float bound = IslandBoundSphere;
            float localY = worldPos.y - IslandOrigin.y;
            return d.x * d.x + d.z * d.z <= bound * bound && localY > -40f && localY < 180f;
        }

        /// <summary>
        /// Save-safety offshore containment test (used by PullPlayerIslandSafetyPatch):
        /// returns true anywhere within IslandRadius + 240 m around IslandOrigin regardless of Built state,
        /// so saving mid-teardown/rebuild or while splashing off the coast always serializes Beatrix safely at the Conservatory.
        /// </summary>
        public static bool IsInOffshoreZone(Vector3 worldPos)
        {
            if (!IsIslandEnabled) return false;
            var d = worldPos - IslandOrigin;
            float bound = IslandRadius + 240f;
            float localY = worldPos.y - IslandOrigin.y;
            return d.x * d.x + d.z * d.z <= bound * bound && localY > -60f && localY < 220f;
        }

        public static bool IsPlayerOnIsland()
        {
            var p = U.Player;
            return p != null && IsOnIsland(p.transform.position);
        }

        static string DetectBiomeKey(Vector3 worldPos)
        {
            if (!Built || !IsOnIsland(worldPos)) return "";
            Vector3 local = worldPos - IslandOrigin;
            BiomeZone best = null;
            float bestRatio = 1.0f;
            foreach (var b in Biomes)
            {
                float d = Vector2.Distance(new Vector2(local.x, local.z), new Vector2(b.LocalCenter.x, b.LocalCenter.z));
                float r = d / Mathf.Max(1f, b.Radius);
                if (r < bestRatio) { bestRatio = r; best = b; }
            }
            if (best != null) return best.Key;
            // Nearest biome center fallback when standing on interconnecting ridges/roads
            float minD2 = float.MaxValue;
            string nearKey = "cove";
            foreach (var b in Biomes)
            {
                float dx = local.x - b.LocalCenter.x;
                float dz = local.z - b.LocalCenter.z;
                float d2 = dx * dx + dz * dz;
                if (d2 < minD2) { minD2 = d2; nearKey = b.Key; }
            }
            return nearKey;
        }

        static string GetActiveBiomeId()
        {
            var p = U.Player;
            if (!IsIslandBuilt || p == null || !IsOnIsland(p.transform.position)) return "";
            return DetectBiomeKey(p.transform.position);
        }

        /// <summary>
        /// Projects a world position onto Classic Island's closed Quicksilver Canyon Circuit centerline.
        /// Returns false if the island is not built, has no circuit waypoints, or the point is farther than maxDist horizontally.
        /// </summary>
        public static bool TryGetNearestTrackFlow(Vector3 worldPos, out Vector3 centerPoint, out Vector3 tangent) =>
            TryGetNearestTrackFlow(worldPos, out centerPoint, out tangent, 26f);

        public static bool TryGetNearestTrackFlow(Vector3 worldPos, out Vector3 centerPoint, out Vector3 tangent, float maxDist)
        {
            centerPoint = worldPos;
            tangent = Vector3.forward;
            var pts = QuicksilverTrackWaypoints;
            int n = pts != null ? pts.Length : 0;
            if (!Built || n < 3 || !IsOnIsland(worldPos)) return false;

            float bestD2 = maxDist * maxDist;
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
            centerPoint = bestPt;

            var tans = QuicksilverTrackTangents;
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

        static string ColorToHex(Color c)
        {
            int r = Mathf.Clamp(Mathf.RoundToInt(c.r * 255f), 0, 255);
            int g = Mathf.Clamp(Mathf.RoundToInt(c.g * 255f), 0, 255);
            int b = Mathf.Clamp(Mathf.RoundToInt(c.b * 255f), 0, 255);
            return $"#{r:x2}{g:x2}{b:x2}";
        }

        static string JsonEsc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char ch in s)
            {
                if (ch == '\\') sb.Append("\\\\");
                else if (ch == '"') sb.Append("\\\"");
                else if (ch == '\n') sb.Append("\\n");
                else if (ch == '\r') sb.Append("\\r");
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Zero-dependency reflection endpoint for Creator Toolkit &amp; SlimeMap:
        /// returns island metadata, portal + 6 biome destinations, and the 64x64 minimap elevation grid as JSON.
        /// </summary>
        public static string GetDestinationsJson()
        {
            EnsureManifestLoaded();
            var ic = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(32768);
            float rad = IslandRadius;
            float span = rad * 2f;
            sb.Append('{');
            sb.Append("\"version\":1,");
            sb.Append("\"enabled\":").Append(IsIslandEnabled ? "true" : "false").Append(',');
            sb.Append("\"built\":").Append(Built ? "true" : "false").Append(',');
            sb.Append("\"hostSceneGroup\":\"").Append(HostSceneGroup).Append("\",");
            sb.Append("\"island_radius\":").Append(rad.ToString("0.##", ic)).Append(',');
            sb.Append("\"islandRadius\":").Append(rad.ToString("0.##", ic)).Append(',');
            sb.Append("\"world_origin\":[").Append(IslandOrigin.x.ToString("0.##", ic)).Append(',').Append(IslandOrigin.y.ToString("0.##", ic)).Append(',').Append(IslandOrigin.z.ToString("0.##", ic)).Append("],");
            sb.Append("\"originX\":").Append(IslandOrigin.x.ToString("0.##", ic)).Append(',');
            sb.Append("\"originZ\":").Append(IslandOrigin.z.ToString("0.##", ic)).Append(',');
            sb.Append("\"portal_pos\":[").Append(ConservatoryPortalPos.x.ToString("0.##", ic)).Append(',').Append(ConservatoryPortalPos.y.ToString("0.##", ic)).Append(',').Append(ConservatoryPortalPos.z.ToString("0.##", ic)).Append("],");
            sb.Append("\"portal_landing\":[").Append(SafeConservatoryReturnPos.x.ToString("0.##", ic)).Append(',').Append(SafeConservatoryReturnPos.y.ToString("0.##", ic)).Append(',').Append(SafeConservatoryReturnPos.z.ToString("0.##", ic)).Append("],");
            sb.Append("\"portal_yaw\":").Append(SafeConservatoryReturnYaw.ToString("0.##", ic)).Append(',');
            sb.Append("\"active_biome\":\"").Append(JsonEsc(ActiveBiomeId)).Append("\",");

            // Destinations: Conservatory Ancient Portal + 6 Classic Island biomes
            sb.Append("\"destinations\":[");
            var portalAccent = new Color(0.22f, 0.85f, 0.75f, 1f);
            sb.Append("{\"id\":\"portal\",\"keyRu\":\"Древний портал (Оранжерея)\",\"keyEn\":\"Conservatory Ancient Portal\",");
            sb.Append("\"subRu\":\"Вход на Остров Классики\",\"subEn\":\"Gateway to Classic Island\",");
            sb.Append("\"x\":").Append(ConservatoryPortalPos.x.ToString("0.##", ic)).Append(',');
            sb.Append("\"y\":").Append(ConservatoryPortalPos.y.ToString("0.##", ic)).Append(',');
            sb.Append("\"z\":").Append(ConservatoryPortalPos.z.ToString("0.##", ic)).Append(',');
            sb.Append("\"yaw\":").Append(((ConservatoryPortalYaw + 180f) % 360f).ToString("0.##", ic)).Append(',');
            sb.Append("\"radius\":10,\"isPortal\":true,");
            sb.Append("\"accent\":[").Append(portalAccent.r.ToString("0.###", ic)).Append(',').Append(portalAccent.g.ToString("0.###", ic)).Append(',').Append(portalAccent.b.ToString("0.###", ic)).Append("],");
            sb.Append("\"color\":\"").Append(ColorToHex(portalAccent)).Append("\"}");

            foreach (var b in Biomes)
            {
                Vector3 wp = IslandOrigin + b.LocalCenter;
                if (Built && SampleIslandGround(b.LocalCenter, out var gh, out _)) wp = gh;
                float yaw = b.HasVantage ? b.VantageYaw : b.DefaultYaw;
                sb.Append(",{\"id\":\"").Append(JsonEsc(b.Key)).Append("\",");
                sb.Append("\"keyRu\":\"").Append(JsonEsc(b.TitleRu)).Append("\",");
                sb.Append("\"keyEn\":\"").Append(JsonEsc(b.TitleEn)).Append("\",");
                sb.Append("\"subRu\":\"").Append(JsonEsc(b.SubRu)).Append("\",");
                sb.Append("\"subEn\":\"").Append(JsonEsc(b.SubEn)).Append("\",");
                sb.Append("\"x\":").Append(wp.x.ToString("0.##", ic)).Append(',');
                sb.Append("\"y\":").Append(wp.y.ToString("0.##", ic)).Append(',');
                sb.Append("\"z\":").Append(wp.z.ToString("0.##", ic)).Append(',');
                sb.Append("\"yaw\":").Append(yaw.ToString("0.##", ic)).Append(',');
                sb.Append("\"radius\":").Append(b.Radius.ToString("0.##", ic)).Append(',');
                sb.Append("\"isPortal\":false,");
                sb.Append("\"accent\":[").Append(b.Accent.r.ToString("0.###", ic)).Append(',').Append(b.Accent.g.ToString("0.###", ic)).Append(',').Append(b.Accent.b.ToString("0.###", ic)).Append("],");
                sb.Append("\"color\":\"").Append(ColorToHex(b.Accent)).Append("\"}");
            }
            sb.Append("],");

            string mapNodesJson = ClassicIslandMap.GetNodesJsonFragment();
            if (string.IsNullOrEmpty(mapNodesJson)) mapNodesJson = BuildDefaultMapNodesJson();
            sb.Append("\"map_nodes\":").Append(mapNodesJson).Append(',');
            sb.Append("\"minimap_grid\":").Append(MinimapGridSize).Append(',');
            sb.Append("\"gridSize\":").Append(MinimapGridSize).Append(',');
            sb.Append("\"gridSpan\":").Append(span.ToString("0.##", ic)).Append(',');
            sb.Append("\"minimap_min_y\":").Append(MinimapMinY.ToString("0.##", ic)).Append(',');
            sb.Append("\"minimap_max_y\":").Append(MinimapMaxY.ToString("0.##", ic)).Append(',');
            sb.Append("\"minimap_heights\":").Append(_minimapHeightsJson ?? "[]");
            sb.Append('}');
            return sb.ToString();
        }

        /// <summary>
        /// Fast local-space mask check for 3D grass placement: returns true if localXZ lies on/near a walking footpath,
        /// the Quicksilver raceway track, Arrival Plaza, Map Node pad, Ruin Arch footing, or Trail Waypost base.
        /// </summary>
        public static bool IsNearRoadOrPlaza(Vector3 localXZ, float pathMargin = 3.6f, float trackMargin = 6.5f)
        {
            float px = localXZ.x, pz = localXZ.z;
            // Arrival Cove stone harbor plaza around Return Portal & arrival landing pad
            float dpx = px - LocalArrivalPortal.x, dpz = pz - LocalArrivalPortal.z;
            if (dpx * dpx + dpz * dpz <= 14.5f * 14.5f) return true;
            float dsx = px - LocalArrivalSpawn.x, dsz = pz - LocalArrivalSpawn.z;
            if (dsx * dsx + dsz * dsz <= 6.0f * 6.0f) return true;

            // Quicksilver circuit corridor
            if (ManifestTrackWaypoints.Count >= 3)
            {
                float tm2 = trackMargin * trackMargin;
                int n = ManifestTrackWaypoints.Count;
                for (int i = 0; i < n; i++)
                {
                    var a = ManifestTrackWaypoints[i].pos;
                    var b = ManifestTrackWaypoints[(i + 1) % n].pos;
                    if (DistSqToSegXZ(px, pz, a.x, a.z, b.x, b.z) <= tm2) return true;
                }
            }

            // Walking footpaths
            if (ManifestPaths.Count > 0)
            {
                float pm2 = pathMargin * pathMargin;
                foreach (var poly in ManifestPaths)
                {
                    if (poly == null || poly.Count < 2) continue;
                    for (int i = 0; i + 1 < poly.Count; i++)
                    {
                        var a = poly[i];
                        var b = poly[i + 1];
                        if (DistSqToSegXZ(px, pz, a.x, a.z, b.x, b.z) <= pm2) return true;
                    }
                }
            }

            // Physical Map Node stone pads
            for (int i = 0; i < ManifestMapNodes.Count; i++)
            {
                var mn = ManifestMapNodes[i].LocalPos;
                float dx = px - mn.x, dz = pz - mn.z;
                if (dx * dx + dz * dz <= 4.2f * 4.2f) return true;
            }

            // Ancient Ruin Archway footings & 6 m span pass-through threshold
            for (int i = 0; i < ManifestRuinArches.Count; i++)
            {
                var ra = ManifestRuinArches[i];
                float r = Mathf.Max(4.2f, 4.4f * Mathf.Clamp(ra.Scale, 0.7f, 1.8f));
                float dx = px - ra.LocalPos.x, dz = pz - ra.LocalPos.z;
                if (dx * dx + dz * dz <= r * r) return true;
            }

            // Carved stone trail waypost footings
            for (int i = 0; i < ManifestWayposts.Count; i++)
            {
                var wp = ManifestWayposts[i];
                float r = Mathf.Max(1.6f, 1.8f * Mathf.Clamp(wp.Scale, 0.7f, 1.6f));
                float dx = px - wp.LocalPos.x, dz = pz - wp.LocalPos.z;
                if (dx * dx + dz * dz <= r * r) return true;
            }

            return false;
        }

        static float DistSqToSegXZ(float px, float pz, float ax, float az, float bx, float bz)
        {
            float abx = bx - ax, abz = bz - az;
            float len2 = abx * abx + abz * abz;
            float t = len2 > 1e-4f ? Mathf.Clamp01(((px - ax) * abx + (pz - az) * abz) / len2) : 0f;
            float dx = px - (ax + abx * t);
            float dz = pz - (az + abz * t);
            return dx * dx + dz * dz;
        }

        internal static float MinDistToPathsXZ(float lx, float lz)
        {
            float best2 = float.MaxValue;
            for (int p = 0; p < ManifestPaths.Count; p++)
            {
                var poly = ManifestPaths[p];
                if (poly == null || poly.Count < 2) continue;
                for (int i = 0; i + 1 < poly.Count; i++)
                {
                    var a = poly[i];
                    var b = poly[i + 1];
                    float d2 = DistSqToSegXZ(lx, lz, a.x, a.z, b.x, b.z);
                    if (d2 < best2) best2 = d2;
                }
            }
            return best2 < float.MaxValue * 0.5f ? Mathf.Sqrt(best2) : 999f;
        }

        internal static float MinDistToTrackXZ(float lx, float lz)
        {
            int n = ManifestTrackWaypoints.Count;
            if (n < 3) return 999f;
            float best2 = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var a = ManifestTrackWaypoints[i].pos;
                var b = ManifestTrackWaypoints[(i + 1) % n].pos;
                float d2 = DistSqToSegXZ(lx, lz, a.x, a.z, b.x, b.z);
                if (d2 < best2) best2 = d2;
            }
            return best2 < float.MaxValue * 0.5f ? Mathf.Sqrt(best2) : 999f;
        }

        // Fast 32x32 XZ spatial lookup over island_surf_stone triangles for courtyard tree planters & boulder/audit checks
        const int StoneGridN = 32;
        static List<int>[] _stoneCells;
        static Vector3[] _stoneVerts;
        static int[] _stoneTris;
        static float _stoneGridRad = 320f;
        static bool _stoneGridBuilt;

        static void EnsureStonePlazaGrid()
        {
            if (_stoneGridBuilt) return;
            _stoneGridBuilt = true;
            if (Res.Bytes("island_surf_stone.csm") == null) return;
            if (!Res.Data.TryGetValue("island_surf_stone", out var data))
            {
                Res.Mesh("island_surf_stone");
                if (!Res.Data.TryGetValue("island_surf_stone", out data)) return;
            }
            if (data.v == null || data.t == null || data.t.Length < 3) return;
            _stoneVerts = data.v;
            _stoneTris = data.t;
            _stoneGridRad = Mathf.Max(140f, IslandRadius + 8f);
            _stoneCells = new List<int>[StoneGridN * StoneGridN];
            float inv = StoneGridN / (_stoneGridRad * 2f);
            for (int t = 0; t + 2 < _stoneTris.Length; t += 3)
            {
                var a = _stoneVerts[_stoneTris[t]];
                var b = _stoneVerts[_stoneTris[t + 1]];
                var c = _stoneVerts[_stoneTris[t + 2]];
                float loX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - 2.0f;
                float hiX = Mathf.Max(a.x, Mathf.Max(b.x, c.x)) + 2.0f;
                float loZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)) - 2.0f;
                float hiZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z)) + 2.0f;
                int x0 = Mathf.Clamp(Mathf.FloorToInt((loX + _stoneGridRad) * inv), 0, StoneGridN - 1);
                int x1 = Mathf.Clamp(Mathf.FloorToInt((hiX + _stoneGridRad) * inv), 0, StoneGridN - 1);
                int z0 = Mathf.Clamp(Mathf.FloorToInt((loZ + _stoneGridRad) * inv), 0, StoneGridN - 1);
                int z1 = Mathf.Clamp(Mathf.FloorToInt((hiZ + _stoneGridRad) * inv), 0, StoneGridN - 1);
                for (int gz = z0; gz <= z1; gz++)
                {
                    int row = gz * StoneGridN;
                    for (int gx = x0; gx <= x1; gx++)
                    {
                        var list = _stoneCells[row + gx];
                        if (list == null) { list = new List<int>(8); _stoneCells[row + gx] = list; }
                        list.Add(t);
                    }
                }
            }
        }

        static bool PointInTriXZ(float px, float pz, float ax, float az, float bx, float bz, float cx, float cz)
        {
            float v0x = cx - ax, v0z = cz - az;
            float v1x = bx - ax, v1z = bz - az;
            float v2x = px - ax, v2z = pz - az;
            float den = v0x * v1z - v1x * v0z;
            if (Mathf.Abs(den) < 1e-8f) return false;
            float inv = 1f / den;
            float u = (v2x * v1z - v1x * v2z) * inv;
            float w = (v0x * v2z - v2x * v0z) * inv;
            return u >= -1e-4f && w >= -1e-4f && (u + w) <= 1.0001f;
        }

        internal static bool IsPointOnStonePlaza(float lx, float lz, float pad = 0f)
        {
            EnsureStonePlazaGrid();
            if (_stoneCells == null || _stoneVerts == null || _stoneTris == null) return false;
            float inv = StoneGridN / (_stoneGridRad * 2f);
            int gx = Mathf.Clamp(Mathf.FloorToInt((lx + _stoneGridRad) * inv), 0, StoneGridN - 1);
            int gz = Mathf.Clamp(Mathf.FloorToInt((lz + _stoneGridRad) * inv), 0, StoneGridN - 1);
            var list = _stoneCells[gz * StoneGridN + gx];
            if (list == null) return false;
            float padSq = pad * pad;
            for (int i = 0; i < list.Count; i++)
            {
                int t = list[i];
                var a = _stoneVerts[_stoneTris[t]];
                var b = _stoneVerts[_stoneTris[t + 1]];
                var c = _stoneVerts[_stoneTris[t + 2]];
                if (PointInTriXZ(lx, lz, a.x, a.z, b.x, b.z, c.x, c.z)) return true;
                if (pad > 0.01f)
                {
                    if (DistSqToSegXZ(lx, lz, a.x, a.z, b.x, b.z) <= padSq) return true;
                    if (DistSqToSegXZ(lx, lz, b.x, b.z, c.x, c.z) <= padSq) return true;
                    if (DistSqToSegXZ(lx, lz, c.x, c.z, a.x, a.z) <= padSq) return true;
                }
            }
            return false;
        }

        static string BuildDefaultMapNodesJson()
        {
            var ic = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(512);
            sb.Append('[');
            bool first = true;
            if (ManifestMapNodes.Count > 0)
            {
                foreach (var mn in ManifestMapNodes)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Vector3 wp = IslandOrigin + mn.LocalPos;
                    if (Built && SampleIslandGround(mn.LocalPos, out var gh, out _)) wp = gh;
                    string id = string.IsNullOrEmpty(mn.Id) ? "node_south" : mn.Id;
                    bool isNorth = id.IndexOf("north", StringComparison.OrdinalIgnoreCase) >= 0;
                    string nr = isNorth ? "Узел карты — Вершина Мозаики" : "Узел карты — Бухта Прибытия";
                    string ne = isNorth ? "Map Node — Mosaic Summit" : "Map Node — Arrival Overlook";
                    sb.Append("{\"id\":\"").Append(JsonEsc(id)).Append("\",");
                    sb.Append("\"nameRu\":\"").Append(JsonEsc(nr)).Append("\",");
                    sb.Append("\"nameEn\":\"").Append(JsonEsc(ne)).Append("\",");
                    sb.Append("\"x\":").Append(wp.x.ToString("0.##", ic)).Append(',');
                    sb.Append("\"y\":").Append(wp.y.ToString("0.##", ic)).Append(',');
                    sb.Append("\"z\":").Append(wp.z.ToString("0.##", ic)).Append(',');
                    sb.Append("\"unlocked\":false,\"sector\":\"").Append(isNorth ? "north" : "south").Append("\"}");
                }
            }
            sb.Append(']');
            return sb.ToString();
        }

        static string NormalizeDestinationId(string destinationId)
        {
            string s = (destinationId ?? "").Trim().ToLowerInvariant();
            if (s == "portal" || s == "conservatory" || s == "home" || s == "ranch") return "portal";
            if (s == "cove" || s == "arrival") return "cove";
            if (s == "node_south" || s == "south_node" || s == "nodesouth") return "node_south";
            if (s == "node_north" || s == "north_node" || s == "nodenorth") return "node_north";
            if (s == "rad" || s == "quantum" || s == "mosaic" || s == "quicksilver" || s == "glitch") return s;
            return null;
        }

        static SceneLoader GetSceneLoader()
        {
            var sys = SystemContext.Instance;
            return sys != null ? sys.SceneLoader : null;
        }

        static SceneGroup GetCurrentSceneGroup()
        {
            var loader = GetSceneLoader();
            return loader != null ? loader.CurrentSceneGroup : null;
        }

        /// <summary>
        /// Zero-dependency reflection teleport endpoint for Creator Toolkit &amp; SlimeMap.
        /// Accepts "portal" | "cove" | "rad" | "quantum" | "mosaic" | "quicksilver" | "glitch".
        /// Works both inside ConservatoryFields and cross-SceneGroup (loads ConservatoryFields then completes warp).
        /// </summary>
        public static bool TeleportPlayerTo(string destinationId)
        {
            if (!IsIslandEnabled || U.Player == null) return false;
            string norm = NormalizeDestinationId(destinationId);
            if (norm == null) return false;

            if (IsInHostGroup())
            {
                if (!IsIslandBuilt)
                {
                    var cs = SceneManager.GetSceneByName("zoneConservatory");
                    if (cs.IsValid() && cs.isLoaded) BuildWorld(cs, "interop-tp");
                }
                if (!IsIslandBuilt) return false;
                return TryWarpToDestination(norm, out _);
            }

            // Cross-SceneGroup warp: transition into ConservatoryFields, then auto-warp once BuildWorld finishes
            try
            {
                SceneGroup consGroup = null;
                foreach (var g in Resources.FindObjectsOfTypeAll<SceneGroup>())
                {
                    if (g != null && g.IsGameplay && string.Equals(g.name, HostSceneGroup, StringComparison.OrdinalIgnoreCase))
                    {
                        consGroup = g;
                        break;
                    }
                }
                var loader = GetSceneLoader();
                var tp = U.Player.GetComponentInChildren<TeleportablePlayer>(true);
                if (consGroup == null || loader == null || tp == null) return false;

                if (IPlayerController.TryGet(out var pc))
                {
                    pc.StopAbilitiesForTeleport();
                    pc.ResetVelocity(false);
                }

                _pendingCrossGroupDest = norm;
                _pendingCrossGroupUntil = Time.unscaledTime + 35f;
                Vector3 land = consGroup.InitialPlayerPosition.sqrMagnitude > 1f
                    ? consGroup.InitialPlayerPosition
                    : SafeConservatoryReturnPos;
                var prm = new SceneLoadingParameters
                {
                    TeleportPlayer = true,
                    PauseGame = true,
                    TeleportPosition = new Il2CppSystem.Nullable<Vector3> { hasValue = true, value = land },
                    TeleportRotation = new Il2CppSystem.Nullable<Vector3>(),
                    ReloadAllCoreScenes = false,
                    ReloadAllNonCoreScenes = false,
                };
                tp.PrepareForUnmanagedTeleport();
                loader.LoadSceneGroup(consGroup, prm);
                Log.Msg($"[island] interop cross-scene warp queued for '{norm}' via {HostSceneGroup}");
                return true;
            }
            catch (Exception e)
            {
                _pendingCrossGroupDest = null;
                Log.Warning("[island] TeleportPlayerTo cross-scene failed: " + e.Message);
                return false;
            }
        }

        public static bool IsInHostGroup()
        {
            try
            {
                var sg = GetCurrentSceneGroup();
                return sg != null && string.Equals(sg.name, HostSceneGroup, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void ClearSession()
        {
            _sessionGen++;
            Teardown();
            ClassicIslandHud.Clear();
            _setupRunning = false;
            _nextWatchdog = 0f;
            _lastBiomeKey = "";
            _lastBiomeCheck = 0f;
            _wasOnIsland = false;
            _hasVerifiedConsPortal = false;
            _boostUntil = 0f;
            _portalCooldownUntil = 0f;
            _seaRescueCooldown = 0f;
            _repopulateAfterSave = 0f;
            _pendingCrossGroupDest = null;
            _pendingCrossGroupUntil = 0f;
            _pendingPortalWarp = false;
            _postWarpSafeUntil = 0f;
            _postWarpGuardRescues = 0;
            _lastCleanupFrame = -1;
            _cachedPlayerCc = null;
            _playerStateFileLoaded = false;
            _playerStateIoFailed = false;
            _savedPlayerStates.Clear();
            _savedGameLoadedForSession = false;
            _saveResumeDoneForSession = false;
            ClassicIslandSpawns.ClearSession();
            IslandOrigin = OffshoreCandidates[0];
            _resumeEnforceFrames = 0;
            _resumeEnforceDeadline = 0f;
            _hasLastPlayerPos = false;
            _requireLeavePortal = false;
            _seaCloned = false;
            _killTriggerOverlaps = 0;
            _seaCoverageNote = "unchecked";
        }

        public static void OnSceneLoaded(string sceneName)
        {
            if (!IsIslandEnabled || string.IsNullOrEmpty(sceneName)) return;
            if (sceneName.Equals("MainMenuEnvironment", StringComparison.OrdinalIgnoreCase))
            {
                ClearSession();
                return;
            }
            if (Built && (IslandRoot == null || TerrainCollider == null))
                Teardown();
            if (sceneName.StartsWith("zoneConservatory", StringComparison.OrdinalIgnoreCase) && !IsIslandBuilt && !_setupRunning)
                MelonCoroutines.Start(SetupCo("scene:" + sceneName, _sessionGen));
        }

        public static void OnSavedGameLoaded()
        {
            if (!IsIslandEnabled) return;
            _savedGameLoadedForSession = true;
            _resumeEnforceFrames = 0;
            if (Built && (!U.Alive(IslandRoot) || !U.Alive(TerrainCollider)))
                Teardown();

            SceneGroup targetSg = null;
            try
            {
                var sc = SceneContext.Instance;
                var gm = sc != null ? sc.GameModel : null;
                var pm = gm != null ? gm.player : null;
                if (pm != null && U.Alive(pm.sceneGroup))
                    targetSg = pm.sceneGroup;
            }
            catch { }
            if (!U.Alive(targetSg))
                targetSg = GetCurrentSceneGroup();

            bool targetInHost = U.Alive(targetSg)
                && string.Equals(targetSg.name, HostSceneGroup, StringComparison.OrdinalIgnoreCase);

            if (targetInHost)
            {
                _saveResumeDoneForSession = false;
                ClassicIslandSpawns.ResetRelocatedRestoreFlag();
                if (!IsIslandBuilt && !_setupRunning)
                {
                    MelonCoroutines.Start(SetupCo("savedGameLoaded", _sessionGen));
                }
                else if (IsIslandBuilt)
                {
                    TryBeginIslandResume("savedGameLoaded");
                    ClassicIslandSpawns.RestoreRelocatedIslandActors();
                }
            }
            else
            {
                // Loaded a save outside ConservatoryFields: do not trigger stale island resume if player later walks back to Conservatory
                _saveResumeDoneForSession = true;
            }
        }

        public static void OnPreGameSaving()
        {
            try
            {
                if (!IsIslandBuilt || CoopCompat.IsCoopClient) return;
                // Deduplicate double invocation from Main.PreGameSaving() + PullActorsIslandCleanupPatch.Prefix()
                int frame = Time.frameCount;
                if (_lastCleanupFrame == frame) return;
                _lastCleanupFrame = frame;
                ClassicIslandGroves.CleanupForSave();
                ClassicIslandSpawns.CleanupForSave();
                _repopulateAfterSave = Time.unscaledTime + 0.65f;
            }
            catch (Exception e) { Log.Warning("[island] PreGameSaving: " + e.Message); }
        }

        public static void ApplySpeedBoost(float seconds)
        {
            _boostUntil = Mathf.Max(_boostUntil, Time.time + seconds);
            try
            {
                var sc = SceneContext.Instance;
                var ps = sc != null ? sc.PlayerState : null;
                if (ps != null) ps.SetEnergy(ps.GetMaxEnergy());
            }
            catch { }
            ClassicIslandHud.ShowToast(
                LocText("l.classic_island_qs_surge", "Quicksilver Surge!", "Ртутный импульс!"),
                LocText("l.classic_island_qs_surge_sub", "Circuit Speed Boost — Energy Restored", "Ускорение на трассе — Энергия восстановлена"),
                new Color(0.45f, 0.90f, 1.00f, 1f),
                2.0f);
        }

        // ------------------------------------------------------------------ 9-language localization

        static void EnsureLocLoaded()
        {
            if (_locLoaded) return;
            _locLoaded = true;
            try
            {
                var bytes = Res.Bytes("localized.csv");
                if (bytes == null || bytes.Length == 0) return;
                string text = Encoding.UTF8.GetString(bytes);
                var rows = ParseCsvRows(text);
                if (rows.Count < 2) return;

                var hdr = rows[0];
                _locCols.Clear();
                for (int c = 1; c < hdr.Count; c++)
                {
                    string col = (hdr[c] ?? "").Trim().ToLowerInvariant();
                    if (!string.IsNullOrEmpty(col)) _locCols[col] = c - 1;
                }

                _locRows.Clear();
                for (int r = 1; r < rows.Count; r++)
                {
                    var row = rows[r];
                    if (row.Count < 2) continue;
                    string key = (row[0] ?? "").Trim().TrimStart('\uFEFF');
                    if (string.IsNullOrEmpty(key)) continue;
                    if (!key.StartsWith("l.classic_island", StringComparison.OrdinalIgnoreCase)) continue;
                    var vals = new string[row.Count - 1];
                    for (int c = 1; c < row.Count; c++) vals[c - 1] = row[c] ?? "";
                    _locRows[key] = vals;
                }
            }
            catch (Exception e) { Log.Warning("[island] loc csv parse: " + e.Message); }
        }

        static List<List<string>> ParseCsvRows(string text)
        {
            var rows = new List<List<string>>();
            var curRow = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(ch);
                }
                else
                {
                    if (ch == '"') inQuotes = true;
                    else if (ch == ',') { curRow.Add(field.ToString()); field.Clear(); }
                    else if (ch == '\r' || ch == '\n')
                    {
                        if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                        curRow.Add(field.ToString());
                        field.Clear();
                        if (curRow.Count > 1 || (curRow.Count == 1 && curRow[0].Length > 0))
                            rows.Add(curRow);
                        curRow = new List<string>();
                    }
                    else field.Append(ch);
                }
            }
            if (field.Length > 0 || curRow.Count > 0)
            {
                curRow.Add(field.ToString());
                if (curRow.Count > 1 || (curRow.Count == 1 && curRow[0].Length > 0))
                    rows.Add(curRow);
            }
            return rows;
        }

        static string ReadRawGameLocaleCode()
        {
            try
            {
                var sys = SystemContext.Instance;
                if (sys != null)
                {
                    var dir = sys.LocalizationDirector;
                    if (dir != null)
                    {
                        string code = dir.GetCurrentLocaleCode();
                        if (!string.IsNullOrEmpty(code)) return code;
                    }
                }
            }
            catch { }
            try
            {
                var loc = UnityEngine.Localization.Settings.LocalizationSettings.SelectedLocale;
                if (loc != null)
                {
                    string code = loc.Identifier.Code;
                    if (!string.IsNullOrEmpty(code)) return code;
                }
            }
            catch { }
            return "";
        }

        public static string ActiveLocaleCode()
        {
            if (!string.IsNullOrEmpty(_devLangOverride)) return _devLangOverride;
            string code = ReadRawGameLocaleCode();
            return !string.IsNullOrEmpty(code) ? code : "en";
        }

        public static string ActiveLang()
        {
            string code = ActiveLocaleCode().Trim().ToLowerInvariant();
            if (code.StartsWith("ru")) return "ru";
            if (code.StartsWith("fr")) return "fr";
            if (code.StartsWith("de")) return "de";
            if (code.StartsWith("ja")) return "ja";
            if (code.StartsWith("ko")) return "ko";
            if (code.StartsWith("zh")) return "zh";
            if (code.StartsWith("es")) return "es";
            if (code.StartsWith("pt")) return "pt";
            return "en";
        }

        public static bool IsRussian() => string.Equals(ActiveLang(), "ru", StringComparison.Ordinal);

        public static string LocText(string key, string fallbackEn, string fallbackRu = null)
        {
            EnsureLocLoaded();
            string lang = ActiveLang();
            if (!string.IsNullOrEmpty(key) && _locRows.TryGetValue(key, out var vals))
            {
                if (_locCols.TryGetValue(lang, out int ci) && ci >= 0 && ci < vals.Length && !string.IsNullOrEmpty(vals[ci]))
                    return vals[ci];
                if (_locCols.TryGetValue("en", out int ei) && ei >= 0 && ei < vals.Length && !string.IsNullOrEmpty(vals[ei]))
                    return vals[ei];
            }
            if (lang == "ru" && !string.IsNullOrEmpty(fallbackRu)) return fallbackRu;
            return fallbackEn ?? "";
        }

        public static string GetBiomeTitle(BiomeZone b)
        {
            if (b == null) return "";
            if (string.Equals(b.Key, "cove", StringComparison.OrdinalIgnoreCase))
            {
                string isl = LocText("l.classic_island", "Classic Island", "Остров Классики");
                string cove = LocText("l.classic_island_cove", "Arrival Cove", "Бухта Прибытия");
                return isl + " — " + cove;
            }
            return LocText("l.classic_island_" + b.Key, b.TitleEn, b.TitleRu);
        }

        public static string GetBiomeSub(BiomeZone b)
        {
            if (b == null) return "";
            return LocText("l.classic_island_sub_" + b.Key, b.SubEn, b.SubRu);
        }

        // ------------------------------------------------------------------ manifest

        public static void EnsureManifestLoaded()
        {
            if (ManifestLoaded) return;
            ManifestLoaded = true;
            PopulateDefaultManifest();

            byte[] bytes = Res.Bytes("classic_island_manifest.json");
            string src = "embedded";
            if (bytes == null && Diag.Enabled)
            {
                try
                {
                    string externalPath = @"D:\SR2ModDev\_xfer\classic_island_manifest.json";
                    if (File.Exists(externalPath))
                    {
                        bytes = File.ReadAllBytes(externalPath);
                        src = externalPath;
                    }
                }
                catch { }
            }
            if (bytes == null || bytes.Length < 8) return;

            try
            {
                using var doc = JsonDocument.Parse(bytes);
                ParseManifestJson(doc.RootElement);
                ManifestSource = src;
                Log.Msg($"[island] manifest loaded ({src}): props={ManifestProps.Count} (arches={ManifestRuinArches.Count}, wayposts={ManifestWayposts.Count}), flora={ManifestFlora.Count}, foods={ManifestFoods.Count}, gates={ManifestGates.Count}, clusters={ManifestSlimeClusters.Count}");
            }
            catch (Exception e)
            {
                Log.Warning($"[island] manifest parse failed ({src}), using builtin layout: {e.Message}");
            }
        }

        static Vector3 ReadVec3(JsonElement el, Vector3 fallback)
        {
            if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() >= 3)
            {
                return new Vector3(
                    el[0].GetSingle(),
                    el[1].GetSingle(),
                    el[2].GetSingle());
            }
            if (el.ValueKind == JsonValueKind.Object)
            {
                float x = el.TryGetProperty("x", out var ex) ? ex.GetSingle() : fallback.x;
                float y = el.TryGetProperty("y", out var ey) ? ey.GetSingle() : fallback.y;
                float z = el.TryGetProperty("z", out var ez) ? ez.GetSingle() : fallback.z;
                return new Vector3(x, y, z);
            }
            return fallback;
        }

        static float ReadFloat(JsonElement el, string name, float def) =>
            el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : def;

        static string ReadString(JsonElement el, string name, string def = "") =>
            el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? def) : def;

        static SpotEntry ParseSpot(JsonElement item, string defaultKind, string defaultBiome = "", string idPrefix = "")
        {
            Vector3 pos = Vector3.zero;
            if (item.TryGetProperty("pos", out var p)) pos = ReadVec3(p, Vector3.zero);
            else if (item.TryGetProperty("position", out var p2)) pos = ReadVec3(p2, Vector3.zero);
            else pos = ReadVec3(item, Vector3.zero);

            Vector3 nrm = Vector3.up;
            if (item.TryGetProperty("normal", out var n)) nrm = ReadVec3(n, Vector3.up);
            float yaw = ReadFloat(item, "yaw", ReadFloat(item, "yaw_deg", 0f));
            Vector3 tan = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            if (item.TryGetProperty("tangent", out var tg))
            {
                var tv = ReadVec3(tg, tan);
                tv.y = 0f;
                if (tv.sqrMagnitude > 0.01f) tan = tv.normalized;
            }
            string variant = ReadString(item, "variant", "");
            string kind = !string.IsNullOrEmpty(variant)
                ? (defaultKind + "_" + variant)
                : ReadString(item, "kind", ReadString(item, "type", ReadString(item, "mesh", defaultKind)));
            string biome = ReadString(item, "biome", defaultBiome);
            return new SpotEntry
            {
                Id = ReadString(item, "id", ReadString(item, "name", string.IsNullOrEmpty(idPrefix) ? kind : idPrefix)),
                Kind = kind,
                Biome = biome,
                LocalPos = pos,
                Normal = nrm.sqrMagnitude > 0.01f ? nrm.normalized : Vector3.up,
                Tangent = tan,
                Yaw = yaw,
                Scale = ReadFloat(item, "scale", 1f),
                Radius = ReadFloat(item, "radius", 4.5f),
            };
        }

        static void ParseManifestJson(JsonElement root)
        {
            // Island radius (XL = 320 m; legacy v1 manifest has terrain.bounds_max[0] ≈ 93.5 -> keep 125 m)
            float rad = ReadFloat(root, "island_radius", 0f);
            if (rad <= 0f && root.TryGetProperty("terrain", out var terEl) && terEl.ValueKind == JsonValueKind.Object)
            {
                rad = ReadFloat(terEl, "radius", ReadFloat(terEl, "island_radius", 0f));
                if (rad <= 0f && terEl.TryGetProperty("bounds_max", out var bmMax) && bmMax.ValueKind == JsonValueKind.Array && bmMax.GetArrayLength() >= 3)
                {
                    float bx = Mathf.Abs(bmMax[0].GetSingle());
                    float bz = Mathf.Abs(bmMax[2].GetSingle());
                    float m = Mathf.Max(bx, bz);
                    if (m > 20f) rad = m < 130f ? 125f : m;
                }
            }
            if (rad > 20f) IslandRadius = rad;

            if (root.TryGetProperty("arrival_portal", out var ap))
            {
                LocalArrivalPortal = ap.TryGetProperty("pos", out var p) ? ReadVec3(p, LocalArrivalPortal) : ReadVec3(ap, LocalArrivalPortal);
                LocalArrivalPortalYaw = ReadFloat(ap, "yaw", ReadFloat(ap, "yaw_deg", LocalArrivalPortalYaw));
            }
            if (root.TryGetProperty("arrival_spawn", out var sp))
            {
                LocalArrivalSpawn = sp.TryGetProperty("pos", out var p) ? ReadVec3(p, LocalArrivalSpawn) : ReadVec3(sp, LocalArrivalSpawn);
                LocalArrivalSpawnYaw = ReadFloat(sp, "yaw", ReadFloat(sp, "yaw_deg", LocalArrivalSpawnYaw));
            }

            // Biomes metadata (centers, radii, vantage points, localized titles, accent colors)
            if (root.TryGetProperty("biomes", out var bm) && bm.ValueKind == JsonValueKind.Object)
            {
                foreach (var b in Biomes)
                {
                    if (!bm.TryGetProperty(b.Key, out var be)) continue;
                    if (be.TryGetProperty("center", out var c)) b.LocalCenter = ReadVec3(c, b.LocalCenter);
                    else if (be.TryGetProperty("pos", out var cp)) b.LocalCenter = ReadVec3(cp, b.LocalCenter);
                    b.Radius = Mathf.Max(12f, ReadFloat(be, "radius", b.Radius) + 3.5f);
                    string nr = ReadString(be, "name_ru", "");
                    string ne = ReadString(be, "name_en", "");
                    if (!string.IsNullOrEmpty(nr)) b.TitleRu = b.Key == "cove" ? "Остров Классики — " + nr : nr;
                    if (!string.IsNullOrEmpty(ne)) b.TitleEn = b.Key == "cove" ? "Classic Island — " + ne : ne;
                    string sr = ReadString(be, "sub_ru", "");
                    string se = ReadString(be, "sub_en", "");
                    if (!string.IsNullOrEmpty(sr)) b.SubRu = sr;
                    if (!string.IsNullOrEmpty(se)) b.SubEn = se;
                    if (be.TryGetProperty("accent", out var ac) && ac.ValueKind == JsonValueKind.Array && ac.GetArrayLength() >= 3)
                        b.Accent = new Color(ac[0].GetSingle(), ac[1].GetSingle(), ac[2].GetSingle(), 1f);

                    b.HasVantage = false;
                    if (be.TryGetProperty("vantage", out var vg))
                    {
                        b.LocalVantage = vg.TryGetProperty("pos", out var vp) ? ReadVec3(vp, b.LocalCenter) : ReadVec3(vg, b.LocalCenter);
                        b.VantageYaw = ReadFloat(vg, "yaw", ReadFloat(vg, "yaw_deg", ReadFloat(be, "vantage_yaw", b.DefaultYaw)));
                        b.HasVantage = true;
                    }
                    else if (be.TryGetProperty("vantage_pos", out var vp2))
                    {
                        b.LocalVantage = ReadVec3(vp2, b.LocalCenter);
                        b.VantageYaw = ReadFloat(be, "vantage_yaw", ReadFloat(be, "default_yaw", b.DefaultYaw));
                        b.HasVantage = true;
                    }
                    float defYaw = ReadFloat(be, "default_yaw", float.NaN);
                    if (!float.IsNaN(defYaw)) b.DefaultYaw = defYaw;
                }
            }

            // Props object: { ruin_monoliths: [...], crystal_spires: [...], ruin_arches: [...], wayposts: [...], qs_gates: [...] }
            if (root.TryGetProperty("props", out var propsEl) && propsEl.ValueKind == JsonValueKind.Object)
            {
                ManifestProps.Clear();
                ManifestRuinArches.Clear();
                ManifestWayposts.Clear();
                int mIdx = 0, cIdx = 0, aIdx = 0, wIdx = 0, gIdx = 0;
                if (propsEl.TryGetProperty("ruin_monoliths", out var monos) && monos.ValueKind == JsonValueKind.Array)
                    foreach (var it in monos.EnumerateArray())
                        ManifestProps.Add(ParseSpot(it, "monolith", "quantum", $"monolith_{++mIdx}"));
                if (propsEl.TryGetProperty("crystal_spires", out var spires) && spires.ValueKind == JsonValueKind.Array)
                    foreach (var it in spires.EnumerateArray())
                        ManifestProps.Add(ParseSpot(it, "crystal", "", $"crystal_{++cIdx}"));
                if (propsEl.TryGetProperty("ruin_arches", out var arches) && arches.ValueKind == JsonValueKind.Array)
                    foreach (var it in arches.EnumerateArray())
                    {
                        var se = ParseSpot(it, "ruin_arch", "", $"ruin_arch_{++aIdx}");
                        if (string.IsNullOrEmpty(se.Kind) || se.Kind.IndexOf("arch", StringComparison.OrdinalIgnoreCase) < 0)
                            se.Kind = "ruin_arch";
                        ManifestProps.Add(se);
                        ManifestRuinArches.Add(se);
                    }
                if (propsEl.TryGetProperty("wayposts", out var wayposts) && wayposts.ValueKind == JsonValueKind.Array)
                    foreach (var it in wayposts.EnumerateArray())
                    {
                        var se = ParseSpot(it, "waypost", "", $"waypost_{++wIdx}");
                        if (string.IsNullOrEmpty(se.Kind) || se.Kind.IndexOf("waypost", StringComparison.OrdinalIgnoreCase) < 0)
                            se.Kind = "waypost";
                        ManifestProps.Add(se);
                        ManifestWayposts.Add(se);
                    }
                if (propsEl.TryGetProperty("qs_gates", out var gates) && gates.ValueKind == JsonValueKind.Array)
                {
                    ManifestGates.Clear();
                    foreach (var it in gates.EnumerateArray())
                        ManifestGates.Add(ParseSpot(it, "qs_gate", "quicksilver", $"qs_gate_{++gIdx}"));
                }
            }

            // Optional top-level ruin_arches / wayposts fallback if not nested under props
            if (ManifestRuinArches.Count == 0 && root.TryGetProperty("ruin_arches", out var topArches) && topArches.ValueKind == JsonValueKind.Array)
            {
                int aIdx = 0;
                foreach (var it in topArches.EnumerateArray())
                {
                    var se = ParseSpot(it, "ruin_arch", "", $"ruin_arch_{++aIdx}");
                    if (string.IsNullOrEmpty(se.Kind) || se.Kind.IndexOf("arch", StringComparison.OrdinalIgnoreCase) < 0)
                        se.Kind = "ruin_arch";
                    ManifestProps.Add(se);
                    ManifestRuinArches.Add(se);
                }
            }
            if (ManifestWayposts.Count == 0 && root.TryGetProperty("wayposts", out var topWayposts) && topWayposts.ValueKind == JsonValueKind.Array)
            {
                int wIdx = 0;
                foreach (var it in topWayposts.EnumerateArray())
                {
                    var se = ParseSpot(it, "waypost", "", $"waypost_{++wIdx}");
                    if (string.IsNullOrEmpty(se.Kind) || se.Kind.IndexOf("waypost", StringComparison.OrdinalIgnoreCase) < 0)
                        se.Kind = "waypost";
                    ManifestProps.Add(se);
                    ManifestWayposts.Add(se);
                }
            }

            // Top-level gates array (XL manifest schema)
            if (root.TryGetProperty("gates", out var topGates) && topGates.ValueKind == JsonValueKind.Array && topGates.GetArrayLength() > 0)
            {
                ManifestGates.Clear();
                int gIdx = 0;
                foreach (var it in topGates.EnumerateArray())
                    ManifestGates.Add(ParseSpot(it, "qs_gate", "quicksilver", $"qs_gate_{++gIdx}"));
            }

            // Quicksilver circuit waypoints (ordered closed loop for smooth high-speed track racing)
            QuicksilverTrackWidth = ReadFloat(root, "quicksilver_track_width_m", ReadFloat(root, "quicksilver_track_width", QuicksilverTrackWidth));
            if (root.TryGetProperty("quicksilver_circuit_waypoints", out var wpEl) && wpEl.ValueKind == JsonValueKind.Array && wpEl.GetArrayLength() >= 3)
            {
                ManifestTrackWaypoints.Clear();
                foreach (var it in wpEl.EnumerateArray())
                {
                    Vector3 pos = Vector3.zero;
                    Vector3 tan = Vector3.zero;
                    if (it.ValueKind == JsonValueKind.Array && it.GetArrayLength() >= 3)
                    {
                        pos = new Vector3(it[0].GetSingle(), it[1].GetSingle(), it[2].GetSingle());
                        if (it.GetArrayLength() >= 5) tan = new Vector3(it[3].GetSingle(), 0f, it[4].GetSingle());
                    }
                    else if (it.ValueKind == JsonValueKind.Object)
                    {
                        if (it.TryGetProperty("pos", out var vp)) pos = ReadVec3(vp, Vector3.zero);
                        else pos = ReadVec3(it, Vector3.zero);

                        if (it.TryGetProperty("tangent", out var vt))
                        {
                            if (vt.ValueKind == JsonValueKind.Array && vt.GetArrayLength() == 2)
                                tan = new Vector3(vt[0].GetSingle(), 0f, vt[1].GetSingle());
                            else
                                tan = ReadVec3(vt, Vector3.zero);
                        }
                        else if (it.TryGetProperty("tangent_x", out var vtx) && it.TryGetProperty("tangent_z", out var vtz))
                            tan = new Vector3(vtx.GetSingle(), 0f, vtz.GetSingle());
                        else if (it.TryGetProperty("tx", out var tx) && it.TryGetProperty("tz", out var tz))
                            tan = new Vector3(tx.GetSingle(), 0f, tz.GetSingle());
                    }
                    tan.y = 0f;
                    ManifestTrackWaypoints.Add((pos, tan.sqrMagnitude > 1e-4f ? tan.normalized : Vector3.zero));
                }
            }

            // Food groves object: { oca_oca: [...], phase_lemon_trees: [...], silver_parsnip: [...] }
            if (root.TryGetProperty("food_groves", out var fgEl) && fgEl.ValueKind == JsonValueKind.Object)
            {
                ManifestFoods.Clear();
                int idx = 0;
                foreach (var pair in new[] { ("oca_oca", "OcaocaVeggie", "rad"), ("phase_lemon_trees", "LemonFruit", "quantum"), ("silver_parsnip", "ParsnipVeggie", "mosaic") })
                {
                    if (!fgEl.TryGetProperty(pair.Item1, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                    foreach (var it in arr.EnumerateArray())
                        ManifestFoods.Add(ParseSpot(it, pair.Item2, pair.Item3, $"{pair.Item1}_{++idx}"));
                }
            }

            // Slime clusters object: { rad: [...], quantum: [...], mosaic: [...], glitch: [...], quicksilver: [...] }
            if (root.TryGetProperty("slime_clusters", out var scEl) && scEl.ValueKind == JsonValueKind.Object)
            {
                ManifestSlimeClusters.Clear();
                int idx = 0;
                foreach (var pair in new[] { ("rad", "Rad"), ("quantum", "Quantum"), ("mosaic", "Mosaic"), ("quicksilver", "Quicksilver"), ("glitch", "Glitch") })
                {
                    if (!scEl.TryGetProperty(pair.Item1, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                    foreach (var it in arr.EnumerateArray())
                        ManifestSlimeClusters.Add(ParseSpot(it, pair.Item2, pair.Item1, $"cluster_{pair.Item1}_{++idx}"));
                }
            }

            // Native SR2 cliff boulder / rock ridge anchors
            if (root.TryGetProperty("native_cliffs", out var ncEl) && ncEl.ValueKind == JsonValueKind.Array && ncEl.GetArrayLength() > 0)
            {
                ManifestCliffs.Clear();
                int idx = 0;
                foreach (var it in ncEl.EnumerateArray())
                    ManifestCliffs.Add(ParseSpot(it, "cliff_rock", "cove", $"cliff_{++idx}"));
            }

            // Native SR2 flora/rock/lantern scatter array
            if (root.TryGetProperty("native_scatter", out var nsEl) && nsEl.ValueKind == JsonValueKind.Array && nsEl.GetArrayLength() > 0)
            {
                ManifestFlora.Clear();
                int idx = 0;
                foreach (var it in nsEl.EnumerateArray())
                    ManifestFlora.Add(ParseSpot(it, "flora", "cove", $"scatter_{++idx}"));
            }

            // Walking footpaths (path_waypoints or paths: array of polylines or object of named polylines)
            ManifestPaths.Clear();
            JsonElement pathsEl = default;
            bool hasPaths = root.TryGetProperty("path_waypoints", out pathsEl) || root.TryGetProperty("paths", out pathsEl);
            if (hasPaths)
            {
                if (pathsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var it in pathsEl.EnumerateArray())
                    {
                        if (it.ValueKind == JsonValueKind.Array) AddPolyline(it);
                        else if (it.ValueKind == JsonValueKind.Object && (it.TryGetProperty("points", out var pts) || it.TryGetProperty("waypoints", out pts)))
                            AddPolyline(pts);
                    }
                }
                else if (pathsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in pathsEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Array) AddPolyline(prop.Value);
                        else if (prop.Value.ValueKind == JsonValueKind.Object && (prop.Value.TryGetProperty("points", out var pts) || prop.Value.TryGetProperty("waypoints", out pts)))
                            AddPolyline(pts);
                    }
                }
            }

            // Optional roadside border anchors
            if (root.TryGetProperty("path_borders", out var pbEl) && pbEl.ValueKind == JsonValueKind.Array && pbEl.GetArrayLength() > 0)
            {
                ManifestPathBorders.Clear();
                int idx = 0;
                foreach (var it in pbEl.EnumerateArray())
                    ManifestPathBorders.Add(ParseSpot(it, "rock", "cove", $"path_border_{++idx}"));
            }

            // Physical Map Nodes (node_south / node_north)
            if (root.TryGetProperty("map_nodes", out var mnEl))
            {
                ManifestMapNodes.Clear();
                int idx = 0;
                if (mnEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var it in mnEl.EnumerateArray())
                        ManifestMapNodes.Add(ParseSpot(it, "map_node", ReadString(it, "sector_half", ReadString(it, "biome", "south")), $"node_{++idx}"));
                }
                else if (mnEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in mnEl.EnumerateObject())
                    {
                        var se = ParseSpot(prop.Value, "map_node", prop.Name.Contains("north") ? "north" : "south", prop.Name);
                        se.Id = prop.Name;
                        ManifestMapNodes.Add(se);
                    }
                }
            }

            // Optional compact 64x64 minimap elevation grid
            if (root.TryGetProperty("minimap_heights", out var mhEl))
                ParseMinimapHeights(root, mhEl);
        }

        static void AddPolyline(JsonElement arr)
        {
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() < 2) return;
            var poly = new List<Vector3>(arr.GetArrayLength());
            foreach (var p in arr.EnumerateArray())
            {
                if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("pos", out var vp))
                    poly.Add(ReadVec3(vp, Vector3.zero));
                else
                    poly.Add(ReadVec3(p, Vector3.zero));
            }
            if (poly.Count >= 2) ManifestPaths.Add(poly);
        }

        static void ParseMinimapHeights(JsonElement root, JsonElement mhEl)
        {
            var vals = new List<float>(4096);
            if (mhEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var it in mhEl.EnumerateArray())
                {
                    if (it.ValueKind == JsonValueKind.Number) vals.Add(it.GetSingle());
                    else if (it.ValueKind == JsonValueKind.Array)
                        foreach (var sub in it.EnumerateArray())
                            if (sub.ValueKind == JsonValueKind.Number) vals.Add(sub.GetSingle());
                }
            }
            else if (mhEl.ValueKind == JsonValueKind.Object && mhEl.TryGetProperty("heights", out var hArr) && hArr.ValueKind == JsonValueKind.Array)
            {
                MinimapGridSize = (int)ReadFloat(mhEl, "grid", ReadFloat(mhEl, "size", 64f));
                MinimapMinY = ReadFloat(mhEl, "min_y", MinimapMinY);
                MinimapMaxY = ReadFloat(mhEl, "max_y", MinimapMaxY);
                foreach (var it in hArr.EnumerateArray())
                    if (it.ValueKind == JsonValueKind.Number) vals.Add(it.GetSingle());
            }

            if (vals.Count >= 16)
            {
                int side = Mathf.RoundToInt(Mathf.Sqrt(vals.Count));
                if (side * side == vals.Count) MinimapGridSize = side;
                else MinimapGridSize = Math.Max(4, (int)ReadFloat(root, "minimap_grid", 64f));
                float mn = float.MaxValue, mx = float.MinValue;
                foreach (float v in vals) { if (v < mn) mn = v; if (v > mx) mx = v; }
                MinimapMinY = ReadFloat(root, "minimap_min_y", mn);
                MinimapMaxY = ReadFloat(root, "minimap_max_y", mx);
                SetMinimapHeights(vals.ToArray());
            }
        }

        static void SetMinimapHeights(float[] arr)
        {
            MinimapHeights = arr ?? Array.Empty<float>();
            if (MinimapHeights.Length == 0) { _minimapHeightsJson = "[]"; return; }
            var ic = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(MinimapHeights.Length * 6 + 4);
            sb.Append('[');
            for (int i = 0; i < MinimapHeights.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(MinimapHeights[i].ToString("0.#", ic));
            }
            sb.Append(']');
            _minimapHeightsJson = sb.ToString();
        }

        static void EnsureMinimapHeightsSampled()
        {
            if (MinimapHeights != null && MinimapHeights.Length >= 256) return;
            if (TerrainCollider == null) return;
            const int N = 64;
            MinimapGridSize = N;
            float rad = IslandRadius;
            var arr = new float[N * N];
            float mn = 0f, mx = 10f;
            for (int iz = 0; iz < N; iz++)
            {
                float lz = Mathf.Lerp(-rad, rad, iz / (float)(N - 1));
                for (int ix = 0; ix < N; ix++)
                {
                    float lx = Mathf.Lerp(-rad, rad, ix / (float)(N - 1));
                    float y = -5f;
                    var ray = new Ray(new Vector3(IslandOrigin.x + lx, IslandOrigin.y + 140f, IslandOrigin.z + lz), Vector3.down);
                    if (TerrainCollider.Raycast(ray, out var hit, 200f))
                        y = hit.point.y - IslandOrigin.y;
                    arr[iz * N + ix] = y;
                    if (y < mn) mn = y;
                    if (y > mx) mx = y;
                }
            }
            MinimapMinY = mn;
            MinimapMaxY = mx;
            SetMinimapHeights(arr);
        }

        static void BuildTrackWaypointsWorld()
        {
            var pts = new List<Vector3>();
            var rawTans = new List<Vector3>();
            if (ManifestTrackWaypoints.Count >= 3)
            {
                foreach (var (lp, lt) in ManifestTrackWaypoints)
                {
                    Vector3 wp = IslandOrigin + lp;
                    if (SampleIslandGround(lp, out var gh, out _)) wp = gh + Vector3.up * 0.25f;
                    pts.Add(wp);
                    rawTans.Add(lt);
                }
            }
            else if (ManifestGates.Count >= 3)
            {
                foreach (var g in ManifestGates)
                {
                    Vector3 wp = IslandOrigin + g.LocalPos;
                    if (SampleIslandGround(g.LocalPos, out var gh, out _)) wp = gh + Vector3.up * 0.25f;
                    pts.Add(wp);
                    rawTans.Add(g.Tangent);
                }
            }

            int n = pts.Count;
            if (n < 3)
            {
                QuicksilverTrackWaypoints = Array.Empty<Vector3>();
                QuicksilverTrackTangents = Array.Empty<Vector3>();
                return;
            }
            var tans = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 t = rawTans[i];
                t.y = 0f;
                if (t.sqrMagnitude < 1e-4f)
                {
                    t = pts[(i + 1) % n] - pts[(i - 1 + n) % n];
                    t.y = 0f;
                }
                tans[i] = t.sqrMagnitude > 1e-4f ? t.normalized : Vector3.forward;
            }
            QuicksilverTrackWaypoints = pts.ToArray();
            QuicksilverTrackTangents = tans;
        }

        static void PopulateDefaultManifest()
        {
            ManifestProps.Clear();
            ManifestRuinArches.Clear();
            ManifestWayposts.Clear();
            ManifestFlora.Clear();
            ManifestCliffs.Clear();
            ManifestFoods.Clear();
            ManifestGates.Clear();
            ManifestSlimeClusters.Clear();
            ManifestTrackWaypoints.Clear();
            ManifestPaths.Clear();
            ManifestPathBorders.Clear();
            ManifestMapNodes.Clear();
            ManifestMapNodes.Add(new SpotEntry { Id = "node_south", Kind = "map_node", Biome = "south", LocalPos = new Vector3(22f, 8.5f, -158f), Yaw = 215f });
            ManifestMapNodes.Add(new SpotEntry { Id = "node_north", Kind = "map_node", Biome = "north", LocalPos = new Vector3(0f, 50.8f, 34f), Yaw = 180f });

            // Emerald Rad Hollow crystal spires
            ManifestProps.Add(new SpotEntry { Id = "rad_crystal_1", Kind = "crystal_rad", Biome = "rad", LocalPos = new Vector3(-48f, 6.8f, -18f), Yaw = 20f, Scale = 1.25f });
            ManifestProps.Add(new SpotEntry { Id = "rad_crystal_2", Kind = "crystal_rad", Biome = "rad", LocalPos = new Vector3(-35f, 6.6f, -31f), Yaw = 135f, Scale = 1.05f });
            ManifestProps.Add(new SpotEntry { Id = "rad_crystal_3", Kind = "crystal_rad", Biome = "rad", LocalPos = new Vector3(-52f, 7.2f, -30f), Yaw = 250f, Scale = 1.35f });
            ManifestProps.Add(new SpotEntry { Id = "rad_crystal_4", Kind = "crystal_rad", Biome = "rad", LocalPos = new Vector3(-33f, 7.0f, -16f), Yaw = 75f, Scale = 0.95f });

            // Quantum Ruins Terrace ancient monoliths
            ManifestProps.Add(new SpotEntry { Id = "quantum_mono_1", Kind = "monolith", Biome = "quantum", LocalPos = new Vector3(38f, 12.5f, -12f), Yaw = 15f, Scale = 1.15f });
            ManifestProps.Add(new SpotEntry { Id = "quantum_mono_2", Kind = "monolith", Biome = "quantum", LocalPos = new Vector3(52f, 12.6f, -6f), Yaw = 105f, Scale = 1.30f });
            ManifestProps.Add(new SpotEntry { Id = "quantum_mono_3", Kind = "monolith", Biome = "quantum", LocalPos = new Vector3(48f, 12.5f, 8f), Yaw = 200f, Scale = 1.10f });
            ManifestProps.Add(new SpotEntry { Id = "quantum_mono_4", Kind = "monolith", Biome = "quantum", LocalPos = new Vector3(35f, 12.5f, 4f), Yaw = 295f, Scale = 1.00f });

            // Mosaic Crystal Summit prismatic spires
            ManifestProps.Add(new SpotEntry { Id = "mosaic_crystal_1", Kind = "crystal_mosaic", Biome = "mosaic", LocalPos = new Vector3(-9f, 21.0f, 44f), Yaw = 10f, Scale = 1.40f });
            ManifestProps.Add(new SpotEntry { Id = "mosaic_crystal_2", Kind = "crystal_mosaic", Biome = "mosaic", LocalPos = new Vector3(10f, 21.0f, 43f), Yaw = 140f, Scale = 1.35f });
            ManifestProps.Add(new SpotEntry { Id = "mosaic_crystal_3", Kind = "crystal_mosaic", Biome = "mosaic", LocalPos = new Vector3(0f, 21.1f, 49f), Yaw = 260f, Scale = 1.55f });
            ManifestProps.Add(new SpotEntry { Id = "mosaic_crystal_4", Kind = "crystal_mosaic", Biome = "mosaic", LocalPos = new Vector3(-12f, 20.8f, 30f), Yaw = 55f, Scale = 1.10f });
            ManifestProps.Add(new SpotEntry { Id = "mosaic_crystal_5", Kind = "crystal_mosaic", Biome = "mosaic", LocalPos = new Vector3(12f, 20.8f, 30f), Yaw = 315f, Scale = 1.15f });

            // Glitch Anomaly Alcove cyan-magenta anomaly spires
            ManifestProps.Add(new SpotEntry { Id = "glitch_crystal_1", Kind = "crystal_glitch", Biome = "glitch", LocalPos = new Vector3(-52f, 10.6f, 38f), Yaw = 30f, Scale = 1.30f });
            ManifestProps.Add(new SpotEntry { Id = "glitch_crystal_2", Kind = "crystal_glitch", Biome = "glitch", LocalPos = new Vector3(-37f, 10.5f, 42f), Yaw = 160f, Scale = 1.15f });
            ManifestProps.Add(new SpotEntry { Id = "glitch_crystal_3", Kind = "crystal_glitch", Biome = "glitch", LocalPos = new Vector3(-48f, 10.5f, 24f), Yaw = 240f, Scale = 1.10f });

            // Arrival Cove framing monoliths
            ManifestProps.Add(new SpotEntry { Id = "cove_mono_1", Kind = "monolith", Biome = "cove", LocalPos = new Vector3(-9.5f, 3.8f, -58f), Yaw = 25f, Scale = 0.85f });
            ManifestProps.Add(new SpotEntry { Id = "cove_mono_2", Kind = "monolith", Biome = "cove", LocalPos = new Vector3(9.5f, 3.8f, -58f), Yaw = -25f, Scale = 0.85f });

            // 6 Quicksilver Canyon Circuit boost gates around the sweeping outer loop
            ManifestGates.Add(new SpotEntry { Id = "qs_gate_1", Kind = "qs_gate", Biome = "quicksilver", LocalPos = new Vector3(26f, 9.5f, -34f), Yaw = 45f, Scale = 1f });
            ManifestGates.Add(new SpotEntry { Id = "qs_gate_2", Kind = "qs_gate", Biome = "quicksilver", LocalPos = new Vector3(62f, 11.5f, 12f), Yaw = -10f, Scale = 1f });
            ManifestGates.Add(new SpotEntry { Id = "qs_gate_3", Kind = "qs_gate", Biome = "quicksilver", LocalPos = new Vector3(44f, 12.0f, 52f), Yaw = -55f, Scale = 1f });
            ManifestGates.Add(new SpotEntry { Id = "qs_gate_4", Kind = "qs_gate", Biome = "quicksilver", LocalPos = new Vector3(-8f, 12.5f, 68f), Yaw = -95f, Scale = 1f });
            ManifestGates.Add(new SpotEntry { Id = "qs_gate_5", Kind = "qs_gate", Biome = "quicksilver", LocalPos = new Vector3(-60f, 10.5f, 14f), Yaw = 165f, Scale = 1f });
            ManifestGates.Add(new SpotEntry { Id = "qs_gate_6", Kind = "qs_gate", Biome = "quicksilver", LocalPos = new Vector3(-26f, 8.5f, -46f), Yaw = 115f, Scale = 1f });

            // SR1 Food Groves
            ManifestFoods.Add(new SpotEntry { Id = "oca_patch_1", Kind = "OcaocaVeggie", Biome = "rad", LocalPos = new Vector3(-39f, 6.5f, -21f), Yaw = 10f });
            ManifestFoods.Add(new SpotEntry { Id = "oca_patch_2", Kind = "OcaocaVeggie", Biome = "rad", LocalPos = new Vector3(-46f, 6.6f, -28f), Yaw = 120f });
            ManifestFoods.Add(new SpotEntry { Id = "lemon_tree_1", Kind = "LemonFruit", Biome = "quantum", LocalPos = new Vector3(42f, 12.5f, -8f), Yaw = 35f });
            ManifestFoods.Add(new SpotEntry { Id = "lemon_tree_2", Kind = "LemonFruit", Biome = "quantum", LocalPos = new Vector3(49f, 12.5f, 2f), Yaw = 210f });
            ManifestFoods.Add(new SpotEntry { Id = "parsnip_patch_1", Kind = "ParsnipVeggie", Biome = "mosaic", LocalPos = new Vector3(-5f, 21.0f, 34f), Yaw = 45f });
            ManifestFoods.Add(new SpotEntry { Id = "parsnip_patch_2", Kind = "ParsnipVeggie", Biome = "mosaic", LocalPos = new Vector3(6f, 21.0f, 38f), Yaw = 195f });

            // 5 Biome Slime Clusters
            ManifestSlimeClusters.Add(new SpotEntry { Id = "cluster_rad", Kind = "Rad", Biome = "rad", LocalPos = new Vector3(-42f, 6.5f, -24f) });
            ManifestSlimeClusters.Add(new SpotEntry { Id = "cluster_quantum", Kind = "Quantum", Biome = "quantum", LocalPos = new Vector3(44f, 12.5f, -2f) });
            ManifestSlimeClusters.Add(new SpotEntry { Id = "cluster_mosaic", Kind = "Mosaic", Biome = "mosaic", LocalPos = new Vector3(0f, 21.0f, 36f) });
            ManifestSlimeClusters.Add(new SpotEntry { Id = "cluster_quicksilver", Kind = "Quicksilver", Biome = "quicksilver", LocalPos = new Vector3(38f, 11.2f, 44f) });
            ManifestSlimeClusters.Add(new SpotEntry { Id = "cluster_glitch", Kind = "Glitch", Biome = "glitch", LocalPos = new Vector3(-44f, 10.5f, 34f) });
        }

        // ------------------------------------------------------------------ world setup & teardown

        static IEnumerator SetupCo(string reason, int gen)
        {
            _setupRunning = true;
            try
            {
                EnsureManifestLoaded();
                float deadline = Time.unscaledTime + 20f;
                Scene consScene = default;
                while (Time.unscaledTime < deadline)
                {
                    if (gen != _sessionGen || !IsIslandEnabled || !IsInHostGroup())
                        yield break;
                    var loader = GetSceneLoader();
                    bool loading = loader != null && loader.IsSceneLoadInProgress;
                    consScene = SceneManager.GetSceneByName("zoneConservatory");
                    if (!loading && consScene.IsValid() && consScene.isLoaded && U.Player != null)
                    {
                        // Wait until Conservatory terrain colliders actually respond to a raycast
                        if (HasConservatoryGround()) break;
                    }
                    yield return new WaitForSecondsRealtime(0.35f);
                }

                if (gen != _sessionGen || !IsIslandEnabled || !IsInHostGroup()) yield break;
                var postLoader = GetSceneLoader();
                if ((postLoader != null && postLoader.IsSceneLoadInProgress) || !U.Alive(U.Player))
                    yield break;
                if (!consScene.IsValid() || !consScene.isLoaded)
                    consScene = SceneManager.GetSceneByName("zoneConservatory");
                if (!consScene.IsValid() || !consScene.isLoaded) yield break;

                BuildWorld(consScene, reason);
            }
            finally
            {
                if (gen == _sessionGen) _setupRunning = false;
            }
        }

        static bool HasConservatoryGround()
        {
            Vector3 anchor = ConservatoryAnchor();
            return Physics.Raycast(anchor + Vector3.up * 25f, Vector3.down, 60f, U.GroundMask & ~(1 << 4), QueryTriggerInteraction.Ignore);
        }

        static Vector3 ConservatoryAnchor()
        {
            try
            {
                var sg = GetCurrentSceneGroup();
                if (sg != null && sg.InitialPlayerPosition.sqrMagnitude > 1f)
                    return sg.InitialPlayerPosition;
            }
            catch { }
            return new Vector3(541.6f, 18.6f, 349.3f);
        }

        static readonly (string Key, string MeshName)[] TiledSurfaces =
        {
            ("grass", "island_surf_grass"),
            ("cliff", "island_surf_cliff"),
            ("sand", "island_surf_sand"),
            ("stone", "island_surf_stone"),
            ("path", "island_surf_path"),
            ("track", "island_surf_track"),
            ("biome", "island_surf_biome"),
        };

        static float ProbeSeaLevel()
        {
            try
            {
                var sea = GameObject.Find("SeaPlaneRender");
                if (sea != null)
                {
                    float y = sea.transform.position.y;
                    if (y >= -18f && y <= 5f) return y;
                }
                foreach (var r in Object.FindObjectsOfType<Renderer>())
                {
                    if (r == null) continue;
                    string n = r.gameObject.name;
                    if (n.IndexOf("SeaPlaneRender", StringComparison.OrdinalIgnoreCase) >= 0
                        || n.StartsWith("oceanBlade_", StringComparison.OrdinalIgnoreCase))
                    {
                        float y = r.transform.position.y;
                        if (y >= -18f && y <= 5f) return y;
                    }
                }
            }
            catch { }
            return -7.0f;
        }

        static void BuildWorld(Scene hostScene, string reason)
        {
            Teardown();
            EnsureManifestLoaded();

            // Prefer XL unified physics collider mesh (island_terrain_col), fall back to legacy island_terrain
            var colMesh = Res.Bytes("island_terrain_col.csm") != null
                ? Res.Mesh("island_terrain_col")
                : Res.Mesh("island_terrain");
            if (colMesh == null)
            {
                Log.Warning("[island] neither island_terrain_col.csm nor island_terrain.csm embedded; skipping Classic Island build");
                return;
            }

            // Probe SR2's native FollowPlayer Slime Sea elevation (Y = -7.0 in ConservatoryFields) and pick a clean offshore origin
            float seaY = ProbeSeaLevel();
            IslandOrigin = PickSafeOffshoreOrigin(seaY);

            // Harvest real native SR2 triplanar & StaticUV materials/textures from loaded zoneConservatory assets
            // (rebuilt every time ConservatoryFields loads so scene-local textures are always live & height ramps match seaY)
            ClassicIslandProps.RefreshNativeTextures(IslandOrigin.y);

            IslandRoot = new GameObject("ClassicSlimes_ClassicIsland");
            IslandRoot.layer = 0;
            IslandRoot.transform.position = IslandOrigin;
            if (hostScene.IsValid() && hostScene.isLoaded)
                SceneManager.MoveGameObjectToScene(IslandRoot, hostScene);

            // 1. Unified watertight concave MeshCollider on layer 0 (U.GroundMask + KCC + Slime + Vacpack solid!)
            var colGo = new GameObject("ClassicIsland_TerrainCollider");
            colGo.layer = 0;
            colGo.isStatic = false;
            colGo.transform.SetParent(IslandRoot.transform, false);
            TerrainCollider = colGo.AddComponent<MeshCollider>();
            TerrainCollider.sharedMesh = colMesh;
            TerrainCollider.convex = false;
            TerrainCollider.isTrigger = false;
            Physics.SyncTransforms();

            // 1b. Attach the 6 high-res tiled surface meshes bound to native SR2 TerrainLayers / materials
            SurfaceMeshCount = 0;
            int visTris = 0;
            foreach (var (key, meshName) in TiledSurfaces)
            {
                if (Res.Bytes(meshName + ".csm") == null) continue;
                var sm = Res.Mesh(meshName);
                if (sm == null) continue;
                var sgo = new GameObject("ClassicIsland_Surf_" + key);
                sgo.layer = 0;
                sgo.isStatic = false;
                sgo.transform.SetParent(IslandRoot.transform, false);
                sgo.AddComponent<MeshFilter>().sharedMesh = sm;
                var smr = sgo.AddComponent<MeshRenderer>();
                smr.sharedMaterial = ClassicIslandProps.SurfaceMaterial(key);
                smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                smr.receiveShadows = true;
                SurfaceMeshCount++;
                visTris += sm.triangles.Length / 3;
            }

            // Legacy fallback if XL 6-surface meshes are not present
            if (SurfaceMeshCount == 0)
            {
                colGo.AddComponent<MeshFilter>().sharedMesh = colMesh;
                var terrainMr = colGo.AddComponent<MeshRenderer>();
                terrainMr.sharedMaterial = ClassicIslandProps.TerrainMaterial();
                terrainMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                terrainMr.receiveShadows = true;
                visTris = colMesh.triangles.Length / 3;
            }

            // Ensure Slime Sea covers full 640x640 m IslandOrigin & audit KillOnTrigger volumes
            EnsureOceanCoverage(hostScene);
            AuditKillTriggers();

            // Build world-space Quicksilver circuit waypoints & minimap heightfield
            BuildTrackWaypointsWorld();
            EnsureMinimapHeightsSampled();

            // Sanitize any manifest prop/waypost/food placements that encroach on roads/track or sit on cliff lips
            // BEFORE ClassicIslandProps.Populate() and ClassicIslandFoliage.Build() read them!
            SanitizeManifestPlacements();

            // Verify downward terrain hit right away
            bool hitCenter = SampleIslandGround(LocalArrivalSpawn, out var coveHit, out var coveNrm);
            Log.Msg($"[island] built ({reason}) at {IslandOrigin} r={IslandRadius:0}m, colTris={colMesh.triangles.Length / 3} visTris={visTris} surfs={SurfaceMeshCount} trackPts={QuicksilverTrackWaypoints.Length}, coveHit={hitCenter} y={(hitCenter ? coveHit.y : -999f):F2} nrmY={(hitCenter ? coveNrm.y : 0f):F2}, sea={_seaCoverageNote}, killOverlaps={_killTriggerOverlaps}");

            // 2. Island Return Portal at Arrival Cove Plaza (multi-point grounded, strictly upright, zero floating base corner)
            Vector3 islandPortalWorld = IslandOrigin + LocalArrivalPortal;
            if (SampleIslandGround(LocalArrivalPortal, out var ipHit, out _))
            {
                float minPortalGroundY = ipHit.y;
                for (int k = 0; k < 8; k++)
                {
                    float a = k * 45f * Mathf.Deg2Rad;
                    var probe = new Vector3(LocalArrivalPortal.x + Mathf.Cos(a) * 2.95f, LocalArrivalPortal.y, LocalArrivalPortal.z + Mathf.Sin(a) * 2.95f);
                    if (SampleIslandGround(probe, out var ph, out _) && ph.y < minPortalGroundY)
                        minPortalGroundY = ph.y;
                }
                // island_portal_arch.csm base skirt plunges to -0.65 m -> guarantee bottom sits >= 0.25 m underground at all 8 perimeter points
                float maxAllowedY = minPortalGroundY - 0.25f - (-0.65f);
                islandPortalWorld = new Vector3(ipHit.x, Mathf.Min(ipHit.y, maxAllowedY), ipHit.z);
            }
            IslandPortalPos = islandPortalWorld;
            IslandPortalYaw = LocalArrivalPortalYaw;
            var islandPortalGo = BuildPortalVisual("ClassicIsland_ReturnPortal", IslandRoot.transform, IslandPortalPos, IslandPortalYaw, false, out _islandVortexDisc, out _islandHumSectr, out _islandHumFallback);
            if (islandPortalGo != null) islandPortalGo.layer = 0;

            Vector3 arrWorld = IslandOrigin + LocalArrivalSpawn;
            if (SampleIslandGround(LocalArrivalSpawn, out var arrHit, out _))
                arrWorld = arrHit + Vector3.up * 0.25f;
            IslandArrivalPos = arrWorld;
            IslandArrivalYaw = LocalArrivalSpawnYaw;

            // 3. Conservatory Ancient Portal (raycast grounded onto scenic zoneConservatory coastal overlook!)
            PlaceConservatoryPortal(hostScene);

            // 4. Custom architectural props, crystal spires, Quicksilver gates, native SR2 cliffs, and SR1 food groves
            ClassicIslandProps.Populate(IslandRoot.transform);

            // 5. SECTR-style 8x8 chunk streaming, Tier-0 skyline silhouettes, multi-tree groves, roadside borders & 3D waving grass carpets
            ClassicIslandFoliage.Build(IslandRoot.transform);

            // 6. Physical interactive Map Nodes & native M Map overlay
            ClassicIslandMap.Build(IslandRoot.transform);

            Built = true;
            _wasOnIsland = IsPlayerOnIsland();
            if (U.Player != null) ClassicIslandFoliage.Tick(U.Player.transform.position);
            if (_wasOnIsland)
            {
                ClassicIslandGroves.EnsurePopulated(true);
                ClassicIslandSpawns.EnsurePopulated(true);
            }

            // Complete any queued cross-SceneGroup Creator Toolkit teleport!
            if (!string.IsNullOrEmpty(_pendingCrossGroupDest))
            {
                string dest = _pendingCrossGroupDest;
                _pendingCrossGroupDest = null;
                _saveResumeDoneForSession = true;
                if (Time.unscaledTime <= _pendingCrossGroupUntil && U.Player != null)
                {
                    TryWarpToDestination(dest, out string msg);
                    Log.Msg("[island] completed cross-scene warp: " + msg);
                }
            }
            else if (!string.Equals(reason, "dev-rebuild", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(reason, "dev-tp", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(reason, "interop-tp", StringComparison.OrdinalIgnoreCase))
            {
                // Seamless save-resume: if player last saved on Classic Island, restore them right where they stood
                TryBeginIslandResume("build:" + reason);
            }

            if (_savedGameLoadedForSession)
                ClassicIslandSpawns.RestoreRelocatedIslandActors();
        }

        static bool HasGroundColliderAt(Vector3 center, float radius)
        {
            var cols = Physics.OverlapSphere(center, radius, U.GroundMask, QueryTriggerInteraction.Ignore);
            if (cols == null) return false;
            foreach (var c in cols)
            {
                if (c == null || c.gameObject.layer == 4) continue;
                string n = c.gameObject.name;
                if (n.IndexOf("sea", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("ocean", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                return true;
            }
            return false;
        }

        static Vector3 PickSafeOffshoreOrigin(float seaY)
        {
            float rad = Mathf.Max(125f, IslandRadius);
            float ringR = Mathf.Max(80f, rad - 90f);
            float probeR = Mathf.Min(135f, rad * 0.45f);
            foreach (var raw in OffshoreCandidates)
            {
                var cand = new Vector3(raw.x, seaY, raw.z);
                bool blocked = false;
                try
                {
                    if (HasGroundColliderAt(cand + Vector3.up * 26f, probeR)) blocked = true;
                    for (int k = 0; k < 8 && !blocked; k++)
                    {
                        float a = k * 45f * Mathf.Deg2Rad;
                        var pt = cand + new Vector3(Mathf.Cos(a) * ringR, 26f, Mathf.Sin(a) * ringR);
                        if (HasGroundColliderAt(pt, probeR)) blocked = true;
                    }
                }
                catch { }
                if (!blocked) return cand;
            }
            return new Vector3(OffshoreCandidates[0].x, seaY, OffshoreCandidates[0].z);
        }

        static void EnsureOceanCoverage(Scene hostScene)
        {
            _seaCloned = false;
            _seaCoverageNote = "none";
            try
            {
                // SR2's ConservatoryFields ocean (SeaPlaneRender + 84 oceanBlade_* tiles) lives under FollowPlayer
                // at Y = -7.0 and tracks Beatrix seamlessly anywhere offshore — NEVER clone a fake patch over it!
                var seaObj = GameObject.Find("SeaPlaneRender");
                if (seaObj != null)
                {
                    _seaCoverageNote = $"follow-native(SeaPlaneRender y={seaObj.transform.position.y:F1})";
                    return;
                }
                foreach (var r in Object.FindObjectsOfType<Renderer>())
                {
                    if (r == null) continue;
                    string n = r.gameObject.name;
                    if (n.StartsWith("oceanBlade_", StringComparison.OrdinalIgnoreCase)
                        || n.IndexOf("SeaPlaneRender", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _seaCoverageNote = $"follow-native({n} y={r.transform.position.y:F1})";
                        return;
                    }
                }

                // Fallback only if a future SR2 patch removes FollowPlayer ocean
                float margin = Mathf.Max(160f, IslandRadius + 70f);
                Renderer sampleSea = null;
                bool covered = false;
                foreach (var r in Object.FindObjectsOfType<Renderer>())
                {
                    if (r == null || !r.enabled) continue;
                    if (r.gameObject.layer != 4) continue;
                    if (sampleSea == null) sampleSea = r;
                    var b = r.bounds;
                    if (IslandOrigin.x >= b.min.x + margin && IslandOrigin.x <= b.max.x - margin
                        && IslandOrigin.z >= b.min.z + margin && IslandOrigin.z <= b.max.z - margin)
                    {
                        covered = true;
                        _seaCoverageNote = $"native({r.name} {b.min.x:0}..{b.max.x:0},{b.min.z:0}..{b.max.z:0})";
                        break;
                    }
                }
                if (!covered && sampleSea != null)
                {
                    var mf = sampleSea.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null)
                    {
                        float targetSpan = Mathf.Max(1400f, IslandRadius * 2f + 760f);
                        var seaClone = new GameObject("ClassicIsland_SeaPatch");
                        seaClone.layer = 4;
                        seaClone.transform.SetParent(IslandRoot.transform, false);
                        seaClone.transform.position = new Vector3(IslandOrigin.x, IslandOrigin.y + 0.05f, IslandOrigin.z);
                        var sb = sampleSea.bounds;
                        float sx = sb.size.x > 1f ? Mathf.Max(1f, targetSpan / sb.size.x) : 6f;
                        float sz = sb.size.z > 1f ? Mathf.Max(1f, targetSpan / sb.size.z) : 6f;
                        seaClone.transform.localScale = new Vector3(sx, 1f, sz);
                        seaClone.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                        var mr = seaClone.AddComponent<MeshRenderer>();
                        mr.sharedMaterials = sampleSea.sharedMaterials;
                        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        mr.receiveShadows = true;
                        _seaCloned = true;
                        _seaCoverageNote = $"cloned({sampleSea.name} span={targetSpan:0}m y={IslandOrigin.y:F1})";
                    }
                }
            }
            catch (Exception e) { _seaCoverageNote = "err:" + e.Message; }
        }

        static void AuditKillTriggers()
        {
            _killTriggerOverlaps = 0;
            try
            {
                float span = IslandRadius * 2f + 30f;
                var islandBox = new Bounds(IslandOrigin + Vector3.up * 34f, new Vector3(span, 66f, span));
                foreach (var k in Object.FindObjectsOfType<KillOnTrigger>())
                {
                    if (k == null || !k.isActiveAndEnabled) continue;
                    var col = k.GetComponent<Collider>();
                    if (col == null) continue;
                    // Ignore underwater seaKillCube (bounds.max.y == seaY == IslandOrigin.y)
                    if (col.bounds.Intersects(islandBox) && col.bounds.max.y > IslandOrigin.y + 1.5f)
                    {
                        _killTriggerOverlaps++;
                        Log.Warning($"[island] KillOnTrigger '{k.name}' intersects island above sea+1.5m ({col.bounds.min}..{col.bounds.max})");
                    }
                }
            }
            catch { }
        }

        public static bool SampleIslandGround(Vector3 localXZ, out Vector3 worldPoint, out Vector3 worldNormal)
        {
            worldPoint = IslandOrigin + localXZ;
            worldNormal = Vector3.up;
            var origin = new Vector3(IslandOrigin.x + localXZ.x, IslandOrigin.y + 140f, IslandOrigin.z + localXZ.z);
            if (TerrainCollider != null)
            {
                if (TerrainCollider.Raycast(new Ray(origin, Vector3.down), out var hit, 200f))
                {
                    worldPoint = hit.point;
                    worldNormal = hit.normal;
                    return true;
                }
            }
            int nonWaterMask = U.GroundMask & ~(1 << 4);
            if (Physics.Raycast(origin, Vector3.down, out var phit, 200f, nonWaterMask, QueryTriggerInteraction.Ignore))
            {
                if (TerrainCollider == null || IsClassicSlimesCollider(phit.collider))
                {
                    worldPoint = phit.point;
                    worldNormal = phit.normal;
                    return true;
                }
            }
            return false;
        }

        static bool IsClassicSlimesCollider(Collider c)
        {
            if (c == null) return false;
            var root = c.transform.root;
            return root != null && root.name != null && root.name.StartsWith("ClassicSlimes_", StringComparison.Ordinal);
        }

        internal static bool RaycastWorldGroundExcludingMod(Vector3 origin, float maxDist, out RaycastHit bestHit)
        {
            bestHit = default;
            var hits = Physics.RaycastAll(origin, Vector3.down, maxDist, U.GroundMask, QueryTriggerInteraction.Ignore);
            if (hits == null || hits.Length == 0) return false;
            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                var h = hits[i];
                if (h.collider == null || IsClassicSlimesCollider(h.collider)) continue;
                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestHit = h;
                    found = true;
                }
            }
            return found;
        }

        static bool HasNonModObstacleSphere(Vector3 center, float radius)
        {
            var cols = Physics.OverlapSphere(center, radius, U.GroundMask, QueryTriggerInteraction.Ignore);
            if (cols == null) return false;
            foreach (var c in cols)
            {
                if (c == null || IsClassicSlimesCollider(c)) continue;
                return true;
            }
            return false;
        }

        static void SanitizeManifestPlacements()
        {
            if (TerrainCollider == null) return;

            var occupied = new List<(Vector2 pos, float rad)>(128);
            occupied.Add((new Vector2(LocalArrivalPortal.x, LocalArrivalPortal.z), 12.5f));
            occupied.Add((new Vector2(LocalArrivalSpawn.x, LocalArrivalSpawn.z), 6.0f));
            foreach (var mn in ManifestMapNodes)
                occupied.Add((new Vector2(mn.LocalPos.x, mn.LocalPos.z), 5.2f));
            foreach (var ar in ManifestRuinArches)
                occupied.Add((new Vector2(ar.LocalPos.x, ar.LocalPos.z), 5.2f));
            foreach (var g in ManifestGates)
                occupied.Add((new Vector2(g.LocalPos.x, g.LocalPos.z), 7.2f));

            bool EvaluateSpot(Vector3 cand, float footR, float minPathD, float minTrackD, float maxSlopeDeg, float maxDrop,
                List<(Vector2 pos, float rad)> occ, float selfClearR, out float groundY, out float slopeDeg, out float drop)
            {
                groundY = 0f; slopeDeg = 90f; drop = 99f;
                if (MinDistToPathsXZ(cand.x, cand.z) < minPathD) return false;
                if (MinDistToTrackXZ(cand.x, cand.z) < minTrackD) return false;
                for (int i = 0; i < occ.Count; i++)
                {
                    float dx = cand.x - occ[i].pos.x;
                    float dz = cand.z - occ[i].pos.y;
                    float md = occ[i].rad + selfClearR;
                    if (dx * dx + dz * dz < md * md) return false;
                }
                if (!SampleIslandGround(cand, out var cHit, out var cNrm)) return false;
                if (cHit.y < IslandOrigin.y + 2.2f) return false;
                slopeDeg = Mathf.Acos(Mathf.Clamp(cNrm.y, -1f, 1f)) * Mathf.Rad2Deg;
                if (slopeDeg > maxSlopeDeg) return false;
                float minY = cHit.y, maxY = cHit.y;
                for (int k = 0; k < 8; k++)
                {
                    float a = k * 45f * Mathf.Deg2Rad;
                    var p = new Vector3(cand.x + Mathf.Cos(a) * footR, cand.y, cand.z + Mathf.Sin(a) * footR);
                    if (!SampleIslandGround(p, out var h, out _)) return false;
                    if (h.y < minY) minY = h.y;
                    if (h.y > maxY) maxY = h.y;
                }
                drop = cHit.y - minY;
                float rise = maxY - cHit.y;
                if (drop > maxDrop || rise > maxDrop + 0.18f) return false;
                groundY = cHit.y - IslandOrigin.y;
                return true;
            }

            bool RelocateIfNeeded(SpotEntry sp, float footR, float minPathD, float minTrackD, float maxSlopeDeg, float maxDrop, float selfClearR, float maxSearchR)
            {
                if (EvaluateSpot(sp.LocalPos, footR, minPathD, minTrackD, maxSlopeDeg, maxDrop, occupied, selfClearR, out _, out _, out _))
                    return false;

                float[] rings = { 1.6f, 2.8f, 4.2f, 5.8f, 7.6f, 9.6f, 11.5f };
                bool found = false;
                Vector3 best = sp.LocalPos;
                float bestScore = float.MaxValue;
                for (int ri = 0; ri < rings.Length; ri++)
                {
                    float r = rings[ri];
                    if (r > maxSearchR) break;
                    int steps = 16;
                    for (int k = 0; k < steps; k++)
                    {
                        float a = (k * (360f / steps) + ri * 11.25f) * Mathf.Deg2Rad;
                        var cand = new Vector3(sp.LocalPos.x + Mathf.Cos(a) * r, sp.LocalPos.y, sp.LocalPos.z + Mathf.Sin(a) * r);
                        if (!EvaluateSpot(cand, footR, minPathD, minTrackD, maxSlopeDeg, maxDrop, occupied, selfClearR, out float gy, out float sl, out float dr))
                            continue;
                        float score = r + sl * 0.25f + dr * 3.0f;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = new Vector3(cand.x, gy, cand.z);
                            found = true;
                        }
                    }
                    if (found && r >= 4.2f) break;
                }
                if (found)
                {
                    sp.LocalPos = best;
                    return true;
                }
                return false;
            }

            int movedWayposts = 0, movedMonoliths = 0, movedFoods = 0;

            // 1. Wayposts: keep strictly outside the 10m track curbs (>= 7.2 m) and clear of walking path decks (>= 3.35 m) on gentle verges
            for (int i = 0; i < ManifestWayposts.Count; i++)
            {
                var wp = ManifestWayposts[i];
                if (RelocateIfNeeded(wp, 0.58f, 3.35f, 7.2f, 14.5f, 0.26f, 1.0f, 9.6f))
                    movedWayposts++;
                occupied.Add((new Vector2(wp.LocalPos.x, wp.LocalPos.z), 1.4f));
            }

            // 2. Monoliths & crystals: keep clear of walking paths (>= 3.65 m) and track (>= 7.2 m)
            for (int i = 0; i < ManifestProps.Count; i++)
            {
                var pr = ManifestProps[i];
                string kl = (pr.Kind ?? "").ToLowerInvariant();
                if (kl.Contains("arch") || kl.Contains("waypost") || kl.Contains("signpost")) continue;
                bool isCrystal = kl.Contains("crystal") || kl.Contains("spire");
                if (!isCrystal)
                {
                    if (RelocateIfNeeded(pr, 1.05f * Mathf.Clamp(pr.Scale, 0.7f, 1.8f), 3.65f, 7.2f, 28.5f, 0.65f, 1.4f, 7.6f))
                        movedMonoliths++;
                    occupied.Add((new Vector2(pr.LocalPos.x, pr.LocalPos.z), 1.6f));
                }
                else
                {
                    occupied.Add((new Vector2(pr.LocalPos.x, pr.LocalPos.z), 2.1f));
                }
            }

            // 3. Food Groves: ZERO veggie beds on walking paths (fixes oca_oca_6!) and ZERO hanging on steep cliff lips (fixes silver_parsnip_5!)
            for (int i = 0; i < ManifestFoods.Count; i++)
            {
                var fg = ManifestFoods[i];
                string kl = (fg.Kind ?? "").ToLowerInvariant();
                bool isTree = kl.Contains("lemon") || kl.Contains("pogo") || kl.Contains("cuberry");
                float footR = isTree ? 1.15f : 1.65f;
                float minPath = isTree ? 4.0f : 4.2f;
                float maxSlope = isTree ? 11.5f : 10.0f;
                float maxDrop = isTree ? 0.24f : 0.25f;
                if (RelocateIfNeeded(fg, footR, minPath, 7.6f, maxSlope, maxDrop, 2.2f, 11.5f))
                    movedFoods++;
                occupied.Add((new Vector2(fg.LocalPos.x, fg.LocalPos.z), 2.6f));
            }

            if (movedWayposts + movedMonoliths + movedFoods > 0)
                Log.Msg($"[island] sanitized manifest placements: wayposts={movedWayposts}, monoliths={movedMonoliths}, foods={movedFoods}");
        }

        static Vector3 ComputePortalPlinthPos(Vector3 groundPt, float yaw, bool hasPlinth)
        {
            if (!hasPlinth) return groundPt + Vector3.up * -0.06f;

            // island_portal_plinth.csm steps descend cleanly from z=-0.02 down to Step 5 at z=-0.66 (y=+6.64m forward),
            // while its circular battered stone retaining foundation plunges to z=-3.00m.
            // Lift the deck so Step 5 lands flush ABOVE Conservatory grass (zero grass poking through steps, zero cliff air gap!).
            var rot = Quaternion.Euler(0f, yaw, 0f);
            var fwd = rot * Vector3.forward;
            var right = rot * Vector3.right;

            float stairGroundMax = groundPt.y;
            Vector3[] stairProbes =
            {
                groundPt + fwd * 6.65f,
                groundPt + fwd * 6.45f - right * 2.55f,
                groundPt + fwd * 6.45f + right * 2.55f,
                groundPt + fwd * 5.20f,
            };
            for (int i = 0; i < stairProbes.Length; i++)
            {
                if (RaycastWorldGroundExcludingMod(stairProbes[i] + Vector3.up * 6f, 16f, out var sh))
                {
                    if (Mathf.Abs(sh.point.y - groundPt.y) <= 1.6f && sh.point.y > stairGroundMax)
                        stairGroundMax = sh.point.y;
                }
            }

            float targetY = Mathf.Max(groundPt.y + 0.66f, stairGroundMax + 0.68f);
            targetY = Mathf.Clamp(targetY, groundPt.y + 0.60f, groundPt.y + 1.06f);
            return new Vector3(groundPt.x, targetY, groundPt.z);
        }

        static void PlaceConservatoryPortal(Scene hostScene)
        {
            bool hasPlinth = Res.Bytes("island_portal_plinth.csm") != null;
            float plinthLift = hasPlinth ? 0.68f : -0.06f;

            bool found = false;
            string chosenLabel = ScenicConservatoryPortalSpots[0].Label;
            Vector3 chosenPos = ScenicConservatoryPortalSpots[0].Pos + Vector3.up * plinthLift;
            float chosenYaw = ScenicConservatoryPortalSpots[0].Yaw;

            // If we already ground-locked a verified outdoor Conservatory portal spot this session (e.g. during remote `island rebuild`
            // while standing on Classic Island), preserve it verbatim so it never drifts to Spot #2 or floats at y=23!
            if (_hasVerifiedConsPortal)
            {
                chosenPos = _verifiedConsPortalPos;
                chosenYaw = _verifiedConsPortalYaw;
                chosenLabel = _verifiedConsPortalLabel + " (cached)";
                found = true;
            }
            else
            {
                var plots = new List<Vector3>();
                try
                {
                    foreach (var lp in Object.FindObjectsOfType<LandPlot>())
                        if (lp != null) plots.Add(lp.transform.position);
                }
                catch { }

                var terminals = new List<Vector3>();
                try
                {
                    foreach (var mk in Object.FindObjectsOfType<Il2CppMonomiPark.SlimeRancher.UI.MarketUI>())
                        if (mk != null) terminals.Add(mk.transform.position);
                }
                catch { }
                try
                {
                    foreach (var tn in new[] { "objTeleportExit", "techMarket (1)", "techShop01", "ranchHouse" })
                    {
                        var go = GameObject.Find(tn);
                        if (go != null) terminals.Add(go.transform.position);
                    }
                }
                catch { }

                // Try verified scenic outdoor coastal overlooks (100% outside Conservatory dome & >= 20 m clear of all LandPlots)
                foreach (var spot in ScenicConservatoryPortalSpots)
                {
                    var probe = new Vector3(spot.Pos.x, spot.Pos.y + 12f, spot.Pos.z);
                    if (!RaycastWorldGroundExcludingMod(probe, 30f, out var hit))
                        continue;
                    var pt = hit.point;
                    if (hit.normal.y < 0.85f) continue;
                    if (Mathf.Abs(pt.y - spot.Pos.y) > 2.5f) continue;
                    // Must be outdoors under clear open sky (never inside glass dome)
                    if (Physics.Raycast(pt + Vector3.up * 0.6f, Vector3.up, 12f, U.GroundMask, QueryTriggerInteraction.Ignore))
                        continue;
                    // Must stay well clear of every LandPlot and ranch terminal
                    bool nearPlot = false;
                    foreach (var pp in plots)
                        if ((new Vector2(pt.x - pp.x, pt.z - pp.z)).sqrMagnitude < 20f * 20f) { nearPlot = true; break; }
                    if (nearPlot) continue;
                    bool nearTerm = false;
                    foreach (var tp in terminals)
                        if ((new Vector2(pt.x - tp.x, pt.z - tp.z)).sqrMagnitude < 10f * 10f) { nearTerm = true; break; }
                    if (nearTerm) continue;
                    if (Gordos.Wet(pt)) continue;
                    if (!Gordos.Flat(pt, 2.2f, 0.75f)) continue;
                    if (HasNonModObstacleSphere(pt + Vector3.up * 2.6f, 2.0f))
                        continue;

                    var fwdCheck = Quaternion.Euler(0f, spot.Yaw, 0f) * Vector3.forward;
                    var frontPt = pt + fwdCheck * 4.4f;
                    if (!RaycastWorldGroundExcludingMod(frontPt + Vector3.up * 5f, 12f, out var fHit))
                        continue;
                    if (Mathf.Abs(fHit.point.y - pt.y) > 1.5f) continue;

                    chosenPos = ComputePortalPlinthPos(pt, spot.Yaw, hasPlinth);
                    chosenYaw = spot.Yaw;
                    chosenLabel = spot.Label;
                    found = true;
                    break;
                }

                if (!found)
                {
                    // Relaxed ground snap onto Spot #1 (SW Ocean Cliff Promontory) ignoring mod colliders and rejecting bogus high hits
                    var fallback = ScenicConservatoryPortalSpots[0];
                    var probe = new Vector3(fallback.Pos.x, fallback.Pos.y + 8f, fallback.Pos.z);
                    if (RaycastWorldGroundExcludingMod(probe, 20f, out var fhit) && Mathf.Abs(fhit.point.y - fallback.Pos.y) <= 2.5f)
                        chosenPos = ComputePortalPlinthPos(fhit.point, fallback.Yaw, hasPlinth);
                    else
                        chosenPos = fallback.Pos + Vector3.up * plinthLift;
                    chosenYaw = fallback.Yaw;
                    chosenLabel = fallback.Label + " (relaxed)";
                }

                _hasVerifiedConsPortal = true;
                _verifiedConsPortalPos = chosenPos;
                _verifiedConsPortalYaw = chosenYaw;
                _verifiedConsPortalLabel = chosenLabel;
            }

            ConservatoryPortalPos = chosenPos;
            ConservatoryPortalYaw = chosenYaw;

            ConservatoryPortalRoot = new GameObject("ClassicSlimes_ConservatoryPortal");
            ConservatoryPortalRoot.layer = 0;
            if (hostScene.IsValid() && hostScene.isLoaded)
                SceneManager.MoveGameObjectToScene(ConservatoryPortalRoot, hostScene);

            BuildPortalVisual("AncientPortal_Conservatory", ConservatoryPortalRoot.transform, ConservatoryPortalPos, ConservatoryPortalYaw, true, out _consVortexDisc, out _consHumSectr, out _consHumFallback);
            Physics.SyncTransforms();

            // Compute safe return pad AFTER plinth MeshCollider exists: stands squarely on the stone terrace deck (r=3.3 m > 1.85 m warp radius)
            var fwd = Quaternion.Euler(0f, chosenYaw, 0f) * Vector3.forward;
            Vector3 retPos = hasPlinth
                ? chosenPos + fwd * 3.3f + Vector3.up * 0.25f
                : chosenPos + fwd * 4.4f + Vector3.up * 0.20f;
            if (!hasPlinth && RaycastWorldGroundExcludingMod(retPos + Vector3.up * 5f, 16f, out var rHit))
                retPos = rHit.point + Vector3.up * 0.2f;
            SafeConservatoryReturnPos = retPos;
            SafeConservatoryReturnYaw = chosenYaw;

            Log.Msg($"[island] Conservatory Portal placed [{chosenLabel}] at ({ConservatoryPortalPos.x:F1}, {ConservatoryPortalPos.y:F2}, {ConservatoryPortalPos.z:F1}) yaw={ConservatoryPortalYaw:0} strict={found} plinth={hasPlinth} returnPad={SafeConservatoryReturnPos}");
        }

        static GameObject BuildPortalVisual(string name, Transform parent, Vector3 worldPos, float yaw, bool addPlinthAndBeacon, out Transform discTransform, out SECTR_PointSource humSectr, out AudioSource humFallback)
        {
            discTransform = null;
            humSectr = null;
            humFallback = null;

            var root = new GameObject(name);
            root.layer = 0;
            root.transform.SetParent(parent, false);
            root.transform.SetPositionAndRotation(worldPos, Quaternion.Euler(0f, yaw, 0f));

            // 0. Optional stone plinth / stepped terrace base so coastal overlook slopes never show air gaps
            if (addPlinthAndBeacon && Res.Bytes("island_portal_plinth.csm") != null)
            {
                var plinthMesh = Res.Mesh("island_portal_plinth");
                if (plinthMesh != null)
                {
                    var plinthGo = new GameObject("PortalPlinth");
                    plinthGo.layer = 0;
                    plinthGo.transform.SetParent(root.transform, false);
                    plinthGo.AddComponent<MeshFilter>().sharedMesh = plinthMesh;
                    var pmr = plinthGo.AddComponent<MeshRenderer>();
                    pmr.sharedMaterial = ClassicIslandProps.PortalStoneMaterial();
                    pmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                    pmr.receiveShadows = true;
                    var pmc = plinthGo.AddComponent<MeshCollider>();
                    pmc.sharedMesh = plinthMesh;
                    pmc.convex = false;
                    pmc.isTrigger = false;
                }
            }

            // 1. Carved stone portal archway (with recessed -0.4 m base skirt)
            var archMesh = Res.Mesh("island_portal_arch");
            if (archMesh != null)
            {
                var archGo = new GameObject("PortalArch");
                archGo.layer = 0;
                archGo.transform.SetParent(root.transform, false);
                archGo.AddComponent<MeshFilter>().sharedMesh = archMesh;
                var mr = archGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = ClassicIslandProps.PortalStoneMaterial();
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                mr.receiveShadows = true;
                var mc = archGo.AddComponent<MeshCollider>();
                mc.sharedMesh = archMesh;
                mc.convex = false;
                mc.isTrigger = false;
            }

            // 2. Swirling glowing portal energy lens
            var discMesh = Res.Mesh("island_portal_disc");
            if (discMesh != null)
            {
                var discGo = new GameObject("PortalVortex");
                discGo.layer = 0;
                discGo.transform.SetParent(root.transform, false);
                discGo.AddComponent<MeshFilter>().sharedMesh = discMesh;
                var mr = discGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = ClassicIslandProps.PortalVortexMaterial();
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                discTransform = discGo.transform;
            }

            // 3. Ambient portal sparkles (material cached once to avoid leaking Mat.Track entries on rebuild)
            try
            {
                if (_portalSparkleMat == null)
                {
                    _portalSparkleMat = Mat.Clone("IslandPortalSparkle", "Gold Slime Sparkle");
                    if (_portalSparkleMat != null)
                        _portalSparkleMat.Col("_TintColor", new Color(0.35f, 0.96f, 1.00f, 0.90f));
                }
                if (_portalSparkleMat != null)
                {
                    Gfx.Sparkles("PortalSparkles", root.transform, new Vector3(0f, 2.2f, 0f), _portalSparkleMat,
                        new Color(0.35f, 0.98f, 0.95f, 1f), new Color(1.00f, 0.85f, 0.42f, 1f),
                        16f, 2.2f, 0.08f, 0.22f, 1.85f, 44, 0.28f);
                }
            }
            catch { }

            // 4. Warm turquoise HDRP point light + subtle coastal beacon glow on Conservatory portal
            try
            {
                var lightGo = new GameObject("PortalGlowLight");
                lightGo.transform.SetParent(root.transform, false);
                lightGo.transform.localPosition = new Vector3(0f, 2.3f, 0f);
                var lt = lightGo.AddComponent<Light>();
                lt.type = LightType.Point;
                lt.color = new Color(0.38f, 0.94f, 0.92f, 1f);
                lt.range = addPlinthAndBeacon ? 20f : 14f;
                lt.intensity = addPlinthAndBeacon ? 1850f : 1350f;
                lt.shadows = LightShadows.None;

                if (addPlinthAndBeacon)
                {
                    if (_portalBeaconMat == null)
                    {
                        _portalBeaconMat = Mat.Clone("IslandPortalBeacon", "Gold Slime Sparkle");
                        if (_portalBeaconMat != null)
                            _portalBeaconMat.Col("_TintColor", new Color(0.45f, 0.98f, 0.95f, 0.85f));
                    }
                    if (_portalBeaconMat != null)
                    {
                        Gfx.Sparkles("PortalBeaconMotes", root.transform, new Vector3(0f, 5.2f, 0f), _portalBeaconMat,
                            new Color(0.40f, 0.98f, 0.95f, 1f), new Color(1.00f, 0.90f, 0.55f, 1f),
                            10f, 3.0f, 0.10f, 0.26f, 2.6f, 28, 0.55f);
                    }
                }
            }
            catch { }

            // 5. Spatial 3D loop audio (SECTR Audio preferred for SR2 volume sliders, with AudioSource fallback)
            var humCue = CuePortalHum;
            if (humCue != null)
            {
                humSectr = Snd.Loop(root, humCue, "IslandPortalHum");
                Snd.SetPlaying(humSectr, true);
            }
            else
            {
                var clip = Res.Clip("island_portal_hum");
                if (clip != null)
                {
                    var src = root.AddComponent<AudioSource>();
                    src.clip = clip;
                    src.loop = true;
                    src.spatialBlend = 1f;
                    src.rolloffMode = AudioRolloffMode.Linear;
                    src.minDistance = 3f;
                    src.maxDistance = 24f;
                    src.volume = 0.55f;
                    src.Play();
                    humFallback = src;
                }
            }

            return root;
        }

        public static void Teardown()
        {
            Built = false;
            _pendingPortalWarp = false;
            _resumeEnforceFrames = 0;
            _postWarpSafeUntil = 0f;
            _cachedPlayerCc = null;
            _hasLastPlayerPos = false;
            _requireLeavePortal = false;
            ClassicIslandMap.Clear();
            ClassicIslandFoliage.Clear();
            ClassicIslandGroves.Clear();
            ClassicIslandSpawns.ClearAll();
            ClassicIslandProps.Clear();
            // Stop portal ambient hums cleanly before destroying roots so SECTR never leaks lingering voices
            try { Snd.SetPlaying(_consHumSectr, false); } catch { }
            try { Snd.SetPlaying(_islandHumSectr, false); } catch { }
            try { if (_consHumFallback != null) _consHumFallback.Stop(); } catch { }
            try { if (_islandHumFallback != null) _islandHumFallback.Stop(); } catch { }
            // Disable immediately BEFORE Object.Destroy so dying colliders NEVER intercept same-frame rebuild raycasts!
            if (IslandRoot != null) { IslandRoot.SetActive(false); Object.Destroy(IslandRoot); IslandRoot = null; }
            if (ConservatoryPortalRoot != null) { ConservatoryPortalRoot.SetActive(false); Object.Destroy(ConservatoryPortalRoot); ConservatoryPortalRoot = null; }
            TerrainCollider = null;
            SurfaceMeshCount = 0;
            QuicksilverTrackWaypoints = Array.Empty<Vector3>();
            QuicksilverTrackTangents = Array.Empty<Vector3>();
            _consVortexDisc = null;
            _islandVortexDisc = null;
            _consHumSectr = null;
            _islandHumSectr = null;
            _consHumFallback = null;
            _islandHumFallback = null;
        }

        // ------------------------------------------------------------------ per-frame tick

        public static void Tick()
        {
            // Immediate external-unload detection (e.g. 2nd save reload or scene transition before 1.5s watchdog)
            if (Built && (IslandRoot == null || TerrainCollider == null))
            {
                Teardown();
                ClassicIslandHud.HideAll();
            }

            if (Time.unscaledTime >= _nextWatchdog)
            {
                _nextWatchdog = Time.unscaledTime + 1.5f;
                bool want = IsIslandEnabled && IsInHostGroup();
                if (!want && Built)
                {
                    Teardown();
                    ClassicIslandHud.HideAll();
                }
                else if (want && !Built && !_setupRunning)
                {
                    var cs = SceneManager.GetSceneByName("zoneConservatory");
                    if (cs.IsValid() && cs.isLoaded && U.Player != null)
                        MelonCoroutines.Start(SetupCo("watchdog", _sessionGen));
                }
            }

            if (!Built)
            {
                if (IsIslandEnabled && U.Player != null) ClassicIslandMap.Tick();
                ClassicIslandHud.Tick();
                return;
            }

            if (_repopulateAfterSave > 0f && Time.unscaledTime >= _repopulateAfterSave)
            {
                _repopulateAfterSave = 0f;
                var loader = GetSceneLoader();
                bool loading = loader != null && loader.IsSceneLoadInProgress;
                if (!loading && IsInHostGroup() && CoopCompat.IsAnyPlayerOnIsland())
                {
                    ClassicIslandGroves.EnsurePopulated(true);
                    ClassicIslandSpawns.EnsurePopulated(true);
                }
            }

            AnimatePortals();
            if (Time.timeScale > 0f)
            {
                TickResumeEnforcement();
                TickPendingPortalWarp();
                TickPostWarpGroundGuard();
                CheckPortalCrossings();
                UpdateSpeedBoost();
                CheckSeaRescue();
                CheckBiomeBanner();
                ClassicIslandGroves.Tick();
                ClassicIslandSpawns.Tick();
            }
            // Runs even when Time.timeScale == 0 so GPU-instanced 3D grass stays rendered & native M Map updates while paused!
            var pTick = U.Player;
            if (pTick != null) ClassicIslandFoliage.Tick(pTick.transform.position);
            ClassicIslandMap.Tick();
            ClassicIslandHud.Tick();
        }

        static void AnimatePortals()
        {
            float t = Time.time;
            var vm = ClassicIslandProps.PortalVortexMat;
            if (vm != null)
            {
                float pulse = 1.0f + 0.18f * Mathf.Sin(t * 2.5f);
                vm.Col("_UnlitColor", new Color(0.88f * pulse, 1.60f * pulse, 1.72f * pulse, 0.92f));
                if (vm.HasProperty("_UnlitColorMap"))
                    vm.SetTextureOffset("_UnlitColorMap", new Vector2(Mathf.Sin(t * 0.35f) * 0.03f, Mathf.Cos(t * 0.35f) * 0.03f));
            }
        }

        // ------------------------------------------------------------------ Per-save Classic Island resume persistence

        static string PlayerStateFilePath => Path.Combine(Diag.Dir, PlayerStateFileName);

        internal static string GetCurrentSaveKey()
        {
            try
            {
                if (!U.Alive(SceneContext.Instance) || SceneContext.Instance.GameModel == null) return "";
                string sidecarKey = ClassicRadiantSidecar.GetActiveSaveKey();
                if (!string.IsNullOrWhiteSpace(sidecarKey)) return SanitizeSaveKey(sidecarKey);
                var gc = GameContext.Instance;
                var asd = U.Alive(gc) ? gc.AutoSaveDirector : null;
                if (U.Alive(asd))
                {
                    try
                    {
                        string n = asd.CurrentSaveGameName();
                        if (!string.IsNullOrWhiteSpace(n)) return SanitizeSaveKey(n);
                    }
                    catch { }
                    try
                    {
                        var meta = asd._currentGameMetadata;
                        if (meta != null && meta.HasValue && !string.IsNullOrWhiteSpace(meta.Value.GameName))
                            return SanitizeSaveKey(meta.Value.GameName);
                    }
                    catch { }
                }
            }
            catch { }
            return "";
        }

        static string SanitizeSaveKey(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = s.Trim();
            if (s.EndsWith(".sav", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            return s.Length > 96 ? s.Substring(0, 96) : s;
        }

        static float NormalizeYaw(float deg)
        {
            if (!float.IsFinite(deg)) return 0f;
            deg %= 360f;
            if (deg < 0f) deg += 360f;
            return deg;
        }

        static void LoadPlayerStatesFile(bool forceReload = false)
        {
            if (_playerStateFileLoaded && !forceReload) return;
            _playerStateIoFailed = false;
            try
            {
                string path = PlayerStateFilePath;
                if (!File.Exists(path))
                {
                    _savedPlayerStates.Clear();
                    _playerStateFileLoaded = true;
                    return;
                }
                string json = File.ReadAllText(path, Encoding.UTF8);
                var parsed = new Dictionary<string, SavedPlayerState>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object
                        && (!root.TryGetProperty("version", out var vEl) || vEl.ValueKind != JsonValueKind.Number || vEl.GetInt32() == PlayerStateSchemaVersion)
                        && root.TryGetProperty("saves", out var savesEl) && savesEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in savesEl.EnumerateObject())
                        {
                            var el = prop.Value;
                            if (el.ValueKind != JsonValueKind.Object) continue;
                            float x = ReadFloat(el, "x", float.NaN);
                            float y = ReadFloat(el, "y", float.NaN);
                            float z = ReadFloat(el, "z", float.NaN);
                            float lx = ReadFloat(el, "lx", float.NaN);
                            float ly = ReadFloat(el, "ly", float.NaN);
                            float lz = ReadFloat(el, "lz", float.NaN);
                            float yaw = ReadFloat(el, "yaw", 0f);
                            float pitch = ReadFloat(el, "pitch", 0f);
                            bool hasLocal = float.IsFinite(lx) && float.IsFinite(ly) && float.IsFinite(lz);
                            if (!hasLocal && (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))) continue;
                            string sk = SanitizeSaveKey(prop.Name);
                            if (string.IsNullOrEmpty(sk)) continue;
                            parsed[sk] = new SavedPlayerState
                            {
                                X = float.IsFinite(x) ? x : 0f,
                                Y = float.IsFinite(y) ? y : 0f,
                                Z = float.IsFinite(z) ? z : 0f,
                                HasLocal = hasLocal,
                                LocalX = hasLocal ? lx : 0f,
                                LocalY = hasLocal ? ly : 0f,
                                LocalZ = hasLocal ? lz : 0f,
                                Yaw = NormalizeYaw(yaw),
                                Pitch = float.IsFinite(pitch) ? Mathf.Clamp(pitch, -85f, 85f) : 0f,
                            };
                        }
                    }
                }
                _savedPlayerStates.Clear();
                foreach (var kv in parsed) _savedPlayerStates[kv.Key] = kv.Value;
                _playerStateFileLoaded = true;
            }
            catch (Exception e)
            {
                _playerStateIoFailed = true;
                Log.Warning("[island] load island_player_state.json (preserving existing file): " + e.Message);
            }
        }

        static void SavePlayerStatesFile()
        {
            if (_playerStateIoFailed) return;
            try
            {
                Directory.CreateDirectory(Diag.Dir);
                var ic = CultureInfo.InvariantCulture;
                var sb = new StringBuilder(256);
                sb.Append("{\n  \"version\": ").Append(PlayerStateSchemaVersion).Append(",\n  \"saves\": {");
                bool first = true;
                foreach (var kv in _savedPlayerStates)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    var s = kv.Value;
                    sb.Append("\n    \"").Append(JsonEsc(kv.Key)).Append("\": { ");
                    sb.Append("\"x\": ").Append(s.X.ToString("0.###", ic)).Append(", ");
                    sb.Append("\"y\": ").Append(s.Y.ToString("0.###", ic)).Append(", ");
                    sb.Append("\"z\": ").Append(s.Z.ToString("0.###", ic)).Append(", ");
                    if (s.HasLocal)
                    {
                        sb.Append("\"lx\": ").Append(s.LocalX.ToString("0.###", ic)).Append(", ");
                        sb.Append("\"ly\": ").Append(s.LocalY.ToString("0.###", ic)).Append(", ");
                        sb.Append("\"lz\": ").Append(s.LocalZ.ToString("0.###", ic)).Append(", ");
                    }
                    sb.Append("\"yaw\": ").Append(s.Yaw.ToString("0.##", ic)).Append(", ");
                    sb.Append("\"pitch\": ").Append(s.Pitch.ToString("0.##", ic)).Append(" }");
                }
                if (!first) sb.Append('\n').Append("  ");
                sb.Append("}\n}\n");

                string path = PlayerStateFilePath;
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                try
                {
                    File.Move(tmp, path, true);
                }
                catch
                {
                    File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
            catch (Exception e) { Log.Warning("[island] write island_player_state.json: " + e.Message); }
        }

        static void ReadLiveCameraView(Vector3 fallbackEuler, out float yaw, out float pitch)
        {
            yaw = NormalizeYaw(fallbackEuler.y);
            pitch = 0f;
            try
            {
                foreach (var fc in Object.FindObjectsOfType<FirstPersonCameraController>())
                {
                    if (fc == null) continue;
                    Vector3 pl = fc._planarDirection;
                    if (float.IsFinite(pl.x) && float.IsFinite(pl.z) && (pl.x * pl.x + pl.z * pl.z) > 1e-6f)
                    {
                        yaw = NormalizeYaw(Mathf.Atan2(pl.x, pl.z) * Mathf.Rad2Deg);
                        float rawP = fc._targetVerticalAngle;
                        pitch = float.IsFinite(rawP) ? Mathf.Clamp(rawP, -85f, 85f) : 0f;
                        return;
                    }
                }
            }
            catch { }
            try
            {
                var cam = Camera.main;
                if (cam != null)
                {
                    Vector3 fwd = cam.transform.forward;
                    if (float.IsFinite(fwd.x) && float.IsFinite(fwd.y) && float.IsFinite(fwd.z))
                    {
                        yaw = NormalizeYaw(Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg);
                        pitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg, -85f, 85f);
                    }
                }
            }
            catch { }
        }

        internal static void HandlePlayerPullForSave(GameModel gameModel, PlayerV12 player)
        {
            if (player == null || player.PlayerPos == null) return;

            var pmCheck = gameModel != null ? gameModel.player : null;
            var curSg = (pmCheck != null && U.Alive(pmCheck.sceneGroup)) ? pmCheck.sceneGroup : GetCurrentSceneGroup();
            bool inHostGroup = U.Alive(curSg) && string.Equals(curSg.name, HostSceneGroup, StringComparison.OrdinalIgnoreCase);

            // If Classic Island is disabled OR player is saving in a DIFFERENT SceneGroup (e.g. Grey Labyrinth),
            // NEVER touch PlayerV12.PlayerPos (would place Conservatory coords inside another SceneGroup -> void!).
            // Only clear any stale Classic Island resume entry for this save.
            if (!IsIslandEnabled || !inHostGroup)
            {
                if (!CoopCompat.IsCoopClient && (!IsIslandEnabled || _saveResumeDoneForSession))
                {
                    string key = GetCurrentSaveKey();
                    if (!string.IsNullOrEmpty(key))
                    {
                        LoadPlayerStatesFile(false);
                        if (!_playerStateIoFailed && _savedPlayerStates.Remove(key))
                        {
                            SavePlayerStatesFile();
                            Log.Msg($"[island] save-resume: cleared '{key}' (saved off-host/disabled)");
                        }
                    }
                }
                return;
            }

            Vector3 serializedPos = player.PlayerPos.Value;
            var livePlayer = U.Player;
            bool hasLivePlayer = U.Alive(livePlayer);
            Vector3 livePos = hasLivePlayer ? livePlayer.transform.position : serializedPos;
            bool liveOnIsland = hasLivePlayer && IsInOffshoreZone(livePos);
            bool serializedOnIsland = IsInOffshoreZone(serializedPos);
            if (CoopCompat.IsCoopClient)
            {
                if (liveOnIsland || serializedOnIsland)
                {
                    player.PlayerPos.Value = SafeConservatoryReturnPos;
                    if (player.PlayerRotEuler != null)
                        player.PlayerRotEuler.Value = new Vector3(0f, SafeConservatoryReturnYaw, 0f);
                }
                return;
            }
            string saveKey = GetCurrentSaveKey();
            if (string.IsNullOrEmpty(saveKey))
            {
                if (liveOnIsland || serializedOnIsland)
                {
                    player.PlayerPos.Value = SafeConservatoryReturnPos;
                    if (player.PlayerRotEuler != null)
                        player.PlayerRotEuler.Value = new Vector3(0f, SafeConservatoryReturnYaw, 0f);
                }
                return;
            }

            LoadPlayerStatesFile(false);

            if (liveOnIsland || serializedOnIsland)
            {
                Vector3 recordPos = liveOnIsland ? livePos : serializedPos;
                bool hasLocal = Built;
                Vector3 localPos = hasLocal ? (recordPos - IslandOrigin) : Vector3.zero;
                Vector3 fallbackEuler = player.PlayerRotEuler != null ? player.PlayerRotEuler.Value : Vector3.zero;
                ReadLiveCameraView(fallbackEuler, out float yaw, out float pitch);

                if (!_playerStateIoFailed)
                {
                    _savedPlayerStates[saveKey] = new SavedPlayerState
                    {
                        X = recordPos.x,
                        Y = recordPos.y,
                        Z = recordPos.z,
                        HasLocal = hasLocal,
                        LocalX = localPos.x,
                        LocalY = localPos.y,
                        LocalZ = localPos.z,
                        Yaw = yaw,
                        Pitch = pitch,
                    };
                    SavePlayerStatesFile();
                }

                // Serialize Conservatory return pad ONLY into the .sav PlayerV12 DTO so uninstalling the mod stays 100% safe
                player.PlayerPos.Value = SafeConservatoryReturnPos;
                if (player.PlayerRotEuler != null)
                    player.PlayerRotEuler.Value = new Vector3(0f, SafeConservatoryReturnYaw, 0f);

                // Guard in-place background autosaves so live PlayerModel never twitches away from Classic Island
                try
                {
                    if (liveOnIsland && hasLivePlayer && gameModel != null)
                    {
                        var pm = gameModel.player;
                        if (pm != null && !IsInOffshoreZone(pm.position))
                            pm.position = livePos;
                    }
                }
                catch { }

                Log.Msg($"[island] save-resume: recorded '{saveKey}' at ({recordPos.x:F2}, {recordPos.y:F2}, {recordPos.z:F2}) yaw={yaw:F1} pitch={pitch:F1}; .sav serialized at Conservatory pad for uninstall safety");
            }
            else if (_saveResumeDoneForSession)
            {
                // Player saved off Classic Island (e.g. returned to Conservatory / Rainbow Island) -> clear resume entry
                if (!_playerStateIoFailed && _savedPlayerStates.Remove(saveKey))
                {
                    SavePlayerStatesFile();
                    Log.Msg($"[island] save-resume: cleared '{saveKey}' (player saved off-island)");
                }
            }
        }

        internal static bool IsGadgetPlacementBlocked(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.GadgetItem item, Vector3 fallbackPos)
        {
            if (!IsIslandEnabled || !IsInHostGroup()) return false;
            if (!U.Alive(item) || !item.HasHeldGadget()) return false;
            try
            {
                var phG = item._gadgetPlaceholderInstanceGadget;
                if (U.Alive(phG) && IsInOffshoreZone(phG.transform.position))
                    return true;
                var phGo = item._gadgetPlaceholderInstance;
                if (U.Alive(phGo) && IsInOffshoreZone(phGo.transform.position))
                    return true;
            }
            catch { }
            return fallbackPos.sqrMagnitude > 1f && IsInOffshoreZone(fallbackPos);
        }

        internal static void NotifyGadgetPlacementBlocked()
        {
            if (Time.unscaledTime - _lastGadgetBlockToast > 4f)
            {
                _lastGadgetBlockToast = Time.unscaledTime;
                ClassicIslandHud.ShowToast(
                    LocText("l.classic_island_title", "Classic Island", "Классический Остров"),
                    LocText("l.classic_island_no_gadgets", "Gadgets cannot be placed on Classic Island", "На Классическом Острове нельзя ставить гаджеты"),
                    new Color(0.98f, 0.72f, 0.28f, 1f), 2.5f);
            }
        }

        static void TryBeginIslandResume(string source)
        {
            if (CoopCompat.IsCoopClient) return;
            if (!IsIslandEnabled || !IsIslandBuilt || _saveResumeDoneForSession) return;
            if (!_savedGameLoadedForSession || !U.Alive(U.Player)) return;
            string saveKey = GetCurrentSaveKey();
            // If AutoSaveDirector hasn't populated the active save name yet on early scene load, wait for OnSavedGameLoaded
            if (string.IsNullOrEmpty(saveKey))
                return;

            LoadPlayerStatesFile(true);
            _saveResumeDoneForSession = true;

            if (!_savedPlayerStates.TryGetValue(saveKey, out var st) || st == null) return;
            Vector3 resolvedPos = st.ResolveWorldPos();
            if (!IsInOffshoreZone(resolvedPos))
            {
                Log.Warning($"[island] save-resume: ignoring out-of-bounds saved state for '{saveKey}' ({resolvedPos})");
                return;
            }

            Physics.SyncTransforms();

            // Raycast TerrainCollider downward from (resolved.x, resolved.y + 80, resolved.z) so Beatrix can NEVER spawn under the mesh
            float safeY = resolvedPos.y;
            bool groundHit = false;
            if (TerrainCollider != null)
            {
                var ray = new Ray(new Vector3(resolvedPos.x, resolvedPos.y + 80f, resolvedPos.z), Vector3.down);
                if (TerrainCollider.Raycast(ray, out var thit, 160f))
                {
                    safeY = Mathf.Max(resolvedPos.y, thit.point.y + 0.12f);
                    groundHit = true;
                }
            }
            if (!groundHit && SampleIslandGround(new Vector3(resolvedPos.x - IslandOrigin.x, 0f, resolvedPos.z - IslandOrigin.z), out var gh, out _))
            {
                safeY = Mathf.Max(resolvedPos.y, gh.y + 0.12f);
                groundHit = true;
            }

            Vector3 resumePos;
            float resumeYaw = NormalizeYaw(st.Yaw);
            float resumePitch = Mathf.Clamp(st.Pitch, -85f, 85f);
            if (!groundHit || safeY < IslandOrigin.y + 0.60f)
            {
                resumePos = IslandArrivalPos;
                resumeYaw = IslandArrivalYaw;
                resumePitch = 0f;
            }
            else
            {
                resumePos = new Vector3(resolvedPos.x, safeY, resolvedPos.z);
            }

            // Synchronously pre-warm chunks, groves & slimes around the restored Classic Island position
            ClassicIslandFoliage.Tick(resumePos);
            ClassicIslandGroves.EnsurePopulated(true);
            ClassicIslandSpawns.EnsurePopulated(true);
            ClassicIslandSpawns.UpdateHibernationImmediate(resumePos);

            ApplyResumePose(resumePos, resumeYaw, resumePitch, true);

            _wasOnIsland = true;
            _lastBiomeKey = DetectBiomeKey(resumePos);
            _portalCooldownUntil = Time.unscaledTime + 2.5f;
            _requireLeavePortal = true;
            _lastPlayerPos = resumePos;
            _hasLastPlayerPos = true;

            // Re-verify across the first 5 gameplay frames after LoadScene finishes in case SR2 pushes PlayerModel late
            _resumeEnforcePos = resumePos;
            _resumeEnforceYaw = resumeYaw;
            _resumeEnforcePitch = resumePitch;
            _resumeEnforceFrames = 5;
            _resumeEnforceDeadline = Time.unscaledTime + 6.0f;

            _postWarpSafeUntil = Time.unscaledTime + 0.60f;
            _postWarpSafePos = resumePos;
            _postWarpSafeYaw = resumeYaw;
            _postWarpEnteringIsland = true;

            Log.Msg($"[island] save-resume: restored '{saveKey}' ({source}) at ({resumePos.x:F2}, {resumePos.y:F2}, {resumePos.z:F2}) yaw={resumeYaw:F1} pitch={resumePitch:F1} groundHit={groundHit} biome={_lastBiomeKey}");
        }

        static void TickResumeEnforcement()
        {
            if (_resumeEnforceFrames <= 0) return;
            if (Time.unscaledTime > _resumeEnforceDeadline)
            {
                _resumeEnforceFrames = 0;
                return;
            }
            var loader = GetSceneLoader();
            if (loader != null && loader.IsSceneLoadInProgress) return;
            var player = U.Player;
            if (player == null) return;

            // Always reinforce on first 3 frames (catches late SR2 PlayerModel.Push / camera reset);
            // on frames 4..5 only re-apply if SR2 snapped Beatrix off the restored location.
            bool forcePose = _resumeEnforceFrames >= 3
                || !IsOnIsland(player.transform.position)
                || (player.transform.position - _resumeEnforcePos).sqrMagnitude > 1.5f * 1.5f;

            if (forcePose)
            {
                ApplyResumePose(_resumeEnforcePos, _resumeEnforceYaw, _resumeEnforcePitch, false);
                ClassicIslandFoliage.Tick(_resumeEnforcePos);
                _lastPlayerPos = _resumeEnforcePos;
                _hasLastPlayerPos = true;
                _requireLeavePortal = true;
            }

            _resumeEnforceFrames--;
            if (_resumeEnforceFrames <= 0)
            {
                _postWarpSafeUntil = Time.unscaledTime + 0.55f;
                _postWarpSafePos = _resumeEnforcePos;
                _postWarpSafeYaw = _resumeEnforceYaw;
                _postWarpEnteringIsland = true;
                Log.Msg($"[island] save-resume: post-load guard complete at ({player.transform.position.x:F2}, {player.transform.position.y:F2}, {player.transform.position.z:F2})");
            }
        }

        static void ApplyResumePose(Vector3 pos, float yaw, float pitch, bool stopAbilities)
        {
            var yawRot = Quaternion.Euler(0f, yaw, 0f);
            float yawRad = yaw * Mathf.Deg2Rad;
            var planarDir = new Vector3(Mathf.Sin(yawRad), 0f, Mathf.Cos(yawRad));
            float clampedPitch = Mathf.Clamp(pitch, -85f, 85f);

            if (stopAbilities)
            {
                try
                {
                    if (IPlayerController.TryGet(out var pc))
                    {
                        pc.StopAbilitiesForTeleport();
                        pc.ResetVelocity(false);
                    }
                }
                catch { }
            }

            try
            {
                var sc = SceneContext.Instance;
                var gm = sc != null ? sc.GameModel : null;
                var pm = gm != null ? gm.player : null;
                if (pm != null)
                {
                    pm.SetTransform(pos, new Vector3(0f, yaw, 0f));
                }
            }
            catch { }

            var player = U.Player;
            if (player != null)
            {
                try { player.transform.SetPositionAndRotation(pos, yawRot); } catch { }
                try
                {
                    var kcc = player.GetComponent<KinematicCharacterMotor>();
                    if (kcc != null) kcc.SetPositionAndRotation(pos, yawRot, true);
                }
                catch { }
            }

            try
            {
                var cc = GetPlayerController();
                if (cc != null)
                {
                    cc.Position = pos;
                    cc.Rotation = yawRot;
                    cc.ResetVelocity(false);
                }
            }
            catch { }

            try
            {
                foreach (var fc in Object.FindObjectsOfType<FirstPersonCameraController>())
                {
                    if (fc == null) continue;
                    fc._planarDirection = planarDir;
                    fc._targetVerticalAngle = clampedPitch;
                }
            }
            catch { }

            RadHud.NotifyExternalWarp(pos);
        }

        static string CmdSaveState()
        {
            LoadPlayerStatesFile(true);
            string key = GetCurrentSaveKey();
            bool has = _savedPlayerStates.TryGetValue(key, out var st) && st != null;
            string entry = has ? $"({st.X:F2},{st.Y:F2},{st.Z:F2}) yaw={st.Yaw:F1} pitch={st.Pitch:F1}" : "none";
            return $"island save key='{key}' fileExists={File.Exists(PlayerStateFilePath)} entry={entry} done={_saveResumeDoneForSession} enforceLeft={_resumeEnforceFrames}";
        }

        static void TickPendingPortalWarp()
        {
            if (!_pendingPortalWarp) return;
            if (Time.unscaledTime < _pendingPortalWarpAt) return;
            _pendingPortalWarp = false;
            WarpPlayerInternal(_pendingPortalDest, _pendingPortalYaw, _pendingPortalEntering, false);
        }

        static void TickPostWarpGroundGuard()
        {
            if (Time.unscaledTime > _postWarpSafeUntil) return;
            var player = U.Player;
            if (player == null) return;
            var pPos = player.transform.position;

            var rayOrigin = pPos + Vector3.up * 1.2f;
            bool hasGround = false;
            RaycastHit hit = default;

            if (_postWarpEnteringIsland && TerrainCollider != null)
            {
                // On Classic Island, test strictly against TerrainCollider so overhead arches, gates, or branches never cause false hits
                hasGround = TerrainCollider.Raycast(new Ray(rayOrigin, Vector3.down), out hit, 6.5f);
            }
            else
            {
                // Off-island (Conservatory): scan downward and accept only walkable floor below waist level (ignoring overhead arch/canopy colliders)
                int nonWaterMask = U.GroundMask & ~(1 << 4);
                var hits = Physics.RaycastAll(rayOrigin, Vector3.down, 6.5f, nonWaterMask, QueryTriggerInteraction.Ignore);
                if (hits != null && hits.Length > 0)
                {
                    float bestY = float.MinValue;
                    for (int i = 0; i < hits.Length; i++)
                    {
                        var h = hits[i];
                        if (h.collider == null || h.normal.y < 0.60f) continue;
                        if (h.point.y > pPos.y + 0.45f) continue;
                        if (h.point.y > bestY)
                        {
                            bestY = h.point.y;
                            hit = h;
                            hasGround = true;
                        }
                    }
                }
            }

            if (!hasGround)
            {
                // Ground colliders are still mid-stream or Beatrix started dropping above void: hold cleanly on verified landing pad
                if (pPos.y < _postWarpSafePos.y - 0.25f)
                {
                    ApplyPlayerPosImmediate(player, _postWarpSafePos, _postWarpSafeYaw);
                    _postWarpGuardRescues++;
                }
                return;
            }

            // If Beatrix's feet clipped beneath actual walkable ground, lift flush onto the surface
            if (pPos.y < hit.point.y - 0.28f)
            {
                var safeUp = new Vector3(pPos.x, hit.point.y + 0.16f, pPos.z);
                ApplyPlayerPosImmediate(player, safeUp, _postWarpSafeYaw);
                _postWarpGuardRescues++;
                return;
            }

            // Solid walkable ground verified beneath Beatrix -> disarm guard immediately!
            _postWarpSafeUntil = 0f;
        }

        static void ApplyPlayerPosImmediate(GameObject player, Vector3 pos, float yaw)
        {
            if (player == null) return;
            var rot = Quaternion.Euler(0f, yaw, 0f);
            try
            {
                var kcc = player.GetComponent<KinematicCharacterMotor>();
                if (kcc != null) kcc.SetPositionAndRotation(pos, rot, true);
            }
            catch { }
            try
            {
                foreach (var cc in Object.FindObjectsOfType<SRCharacterController>())
                {
                    if (cc == null) continue;
                    cc.Position = pos;
                    cc.ResetVelocity(false);
                }
            }
            catch { }
        }

        static bool ShouldTriggerPortal(Vector3 prevPos, Vector3 curPos, Vector3 portalPos, float portalYaw, float dt, Vector3 ccMoveXZ)
        {
            Quaternion invRot = Quaternion.Inverse(Quaternion.Euler(0f, portalYaw, 0f));
            Vector3 curLocal = invRot * (curPos - portalPos);
            Vector3 prevLocal = invRot * (prevPos - portalPos);

            // Must be inside the stone arch aperture horizontally and vertically (jetpacking above or standing outside pillars never triggers)
            if (Mathf.Abs(curLocal.x) > 1.65f) return false;
            if (curLocal.y < -0.55f || curLocal.y > 3.65f) return false;

            // Compute actual player horizontal movement (standing still after arrival NEVER re-triggers!)
            Vector3 deltaXZ = new Vector3(curPos.x - prevPos.x, 0f, curPos.z - prevPos.z);
            float distMoved = deltaXZ.magnitude;
            float speedXZ = dt > 1e-4f ? (distMoved / dt) : 0f;
            float inputSpeed = ccMoveXZ.magnitude;

            if (distMoved < 0.006f && inputSpeed < 0.20f) return false;
            if (speedXZ < 0.25f && inputSpeed < 0.20f) return false;

            // Case 1: Swept crossing of the z=0 vortex plane (handles sprinting & low-FPS frames cleanly without tunneling)
            bool crossedPlane = (prevLocal.z * curLocal.z <= 0f)
                && Mathf.Abs(prevLocal.z) <= 2.6f
                && Mathf.Abs(curLocal.z) <= 1.35f
                && Mathf.Abs(prevLocal.x) <= 2.15f;
            if (crossedPlane) return true;

            // Case 2: Active forward movement directly into the glowing vortex aperture
            if (Mathf.Abs(curLocal.z) > 1.05f) return false;
            if (_requireLeavePortal) return false;

            Vector3 moveDir = distMoved >= 0.006f ? (deltaXZ / distMoved) : (ccMoveXZ.sqrMagnitude > 1e-4f ? ccMoveXZ.normalized : Vector3.zero);
            Vector3 toPortalXZ = new Vector3(portalPos.x - prevPos.x, 0f, portalPos.z - prevPos.z);
            if (toPortalXZ.sqrMagnitude < 0.04f)
            {
                // Already dead-center in the arch while actively walking through
                return Mathf.Abs(curLocal.z) <= 0.65f && (speedXZ >= 0.45f || inputSpeed >= 0.35f);
            }
            float approachDot = Vector3.Dot(moveDir, toPortalXZ.normalized);
            return approachDot > 0.15f;
        }

        static void CheckPortalCrossings()
        {
            var player = U.Player;
            if (player == null)
            {
                ClassicIslandHud.SetPrompt(null);
                return;
            }

            Vector3 curPos = player.transform.position;
            if (!_hasLastPlayerPos)
            {
                _lastPlayerPos = curPos;
                _hasLastPlayerPos = true;
            }

            // Strict player-only proximity check (stray slimes/chickens never touch this path)
            Vector3 pCenter = curPos + Vector3.up * 1.0f;
            Vector3 consCenter = ConservatoryPortalPos + Vector3.up * 2.15f;
            Vector3 islCenter = IslandPortalPos + Vector3.up * 2.15f;
            float dCons = Vector3.Distance(pCenter, consCenter);
            float dIsl = Vector3.Distance(pCenter, islCenter);

            // Clear arrival leave-latch once Beatrix steps cleanly away from both portal arches
            if (_requireLeavePortal && dCons > 2.8f && dIsl > 2.8f)
                _requireLeavePortal = false;

            // Proximity HUD prompt (9-language localized, zero hardcoded Russian for non-Russian locales)
            if (!_pendingPortalWarp && dCons < 8.5f && Mathf.Abs(curPos.y - ConservatoryPortalPos.y) < 5.5f)
            {
                ClassicIslandHud.SetPrompt(LocText(
                    "l.classic_island_prompt_enter",
                    "Ancient Portal: Classic Island — walk through the arch",
                    "Древний портал: Остров Классики — пройдите сквозь арку"));
            }
            else if (!_pendingPortalWarp && dIsl < 8.5f && Mathf.Abs(curPos.y - IslandPortalPos.y) < 5.5f)
            {
                ClassicIslandHud.SetPrompt(LocText(
                    "l.classic_island_prompt_return",
                    "Ancient Portal: Conservatory — walk through the arch",
                    "Древний портал: Оранжерея — пройдите сквозь арку"));
            }
            else
            {
                ClassicIslandHud.SetPrompt(null);
            }

            if (!_pendingPortalWarp && Time.unscaledTime >= _portalCooldownUntil)
            {
                Vector3 ccMoveXZ = Vector3.zero;
                if (dCons < 4.5f || dIsl < 4.5f)
                {
                    try
                    {
                        var cc = player.GetComponent<SRCharacterController>();
                        if (cc != null)
                        {
                            var mv = cc.MovementVector;
                            ccMoveXZ = new Vector3(mv.x, 0f, mv.z);
                        }
                    }
                    catch { }
                }

                float dt = Time.deltaTime;
                if (dCons < 3.6f && ShouldTriggerPortal(_lastPlayerPos, curPos, ConservatoryPortalPos, ConservatoryPortalYaw, dt, ccMoveXZ))
                {
                    BeginSmoothPortalWarp(IslandArrivalPos, IslandArrivalYaw, true);
                }
                else if (dIsl < 3.6f && ShouldTriggerPortal(_lastPlayerPos, curPos, IslandPortalPos, IslandPortalYaw, dt, ccMoveXZ))
                {
                    BeginSmoothPortalWarp(SafeConservatoryReturnPos, SafeConservatoryReturnYaw, false);
                }
            }

            _lastPlayerPos = curPos;
        }

        static void BeginSmoothPortalWarp(Vector3 destPos, float destYaw, bool enteringIsland)
        {
            _portalCooldownUntil = Time.unscaledTime + 2.5f;
            _pendingPortalWarp = true;
            _pendingPortalWarpAt = Time.unscaledTime + 0.08f;
            _pendingPortalDest = destPos;
            _pendingPortalYaw = destYaw;
            _pendingPortalEntering = enteringIsland;
            ClassicIslandHud.SetPrompt(null);
            ClassicIslandHud.TriggerWarpFade(enteringIsland, true);
        }

        static void PlayWarpSound(Vector3 pos)
        {
            var cue = CuePortalWarp;
            if (cue != null) { Snd.Play(cue, pos); return; }
            var clip = Res.Clip("island_portal_warp");
            if (clip != null) try { AudioSource.PlayClipAtPoint(clip, pos, 0.9f); } catch { }
        }

        public static void WarpPlayer(Vector3 destPos, float destYaw, bool enteringIsland) =>
            WarpPlayerInternal(destPos, destYaw, enteringIsland, true);

        static void WarpPlayerInternal(Vector3 destPos, float destYaw, bool enteringIsland, bool triggerInstantFlash)
        {
            var player = U.Player;
            if (player == null) return;
            _pendingPortalWarp = false;
            _resumeEnforceFrames = 0;
            _saveResumeDoneForSession = true;

            if (triggerInstantFlash)
                ClassicIslandHud.TriggerWarpFade(enteringIsland, false);

            Vector3 fromPos = player.transform.position;
            Fx.Play("FX Slime Spawn", fromPos + Vector3.up * 1f, 1.15f);
            Physics.SyncTransforms();

            var rot = Quaternion.Euler(0f, destYaw, 0f);
            try
            {
                if (IPlayerController.TryGet(out var pc))
                {
                    pc.StopAbilitiesForTeleport();
                    pc.ResetVelocity(false);
                }
            }
            catch { }

            try
            {
                var tp = player.GetComponentInChildren<TeleportablePlayer>(true);
                var sg = GetCurrentSceneGroup();
                if (tp != null && sg != null)
                {
                    var rotNull = new Il2CppSystem.Nullable<Vector3> { hasValue = true, value = new Vector3(0f, destYaw, 0f) };
                    tp.TeleportTo(destPos, sg, rotNull, false);
                }
            }
            catch (Exception e) { Log.Warning("[island] TeleportablePlayer.TeleportTo: " + e.Message); }

            // Ensure KCC motor & camera yaw align deterministically facing the vista
            try
            {
                var kcc = player.GetComponent<KinematicCharacterMotor>();
                if (kcc != null) kcc.SetPositionAndRotation(destPos, rot, true);
            }
            catch { }
            try
            {
                foreach (var cc in Object.FindObjectsOfType<SRCharacterController>())
                {
                    if (cc == null) continue;
                    cc.Position = destPos;
                    cc.Rotation = rot;
                    cc.ResetVelocity(false);
                }
            }
            catch { }
            try
            {
                foreach (var fc in Object.FindObjectsOfType<FirstPersonCameraController>())
                    if (fc != null) fc.SetRotation(Quaternion.Euler(0f, destYaw, 0f));
            }
            catch { }

            // Single clean destination warp chime (avoids double-sound phase comb filtering)
            PlayWarpSound(destPos);
            Fx.Play("FX Slime Spawn", destPos + Vector3.up * 1.1f, 1.35f);

            // Reset movement tracker, arm arrival anti-re-trigger latch, and arm 0.55 s ground safety guard
            _lastPlayerPos = destPos;
            _hasLastPlayerPos = true;
            _requireLeavePortal = true;
            _postWarpSafeUntil = Time.unscaledTime + 0.55f;
            _postWarpSafePos = destPos;
            _postWarpSafeYaw = destYaw;
            _postWarpEnteringIsland = enteringIsland;

            if (enteringIsland)
            {
                _wasOnIsland = true;
                _lastBiomeKey = "cove";
                ClassicIslandFoliage.Tick(destPos);
                ClassicIslandGroves.EnsurePopulated(true);
                ClassicIslandSpawns.EnsurePopulated(true);
                ClassicIslandSpawns.UpdateHibernationImmediate(destPos);
                ClassicIslandHud.ShowToast(
                    GetBiomeTitle(Biomes[0]),
                    LocText("l.classic_island_arrival_sub", "Sanctuary of the Classic SR1 Slimes", "Заповедник классических слаймов SR1"),
                    Biomes[0].Accent, 3.6f);
            }
            else
            {
                _wasOnIsland = false;
                _lastBiomeKey = "";
                ClassicIslandFoliage.Tick(destPos);
                ClassicIslandSpawns.UpdateHibernationImmediate(destPos);
                ClassicIslandHud.ShowToast(
                    LocText("l.classic_island_conservatory", "The Conservatory", "Оранжерея"),
                    LocText("l.classic_island_return_sub", "Returned via the Ancient Portal", "Возвращение через Древний портал"),
                    new Color(0.96f, 0.80f, 0.42f, 1f), 2.8f);
            }
        }

        static SRCharacterController GetPlayerController()
        {
            if (_cachedPlayerCc != null) return _cachedPlayerCc;
            var p = U.Player;
            if (p != null)
            {
                _cachedPlayerCc = p.GetComponent<SRCharacterController>();
                if (_cachedPlayerCc == null)
                    _cachedPlayerCc = p.GetComponentInChildren<SRCharacterController>(true);
            }
            if (_cachedPlayerCc == null)
                _cachedPlayerCc = Object.FindObjectOfType<SRCharacterController>();
            return _cachedPlayerCc;
        }

        static void UpdateSpeedBoost()
        {
            if (Time.time >= _boostUntil) return;
            try
            {
                var cc = GetPlayerController();
                if (cc == null || !cc.IsGrounded) return;
                var mv = cc.MovementVector;
                mv.y = 0f;
                if (mv.sqrMagnitude < 0.04f) return;
                cc.AddForce(mv.normalized * (5.2f * Time.deltaTime * 60f * 0.08f), 1);
            }
            catch { }
        }

        static void CheckSeaRescue()
        {
            if (Time.unscaledTime < _seaRescueCooldown) return;
            var p = U.Player;
            if (!U.Alive(p)) return;
            var pos = p.transform.position;
            var d = pos - IslandOrigin;
            float rescueBound = IslandRadius + 220f;
            if (d.x * d.x + d.z * d.z > rescueBound * rescueBound) return;

            bool grounded = false;
            float predictedY = pos.y;
            try
            {
                var cc = GetPlayerController();
                if (U.Alive(cc))
                {
                    grounded = cc.IsGrounded;
                    float lookAhead = Mathf.Clamp(Mathf.Max(Time.deltaTime, Time.fixedDeltaTime * 2.5f), 0.05f, 0.12f);
                    if (cc.Velocity.y < 0f)
                        predictedY = pos.y + cc.Velocity.y * lookAhead;
                }
            }
            catch { }

            // Dry-beach protection: walking on low sandy shoreline above sea level must never trigger rescue
            if (grounded && pos.y >= IslandOrigin.y + 0.15f) return;

            bool submerged = pos.y < IslandOrigin.y + 0.15f;
            bool fallingIntoSea = !grounded && predictedY < IslandOrigin.y + 0.25f;
            if (fallingIntoSea && U.Alive(TerrainCollider))
            {
                float rayDist = Mathf.Max(2.5f, (pos.y - IslandOrigin.y) + 1.0f);
                var ray = new Ray(pos + Vector3.up * 0.25f, Vector3.down);
                if (TerrainCollider.Raycast(ray, out var thit, rayDist) && thit.point.y >= IslandOrigin.y + 0.15f)
                    fallingIntoSea = false;
            }

            if (submerged || fallingIntoSea)
            {
                _seaRescueCooldown = Time.unscaledTime + 3f;
                Fx.Play("FX waterSplat", pos + Vector3.up * 0.5f, 1.5f);
                WarpPlayer(IslandArrivalPos, IslandArrivalYaw, true);
                ClassicIslandHud.ShowToast(
                    LocText("l.classic_island_cove", "Arrival Cove", "Бухта Прибытия"),
                    LocText("l.classic_island_sea_rescue_sub", "The Slime Sea carried you back ashore", "Слаймовое море вынесло вас обратно на берег"),
                    new Color(0.32f, 0.88f, 0.98f, 1f), 2.8f);
            }
        }

        static void CheckBiomeBanner()
        {
            if (Time.time < _lastBiomeCheck) return;
            _lastBiomeCheck = Time.time + 0.45f;
            var p = U.Player;
            if (p == null) return;
            bool onIsland = IsOnIsland(p.transform.position);
            if (!onIsland)
            {
                _wasOnIsland = false;
                _lastBiomeKey = "";
                return;
            }
            if (!_wasOnIsland)
            {
                _wasOnIsland = true;
                ClassicIslandGroves.EnsurePopulated(false);
                ClassicIslandSpawns.EnsurePopulated(false);
            }

            Vector3 local = p.transform.position - IslandOrigin;
            BiomeZone best = null;
            float bestRatio = 1.0f;
            foreach (var b in Biomes)
            {
                float d = Vector2.Distance(new Vector2(local.x, local.z), new Vector2(b.LocalCenter.x, b.LocalCenter.z));
                float r = d / Mathf.Max(1f, b.Radius);
                if (r < bestRatio) { bestRatio = r; best = b; }
            }
            if (best != null && best.Key != _lastBiomeKey)
            {
                _lastBiomeKey = best.Key;
                ClassicIslandHud.ShowToast(
                    GetBiomeTitle(best),
                    GetBiomeSub(best),
                    best.Accent, 3.2f);
            }
        }

        // ------------------------------------------------------------------ dev commands

        public static string Cmd(string[] a)
        {
            string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "info";
            switch (sub)
            {
                case "info":
                case "status":
                    return Info();
                case "lang":
                case "locale":
                    return CmdLang(a.Length > 2 ? a[2] : null);
                case "portal":
                    return $"island portal cons=({ConservatoryPortalPos.x:F2},{ConservatoryPortalPos.y:F2},{ConservatoryPortalPos.z:F2}) yaw={ConservatoryPortalYaw:0} ret=({SafeConservatoryReturnPos.x:F2},{SafeConservatoryReturnPos.y:F2},{SafeConservatoryReturnPos.z:F2}) | isl=({IslandPortalPos.x:F2},{IslandPortalPos.y:F2},{IslandPortalPos.z:F2}) yaw={IslandPortalYaw:0} arr=({IslandArrivalPos.x:F2},{IslandArrivalPos.y:F2},{IslandArrivalPos.z:F2}) | leaveLatch={_requireLeavePortal} pendingWarp={_pendingPortalWarp} guardRescues={_postWarpGuardRescues}";
                case "save":
                case "resume":
                    return CmdSaveState();
                case "home":
                case "conservatory":
                    if (!IsIslandBuilt) return "island home: island not built (load ConservatoryFields first)";
                    _portalCooldownUntil = Time.unscaledTime + 2.5f;
                    WarpPlayer(SafeConservatoryReturnPos, SafeConservatoryReturnYaw, false);
                    return $"island home -> ({SafeConservatoryReturnPos.x:F1},{SafeConservatoryReturnPos.y:F1},{SafeConservatoryReturnPos.z:F1}) yaw={SafeConservatoryReturnYaw:0}";
                case "tp":
                case "go":
                    return CmdTp(a.Length > 2 ? a[2].ToLowerInvariant() : "cove");
                case "tex":
                case "textures":
                    return ClassicIslandProps.DumpTextures();
                case "audit":
                    return ClassicIslandProps.RunIslandAudit();
                case "foodcheck":
                case "foods":
                    return ClassicIslandGroves.FoodCheckReport();
                case "map":
                    return ClassicIslandMap.HandleDevCmd(a.Length > 2 ? string.Join(" ", a, 2, a.Length - 2) : "status");
                case "respawn":
                    if (!IsIslandBuilt) return "island respawn: island not built";
                    ClassicIslandSpawns.RespawnWildActorsOnly();
                    return "island respawn: " + ClassicIslandSpawns.Summary();
                case "rebuild":
                    if (!IsInHostGroup()) return "island rebuild: not in ConservatoryFields";
                    BuildWorld(SceneManager.GetSceneByName("zoneConservatory"), "dev-rebuild");
                    return "island rebuild: " + Info();
                default:
                    return "island [info | audit | lang [code|auto] | portal | save | tex | foodcheck | map <arg> | tp cove|rad|quantum|mosaic|quicksilver|glitch|portal|node_south|node_north | home | respawn | rebuild]";
            }
        }

        static string CmdLang(string arg)
        {
            if (!string.IsNullOrEmpty(arg))
            {
                string norm = arg.Trim().ToLowerInvariant();
                if (norm == "auto" || norm == "reset" || norm == "game")
                    _devLangOverride = null;
                else
                    _devLangOverride = norm;
                ClassicIslandHud.RefreshLocaleNow();
            }
            string rawGame = ReadRawGameLocaleCode();
            return $"island lang active={ActiveLang()} locale={ActiveLocaleCode()} rawGame='{(string.IsNullOrEmpty(rawGame) ? "-" : rawGame)}' override='{(_devLangOverride ?? "-")}' isRu={IsRussian()} font='{ClassicIslandHud.CurrentFontName}' samplePrompt='{LocText("l.classic_island_prompt_enter", "Ancient Portal: Classic Island — walk through the arch")}'";
        }

        static string CmdTp(string target)
        {
            if (!IsIslandBuilt)
            {
                if (IsInHostGroup()) BuildWorld(SceneManager.GetSceneByName("zoneConservatory"), "dev-tp");
                if (!IsIslandBuilt)
                {
                    var curSg = GetCurrentSceneGroup();
                    return "island tp: island not built (current group=" + (curSg != null ? curSg.name : "null") + ")";
                }
            }
            TryWarpToDestination(target, out string msg);
            return msg;
        }

        static bool TryWarpToDestination(string rawTarget, out string message)
        {
            string target = NormalizeDestinationId(rawTarget);
            if (target == null)
            {
                message = "island tp: unknown target '" + rawTarget + "' (use cove|rad|quantum|mosaic|quicksilver|glitch|portal)";
                return false;
            }
            if (!IsIslandBuilt)
            {
                message = "island tp: island not built";
                return false;
            }
            _portalCooldownUntil = Time.unscaledTime + 2.5f;
            if (target == "portal")
            {
                // Place Beatrix cleanly beyond the grand 5-step plinth staircase (9.2 m), facing straight through the arch over the Slime Sea!
                var fwd = Quaternion.Euler(0f, ConservatoryPortalYaw, 0f) * Vector3.forward;
                float viewDist = Res.Bytes("island_portal_plinth.csm") != null ? 9.2f : 7.5f;
                var viewPos = ConservatoryPortalPos + fwd * viewDist;
                if (Physics.Raycast(viewPos + Vector3.up * 8f, Vector3.down, out var hit, 24f, U.GroundMask & ~(1 << 4), QueryTriggerInteraction.Ignore))
                    viewPos = hit.point + Vector3.up * 0.2f;
                else
                    viewPos = SafeConservatoryReturnPos;
                float faceArchYaw = (ConservatoryPortalYaw + 180f) % 360f;
                WarpPlayer(viewPos, faceArchYaw, false);
                message = $"island tp portal -> ({viewPos.x:F1},{viewPos.y:F1},{viewPos.z:F1}) facing arch ({ConservatoryPortalPos.x:F1},{ConservatoryPortalPos.y:F1},{ConservatoryPortalPos.z:F1})";
                return true;
            }
            if (target == "cove")
            {
                WarpPlayer(IslandArrivalPos, IslandArrivalYaw, true);
                message = $"island tp cove -> ({IslandArrivalPos.x:F1},{IslandArrivalPos.y:F1},{IslandArrivalPos.z:F1}) yaw={IslandArrivalYaw:0}";
                return true;
            }
            if (target == "node_south" || target == "node_north")
            {
                Vector3 nodeWorld;
                float nyaw;
                if (!ClassicIslandMap.TryGetNodePosition(target, out nodeWorld, out nyaw))
                {
                    var mn = ManifestMapNodes.Find(n => string.Equals(n.Id, target, StringComparison.OrdinalIgnoreCase));
                    Vector3 localNode = mn != null ? mn.LocalPos : (target == "node_north" ? new Vector3(0f, 50.8f, 34f) : new Vector3(22f, 8.5f, -158f));
                    nyaw = mn != null ? mn.Yaw : (target == "node_north" ? 180f : 215f);
                    nodeWorld = IslandOrigin + localNode;
                    if (SampleIslandGround(localNode, out var nhit0, out _)) nodeWorld = nhit0;
                }
                Vector3 fwdNode = Quaternion.Euler(0f, nyaw, 0f) * Vector3.forward;
                Vector3 viewWorld = nodeWorld + fwdNode * 5.0f;
                Vector3 viewLocal = viewWorld - IslandOrigin;
                Vector3 dest = viewWorld + Vector3.up * 0.35f;
                if (SampleIslandGround(viewLocal, out var nhit, out _)) dest = nhit + Vector3.up * 0.35f;
                float faceYaw = (nyaw + 180f) % 360f;
                WarpPlayer(dest, faceYaw, true);
                message = $"island tp {target} -> ({dest.x:F1},{dest.y:F1},{dest.z:F1}) yaw={faceYaw:0}";
                return true;
            }
            var biome = Array.Find(Biomes, x => string.Equals(x.Key, target, StringComparison.OrdinalIgnoreCase));
            if (biome != null && biome.HasVantage)
            {
                Vector3 dest = IslandOrigin + biome.LocalVantage;
                if (SampleIslandGround(biome.LocalVantage, out var vhit, out _) && vhit.y > IslandOrigin.y + 1.5f)
                    dest = vhit + Vector3.up * 0.35f;
                WarpPlayer(dest, biome.VantageYaw, true);
                _lastBiomeKey = biome.Key;
                ClassicIslandHud.ShowToast(GetBiomeTitle(biome), GetBiomeSub(biome), biome.Accent, 3.2f);
                message = $"island tp {biome.Key} -> ({dest.x:F1},{dest.y:F1},{dest.z:F1}) yaw={biome.VantageYaw:0}";
                return true;
            }
            if (target == "quicksilver" && ManifestGates.Count > 0)
            {
                var g = ManifestGates[0];
                Vector3 gateWorld = IslandOrigin + g.LocalPos;
                Vector3 tan = g.Tangent.sqrMagnitude > 0.01f ? g.Tangent.normalized : (Quaternion.Euler(0f, g.Yaw, 0f) * Vector3.forward);
                Vector3 viewLocal = g.LocalPos - tan * 10.5f;
                Vector3 dest = IslandOrigin + viewLocal;
                if (SampleIslandGround(viewLocal, out var gh, out _)) dest = gh + Vector3.up * 0.35f;
                float yaw = Quaternion.LookRotation(tan, Vector3.up).eulerAngles.y;
                WarpPlayer(dest, yaw, true);
                _lastBiomeKey = "quicksilver";
                if (biome != null) ClassicIslandHud.ShowToast(GetBiomeTitle(biome), GetBiomeSub(biome), biome.Accent, 3.2f);
                message = $"island tp quicksilver -> ({dest.x:F1},{dest.y:F1},{dest.z:F1}) yaw={yaw:0} facing gate ({gateWorld.x:F1},{gateWorld.y:F1},{gateWorld.z:F1})";
                return true;
            }
            if (biome != null)
            {
                Vector3 lookDir = Quaternion.Euler(0f, biome.DefaultYaw, 0f) * Vector3.forward;
                Vector3 viewLocal = biome.LocalCenter - lookDir * (IslandRadius >= 200f ? 14f : 7.5f);
                Vector3 dest = IslandOrigin + viewLocal;
                if (SampleIslandGround(viewLocal, out var hit, out _) && hit.y > IslandOrigin.y + 1.8f)
                    dest = hit + Vector3.up * 0.35f;
                else if (SampleIslandGround(biome.LocalCenter, out var chit, out _))
                    dest = chit + Vector3.up * 0.35f;
                else
                    dest = IslandOrigin + biome.LocalCenter + Vector3.up * 0.5f;
                WarpPlayer(dest, biome.DefaultYaw, true);
                _lastBiomeKey = biome.Key;
                ClassicIslandHud.ShowToast(GetBiomeTitle(biome), GetBiomeSub(biome), biome.Accent, 3.2f);
                message = $"island tp {biome.Key} -> ({dest.x:F1},{dest.y:F1},{dest.z:F1}) yaw={biome.DefaultYaw:0}";
                return true;
            }
            message = "island tp: unknown target '" + rawTarget + "'";
            return false;
        }

        public static string Info()
        {
            string sg = "null";
            try
            {
                var cur = GetCurrentSceneGroup();
                sg = cur != null ? cur.name : "null";
            }
            catch { }
            Vector3 ch = default, cn = Vector3.up;
            bool coveHit = IsIslandBuilt && SampleIslandGround(LocalArrivalSpawn, out ch, out cn);
            int tris = 0;
            int layer = -1;
            if (TerrainCollider != null)
            {
                layer = TerrainCollider.gameObject.layer;
                if (TerrainCollider.sharedMesh != null) tris = TerrainCollider.sharedMesh.triangles.Length / 3;
            }
            string groundCheck = ClassicIslandSpawns.GroundedReport();
            float radPct = (Cfg.IslandRadiantChance != null ? Cfg.IslandRadiantChance.Value : 0.006f) * 100f;
            var sb = new StringBuilder();
            sb.Append($"island enabled={IsIslandEnabled} built={IsIslandBuilt} group={sg} lang={ActiveLang()}({ActiveLocaleCode()}) font={ClassicIslandHud.CurrentFontName} origin=({IslandOrigin.x:0},{IslandOrigin.y:0},{IslandOrigin.z:0}) r={IslandRadius:0}m manifest={ManifestSource}");
            sb.Append($" | terrain colTris={tris} surfs={SurfaceMeshCount} layer={layer} trackPts={QuicksilverTrackWaypoints.Length} coveHit={coveHit}({(coveHit ? ch.y : -999f):F2},ny={(coveHit ? cn.y : 0f):F2})");
            sb.Append($" | consPortal=({ConservatoryPortalPos.x:F1},{ConservatoryPortalPos.y:F2},{ConservatoryPortalPos.z:F1}) yaw={ConservatoryPortalYaw:0} islPortal=({IslandPortalPos.x:F1},{IslandPortalPos.y:F2},{IslandPortalPos.z:F1}) guardRescues={_postWarpGuardRescues}");
            sb.Append($" | sea={_seaCoverageNote} killOverlaps={_killTriggerOverlaps}");
            sb.Append($" | props={ClassicIslandProps.PropCount}(arches={ManifestRuinArches.Count},wayposts={ManifestWayposts.Count}) cliffs={ClassicIslandProps.CliffCount} {ClassicIslandGroves.SummaryFragment()} gates={ClassicIslandProps.GateCount}");
            sb.Append($" | {ClassicIslandFoliage.DiagSummary()}");
            sb.Append($" | {ClassicIslandMap.HandleDevCmd("status")}");
            sb.Append($" | radChance={radPct:0.##}% {ClassicIslandSpawns.Summary()} | {groundCheck}");
            try { File.WriteAllText(Path.Combine(Diag.Dir, "islandinfo.txt"), sb.ToString()); } catch { }
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ HUD toast, portal prompt & 0.32s warp vignette fade

    internal static class ClassicIslandHud
    {
        const float WarpFadeDuration = 0.32f;
        const float WarpPreFadeRise = 0.08f;
        const float WarpInstantHold = 0.06f;

        static GameObject _canvasGo;
        static CanvasGroup _toastGroup, _promptGroup, _warpGroup;
        static TextMeshProUGUI _toastTitle, _toastSub, _promptText;
        static Image _toastAccent, _warpImage;
        static TMP_FontAsset _font;
        static string _fontLang;

        // Cached procedural radial cyan-gold warp vignette (persisted across reloads, zero Texture2D leaks)
        static Texture2D _warpVignetteTex;
        static Sprite _warpVignetteSprite;

        static float _toastStart = -99f, _toastHold = 3f;
        static float _warpStart = -99f;
        static bool _warpActive, _warpPreFade;
        static string _prompt, _nodePrompt;
        static string _rawToastTitle, _rawToastSub;

        public static string CurrentFontName => _font != null ? _font.name : "unresolved";

        public static void Clear()
        {
            if (_canvasGo != null) { Object.Destroy(_canvasGo); _canvasGo = null; }
            _toastGroup = null; _promptGroup = null; _warpGroup = null;
            _toastTitle = null; _toastSub = null; _promptText = null;
            _toastAccent = null; _warpImage = null;
            _font = null;
            _fontLang = null;
            _prompt = null;
            _nodePrompt = null;
            _rawToastTitle = null;
            _rawToastSub = null;
            _toastStart = -99f;
            _warpStart = -99f;
            _warpActive = false;
        }

        public static void HideAll()
        {
            _prompt = null;
            _nodePrompt = null;
            _toastStart = -99f;
            _warpStart = -99f;
            _warpActive = false;
            if (_toastGroup != null) _toastGroup.alpha = 0f;
            if (_promptGroup != null) _promptGroup.alpha = 0f;
            if (_warpGroup != null) _warpGroup.alpha = 0f;
        }

        public static void SetPrompt(string text)
        {
            _prompt = text;
        }

        public static void SetNodePrompt(string text)
        {
            _nodePrompt = text;
        }

        public static void TriggerWarpFade(bool enteringIsland, bool withPreFade)
        {
            EnsureBuilt();
            if (_warpGroup == null || _warpImage == null) return;
            _warpImage.color = enteringIsland
                ? new Color(0.64f, 0.96f, 0.94f, 1f)
                : new Color(1.00f, 0.89f, 0.58f, 1f);
            _warpStart = Time.unscaledTime;
            _warpPreFade = withPreFade;
            _warpActive = true;
            _warpGroup.alpha = withPreFade ? 0.04f : 0.84f;
        }

        public static void RefreshLocaleNow()
        {
            _font = null;
            _fontLang = null;
            if (_canvasGo == null) return;
            RefreshFontIfNeeded();
            if (_toastTitle != null && _rawToastTitle != null) _toastTitle.text = SanitizeForFont(_font, _rawToastTitle);
            if (_toastSub != null && _rawToastSub != null) _toastSub.text = SanitizeForFont(_font, _rawToastSub);
            if (_promptText != null)
            {
                string active = !string.IsNullOrEmpty(_nodePrompt) ? _nodePrompt : _prompt;
                if (!string.IsNullOrEmpty(active)) _promptText.text = SanitizeForFont(_font, active);
            }
        }

        public static void ShowToast(string title, string sub, Color accent, float holdSeconds = 3.2f)
        {
            EnsureBuilt();
            if (_toastTitle == null) return;
            RefreshFontIfNeeded();
            _rawToastTitle = title ?? "";
            _rawToastSub = sub ?? "";
            _toastTitle.text = SanitizeForFont(_font, _rawToastTitle);
            if (_toastSub != null) _toastSub.text = SanitizeForFont(_font, _rawToastSub);
            if (_toastAccent != null) _toastAccent.color = accent;
            _toastStart = Time.unscaledTime;
            _toastHold = holdSeconds;
        }

        public static void Tick()
        {
            string activePrompt = !string.IsNullOrEmpty(_nodePrompt) ? _nodePrompt : _prompt;
            if (_canvasGo == null)
            {
                if (!string.IsNullOrEmpty(activePrompt) || _warpActive) EnsureBuilt();
                else return;
            }
            if (_canvasGo == null) return;
            RefreshFontIfNeeded();
            bool paused = Time.timeScale <= 0.001f;

            if (_warpGroup != null)
            {
                if (!_warpActive)
                {
                    if (_warpGroup.alpha > 0f) _warpGroup.alpha = 0f;
                }
                else
                {
                    float age = Time.unscaledTime - _warpStart;
                    if (age >= WarpFadeDuration || (paused && age > WarpPreFadeRise))
                    {
                        _warpGroup.alpha = 0f;
                        _warpActive = false;
                    }
                    else if (_warpPreFade)
                    {
                        float a;
                        if (age < WarpPreFadeRise)
                        {
                            float u = Mathf.Clamp01(age / WarpPreFadeRise);
                            a = (u * u * (3f - 2f * u)) * 0.86f;
                        }
                        else
                        {
                            float u = Mathf.Clamp01((age - WarpPreFadeRise) / (WarpFadeDuration - WarpPreFadeRise));
                            float inv = 1f - u;
                            a = (inv * inv * inv) * 0.86f;
                        }
                        _warpGroup.alpha = a;
                    }
                    else
                    {
                        float a;
                        if (age < WarpInstantHold)
                        {
                            a = 0.84f;
                        }
                        else
                        {
                            float u = Mathf.Clamp01((age - WarpInstantHold) / (WarpFadeDuration - WarpInstantHold));
                            float inv = 1f - u;
                            a = (inv * inv * inv) * 0.84f;
                        }
                        _warpGroup.alpha = a;
                    }
                }
            }

            if (_toastGroup != null)
            {
                if (paused) _toastGroup.alpha = 0f;
                else
                {
                    float age = Time.unscaledTime - _toastStart;
                    float a = 0f;
                    if (age >= 0f && age < 0.35f) a = age / 0.35f;
                    else if (age >= 0.35f && age < 0.35f + _toastHold) a = 1f;
                    else if (age >= 0.35f + _toastHold && age < 1.15f + _toastHold) a = 1f - (age - 0.35f - _toastHold) / 0.8f;
                    _toastGroup.alpha = Mathf.Clamp01(a);
                }
            }
            if (_promptGroup != null && _promptText != null)
            {
                bool show = !paused && !string.IsNullOrEmpty(activePrompt);
                if (show)
                {
                    string safe = SanitizeForFont(_font, activePrompt);
                    if (_promptText.text != safe) _promptText.text = safe;
                }
                float target = show ? 1f : 0f;
                _promptGroup.alpha = Mathf.MoveTowards(_promptGroup.alpha, target, Time.unscaledDeltaTime * 5f);
            }
        }

        static string ProbeCharsForLang(string lang) => lang switch
        {
            "ru" => "ОяА",
            "ja" => "島ス",
            "ko" => "섬슬",
            "zh" => "岛史",
            "fr" => "AéÎ",
            "de" => "AüÄ",
            "es" => "Aíñ",
            "pt" => "Aáã",
            _ => "Az",
        };

        static bool FontHasAll(TMP_FontAsset f, string chars, bool searchFallbacks)
        {
            if (f == null || string.IsNullOrEmpty(chars)) return false;
            for (int i = 0; i < chars.Length; i++)
            {
                bool ok = false;
                try { ok = f.HasCharacter(chars[i], searchFallbacks, false); } catch { }
                if (!ok) return false;
            }
            return true;
        }

        static int ScoreFont(TMP_FontAsset f, string probe, bool fromLiveHud)
        {
            if (f == null) return int.MinValue;
            string n = f.name ?? "";
            int score = fromLiveHud ? 35 : 0;
            if (FontHasAll(f, probe, true)) score += 120;
            if (FontHasAll(f, probe, false)) score += 30;
            if (FontHasAll(f, "Az09", true)) score += 20;
            bool hasDash = false;
            try { hasDash = f.HasCharacter('\u2014', true, false); } catch { }
            if (hasDash) score += 12;
            if (n.IndexOf("Lexend", StringComparison.OrdinalIgnoreCase) >= 0) score += 28;
            else if (n.IndexOf("Mikado", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Nunito", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Noto", StringComparison.OrdinalIgnoreCase) >= 0) score += 18;
            if (n.IndexOf("Icon", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Emoji", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("Sprite", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Symbol", StringComparison.OrdinalIgnoreCase) >= 0)
                score -= 90;
            return score;
        }

        static TMP_FontAsset FindFontForLocale(string lang)
        {
            string probe = ProbeCharsForLang(lang);
            TMP_FontAsset best = null;
            int bestScore = int.MinValue;
            var seen = new HashSet<IntPtr>();

            try
            {
                foreach (var tmp in Object.FindObjectsOfType<TextMeshProUGUI>())
                {
                    if (tmp == null) continue;
                    if (_canvasGo != null && tmp.transform.IsChildOf(_canvasGo.transform)) continue;
                    var f = tmp.font;
                    if (f == null || !seen.Add(f.Pointer)) continue;
                    int sc = ScoreFont(f, probe, true);
                    if (sc > bestScore) { bestScore = sc; best = f; }
                }
            }
            catch { }

            try
            {
                foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                {
                    if (f == null || !seen.Add(f.Pointer)) continue;
                    int sc = ScoreFont(f, probe, false);
                    if (sc > bestScore) { bestScore = sc; best = f; }
                }
            }
            catch { }

            return best;
        }

        static void RefreshFontIfNeeded()
        {
            string lang = ClassicIsland.ActiveLang();
            if (_font != null && string.Equals(_fontLang, lang, StringComparison.Ordinal)) return;
            var next = FindFontForLocale(lang);
            _fontLang = lang;
            if (next != null)
            {
                _font = next;
                if (_toastTitle != null) _toastTitle.font = _font;
                if (_toastSub != null) _toastSub.font = _font;
                if (_promptText != null) _promptText.font = _font;
            }
        }

        static string SanitizeForFont(TMP_FontAsset font, string text)
        {
            if (string.IsNullOrEmpty(text) || font == null) return text ?? "";
            StringBuilder sb = null;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch < 128)
                {
                    if (sb != null) sb.Append(ch);
                    continue;
                }
                bool ok = true;
                try { ok = font.HasCharacter(ch, true, false); } catch { ok = true; }
                if (ok)
                {
                    if (sb != null) sb.Append(ch);
                    continue;
                }
                if (sb == null)
                {
                    sb = new StringBuilder(text.Length);
                    sb.Append(text, 0, i);
                }
                switch (ch)
                {
                    case '\u2014': // em-dash —
                    case '\u2013': // en-dash –
                        sb.Append('-');
                        break;
                    case '\u00B7': // middle dot ·
                    case '\u30FB': // katakana middle dot ・
                        sb.Append('-');
                        break;
                    case '\u2026': // ellipsis …
                        sb.Append("...");
                        break;
                    case '\u2018':
                    case '\u2019':
                        sb.Append('\'');
                        break;
                    case '\u201C':
                    case '\u201D':
                    case '\u00AB':
                    case '\u00BB':
                        sb.Append('"');
                        break;
                    case '\u00A1': // ¡
                    case '\u00BF': // ¿
                        break;
                    case '\uFF1A': // ：
                        sb.Append(':');
                        break;
                    case '\uFF01': // ！
                        sb.Append('!');
                        break;
                    default:
                        sb.Append(ch);
                        break;
                }
            }
            return sb != null ? sb.ToString() : text;
        }

        static Sprite GetWarpVignetteSprite()
        {
            if (_warpVignetteSprite != null && _warpVignetteTex != null) return _warpVignetteSprite;
            const int S = 128;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                name = "ClassicSlimes_PortalWarpVignette",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            Object.DontDestroyOnLoad(tex);

            var cols = new Color32[S * S];
            float inv = 2f / (S - 1);
            for (int y = 0; y < S; y++)
            {
                float ny = y * inv - 1f;
                for (int x = 0; x < S; x++)
                {
                    float nx = x * inv - 1f;
                    float r = Mathf.Clamp01(Mathf.Sqrt(nx * nx + ny * ny) * 0.78f);
                    // Luminous cyan-gold inner glow smoothly transitioning to rich deep cyan-gold outer vignette
                    float edge = r * r;
                    float cr = Mathf.Lerp(1.00f, 0.24f, edge);
                    float cg = Mathf.Lerp(0.95f, 0.88f, edge);
                    float cb = Mathf.Lerp(0.76f, 0.96f, edge);
                    float ca = Mathf.Lerp(0.50f, 0.97f, Mathf.SmoothStep(0f, 1f, r));
                    cols[y * S + x] = new Color(cr, cg, cb, ca);
                }
            }
            tex.SetPixels32(cols);
            tex.Apply(false, true);

            var sp = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), 100f);
            sp.name = "ClassicSlimes_PortalWarpVignetteSprite";
            sp.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(sp);
            _warpVignetteTex = tex;
            _warpVignetteSprite = sp;
            return _warpVignetteSprite;
        }

        static void EnsureBuilt()
        {
            if (_canvasGo != null) return;
            try
            {
                // Clean up any orphaned canvas with the same name so 2nd save loads never leak duplicate HUD canvases
                var stray = GameObject.Find("ClassicSlimes_IslandHud");
                if (stray != null) Object.Destroy(stray);

                _canvasGo = new GameObject("ClassicSlimes_IslandHud");
                Object.DontDestroyOnLoad(_canvasGo);
                _canvasGo.hideFlags = HideFlags.HideAndDontSave;
                var canvas = _canvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 55;
                var scaler = _canvasGo.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.matchWidthOrHeight = 0.5f;

                _fontLang = ClassicIsland.ActiveLang();
                _font = FindFontForLocale(_fontLang);
                var font = _font;

                // Full-screen 0.32s cyan-gold portal crossing vignette overlay (non-blocking, zero raycast interference)
                // Add RectTransform BEFORE SetParent on every UI object to keep Unity UI transforms uncorrupted
                var warpGo = new GameObject("PortalWarpOverlay");
                var wr = warpGo.AddComponent<RectTransform>();
                warpGo.transform.SetParent(_canvasGo.transform, false);
                wr.anchorMin = Vector2.zero;
                wr.anchorMax = Vector2.one;
                wr.offsetMin = Vector2.zero;
                wr.offsetMax = Vector2.zero;
                _warpImage = warpGo.AddComponent<Image>();
                _warpImage.sprite = GetWarpVignetteSprite();
                _warpImage.type = Image.Type.Simple;
                _warpImage.color = new Color(0.64f, 0.96f, 0.94f, 1f);
                _warpImage.raycastTarget = false;
                _warpGroup = warpGo.AddComponent<CanvasGroup>();
                _warpGroup.alpha = 0f;
                _warpGroup.blocksRaycasts = false;
                _warpGroup.interactable = false;

                // Top-center biome toast card (cleanly below the top compass bar at y=68px, 100% clear of top-left MiniMap & FPS pill)
                var toastGo = new GameObject("BiomeToast");
                var tr = toastGo.AddComponent<RectTransform>();
                toastGo.transform.SetParent(_canvasGo.transform, false);
                tr.anchorMin = new Vector2(0.5f, 1f);
                tr.anchorMax = new Vector2(0.5f, 1f);
                tr.pivot = new Vector2(0.5f, 1f);
                tr.anchoredPosition = new Vector2(0f, -68f);
                tr.sizeDelta = new Vector2(540f, 68f);
                var bg = toastGo.AddComponent<Image>();
                bg.color = new Color(0.05f, 0.09f, 0.14f, 0.84f);
                bg.raycastTarget = false;
                _toastGroup = toastGo.AddComponent<CanvasGroup>();
                _toastGroup.alpha = 0f;
                _toastGroup.blocksRaycasts = false;
                _toastGroup.interactable = false;

                var accGo = new GameObject("Accent");
                var ar = accGo.AddComponent<RectTransform>();
                accGo.transform.SetParent(toastGo.transform, false);
                ar.anchorMin = new Vector2(0f, 1f);
                ar.anchorMax = new Vector2(1f, 1f);
                ar.pivot = new Vector2(0.5f, 1f);
                ar.anchoredPosition = Vector2.zero;
                ar.sizeDelta = new Vector2(0f, 4f);
                _toastAccent = accGo.AddComponent<Image>();
                _toastAccent.color = new Color(0.28f, 0.92f, 0.88f, 1f);
                _toastAccent.raycastTarget = false;

                _toastTitle = MakeLabel("Title", toastGo.transform, font, 22f, Color.white, new Vector2(0f, 10f), new Vector2(508f, 30f));
                _toastTitle.alignment = TextAlignmentOptions.Center;
                _toastTitle.enableWordWrapping = false;
                _toastSub = MakeLabel("Sub", toastGo.transform, font, 15.5f, new Color(0.82f, 0.93f, 0.96f, 0.95f), new Vector2(0f, -16f), new Vector2(508f, 24f));
                _toastSub.alignment = TextAlignmentOptions.Center;
                _toastSub.enableWordWrapping = false;

                // Bottom-center portal proximity prompt (raised cleanly above the Vacpack ammo slots on a single line)
                var prGo = new GameObject("PortalPrompt");
                var pr = prGo.AddComponent<RectTransform>();
                prGo.transform.SetParent(_canvasGo.transform, false);
                pr.anchorMin = new Vector2(0.5f, 0f);
                pr.anchorMax = new Vector2(0.5f, 0f);
                pr.pivot = new Vector2(0.5f, 0f);
                pr.anchoredPosition = new Vector2(0f, 224f);
                pr.sizeDelta = new Vector2(780f, 46f);
                var pbg = prGo.AddComponent<Image>();
                pbg.color = new Color(0.04f, 0.11f, 0.16f, 0.84f);
                pbg.raycastTarget = false;
                _promptGroup = prGo.AddComponent<CanvasGroup>();
                _promptGroup.alpha = 0f;
                _promptGroup.blocksRaycasts = false;
                _promptGroup.interactable = false;

                _promptText = MakeLabel("PromptText", prGo.transform, font, 20f, new Color(0.75f, 0.98f, 0.96f, 1f), Vector2.zero, new Vector2(740f, 38f));
                _promptText.enableWordWrapping = false;
            }
            catch (Exception e) { ClassicSlimesMod.Log.Warning("[island] HUD build: " + e.Message); }
        }

        static TextMeshProUGUI MakeLabel(string name, Transform parent, TMP_FontAsset font, float size, Color col, Vector2 pos, Vector2 sizeDelta)
        {
            var go = new GameObject(name);
            var rt = go.AddComponent<RectTransform>();
            go.transform.SetParent(parent, false);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = sizeDelta;
            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.fontSize = size;
            tmp.color = col;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.raycastTarget = false;
            return tmp;
        }
    }

    // ------------------------------------------------------------------ Save safety Harmony hooks

    /// <summary>
    /// Prevents placing persistent player gadgets (Teleporters, Warp Depots, Gordo Snares, etc.) on Classic Island:
    /// gadgets placed offshore would float over open ocean if the mod is uninstalled and teleporters would drop Beatrix
    /// into the Slime Sea before Classic Island's async TerrainCollider builds.
    /// Hooks real GadgetItem.IsPlacementValid (red hologram, no toast spam) and GadgetItem.PlaceGadgetEvent (blocks click + toast).
    /// </summary>
    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.GadgetItem), nameof(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.GadgetItem.IsPlacementValid))]
    static class IslandGadgetValidityPatch
    {
        static void Postfix(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.GadgetItem __instance, Ray ray, RaycastHit hit, ref bool __result)
        {
            if (!__result) return;
            try
            {
                if (ClassicIsland.IsGadgetPlacementBlocked(__instance, hit.point))
                    __result = false;
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.GadgetItem), nameof(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.GadgetItem.PlaceGadgetEvent))]
    static class IslandGadgetPlaceBlockPatch
    {
        static bool Prefix(Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.GadgetItem __instance)
        {
            try
            {
                var p = U.Player;
                Vector3 fallback = U.Alive(p) ? p.transform.position : Vector3.zero;
                if (ClassicIsland.IsGadgetPlacementBlocked(__instance, fallback))
                {
                    ClassicIsland.NotifyGadgetPlacementBlocked();
                    return false;
                }
            }
            catch { }
            return true;
        }
    }

    /// <summary>Cleans uncaptured wild actors inside Classic Island right before PullActors serializes the save.</summary>
    [HarmonyPatch(typeof(GameModelPullHelpers), nameof(GameModelPullHelpers.PullActors))]
    static class PullActorsIslandCleanupPatch
    {
        static void Prefix()
        {
            try { ClassicIsland.OnPreGameSaving(); }
            catch { }
        }
    }

    /// <summary>
    /// Seamless Classic Island Save-Resume + 100% Uninstall Safety:
    /// when saving on Classic Island, persists Beatrix's exact island (x, y, z, yaw, pitch) to
    /// UserData/ClassicSlimes/island_player_state.json for automatic restoration on reload, while writing the
    /// Conservatory portal pad ONLY into the serialized PlayerV12 .sav DTO (so uninstalling the mod never drops
    /// Beatrix into the Slime Sea and background autosaves never move her). Saving off-island clears the entry.
    /// </summary>
    [HarmonyPatch(typeof(GameModelPullHelpers), nameof(GameModelPullHelpers.PullPlayer))]
    static class PullPlayerIslandSafetyPatch
    {
        static void Postfix(GameModel gameModel, PlayerV12 player)
        {
            try
            {
                ClassicIsland.HandlePlayerPullForSave(gameModel, player);
            }
            catch (Exception e) { ClassicSlimesMod.Log.Warning("[island] PullPlayer safety: " + e.Message); }
        }
    }
}
