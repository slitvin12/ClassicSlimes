using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher.Input;
using Il2CppMonomiPark.SlimeRancher.Map;
using Il2CppMonomiPark.SlimeRancher.UI;
using Il2CppMonomiPark.SlimeRancher.UI.Framework.Displays;
using Il2CppMonomiPark.SlimeRancher.UI.Map;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// Native Slime Rancher 2 In-Game Map (M key) integration, Fog-of-War, per-save unlock persistence,
    /// and interactive physical Map Nodes ("Узлы карты") for Classic Island.
    /// Zero runtime Harmony patches and zero custom IL2CPP MonoBehaviours — driven cleanly from ClassicIsland.Tick().
    /// </summary>
    public static class ClassicIslandMap
    {
        public sealed class MapNodeState
        {
            public string Id;
            public string Sector;       // "south" | "north"
            public string Biome;
            public string NameRu;
            public string NameEn;
            public Vector3 LocalPos;
            public Vector3 WorldPos;
            public float Yaw;
            public float RevealRadius = 265f;
            public bool Unlocked;
            public bool UsingNativeVisual;

            // Physical world visuals
            public GameObject Root;
            public Transform HoloRoot;
            public Transform RingA;
            public Transform RingB;
            public Transform BeaconBeam;
            public Transform GroundRing;
            public Transform PulseRing;
            public Renderer PulseRingRenderer;
            public Material HoloMat;
            public Material BeaconMat;
            public Material GroundRingMat;
            public Material PulseMat;
            public GameObject NativeActiveFx;
            public GameObject NativeModelLight;
            public GameObject NativeModelLightCenter;
            public Animator NativeAnimator;
            public Light AccentLight;
            public ParticleSystem Sparkles;
            public Vector3 HoloBaseLocalPos;
            public Vector3 HoloBaseScale = Vector3.one;
            public float PulseStartTime = -99f;
        }

        const string UnlocksFileName = "island_map_unlocks.json";
        const int UnlocksSchemaVersion = 2;
        const float InteractRadiusXZ = 4.6f;
        const float UnlockedInteractRadiusXZ = 4.2f;
        const float InteractMaxVertical = 3.6f;
        const float PulseDuration = 1.45f;
        const float AutoOpenMapDelay = 0.65f;
        const float FogRevealHoldDelay = 0.28f;
        const float FogRevealDuration = 1.60f;

        static MelonLogger.Instance Log => ClassicSlimesMod.Log;
        static bool Alive(Object o) => U.Alive(o);

        // Node definitions & runtime instances
        static readonly List<MapNodeState> _nodes = new();
        static bool _nodesDefined;
        static GameObject _nodesContainer;

        // Per-save persistence (UserData/ClassicSlimes/island_map_unlocks.json — 0 bytes in vanilla .sav)
        static readonly Dictionary<string, HashSet<string>> _unlocksBySave = new(StringComparer.OrdinalIgnoreCase);
        static bool _unlockFileLoaded;
        static bool _unlockFileIoFailed;
        static float _nextUnlockRetry;
        static string _activeSaveKey = "";
        static float _nextSaveCheck;

        // Native nodeMapEntry template harvesting
        static GameObject _nativeHolder;
        static GameObject _nativeTemplate;
        static SECTR_AudioCue _nativeUnlockCue;
        static InputEvent _nativeInteractEvent;
        static int _nativeActivateParamHash;
        static float _nextNativeProbe;

        // Cached SR2 InputDirector Interact actions (honors player keyboard/gamepad rebindings)
        static readonly List<InputAction> _interactActions = new();
        static float _nextInteractResolve;

        // Dramatic 0.65s crescendo timer -> auto-open M map centered on Classic Island
        static float _pendingAutoOpenMapAt = -1f;

        // Procedural fallback meshes & materials
        static Mesh _pedestalMesh, _collarRingMesh, _orbitRingAMesh, _orbitRingBMesh, _pulseRingMesh, _beaconBeamMesh, _groundRingMesh;
        static Material _emitterCollarMat;

        // Native M Map (MapUI) overlay state
        static MapUI _activeMapUi;
        static readonly List<MapUI> _mapUiCandidates = new();
        static IntPtr _lastTopStackUi;
        static float _nextMapScan;
        static float _forceDiscoverUntil;
        static bool _wasMapOpen;
        static IntPtr _injectedMapPtr;
        static IntPtr _injectedPagePtr;
        static GameObject _belowOverlayGo;
        static GameObject _markerOverlayGo;
        static RectTransform _belowOverlayRt;
        static Image _artImage;
        static CanvasGroup _fogSouthGroup, _fogNorthGroup;
        static RectTransform _fogSouthRt, _fogNorthRt;
        static RectTransform _fogSouthImgRt, _fogNorthImgRt;
        static readonly Dictionary<string, (RectTransform rt, Image icon, Image ring, RectTransform labelPillRt, GameObject labelHolder, TextMeshProUGUI label)> _nodePins = new(StringComparer.OrdinalIgnoreCase);
        static readonly List<(string key, string sector, Vector3 worldPos, RectTransform rt, Image dot, TextMeshProUGUI label)> _biomePins = new();
        static (RectTransform rt, Image icon, TextMeshProUGUI label) _returnPortalPin;
        static (RectTransform rt, Image icon, TextMeshProUGUI label) _consPortalPin;
        static TextMeshProUGUI _islandTitleText, _islandSubText;
        static RectTransform _islandTitleRt;
        static bool _overlayLangRu;
        static int _fogSouthOpaquePct, _fogNorthOpaquePct;

        // Fog reveal animation state when player opens M right after unlocking a node
        static readonly Dictionary<string, float> _pendingFogRevealStart = new(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> _pendingFogRevealQueue = new(StringComparer.OrdinalIgnoreCase);

        // Pan bounds relaxation state (cached cleanly per MapViewModel+Page instance & restored off MainWorldMap / teardown)
        static IntPtr _expandedVmPtr;
        static IntPtr _expandedPagePtr;
        static MapViewModel _expandedVmRef;
        static Rect _origMapRect, _origFullMapRect, _origWorldRect;
        static Rect _appliedMapRect;
        static bool _panBoundsExpanded;
        static string _panBoundsStrategy = "none";

        // Auto-focus when pressing M while standing on Classic Island (or auto-opening from a Map Node)
        static bool _autoCenterActive;
        static bool _autoCenterInitialApplied;
        static bool _autoCenterFocusWholeIsland;
        static float _autoCenterDeadline;
        static Vector2 _autoCenterLastAnchor;

        // Procedural UI sprites & font cache
        static Sprite _fallbackArtSprite;
        static Sprite _fogSouthSprite, _fogNorthSprite;
        static Sprite _nodeLockedSprite, _nodeUnlockedSprite, _nodePulseSprite;
        static Sprite _portalIconSprite, _biomeDotSprite, _pillBgSprite;
        static TMP_FontAsset _uiFont;

        // ------------------------------------------------------------------ Public API Contract (#75 / #76)

        public static bool IsNodeUnlocked(string nodeId)
        {
            EnsureUnlocksSynced();
            if (string.IsNullOrEmpty(nodeId)) return false;
            string norm = NormalizeNodeId(nodeId);
            if (!string.IsNullOrEmpty(_activeSaveKey) && _unlocksBySave.TryGetValue(_activeSaveKey, out var set) && set.Contains(norm))
                return true;
            foreach (var n in _nodes)
                if (string.Equals(n.Id, norm, StringComparison.OrdinalIgnoreCase))
                    return n.Unlocked;
            return false;
        }

        public static (string id, string nameRu, string nameEn, Vector3 pos, bool unlocked)[] GetNodes()
        {
            EnsureNodeDefinitionsLoaded();
            EnsureUnlocksSynced();
            var arr = new (string id, string nameRu, string nameEn, Vector3 pos, bool unlocked)[_nodes.Count];
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                Vector3 pos = Alive(n.Root) ? n.WorldPos : (ClassicIsland.IslandOrigin + n.LocalPos);
                arr[i] = (n.Id, n.NameRu, n.NameEn, pos, n.Unlocked);
            }
            return arr;
        }

        public static bool TryGetNodePosition(string nodeId, out Vector3 worldPos, out float yaw)
        {
            EnsureNodeDefinitionsLoaded();
            worldPos = ClassicIsland.IslandOrigin;
            yaw = 180f;
            string norm = NormalizeNodeId(nodeId);
            foreach (var n in _nodes)
            {
                if (!string.Equals(n.Id, norm, StringComparison.OrdinalIgnoreCase)) continue;
                if (Alive(n.Root))
                    worldPos = n.WorldPos;
                else if (ClassicIsland.Built && ClassicIsland.SampleIslandGround(n.LocalPos, out var hit, out _))
                    worldPos = hit;
                else
                    worldPos = ClassicIsland.IslandOrigin + n.LocalPos;
                yaw = n.Yaw;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Returns a valid JSON array string for ClassicIsland.GetDestinationsJson() -> "map_nodes": [...].
        /// Schema: [{"id":"node_south","nameRu":"...","nameEn":"...","x":...,"y":...,"z":...,"unlocked":bool,"sector":"south"}, ...]
        /// </summary>
        public static string GetNodesJsonFragment()
        {
            EnsureNodeDefinitionsLoaded();
            EnsureUnlocksSynced();
            var ic = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(512);
            sb.Append('[');
            for (int i = 0; i < _nodes.Count; i++)
            {
                if (i > 0) sb.Append(',');
                var n = _nodes[i];
                bool hasRoot = Alive(n.Root);
                Vector3 wp = hasRoot ? n.WorldPos : (ClassicIsland.IslandOrigin + n.LocalPos);
                if (!hasRoot && ClassicIsland.Built && ClassicIsland.SampleIslandGround(n.LocalPos, out var gh, out _))
                    wp = gh;
                sb.Append("{\"id\":\"").Append(JsonEsc(n.Id)).Append("\",");
                sb.Append("\"nameRu\":\"").Append(JsonEsc(n.NameRu)).Append("\",");
                sb.Append("\"nameEn\":\"").Append(JsonEsc(n.NameEn)).Append("\",");
                sb.Append("\"x\":").Append(wp.x.ToString("0.##", ic)).Append(',');
                sb.Append("\"y\":").Append(wp.y.ToString("0.##", ic)).Append(',');
                sb.Append("\"z\":").Append(wp.z.ToString("0.##", ic)).Append(',');
                sb.Append("\"unlocked\":").Append(n.Unlocked ? "true" : "false").Append(',');
                sb.Append("\"sector\":\"").Append(JsonEsc(n.Sector)).Append("\"}");
            }
            sb.Append(']');
            return sb.ToString();
        }

        public static void Build(Transform islandRoot)
        {
            ClearWorldNodes();
            EnsureNodeDefinitionsLoaded();
            EnsureUnlocksSynced(force: true);

            if (islandRoot == null) return;

            TryHarvestNativeNodeTemplate();

            _nodesContainer = new GameObject("MapNodes");
            _nodesContainer.layer = 0;
            _nodesContainer.transform.SetParent(islandRoot, false);

            int nativeCnt = 0;
            foreach (var node in _nodes)
            {
                BuildPhysicalNode(node, _nodesContainer.transform);
                if (node.UsingNativeVisual) nativeCnt++;
            }

            // Re-sync map overlay next time M is open
            DestroyMapOverlay();
            Log.Msg($"[island-map] built {_nodes.Count} Map Nodes (native={nativeCnt}, save='{_activeSaveKey}', unlocked={CountUnlocked()}/{_nodes.Count})");
        }

        public static void Clear()
        {
            RestorePanBounds();
            DestroyMapOverlay();
            ClearWorldNodes();
            foreach (var n in _nodes) n.Unlocked = false;
            try { ClassicIslandHud.SetNodePrompt(null); } catch { }
            _activeSaveKey = "";
            _unlockFileLoaded = false;
            _unlockFileIoFailed = false;
            _nextUnlockRetry = 0f;
            _nextSaveCheck = 0f;
            _activeMapUi = null;
            _mapUiCandidates.Clear();
            _interactActions.Clear();
            _nextInteractResolve = 0f;
            _pendingAutoOpenMapAt = -1f;
            _lastTopStackUi = IntPtr.Zero;
            _nextMapScan = 0f;
            _forceDiscoverUntil = 0f;
            _nextNativeProbe = 0f;
            _wasMapOpen = false;
            _autoCenterActive = false;
            _autoCenterInitialApplied = false;
            _autoCenterFocusWholeIsland = false;
            _autoCenterDeadline = 0f;
            _pendingFogRevealStart.Clear();
            _pendingFogRevealQueue.Clear();
            _uiFont = null;
            _nativeUnlockCue = null;
            _nativeInteractEvent = null;
        }

        /// <summary>
        /// Called every frame from ClassicIsland.Tick() — runs EVEN WHEN Time.timeScale == 0 so native M Map updates while paused!
        /// </summary>
        public static void Tick()
        {
            try
            {
                if (Time.unscaledTime >= _nextSaveCheck)
                {
                    _nextSaveCheck = Time.unscaledTime + 2.0f;
                    EnsureUnlocksSynced();
                }

                // 1. Native M Map (MapUI) injection, pan bounds, auto-focus & Fog-of-War (runs even when paused!)
                TickNativeMapUi();

                // 2. Physical Map Node interaction, animation & lazy native visual upgrade (gameplay only)
                if (!ClassicIsland.Built)
                {
                    ClassicIslandHud.SetNodePrompt(null);
                    return;
                }

                if (!Alive(_nativeTemplate))
                {
                    _nativeTemplate = null;
                    if (Time.unscaledTime >= _nextNativeProbe)
                    {
                        _nextNativeProbe = Time.unscaledTime + 3.5f;
                        if (TryHarvestNativeNodeTemplate())
                            TryUpgradePhysicalNodesToNative();
                    }
                }

                if (Time.timeScale > 0.001f)
                {
                    // Fire scheduled auto-open M map after the 0.65s Map Node unlock hologram crescendo!
                    if (_pendingAutoOpenMapAt > 0f)
                    {
                        if (_wasMapOpen)
                        {
                            _pendingAutoOpenMapAt = -1f;
                        }
                        else if (Time.time >= _pendingAutoOpenMapAt)
                        {
                            _pendingAutoOpenMapAt = -1f;
                            ClassicIslandHud.SetNodePrompt(null);
                            if (ClassicIsland.IsPlayerOnIsland() && !HasOpenModalUi())
                                OpenNativeMapCenteredOnIsland();
                        }
                    }

                    TickNodeInteraction();
                    AnimatePhysicalNodes();
                }
                else
                {
                    ClassicIslandHud.SetNodePrompt(null);
                }
            }
            catch (Exception e)
            {
                if (Diag.Enabled) Log.Warning("[island-map] Tick: " + e.Message);
            }
        }

        // ------------------------------------------------------------------ Manifest & Node Definitions

        static void EnsureNodeDefinitionsLoaded()
        {
            if (_nodesDefined && _nodes.Count > 0) return;
            _nodesDefined = true;
            _nodes.Clear();

            bool parsed = false;
            try
            {
                byte[] bytes = Res.Bytes("classic_island_manifest.json");
                if (bytes == null && Diag.Enabled)
                {
                    string ext = @"D:\SR2ModDev\_xfer\classic_island_manifest.json";
                    if (File.Exists(ext)) bytes = File.ReadAllBytes(ext);
                }
                if (bytes != null && bytes.Length > 16)
                {
                    using var doc = JsonDocument.Parse(bytes);
                    if (doc.RootElement.TryGetProperty("map_nodes", out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
                    {
                        int idx = 0;
                        foreach (var it in arr.EnumerateArray())
                        {
                            idx++;
                            string id = ReadStr(it, "id", idx == 1 ? "node_south" : "node_north");
                            string sector = ReadStr(it, "sector_half", "");
                            if (string.IsNullOrEmpty(sector))
                            {
                                if (it.TryGetProperty("sector", out var se) && se.ValueKind == JsonValueKind.String)
                                    sector = se.GetString() ?? "";
                            }
                            if (string.IsNullOrEmpty(sector))
                                sector = id.IndexOf("north", StringComparison.OrdinalIgnoreCase) >= 0 ? "north" : "south";
                            sector = sector.Trim().ToLowerInvariant();

                            Vector3 lp = ReadVec3(it, "pos", sector == "south" ? new Vector3(22f, 8.4f, -158f) : new Vector3(0f, 50.6f, 34f));
                            float yaw = ReadFlt(it, "yaw", ReadFlt(it, "yaw_deg", sector == "south" ? 215f : 180f));
                            string biome = ReadStr(it, "biome", sector == "south" ? "cove" : "mosaic");
                            string nameRu = ReadStr(it, "name_ru", sector == "south"
                                ? "Южный узел карты — Бухта и Долины"
                                : "Северный узел карты — Хрустальная Вершина");
                            string nameEn = ReadStr(it, "name_en", sector == "south"
                                ? "Southern Overlook Map Node"
                                : "Mosaic Summit Map Node");
                            float revR = ReadFlt(it, "reveal_radius_m", 265f);

                            _nodes.Add(new MapNodeState
                            {
                                Id = NormalizeNodeId(id),
                                Sector = sector,
                                Biome = biome,
                                NameRu = nameRu,
                                NameEn = nameEn,
                                LocalPos = lp,
                                Yaw = yaw,
                                RevealRadius = revR,
                            });
                        }
                        parsed = _nodes.Count > 0;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warning("[island-map] manifest map_nodes parse failed, using defaults: " + e.Message);
            }

            if (!parsed)
            {
                _nodes.Add(new MapNodeState
                {
                    Id = "node_south",
                    Sector = "south",
                    Biome = "cove",
                    NameRu = "Южный узел карты — Бухта и Долины",
                    NameEn = "Southern Overlook Map Node",
                    LocalPos = new Vector3(22f, 8.412f, -158f),
                    Yaw = 215f,
                    RevealRadius = 265f,
                });
                _nodes.Add(new MapNodeState
                {
                    Id = "node_north",
                    Sector = "north",
                    Biome = "mosaic",
                    NameRu = "Северный узел карты — Хрустальная Вершина",
                    NameEn = "Mosaic Summit Map Node",
                    LocalPos = new Vector3(0f, 50.635f, 34f),
                    Yaw = 180f,
                    RevealRadius = 265f,
                });
            }
        }

        static string NormalizeNodeId(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            if (s == "south" || s == "node_south" || s == "1") return "node_south";
            if (s == "north" || s == "node_north" || s == "2") return "node_north";
            return s;
        }

        static string ReadStr(JsonElement el, string prop, string def) =>
            el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
                ? (v.GetString() ?? def)
                : def;

        static float ReadFlt(JsonElement el, string prop, float def) =>
            el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number
                ? v.GetSingle()
                : def;

        static Vector3 ReadVec3(JsonElement el, string prop, Vector3 def)
        {
            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(prop, out var p)) return def;
            if (p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 3)
                return new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle());
            if (p.ValueKind == JsonValueKind.Object)
                return new Vector3(ReadFlt(p, "x", def.x), ReadFlt(p, "y", def.y), ReadFlt(p, "z", def.z));
            return def;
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

        // ------------------------------------------------------------------ Per-Save Unlock Persistence

        static string UnlocksFilePath => Path.Combine(Diag.Dir, UnlocksFileName);

        static string GetCurrentSaveKey()
        {
            try
            {
                // Co-op Guest uses a single dummy local save ("coop_join_game") for every friend's world;
                // isolate map-node unlocks by Lycoreia's per-host SessionKey so friend worlds never collide with solo saves!
                if (CoopCompat.IsCoopClient)
                {
                    string sk = CoopCompat.SessionKey;
                    return string.IsNullOrEmpty(sk) ? "" : SanitizeKey("coop_" + sk);
                }

                // Do not return a fallback key while on Main Menu or mid-transition before GameModel exists
                var sc = SceneContext.Instance;
                if (!U.Alive(sc) || sc.GameModel == null)
                    return "";

                var gc = GameContext.Instance;
                var asd = U.Alive(gc) ? gc.AutoSaveDirector : null;
                if (U.Alive(asd))
                {
                    try
                    {
                        string n = asd.CurrentSaveGameName();
                        string clean = SanitizeKey(n);
                        if (!string.IsNullOrEmpty(clean)) return clean;
                    }
                    catch { }
                    try
                    {
                        var meta = asd._currentGameMetadata;
                        if (meta != null && meta.HasValue && !string.IsNullOrWhiteSpace(meta.Value.GameName))
                        {
                            string clean = SanitizeKey(meta.Value.GameName);
                            if (!string.IsNullOrEmpty(clean)) return clean;
                        }
                    }
                    catch { }
                }
                return "";
            }
            catch { return ""; }
        }

        static string SanitizeKey(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (!char.IsControl(ch)) sb.Append(ch);
            }
            s = sb.ToString().Trim();
            if (s.EndsWith(".sav", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4).Trim();
            if (s.Length == 0) return "";
            return s.Length > 96 ? s.Substring(0, 96) : s;
        }

        static void EnsureUnlocksSynced(bool force = false)
        {
            bool reloaded = false;
            if (!_unlockFileLoaded && (force || Time.unscaledTime >= _nextUnlockRetry))
            {
                LoadUnlocksFile();
                reloaded = _unlockFileLoaded;
            }

            string key = GetCurrentSaveKey();
            if (string.IsNullOrEmpty(key))
            {
                if (!force && !reloaded && string.IsNullOrEmpty(_activeSaveKey)) return;
                _activeSaveKey = "";
                foreach (var n in _nodes)
                {
                    n.Unlocked = false;
                    ApplyNodeVisualState(n);
                }
                RefreshMapOverlayVisibility();
                return;
            }

            if (!force && !reloaded && string.Equals(key, _activeSaveKey, StringComparison.OrdinalIgnoreCase))
                return;

            _activeSaveKey = key;
            _unlocksBySave.TryGetValue(_activeSaveKey, out var unlockedSet);
            foreach (var n in _nodes)
            {
                bool shouldUnlock = unlockedSet != null && unlockedSet.Contains(n.Id);
                n.Unlocked = shouldUnlock;
                ApplyNodeVisualState(n);
            }
            RefreshMapOverlayVisibility();
        }

        static void LoadUnlocksFile()
        {
            string path = UnlocksFilePath;
            try
            {
                if (!File.Exists(path))
                {
                    _unlocksBySave.Clear();
                    _unlockFileLoaded = true;
                    _unlockFileIoFailed = false;
                    return;
                }
                string txt = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(txt))
                {
                    _unlocksBySave.Clear();
                    _unlockFileLoaded = true;
                    _unlockFileIoFailed = false;
                    return;
                }
                using var doc = JsonDocument.Parse(txt);
                int schemaVer = 0;
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("version", out var vEl) && vEl.ValueKind == JsonValueKind.Number)
                    vEl.TryGetInt32(out schemaVer);
                if (schemaVer < UnlocksSchemaVersion)
                {
                    Log?.Msg($"[island-map] ignoring legacy unlocks schema v{schemaVer} (expected v{UnlocksSchemaVersion}) — starting freshly locked (0/2)");
                    _unlocksBySave.Clear();
                    _unlockFileLoaded = true;
                    _unlockFileIoFailed = false;
                    return;
                }
                var parsed = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("saves", out var savesEl) && savesEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in savesEl.EnumerateObject())
                    {
                        string cleanKey = SanitizeKey(prop.Name);
                        if (string.IsNullOrEmpty(cleanKey) || prop.Value.ValueKind != JsonValueKind.Array) continue;
                        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var item in prop.Value.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String)
                            {
                                string nid = NormalizeNodeId(item.GetString());
                                if (!string.IsNullOrEmpty(nid)) set.Add(nid);
                            }
                        }
                        parsed[cleanKey] = set;
                    }
                }
                _unlocksBySave.Clear();
                foreach (var kv in parsed) _unlocksBySave[kv.Key] = kv.Value;
                _unlockFileLoaded = true;
                _unlockFileIoFailed = false;
            }
            catch (JsonException je)
            {
                Log?.Warning("[island-map] corrupt unlocks JSON, backing up to .corrupt and starting clean: " + je.Message);
                try { if (File.Exists(path)) File.Copy(path, path + ".corrupt", true); } catch { }
                _unlocksBySave.Clear();
                _unlockFileLoaded = true;
                _unlockFileIoFailed = false;
            }
            catch (Exception e)
            {
                // Transient IO lock / access error: do NOT mark loaded and do NOT overwrite disk with an empty dictionary!
                _unlockFileIoFailed = true;
                _unlockFileLoaded = false;
                _nextUnlockRetry = Time.unscaledTime + 2.0f;
                Log?.Warning("[island-map] failed to read unlocks JSON (will retry, preserving disk file): " + e.Message);
            }
        }

        static void SaveUnlocksFile()
        {
            if (string.IsNullOrEmpty(_activeSaveKey)) return;
            if (_unlockFileIoFailed)
            {
                Log?.Warning("[island-map] skipping unlocks JSON write because previous load hit an I/O error (preserving disk file)");
                return;
            }
            try
            {
                Directory.CreateDirectory(Diag.Dir);
                var sb = new StringBuilder(512);
                sb.Append("{\n  \"version\": ").Append(UnlocksSchemaVersion).Append(",\n  \"saves\": {\n");
                int sIdx = 0;
                foreach (var kv in _unlocksBySave)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                    if (sIdx++ > 0) sb.Append(",\n");
                    sb.Append("    \"").Append(JsonEsc(kv.Key)).Append("\": [");
                    int nIdx = 0;
                    foreach (var id in kv.Value)
                    {
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        if (nIdx++ > 0) sb.Append(", ");
                        sb.Append('"').Append(JsonEsc(id)).Append('"');
                    }
                    sb.Append(']');
                }
                sb.Append("\n  }\n}\n");

                string path = UnlocksFilePath;
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                try
                {
                    File.Move(tmp, path, true);
                }
                catch
                {
                    File.Copy(tmp, path, true);
                    try { File.Delete(tmp); } catch { }
                }
            }
            catch (Exception e)
            {
                Log?.Warning("[island-map] failed to save unlocks JSON: " + e.Message);
            }
        }

        static int CountUnlocked()
        {
            int c = 0;
            foreach (var n in _nodes) if (n.Unlocked) c++;
            return c;
        }

        // ------------------------------------------------------------------ Native SR2 nodeMapEntry Harvester

        static bool TryHarvestNativeNodeTemplate()
        {
            if (Alive(_nativeTemplate) && ClassicIslandProps.HasHealthyMaterials(_nativeTemplate))
                return true;
            if (Alive(_nativeTemplate)) { try { Object.Destroy(_nativeTemplate); } catch { } }
            _nativeTemplate = null;

            try
            {
                MapNodeActivator best = null;
                foreach (var act in Resources.FindObjectsOfTypeAll<MapNodeActivator>())
                {
                    if (!Alive(act) || !Alive(act.gameObject)) continue;
                    // Capture SR2's authentic Map Node unlock audio cue, Interact InputEvent, and Animator trigger hash!
                    if (!Alive(_nativeUnlockCue))
                    {
                        try { if (Alive(act._onZoneUnlockCue)) _nativeUnlockCue = act._onZoneUnlockCue; } catch { }
                    }
                    if (!Alive(_nativeInteractEvent))
                    {
                        try
                        {
                            var inter = act._interactable;
                            if (Alive(inter) && Alive(inter.interactionInput))
                                _nativeInteractEvent = inter.interactionInput;
                        }
                        catch { }
                    }
                    if (_nativeActivateParamHash == 0)
                    {
                        try { if (act._activateID != 0) _nativeActivateParamHash = act._activateID; } catch { }
                    }
                    if (act.gameObject.scene.IsValid())
                    {
                        best = act;
                        break;
                    }
                    if (best == null) best = act;
                }
                if (best == null) return false;

                if (!Alive(_nativeHolder))
                {
                    _nativeHolder = new GameObject("ClassicSlimes_MapNodeNativeHolder");
                    _nativeHolder.SetActive(false);
                    Object.DontDestroyOnLoad(_nativeHolder);
                    _nativeHolder.hideFlags = HideFlags.HideAndDontSave;
                }

                // Instantiate inside inactive holder so MapNodeActivator.Start / TechUIInteractable.Awake NEVER execute!
                var copy = Object.Instantiate(best.gameObject, _nativeHolder.transform);
                copy.name = "ClassicIsland_NativeMapNodeTpl";
                copy.transform.localPosition = Vector3.zero;
                copy.transform.localRotation = Quaternion.identity;
                copy.transform.localScale = Vector3.one;

                SanitizeNativeMapNode(copy);

                bool hasVisual = false;
                foreach (var mr in copy.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr == null || !mr.enabled) continue;
                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf != null && mf.sharedMesh != null) { hasVisual = true; break; }
                }
                if (!hasVisual || !ClassicIslandProps.HasHealthyMaterials(copy))
                {
                    Object.Destroy(copy);
                    return false;
                }

                _nativeTemplate = copy;
                Log.Msg($"[island-map] harvested healthy native SR2 nodeMapEntry template (cue={(_nativeUnlockCue != null ? _nativeUnlockCue.name : "fallback")})");
                return true;
            }
            catch (Exception e)
            {
                Log.Warning("[island-map] harvest native nodeMapEntry: " + e.Message);
                return false;
            }
        }

        static void SanitizeNativeMapNode(GameObject root)
        {
            if (root == null) return;
            // Remove placement blocker & interaction helper children (layer 26 GadgetPlacement, layer 23 EnvironmentInteraction, etc.)
            var allTr = root.GetComponentsInChildren<Transform>(true);
            for (int i = allTr.Length - 1; i >= 0; i--)
            {
                var tr = allTr[i];
                if (tr == null || tr == root.transform) continue;
                var go = tr.gameObject;
                string nl = (go.name ?? "").ToLowerInvariant();
                int layer = go.layer;
                if (layer == 26 || layer == 23 || layer == 6 || layer == 7
                    || nl.Contains("gadgetplacementblocker") || nl.Contains("blocker")
                    || nl.Contains("interaction") || nl.Contains("trigger"))
                {
                    try { Object.DestroyImmediate(go); } catch { }
                }
            }

            // Strip vanilla save/activator/UI scripts and legacy colliders; BuildPhysicalNode attaches a verified solid layer-0 CapsuleCollider.
            var comps = root.GetComponentsInChildren<Component>(true);
            for (int i = comps.Length - 1; i >= 0; i--)
            {
                var c = comps[i];
                if (c == null) continue;
                if (c.TryCast<Transform>() != null) continue;
                if (c.TryCast<MeshFilter>() != null) continue;
                if (c.TryCast<MeshRenderer>() != null) continue;
                if (c.TryCast<ParticleSystem>() != null) continue;
                if (c.TryCast<ParticleSystemRenderer>() != null) continue;
                if (c.TryCast<Light>() != null) continue;
                if (c.TryCast<Animator>() != null) continue;

                // Strip MapNodeActivator, TechUIInteractable, IdHandler, RegionMember, hologram helper scripts, etc. (keep Animator for unlock animation!)
                try { Object.DestroyImmediate(c); } catch { }
            }

            foreach (var tr in root.GetComponentsInChildren<Transform>(true))
                if (tr != null) tr.gameObject.layer = 0;
        }

        static void TryUpgradePhysicalNodesToNative()
        {
            if (!Alive(_nativeTemplate) || !Alive(_nodesContainer)) return;
            var p = U.Player;
            foreach (var node in _nodes)
            {
                if (node.UsingNativeVisual || !Alive(node.Root)) continue;
                // Don't pop-swap if Beatrix is standing right next to it
                if (p != null && Vector3.Distance(p.transform.position, node.WorldPos) < 25f) continue;
                DestroySingleNodeVisual(node);
                BuildPhysicalNode(node, _nodesContainer.transform);
            }
        }

        // ------------------------------------------------------------------ Physical Map Node Construction

        static void ClearWorldNodes()
        {
            foreach (var n in _nodes) DestroySingleNodeVisual(n);
            if (Alive(_nodesContainer)) { Object.Destroy(_nodesContainer); }
            _nodesContainer = null;
        }

        static void DestroySingleNodeVisual(MapNodeState n)
        {
            if (Alive(n.Root)) Object.Destroy(n.Root);
            n.Root = null;
            n.HoloRoot = null;
            n.RingA = null;
            n.RingB = null;
            n.BeaconBeam = null;
            n.GroundRing = null;
            n.PulseRing = null;
            n.PulseRingRenderer = null;
            n.HoloMat = null;
            n.BeaconMat = null;
            n.GroundRingMat = null;
            n.PulseMat = null;
            n.NativeActiveFx = null;
            n.NativeModelLight = null;
            n.NativeModelLightCenter = null;
            n.NativeAnimator = null;
            n.AccentLight = null;
            n.Sparkles = null;
            n.PulseStartTime = -99f;
            n.UsingNativeVisual = false;
        }

        static void BuildPhysicalNode(MapNodeState node, Transform parent)
        {
            Vector3 worldPos = ClassicIsland.IslandOrigin + node.LocalPos;
            bool centerHit = ClassicIsland.SampleIslandGround(node.LocalPos, out var hit, out _);
            if (centerHit) worldPos = hit;

            // Sample 8-point base footprint (cardinal ±0.58 m + diagonal ±0.42 m) and seat base below minCornerY
            // so zero corners float on sloped terrain (maxCornerGap <= 0.00 m).
            float minCornerY = worldPos.y;
            const float SampleR = 0.58f;
            const float SampleDiag = 0.42f;
            Vector3[] footprintOffsets =
            {
                new Vector3( SampleR, 0f,  0f), new Vector3(-SampleR, 0f,  0f),
                new Vector3( 0f, 0f,  SampleR), new Vector3( 0f, 0f, -SampleR),
                new Vector3( SampleDiag, 0f,  SampleDiag), new Vector3(-SampleDiag, 0f,  SampleDiag),
                new Vector3( SampleDiag, 0f, -SampleDiag), new Vector3(-SampleDiag, 0f, -SampleDiag),
            };
            for (int i = 0; i < footprintOffsets.Length; i++)
            {
                if (ClassicIsland.SampleIslandGround(node.LocalPos + footprintOffsets[i], out var ch, out _))
                {
                    if (!centerHit) { worldPos = new Vector3(worldPos.x, ch.y, worldPos.z); minCornerY = ch.y; centerHit = true; }
                    else if (ch.y < minCornerY) minCornerY = ch.y;
                }
            }
            worldPos.y = minCornerY - 0.08f;
            node.WorldPos = worldPos;

            var root = new GameObject("ClassicIsland_MapNode_" + node.Id);
            root.layer = 0;
            root.transform.SetParent(parent, false);
            root.transform.SetPositionAndRotation(worldPos, Quaternion.Euler(0f, node.Yaw, 0f));
            node.Root = root;

            bool builtNative = false;
            if (Alive(_nativeTemplate) && ClassicIslandProps.HasHealthyMaterials(_nativeTemplate))
            {
                try
                {
                    var nativeInst = Object.Instantiate(_nativeTemplate, root.transform);
                    nativeInst.name = "NativeMapNodeVisual";
                    nativeInst.transform.localPosition = Vector3.zero;
                    nativeInst.transform.localRotation = Quaternion.identity;
                    nativeInst.transform.localScale = Vector3.one;
                    nativeInst.SetActive(true);

                    // Measure actual visual pedestal base bottom so localMinY <= 0 (seated flush at minCornerY - 0.08 m with zero air gap)
                    float nativeMinY = MeasureSolidMeshLocalMinY(root.transform, nativeInst.transform);
                    if (float.IsFinite(nativeMinY) && nativeMinY > 0f)
                        nativeInst.transform.localPosition = new Vector3(0f, -nativeMinY, 0f);

                    node.HoloRoot = FindChildRecursive(nativeInst.transform, "MapHologram");
                    var activeFxTr = FindChildRecursive(nativeInst.transform, "Active FX");
                    node.NativeActiveFx = activeFxTr != null ? activeFxTr.gameObject : null;
                    var lightTr = FindChildRecursive(nativeInst.transform, "model_light");
                    node.NativeModelLight = lightTr != null ? lightTr.gameObject : null;
                    var centerTr = FindChildRecursive(nativeInst.transform, "model_light Center");
                    node.NativeModelLightCenter = centerTr != null ? centerTr.gameObject : null;
                    node.NativeAnimator = nativeInst.GetComponentInChildren<Animator>(true);

                    bool nativeHoloHasVisual = false;
                    if (node.HoloRoot != null)
                    {
                        var holoRends = node.HoloRoot.GetComponentsInChildren<Renderer>(true);
                        nativeHoloHasVisual = holoRends != null && holoRends.Length > 0;
                    }
                    if (nativeHoloHasVisual)
                    {
                        node.HoloBaseLocalPos = node.HoloRoot.localPosition;
                        node.HoloBaseScale = node.HoloRoot.localScale;
                    }
                    else
                    {
                        // MapHologram uses a stripped runtime emitter script -> mount our animated glowing astrolabe globe right atop model_journalDevice!
                        Vector3 globePos = node.HoloRoot != null
                            ? root.transform.InverseTransformPoint(node.HoloRoot.position) + new Vector3(0f, 0.42f, 0f)
                            : new Vector3(0f, 1.88f, 0f);
                        BuildHologramGlobeAttachment(node, root.transform, globePos, 0.64f);
                    }

                    node.UsingNativeVisual = true;
                    builtNative = true;
                }
                catch (Exception e)
                {
                    Log.Warning($"[island-map] native node clone failed for {node.Id}: {e.Message}");
                }
            }

            if (!builtNative)
            {
                BuildSculptedStoneAstroNode(node, root.transform);
            }

            // Guarantee an active, enabled, non-trigger layer-0 solid collider on every MapNode pedestal (does not block [E] XZ proximity prompt)
            EnsureSolidMapNodeCollider(root);

            // Shared dramatic visuals: sky beacon beam (visible while locked), expanding unlock pulse ring, point light & sparkles
            AttachSharedNodeEffects(node, root.transform);
            ApplyNodeVisualState(node);
        }

        static float MeasureSolidMeshLocalMinY(Transform rootTr, Transform visualTr)
        {
            float minY = float.PositiveInfinity;
            try
            {
                var rootInv = rootTr.worldToLocalMatrix;
                var mfs = visualTr.GetComponentsInChildren<MeshFilter>(true);
                if (mfs == null) return 0f;
                for (int i = 0; i < mfs.Length; i++)
                {
                    var mf = mfs[i];
                    if (!Alive(mf)) continue;
                    var mr = mf.GetComponent<MeshRenderer>();
                    if (!Alive(mr) || !mr.enabled) continue;
                    var sm = mf.sharedMesh;
                    if (!Alive(sm) || sm.vertexCount == 0) continue;
                    string nl = (mf.gameObject.name ?? "").ToLowerInvariant();
                    if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3")
                        || nl.Contains("shadow") || nl.Contains("vortex") || nl.Contains("spark")
                        || nl.Contains("particle") || nl.Contains("holo") || nl.Contains("orbit")
                        || nl.Contains("beam") || nl.Contains("pulse") || nl.Contains("beacon")
                        || nl.Contains("shimmer") || nl.Contains("burst") || nl.Contains("glow")
                        || nl.Contains("cone") || nl.Contains("ring"))
                        continue;

                    Matrix4x4 toRoot = rootInv * mf.transform.localToWorldMatrix;
                    var b = sm.bounds;
                    for (int c = 0; c < 8; c++)
                    {
                        var pt = b.center + Vector3.Scale(b.extents, new Vector3(
                            (c & 1) == 0 ? -1f : 1f,
                            (c & 2) == 0 ? -1f : 1f,
                            (c & 4) == 0 ? -1f : 1f));
                        float ly = toRoot.MultiplyPoint3x4(pt).y;
                        if (ly < minY) minY = ly;
                    }
                }
            }
            catch { }
            return float.IsFinite(minY) ? minY : 0f;
        }

        static void EnsureSolidMapNodeCollider(GameObject root)
        {
            if (!Alive(root)) return;
            root.layer = 0;
            bool hasLiveSolid = false;
            try
            {
                var cols = root.GetComponentsInChildren<Collider>(true);
                if (cols != null)
                {
                    var rootTr = root.transform;
                    for (int i = 0; i < cols.Length; i++)
                    {
                        var c = cols[i];
                        if (!Alive(c) || !c.enabled || c.isTrigger) continue;
                        bool active = true;
                        for (var cur = c.transform; cur != null && cur != rootTr; cur = cur.parent)
                        {
                            if (!cur.gameObject.activeSelf) { active = false; break; }
                        }
                        if (!active) continue;
                        var mc = c.TryCast<MeshCollider>();
                        if (mc != null && (!Alive(mc.sharedMesh) || mc.sharedMesh.vertexCount == 0)) continue;
                        c.gameObject.layer = 0;
                        hasLiveSolid = true;
                    }
                }
            }
            catch { }

            if (!hasLiveSolid)
            {
                var cap = root.AddComponent<CapsuleCollider>();
                cap.center = new Vector3(0f, 0.90f, 0f);
                cap.radius = 0.55f;
                cap.height = 1.80f;
                cap.isTrigger = false;
                cap.enabled = true;
            }
        }

        static Transform FindChildRecursive(Transform root, string exactName)
        {
            if (root == null) return null;
            for (int i = 0; i < root.childCount; i++)
            {
                var c = root.GetChild(i);
                if (string.Equals(c.name, exactName, StringComparison.OrdinalIgnoreCase)) return c;
                var found = FindChildRecursive(c, exactName);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>
        /// Sculpted SR2-style Ancient Ruins Stone Pedestal + Glowing Cyan Holographic Astrolabe Globe (0 cubes!).
        /// Used whenever native zoneFields nodeMapEntry hasn't streamed into memory yet.
        /// </summary>
        static void BuildSculptedStoneAstroNode(MapNodeState node, Transform parent)
        {
            var stoneMat = ClassicIslandProps.PortalStoneMaterial();
            var collarMat = GetEmitterCollarMaterial();

            // 1. Chamfered 12-sided sculpted ancient stone pedestal with -0.55m recessed subterranean footing
            var pedGo = new GameObject("StonePedestal");
            pedGo.layer = 0;
            pedGo.transform.SetParent(parent, false);
            pedGo.AddComponent<MeshFilter>().sharedMesh = GetPedestalMesh();
            var pmr = pedGo.AddComponent<MeshRenderer>();
            if (stoneMat != null) pmr.sharedMaterial = stoneMat;
            pmr.shadowCastingMode = ShadowCastingMode.On;
            pmr.receiveShadows = true;

            var cap = parent.gameObject.AddComponent<CapsuleCollider>();
            cap.center = new Vector3(0f, 1.0f, 0f);
            cap.radius = 0.85f;
            cap.height = 2.0f;
            cap.isTrigger = false;

            // 2. Three angled carved monolith stone buttresses framing the pedestal base
            var monoMesh = Res.Mesh("island_ruin_monolith");
            if (monoMesh != null && stoneMat != null)
            {
                for (int k = 0; k < 3; k++)
                {
                    float ang = k * 120f + 30f;
                    float rad = ang * Mathf.Deg2Rad;
                    var bgo = new GameObject("StoneButtress_" + k);
                    bgo.layer = 0;
                    bgo.transform.SetParent(parent, false);
                    bgo.transform.localPosition = new Vector3(Mathf.Sin(rad) * 0.72f, -0.18f, Mathf.Cos(rad) * 0.72f);
                    bgo.transform.localRotation = Quaternion.Euler(12f, ang, 0f);
                    bgo.transform.localScale = new Vector3(0.32f, 0.28f, 0.32f);
                    bgo.AddComponent<MeshFilter>().sharedMesh = monoMesh;
                    var bmr = bgo.AddComponent<MeshRenderer>();
                    bmr.sharedMaterial = stoneMat;
                    bmr.shadowCastingMode = ShadowCastingMode.On;
                    bmr.receiveShadows = true;
                }
            }

            // 3. Glowing teal metallic emitter collar torus atop the pedestal dish
            var collarGo = new GameObject("EmitterCollar");
            collarGo.layer = 0;
            collarGo.transform.SetParent(parent, false);
            collarGo.transform.localPosition = new Vector3(0f, 1.40f, 0f);
            collarGo.AddComponent<MeshFilter>().sharedMesh = GetCollarRingMesh();
            var cmr = collarGo.AddComponent<MeshRenderer>();
            if (collarMat != null) cmr.sharedMaterial = collarMat;
            cmr.shadowCastingMode = ShadowCastingMode.On;
            cmr.receiveShadows = true;

            // 4. Floating rotating cyan holographic globe + counter-rotating astrolabe rings
            BuildHologramGlobeAttachment(node, parent, new Vector3(0f, 2.38f, 0f), 1.0f);
        }

        static void BuildHologramGlobeAttachment(MapNodeState node, Transform parent, Vector3 localPos, float scale)
        {
            var holoRoot = new GameObject("HoloAstrolabe").transform;
            holoRoot.gameObject.layer = 0;
            holoRoot.SetParent(parent, false);
            holoRoot.localPosition = localPos;
            holoRoot.localScale = Vector3.one * scale;
            node.HoloRoot = holoRoot;
            node.HoloBaseLocalPos = localPos;
            node.HoloBaseScale = Vector3.one * scale;

            node.HoloMat = CreateNodeHologramMaterial("IslandMapHolo_" + node.Id);

            // Outer translucent scanline sphere
            var globeMesh = Res.Mesh("sf_sphere_lowpoly");
            if (globeMesh == null) globeMesh = Gfx.SphereMesh;
            var globeGo = new GameObject("HoloGlobe");
            globeGo.layer = 0;
            globeGo.transform.SetParent(holoRoot, false);
            globeGo.transform.localScale = Vector3.one * 0.92f;
            globeGo.AddComponent<MeshFilter>().sharedMesh = globeMesh;
            var gmr = globeGo.AddComponent<MeshRenderer>();
            if (node.HoloMat != null) gmr.sharedMaterial = node.HoloMat;
            gmr.shadowCastingMode = ShadowCastingMode.Off;
            gmr.receiveShadows = false;

            // Inner glowing core sphere
            var coreGo = new GameObject("HoloCore");
            coreGo.layer = 0;
            coreGo.transform.SetParent(holoRoot, false);
            coreGo.transform.localScale = Vector3.one * 0.42f;
            coreGo.AddComponent<MeshFilter>().sharedMesh = Gfx.SphereMesh;
            var cmr = coreGo.AddComponent<MeshRenderer>();
            if (node.HoloMat != null) cmr.sharedMaterial = node.HoloMat;
            cmr.shadowCastingMode = ShadowCastingMode.Off;
            cmr.receiveShadows = false;

            // Two tilted counter-rotating holographic astrolabe orbital rings
            var rA = new GameObject("AstrolabeRingA").transform;
            rA.gameObject.layer = 0;
            rA.SetParent(holoRoot, false);
            rA.localRotation = Quaternion.Euler(26f, 0f, 18f);
            rA.gameObject.AddComponent<MeshFilter>().sharedMesh = GetOrbitRingAMesh();
            var rAmr = rA.gameObject.AddComponent<MeshRenderer>();
            if (node.HoloMat != null) rAmr.sharedMaterial = node.HoloMat;
            rAmr.shadowCastingMode = ShadowCastingMode.Off;
            rAmr.receiveShadows = false;
            node.RingA = rA;

            var rB = new GameObject("AstrolabeRingB").transform;
            rB.gameObject.layer = 0;
            rB.SetParent(holoRoot, false);
            rB.localRotation = Quaternion.Euler(-34f, 45f, -24f);
            rB.gameObject.AddComponent<MeshFilter>().sharedMesh = GetOrbitRingBMesh();
            var rBmr = rB.gameObject.AddComponent<MeshRenderer>();
            if (node.HoloMat != null) rBmr.sharedMaterial = node.HoloMat;
            rBmr.shadowCastingMode = ShadowCastingMode.Off;
            rBmr.receiveShadows = false;
            node.RingB = rB;
        }

        static void AttachSharedNodeEffects(MapNodeState node, Transform parent)
        {
            // 1. Subtle cyan vertical sky beacon beam (visible while locked so players spot the node across valleys!)
            node.BeaconMat = CreateNodeBeaconMaterial("IslandMapBeacon_" + node.Id);
            if (node.BeaconMat != null)
            {
                var beamGo = new GameObject("MapNodeSkyBeacon");
                beamGo.layer = 0;
                beamGo.transform.SetParent(parent, false);
                beamGo.transform.localPosition = new Vector3(0f, 1.55f, 0f);
                beamGo.AddComponent<MeshFilter>().sharedMesh = GetBeaconBeamMesh();
                var bmr = beamGo.AddComponent<MeshRenderer>();
                bmr.sharedMaterial = node.BeaconMat;
                bmr.shadowCastingMode = ShadowCastingMode.Off;
                bmr.receiveShadows = false;
                node.BeaconBeam = beamGo.transform;
            }

            // 1b. Subtle ground-hugging holographic locator ring around unactivated Map Nodes (easy to spot while exploring!)
            node.GroundRingMat = CreateNodeGroundRingMaterial("IslandMapGroundRing_" + node.Id);
            if (node.GroundRingMat != null)
            {
                var grGo = new GameObject("MapNodeGroundHoloRing");
                grGo.layer = 0;
                grGo.transform.SetParent(parent, false);
                grGo.transform.localPosition = new Vector3(0f, 0.085f, 0f);
                grGo.AddComponent<MeshFilter>().sharedMesh = GetGroundRingMesh();
                var gmr = grGo.AddComponent<MeshRenderer>();
                gmr.sharedMaterial = node.GroundRingMat;
                gmr.shadowCastingMode = ShadowCastingMode.Off;
                gmr.receiveShadows = false;
                node.GroundRing = grGo.transform;
            }

            // 2. Expanding hologram shockwave ring played on [E] unlock
            node.PulseMat = CreateNodeHologramMaterial("IslandMapPulse_" + node.Id);
            if (node.PulseMat != null)
            {
                var pulseGo = new GameObject("UnlockShockwaveRing");
                pulseGo.layer = 0;
                pulseGo.transform.SetParent(parent, false);
                pulseGo.transform.localPosition = new Vector3(0f, 1.65f, 0f);
                pulseGo.AddComponent<MeshFilter>().sharedMesh = GetPulseRingMesh();
                var pmr = pulseGo.AddComponent<MeshRenderer>();
                pmr.sharedMaterial = node.PulseMat;
                pmr.shadowCastingMode = ShadowCastingMode.Off;
                pmr.receiveShadows = false;
                pulseGo.SetActive(false);
                node.PulseRing = pulseGo.transform;
                node.PulseRingRenderer = pmr;
            }

            // 3. HDRP point light for atmospheric visibility day & night
            try
            {
                var lgo = new GameObject("MapNodeLight");
                lgo.transform.SetParent(parent, false);
                lgo.transform.localPosition = new Vector3(0f, 2.35f, 0f);
                var lt = lgo.AddComponent<Light>();
                lt.type = LightType.Point;
                lt.range = 16f;
                lt.intensity = 1550f;
                lt.color = new Color(0.24f, 0.88f, 1.00f, 1f);
                lt.shadows = LightShadows.None;
                node.AccentLight = lt;
            }
            catch { }

            // 4. Floating holographic sparkle motes
            try
            {
                string sparkKey = "IslandMapNodeSpark_" + node.Id;
                if (!Visuals.Mats.TryGetValue(sparkKey, out var sparkMat) || !U.Alive(sparkMat))
                {
                    sparkMat = Mat.Clone(sparkKey, "Gold Slime Sparkle");
                    if (sparkMat != null)
                    {
                        sparkMat.Col("_TintColor", new Color(0.32f, 0.94f, 1.00f, 0.88f));
                        Visuals.Mats[sparkKey] = Mat.Track(sparkMat);
                    }
                }
                if (sparkMat != null)
                {
                    node.Sparkles = Gfx.Sparkles("MapNodeSparkles", parent, new Vector3(0f, 2.25f, 0f), sparkMat,
                        new Color(0.26f, 0.92f, 1.00f, 1f), new Color(0.70f, 1.00f, 0.95f, 1f),
                        11f, 2.1f, 0.06f, 0.17f, 1.35f, 32, 0.25f);
                }
            }
            catch { }
        }

        static void ApplyNodeVisualState(MapNodeState node)
        {
            if (node == null || !Alive(node.Root)) return;
            bool unlocked = node.Unlocked;

            if (node.UsingNativeVisual)
            {
                if (Alive(node.NativeActiveFx)) node.NativeActiveFx.SetActive(true);
                if (Alive(node.NativeModelLight)) node.NativeModelLight.SetActive(unlocked);
                if (Alive(node.NativeModelLightCenter)) node.NativeModelLightCenter.SetActive(true);
                if (Alive(node.HoloRoot))
                {
                    // Keep hologram visible in both states; compact/calm once unlocked
                    node.HoloRoot.gameObject.SetActive(true);
                    node.HoloRoot.localScale = node.HoloBaseScale * (unlocked ? 0.78f : 1.05f);
                }
            }

            if (Alive(node.BeaconBeam))
                node.BeaconBeam.gameObject.SetActive(!unlocked);
            if (Alive(node.GroundRing))
                node.GroundRing.gameObject.SetActive(!unlocked);

            if (Alive(node.HoloMat))
            {
                node.HoloMat.Col("_UnlitColor", unlocked
                    ? new Color(0.55f, 1.75f, 1.35f, 0.92f)
                    : new Color(0.25f, 1.48f, 1.98f, 0.94f));
            }

            if (Alive(node.AccentLight))
            {
                node.AccentLight.color = unlocked
                    ? new Color(0.45f, 0.98f, 0.84f, 1f)
                    : new Color(0.24f, 0.86f, 1.00f, 1f);
                node.AccentLight.intensity = unlocked ? 1250f : 1650f;
            }
        }

        // ------------------------------------------------------------------ Interactive Unlock ([E]) & Animations

        static void TickNodeInteraction()
        {
            var player = U.Player;
            if (player == null || _nodes.Count == 0 || !ClassicIsland.IsPlayerOnIsland())
            {
                ClassicIslandHud.SetNodePrompt(null);
                return;
            }

            // Do not intercept Interact while native M map, pause menu, Slimepedia, or Creator Toolkit menu is open
            // (explicitly allows HudUI on UIDirector's stack during normal gameplay!).
            if (HasOpenModalUi())
            {
                ClassicIslandHud.SetNodePrompt(null);
                return;
            }

            // While the 0.65s unlock crescendo is playing before auto-opening the map, hide prompt cleanly
            if (_pendingAutoOpenMapAt > 0f)
            {
                ClassicIslandHud.SetNodePrompt(null);
                return;
            }

            Vector3 pPos = player.transform.position;
            MapNodeState nearest = null;
            float bestXz = float.MaxValue;
            foreach (var n in _nodes)
            {
                if (!Alive(n.Root)) continue;
                float dy = Mathf.Abs(pPos.y - n.WorldPos.y);
                if (dy > InteractMaxVertical) continue;
                float dx = pPos.x - n.WorldPos.x;
                float dz = pPos.z - n.WorldPos.z;
                float xz = Mathf.Sqrt(dx * dx + dz * dz);
                if (xz < bestXz) { bestXz = xz; nearest = n; }
            }

            if (nearest == null)
            {
                ClassicIslandHud.SetNodePrompt(null);
                return;
            }

            if (!nearest.Unlocked && bestXz <= InteractRadiusXZ)
            {
                ClassicIslandHud.SetNodePrompt(ClassicIsland.IsRussian()
                    ? $"[E] Активировать узел карты — {nearest.NameRu}"
                    : $"[E] Activate Map Node — {nearest.NameEn}");

                if (WasInteractPressedThisFrame())
                    UnlockNode(nearest, playEffects: true, autoOpenMap: true);
            }
            else if (nearest.Unlocked && bestXz <= UnlockedInteractRadiusXZ)
            {
                int cnt = CountUnlocked();
                int tot = Math.Max(1, _nodes.Count);
                ClassicIslandHud.SetNodePrompt(ClassicIsland.IsRussian()
                    ? $"[E] Открыть карту Острова Классики ({cnt}/{tot})"
                    : $"[E] Open Classic Island Map ({cnt}/{tot})");

                if (WasInteractPressedThisFrame())
                {
                    nearest.PulseStartTime = Time.time;
                    PlaySoftChime(nearest.WorldPos + Vector3.up * 2.0f);
                    ClassicIslandHud.SetNodePrompt(null);
                    OpenNativeMapCenteredOnIsland();
                }
            }
            else
            {
                ClassicIslandHud.SetNodePrompt(null);
            }
        }

        static bool HasOpenModalUi()
        {
            if (_wasMapOpen) return true;
            // Lycoreia keeps Time.timeScale == 1 in co-op while Chat/Menu/Wheel is open
            if (CoopCompat.IsOverlayOrTypingOpen) return true;
            // Unlocked visible cursor means a mod menu (e.g. Creator Toolkit), pause overlay, or dialog owns input
            try
            {
                if (Cursor.lockState != CursorLockMode.Locked && Cursor.visible)
                    return true;
            }
            catch { }
            try
            {
                var gc = GameContext.Instance;
                var uid = gc != null ? gc.UIDirector : null;
                var top = uid != null ? uid.TopStackableUI : null;
                if (ReferenceEquals(top, null) || top.WasCollected) return false;
                // HudUI is ALWAYS at the bottom of SR2's UIDirector stack during normal gameplay — NEVER block [E]!
                if (top.TryCast<HudUI>() != null) return false;
                var fake = top.TryCast<UIDisplayManager.FakeStackable>();
                if (fake != null) return fake.IsFocused;
                var legacy = top.TryCast<BaseUI>();
                if (legacy != null) return legacy.gameObject.activeInHierarchy && legacy._closeInput != null;
                return false;
            }
            catch { return false; }
        }

        static void ResolveInteractActions()
        {
            float now = Time.unscaledTime;
            if (_interactActions.Count > 0 && now < _nextInteractResolve) return;
            _nextInteractResolve = now + 5.0f;
            _interactActions.Clear();

            var seen = new HashSet<IntPtr>();
            void AddAction(InputAction act)
            {
                if (ReferenceEquals(act, null) || act.WasCollected) return;
                IntPtr ptr = act.Pointer;
                if (ptr != IntPtr.Zero && seen.Add(ptr))
                    _interactActions.Add(act);
            }

            try
            {
                var gc = GameContext.Instance;
                var idir = U.Alive(gc) ? gc.InputDirector : null;
                if (!U.Alive(idir)) return;

                var ctrl = idir.InputActionController;
                if (ctrl != null)
                {
                    InputEvent ev = _nativeInteractEvent;
                    if (!U.Alive(ev))
                    {
                        try
                        {
                            if (ctrl.TryFindEvent("Interact", out var found) && U.Alive(found))
                                ev = found;
                        }
                        catch { }
                    }
                    if (U.Alive(ev))
                    {
                        try
                        {
                            var tmp = new Il2CppSystem.Collections.Generic.List<InputAction>();
                            ctrl.GetInputActionFromEvent(ev, tmp);
                            for (int i = 0; i < tmp.Count; i++)
                                AddAction(tmp[i]);
                        }
                        catch { }
                    }
                }

                var asset = idir._inputActions;
                if (asset != null)
                {
                    try { AddAction(asset.FindAction("Interact", false)); } catch { }
                }
            }
            catch { }
        }

        static bool WasInteractPressedThisFrame()
        {
            if (CoopCompat.IsOverlayOrTypingOpen) return false;
            try
            {
                var gc = GameContext.Instance;
                var idir = U.Alive(gc) ? gc.InputDirector : null;
                var mainMap = U.Alive(idir) ? idir._mainGame.Map : null;
                if (!ReferenceEquals(mainMap, null) && !mainMap.WasCollected && !mainMap.enabled)
                    return false;
            }
            catch { }

            ResolveInteractActions();
            for (int i = 0; i < _interactActions.Count; i++)
            {
                var act = _interactActions[i];
                if (ReferenceEquals(act, null) || act.WasCollected) continue;
                try
                {
                    if (act.enabled && act.WasPressedThisFrame())
                        return true;
                }
                catch { }
            }
            try
            {
                var kb = Keyboard.current;
                if (kb != null && kb.eKey != null && kb.eKey.wasPressedThisFrame)
                    return true;
            }
            catch { }
            try
            {
                var gp = Gamepad.current;
                if (gp != null && gp.buttonWest != null && gp.buttonWest.wasPressedThisFrame)
                    return true;
            }
            catch { }
            try
            {
                if (Input.GetKeyDown(KeyCode.E))
                    return true;
            }
            catch { }
            return false;
        }

        static void TriggerNativeNodeAnimator(MapNodeState node)
        {
            if (node == null || !U.Alive(node.NativeAnimator)) return;
            try
            {
                var anim = node.NativeAnimator;
                if (!anim.isActiveAndEnabled) return;
                var parms = anim.parameters;
                if (parms == null || parms.Length == 0) return;

                if (_nativeActivateParamHash != 0)
                {
                    for (int i = 0; i < parms.Length; i++)
                    {
                        var p = parms[i];
                        if (p == null || p.nameHash != _nativeActivateParamHash) continue;
                        if (p.type == AnimatorControllerParameterType.Trigger) { anim.SetTrigger(_nativeActivateParamHash); return; }
                        if (p.type == AnimatorControllerParameterType.Bool) { anim.SetBool(_nativeActivateParamHash, true); return; }
                    }
                }

                for (int i = 0; i < parms.Length; i++)
                {
                    var p = parms[i];
                    if (p == null) continue;
                    string pn = (p.name ?? "").ToLowerInvariant();
                    if (!pn.Contains("activ") && !pn.Contains("open") && !pn.Contains("reveal") && !pn.Contains("play")) continue;
                    if (p.type == AnimatorControllerParameterType.Trigger) { anim.SetTrigger(p.nameHash); return; }
                    if (p.type == AnimatorControllerParameterType.Bool) { anim.SetBool(p.nameHash, true); return; }
                }
            }
            catch { }
        }

        static bool OpenNativeMapCenteredOnIsland()
        {
            _forceDiscoverUntil = Time.unscaledTime + 4.5f;
            _nextMapScan = 0f;
            _autoCenterFocusWholeIsland = true;
            _autoCenterActive = true;
            _autoCenterInitialApplied = false;
            _autoCenterDeadline = Time.unscaledTime + 0.65f;
            try
            {
                var root = Object.FindObjectOfType<MapUIRoot>();
                if (root != null) { root.OpenMap(); return true; }
                var sc = SceneContext.Instance;
                var md = sc != null ? sc.MapDirector : null;
                if (md != null) { md.OpenMap(); return true; }
            }
            catch (Exception e)
            {
                Log.Warning("[island-map] OpenNativeMapCenteredOnIsland: " + e.Message);
            }
            return false;
        }

        static bool UnlockNode(MapNodeState node, bool playEffects, bool autoOpenMap = false)
        {
            if (node == null) return false;
            EnsureUnlocksSynced();

            bool newlyUnlocked = !node.Unlocked;
            node.Unlocked = true;
            if (!string.IsNullOrEmpty(_activeSaveKey))
            {
                if (!_unlocksBySave.TryGetValue(_activeSaveKey, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    _unlocksBySave[_activeSaveKey] = set;
                }
                set.Add(node.Id);
                SaveUnlocksFile();
            }

            ApplyNodeVisualState(node);

            if (playEffects)
            {
                try
                {
                    TriggerNativeNodeAnimator(node);
                    node.PulseStartTime = Time.time;
                    if (Alive(node.PulseRing))
                    {
                        node.PulseRing.gameObject.SetActive(true);
                        node.PulseRing.localScale = Vector3.one * 0.7f;
                    }

                    Vector3 fxPos = node.WorldPos + Vector3.up * 2.15f;
                    Fx.Play("FX Slime Spawn", fxPos, 1.35f);
                    Fx.Play("FX Stars", fxPos + Vector3.up * 0.35f, 1.30f);
                    Fx.Play("FX CrystalSpawnLarge", node.WorldPos + Vector3.up * 1.4f, 0.90f);
                    PlayUnlockChime(fxPos);

                    int cnt = CountUnlocked();
                    int tot = Math.Max(1, _nodes.Count);
                    bool ru = ClassicIsland.IsRussian();
                    string title = cnt >= tot
                        ? (ru ? "Остров Классики полностью открыт!" : "Classic Island Fully Charted!")
                        : (ru ? "Узел карты активирован!" : "Map Node Activated!");
                    string sub = cnt >= tot
                        ? (ru ? "Все узлы активированы — откройте карту (M)" : "All Map Nodes activated — open Map (M)")
                        : (ru
                            ? $"{(node.Sector == "south" ? "Южный сектор" : "Северный сектор")} Острова Классики открыт на карте (M) ({cnt}/{tot})"
                            : $"{(node.Sector == "south" ? "Southern sector" : "Northern sector")} of Classic Island revealed on Map (M) ({cnt}/{tot})");
                    ClassicIslandHud.ShowToast(title, sub, new Color(0.28f, 0.95f, 0.88f, 1f), 4.2f);
                }
                catch (Exception e)
                {
                    if (Diag.Enabled) Log?.Warning("[island-map] UnlockNode FX: " + e.Message);
                }
            }

            if (newlyUnlocked)
            {
                // Queue smooth fog-of-war cloud-parting dissolve for the next time M opens (or right away if already open!)
                if (_wasMapOpen)
                {
                    _pendingFogRevealQueue.Remove(node.Sector);
                    _pendingFogRevealStart[node.Sector] = Time.unscaledTime + FogRevealHoldDelay;
                }
                else
                {
                    _pendingFogRevealQueue.Add(node.Sector);
                }

                // Authentic vanilla SR2 Map Node experience: short 0.65s hologram crescendo, then auto-open M map to part the clouds live!
                if (autoOpenMap && !_wasMapOpen)
                    _pendingAutoOpenMapAt = Time.time + AutoOpenMapDelay;
            }

            RefreshMapOverlayVisibility();
            Log.Msg($"[island-map] unlocked '{node.Id}' (sector={node.Sector}, autoOpen={autoOpenMap && newlyUnlocked}, save='{_activeSaveKey}', total={CountUnlocked()}/{_nodes.Count})");
            return true;
        }

        static void PlaySoftChime(Vector3 pos)
        {
            try
            {
                foreach (var cueName in new[] { "UIOpen2", "MapOpen", "TamingBellActivate", "UIOpen" })
                {
                    foreach (var c in Resources.FindObjectsOfTypeAll<SECTR_AudioCue>())
                    {
                        if (c != null && string.Equals(c.name, cueName, StringComparison.OrdinalIgnoreCase))
                        {
                            Snd.Play(c, pos);
                            return;
                        }
                    }
                }
                if (Alive(_nativeUnlockCue))
                    Snd.Play(_nativeUnlockCue, pos);
            }
            catch { }
        }

        static void PlayUnlockChime(Vector3 pos)
        {
            try
            {
                if (Alive(_nativeUnlockCue))
                {
                    Snd.Play(_nativeUnlockCue, pos);
                    return;
                }
                foreach (var cueName in new[] { "PurchaseRanchTechUpgrade", "SiloReward", "TamingBellActivate", "UIOpen2" })
                {
                    foreach (var c in Resources.FindObjectsOfTypeAll<SECTR_AudioCue>())
                    {
                        if (c != null && string.Equals(c.name, cueName, StringComparison.OrdinalIgnoreCase))
                        {
                            Snd.Play(c, pos);
                            return;
                        }
                    }
                }
                if (ClassicIsland.CuePortalWarp != null)
                    Snd.Play(ClassicIsland.CuePortalWarp, pos);
            }
            catch { }
        }

        static void AnimatePhysicalNodes()
        {
            if (_nodes.Count == 0 || !ClassicIsland.IsPlayerOnIsland()) return;
            float t = Time.time;
            float dt = Time.deltaTime;

            foreach (var n in _nodes)
            {
                if (!Alive(n.Root)) continue;

                // Hologram globe hover, spin & scanline scroll
                if (Alive(n.HoloRoot))
                {
                    float pulseAge = t - n.PulseStartTime;
                    bool pulsing = pulseAge >= 0f && pulseAge < PulseDuration;
                    float spinSpeed = pulsing ? 220f : (n.Unlocked ? 18f : 38f);

                    float bob = Mathf.Sin(t * (n.Unlocked ? 1.5f : 2.3f) + (n.Sector == "south" ? 0f : 1.7f)) * (n.Unlocked ? 0.055f : 0.095f);
                    n.HoloRoot.localPosition = n.HoloBaseLocalPos + new Vector3(0f, bob, 0f);
                    n.HoloRoot.Rotate(Vector3.up, spinSpeed * dt, Space.Self);

                    if (Alive(n.RingA)) n.RingA.Rotate(new Vector3(0f, 44f, 18f) * (pulsing ? 3.2f : 1f) * dt, Space.Self);
                    if (Alive(n.RingB)) n.RingB.Rotate(new Vector3(22f, -58f, 0f) * (pulsing ? 3.2f : 1f) * dt, Space.Self);

                    if (Alive(n.HoloMat) && n.HoloMat.HasProperty("_UnlitColorMap"))
                        n.HoloMat.SetTextureOffset("_UnlitColorMap", new Vector2(0f, (t * 0.28f) % 1f));

                    // Activation shockwave expansion pulse
                    if (Alive(n.PulseRing))
                    {
                        if (pulsing)
                        {
                            float u = Mathf.Clamp01(pulseAge / PulseDuration);
                            float ease = 1f - (1f - u) * (1f - u) * (1f - u);
                            float sc = Mathf.Lerp(0.75f, 19.5f, ease);
                            n.PulseRing.localScale = new Vector3(sc, Mathf.Lerp(1.0f, 0.35f, ease), sc);
                            if (Alive(n.PulseMat))
                            {
                                float alpha = Mathf.Clamp01((1f - u) * 1.15f);
                                n.PulseMat.Col("_UnlitColor", new Color(0.42f * 2.2f, 1.95f * 1.3f, 1.85f * 1.3f, alpha));
                            }
                            if (Alive(n.AccentLight))
                                n.AccentLight.intensity = Mathf.Lerp(4600f, 1250f, ease);
                        }
                        else if (n.PulseRing.gameObject.activeSelf)
                        {
                            n.PulseRing.gameObject.SetActive(false);
                            if (Alive(n.AccentLight)) n.AccentLight.intensity = n.Unlocked ? 1250f : 1650f;
                        }
                    }
                }

                // Sky beacon breathing pulse while locked
                if (Alive(n.BeaconBeam) && n.BeaconBeam.gameObject.activeSelf && Alive(n.BeaconMat))
                {
                    float br = 0.72f + 0.28f * Mathf.Sin(t * 2.4f);
                    n.BeaconMat.Col("_UnlitColor", new Color(0.24f * br, 1.05f * br, 1.35f * br, 0.34f * br));
                    n.BeaconBeam.Rotate(Vector3.up, 14f * dt, Space.Self);
                }

                // Ground holographic locator ring gentle spin & breathing glow while locked
                if (Alive(n.GroundRing) && n.GroundRing.gameObject.activeSelf)
                {
                    float gPulse = 1.0f + 0.045f * Mathf.Sin(t * 2.2f + (n.Sector == "south" ? 0f : 1.8f));
                    n.GroundRing.localScale = new Vector3(gPulse, 1f, gPulse);
                    n.GroundRing.Rotate(Vector3.up, -16f * dt, Space.Self);
                    if (Alive(n.GroundRingMat))
                    {
                        float gb = 0.76f + 0.24f * Mathf.Sin(t * 2.2f + (n.Sector == "south" ? 0.5f : 2.3f));
                        n.GroundRingMat.Col("_UnlitColor", new Color(0.22f * gb, 1.18f * gb, 1.48f * gb, 0.58f * gb));
                    }
                }
            }
        }

        // ------------------------------------------------------------------ Native In-Game M Map (MapUI) Integration

        static bool IsLiveMapUi(MapUI ui)
        {
            if (!U.Alive(ui)) return false;
            var go = ui.gameObject;
            if (!U.Alive(go)) return false;
            var sc = go.scene;
            return sc.IsValid() && sc.isLoaded;
        }

        static MapUI FindActiveMapUi(bool forceRefresh = false)
        {
            if (!forceRefresh && U.Alive(_activeMapUi))
            {
                try
                {
                    if (IsLiveMapUi(_activeMapUi) && _activeMapUi.gameObject.activeInHierarchy
                        && _activeMapUi._map != null && _activeMapUi._viewModel != null)
                        return _activeMapUi;
                }
                catch { }
                _activeMapUi = null;
            }

            float now = Time.unscaledTime;

            // Detect any UI display stack change (catches M key, MapUIRoot.OpenMap, MapDirector.OpenMap, gamepad, CT Atlas!)
            IntPtr topPtr = IntPtr.Zero;
            try
            {
                var uid = U.Alive(GameContext.Instance) ? GameContext.Instance.UIDirector : null;
                var top = uid != null ? uid.TopStackableUI : null;
                topPtr = !ReferenceEquals(top, null) && !top.WasCollected ? top.Pointer : IntPtr.Zero;
            }
            catch { }

            if (topPtr != _lastTopStackUi)
            {
                _lastTopStackUi = topPtr;
                if (topPtr != IntPtr.Zero)
                {
                    _forceDiscoverUntil = Mathf.Max(_forceDiscoverUntil, now + 3.0f);
                    _nextMapScan = 0f;
                }
            }

            bool mPressed = false;
            try { var kb = Keyboard.current; mPressed = kb != null && kb.mKey != null && kb.mKey.wasPressedThisFrame; } catch { }
            if (mPressed)
            {
                _forceDiscoverUntil = Mathf.Max(_forceDiscoverUntil, now + 2.5f);
                _nextMapScan = 0f;
            }

            // Prune dead cached candidates & check active live MapUI cheaply (~0.001 ms/frame)
            for (int i = _mapUiCandidates.Count - 1; i >= 0; i--)
            {
                var c = _mapUiCandidates[i];
                if (!IsLiveMapUi(c)) { _mapUiCandidates.RemoveAt(i); continue; }
                try
                {
                    if (c.gameObject.activeInHierarchy && c._map != null && c._viewModel != null)
                    {
                        _activeMapUi = c;
                        return c;
                    }
                }
                catch { }
            }

            // Rescan via Resources.FindObjectsOfTypeAll<MapUI>() (MapUI lives in SR2's UI display hierarchy where Object.FindObjectsOfType misses it!)
            // Also run a slow 1.0s fallback scan when cache is empty so rebound map keys in co-op (where Time.timeScale stays 1) still discover MapUI.
            bool wantScan = forceRefresh || mPressed || now < _forceDiscoverUntil || topPtr != IntPtr.Zero || Time.timeScale <= 0.01f || _mapUiCandidates.Count == 0;
            if (!wantScan || (!forceRefresh && now < _nextMapScan))
                return null;

            _nextMapScan = now + (now < _forceDiscoverUntil ? 0.15f : (_mapUiCandidates.Count == 0 ? 1.0f : 0.45f));
            try
            {
                _mapUiCandidates.Clear();
                foreach (var ui in Resources.FindObjectsOfTypeAll<MapUI>())
                {
                    if (!IsLiveMapUi(ui)) continue;
                    _mapUiCandidates.Add(ui);
                    if (ui.gameObject.activeInHierarchy && ui._map != null && ui._viewModel != null)
                        _activeMapUi = ui;
                }
                if (_activeMapUi != null)
                    return _activeMapUi;
            }
            catch { }
            return null;
        }

        static MapDefinition GetActiveMapDefinition(MapUI ui)
        {
            if (ui == null) return null;
            try
            {
                var def = ui.CurrentMapDefinition;
                if (def != null) return def;
            }
            catch { }
            try
            {
                return ui._viewModel != null ? ui._viewModel.CurrentMap : null;
            }
            catch { return null; }
        }

        static bool IsHostMapPage(MapUI ui)
        {
            if (ui == null || ui._viewModel == null) return false;
            var def = GetActiveMapDefinition(ui);
            if (def == null) return false;
            string name = def.name ?? "";
            if (string.Equals(name, "MainWorldMap", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.IndexOf("Labyrinth", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            try
            {
                var rel = def.RelatedScenes;
                if (rel != null && rel._gameplaySceneGroups != null)
                {
                    foreach (var sg in rel._gameplaySceneGroups)
                        if (sg != null && string.Equals(sg.name, ClassicIsland.HostSceneGroup, StringComparison.OrdinalIgnoreCase))
                            return true;
                }
            }
            catch { }
            try
            {
                if (ui._mapDirector != null && ui._mapDirector.DefaultMap != null && ui._mapDirector.DefaultMap.Pointer == def.Pointer)
                    return true;
            }
            catch { }
            return false;
        }

        static void TickNativeMapUi()
        {
            var ui = FindActiveMapUi();
            bool isOpen = ui != null;

            if (!isOpen)
            {
                if (_wasMapOpen)
                {
                    _wasMapOpen = false;
                    _autoCenterActive = false;
                    _autoCenterInitialApplied = false;
                    _autoCenterFocusWholeIsland = false;
                    _injectedMapPtr = IntPtr.Zero;
                    _injectedPagePtr = IntPtr.Zero;
                    if (!ClassicIsland.Built) RestorePanBounds();
                }
                return;
            }

            bool onHostMap = IsHostMapPage(ui);
            bool shouldShow = ClassicIsland.IsIslandEnabled && onHostMap;
            var pageDefNow = GetActiveMapDefinition(ui);
            IntPtr pagePtrNow = pageDefNow != null ? pageDefNow.Pointer : IntPtr.Zero;

            if (!shouldShow)
            {
                SetMapOverlayActive(false);
                RestorePanBounds(pagePtrNow);
                _wasMapOpen = false;
                _autoCenterActive = false;
                return;
            }

            if (!_nodesDefined) EnsureNodeDefinitionsLoaded();
            EnsureUnlocksSynced(false);

            bool risingEdge = !_wasMapOpen;
            _wasMapOpen = true;

            var map = ui._map;
            var vm = ui._viewModel;
            var pageDef = GetActiveMapDefinition(ui);
            IntPtr mapPtr = map != null ? map.Pointer : IntPtr.Zero;
            IntPtr pagePtr = pageDef != null ? pageDef.Pointer : IntPtr.Zero;

            // 1. Expand MapViewModel pan bounds so player can pan East/Southeast across Slime Sea to Classic Island (1560, -160)
            EnsurePanBoundsExpanded(map, vm, pagePtr);

            // 2. Ensure our cartographic art + Fog-of-War + node/biome icons exist inside Map's containers
            if (!Alive(_belowOverlayGo) || !Alive(_markerOverlayGo) || mapPtr != _injectedMapPtr || pagePtr != _injectedPagePtr)
            {
                if (BuildMapOverlay(ui, map))
                {
                    _injectedMapPtr = mapPtr;
                    _injectedPagePtr = pagePtr;
                }
            }
            else
            {
                SetMapOverlayActive(true);
                if (risingEdge || ClassicIsland.IsRussian() != _overlayLangRu)
                    RefreshMapOverlayVisibility();
            }

            // 3. Auto-focus onto Beatrix (or whole Classic Island when auto-opened from a Map Node!)
            if (risingEdge && (ClassicIsland.IsPlayerOnIsland() || _autoCenterFocusWholeIsland))
            {
                _autoCenterActive = true;
                _autoCenterInitialApplied = false;
                _autoCenterDeadline = Time.unscaledTime + (_autoCenterFocusWholeIsland ? 0.65f : 0.35f);
            }
            if (_autoCenterActive)
                TickAutoCenterOnIsland(ui, map, vm);

            // 4. Keep Beatrix's PlayerMapMarker visible while on Classic Island
            if (ClassicIsland.IsPlayerOnIsland() && ui._playerMarker != null)
            {
                try
                {
                    if (!ui._playerMarker.gameObject.activeSelf)
                        ui._playerMarker.gameObject.SetActive(true);
                }
                catch { }
            }

            // 5. Trigger any queued fog-of-war dissolve animations, animate fog drift & pulse node beacons, scale markers by zoom
            AnimateMapOverlay(vm);
        }

        // ------------------------------------------------------------------ Zero-Harmony Pan Bounds Expansion

        static Rect UnionRect(Rect a, Rect b)
        {
            return Rect.MinMaxRect(
                Mathf.Min(a.xMin, b.xMin),
                Mathf.Min(a.yMin, b.yMin),
                Mathf.Max(a.xMax, b.xMax),
                Mathf.Max(a.yMax, b.yMax));
        }

        static void RestorePanBounds(IntPtr currentPagePtr = default)
        {
            if (!_panBoundsExpanded) return;
            try
            {
                if (currentPagePtr == IntPtr.Zero)
                {
                    var activeUi = FindActiveMapUi();
                    if (U.Alive(activeUi))
                    {
                        var activeDef = GetActiveMapDefinition(activeUi);
                        if (U.Alive(activeDef))
                            currentPagePtr = activeDef.Pointer;
                    }
                }
                bool samePage = currentPagePtr == IntPtr.Zero || currentPagePtr == _expandedPagePtr;
                if (samePage && !ReferenceEquals(_expandedVmRef, null) && !_expandedVmRef.WasCollected && _expandedVmPtr != IntPtr.Zero)
                {
                    _expandedVmRef._mapRect = _origMapRect;
                    _expandedVmRef._fullMapRect = _origFullMapRect;
                    _expandedVmRef._worldRect = _origWorldRect;
                }
            }
            catch { }
            _panBoundsExpanded = false;
            _expandedVmPtr = IntPtr.Zero;
            _expandedPagePtr = IntPtr.Zero;
            _expandedVmRef = null;
            _panBoundsStrategy = "restored";
        }

        static void EnsurePanBoundsExpanded(Il2CppMonomiPark.SlimeRancher.UI.Map.Map map, MapViewModel vm, IntPtr pagePtr)
        {
            if (map == null || vm == null) return;
            IntPtr vmPtr = vm.Pointer;
            if (vmPtr == IntPtr.Zero) return;

            // Wait cleanly until MapViewModel.BindToMap has initialized valid non-zero map bounds
            var liveRect = vm._mapRect;
            if (!float.IsFinite(liveRect.width) || !float.IsFinite(liveRect.height) || liveRect.width < 10f || liveRect.height < 10f)
                return;

            if (_expandedVmPtr != vmPtr || _expandedPagePtr != pagePtr)
            {
                _expandedVmPtr = vmPtr;
                _expandedPagePtr = pagePtr;
                _expandedVmRef = vm;
                _origMapRect = vm._mapRect;
                _origFullMapRect = vm._fullMapRect;
                _origWorldRect = vm._worldRect;
                _panBoundsExpanded = false;
            }

            // Re-check if MapViewModel.BindToMap reset _mapRect back to vanilla on a tab switch
            bool needsApply = !_panBoundsExpanded;
            if (_panBoundsExpanded)
            {
                var cur = vm._mapRect;
                if (Mathf.Abs(cur.xMin - _appliedMapRect.xMin) > 1f || Mathf.Abs(cur.xMax - _appliedMapRect.xMax) > 1f
                    || Mathf.Abs(cur.yMin - _appliedMapRect.yMin) > 1f || Mathf.Abs(cur.yMax - _appliedMapRect.yMax) > 1f)
                    needsApply = true;
            }
            if (!needsApply) return;

            try
            {
                Vector3 origin = ClassicIsland.WorldOrigin;
                // MapScrollRect clamps MapAnchor inside [mapRect.xMin + halfViewportW, mapRect.xMax - halfViewportW],
                // where MapAnchor = (-centerWorldX, -centerWorldZ)!
                // Expand BOTH negative & positive X/Y bounds generously (>= |origin| + radius + halfViewport@minZoom)
                // so centering on Classic Island (+1560, -160) with anchor=(-1560, +160) is 100% unclamped at all zooms!
                float reachX = Mathf.Abs(origin.x) + ClassicIsland.WorldRadius + 1520f; // >= 3400
                float reachY = Mathf.Abs(origin.z) + ClassicIsland.WorldRadius + 1200f; // >= 1680
                Rect islandWorld = Rect.MinMaxRect(-reachX, -reachY, reachX, reachY);

                // Sample 3 safe Rainbow Fields points BEFORE modifying rects to verify zero projection drift!
                Vector2 sampleW0 = new Vector2(500f, 300f);
                Vector2 sampleWX = new Vector2(600f, 300f);
                Vector2 sampleWZ = new Vector2(500f, 400f);
                Vector2 u0Before = vm.TransformMappedWorldToUIPoint(sampleW0);
                Vector2 uXBefore = vm.TransformMappedWorldToUIPoint(sampleWX);
                Vector2 uZBefore = vm.TransformMappedWorldToUIPoint(sampleWZ);
                Vector2 dUx = (uXBefore - u0Before) / 100f;
                Vector2 dUz = (uZBefore - u0Before) / 100f;

                Vector2 ExpectedVmUi(Vector2 w) => u0Before + (w.x - sampleW0.x) * dUx + (w.y - sampleW0.y) * dUz;

                // Compute island box in VM UI coordinates via linear extrapolation
                Vector2 c00 = ExpectedVmUi(new Vector2(islandWorld.xMin, islandWorld.yMin));
                Vector2 c10 = ExpectedVmUi(new Vector2(islandWorld.xMax, islandWorld.yMin));
                Vector2 c01 = ExpectedVmUi(new Vector2(islandWorld.xMin, islandWorld.yMax));
                Vector2 c11 = ExpectedVmUi(new Vector2(islandWorld.xMax, islandWorld.yMax));
                Rect islandVmUi = Rect.MinMaxRect(
                    Mathf.Min(Mathf.Min(c00.x, c10.x), Mathf.Min(c01.x, c11.x)),
                    Mathf.Min(Mathf.Min(c00.y, c10.y), Mathf.Min(c01.y, c11.y)),
                    Mathf.Max(Mathf.Max(c00.x, c10.x), Mathf.Max(c01.x, c11.x)),
                    Mathf.Max(Mathf.Max(c00.y, c10.y), Mathf.Max(c01.y, c11.y)));

                // Strategy A: Affine-invariant proportional expansion of (_worldRect, _mapRect, _fullMapRect)
                bool appliedA = false;
                if (Mathf.Abs(_origWorldRect.width) > 1f && Mathf.Abs(_origWorldRect.height) > 1f
                    && Mathf.Abs(_origMapRect.width) > 1f && Mathf.Abs(_origMapRect.height) > 1f)
                {
                    Rect newWorld = UnionRect(_origWorldRect, islandWorld);
                    float dL = _origWorldRect.xMin - newWorld.xMin;
                    float dR = newWorld.xMax - _origWorldRect.xMax;
                    float dB = _origWorldRect.yMin - newWorld.yMin;
                    float dT = newWorld.yMax - _origWorldRect.yMax;
                    float sx = _origMapRect.width / _origWorldRect.width;
                    float sy = _origMapRect.height / _origWorldRect.height;

                    Rect newMap = Rect.MinMaxRect(
                        _origMapRect.xMin - dL * sx,
                        _origMapRect.yMin - dB * sy,
                        _origMapRect.xMax + dR * sx,
                        _origMapRect.yMax + dT * sy);

                    // Preserve vanilla margin between _fullMapRect and _mapRect
                    float mL = Mathf.Max(0f, _origMapRect.xMin - _origFullMapRect.xMin);
                    float mB = Mathf.Max(0f, _origMapRect.yMin - _origFullMapRect.yMin);
                    float mR = Mathf.Max(0f, _origFullMapRect.xMax - _origMapRect.xMax);
                    float mT = Mathf.Max(0f, _origFullMapRect.yMax - _origMapRect.yMax);
                    Rect newFull = UnionRect(_origFullMapRect, Rect.MinMaxRect(
                        newMap.xMin - mL, newMap.yMin - mB, newMap.xMax + mR, newMap.yMax + mT));

                    vm._worldRect = newWorld;
                    vm._mapRect = newMap;
                    vm._fullMapRect = newFull;

                    Vector2 u0After = vm.TransformMappedWorldToUIPoint(sampleW0);
                    Vector2 islAfter = vm.TransformMappedWorldToUIPoint(new Vector2(origin.x, origin.z));
                    Vector2 islExpect = ExpectedVmUi(new Vector2(origin.x, origin.z));
                    if (Vector2.Distance(u0After, u0Before) <= 1.5f && Vector2.Distance(islAfter, islExpect) <= 3.0f)
                    {
                        appliedA = true;
                        _panBoundsStrategy = "proportional-world-and-map";
                    }
                    else
                    {
                        // Revert Strategy A before trying Strategy B
                        vm._worldRect = _origWorldRect;
                        vm._mapRect = _origMapRect;
                        vm._fullMapRect = _origFullMapRect;
                    }
                }

                // Strategy B: Fallback if _worldRect isn't paired linearly with _mapRect — expand _mapRect & _fullMapRect only
                if (!appliedA)
                {
                    Rect mapRectBox = islandVmUi;
                    if (!float.IsFinite(mapRectBox.width) || mapRectBox.width < 1f)
                    {
                        var rt = map._rectTransform;
                        Vector3 p0 = map.GetMapPosition(new Vector3(islandWorld.xMin, 0f, islandWorld.yMin), rt);
                        Vector3 p1 = map.GetMapPosition(new Vector3(islandWorld.xMax, 0f, islandWorld.yMax), rt);
                        mapRectBox = Rect.MinMaxRect(Mathf.Min(p0.x, p1.x), Mathf.Min(p0.y, p1.y), Mathf.Max(p0.x, p1.x), Mathf.Max(p0.y, p1.y));
                    }
                    vm._mapRect = UnionRect(_origMapRect, mapRectBox);
                    vm._fullMapRect = UnionRect(_origFullMapRect, mapRectBox);
                    _panBoundsStrategy = "ui-rect-union";
                }

                _appliedMapRect = vm._mapRect;
                _panBoundsExpanded = true;
                Log.Msg($"[island-map] pan bounds expanded ({_panBoundsStrategy}): mapRect={vm._mapRect} worldRect={vm._worldRect}");
            }
            catch (Exception e)
            {
                Log.Warning("[island-map] expand pan bounds: " + e.Message);
            }
        }

        static void TickAutoCenterOnIsland(MapUI ui, Il2CppMonomiPark.SlimeRancher.UI.Map.Map map, MapViewModel vm)
        {
            if (Time.unscaledTime > _autoCenterDeadline)
            {
                _autoCenterActive = false;
                return;
            }
            var p = U.Player;
            if (p == null || vm == null || map == null) { _autoCenterActive = false; return; }
            if (vm._viewportSize.x < 10f || vm._viewportSize.y < 10f) return; // wait 1 frame for viewport layout

            // Stop fighting if the user begins manually dragging the map!
            try
            {
                var mouse = Mouse.current;
                if (_autoCenterInitialApplied && mouse != null && (mouse.leftButton.isPressed || mouse.rightButton.isPressed || mouse.middleButton.isPressed))
                {
                    _autoCenterActive = false;
                    return;
                }
            }
            catch { }

            Vector3 focusWorld;
            if (_autoCenterFocusWholeIsland)
            {
                // Frame the entire Classic Island + North/South cloud banks + bottom Title & Return Portal cleanly above the bottom HUD bar
                // and clear of Creator Toolkit's right-side Map Layers panel!
                focusWorld = ClassicIsland.WorldOrigin + new Vector3(60f, 0f, -105f);
            }
            else
            {
                focusWorld = p.transform.position;
                // Even when manually pressing M on the northern half of the island, keep the southern portal & title banner above the bottom bar
                float maxFocusZ = ClassicIsland.WorldOrigin.z - 80f;
                if (focusWorld.z > maxFocusZ) focusWorld.z = maxFocusZ;
            }
            Vector2 pWorldXZ = new Vector2(focusWorld.x, focusWorld.z);

            try
            {
                // Compute unclamped target UI point via affine extrapolation from safe Rainbow Fields points.
                // Verified live (#88): MapViewModel.MapAnchor is NEGATED relative to UI localPos
                // (CenterOnWorldPosition(x, z) sets MapAnchor = (-uiX, -uiY) so content shifts left/up to center the point!).
                Vector2 u0 = vm.TransformMappedWorldToUIPoint(new Vector2(500f, 300f));
                Vector2 ux = vm.TransformMappedWorldToUIPoint(new Vector2(600f, 300f));
                Vector2 uz = vm.TransformMappedWorldToUIPoint(new Vector2(500f, 400f));
                Vector2 expectedUi = u0 + ((pWorldXZ.x - 500f) / 100f) * (ux - u0) + ((pWorldXZ.y - 300f) / 100f) * (uz - u0);
                if (!float.IsFinite(expectedUi.x) || !float.IsFinite(expectedUi.y))
                    expectedUi = vm.TransformMappedWorldToUIPoint(pWorldXZ);
                Vector2 expectedAnchor = new Vector2(-expectedUi.x, -expectedUi.y);

                float anchorTol = Mathf.Max(0.5f, Mathf.Min(Mathf.Abs(vm._mapRect.width), Mathf.Abs(vm._mapRect.height)) * 0.01f);

                if (!_autoCenterInitialApplied)
                {
                    // Set a crisp framing zoom (0.82 when auto-opened from a Map Node) so the entire 640x640 m Classic Island +
                    // parting clouds + "Древний портал" + Title banner all fit with generous breathing room above the bottom HUD bar
                    float z = vm.MapZoom;
                    float targetZoom = _autoCenterFocusWholeIsland
                        ? Mathf.Clamp(0.82f, MapUtils.MIN_ZOOM, MapUtils.MAX_ZOOM)
                        : Mathf.Clamp(z, Mathf.Max(MapUtils.MIN_ZOOM, 0.80f), Mathf.Min(MapUtils.MAX_ZOOM, 1.05f));
                    if (Mathf.Abs(targetZoom - z) > 0.05f)
                        vm.SetMapZoom(targetZoom);

                    vm.CenterOnWorldPosition(pWorldXZ);

                    // Verify CenterOnWorldPosition actually reached target on Classic Island (negated anchor!)
                    if (Vector2.Distance(vm.MapAnchor, expectedAnchor) > anchorTol)
                        vm.SetMapAnchor(expectedAnchor);

                    _autoCenterLastAnchor = vm.MapAnchor;
                    _autoCenterInitialApplied = true;
                    Log.Msg($"[island-map] auto-focused M map on {(_autoCenterFocusWholeIsland ? "island" : "player")} at ({pWorldXZ.x:0},{pWorldXZ.y:0}) anchor={vm.MapAnchor} target={expectedAnchor} zoom={vm.MapZoom:0.00}");
                }
                else
                {
                    // If MapUI.Start() snapped anchor back to Conservatory on frame 2, re-apply once!
                    if (Vector2.Distance(vm.MapAnchor, expectedAnchor) > anchorTol * 3f
                        && Vector2.Distance(vm.MapAnchor, _autoCenterLastAnchor) > anchorTol * 1.5f)
                    {
                        var curDef = GetActiveMapDefinition(ui);
                        EnsurePanBoundsExpanded(map, vm, curDef != null ? curDef.Pointer : IntPtr.Zero);
                        vm.CenterOnWorldPosition(pWorldXZ);
                        if (Vector2.Distance(vm.MapAnchor, expectedAnchor) > anchorTol)
                            vm.SetMapAnchor(expectedAnchor);
                        _autoCenterLastAnchor = vm.MapAnchor;
                    }
                }
            }
            catch (Exception e)
            {
                _autoCenterActive = false;
                if (Diag.Enabled) Log.Warning("[island-map] auto-center: " + e.Message);
            }
        }

        // ------------------------------------------------------------------ Native M Map Visual Overlay & Fog-of-War

        static void DestroyMapOverlay()
        {
            if (Alive(_belowOverlayGo)) Object.Destroy(_belowOverlayGo);
            _belowOverlayGo = null;
            if (Alive(_markerOverlayGo)) Object.Destroy(_markerOverlayGo);
            _markerOverlayGo = null;
            _belowOverlayRt = null;
            _artImage = null;
            _fogSouthGroup = null;
            _fogNorthGroup = null;
            _fogSouthRt = null;
            _fogNorthRt = null;
            _fogSouthImgRt = null;
            _fogNorthImgRt = null;
            _nodePins.Clear();
            _biomePins.Clear();
            _returnPortalPin = default;
            _consPortalPin = default;
            _islandTitleText = null;
            _islandSubText = null;
            _islandTitleRt = null;
            _injectedMapPtr = IntPtr.Zero;
            _injectedPagePtr = IntPtr.Zero;
        }

        static void SetMapOverlayActive(bool active)
        {
            if (Alive(_belowOverlayGo) && _belowOverlayGo.activeSelf != active)
                _belowOverlayGo.SetActive(active);
            if (Alive(_markerOverlayGo) && _markerOverlayGo.activeSelf != active)
                _markerOverlayGo.SetActive(active);
        }

        static bool BuildMapOverlay(MapUI ui, Il2CppMonomiPark.SlimeRancher.UI.Map.Map map)
        {
            DestroyMapOverlay();
            if (map == null) return false;
            ClassicIsland.EnsureManifestLoaded();
            EnsureNodeDefinitionsLoaded();
            EnsureUnlocksSynced();

            Transform belowParent = map.BelowMarkersContainer != null ? map.BelowMarkersContainer : map._rectTransform;
            Transform markerParent = map.StaticMarkerContainer != null ? map.StaticMarkerContainer : map._rectTransform;
            if (belowParent == null || markerParent == null) return false;

            var belowRtParent = belowParent.TryCast<RectTransform>();
            if (belowRtParent == null) belowRtParent = map._rectTransform;
            var markerRtParent = markerParent.TryCast<RectTransform>();
            if (markerRtParent == null) markerRtParent = map._rectTransform;

            // Exact 1:1 projection using SR2's authoritative Map.GetMapPosition (pure affine, zero clamping!)
            Vector3 origin = ClassicIsland.WorldOrigin;
            float rad = ClassicIsland.WorldRadius;
            Vector3 pCenter = map.GetMapPosition(origin, belowRtParent);
            Vector3 pEast = map.GetMapPosition(origin + new Vector3(rad, 0f, 0f), belowRtParent);
            Vector3 pNorth = map.GetMapPosition(origin + new Vector3(0f, 0f, rad), belowRtParent);

            float dxEast = Mathf.Abs(pEast.x - pCenter.x);
            float dyNorth = Mathf.Abs(pNorth.y - pCenter.y);
            // Wait if MapProjectionHelper hasn't finished SetupInitialValues on frame 0
            if (!float.IsFinite(dxEast) || !float.IsFinite(dyNorth) || dxEast < 1f || dyNorth < 1f)
                return false;

            float width = 2f * dxEast;
            float height = 2f * dyNorth;
            float signX = (pEast.x - pCenter.x) >= 0f ? 1f : -1f;
            float signY = (pNorth.y - pCenter.y) >= 0f ? 1f : -1f;

            // ---- Layer A: Classic Island Cartographic Art + Stylized SR2 Fog-of-War Clouds (BelowMarkersContainer) ----
            _belowOverlayGo = CreateUiGo("ClassicIslandMapOverlay", belowParent, out _belowOverlayRt);
            _belowOverlayRt.SetAsFirstSibling(); // strictly above ocean background and below PlayerMapMarker's lower layer!
            _belowOverlayRt.anchorMin = new Vector2(0.5f, 0.5f);
            _belowOverlayRt.anchorMax = new Vector2(0.5f, 0.5f);
            _belowOverlayRt.pivot = new Vector2(0.5f, 0.5f);
            _belowOverlayRt.localPosition = new Vector3(pCenter.x, pCenter.y, 0f);
            _belowOverlayRt.sizeDelta = new Vector2(width, height);
            _belowOverlayRt.localScale = new Vector3(signX, signY, 1f);

            // 1. Illustrated cartographic map art (1024x1024 RGBA island_map_art.png or procedural fallback)
            var artGo = CreateUiGo("IslandMapArt", _belowOverlayGo.transform, out var artRt);
            StretchRect(artRt);
            _artImage = artGo.AddComponent<Image>();
            _artImage.sprite = GetIslandMapArtSprite();
            _artImage.color = Color.white;
            _artImage.preserveAspect = false;
            _artImage.raycastTarget = false;

            // 2. Stylized SR2 Fog-of-War Cloud Layer — South Sector (covered until node_south is unlocked!)
            CreateFogCloudLayer("FogSouth", _belowOverlayGo.transform, GetFogCloudSprite(isNorth: false),
                out _fogSouthRt, out _fogSouthImgRt, out _fogSouthGroup);

            // 3. Stylized SR2 Fog-of-War Cloud Layer — North Sector (covered until node_north is unlocked!)
            CreateFogCloudLayer("FogNorth", _belowOverlayGo.transform, GetFogCloudSprite(isNorth: true),
                out _fogNorthRt, out _fogNorthImgRt, out _fogNorthGroup);

            // ---- Layer B: Map Node Beacons, Portal & Biome Pins + Title (StaticMarkerContainer) ----
            _markerOverlayGo = CreateUiGo("ClassicIslandMapMarkers", markerParent, out var markerRootRt);
            markerRootRt.anchorMin = new Vector2(0.5f, 0.5f);
            markerRootRt.anchorMax = new Vector2(0.5f, 0.5f);
            markerRootRt.pivot = new Vector2(0.5f, 0.5f);
            markerRootRt.localPosition = Vector3.zero;
            markerRootRt.sizeDelta = Vector2.zero;
            markerRootRt.localScale = Vector3.one;

            var font = FindUiFont();
            bool ru = ClassicIsland.IsRussian();
            _overlayLangRu = ru;

            // 1. Classic Island Title Banner (just south of Arrival Cove beach)
            Vector3 titlePos = map.GetMapPosition(origin + new Vector3(0f, 0f, -rad * 1.07f), markerRtParent);
            var titleGo = CreateUiGo("IslandTitleBanner", _markerOverlayGo.transform, out _islandTitleRt);
            _islandTitleRt.anchorMin = _islandTitleRt.anchorMax = _islandTitleRt.pivot = new Vector2(0.5f, 0.5f);
            _islandTitleRt.localPosition = new Vector3(titlePos.x, titlePos.y, 0f);
            _islandTitleRt.sizeDelta = new Vector2(210f, 44f);
            var titleBg = titleGo.AddComponent<Image>();
            titleBg.sprite = GetPillBgSprite();
            titleBg.type = Image.Type.Simple;
            titleBg.color = new Color(0.05f, 0.12f, 0.20f, 0.80f);
            titleBg.raycastTarget = false;

            _islandTitleText = MakeMapText("Title", titleGo.transform, font, 16f, new Color(0.95f, 0.99f, 1.00f, 1f),
                new Vector2(0f, 7f), new Vector2(200f, 22f));
            _islandSubText = MakeMapText("Sub", titleGo.transform, font, 11.5f, new Color(0.55f, 0.92f, 0.96f, 0.95f),
                new Vector2(0f, -10f), new Vector2(200f, 16f));

            // 2. Conservatory Ancient Portal marker (compact label ABOVE icon so it never overlaps Conservatory's white zone pill!)
            if (ClassicIsland.Built)
            {
                Vector3 consPos = map.GetMapPosition(ClassicIsland.ConservatoryPortalPos, markerRtParent);
                _consPortalPin = CreateIconPin("Pin_ConsPortal", _markerOverlayGo.transform, consPos,
                    GetPortalIconSprite(), 24f, new Color(0.32f, 0.96f, 0.92f, 1f),
                    font, ru ? "Портал" : "Portal", 9.2f, new Vector2(0f, 20f),
                    new Vector2(0.5f, 0.5f), TextAlignmentOptions.Center, new Vector2(100f, 18f));
            }

            // 3. Island Return Portal marker (revealed when South sector is unlocked)
            Vector3 retWorld = ClassicIsland.Built ? ClassicIsland.IslandPortalPos : (origin + ClassicIsland.LocalArrivalPortal);
            Vector3 retPos = map.GetMapPosition(retWorld, markerRtParent);
            _returnPortalPin = CreateIconPin("Pin_IslandPortal", _markerOverlayGo.transform, retPos,
                GetPortalIconSprite(), 24f, new Color(0.35f, 0.98f, 0.92f, 1f),
                font, ru ? "Древний портал" : "Ancient Portal", 9.4f, new Vector2(0f, -21f),
                new Vector2(0.5f, 0.5f), TextAlignmentOptions.Center, new Vector2(130f, 18f));

            // 4. 6 Biome Pins (revealed when their sector's Map Node is unlocked; custom non-overlapping label anchors!)
            foreach (var b in ClassicIsland.Biomes)
            {
                Vector3 bw = origin + b.LocalCenter;
                // Keep Arrival Cove dot cleanly separated above the Return Portal icon inside the cove plaza
                if (b.Key == "cove") bw += new Vector3(0f, 0f, 4f);
                Vector3 bp = map.GetMapPosition(bw, markerRtParent);
                string sector = BiomeSector(b.Key);
                var spec = GetBiomeLabelSpec(b.Key, ru);
                var pin = CreateIconPin("Pin_Biome_" + b.Key, _markerOverlayGo.transform, bp,
                    GetBiomeDotSprite(), 15f, b.Accent, font, spec.text, 9.0f,
                    spec.offset, spec.pivot, spec.align, spec.boxSize);
                _biomePins.Add((b.Key, sector, bw, pin.rt, pin.icon, pin.label));
            }

            // 5. The 2 Interactive Map Node Beacons (ALWAYS visible above Fog-of-War; compact pill label shown only while LOCKED!)
            foreach (var node in _nodes)
            {
                Vector3 nw = Alive(node.Root) ? node.WorldPos : (origin + node.LocalPos);
                Vector3 np = map.GetMapPosition(nw, markerRtParent);

                var ngo = CreateUiGo("Pin_" + node.Id, _markerOverlayGo.transform, out var nrt);
                nrt.anchorMin = nrt.anchorMax = nrt.pivot = new Vector2(0.5f, 0.5f);
                nrt.localPosition = new Vector3(np.x, np.y, 0f);
                nrt.sizeDelta = new Vector2(34f, 34f);

                // Pulsing outer glow ring (active while locked)
                var ringGo = CreateUiGo("PulseRing", ngo.transform, out var rrt);
                rrt.anchorMin = rrt.anchorMax = rrt.pivot = new Vector2(0.5f, 0.5f);
                rrt.anchoredPosition = Vector2.zero;
                rrt.sizeDelta = new Vector2(52f, 52f);
                var ringImg = ringGo.AddComponent<Image>();
                ringImg.sprite = GetNodePulseSprite();
                ringImg.color = new Color(0.28f, 0.94f, 1.00f, 0.85f);
                ringImg.raycastTarget = false;

                // Core Map Node icon
                var icoGo = CreateUiGo("Icon", ngo.transform, out var irt);
                irt.anchorMin = irt.anchorMax = irt.pivot = new Vector2(0.5f, 0.5f);
                irt.anchoredPosition = Vector2.zero;
                irt.sizeDelta = new Vector2(30f, 30f);
                var icoImg = icoGo.AddComponent<Image>();
                icoImg.sprite = node.Unlocked ? GetNodeUnlockedSprite() : GetNodeLockedSprite();
                icoImg.color = Color.white;
                icoImg.raycastTarget = false;

                // Compact high-contrast pill badge ABOVE the icon (hidden once unlocked so biome labels never crowd!)
                string nLabel = ru
                    ? (node.Sector == "south" ? "Узел (Юг)" : "Узел (Север)")
                    : (node.Sector == "south" ? "South Node" : "North Node");
                float pillW = ru ? (node.Sector == "south" ? 86f : 106f) : 96f;
                var pillGo = CreateUiGo("LabelPill", ngo.transform, out var pillRt);
                pillRt.anchorMin = pillRt.anchorMax = pillRt.pivot = new Vector2(0.5f, 0.5f);
                pillRt.anchoredPosition = new Vector2(0f, 27f);
                pillRt.sizeDelta = new Vector2(pillW, 20f);
                var pillBg = pillGo.AddComponent<Image>();
                pillBg.sprite = GetPillBgSprite();
                pillBg.type = Image.Type.Simple;
                pillBg.color = new Color(0.04f, 0.14f, 0.22f, 0.86f);
                pillBg.raycastTarget = false;

                var lbl = MakeMapText("Label", pillGo.transform, font, 9.2f, new Color(0.76f, 0.98f, 1.00f, 1f),
                    Vector2.zero, new Vector2(pillW - 8f, 18f));
                lbl.text = nLabel;

                _nodePins[node.Id] = (nrt, icoImg, ringImg, pillRt, pillGo, lbl);
            }

            RefreshMapOverlayVisibility();
            Log.Msg($"[island-map] MapUI overlay built at local=({pCenter.x:0.0},{pCenter.y:0.0}) size=({width:0.0}x{height:0.0}) art={(Res.Sprite("island_map_art") != null ? "embedded" : "procedural")}");
            return true;
        }

        static string BiomeSector(string key) =>
            key == "mosaic" || key == "glitch" || key == "quicksilver" ? "north" : "south";

        static (string text, Vector2 offset, Vector2 pivot, TextAlignmentOptions align, Vector2 boxSize) GetBiomeLabelSpec(string key, bool ru) => key switch
        {
            // Above northern track dot, wide open sky/meadow
            "quicksilver" => (ru ? "Трек Ртути" : "Quicksilver Track",
                new Vector2(0f, 17f), new Vector2(0.5f, 0.5f), TextAlignmentOptions.Center, new Vector2(130f, 18f)),
            // Above pink summit dot, slightly East in open gap between mosaic (+62) and quicksilver (+154)
            "mosaic" => (ru ? "Вершина Мозаики" : "Mosaic Summit",
                new Vector2(6f, 20f), new Vector2(0.5f, 0.5f), TextAlignmentOptions.Center, new Vector2(136f, 18f)),
            // Left of cyan gorge dot (right-aligned) — wide gap away from Mosaic & Rad
            "glitch" => (ru ? "Ущелье\nГлитча" : "Glitch\nGorge",
                new Vector2(-15f, 4f), new Vector2(1f, 0.5f), TextAlignmentOptions.MidlineRight, new Vector2(110f, 34f)),
            // Below green crater dot — clear open meadow south of FogNorth
            "rad" => (ru ? "Рад-Кратер" : "Rad Crater",
                new Vector2(-6f, -17f), new Vector2(0.5f, 0.5f), TextAlignmentOptions.Center, new Vector2(120f, 18f)),
            // Inward/below-left of golden ruins dot (right-aligned) — stays 95+ px clear of right Map Layers sidebar & below FogNorth!
            "quantum" => (ru ? "Квантовые\nРуины" : "Quantum\nRuins",
                new Vector2(-14f, -15f), new Vector2(1f, 0.5f), TextAlignmentOptions.MidlineRight, new Vector2(118f, 34f)),
            // Left of golden cove dot (right-aligned) — clear of Return Portal below and South Node NE!
            "cove" => (ru ? "Бухта Прибытия" : "Arrival Cove",
                new Vector2(-16f, 3f), new Vector2(1f, 0.5f), TextAlignmentOptions.MidlineRight, new Vector2(130f, 18f)),
            _ => (key, new Vector2(0f, -15f), new Vector2(0.5f, 0.5f), TextAlignmentOptions.Center, new Vector2(120f, 18f)),
        };

        const float FogCloudPad = 0.24f; // 1.48x generous overhang so billowing cloud puffs NEVER clip against the quad border

        static GameObject CreateUiGo(string name, Transform parent, out RectTransform rt)
        {
            var go = new GameObject(name);
            // Add RectTransform BEFORE SetParent so Unity never corrupts localScale/rect when reparenting under a Canvas!
            rt = go.AddComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            rt.localPosition = Vector3.zero;
            return go;
        }

        static void StretchRect(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            rt.localPosition = Vector3.zero;
        }

        static void CreateFogCloudLayer(string name, Transform parent, Sprite cloudSprite,
            out RectTransform rt, out RectTransform imgRt, out CanvasGroup cg)
        {
            var go = CreateUiGo(name, parent, out rt);
            rt.anchorMin = new Vector2(-FogCloudPad, -FogCloudPad);
            rt.anchorMax = new Vector2(1f + FogCloudPad, 1f + FogCloudPad);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            cg = go.AddComponent<CanvasGroup>();
            cg.alpha = 1f;
            cg.blocksRaycasts = false;
            cg.interactable = false;

            // Keep drift & breathing animation on a dedicated child Image so the stretched outer rect stays exact!
            var imgGo = CreateUiGo("CloudArt", go.transform, out imgRt);
            StretchRect(imgRt);
            var img = imgGo.AddComponent<Image>();
            img.sprite = cloudSprite;
            img.color = Color.white;
            img.preserveAspect = false;
            img.raycastTarget = false;
        }

        static (RectTransform rt, Image icon, TextMeshProUGUI label) CreateIconPin(
            string name, Transform parent, Vector3 localPos, Sprite sprite, float size, Color tint,
            TMP_FontAsset font, string caption, float fontSize, Vector2 labelOffset,
            Vector2 labelPivot, TextAlignmentOptions labelAlign, Vector2 labelBoxSize)
        {
            var go = CreateUiGo(name, parent, out var rt);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.localPosition = new Vector3(localPos.x, localPos.y, 0f);
            rt.sizeDelta = new Vector2(size, size);

            var img = go.AddComponent<Image>();
            img.sprite = sprite;
            img.color = tint;
            img.raycastTarget = false;

            var lbl = MakeMapText("Label", go.transform, font, fontSize, new Color(0.96f, 0.99f, 1.00f, 0.98f),
                labelOffset, labelBoxSize, labelPivot, labelAlign);
            lbl.text = caption ?? "";
            return (rt, img, lbl);
        }

        static void RefreshMapOverlayVisibility()
        {
            if (!Alive(_belowOverlayGo) || !Alive(_markerOverlayGo)) return;

            bool southUnlocked = IsNodeUnlocked("node_south");
            bool northUnlocked = IsNodeUnlocked("node_north");
            int cnt = (southUnlocked ? 1 : 0) + (northUnlocked ? 1 : 0);
            int tot = Math.Max(2, _nodes.Count);
            bool ru = ClassicIsland.IsRussian();
            _overlayLangRu = ru;

            // Title banner
            if (_islandTitleText != null)
                _islandTitleText.text = ru ? "Остров Классики" : "Classic Island";
            if (_islandSubText != null)
            {
                _islandSubText.text = cnt >= tot
                    ? (ru ? "Полностью открыт" : "Fully Charted")
                    : (ru ? $"Узлы карты: {cnt}/{tot}" : $"Map Nodes: {cnt}/{tot}");
                _islandSubText.color = cnt >= tot
                    ? new Color(0.52f, 0.98f, 0.78f, 1f)
                    : new Color(0.55f, 0.90f, 1.00f, 0.95f);
            }

            // Portal pin captions (update live on RU <-> EN language switch!)
            if (_consPortalPin.label != null)
                _consPortalPin.label.text = ru ? "Портал" : "Portal";
            if (_returnPortalPin.label != null)
                _returnPortalPin.label.text = ru ? "Древний портал" : "Ancient Portal";

            // Fog layers (keep visible during queued dissolve animation until AnimateMapOverlay finishes fading!)
            UpdateSingleFogVisibility(_fogSouthGroup, _fogSouthImgRt, "south", southUnlocked);
            UpdateSingleFogVisibility(_fogNorthGroup, _fogNorthImgRt, "north", northUnlocked);

            // Return Portal & Biome markers appear once their sector is unlocked
            if (_returnPortalPin.rt != null)
                _returnPortalPin.rt.gameObject.SetActive(southUnlocked);

            foreach (var bp in _biomePins)
            {
                if (bp.rt == null) continue;
                bool show = bp.sector == "south" ? southUnlocked : northUnlocked;
                bp.rt.gameObject.SetActive(show);
                if (bp.label != null)
                {
                    var spec = GetBiomeLabelSpec(bp.key, ru);
                    bp.label.text = spec.text;
                    bp.label.alignment = spec.align;
                    var lrt = bp.label.rectTransform;
                    if (lrt != null)
                    {
                        lrt.pivot = spec.pivot;
                        lrt.anchoredPosition = spec.offset;
                        lrt.sizeDelta = spec.boxSize;
                    }
                }
            }

            // Map Node icons stay visible above the clouds; compact badge label shows only while LOCKED
            foreach (var node in _nodes)
            {
                if (!_nodePins.TryGetValue(node.Id, out var pin) || pin.rt == null) continue;
                if (pin.icon != null)
                    pin.icon.sprite = node.Unlocked ? GetNodeUnlockedSprite() : GetNodeLockedSprite();
                if (pin.ring != null)
                    pin.ring.gameObject.SetActive(!node.Unlocked);
                if (pin.label != null)
                {
                    string nLabel = ru
                        ? (node.Sector == "south" ? "Узел (Юг)" : "Узел (Север)")
                        : (node.Sector == "south" ? "South Node" : "North Node");
                    float pillW = ru ? (node.Sector == "south" ? 86f : 106f) : 96f;
                    pin.label.text = nLabel;
                    if (pin.labelPillRt != null)
                        pin.labelPillRt.sizeDelta = new Vector2(pillW, 20f);
                    if (pin.label.rectTransform != null)
                        pin.label.rectTransform.sizeDelta = new Vector2(pillW - 8f, 18f);
                }
                if (pin.labelHolder != null)
                    pin.labelHolder.SetActive(!node.Unlocked);
                else if (pin.label != null)
                    pin.label.gameObject.SetActive(!node.Unlocked);
            }
        }

        static void UpdateSingleFogVisibility(CanvasGroup cg, RectTransform imgRt, string sector, bool unlocked)
        {
            if (cg == null) return;
            if (!unlocked)
            {
                _pendingFogRevealQueue.Remove(sector);
                _pendingFogRevealStart.Remove(sector);
                cg.gameObject.SetActive(true);
                cg.alpha = 1f;
                if (imgRt != null)
                {
                    imgRt.localScale = Vector3.one;
                    imgRt.localPosition = Vector3.zero;
                }
                return;
            }
            if (_pendingFogRevealQueue.Contains(sector) || _pendingFogRevealStart.ContainsKey(sector))
            {
                cg.gameObject.SetActive(true);
                return;
            }
            cg.alpha = 0f;
            cg.gameObject.SetActive(false);
        }

        static void AnimateMapOverlay(MapViewModel vm)
        {
            if (!Alive(_belowOverlayGo) || !Alive(_markerOverlayGo)) return;
            float t = Time.unscaledTime;

            // Start any queued reveal animations after a brief 0.28s beat so Beatrix sees the thick clouds part live!
            if (_pendingFogRevealQueue.Count > 0)
            {
                foreach (var sec in _pendingFogRevealQueue)
                    _pendingFogRevealStart[sec] = t + FogRevealHoldDelay;
                _pendingFogRevealQueue.Clear();
            }

            AnimateFogCloud(_fogSouthGroup, _fogSouthImgRt, "south", t, 0f);
            AnimateFogCloud(_fogNorthGroup, _fogNorthImgRt, "north", t, 2.1f);

            // Inverse-zoom marker scaling matching SR2's native map markers
            float markerScale = 1f;
            try
            {
                float zoom = vm != null ? vm.MapZoom : 1f;
                float nativeSz = MapUtils.ComputeMarkerSize(zoom);
                if (float.IsFinite(nativeSz) && nativeSz > 0.05f)
                    markerScale = Mathf.Clamp(nativeSz, 0.55f, 2.25f);
                else
                    markerScale = Mathf.Clamp(1f / Mathf.Max(0.45f, zoom), 0.55f, 2.25f);
            }
            catch { }

            Vector3 mScaleVec = Vector3.one * markerScale;
            if (_islandTitleRt != null) _islandTitleRt.localScale = Vector3.one * Mathf.Clamp(markerScale * 0.95f, 0.65f, 1.85f);
            if (_consPortalPin.rt != null) _consPortalPin.rt.localScale = mScaleVec;
            if (_returnPortalPin.rt != null) _returnPortalPin.rt.localScale = mScaleVec;

            foreach (var bp in _biomePins)
                if (bp.rt != null && bp.rt.gameObject.activeSelf)
                    bp.rt.localScale = Vector3.one * (markerScale * 0.88f);

            // Pulse locked Map Node beacons smoothly (unlocked star icons render slightly more compact beside biomes)
            foreach (var node in _nodes)
            {
                if (!_nodePins.TryGetValue(node.Id, out var pin) || pin.rt == null) continue;
                pin.rt.localScale = node.Unlocked ? (mScaleVec * 0.86f) : mScaleVec;
                if (!node.Unlocked && pin.ring != null && pin.ring.gameObject.activeSelf)
                {
                    float phase = (t * 0.85f + (node.Sector == "south" ? 0f : 0.45f)) % 1f;
                    float sc = Mathf.Lerp(0.75f, 1.65f, phase);
                    pin.ring.rectTransform.localScale = Vector3.one * sc;
                    pin.ring.color = new Color(0.28f, 0.94f, 1.00f, (1f - phase) * 0.85f);
                }
            }
        }

        static void AnimateFogCloud(CanvasGroup cg, RectTransform imgRt, string sector, float now, float phaseOfs)
        {
            if (cg == null || imgRt == null || !cg.gameObject.activeSelf) return;

            if (_pendingFogRevealStart.TryGetValue(sector, out float startT))
            {
                // Brief dramatic beat before clouds billow outward and dissolve
                if (now < startT)
                {
                    cg.alpha = 1f;
                    float hb = 1.0f + 0.012f * Mathf.Sin(now * 0.75f + phaseOfs);
                    imgRt.localScale = new Vector3(hb, hb, 1f);
                    imgRt.localPosition = Vector3.zero;
                    return;
                }

                float u = Mathf.Clamp01((now - startT) / FogRevealDuration);
                float ease = 1f - (1f - u) * (1f - u) * (1f - u);
                // Hold full density briefly as clouds begin sliding apart, then dissolve smoothly to 0
                float fadeT = SmoothRange(0.12f, 1.0f, u);
                cg.alpha = Mathf.Lerp(1f, 0f, fadeT);
                imgRt.localScale = Vector3.one * Mathf.Lerp(1.0f, 1.24f, ease);
                float dir = sector == "north" ? 1f : -1f;
                imgRt.localPosition = new Vector3(dir * 26f * ease, dir * 34f * ease, 0f);
                if (u >= 1f)
                {
                    _pendingFogRevealStart.Remove(sector);
                    cg.alpha = 0f;
                    imgRt.localPosition = Vector3.zero;
                    imgRt.localScale = Vector3.one;
                    cg.gameObject.SetActive(false);
                }
                return;
            }

            // Gentle alive cloud breathing & subtle drift on child CloudArt (keeps outer stretched rect exact!)
            float breathe = 1.0f + 0.012f * Mathf.Sin(now * 0.75f + phaseOfs);
            imgRt.localScale = new Vector3(breathe, breathe, 1f);
            imgRt.localPosition = new Vector3(Mathf.Sin(now * 0.45f + phaseOfs) * 2.5f, Mathf.Cos(now * 0.35f + phaseOfs) * 1.8f, 0f);
        }

        // ------------------------------------------------------------------ Dev Command (`island map ...`)

        public static string HandleDevCmd(string arg)
        {
            EnsureNodeDefinitionsLoaded();
            EnsureUnlocksSynced();

            string raw = (arg ?? "").Trim();
            var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string sub = parts.Length > 0 ? parts[0].ToLowerInvariant() : "status";

            switch (sub)
            {
                case "status":
                case "info":
                    return BuildStatusLine();

                case "unlock":
                {
                    string which = parts.Length > 1 ? parts[1].ToLowerInvariant() : "all";
                    int unlocked = 0;
                    foreach (var n in _nodes)
                    {
                        if (which == "all" || string.Equals(n.Id, NormalizeNodeId(which), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(n.Sector, which, StringComparison.OrdinalIgnoreCase))
                        {
                            UnlockNode(n, playEffects: true, autoOpenMap: false);
                            unlocked++;
                        }
                    }
                    return $"island map unlock '{which}': {unlocked} node(s) activated | {BuildStatusLine()}";
                }

                case "interact":
                {
                    string target = parts.Length > 1 ? parts[1] : "south";
                    string norm = NormalizeNodeId(target);
                    MapNodeState hit = null;
                    foreach (var n in _nodes)
                        if (string.Equals(n.Id, norm, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(n.Sector, target, StringComparison.OrdinalIgnoreCase))
                        { hit = n; break; }
                    if (hit == null) return $"island map interact: unknown node '{target}' (use south|north)";
                    if (!hit.Unlocked)
                    {
                        UnlockNode(hit, playEffects: true, autoOpenMap: true);
                        return $"island map interact '{hit.Id}': unlocked + scheduled auto-open M map in {AutoOpenMapDelay:0.00}s";
                    }
                    hit.PulseStartTime = Time.time;
                    PlaySoftChime(hit.WorldPos + Vector3.up * 2.0f);
                    bool opened = OpenNativeMapCenteredOnIsland();
                    return $"island map interact '{hit.Id}': already unlocked -> opened M map centered on island (ok={opened})";
                }

                case "reset":
                case "lock":
                {
                    if (!string.IsNullOrEmpty(_activeSaveKey) && _unlocksBySave.TryGetValue(_activeSaveKey, out var set))
                    {
                        set.Clear();
                        SaveUnlocksFile();
                    }
                    _pendingAutoOpenMapAt = -1f;
                    _pendingFogRevealQueue.Clear();
                    _pendingFogRevealStart.Clear();
                    foreach (var n in _nodes)
                    {
                        n.Unlocked = false;
                        ApplyNodeVisualState(n);
                    }
                    RefreshMapOverlayVisibility();
                    return $"island map reset: all nodes locked for save '{_activeSaveKey}'";
                }

                case "tp":
                case "go":
                {
                    string target = parts.Length > 1 ? parts[1] : "south";
                    if (!ClassicIsland.Built) return "island map tp: island not built";
                    if (!TryGetNodePosition(target, out var wp, out float nyaw))
                        return $"island map tp: unknown node '{target}' (use south|north)";
                    // Stand 4.2 m in front of the Map Node facing straight at it!
                    Vector3 fwd = Quaternion.Euler(0f, nyaw, 0f) * Vector3.forward;
                    Vector3 standLocal = (wp - ClassicIsland.IslandOrigin) + fwd * 4.2f;
                    Vector3 dest = wp + fwd * 4.2f + Vector3.up * 0.25f;
                    if (ClassicIsland.SampleIslandGround(standLocal, out var gh, out _))
                        dest = gh + Vector3.up * 0.25f;
                    float faceNodeYaw = (nyaw + 180f) % 360f;
                    ClassicIsland.WarpPlayer(dest, faceNodeYaw, true);
                    return $"island map tp {NormalizeNodeId(target)} -> ({dest.x:F1},{dest.y:F1},{dest.z:F1}) facing node ({wp.x:F1},{wp.y:F1},{wp.z:F1})";
                }

                case "open":
                {
                    _forceDiscoverUntil = Time.unscaledTime + 4.0f;
                    _nextMapScan = 0f;
                    try
                    {
                        var root = Object.FindObjectOfType<MapUIRoot>();
                        if (root != null) { root.OpenMap(); return "island map open: MapUIRoot.OpenMap()"; }
                        var md = SceneContext.Instance != null ? SceneContext.Instance.MapDirector : null;
                        if (md != null) { md.OpenMap(); return "island map open: MapDirector.OpenMap()"; }
                    }
                    catch (Exception e) { return "island map open error: " + e.Message; }
                    return "island map open: MapUIRoot/MapDirector not found";
                }

                case "dump":
                    return DumpDiagnostics();

                default:
                    return "island map [status | unlock south|north|all | interact south|north | reset | tp south|north | open | dump]";
            }
        }

        static string BuildStatusLine()
        {
            var sb = new StringBuilder();
            sb.Append($"mapNodes={_nodes.Count} unlocked={CountUnlocked()}/{_nodes.Count} save='{_activeSaveKey}'");
            sb.Append($" mapOpen={_wasMapOpen} panBounds={_panBoundsExpanded}({_panBoundsStrategy})");
            sb.Append($" art={(Res.Bytes("island_map_art.png") != null ? "embedded" : "procedural")}");
            foreach (var n in _nodes)
            {
                float d = U.Player != null && n.Root != null ? Vector3.Distance(U.Player.transform.position, n.WorldPos) : -1f;
                sb.Append($" | {n.Id}[{n.Sector}]:{(n.Unlocked ? "OPEN" : "LOCKED")}({(n.UsingNativeVisual ? "native" : "sculpt")})@({n.WorldPos.x:0.0},{n.WorldPos.y:0.0},{n.WorldPos.z:0.0}) d={d:0.0}m");
            }
            return sb.ToString();
        }

        static string DumpDiagnostics()
        {
            // Force a fresh Resources.FindObjectsOfTypeAll<MapUI>() probe for authoritative diagnostic reporting
            var foundNow = FindActiveMapUi(forceRefresh: true);
            var sb = new StringBuilder();
            sb.AppendLine("=== ClassicIslandMap Diagnostics ===");
            sb.AppendLine(BuildStatusLine());
            sb.AppendLine($"unlockFile={UnlocksFilePath} exists={File.Exists(UnlocksFilePath)} schema=v{UnlocksSchemaVersion}");
            ResolveInteractActions();
            sb.AppendLine($"nativeTemplate={(_nativeTemplate != null)} nativeCue={(_nativeUnlockCue != null ? _nativeUnlockCue.name : "none")} animHash={_nativeActivateParamHash} interactActions={_interactActions.Count} modalBlocked={HasOpenModalUi()}");

            // Enumerate all MapUI instances in memory so any skipped candidate is immediately explained
            try
            {
                var allUi = Resources.FindObjectsOfTypeAll<MapUI>();
                sb.AppendLine($"MapUI.FindObjectsOfTypeAll count={allUi.Length} cachedLive={_mapUiCandidates.Count} activeFound={(foundNow != null)}");
                for (int i = 0; i < allUi.Length; i++)
                {
                    var u = allUi[i];
                    if (!U.Alive(u)) { sb.AppendLine($"  [{i}] null/collected"); continue; }
                    var sc = u.gameObject.scene;
                    var def = GetActiveMapDefinition(u);
                    sb.AppendLine($"  [{i}] name={u.name} scene='{sc.name}' valid={sc.IsValid()} loaded={sc.isLoaded} active={u.gameObject.activeInHierarchy} hasMap={(u._map != null)} hasVm={(u._viewModel != null)} page={(def != null ? def.name : "null")}");
                }
            }
            catch (Exception e) { sb.AppendLine("  MapUI enum error: " + e.Message); }

            var ui = U.Alive(foundNow) ? foundNow : _activeMapUi;
            if (U.Alive(ui))
            {
                var map = ui._map;
                var vm = ui._viewModel;
                var def = GetActiveMapDefinition(ui);
                sb.AppendLine($"ActiveMapUI active={ui.gameObject.activeInHierarchy} page={(def != null ? def.name : "null")} isHost={IsHostMapPage(ui)}");
                if (vm != null)
                {
                    sb.AppendLine($"VM zoom={vm.MapZoom:0.###} anchor={vm.MapAnchor} viewport={vm._viewportSize}");
                    sb.AppendLine($"VM origMapRect={_origMapRect} curMapRect={vm._mapRect}");
                    sb.AppendLine($"VM origFullRect={_origFullMapRect} curFullRect={vm._fullMapRect}");
                    sb.AppendLine($"VM origWorldRect={_origWorldRect} curWorldRect={vm._worldRect}");
                }
                if (map != null && map._rectTransform != null)
                {
                    Vector3 pc = map.GetMapPosition(ClassicIsland.WorldOrigin, map._rectTransform);
                    Vector3 pe = map.GetMapPosition(ClassicIsland.WorldOrigin + new Vector3(ClassicIsland.WorldRadius, 0f, 0f), map._rectTransform);
                    Vector3 pn = map.GetMapPosition(ClassicIsland.WorldOrigin + new Vector3(0f, 0f, ClassicIsland.WorldRadius), map._rectTransform);
                    sb.AppendLine($"Map.GetMapPosition center={pc} east={pe} north={pn} mapRtRect={map._rectTransform.rect}");
                }
                string belowPos = _belowOverlayRt != null ? _belowOverlayRt.localPosition.ToString() : "null";
                string belowSz = _belowOverlayRt != null ? _belowOverlayRt.sizeDelta.ToString() : "null";
                sb.AppendLine($"Overlay below={(_belowOverlayGo != null ? $"active={_belowOverlayGo.activeInHierarchy} pos={belowPos} size={belowSz}" : "null")} markers={(_markerOverlayGo != null ? $"active={_markerOverlayGo.activeInHierarchy} children={_markerOverlayGo.transform.childCount}" : "null")} langRu={_overlayLangRu}");
                sb.AppendLine(FormatFogDiag("fogSouth", _fogSouthGroup, _fogSouthRt, _fogSouthOpaquePct) + " | " + FormatFogDiag("fogNorth", _fogNorthGroup, _fogNorthRt, _fogNorthOpaquePct));
                if (ui._playerMarker != null)
                    sb.AppendLine($"PlayerMarker active={ui._playerMarker.gameObject.activeInHierarchy} localPos={ui._playerMarker.transform.localPosition}");
            }
            else
            {
                sb.AppendLine("MapUI: currently closed");
            }
            try
            {
                Directory.CreateDirectory(Diag.Dir);
                File.WriteAllText(Path.Combine(Diag.Dir, "islandmap.txt"), sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
            return sb.ToString().Replace("\r\n", " | ").Replace("\n", " | ");
        }

        static string FormatFogDiag(string label, CanvasGroup cg, RectTransform rt, int opaquePct)
        {
            if (cg == null || rt == null) return $"{label}(null)";
            var r = rt.rect;
            var sc = rt.localScale;
            return $"{label}(active={cg.gameObject.activeInHierarchy}, cgAlpha={cg.alpha:0.00}, rectW={r.width:0.0}, rectH={r.height:0.0}, scale=({sc.x:0.00},{sc.y:0.00},{sc.z:0.00}), texOpaque={opaquePct}%)";
        }

        // ------------------------------------------------------------------ Procedural 3D Geometry (Pedestal, Rings, Beam)

        static T KeepAsset<T>(T obj) where T : Object
        {
            if (obj == null) return null;
            obj.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(obj);
            return obj;
        }

        /// <summary>12-sided sculpted ancient stone pedestal with -0.55m subterranean footing skirt & recessed dish.</summary>
        static Mesh GetPedestalMesh()
        {
            if (_pedestalMesh != null) return _pedestalMesh;
            const int seg = 12;
            // Profile (radius, y) from buried base skirt (-0.55m) up to dish rim (1.40m) and recessed dish center (1.28m)
            (float r, float y)[] prof =
            {
                (1.12f, -0.55f),
                (1.10f,  0.05f),
                (0.96f,  0.22f),
                (0.94f,  0.42f),
                (0.72f,  0.54f),
                (0.58f,  0.96f),
                (0.68f,  1.24f),
                (0.76f,  1.38f),
                (0.58f,  1.40f),
                (0.46f,  1.28f),
                (0.01f,  1.26f),
            };
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            float vAccum = 0f;
            for (int p = 0; p < prof.Length; p++)
            {
                if (p > 0)
                {
                    float dr = prof[p].r - prof[p - 1].r;
                    float dy = prof[p].y - prof[p - 1].y;
                    vAccum += Mathf.Sqrt(dr * dr + dy * dy) * 0.45f;
                }
                for (int i = 0; i <= seg; i++)
                {
                    float a = 2f * Mathf.PI * i / seg;
                    verts.Add(new Vector3(Mathf.Cos(a) * prof[p].r, prof[p].y, Mathf.Sin(a) * prof[p].r));
                    uvs.Add(new Vector2(i / (float)seg * 2f, vAccum));
                }
            }
            int stride = seg + 1;
            for (int p = 0; p < prof.Length - 1; p++)
            {
                for (int i = 0; i < seg; i++)
                {
                    int a = p * stride + i;
                    int b = a + 1;
                    int c = a + stride;
                    int d = c + 1;
                    // Unity LH CW outward winding
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }

            var m = new Mesh { name = "ClassicSlimes_MapNodePedestal" };
            m.vertices = verts.ToArray();
            m.uv = uvs.ToArray();
            m.triangles = tris.ToArray();
            m.RecalculateNormals();
            m.RecalculateBounds();
            m.RecalculateTangents();
            _pedestalMesh = KeepAsset(m);
            return _pedestalMesh;
        }

        static Mesh BuildTorusMesh(string name, float majorR, float minorR, int majorSeg, int minorSeg)
        {
            var verts = new List<Vector3>((majorSeg + 1) * (minorSeg + 1));
            var norms = new List<Vector3>((majorSeg + 1) * (minorSeg + 1));
            var uvs = new List<Vector2>((majorSeg + 1) * (minorSeg + 1));
            var tris = new List<int>(majorSeg * minorSeg * 6);

            for (int i = 0; i <= majorSeg; i++)
            {
                float u = i / (float)majorSeg;
                float phi = u * Mathf.PI * 2f;
                float cp = Mathf.Cos(phi), sp = Mathf.Sin(phi);
                Vector3 center = new Vector3(cp * majorR, 0f, sp * majorR);
                for (int j = 0; j <= minorSeg; j++)
                {
                    float v = j / (float)minorSeg;
                    float theta = v * Mathf.PI * 2f;
                    float ct = Mathf.Cos(theta), st = Mathf.Sin(theta);
                    Vector3 n = new Vector3(cp * ct, st, sp * ct);
                    verts.Add(center + n * minorR);
                    norms.Add(n);
                    uvs.Add(new Vector2(u * 4f, v));
                }
            }
            int stride = minorSeg + 1;
            for (int i = 0; i < majorSeg; i++)
            {
                for (int j = 0; j < minorSeg; j++)
                {
                    int a = i * stride + j;
                    int b = a + stride;
                    int c = a + 1;
                    int d = b + 1;
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }
            var m = new Mesh { name = name };
            m.vertices = verts.ToArray();
            m.normals = norms.ToArray();
            m.uv = uvs.ToArray();
            m.triangles = tris.ToArray();
            m.RecalculateBounds();
            m.RecalculateTangents();
            return KeepAsset(m);
        }

        static Mesh GetCollarRingMesh()
        {
            if (_collarRingMesh == null) _collarRingMesh = BuildTorusMesh("ClassicSlimes_MapCollar", 0.56f, 0.085f, 32, 12);
            return _collarRingMesh;
        }

        static Mesh GetOrbitRingAMesh()
        {
            if (_orbitRingAMesh == null) _orbitRingAMesh = BuildTorusMesh("ClassicSlimes_MapOrbitA", 0.78f, 0.028f, 36, 10);
            return _orbitRingAMesh;
        }

        static Mesh GetOrbitRingBMesh()
        {
            if (_orbitRingBMesh == null) _orbitRingBMesh = BuildTorusMesh("ClassicSlimes_MapOrbitB", 0.96f, 0.022f, 36, 10);
            return _orbitRingBMesh;
        }

        static Mesh GetPulseRingMesh()
        {
            if (_pulseRingMesh == null) _pulseRingMesh = BuildTorusMesh("ClassicSlimes_MapPulse", 1.00f, 0.045f, 44, 10);
            return _pulseRingMesh;
        }

        /// <summary>Flat ground-hugging concentric holographic locator ring (UV.x = angle [0..1], UV.y = radial [0..1]).</summary>
        static Mesh GetGroundRingMesh()
        {
            if (_groundRingMesh != null) return _groundRingMesh;
            const int seg = 48;
            const float rIn = 1.18f, rOut = 1.72f;
            var verts = new Vector3[(seg + 1) * 2];
            var norms = new Vector3[(seg + 1) * 2];
            var uvs = new Vector2[(seg + 1) * 2];
            var tris = new int[seg * 6];
            for (int i = 0; i <= seg; i++)
            {
                float u = i / (float)seg;
                float a = u * Mathf.PI * 2f;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                verts[i] = new Vector3(ca * rIn, 0f, sa * rIn);
                norms[i] = Vector3.up;
                uvs[i] = new Vector2(u, 0f);
                verts[i + seg + 1] = new Vector3(ca * rOut, 0f, sa * rOut);
                norms[i + seg + 1] = Vector3.up;
                uvs[i + seg + 1] = new Vector2(u, 1f);
            }
            for (int i = 0; i < seg; i++)
            {
                int a = i, b = i + 1, c = i + seg + 1, d = c + 1;
                // Unity LH CW upward-facing winding (+Y normal)
                tris[i * 6 + 0] = a; tris[i * 6 + 1] = c; tris[i * 6 + 2] = b;
                tris[i * 6 + 3] = b; tris[i * 6 + 4] = c; tris[i * 6 + 5] = d;
            }
            var m = new Mesh { name = "ClassicSlimes_MapGroundHoloRing" };
            m.vertices = verts;
            m.normals = norms;
            m.uv = uvs;
            m.triangles = tris;
            m.RecalculateBounds();
            _groundRingMesh = KeepAsset(m);
            return _groundRingMesh;
        }

        /// <summary>Open-ended tapered holographic sky beacon cylinder (UV.y 0 -> 1 vertical fade).</summary>
        static Mesh GetBeaconBeamMesh()
        {
            if (_beaconBeamMesh != null) return _beaconBeamMesh;
            const int seg = 20;
            const float rBot = 0.42f, rTop = 1.15f, h = 22f;
            var verts = new Vector3[(seg + 1) * 2];
            var uvs = new Vector2[(seg + 1) * 2];
            var tris = new int[seg * 6];
            for (int i = 0; i <= seg; i++)
            {
                float u = i / (float)seg;
                float a = u * Mathf.PI * 2f;
                float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                verts[i] = new Vector3(ca * rBot, 0f, sa * rBot);
                uvs[i] = new Vector2(u * 2f, 0f);
                verts[i + seg + 1] = new Vector3(ca * rTop, h, sa * rTop);
                uvs[i + seg + 1] = new Vector2(u * 2f, 1f);
            }
            for (int i = 0; i < seg; i++)
            {
                int a = i, b = i + 1, c = i + seg + 1, d = c + 1;
                tris[i * 6 + 0] = a; tris[i * 6 + 1] = c; tris[i * 6 + 2] = b;
                tris[i * 6 + 3] = b; tris[i * 6 + 4] = c; tris[i * 6 + 5] = d;
            }
            var m = new Mesh { name = "ClassicSlimes_MapBeaconBeam" };
            m.vertices = verts;
            m.uv = uvs;
            m.triangles = tris;
            m.RecalculateNormals();
            m.RecalculateBounds();
            _beaconBeamMesh = KeepAsset(m);
            return _beaconBeamMesh;
        }

        // ------------------------------------------------------------------ Node Materials

        static Material GetEmitterCollarMaterial()
        {
            if (U.Alive(_emitterCollarMat)) return _emitterCollarMat;
            var m = Mat.Clone("IslandMapCollar", "DefaultHDMaterial", "Newbuck");
            if (m == null) m = Mat.CloneByShader("IslandMapCollar", "HDRP/Lit");
            if (m == null) return null;
            m.Flt("_SurfaceType", 0f);
            m.Flt("_AlphaCutoffEnable", 0f);
            m.Kw("_ALPHATEST_ON", false);
            m.Kw("_MASKMAP", false);
            if (m.HasProperty("_MaskMap")) m.SetTexture("_MaskMap", null);
            m.Col("_BaseColor", new Color(0.18f, 0.42f, 0.54f, 1f));
            m.Flt("_Metallic", 0.72f);
            m.Flt("_MetallicRemapMin", 0.72f);
            m.Flt("_MetallicRemapMax", 0.72f);
            m.Flt("_Smoothness", 0.78f);
            m.Flt("_SmoothnessRemapMin", 0.78f);
            m.Flt("_SmoothnessRemapMax", 0.78f);
            m.Col("_EmissiveColor", new Color(0.14f, 0.72f, 0.92f, 1f));
            m.Col("_EmissiveColorLDR", new Color(0.14f, 0.72f, 0.92f, 1f));
            m.Flt("_UseEmissiveIntensity", 0f);
            m.renderQueue = 2225;
            Visuals.Mats["IslandMapCollar"] = m;
            _emitterCollarMat = Mat.Track(m);
            return _emitterCollarMat;
        }

        static Material CreateNodeHologramMaterial(string key)
        {
            if (Visuals.Mats.TryGetValue(key, out var cached) && U.Alive(cached))
                return cached;
            var src = Visuals.HoloMat;
            Material m;
            if (src != null)
            {
                m = new Material(src) { name = "ClassicSlimes_" + key, hideFlags = HideFlags.DontUnloadUnusedAsset };
            }
            else
            {
                m = Mat.Clone(key, "DefaultHDParticleMaterial");
                if (m == null) m = Mat.CloneByShader(key, "HDRP/Unlit");
            }
            if (m == null) return null;
            var holoTex = Res.Tex("fx_quantumHolo", true);
            if (holoTex == null) holoTex = Gfx.ScanlineTex;
            m.Tx("_UnlitColorMap", holoTex);
            m.Col("_UnlitColor", new Color(0.25f, 1.48f, 1.98f, 0.94f));
            m.Flt("_SurfaceType", 1f);
            m.Flt("_BlendMode", 0f);
            m.Kw("_SURFACE_TYPE_TRANSPARENT", true);
            m.Flt("_DoubleSidedEnable", 1f);
            m.Kw("_DOUBLESIDED_ON", true);
            m.Flt("_CullMode", 0f);
            m.Flt("_ZWrite", 0f);
            m.renderQueue = 3010;
            Visuals.Mats[key] = m;
            return Mat.Track(m);
        }

        static Material CreateNodeBeaconMaterial(string key)
        {
            if (Visuals.Mats.TryGetValue(key, out var cached) && U.Alive(cached))
                return cached;
            var m = Mat.Clone(key, "DefaultHDParticleMaterial");
            if (m == null) m = Mat.CloneByShader(key, "HDRP/Unlit");
            if (m == null) return null;
            var gradTex = Gfx.Generated("mapBeaconGrad", 32, 128, (x, y) =>
            {
                float v = y / 127f;
                float u = x / 31f;
                float fade = Mathf.Pow(Mathf.Clamp01(1f - v), 1.65f) * Mathf.Clamp01(v * 14f);
                float stripe = 0.72f + 0.28f * Mathf.Sin(u * Mathf.PI * 8f);
                float scan = 0.85f + 0.15f * Mathf.Sin(v * Mathf.PI * 26f);
                float a = Mathf.Clamp01(fade * stripe * scan);
                return new Color(1f, 1f, 1f, a);
            }, false);
            gradTex.wrapMode = TextureWrapMode.Clamp;
            m.Tx("_UnlitColorMap", gradTex);
            m.Col("_UnlitColor", new Color(0.24f, 1.05f, 1.35f, 0.34f));
            m.Flt("_SurfaceType", 1f);
            m.Flt("_BlendMode", 1f); // Additive glow beam
            m.Kw("_SURFACE_TYPE_TRANSPARENT", true);
            m.Kw("_BLENDMODE_ADD", true);
            m.Flt("_DoubleSidedEnable", 1f);
            m.Kw("_DOUBLESIDED_ON", true);
            m.Flt("_CullMode", 0f);
            m.Flt("_ZWrite", 0f);
            m.renderQueue = 3005;
            Visuals.Mats[key] = m;
            return Mat.Track(m);
        }

        static Material CreateNodeGroundRingMaterial(string key)
        {
            if (Visuals.Mats.TryGetValue(key, out var cached) && U.Alive(cached))
                return cached;
            var m = Mat.Clone(key, "DefaultHDParticleMaterial");
            if (m == null) m = Mat.CloneByShader(key, "HDRP/Unlit");
            if (m == null) return null;
            var ringTex = Gfx.Generated("mapNodeGroundRingTex", 128, 32, (x, y) =>
            {
                float u = x / 127f;
                float v = y / 31f; // 0 = inner edge, 1 = outer edge
                float outerBand = Mathf.Exp(-Mathf.Pow((v - 0.78f) / 0.11f, 2f));
                float innerBand = Mathf.Exp(-Mathf.Pow((v - 0.24f) / 0.08f, 2f)) * 0.75f;
                float softGlow = Mathf.Exp(-Mathf.Pow((v - 0.52f) / 0.30f, 2f)) * 0.24f;
                // 8 subtle segmented holographic arcs on the outer ring, 16 fine ticks on the inner ring
                float segOuter = 0.38f + 0.62f * SmoothRange(0.18f, 0.42f, Mathf.Abs(Mathf.Sin(u * Mathf.PI * 8f)));
                float segInner = 0.50f + 0.50f * SmoothRange(0.25f, 0.55f, Mathf.Abs(Mathf.Sin(u * Mathf.PI * 16f)));
                float edgeFade = SmoothRange(0.02f, 0.12f, v) * SmoothRange(0.02f, 0.12f, 1f - v);
                float a = Mathf.Clamp01((outerBand * segOuter + innerBand * segInner + softGlow) * edgeFade);
                return new Color(1f, 1f, 1f, a);
            }, false);
            ringTex.wrapMode = TextureWrapMode.Repeat;
            m.Tx("_UnlitColorMap", ringTex);
            m.Col("_UnlitColor", new Color(0.22f, 1.18f, 1.48f, 0.58f));
            m.Flt("_SurfaceType", 1f);
            m.Flt("_BlendMode", 1f); // Additive holographic ring
            m.Kw("_SURFACE_TYPE_TRANSPARENT", true);
            m.Kw("_BLENDMODE_ADD", true);
            m.Flt("_DoubleSidedEnable", 1f);
            m.Kw("_DOUBLESIDED_ON", true);
            m.Flt("_CullMode", 0f);
            m.Flt("_ZWrite", 0f);
            m.renderQueue = 3006;
            Visuals.Mats[key] = m;
            return Mat.Track(m);
        }

        // ------------------------------------------------------------------ UI Sprites, Fog Clouds & Fonts

        static Sprite WrapSprite(string name, Texture2D tex)
        {
            if (tex == null) return null;
            tex.name = "ClassicSlimes_" + name;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            KeepAsset(tex);
            var sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
            sp.name = "ClassicSlimes_" + name;
            return KeepAsset(sp);
        }

        static Sprite GetIslandMapArtSprite()
        {
            var embedded = Res.Sprite("island_map_art");
            if (embedded != null) return embedded;
            if (_fallbackArtSprite != null) return _fallbackArtSprite;

            // Procedural painted cartographic fallback from MinimapHeights (never a blank square!)
            const int N = 256;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            var px = new Color[N * N];
            int grid = ClassicIsland.MinimapGridSize;
            var heights = ClassicIsland.MinimapHeights;
            bool hasGrid = grid >= 8 && heights != null && heights.Length >= grid * grid;

            for (int y = 0; y < N; y++)
            {
                float ny = y / (float)(N - 1);
                for (int x = 0; x < N; x++)
                {
                    float nx = x / (float)(N - 1);
                    float h = -10f;
                    if (hasGrid)
                    {
                        float gx = nx * (grid - 1);
                        float gz = ny * (grid - 1);
                        int ix0 = Mathf.Clamp((int)gx, 0, grid - 1);
                        int iz0 = Mathf.Clamp((int)gz, 0, grid - 1);
                        int ix1 = Mathf.Min(ix0 + 1, grid - 1);
                        int iz1 = Mathf.Min(iz0 + 1, grid - 1);
                        float fx = gx - ix0, fz = gz - iz0;
                        float h00 = heights[iz0 * grid + ix0];
                        float h10 = heights[iz0 * grid + ix1];
                        float h01 = heights[iz1 * grid + ix0];
                        float h11 = heights[iz1 * grid + ix1];
                        h = Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fz);
                    }
                    else
                    {
                        float dx = (nx - 0.5f) * 2f, dy = (ny - 0.5f) * 2f;
                        float r = Mathf.Sqrt(dx * dx + dy * dy);
                        h = r < 0.85f ? (0.85f - r) * 45f : -5f;
                    }

                    if (h <= -0.5f)
                    {
                        float foam = Mathf.Clamp01(1f - Mathf.Abs(h + 0.5f) / 3.5f);
                        px[y * N + x] = new Color(0.75f, 0.96f, 0.98f, foam * 0.45f);
                    }
                    else
                    {
                        Color col = h < 3.5f
                            ? new Color(0.92f, 0.84f, 0.58f, 1f)
                            : h < 18f
                                ? Color.Lerp(new Color(0.32f, 0.72f, 0.38f, 1f), new Color(0.42f, 0.78f, 0.42f, 1f), (h - 3.5f) / 14.5f)
                                : h < 36f
                                    ? Color.Lerp(new Color(0.45f, 0.74f, 0.44f, 1f), new Color(0.76f, 0.68f, 0.78f, 1f), (h - 18f) / 18f)
                                    : new Color(0.88f, 0.80f, 0.92f, 1f);
                        px[y * N + x] = col;
                    }
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _fallbackArtSprite = WrapSprite("IslandMapFallbackArt", tex);
            return _fallbackArtSprite;
        }

        /// <summary>GLSL-style Hermite smoothstep mapping [edge0..edge1] -> [0..1] (unlike Unity Mathf.SmoothStep!).</summary>
        static float SmoothRange(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(1e-5f, edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        /// <summary>
        /// Generates rich, unmistakably opaque SR2-styled white-lavender cumulus Fog-of-War cloud bank sprites
        /// covering either the South or North half of Classic Island (alpha = 0.99..1.00 across the entire locked
        /// landmass interior, feathering smoothly to 0.0 ONLY outside the coastline inside FogCloudPad = 0.24).
        /// </summary>
        static Sprite GetFogCloudSprite(bool isNorth)
        {
            if (isNorth && _fogNorthSprite != null) return _fogNorthSprite;
            if (!isNorth && _fogSouthSprite != null) return _fogSouthSprite;

            const int N = 384;
            const float Span = 1f + 2f * FogCloudPad; // 1.48f
            static float ToFog(float islandUv) => (islandUv + FogCloudPad) / Span;

            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            var px = new Color[N * N];

            // Hand-sculpted 3-tier cumulus layout matched to island_map_art.png coastline silhouette:
            // tier 0 = opaque interior blanket, tier 1 = scalloped coastline & undulating seam front, tier 2 = sunlit crown billows
            (float ix, float iy, float rx, float ry, int tier)[] rawPuffs = isNorth
                ? new[]
                {
                    // Solid opaque interior cloud bank (completely hides northern island terrain, iy=0.52..0.92, ix=0.04..0.99)
                    (0.16f, 0.64f, 0.165f, 0.125f, 0),
                    (0.32f, 0.67f, 0.175f, 0.135f, 0),
                    (0.50f, 0.68f, 0.185f, 0.140f, 0),
                    (0.68f, 0.69f, 0.175f, 0.135f, 0),
                    (0.84f, 0.65f, 0.165f, 0.125f, 0),
                    (0.24f, 0.78f, 0.160f, 0.125f, 0),
                    (0.44f, 0.82f, 0.175f, 0.130f, 0),
                    (0.64f, 0.80f, 0.165f, 0.125f, 0),
                    (0.35f, 0.89f, 0.140f, 0.095f, 0),
                    (0.55f, 0.88f, 0.140f, 0.095f, 0),

                    // Outer coastline billowing perimeter puffs (organic varied sizes, zero straight edges)
                    (0.05f, 0.59f, 0.115f, 0.092f, 1),
                    (0.08f, 0.70f, 0.120f, 0.098f, 1),
                    (0.15f, 0.80f, 0.115f, 0.092f, 1),
                    (0.26f, 0.89f, 0.112f, 0.085f, 1),
                    (0.41f, 0.92f, 0.125f, 0.088f, 1),
                    (0.58f, 0.90f, 0.118f, 0.086f, 1),
                    (0.74f, 0.84f, 0.120f, 0.092f, 1),
                    (0.85f, 0.75f, 0.118f, 0.092f, 1),
                    (0.95f, 0.66f, 0.112f, 0.088f, 1),
                    (0.97f, 0.58f, 0.105f, 0.080f, 1),

                    // Undulating southern cloud front (dips cleanly near Glitch, curves gracefully ABOVE Quantum at 0.666, 0.472!)
                    (0.13f, 0.540f, 0.112f, 0.074f, 1),
                    (0.26f, 0.522f, 0.124f, 0.080f, 1),
                    (0.41f, 0.538f, 0.118f, 0.076f, 1),
                    (0.54f, 0.562f, 0.118f, 0.074f, 1),
                    (0.67f, 0.584f, 0.112f, 0.072f, 1),
                    (0.80f, 0.576f, 0.116f, 0.074f, 1),
                    (0.91f, 0.560f, 0.108f, 0.072f, 1),

                    // Sunlit foreground cumulus domes (gives rich hand-painted SR2 cloud relief & cast underside shadows)
                    (0.20f, 0.75f, 0.125f, 0.090f, 2),
                    (0.40f, 0.83f, 0.145f, 0.102f, 2),
                    (0.62f, 0.80f, 0.135f, 0.095f, 2),
                    (0.15f, 0.62f, 0.115f, 0.085f, 2),
                    (0.34f, 0.66f, 0.145f, 0.104f, 2),
                    (0.56f, 0.69f, 0.150f, 0.106f, 2),
                    (0.77f, 0.68f, 0.130f, 0.094f, 2),
                    (0.89f, 0.61f, 0.105f, 0.078f, 2),
                    (0.27f, 0.56f, 0.112f, 0.076f, 2),
                    (0.48f, 0.60f, 0.125f, 0.084f, 2),
                    (0.70f, 0.62f, 0.112f, 0.078f, 2),
                }
                : new[]
                {
                    // Solid opaque interior cloud bank (completely hides southern island terrain, iy=0.08..0.56, ix=0.05..0.99)
                    (0.17f, 0.45f, 0.165f, 0.122f, 0),
                    (0.35f, 0.44f, 0.180f, 0.132f, 0),
                    (0.55f, 0.45f, 0.185f, 0.135f, 0),
                    (0.75f, 0.45f, 0.175f, 0.130f, 0),
                    (0.89f, 0.45f, 0.145f, 0.110f, 0),
                    (0.26f, 0.31f, 0.165f, 0.125f, 0),
                    (0.48f, 0.30f, 0.180f, 0.135f, 0),
                    (0.69f, 0.31f, 0.165f, 0.125f, 0),
                    (0.40f, 0.18f, 0.155f, 0.110f, 0),
                    (0.60f, 0.18f, 0.155f, 0.110f, 0),

                    // Outer coastline billowing perimeter puffs
                    (0.06f, 0.50f, 0.112f, 0.088f, 1),
                    (0.11f, 0.38f, 0.118f, 0.094f, 1),
                    (0.18f, 0.25f, 0.115f, 0.090f, 1),
                    (0.28f, 0.15f, 0.112f, 0.085f, 1),
                    (0.43f, 0.09f, 0.120f, 0.086f, 1),
                    (0.59f, 0.09f, 0.120f, 0.086f, 1),
                    (0.73f, 0.16f, 0.115f, 0.088f, 1),
                    (0.83f, 0.28f, 0.118f, 0.092f, 1),
                    (0.93f, 0.39f, 0.118f, 0.090f, 1),
                    (0.98f, 0.50f, 0.110f, 0.085f, 1),

                    // Overlapping northern seam puffs (fuses seamlessly under FogNorth in 0/2 state with zero gap!)
                    (0.15f, 0.535f, 0.120f, 0.084f, 1),
                    (0.30f, 0.545f, 0.128f, 0.088f, 1),
                    (0.47f, 0.560f, 0.132f, 0.090f, 1),
                    (0.65f, 0.575f, 0.132f, 0.090f, 1),
                    (0.82f, 0.560f, 0.125f, 0.086f, 1),
                    (0.94f, 0.540f, 0.110f, 0.080f, 1),

                    // Sunlit foreground cumulus domes
                    (0.21f, 0.43f, 0.130f, 0.092f, 2),
                    (0.43f, 0.45f, 0.148f, 0.102f, 2),
                    (0.66f, 0.46f, 0.148f, 0.102f, 2),
                    (0.86f, 0.43f, 0.122f, 0.088f, 2),
                    (0.25f, 0.31f, 0.130f, 0.092f, 2),
                    (0.49f, 0.32f, 0.148f, 0.102f, 2),
                    (0.72f, 0.30f, 0.130f, 0.092f, 2),
                    (0.37f, 0.19f, 0.120f, 0.086f, 2),
                    (0.58f, 0.19f, 0.125f, 0.088f, 2),
                    (0.49f, 0.11f, 0.112f, 0.078f, 2),
                };

            var puffs = new (float cx, float cy, float invRx, float invRy, int tier)[rawPuffs.Length];
            for (int i = 0; i < rawPuffs.Length; i++)
            {
                var rp = rawPuffs[i];
                puffs[i] = (ToFog(rp.ix), ToFog(rp.iy), Span / rp.rx, Span / rp.ry, rp.tier);
            }

            // Rich Monomi Park SR2 world-map white-lavender cloud palette
            Color cloudTop = new Color(0.98f, 0.985f, 1.00f, 1f);
            Color cloudMid = new Color(0.84f, 0.87f, 0.97f, 1f);
            Color cloudShadow = new Color(0.58f, 0.65f, 0.86f, 1f);

            int opaqueCount = 0;
            for (int y = 0; y < N; y++)
            {
                float vy = y / (float)(N - 1);
                float edgeY = SmoothRange(0.008f, 0.045f, vy) * SmoothRange(0.008f, 0.045f, 1f - vy);
                for (int x = 0; x < N; x++)
                {
                    float vx = x / (float)(N - 1);
                    float edge = edgeY * SmoothRange(0.008f, 0.045f, vx) * SmoothRange(0.008f, 0.045f, 1f - vx);
                    if (edge <= 0.001f)
                    {
                        px[y * N + x] = new Color(0.84f, 0.87f, 0.97f, 0f);
                        continue;
                    }

                    float density = 0f;
                    float mist = 0f;
                    float baseLit = 0f;
                    float crownLit = 0.40f;

                    for (int i = 0; i < puffs.Length; i++)
                    {
                        var pf = puffs[i];
                        float dx = (vx - pf.cx) * pf.invRx;
                        float dy = (vy - pf.cy) * pf.invRy;
                        float d2 = dx * dx + dy * dy;

                        if (pf.tier < 2)
                        {
                            if (d2 >= 1.82f) continue; // 1.34^2 = 1.7956
                            float d = Mathf.Sqrt(d2);
                            if (d < 1.14f)
                            {
                                float t = Mathf.Clamp01((1.14f - d) / 0.34f);
                                float w = t * t * (3f - 2f * t);
                                density = 1f - (1f - density) * (1f - w);
                                float dome = Mathf.Sqrt(Mathf.Clamp01(1f - d2 * 0.72f));
                                float lit = Mathf.Clamp01(0.52f + dy * 0.44f - dx * 0.22f + dome * 0.24f) * Mathf.Clamp01(w * 1.5f);
                                if (lit > baseLit) baseLit = lit;
                            }
                            float mt = Mathf.Clamp01((1.34f - d) / 0.42f);
                            float mw = mt * mt * (3f - 2f * mt);
                            if (mw > mist) mist = mw;
                        }
                        else
                        {
                            float uy = dy + 0.28f;
                            float ud2 = dx * dx + uy * uy;
                            if (d2 >= 1.15f && ud2 >= 1.40f) continue;

                            if (ud2 < 1.40f)
                            {
                                float ut = Mathf.Clamp01((1.18f - Mathf.Sqrt(ud2)) / 0.46f);
                                float under = ut * ut * (3f - 2f * ut);
                                if (under > 0.04f) crownLit *= 1f - under * 0.24f;
                            }
                            if (d2 < 1.13f)
                            {
                                float d = Mathf.Sqrt(d2);
                                float t = Mathf.Clamp01((1.06f - d) / 0.40f);
                                float w = t * t * (3f - 2f * t);
                                if (w > 0.001f)
                                {
                                    float dome = Mathf.Sqrt(Mathf.Clamp01(1f - d2 * 0.82f));
                                    float lit = Mathf.Clamp01(0.40f + dy * 0.52f - dx * 0.24f + dome * 0.36f);
                                    crownLit = crownLit * (1f - w * 0.84f) + lit * (w * 0.84f);
                                    if (w * 0.96f > density) density = w * 0.96f;
                                }
                            }
                        }
                    }

                    if (density <= 0.002f && mist <= 0.002f)
                    {
                        px[y * N + x] = new Color(0.84f, 0.87f, 0.97f, 0f);
                        continue;
                    }

                    float swirl = 0.5f + 0.5f * Mathf.Sin((vx * 14f + vy * 9f) + Mathf.Sin(vy * 18f - vx * 7f) * 0.8f);
                    float shade = Mathf.Clamp01(Mathf.Max(baseLit, 0.38f) * 0.40f + crownLit * 0.54f + swirl * 0.08f);
                    Color c = shade > 0.52f
                        ? Color.Lerp(cloudMid, cloudTop, (shade - 0.52f) / 0.48f)
                        : Color.Lerp(cloudShadow, cloudMid, shade / 0.52f);

                    float aCore = SmoothRange(0.06f, 0.46f, density);
                    float a = Mathf.Clamp01(aCore + (1f - aCore) * mist * 0.22f) * edge;
                    if (a >= 0.95f) opaqueCount++;
                    px[y * N + x] = new Color(c.r, c.g, c.b, a);
                }
            }

            int opaquePct = Mathf.RoundToInt(opaqueCount * 100f / (N * N));
            if (isNorth) _fogNorthOpaquePct = opaquePct;
            else _fogSouthOpaquePct = opaquePct;

            tex.SetPixels(px);
            tex.Apply(false, true);
            var sp = WrapSprite(isNorth ? "MapFogNorth" : "MapFogSouth", tex);
            if (isNorth) _fogNorthSprite = sp;
            else _fogSouthSprite = sp;
            return sp;
        }

        static Sprite GetNodeLockedSprite()
        {
            if (_nodeLockedSprite != null) return _nodeLockedSprite;
            const int N = 96;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            {
                float dy = (y + 0.5f) / (N * 0.5f) - 1f;
                for (int x = 0; x < N; x++)
                {
                    float dx = (x + 0.5f) / (N * 0.5f) - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float dia = Mathf.Abs(dx) + Mathf.Abs(dy);
                    Color col = Color.clear;

                    // Dark translucent circular badge backdrop for contrast over bright fog clouds
                    if (r < 0.94f)
                    {
                        float bgA = Mathf.Clamp01((0.94f - r) / 0.08f) * 0.86f;
                        col = new Color(0.04f, 0.15f, 0.24f, bgA);
                    }
                    // Bright cyan circular rim
                    float rim = 1f - Mathf.Clamp01(Mathf.Abs(r - 0.82f) / 0.09f);
                    if (rim > 0f)
                        col = Color.Lerp(col, new Color(0.32f, 0.96f, 1.00f, 1f), rim);

                    // Glowing central holographic diamond beacon
                    if (dia < 0.54f)
                    {
                        float k = Mathf.Clamp01((0.54f - dia) / 0.08f);
                        Color core = dia < 0.26f ? new Color(0.92f, 1.00f, 1.00f, 1f) : new Color(0.26f, 0.92f, 1.00f, 1f);
                        col = Color.Lerp(col, core, k);
                        col.a = Mathf.Max(col.a, k);
                    }
                    px[y * N + x] = col;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _nodeLockedSprite = WrapSprite("MapNodeIconLocked", tex);
            return _nodeLockedSprite;
        }

        static Sprite GetNodeUnlockedSprite()
        {
            if (_nodeUnlockedSprite != null) return _nodeUnlockedSprite;
            const int N = 96;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            {
                float dy = (y + 0.5f) / (N * 0.5f) - 1f;
                for (int x = 0; x < N; x++)
                {
                    float dx = (x + 0.5f) / (N * 0.5f) - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    Color col = Color.clear;

                    if (r < 0.92f)
                    {
                        float bgA = Mathf.Clamp01((0.92f - r) / 0.08f) * 0.88f;
                        col = new Color(0.05f, 0.22f, 0.24f, bgA);
                    }
                    float rim = 1f - Mathf.Clamp01(Mathf.Abs(r - 0.80f) / 0.09f);
                    if (rim > 0f)
                        col = Color.Lerp(col, new Color(0.45f, 0.98f, 0.80f, 1f), rim);

                    // Four-point radiant star core
                    float star = Mathf.Min(Mathf.Abs(dx) + Mathf.Abs(dy) * 0.35f, Mathf.Abs(dy) + Mathf.Abs(dx) * 0.35f);
                    if (r < 0.56f && star < 0.22f)
                    {
                        float k = Mathf.Clamp01((0.22f - star) / 0.07f) * Mathf.Clamp01((0.56f - r) / 0.12f);
                        col = Color.Lerp(col, new Color(1.00f, 0.96f, 0.68f, 1f), k);
                        col.a = Mathf.Max(col.a, k);
                    }
                    px[y * N + x] = col;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _nodeUnlockedSprite = WrapSprite("MapNodeIconUnlocked", tex);
            return _nodeUnlockedSprite;
        }

        static Sprite GetNodePulseSprite()
        {
            if (_nodePulseSprite != null) return _nodePulseSprite;
            const int N = 96;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            {
                float dy = (y + 0.5f) / (N * 0.5f) - 1f;
                for (int x = 0; x < N; x++)
                {
                    float dx = (x + 0.5f) / (N * 0.5f) - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ring = 1f - Mathf.Clamp01(Mathf.Abs(r - 0.78f) / 0.16f);
                    ring = ring * ring;
                    px[y * N + x] = new Color(1f, 1f, 1f, ring);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _nodePulseSprite = WrapSprite("MapNodePulseRing", tex);
            return _nodePulseSprite;
        }

        static Sprite GetPortalIconSprite()
        {
            if (_portalIconSprite != null) return _portalIconSprite;
            const int N = 96;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            {
                float dy = (y + 0.5f) / (N * 0.5f) - 1f;
                for (int x = 0; x < N; x++)
                {
                    float dx = (x + 0.5f) / (N * 0.5f) - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    Color col = Color.clear;
                    if (r < 0.92f)
                    {
                        float bgA = Mathf.Clamp01((0.92f - r) / 0.08f) * 0.85f;
                        col = new Color(0.06f, 0.14f, 0.22f, bgA);
                    }
                    // Double swirling vortex ring
                    float outer = 1f - Mathf.Clamp01(Mathf.Abs(r - 0.74f) / 0.13f);
                    float inner = 1f - Mathf.Clamp01(Mathf.Abs(r - 0.40f) / 0.14f);
                    float swirl = Mathf.Max(outer, inner * 0.9f);
                    if (swirl > 0f)
                    {
                        col = Color.Lerp(col, new Color(0.95f, 1.00f, 1.00f, 1f), swirl);
                        col.a = Mathf.Max(col.a, swirl);
                    }
                    px[y * N + x] = col;
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _portalIconSprite = WrapSprite("MapPortalIcon", tex);
            return _portalIconSprite;
        }

        static Sprite GetBiomeDotSprite()
        {
            if (_biomeDotSprite != null) return _biomeDotSprite;
            const int N = 64;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            {
                float dy = (y + 0.5f) / (N * 0.5f) - 1f;
                for (int x = 0; x < N; x++)
                {
                    float dx = (x + 0.5f) / (N * 0.5f) - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    if (r > 0.94f) { px[y * N + x] = Color.clear; continue; }
                    float edge = Mathf.Clamp01((0.94f - r) / 0.10f);
                    if (r > 0.68f)
                        px[y * N + x] = new Color(0.08f, 0.12f, 0.18f, edge * 0.92f);
                    else
                        px[y * N + x] = new Color(1f, 1f, 1f, edge);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _biomeDotSprite = WrapSprite("MapBiomeDot", tex);
            return _biomeDotSprite;
        }

        static Sprite GetPillBgSprite()
        {
            if (_pillBgSprite != null) return _pillBgSprite;
            const int W = 128, H = 48;
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
            var px = new Color[W * H];
            float rad = H * 0.46f;
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    float cx = Mathf.Clamp(x + 0.5f, rad, W - rad);
                    float cy = H * 0.5f;
                    float d = Mathf.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy));
                    float a = Mathf.Clamp01((rad - d) / 2.2f);
                    float border = Mathf.Clamp01(1f - Mathf.Abs(d - (rad - 1.8f)) / 1.8f);
                    Color c = Color.Lerp(Color.white, new Color(0.45f, 0.92f, 0.98f, 1f), border * 0.5f);
                    px[y * W + x] = new Color(c.r, c.g, c.b, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            _pillBgSprite = WrapSprite("MapPillBg", tex);
            return _pillBgSprite;
        }

        static TMP_FontAsset FindUiFont()
        {
            if (Alive(_uiFont)) return _uiFont;
            _uiFont = null;
            try
            {
                TMP_FontAsset fallback = null;
                foreach (var f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                {
                    if (f == null) continue;
                    if (fallback == null) fallback = f;
                    bool hasCyr = false;
                    try { hasCyr = f.HasCharacter('О', false, false) && f.HasCharacter('я', false, false); } catch { }
                    if (hasCyr) { _uiFont = f; return _uiFont; }
                }
                _uiFont = fallback;
            }
            catch { }
            return _uiFont;
        }

        static TextMeshProUGUI MakeMapText(string name, Transform parent, TMP_FontAsset font, float size, Color color, Vector2 pos, Vector2 sizeDelta,
            Vector2? pivot = null, TextAlignmentOptions alignment = TextAlignmentOptions.Center)
        {
            var go = CreateUiGo(name, parent, out var rt);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = pivot ?? new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = sizeDelta;
            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.fontSize = size;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.lineSpacing = -10f;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.raycastTarget = false;
            try
            {
                tmp.outlineWidth = 0.25f;
                tmp.outlineColor = new Color32(8, 20, 32, 240);
            }
            catch { }
            return tmp;
        }
    }
}
