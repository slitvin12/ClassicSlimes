using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// Classic Island XL (640x640 m) SECTR-style 8x8 chunk streaming, Tier-0 horizon canopy silhouettes,
    /// dense multi-species shader-validated SR2 forest groves, crafted footpath borders/lanterns/pebbles,
    /// and GPU-instanced native SR2 3D waving grass &amp; wildflower carpets strictly masked off walking paths,
    /// stone plazas, beaches, cliffs &amp; the Quicksilver circuit.
    /// </summary>
    public static class ClassicIslandFoliage
    {
        // ------------------------------------------------------------------ streaming constants

        const int GridN = 8;
        const int ChunkCount = GridN * GridN;

        const float MidLoadDist = 230f;
        const float MidUnloadDist = 252f;   // +22 m hysteresis
        const float NearLoadDist = 128f;    // sweeping meadow vistas out to ~130 m
        const float NearUnloadDist = 140f;  // +12 m hysteresis
        const float WarpImmediateMidDist = 132f;
        const float EvalInterval = 0.25f;   // 4 Hz streaming evaluation
        const int MaxTogglesPerFrame = 2;   // smooth amortized chunk toggles, 0 frame spikes
        const float WarpSnapDistSq = 45f * 45f;

        // Smooth distance LOD cutoffs inside Near chunks (zero per-frame allocations):
        //   LodTier 0: wide sculpted 32-blade meadow carpets + large native SR2 grass carpets (out to 132 m!)
        //   LodTier 1: sweeping tall meadow plumes + compact slope patches + native detail tufts (out to 96 m)
        //   LodTier 2: wildflowers (76 m) & roadside pebbles (52 m)
        const float LodTier0DistSq = 132f * 132f;
        const float LodTier1DistSq = 96f * 96f;
        const float LodFlowerDistSq = 76f * 76f;
        const float LodPebbleDistSq = 52f * 52f;

        // Sweeping ordinary SR2 meadow grass system:
        // Custom 22-32 blade sculpted curved ordinary grass patches (0.84..1.32 m base width, 0.38..0.90 m blade height,
        // upward-blended stylized HDRP normals, root-to-tip shading, native SR2 wind sway & player pushdown) blended
        // seamlessly with slope-fixed authentic SR2 grass carpets across all 198,000 m2 of Classic Island's meadows
        // (island_surf_grass), craters/gorges (island_surf_biome), and grassy hillsides/embankments (island_surf_cliff).
        const int TargetMeadowWideSculpted = 14800;
        const int TargetMeadowTallSculpted = 10800;
        const int TargetMeadowNativeLarge = 9400;
        const int TargetMeadowNativeDetail = 4400;

        const int TargetBiomeWideSculpted = 2200;
        const int TargetBiomeTallSculpted = 2000;
        const int TargetBiomeNativeLarge = 1100;
        const int TargetBiomeNativeDetail = 700;

        const int TargetHillsideWideSculpted = 4600;
        const int TargetHillsideSlopeSculpted = 6800;
        const int TargetHillsideNativeLarge = 2200;
        const int TargetHillsideNativeDetail = 1600;

        const int TargetTracksideRibbonGrass = 2200;
        const int TargetPathsideRibbonGrass = 1600;

        const int TargetMeadowFlowers = 2000;
        const int TargetBiomeFlowers = 380;
        const int TargetHillsideFlowers = 520;
        const int TargetTracksideRibbonFlowers = 260;
        const int TargetPathsideRibbonFlowers = 240;

        const int TargetPathPebbles = 550;
        const int TargetTrackPebbles = 300;
        const int FallbackSculptedTufts = 32000;
        const int TargetTier0Trees = 60;

        static MelonLogger.Instance Log => ClassicSlimesMod.Log;

        // ------------------------------------------------------------------ data structures

        sealed class TemplateInfo
        {
            public string Key;
            public string Source;
            public GameObject Prefab;
            public float LocalMinY;
            public float LocalMaxY;
            public float LocalHeight;
            public float TrunkCollarY;
            public float FootprintRadius;
            public bool IsTree;
            public int SolidColliderCount;
            public string ColliderNote;
            public string MatSummary;
        }

        sealed class InstancedStyle
        {
            public string Key;
            public Mesh Mesh;
            public Material Mat;
            public float FootprintRadius;
            public float MeshMinY;
            public float ScaleMin = 1.00f;
            public float ScaleMax = 1.36f;
            public float HeightBoost = 1.12f;
            public float BaseSink = 0.05f;
            public float MaxSlopeSink = 0.08f;
            public float SlopeAlign = 0.80f;
            public float MaxDistSq = LodTier0DistSq;
            public bool UseColorProp;
            public bool IsSculpted;
            public bool PreserveAccentColor;
            public string SourceTag;
        }

        sealed class InstancedBatch
        {
            public Mesh Mesh;
            public Material Mat;
            public Il2CppStructArray<Matrix4x4> Matrices;
            public int Count;
            public MaterialPropertyBlock Props;
            public float MaxDistSq;
        }

        sealed class StreamChunk
        {
            public int Cx, Cz, Index;
            public int Sector; // 0..5 biome sector
            public float MinX, MaxX, MinZ, MaxZ;
            public Vector3 CenterLocal;
            public Bounds WorldBounds;

            public GameObject MidRoot;
            public GameObject NearRoot;
            public bool HasMid;
            public bool HasNear;
            public bool MidActive;
            public bool NearActive;
            public int MidObjectCount;
            public int GrassInstanceCount;
            public int GrassBatchCount;

            public readonly List<InstancedBatch> InstancedBatches = new();
        }

        sealed class PathPolyline
        {
            public string Id;
            public float HalfWidth = 2.5f;
            public readonly List<Vector3> Points = new(); // local island coords
            public float MinX, MaxX, MinZ, MaxZ;
        }

        sealed class FoliageAnchor
        {
            public string Id;
            public string Kind;
            public string Biome;
            public string GroveId;
            public int Sector = -1;
            public int Tier = 1;
            public int ChunkX = -1;
            public int ChunkZ = -1;
            public Vector3 LocalPos;
            public Vector3 Normal = Vector3.up;
            public float Yaw;
            public float Scale = 1f;
        }

        sealed class SurfaceTriGrid
        {
            const int N = 64;
            readonly float _minX, _minZ, _invCell;
            readonly List<int>[] _cells = new List<int>[N * N];
            readonly Vector3[] _verts;
            readonly int[] _tris;

            public SurfaceTriGrid(Vector3[] verts, int[] tris, float radius)
            {
                _verts = verts;
                _tris = tris;
                _minX = -radius;
                _minZ = -radius;
                _invCell = N / (radius * 2f);

                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    var a = verts[tris[t]];
                    var b = verts[tris[t + 1]];
                    var c = verts[tris[t + 2]];
                    float loX = Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - 2.2f;
                    float hiX = Mathf.Max(a.x, Mathf.Max(b.x, c.x)) + 2.2f;
                    float loZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z)) - 2.2f;
                    float hiZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z)) + 2.2f;
                    int x0 = Mathf.Clamp(Mathf.FloorToInt((loX - _minX) * _invCell), 0, N - 1);
                    int x1 = Mathf.Clamp(Mathf.FloorToInt((hiX - _minX) * _invCell), 0, N - 1);
                    int z0 = Mathf.Clamp(Mathf.FloorToInt((loZ - _minZ) * _invCell), 0, N - 1);
                    int z1 = Mathf.Clamp(Mathf.FloorToInt((hiZ - _minZ) * _invCell), 0, N - 1);
                    for (int cz = z0; cz <= z1; cz++)
                    {
                        int row = cz * N;
                        for (int cx = x0; cx <= x1; cx++)
                        {
                            var list = _cells[row + cx];
                            if (list == null) { list = new List<int>(8); _cells[row + cx] = list; }
                            list.Add(t);
                        }
                    }
                }
            }

            public bool ContainsOrNear(float x, float z, float pad)
            {
                int cx = Mathf.Clamp(Mathf.FloorToInt((x - _minX) * _invCell), 0, N - 1);
                int cz = Mathf.Clamp(Mathf.FloorToInt((z - _minZ) * _invCell), 0, N - 1);
                var list = _cells[cz * N + cx];
                if (list == null) return false;
                float padSq = pad * pad;
                for (int i = 0; i < list.Count; i++)
                {
                    int t = list[i];
                    var a = _verts[_tris[t]];
                    var b = _verts[_tris[t + 1]];
                    var c = _verts[_tris[t + 2]];
                    if (PointInTri2D(x, z, a.x, a.z, b.x, b.z, c.x, c.z)) return true;
                    if (pad > 0.01f)
                    {
                        if (DistSqSeg2D(x, z, a.x, a.z, b.x, b.z) <= padSq) return true;
                        if (DistSqSeg2D(x, z, b.x, b.z, c.x, c.z) <= padSq) return true;
                        if (DistSqSeg2D(x, z, c.x, c.z, a.x, a.z) <= padSq) return true;
                    }
                }
                return false;
            }
        }

        // ------------------------------------------------------------------ runtime state

        static bool _built;
        static Transform _foliageRoot;
        static Transform _tier0Root;
        static StreamChunk[] _chunks;
        static readonly List<Mesh> _ownedMeshes = new();

        static GameObject _templateHolder;
        static readonly Dictionary<string, TemplateInfo> _templates = new(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> _rejectedTemplates = new(StringComparer.OrdinalIgnoreCase);

        // Verified healthy live scene templates harvested from ConservatoryFields
        static TemplateInfo _heroTreeTpl;
        static readonly List<TemplateInfo> _sceneCanopyTrees = new();
        static readonly List<TemplateInfo> _sceneBonsaiTrees = new();
        static readonly List<TemplateInfo> _sceneBushes = new();
        static readonly List<TemplateInfo> _sceneRocks = new();
        static readonly List<TemplateInfo> _sceneLamps = new();
        static bool _sceneTemplatesScanned;

        static readonly List<PathPolyline> _paths = new();
        static readonly List<FoliageAnchor> _roadsideAnchors = new();
        static readonly List<FoliageAnchor> _scatterAnchors = new();
        static readonly List<FoliageAnchor> _cliffAnchors = new();
        static readonly List<Vector3> _mapNodeLocals = new();
        static readonly List<Vector3> _archLocals = new();
        static readonly List<Vector3> _waypostLocals = new();
        static readonly List<(Vector2 center, float radSq)> _clearCircles = new();
        static readonly List<(Vector2 center, float radSq)> _grassClearCircles = new();
        static readonly List<(Vector2 center, float radSq)> _biomeGrassClearCircles = new();
        static readonly List<Vector2> _placedTrees = new();
        static readonly List<(Vector2 pos, float rad)> _placedRocks = new();
        static SurfaceTriGrid _pathGrid, _stoneGrid, _sandGrid, _trackGrid, _curbGrid;

        // Sculpted ordinary meadow grass + native SR2 grass / flower / pebble instanced styles + persistent static caches (0 Mat.Track leaks on rebuild!)
        static readonly List<InstancedStyle> _instStyles = new();
        static readonly Dictionary<string, List<int>> _biomeWideSculpted = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<int>> _biomeTallSculpted = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<int>> _biomeSlopeSculpted = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<int>> _biomeLargeGrass = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<int>> _biomeSmallGrass = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<int>> _biomeFlowers = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Material> _grassMatCache = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Material> _instMatCache = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Material> _fallbackMatCache = new(StringComparer.OrdinalIgnoreCase);
        static Mesh _meadowWideMesh;
        static Mesh _meadowTallMesh;
        static Mesh _meadowSlopeMesh;
        static Mesh _meadowFallbackDoubleMesh;
        static int _pebbleStyleIdx = -1;
        static int _decoColorPropId;
        static int _cachedDecoColorPropId;
        static bool _decoUseColorMpb;
        static bool _hasInstancedBatches;
        static Il2CppStructArray<Plane> _frustumPlanes;
        static readonly Dictionary<int, MaterialPropertyBlock> _onesMpbCache = new();

        static float _nextEvalTime;
        static float _warpBurstUntil;
        static Vector3 _lastPlayerPos;
        static bool _needsInitialSnap;
        static int _activeMidChunks;
        static int _activeNearChunks;

        // Telemetry
        public static int Tier0TreeCount { get; private set; }
        public static int Tier0LandmarkCount { get; private set; }
        public static int Tier1GroveCount { get; private set; }
        public static int Tier1TreeCount { get; private set; }
        public static int Tier1ShrubRockCount { get; private set; }
        public static int Tier1CliffCount { get; private set; }
        public static int Tier1AdoptedPropCount { get; private set; }
        public static int RoadsideCount { get; private set; }
        public static int TracksideCount { get; private set; }
        public static int BiomeFloraCount { get; private set; }
        public static int TotalGrassPatches { get; private set; }
        public static int SculptedGrassPatches { get; private set; }
        public static int NativeGrassPatches { get; private set; }
        public static int BiomeGrassPatches { get; private set; }
        public static int HillsideGrassPatches { get; private set; }
        public static int TotalFlowerPatches { get; private set; }
        public static int TotalPebblePatches { get; private set; }
        public static int GrassStaticBatchCount { get; private set; }
        public static int GrassInstancedBatchCount { get; private set; }
        static int _adoptedCliffCount;
        static int _adoptedFloraCount;
        static int _grassDowngradedCount;
        static int _grassSlopeRejectedCount;
        static int _propSlopeRejectedCount;
        static string _grassSourceNote = "none";
        static float _lastBuildMs;

        // ------------------------------------------------------------------ public API

        public static void Clear()
        {
            _built = false;
            _hasInstancedBatches = false;
            _needsInitialSnap = false;
            _warpBurstUntil = 0f;
            _activeMidChunks = 0;
            _activeNearChunks = 0;

            Tier0TreeCount = 0;
            Tier0LandmarkCount = 0;
            Tier1GroveCount = 0;
            Tier1TreeCount = 0;
            Tier1ShrubRockCount = 0;
            Tier1CliffCount = 0;
            Tier1AdoptedPropCount = 0;
            RoadsideCount = 0;
            TracksideCount = 0;
            BiomeFloraCount = 0;
            TotalGrassPatches = 0;
            SculptedGrassPatches = 0;
            NativeGrassPatches = 0;
            BiomeGrassPatches = 0;
            HillsideGrassPatches = 0;
            TotalFlowerPatches = 0;
            TotalPebblePatches = 0;
            GrassStaticBatchCount = 0;
            GrassInstancedBatchCount = 0;
            _adoptedCliffCount = 0;
            _adoptedFloraCount = 0;
            _grassDowngradedCount = 0;
            _grassSlopeRejectedCount = 0;
            _propSlopeRejectedCount = 0;
            _grassSourceNote = "none";

            if (_foliageRoot != null)
            {
                try { Object.Destroy(_foliageRoot.gameObject); } catch { }
                _foliageRoot = null;
            }
            _tier0Root = null;
            _chunks = null;

            for (int i = 0; i < _ownedMeshes.Count; i++)
            {
                var m = _ownedMeshes[i];
                if (m != null) { try { Object.Destroy(m); } catch { } }
            }
            _ownedMeshes.Clear();

            _instStyles.Clear();
            _biomeWideSculpted.Clear();
            _biomeTallSculpted.Clear();
            _biomeSlopeSculpted.Clear();
            _biomeLargeGrass.Clear();
            _biomeSmallGrass.Clear();
            _biomeFlowers.Clear();
            _pebbleStyleIdx = -1;
            _decoColorPropId = 0;
            _decoUseColorMpb = false;
            _frustumPlanes = null;
            _onesMpbCache.Clear();

            _paths.Clear();
            _roadsideAnchors.Clear();
            _scatterAnchors.Clear();
            _cliffAnchors.Clear();
            _mapNodeLocals.Clear();
            _archLocals.Clear();
            _waypostLocals.Clear();
            _clearCircles.Clear();
            _grassClearCircles.Clear();
            _biomeGrassClearCircles.Clear();
            _placedTrees.Clear();
            _placedRocks.Clear();
            _pathGrid = null;
            _stoneGrid = null;
            _sandGrid = null;
            _trackGrid = null;
            _curbGrid = null;

            // Preserve healthy DontDestroyOnLoad templates across island rebuild (when Beatrix is 1,100 m away on Classic Island
            // and SECTR has streamed ConservatoryFields out!), pruning only any entries whose Prefab or materials died.
            PruneDeadTemplates();
            _sceneTemplatesScanned = false;
        }

        static void PruneDeadTemplates()
        {
            if (_templateHolder == null)
            {
                _templates.Clear();
                _rejectedTemplates.Clear();
                _heroTreeTpl = null;
                _sceneCanopyTrees.Clear();
                _sceneBonsaiTrees.Clear();
                _sceneBushes.Clear();
                _sceneRocks.Clear();
                _sceneLamps.Clear();
                return;
            }

            List<string> deadKeys = null;
            foreach (var kv in _templates)
            {
                var info = kv.Value;
                bool alive = info != null && info.Prefab != null
                    && !IsBlacklistedTemplateName(kv.Key)
                    && HasAllHealthyMaterials(info.Prefab, out _, out _);
                if (!alive)
                {
                    if (info != null && info.Prefab != null)
                    {
                        try { Object.Destroy(info.Prefab); } catch { }
                    }
                    deadKeys ??= new List<string>();
                    deadKeys.Add(kv.Key);
                }
            }
            if (deadKeys != null)
            {
                for (int i = 0; i < deadKeys.Count; i++) _templates.Remove(deadKeys[i]);
            }

            bool IsAlive(TemplateInfo t) => t != null && t.Prefab != null && _templates.ContainsKey(t.Key);
            if (!IsAlive(_heroTreeTpl)) _heroTreeTpl = null;
            _sceneCanopyTrees.RemoveAll(t => !IsAlive(t));
            _sceneBonsaiTrees.RemoveAll(t => !IsAlive(t));
            _sceneBushes.RemoveAll(t => !IsAlive(t));
            _sceneRocks.RemoveAll(t => !IsAlive(t));
            _sceneLamps.RemoveAll(t => !IsAlive(t));

            if (_templates.Count == 0) _rejectedTemplates.Clear();
        }

        public static void Build(Transform islandRoot)
        {
            Clear();
            if (islandRoot == null) return;

            var sw = Stopwatch.StartNew();
            try
            {
                float radius = Mathf.Max(120f, ClassicIsland.IslandRadius);
                float cellSize = (radius * 2f) / GridN;

                // 1. Parse Wave-2 manifest (paths, path_borders, native_scatter with tier/sector/chunk, cliffs, map_nodes)
                LoadFoliageManifestData();
                BuildExclusionZones();
                BuildSurfaceExclusionGrids(radius);

                // 2. Build 8x8 chunk streaming hierarchy (Tier 0 Horizon + 64 Mid/Near chunk containers)
                var rootGo = new GameObject("ClassicIsland_FoliageStreamer");
                rootGo.layer = 0;
                rootGo.transform.SetParent(islandRoot, false);
                _foliageRoot = rootGo.transform;

                var t0Go = new GameObject("Foliage_Tier0_Horizon");
                t0Go.layer = 0;
                t0Go.transform.SetParent(_foliageRoot, false);
                _tier0Root = t0Go.transform;

                _chunks = new StreamChunk[ChunkCount];
                for (int cz = 0; cz < GridN; cz++)
                {
                    for (int cx = 0; cx < GridN; cx++)
                    {
                        int idx = cz * GridN + cx;
                        float minX = -radius + cx * cellSize;
                        float maxX = minX + cellSize;
                        float minZ = -radius + cz * cellSize;
                        float maxZ = minZ + cellSize;
                        var centerLocal = new Vector3((minX + maxX) * 0.5f, 24f, (minZ + maxZ) * 0.5f);

                        var midGo = new GameObject($"Chunk_{cx}_{cz}_Mid");
                        midGo.layer = 0;
                        midGo.transform.SetParent(_foliageRoot, false);
                        midGo.SetActive(false);

                        var nearGo = new GameObject($"Chunk_{cx}_{cz}_Near");
                        nearGo.layer = 0;
                        nearGo.transform.SetParent(_foliageRoot, false);
                        nearGo.SetActive(false);

                        _chunks[idx] = new StreamChunk
                        {
                            Cx = cx,
                            Cz = cz,
                            Index = idx,
                            Sector = ResolveBiomeSector(centerLocal),
                            MinX = minX,
                            MaxX = maxX,
                            MinZ = minZ,
                            MaxZ = maxZ,
                            CenterLocal = centerLocal,
                            WorldBounds = new Bounds(
                                ClassicIsland.IslandOrigin + centerLocal,
                                new Vector3(cellSize + 14f, 140f, cellSize + 14f)),
                            MidRoot = midGo,
                            NearRoot = nearGo,
                            MidActive = false,
                            NearActive = false,
                        };
                    }
                }

                // 3. Harvest 100% magenta-proof broad-rooted live scene trees & bushes (fieldsHeroTree01, fieldsTreeBonsai01..04, fieldsBush02; 0 FieldsTree01/02/03 or cypresses!)
                ScanLiveSceneTemplates();

                // 4. Adopt Landmarks (Mosaic summit crystals -> Tier 0; monoliths & lower crystals -> Tier 1) & QuicksilverGates -> Tier 1
                AdoptExistingIslandProps(islandRoot, radius, cellSize);

                // 5. Place Tier-0 horizon canopy trees, Tier-1 multi-species groves, shrubs, rocks & cliff boulders
                BuildForestsAndCliffs(radius, cellSize);

                // 6. Place crafted roadside borders (79 manifest path_borders + warm trail lanterns & mossy curbstones)
                BuildRoadsideDressing(radius, cellSize);

                // 7. Harvest native SR2 DecoInstanceManager 3D grass (mesh_grassFields01B/02B/01/02), wildflowers (decoFieldsFlower*) & pebbles (decoFieldsRock06)
                HarvestNativeGrassAndFlowers();
                BuildGrassAndFlowerCarpets(radius, cellSize);

                // 8. Finalize chunk presence flags & snap active chunks around Beatrix right away
                for (int i = 0; i < ChunkCount; i++)
                {
                    var ch = _chunks[i];
                    ch.HasMid = ch.MidRoot != null && ch.MidRoot.transform.childCount > 0;
                    ch.HasNear = (ch.NearRoot != null && ch.NearRoot.transform.childCount > 0) || ch.InstancedBatches.Count > 0;
                }

                _built = true;
                _needsInitialSnap = true;
                _nextEvalTime = 0f;
                var p = U.Player;
                if (p != null)
                {
                    _lastPlayerPos = p.transform.position;
                    EvaluateStreaming(p.transform.position, true);
                    _needsInitialSnap = false;
                }

                sw.Stop();
                _lastBuildMs = (float)sw.Elapsed.TotalMilliseconds;
                DumpDiagReport();
                Log.Msg($"[island-foliage] {DiagSummary()} (build={_lastBuildMs:F0}ms)");
            }
            catch (Exception e)
            {
                sw.Stop();
                Log.Warning("[island-foliage] Build failed: " + e);
            }
        }

        public static void Tick(Vector3 playerPos)
        {
            if (!_built || _chunks == null) return;

            try
            {
                float now = Time.unscaledTime;
                bool warpJump = _needsInitialSnap || (playerPos - _lastPlayerPos).sqrMagnitude > WarpSnapDistSq;
                if (warpJump)
                {
                    bool firstBuildSnap = _needsInitialSnap;
                    _needsInitialSnap = false;
                    _lastPlayerPos = playerPos;
                    // On runtime warp, immediately load close foreground (<=125 m) + Near grass on frame 1,
                    // and amortize outer 125..230 m Mid ring + far unloads over the next ~0.6 s to avoid a 1-frame hitch!
                    _warpBurstUntil = firstBuildSnap ? 0f : (now + 0.85f);
                    _nextEvalTime = firstBuildSnap ? (now + EvalInterval) : (now + 0.05f);
                    EvaluateStreaming(playerPos, true, !firstBuildSnap);
                }
                else if (now >= _nextEvalTime)
                {
                    _lastPlayerPos = playerPos;
                    bool inBurst = now < _warpBurstUntil;
                    _nextEvalTime = now + (inBurst ? 0.05f : EvalInterval);
                    EvaluateStreaming(playerPos, false, false, inBurst ? 4 : MaxTogglesPerFrame);
                }

                // Render GPU-instanced native SR2 grass, wildflower & pebble carpets ONLY when Beatrix is near the island
                if (_hasInstancedBatches && _activeNearChunks > 0)
                    RenderInstancedGrass(playerPos);
            }
            catch (Exception e)
            {
                if (Diag.Enabled) Log.Warning("[island-foliage] Tick: " + e.Message);
            }
        }

        public static string DiagSummary()
        {
            if (!_built || _chunks == null) return "foliage=unbuilt";
            int nonEmptyMid = 0, nonEmptyNear = 0;
            for (int i = 0; i < _chunks.Length; i++)
            {
                if (_chunks[i].HasMid) nonEmptyMid++;
                if (_chunks[i].HasNear) nonEmptyNear++;
            }
            return $"foliage chunks={GridN}x{GridN} mid={_activeMidChunks}/{nonEmptyMid} near={_activeNearChunks}/{nonEmptyNear}"
                 + $" | t0Trees={Tier0TreeCount} t0Land={Tier0LandmarkCount} trees={Tier0TreeCount + Tier1TreeCount} groves={Tier1GroveCount}"
                 + $" shrubs={Tier1ShrubRockCount} cliffs={Tier1CliffCount} road={RoadsideCount} track={TracksideCount} biomeFlora={BiomeFloraCount} adopted={Tier1AdoptedPropCount}"
                 + $" | grass={TotalGrassPatches}(sculpt={SculptedGrassPatches},nat={NativeGrassPatches},bio={BiomeGrassPatches},hill={HillsideGrassPatches}) flowers={TotalFlowerPatches} pebbles={TotalPebblePatches}"
                 + $" instBatches={GrassInstancedBatchCount} staticBatches={GrassStaticBatchCount} ({_grassSourceNote})"
                 + $" | tplOk={_templates.Count} tplRej={_rejectedTemplates.Count}";
        }

        // ------------------------------------------------------------------ streaming evaluation (4 Hz, hysteresis, <= 2 toggles/frame)

        static void EvaluateStreaming(Vector3 playerPos, bool instantSnap, bool foregroundOnlyOnSnap = false, int maxToggles = MaxTogglesPerFrame)
        {
            if (_chunks == null) return;

            Vector3 origin = ClassicIsland.IslandOrigin;
            Vector3 local = playerPos - origin;
            float maxBound = ClassicIsland.IslandRadius + 160f; // 480 m from island center -> 0 draw calls back at Conservatory!
            bool farOffIsland = (local.x * local.x + local.z * local.z) > maxBound * maxBound;

            if (instantSnap)
            {
                int midCnt = 0, nearCnt = 0;
                float midSnapDist = foregroundOnlyOnSnap ? WarpImmediateMidDist : MidLoadDist;
                float midSq = midSnapDist * midSnapDist;
                float nearSq = NearLoadDist * NearLoadDist;
                for (int i = 0; i < ChunkCount; i++)
                {
                    var ch = _chunks[i];
                    float d2 = farOffIsland ? float.MaxValue : DistSqToChunkXZ(local.x, local.z, ch);

                    if (ch.HasMid)
                    {
                        if (foregroundOnlyOnSnap)
                        {
                            // On teleport: immediately activate close foreground chunks; let outer loads/old unloads amortize cleanly
                            if (!farOffIsland && d2 <= midSq && !ch.MidActive)
                            {
                                ch.MidActive = true;
                                if (ch.MidRoot != null) ch.MidRoot.SetActive(true);
                            }
                            else if (farOffIsland && ch.MidActive)
                            {
                                ch.MidActive = false;
                                if (ch.MidRoot != null) ch.MidRoot.SetActive(false);
                            }
                        }
                        else
                        {
                            bool wantMid = !farOffIsland && d2 <= midSq;
                            if (ch.MidActive != wantMid)
                            {
                                ch.MidActive = wantMid;
                                if (ch.MidRoot != null) ch.MidRoot.SetActive(wantMid);
                            }
                        }
                        if (ch.MidActive) midCnt++;
                    }
                    if (ch.HasNear)
                    {
                        bool wantNear = !farOffIsland && d2 <= nearSq;
                        if (ch.NearActive != wantNear)
                        {
                            ch.NearActive = wantNear;
                            if (ch.NearRoot != null) ch.NearRoot.SetActive(wantNear);
                        }
                        if (ch.NearActive) nearCnt++;
                    }
                }
                _activeMidChunks = midCnt;
                _activeNearChunks = nearCnt;
                return;
            }

            // Smooth amortized transitions: max 2 chunk toggles per 4 Hz tick (or 4 during brief post-warp burst)
            float midLoadSq = MidLoadDist * MidLoadDist;
            float midUnloadSq = MidUnloadDist * MidUnloadDist;
            float nearLoadSq = NearLoadDist * NearLoadDist;
            float nearUnloadSq = NearUnloadDist * NearUnloadDist;

            for (int step = 0; step < maxToggles; step++)
            {
                int loadNearBest = -1; float loadNearD2 = float.MaxValue;
                int loadMidBest = -1; float loadMidD2 = float.MaxValue;
                int unloadNearBest = -1; float unloadNearD2 = -1f;
                int unloadMidBest = -1; float unloadMidD2 = -1f;

                for (int i = 0; i < ChunkCount; i++)
                {
                    var ch = _chunks[i];
                    float d2 = farOffIsland ? float.MaxValue : DistSqToChunkXZ(local.x, local.z, ch);

                    if (ch.HasMid)
                    {
                        if (!ch.MidActive && !farOffIsland && d2 <= midLoadSq && d2 < loadMidD2)
                        { loadMidBest = i; loadMidD2 = d2; }
                        else if (ch.MidActive && (farOffIsland || d2 > midUnloadSq) && d2 > unloadMidD2)
                        { unloadMidBest = i; unloadMidD2 = d2; }
                    }
                    if (ch.HasNear)
                    {
                        if (!ch.NearActive && !farOffIsland && d2 <= nearLoadSq && d2 < loadNearD2)
                        { loadNearBest = i; loadNearD2 = d2; }
                        else if (ch.NearActive && (farOffIsland || d2 > nearUnloadSq) && d2 > unloadNearD2)
                        { unloadNearBest = i; unloadNearD2 = d2; }
                    }
                }

                if (loadNearBest >= 0)
                {
                    var ch = _chunks[loadNearBest];
                    ch.NearActive = true;
                    if (ch.NearRoot != null) ch.NearRoot.SetActive(true);
                }
                else if (loadMidBest >= 0)
                {
                    var ch = _chunks[loadMidBest];
                    ch.MidActive = true;
                    if (ch.MidRoot != null) ch.MidRoot.SetActive(true);
                }
                else if (unloadNearBest >= 0)
                {
                    var ch = _chunks[unloadNearBest];
                    ch.NearActive = false;
                    if (ch.NearRoot != null) ch.NearRoot.SetActive(false);
                }
                else if (unloadMidBest >= 0)
                {
                    var ch = _chunks[unloadMidBest];
                    ch.MidActive = false;
                    if (ch.MidRoot != null) ch.MidRoot.SetActive(false);
                }
                else break;
            }

            int mCount = 0, nCount = 0;
            for (int i = 0; i < ChunkCount; i++)
            {
                if (_chunks[i].MidActive) mCount++;
                if (_chunks[i].NearActive) nCount++;
            }
            _activeMidChunks = mCount;
            _activeNearChunks = nCount;
        }

        static void RenderInstancedGrass(Vector3 playerPos)
        {
            Vector3 d = playerPos - ClassicIsland.IslandOrigin;
            float maxR = ClassicIsland.IslandRadius + 160f;
            if (d.x * d.x + d.z * d.z > maxR * maxR) return;

            var cam = Billboard.Cam;
            if (cam == null) return;
            _frustumPlanes ??= new Il2CppStructArray<Plane>(6);
            GeometryUtility.CalculateFrustumPlanes(cam, _frustumPlanes);

            float lx = d.x;
            float lz = d.z;

            for (int i = 0; i < ChunkCount; i++)
            {
                var ch = _chunks[i];
                if (!ch.NearActive || ch.InstancedBatches.Count == 0) continue;
                if (!GeometryUtility.TestPlanesAABB(_frustumPlanes, ch.WorldBounds)) continue;

                float chunkDistSq = DistSqToChunkXZ(lx, lz, ch);
                var batches = ch.InstancedBatches;
                int batchCount = batches.Count;
                for (int b = 0; b < batchCount; b++)
                {
                    var batch = batches[b];
                    if (batch.Count <= 0 || chunkDistSq > batch.MaxDistSq) continue;
                    if (batch.Mesh == null || batch.Mat == null) continue;
                    Graphics.DrawMeshInstanced(
                        batch.Mesh, 0, batch.Mat, batch.Matrices, batch.Count,
                        batch.Props, ShadowCastingMode.Off, true, 0);
                }
            }
        }

        static float DistSqToChunkXZ(float lx, float lz, StreamChunk ch)
        {
            float dx = lx < ch.MinX ? (ch.MinX - lx) : (lx > ch.MaxX ? (lx - ch.MaxX) : 0f);
            float dz = lz < ch.MinZ ? (ch.MinZ - lz) : (lz > ch.MaxZ ? (lz - ch.MaxZ) : 0f);
            return dx * dx + dz * dz;
        }

        static int ChunkIndexForLocal(float lx, float lz, float radius, float cellSize)
        {
            int cx = Mathf.Clamp(Mathf.FloorToInt((lx + radius) / cellSize), 0, GridN - 1);
            int cz = Mathf.Clamp(Mathf.FloorToInt((lz + radius) / cellSize), 0, GridN - 1);
            return cz * GridN + cx;
        }

        static int ResolveChunkIndex(FoliageAnchor a, float radius, float cellSize)
        {
            if (a.ChunkX >= 0 && a.ChunkX < GridN && a.ChunkZ >= 0 && a.ChunkZ < GridN)
                return a.ChunkZ * GridN + a.ChunkX;
            return ChunkIndexForLocal(a.LocalPos.x, a.LocalPos.z, radius, cellSize);
        }

        // ------------------------------------------------------------------ manifest parsing & surface exclusion masks

        static void LoadFoliageManifestData()
        {
            _paths.Clear();
            _roadsideAnchors.Clear();
            _scatterAnchors.Clear();
            _cliffAnchors.Clear();
            _mapNodeLocals.Clear();
            _archLocals.Clear();
            _waypostLocals.Clear();

            byte[] bytes = Res.Bytes("classic_island_manifest.json");
            if (bytes == null && Diag.Enabled)
            {
                try
                {
                    string ext = @"D:\SR2ModDev\_xfer\classic_island_manifest.json";
                    if (File.Exists(ext)) bytes = File.ReadAllBytes(ext);
                }
                catch { }
            }

            if (bytes != null && bytes.Length >= 8)
            {
                try
                {
                    using var doc = JsonDocument.Parse(bytes);
                    var root = doc.RootElement;

                    // Walking paths: prefer "path_waypoints" (Wave-2 manifest mirrors it as "paths", so parse only one to avoid duplicates!)
                    if (root.TryGetProperty("path_waypoints", out var pwEl))
                        ParsePathsElement(pwEl, "path");
                    else if (root.TryGetProperty("paths", out var pEl))
                        ParsePathsElement(pEl, "path");

                    // Curated roadside borders ("path_borders" — 79 ray-sampled anchors in Wave-2!)
                    foreach (var rKey in new[] { "path_borders", "roadside_anchors", "roadside_props" })
                    {
                        if (root.TryGetProperty(rKey, out var rEl) && rEl.ValueKind == JsonValueKind.Array && rEl.GetArrayLength() > 0)
                        {
                            int rIdx = 0;
                            foreach (var it in rEl.EnumerateArray())
                            {
                                var a = ParseAnchor(it, "rock", "cove", $"border_{++rIdx}");
                                if (a != null) _roadsideAnchors.Add(a);
                            }
                            break;
                        }
                    }

                    // Native scatter (689 anchors in Wave-2, with tier 0/1, sector 0..5, chunk [cx,cz], grove_id!)
                    if (root.TryGetProperty("native_scatter", out var nsEl) && nsEl.ValueKind == JsonValueKind.Array)
                    {
                        int sIdx = 0;
                        foreach (var it in nsEl.EnumerateArray())
                        {
                            var a = ParseAnchor(it, "bush", "cove", $"scatter_{++sIdx}");
                            if (a != null) _scatterAnchors.Add(a);
                        }
                    }

                    // Native cliffs (80 cliff boulders)
                    if (root.TryGetProperty("native_cliffs", out var ncEl) && ncEl.ValueKind == JsonValueKind.Array)
                    {
                        int cIdx = 0;
                        foreach (var it in ncEl.EnumerateArray())
                        {
                            var a = ParseAnchor(it, "cliff_boulder", "cove", $"cliff_{++cIdx}");
                            if (a != null) _cliffAnchors.Add(a);
                        }
                    }

                    // Map nodes (node_south, node_north — keep 6.2 m clear apron!)
                    if (root.TryGetProperty("map_nodes", out var mnEl))
                    {
                        if (mnEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var it in mnEl.EnumerateArray())
                                _mapNodeLocals.Add(ReadVec3Field(it, "pos", Vector3.zero));
                        }
                        else if (mnEl.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in mnEl.EnumerateObject())
                                _mapNodeLocals.Add(ReadVec3Field(prop.Value, "pos", Vector3.zero));
                        }
                    }

                    // New sculpted stone ruin arches & trail wayposts (keep props/trees cleanly clear of arch spans & signs)
                    if (root.TryGetProperty("props", out var prEl) && prEl.ValueKind == JsonValueKind.Object)
                    {
                        if (prEl.TryGetProperty("ruin_arches", out var raEl) && raEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var it in raEl.EnumerateArray())
                                _archLocals.Add(ReadVec3Field(it, "pos", Vector3.zero));
                        }
                        if (prEl.TryGetProperty("wayposts", out var wpEl) && wpEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var it in wpEl.EnumerateArray())
                                _waypostLocals.Add(ReadVec3Field(it, "pos", Vector3.zero));
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.Warning("[island-foliage] manifest parse: " + e.Message);
                }
            }

            if (_scatterAnchors.Count == 0 && ClassicIsland.ManifestFlora.Count > 0)
            {
                foreach (var sp in ClassicIsland.ManifestFlora)
                {
                    _scatterAnchors.Add(new FoliageAnchor
                    {
                        Id = sp.Id, Kind = sp.Kind, Biome = sp.Biome,
                        Sector = BiomeKeyToSector(sp.Biome), Tier = 1,
                        LocalPos = sp.LocalPos, Normal = sp.Normal, Yaw = sp.Yaw, Scale = sp.Scale,
                    });
                }
            }
            if (_cliffAnchors.Count == 0 && ClassicIsland.ManifestCliffs.Count > 0)
            {
                foreach (var sp in ClassicIsland.ManifestCliffs)
                {
                    _cliffAnchors.Add(new FoliageAnchor
                    {
                        Id = sp.Id, Kind = sp.Kind, Biome = sp.Biome,
                        Sector = BiomeKeyToSector(sp.Biome), Tier = 1,
                        LocalPos = sp.LocalPos, Normal = sp.Normal, Yaw = sp.Yaw, Scale = sp.Scale,
                    });
                }
            }

            foreach (var pl in _paths)
            {
                float loX = float.MaxValue, hiX = float.MinValue, loZ = float.MaxValue, hiZ = float.MinValue;
                foreach (var p in pl.Points)
                {
                    if (p.x < loX) loX = p.x;
                    if (p.x > hiX) hiX = p.x;
                    if (p.z < loZ) loZ = p.z;
                    if (p.z > hiZ) hiZ = p.z;
                }
                pl.MinX = loX; pl.MaxX = hiX; pl.MinZ = loZ; pl.MaxZ = hiZ;
            }
        }

        static void ParsePathsElement(JsonElement el, string defaultPrefix)
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in el.EnumerateObject())
                {
                    var pl = TryParseSinglePolyline(prop.Value, prop.Name);
                    if (pl != null && pl.Points.Count >= 2) _paths.Add(pl);
                }
            }
            else if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0)
            {
                var first = el[0];
                if (LooksLikePoint(first))
                {
                    var pl = TryParseSinglePolyline(el, defaultPrefix);
                    if (pl != null && pl.Points.Count >= 2) _paths.Add(pl);
                }
                else
                {
                    int idx = 0;
                    foreach (var it in el.EnumerateArray())
                    {
                        var pl = TryParseSinglePolyline(it, $"{defaultPrefix}_{++idx}");
                        if (pl != null && pl.Points.Count >= 2) _paths.Add(pl);
                    }
                }
            }
        }

        static bool LooksLikePoint(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() >= 2 && el[0].ValueKind == JsonValueKind.Number)
                return true;
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty("x", out var ex) && ex.ValueKind == JsonValueKind.Number)
                return true;
            return false;
        }

        static PathPolyline TryParseSinglePolyline(JsonElement el, string fallbackId)
        {
            var pl = new PathPolyline { Id = fallbackId, HalfWidth = 2.5f };
            JsonElement ptsEl = default;
            bool hasPts = false;

            if (el.ValueKind == JsonValueKind.Array)
            {
                ptsEl = el;
                hasPts = true;
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                pl.Id = ReadStr(el, "id", ReadStr(el, "name", fallbackId));
                float w = ReadFlt(el, "width_m", ReadFlt(el, "width", 0f));
                if (w > 0.5f) pl.HalfWidth = w * 0.5f;
                foreach (var k in new[] { "points", "waypoints", "polyline", "pts" })
                {
                    if (el.TryGetProperty(k, out var sub) && sub.ValueKind == JsonValueKind.Array)
                    { ptsEl = sub; hasPts = true; break; }
                }
            }
            if (!hasPts) return null;
            foreach (var p in ptsEl.EnumerateArray())
                if (TryReadPoint(p, out var v)) pl.Points.Add(v);
            return pl;
        }

        static bool TryReadPoint(JsonElement el, out Vector3 v)
        {
            v = Vector3.zero;
            if (el.ValueKind == JsonValueKind.Array)
            {
                int len = el.GetArrayLength();
                if (len >= 3 && el[0].ValueKind == JsonValueKind.Number)
                { v = new Vector3(el[0].GetSingle(), el[1].GetSingle(), el[2].GetSingle()); return true; }
                if (len == 2 && el[0].ValueKind == JsonValueKind.Number)
                { v = new Vector3(el[0].GetSingle(), 0f, el[1].GetSingle()); return true; }
            }
            else if (el.ValueKind == JsonValueKind.Object)
            {
                if (el.TryGetProperty("pos", out var sub)) return TryReadPoint(sub, out v);
                if (el.TryGetProperty("position", out var sub2)) return TryReadPoint(sub2, out v);
                if (el.TryGetProperty("x", out var ex) && ex.ValueKind == JsonValueKind.Number)
                {
                    float y = el.TryGetProperty("y", out var ey) && ey.ValueKind == JsonValueKind.Number ? ey.GetSingle() : 0f;
                    float z = el.TryGetProperty("z", out var ez) && ez.ValueKind == JsonValueKind.Number ? ez.GetSingle() : 0f;
                    v = new Vector3(ex.GetSingle(), y, z);
                    return true;
                }
            }
            return false;
        }

        static FoliageAnchor ParseAnchor(JsonElement el, string defaultKind, string defaultBiome, string defaultId)
        {
            if (el.ValueKind != JsonValueKind.Object) return null;
            if (!TryReadPoint(el, out var pos)) return null;

            Vector3 nrm = Vector3.up;
            if (el.TryGetProperty("normal", out var nEl) && TryReadPoint(nEl, out var nv) && nv.sqrMagnitude > 0.01f)
                nrm = nv.normalized;

            string kind = ReadStr(el, "kind", ReadStr(el, "type", defaultKind));
            string biome = ReadStr(el, "biome", defaultBiome);
            int sector = -1;
            if (el.TryGetProperty("sector", out var secEl))
            {
                if (secEl.ValueKind == JsonValueKind.Number) sector = secEl.GetInt32();
                else if (secEl.ValueKind == JsonValueKind.String) sector = BiomeKeyToSector(secEl.GetString());
            }
            if (sector < 0) sector = !string.IsNullOrEmpty(biome) ? BiomeKeyToSector(biome) : ResolveBiomeSector(pos);
            if (string.IsNullOrEmpty(biome)) biome = SectorToBiomeKey(sector);

            int tier = 1;
            if (el.TryGetProperty("tier", out var tEl) && tEl.ValueKind == JsonValueKind.Number)
                tier = tEl.GetInt32();

            int cx = -1, cz = -1;
            if (el.TryGetProperty("chunk", out var chEl) && chEl.ValueKind == JsonValueKind.Array && chEl.GetArrayLength() >= 2)
            {
                if (chEl[0].ValueKind == JsonValueKind.Number && chEl[1].ValueKind == JsonValueKind.Number)
                { cx = chEl[0].GetInt32(); cz = chEl[1].GetInt32(); }
            }

            return new FoliageAnchor
            {
                Id = ReadStr(el, "id", ReadStr(el, "name", defaultId)),
                Kind = kind,
                Biome = biome,
                GroveId = ReadStr(el, "grove_id", ""),
                Sector = sector,
                Tier = tier,
                ChunkX = cx,
                ChunkZ = cz,
                LocalPos = pos,
                Normal = nrm,
                Yaw = ReadFlt(el, "yaw", ReadFlt(el, "yaw_deg", 0f)),
                Scale = ReadFlt(el, "scale", 1f),
            };
        }

        static Vector3 ReadVec3Field(JsonElement el, string prop, Vector3 fallback)
        {
            if (el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var sub) && TryReadPoint(sub, out var v))
                return v;
            return TryReadPoint(el, out var v2) ? v2 : fallback;
        }

        static float ReadFlt(JsonElement el, string name, float def) =>
            el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : def;

        static string ReadStr(JsonElement el, string name, string def = "") =>
            el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? def) : def;

        static void BuildExclusionZones()
        {
            _clearCircles.Clear();
            _grassClearCircles.Clear();
            _biomeGrassClearCircles.Clear();

            void AddCircle(Vector3 lp, float propR, float grassR, float biomeGrassR = -1f)
            {
                var c = new Vector2(lp.x, lp.z);
                _clearCircles.Add((c, propR * propR));
                _grassClearCircles.Add((c, grassR * grassR));
                float bg = biomeGrassR >= 0f ? biomeGrassR : grassR;
                _biomeGrassClearCircles.Add((c, bg * bg));
            }

            AddCircle(ClassicIsland.LocalArrivalPortal, 13.0f, 9.5f);
            AddCircle(ClassicIsland.LocalArrivalSpawn, 9.0f, 6.2f);
            foreach (var mn in _mapNodeLocals) AddCircle(mn, 6.2f, 3.6f);
            foreach (var ar in _archLocals) AddCircle(ar, 5.2f, 2.1f);
            foreach (var wp in _waypostLocals) AddCircle(wp, 2.4f, 1.0f);
            // Keep immediate crystal & food grove bases clear by >= 1.4 m inside Rad Crater / Glitch Gorge while letting lush tufts frame them closely
            foreach (var fg in ClassicIsland.ManifestFoods) AddCircle(fg.LocalPos, 3.4f, 2.0f, 1.45f);
            // Also keep all live ClassicIslandGroves (including companion Pogo/Cuberry trees & wild Carrot beds + individual soil sockets) grass-free!
            Vector3 origin = ClassicIsland.IslandOrigin;
            foreach (var gv in ClassicIslandGroves.Groves)
            {
                if (gv == null) continue;
                Vector3 glp = gv.WorldPos - origin;
                AddCircle(glp, gv.IsTree ? 3.8f : 3.2f, gv.IsTree ? 2.1f : 1.9f, 1.45f);
                if (!gv.IsTree && gv.SpawnPoints != null)
                {
                    for (int s = 0; s < gv.SpawnPoints.Count; s++)
                        AddCircle(gv.SpawnPoints[s] - origin, 1.6f, 1.05f, 0.95f);
                }
            }
            foreach (var pr in ClassicIsland.ManifestProps)
            {
                string kl = (pr.Kind ?? "").ToLowerInvariant();
                if (kl.Contains("arch"))
                    AddCircle(pr.LocalPos, 5.2f, 2.1f, 1.8f);
                else if (kl.Contains("waypost"))
                    AddCircle(pr.LocalPos, 2.4f, 1.0f, 1.0f);
                else if (kl.Contains("crystal"))
                    AddCircle(pr.LocalPos, Mathf.Clamp(2.2f * pr.Scale, 1.8f, 3.6f), Mathf.Clamp(1.40f * pr.Scale, 1.40f, 2.2f), Mathf.Clamp(1.40f * pr.Scale, 1.40f, 1.95f));
                else
                    AddCircle(pr.LocalPos, Mathf.Clamp(2.2f * pr.Scale, 1.8f, 4.0f), Mathf.Clamp(1.35f * pr.Scale, 1.25f, 2.4f), Mathf.Clamp(1.40f * pr.Scale, 1.40f, 2.1f));
            }
            foreach (var g in ClassicIsland.ManifestGates) AddCircle(g.LocalPos, 6.0f, 3.4f, 3.0f);
        }

        static void BuildSurfaceExclusionGrids(float radius)
        {
            _pathGrid = TryBuildSurfaceGrid("island_surf_path", radius);
            _stoneGrid = TryBuildSurfaceGrid("island_surf_stone", radius);
            _sandGrid = TryBuildSurfaceGrid("island_surf_sand", radius);
            _trackGrid = TryBuildSurfaceGrid("island_surf_track", radius);
            _curbGrid = TryBuildSurfaceGrid("island_stone_curbs", radius);
        }

        static SurfaceTriGrid TryBuildSurfaceGrid(string meshName, float radius)
        {
            if (Res.Bytes(meshName + ".csm") == null) return null;
            if (!Res.Data.TryGetValue(meshName, out var data))
            {
                Res.Mesh(meshName);
                if (!Res.Data.TryGetValue(meshName, out data)) return null;
            }
            if (data.v == null || data.t == null || data.t.Length < 3) return null;
            return new SurfaceTriGrid(data.v, data.t, radius + 4f);
        }

        static float MinDistToPathCenter(float lx, float lz, out float pathHalfWidth)
        {
            pathHalfWidth = 2.5f;
            float bestD2 = float.MaxValue;
            float bestHw = 2.5f;

            for (int p = 0; p < _paths.Count; p++)
            {
                var pl = _paths[p];
                float pad = pl.HalfWidth + 14f;
                if (lx < pl.MinX - pad || lx > pl.MaxX + pad || lz < pl.MinZ - pad || lz > pl.MaxZ + pad)
                    continue;
                var pts = pl.Points;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    var a = pts[i];
                    var b = pts[i + 1];
                    float d2 = DistSqSeg2D(lx, lz, a.x, a.z, b.x, b.z);
                    if (d2 < bestD2) { bestD2 = d2; bestHw = pl.HalfWidth; }
                }
            }
            if (bestD2 == float.MaxValue) return 999f;
            pathHalfWidth = bestHw;
            return Mathf.Sqrt(bestD2);
        }

        static float MinDistToTrackCenter(float lx, float lz)
        {
            var pts = ClassicIsland.QuicksilverTrackWaypoints;
            int n = pts != null ? pts.Length : 0;
            if (n < 3) return 999f;
            var orig = ClassicIsland.IslandOrigin;
            float wx = orig.x + lx, wz = orig.z + lz;
            float bestD2 = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var a = pts[i];
                var b = pts[(i + 1) % n];
                float d2 = DistSqSeg2D(wx, wz, a.x, a.z, b.x, b.z);
                if (d2 < bestD2) bestD2 = d2;
            }
            return bestD2 == float.MaxValue ? 999f : Mathf.Sqrt(bestD2);
        }

        static bool IsInsideClearCircle(float lx, float lz, float extraPad = 0f)
        {
            for (int i = 0; i < _clearCircles.Count; i++)
            {
                var (c, r2) = _clearCircles[i];
                float dx = lx - c.x, dz = lz - c.y;
                if (extraPad > 0.01f)
                {
                    float r = Mathf.Sqrt(r2) + extraPad;
                    if (dx * dx + dz * dz < r * r) return true;
                }
                else if (dx * dx + dz * dz < r2) return true;
            }
            return false;
        }

        static bool IsInsideGrassClearCircle(float lx, float lz, float extraPad = 0f)
        {
            return IsInsideCircleList(_grassClearCircles, lx, lz, extraPad);
        }

        static bool IsInsideBiomeGrassClearCircle(float lx, float lz, float extraPad = 0f)
        {
            return IsInsideCircleList(_biomeGrassClearCircles, lx, lz, extraPad);
        }

        static bool IsInsideCircleList(List<(Vector2 center, float radSq)> circles, float lx, float lz, float extraPad)
        {
            for (int i = 0; i < circles.Count; i++)
            {
                var (c, r2) = circles[i];
                float dx = lx - c.x, dz = lz - c.y;
                if (extraPad > 0.01f)
                {
                    float r = Mathf.Sqrt(r2) + extraPad;
                    if (dx * dx + dz * dz < r * r) return true;
                }
                else if (dx * dx + dz * dz < r2) return true;
            }
            return false;
        }

        static bool IsNearBiomeVantage(float lx, float lz, float radius)
        {
            float r2 = radius * radius;
            for (int i = 0; i < ClassicIsland.Biomes.Length; i++)
            {
                var b = ClassicIsland.Biomes[i];
                if (!b.HasVantage) continue;
                float dx = lx - b.LocalVantage.x, dz = lz - b.LocalVantage.z;
                if (dx * dx + dz * dz < r2) return true;
            }
            return false;
        }

        static bool IsBlockedSurfaceForPatch(float lx, float lz, float pathPad, float plazaPad, float trackPad, float curbPad = -1f, float sandPad = -1f)
        {
            if (_pathGrid != null && _pathGrid.ContainsOrNear(lx, lz, pathPad)) return true;
            if (_stoneGrid != null && _stoneGrid.ContainsOrNear(lx, lz, plazaPad)) return true;
            if (_sandGrid != null && _sandGrid.ContainsOrNear(lx, lz, sandPad >= 0f ? sandPad : plazaPad)) return true;
            if (_trackGrid != null && _trackGrid.ContainsOrNear(lx, lz, trackPad)) return true;
            float effCurb = curbPad >= 0f ? curbPad : Mathf.Min(0.55f, Mathf.Max(0.20f, plazaPad * 0.45f));
            if (_curbGrid != null && _curbGrid.ContainsOrNear(lx, lz, effCurb)) return true;
            return false;
        }

        static bool IsClearForProp(float lx, float lz, float extraPathMargin, float extraTrackMargin, float extraCirclePad = 0f)
        {
            if (IsInsideClearCircle(lx, lz, extraCirclePad)) return false;
            float dp = MinDistToPathCenter(lx, lz, out float hw);
            if (dp < hw + extraPathMargin) return false;
            float dt = MinDistToTrackCenter(lx, lz);
            float trackHalf = Mathf.Max(4.8f, ClassicIsland.QuicksilverTrackWidth * 0.5f);
            if (dt < trackHalf + extraTrackMargin) return false;
            if (_pathGrid != null && _pathGrid.ContainsOrNear(lx, lz, Mathf.Max(0.35f, extraPathMargin * 0.55f))) return false;
            if (_trackGrid != null && _trackGrid.ContainsOrNear(lx, lz, Mathf.Max(0.8f, extraTrackMargin * 0.55f))) return false;
            if (_curbGrid != null && _curbGrid.ContainsOrNear(lx, lz, 0.55f)) return false;
            return true;
        }

        static bool IsTooCloseToAnyTree(float lx, float lz, float minSpacing)
        {
            float m2 = minSpacing * minSpacing;
            for (int i = 0; i < _placedTrees.Count; i++)
            {
                float dx = lx - _placedTrees[i].x, dz = lz - _placedTrees[i].y;
                if (dx * dx + dz * dz < m2) return true;
            }
            return false;
        }

        static bool IsTooCloseToRock(float lx, float lz, float clearance)
        {
            for (int i = 0; i < _placedRocks.Count; i++)
            {
                var (p, r) = _placedRocks[i];
                float minD = r + clearance;
                float dx = lx - p.x, dz = lz - p.y;
                if (dx * dx + dz * dz < minD * minD) return true;
            }
            return false;
        }

        static bool IsBlacklistedTemplateName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string nl = name.ToLowerInvariant();
            // Blacklist ALL inverted-taper floating-cone cypresses, pointed-stem teardrop FieldsTree01/02/03 (*_Orange),
            // small coral treeReef columns, and broken Pass-1 shaders (keep broad-rooted fieldsHeroTree01 & fieldsTreeBonsai01..04!)
            return nl.Contains("cypress")
                || nl.Contains("fieldstree01")
                || nl.Contains("fieldstree02")
                || nl.Contains("fieldstree03")
                || nl.Contains("treereef")
                || nl.Contains("goldtwistedtree")
                || nl.Contains("twistyovergrowntree")
                || nl.Contains("pinkreeftree")
                || nl.Contains("flowerslimetree");
        }

        static bool IsShroomOrFlowerTemplate(string kind, TemplateInfo tpl)
        {
            string kl = (kind ?? "").ToLowerInvariant();
            string tk = tpl != null ? (tpl.Key ?? "").ToLowerInvariant() : "";
            return kl.Contains("shroom") || kl.Contains("mushroom") || kl.Contains("flower") || kl.Contains("popp")
                || tk.Contains("shroom") || tk.Contains("mushroom") || tk.Contains("flower") || tk.Contains("popp")
                || tk.Contains("starbloom") || tk.Contains("goldpetal") || tk.Contains("reefbush");
        }

        static int BiomeKeyToSector(string key)
        {
            string k = (key ?? "").ToLowerInvariant();
            if (k.Contains("rad")) return 1;
            if (k.Contains("quant")) return 2;
            if (k.Contains("mosa")) return 3;
            if (k.Contains("quick") || k.Contains("qs")) return 4;
            if (k.Contains("glit")) return 5;
            return 0;
        }

        static string SectorToBiomeKey(int sector) => sector switch
        {
            1 => "rad",
            2 => "quantum",
            3 => "mosaic",
            4 => "quicksilver",
            5 => "glitch",
            _ => "cove",
        };

        static int ResolveBiomeSector(Vector3 localPos)
        {
            float bestD2 = float.MaxValue;
            int best = 0;
            for (int i = 0; i < ClassicIsland.Biomes.Length; i++)
            {
                var b = ClassicIsland.Biomes[i];
                float dx = localPos.x - b.LocalCenter.x;
                float dz = localPos.z - b.LocalCenter.z;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestD2) { bestD2 = d2; best = BiomeKeyToSector(b.Key); }
            }
            return best;
        }

        // ------------------------------------------------------------------ 100% magenta-proof template sanitizer & grounding

        // Strictly ConservatoryFields-safe, broad-rooted grounded tree pools (ALL inverted-taper *Cypress* blacklisted!)
        static readonly Dictionary<string, string[]> HealthyTreePools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "ShortPalm", "MediumPalm", "GreenPineTree1", "YoungCedaroak" },
            ["rad"] = new[] { "GreenPineTree1", "GreenPineTree2", "YoungCedaroak" },
            ["quantum"] = new[] { "YoungCedaroak", "ShortPalm", "MediumPalm", "GreenPineTree1" },
            ["mosaic"] = new[] { "MediumPalm", "GreenPineTree1", "YoungCedaroak", "ShortPalm" },
            ["quicksilver"] = new[] { "YoungCedaroak", "GreenPineTree2", "GreenPineTree1" },
            ["glitch"] = new[] { "GreenPineTree2", "GreenPineTree1", "YoungCedaroak" },
        };

        // Woody slope-tolerant shrubs for rock-adjacent & embankment spots (never mushrooms/wide flowers near boulders)
        static readonly Dictionary<string, string[]> HealthyWoodyShrubPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "EmeraldShrubs" },
            ["rad"] = new[] { "EmeraldShrubs" },
            ["quantum"] = new[] { "AmberShrubs", "EmeraldShrubs" },
            ["mosaic"] = new[] { "EmeraldShrubs", "AzureShrubs" },
            ["quicksilver"] = new[] { "AzureShrubs", "EmeraldShrubs" },
            ["glitch"] = new[] { "IndigoShrubs", "AzureShrubs" },
        };

        static readonly Dictionary<string, string[]> HealthyBushPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "EmeraldShrubs", "GoldpetalFlowers", "YellowReefBush" },
            ["rad"] = new[] { "EmeraldShrubs", "AzureGlowShroom", "GoldpetalFlowers" },
            ["quantum"] = new[] { "AmberShrubs", "GoldpetalFlowers", "OchrePoppies" },
            ["mosaic"] = new[] { "StarbloomFlowers", "PinkGlowFlowers", "PinkReefBush", "GoldpetalFlowers" },
            ["quicksilver"] = new[] { "AzureShrubs", "BlueReefBush", "StarbloomFlowers" },
            ["glitch"] = new[] { "IndigoShrubs", "IndigoFlowers", "TallVioletSwirlShroom", "PinkGlowShroom" },
        };

        static readonly Dictionary<string, string[]> HealthyRockPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "CoastalRock", "RockCluster", "SmallBoulder" },
            ["rad"] = new[] { "RockCluster", "RockClump", "SmallBoulder" },
            ["quantum"] = new[] { "SmallBoulder", "RockFragments", "CoastalRock" },
            ["mosaic"] = new[] { "RainbowMound", "CoastalRock", "RockCluster", "SmallBoulder" },
            ["quicksilver"] = new[] { "CoastalRockPillar", "SharpBoulder", "RockCluster" },
            ["glitch"] = new[] { "SharpBoulder", "RockClump", "RockCluster" },
        };

        static readonly Dictionary<string, string[]> HealthyCoralPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "CoralColumns", "PinkCoralColumns", "YellowReefBush", "CoastalRock" },
            ["rad"] = new[] { "AzureGlowShroom", "EmeraldShrubs", "RockCluster" },
            ["quantum"] = new[] { "GoldpetalFlowers", "SmallBoulder", "AmberShrubs" },
            ["mosaic"] = new[] { "PinkCoralColumns", "RainbowMound", "StarbloomFlowers" },
            ["quicksilver"] = new[] { "BlueReefBush", "CoastalRockPillar", "SharpBoulder" },
            ["glitch"] = new[] { "TallVioletSwirlShroom", "PinkGlowShroom", "IndigoShrubs" },
        };

        static readonly Dictionary<string, string[]> HealthyLanternPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "ConservatoryLamp", "LanternBeach" },
            ["rad"] = new[] { "ConservatoryLamp", "LabyrinthStandingLamp" },
            ["quantum"] = new[] { "LabyrinthStandingLamp", "ConservatoryLamp" },
            ["mosaic"] = new[] { "FlowerLamp", "ConservatoryLamp" },
            ["quicksilver"] = new[] { "ElectricLampPillar", "LabyrinthStandingLamp", "ConservatoryLamp" },
            ["glitch"] = new[] { "ElectricLampPillar", "LabyrinthStandingLamp", "ConservatoryLamp" },
        };

        static bool IsHealthyMaterial(Material m)
        {
            if (m == null) return false;
            var sh = m.shader;
            if (sh == null || !sh.isSupported) return false;
            string sn = sh.name ?? "";
            if (sn.Length == 0
                || sn.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0
                || sn.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        static bool HasAllHealthyMaterials(GameObject root, out string matSummary, out string failReason)
        {
            matSummary = "";
            failReason = "";
            // Checks ALL MeshRenderers including every LODGroup sub-LOD so distant LOD switches can never flash magenta!
            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            int validRenderers = 0;
            var names = new List<string>(4);

            for (int i = 0; i < renderers.Length; i++)
            {
                var mr = renderers[i];
                if (mr == null) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;

                var mats = mr.sharedMaterials;
                if (mats == null || mats.Length == 0)
                {
                    failReason = $"empty-mats on {mr.name}";
                    return false;
                }
                for (int j = 0; j < mats.Length; j++)
                {
                    var m = mats[j];
                    if (!IsHealthyMaterial(m))
                    {
                        string mn = m != null ? m.name : "null";
                        string sn = (m != null && m.shader != null) ? m.shader.name : "null";
                        failReason = $"bad-mat:{mn}({sn}) on {mr.name}";
                        return false;
                    }
                    if (names.Count < 3 && !names.Contains(m.name)) names.Add(m.name);
                }
                if (mr.enabled) validRenderers++;
            }

            if (validRenderers == 0)
            {
                failReason = "no-enabled-renderer";
                return false;
            }

            // Also strip any ParticleSystem whose renderer carries a broken/error material so particles never flash magenta
            var psRenderers = root.GetComponentsInChildren<ParticleSystemRenderer>(true);
            for (int i = 0; i < psRenderers.Length; i++)
            {
                var psr = psRenderers[i];
                if (psr == null) continue;
                var sm = psr.sharedMaterial;
                if (sm != null && !IsHealthyMaterial(sm))
                {
                    var ps = psr.GetComponent<ParticleSystem>();
                    if (ps != null) try { Object.DestroyImmediate(ps); } catch { }
                    try { Object.DestroyImmediate(psr); } catch { }
                }
            }

            matSummary = string.Join(",", names);
            return true;
        }

        static void EnsureTemplateHolder()
        {
            if (_templateHolder != null) return;
            _templateHolder = new GameObject("ClassicSlimes_FoliageTemplates");
            _templateHolder.SetActive(false);
            Object.DontDestroyOnLoad(_templateHolder);
            _templateHolder.hideFlags = HideFlags.HideAndDontSave;
        }

        static bool ShouldHaveSolidCollider(string nameOrKind, bool isTree, bool isRock, bool isLamp)
        {
            if (isTree || isRock || isLamp) return true;
            string nl = (nameOrKind ?? "").ToLowerInvariant();
            if (nl.Length == 0) return false;
            if (nl.Contains("lamp") || nl.Contains("lantern") || nl.Contains("pillar")
                || nl.Contains("tree") || nl.Contains("palm") || nl.Contains("pine") || nl.Contains("oak") || nl.Contains("bonsai") || nl.Contains("cedar")
                || nl.Contains("rock") || nl.Contains("boulder") || nl.Contains("cliff") || nl.Contains("mound")
                || nl.Contains("shroom") || nl.Contains("mushroom")
                || nl.Contains("shrub") || nl.Contains("bush") || nl.Contains("coral") || nl.Contains("fern"))
                return true;
            // Keep flat walk-through wildflowers and grass collider-free
            if (nl.Contains("flower") || nl.Contains("popp") || nl.Contains("starbloom") || nl.Contains("goldpetal") || nl.Contains("grass"))
                return false;
            return false;
        }

        static TemplateInfo GetHealthyGadgetTemplate(string decorName, bool isTree, bool keepColliders, bool isLamp = false, bool isRock = false)
        {
            if (string.IsNullOrEmpty(decorName) || IsBlacklistedTemplateName(decorName)) return null;
            bool needCol = keepColliders || ShouldHaveSolidCollider(decorName, isTree, isRock, isLamp);
            string cacheKey = decorName + (needCol ? "|C" : "|NC");
            if (_templates.TryGetValue(cacheKey, out var cached))
                return cached != null && cached.Prefab != null ? cached : null;
            if (_rejectedTemplates.Contains(decorName)) return null;

            GameObject srcPrefab = null;
            foreach (var gd in Resources.FindObjectsOfTypeAll<GadgetDefinition>())
            {
                if (gd == null || gd.prefab == null) continue;
                if (string.Equals(gd.name, decorName, StringComparison.OrdinalIgnoreCase))
                { srcPrefab = gd.prefab; break; }
            }
            if (srcPrefab == null)
            {
                _rejectedTemplates.Add(decorName);
                return null;
            }

            var info = BuildSanitizedTemplate(cacheKey, "gadget:" + decorName, srcPrefab, isTree, needCol, isLamp, isRock);
            if (info == null) _rejectedTemplates.Add(decorName);
            return info;
        }

        static TemplateInfo BuildSanitizedTemplate(string cacheKey, string sourceTag, GameObject srcPrefab, bool isTree, bool keepColliders, bool isLamp = false, bool isRock = false)
        {
            if (srcPrefab == null) return null;
            EnsureTemplateHolder();

            GameObject copy = null;
            try
            {
                copy = Object.Instantiate(srcPrefab, _templateHolder.transform);
                copy.name = "FolTpl_" + cacheKey;
                copy.transform.localPosition = Vector3.zero;
                copy.transform.localRotation = Quaternion.identity;
                copy.transform.localScale = Vector3.one;

                StripNonVisualComponents(copy, keepColliders);

                if (!HasAllHealthyMaterials(copy, out string matSummary, out string failReason))
                {
                    Log.Msg($"[island-foliage] rejected template {sourceTag}: {failReason}");
                    Object.Destroy(copy);
                    return null;
                }

                // Disable shadow casting on bushes/mushrooms/flowers for smooth GPU shadow-pass perf (keep shadows on trees, rocks & lamps)
                string stl = (sourceTag ?? "").ToLowerInvariant();
                bool isRockLike = isRock || stl.Contains("rock") || stl.Contains("boulder") || stl.Contains("mound") || stl.Contains("cliff");
                if (!isTree && !isRockLike && !isLamp)
                {
                    foreach (var mr in copy.GetComponentsInChildren<MeshRenderer>(true))
                        if (mr != null) mr.shadowCastingMode = ShadowCastingMode.Off;
                }

                MeasureTemplateBounds(copy, out float minY, out float maxY, out float footprintR);
                if (maxY - minY < 0.08f || (isLamp && maxY < 0.35f))
                {
                    Object.Destroy(copy);
                    return null;
                }

                float collarY = MeasureTrunkCollarY(copy, minY, maxY, out bool hasReadableVerts);
                // Auto-reject pointed-stem/floating-needle tree meshes whose solid r>=0.28m trunk collar starts >1.25m above minY
                if (isTree && hasReadableVerts && (collarY - minY) > 1.25f && collarY > 0.35f)
                {
                    Log.Msg($"[island-foliage] rejected tapered-stem tree {sourceTag}: minY={minY:F2} collarY={collarY:F2}");
                    Object.Destroy(copy);
                    return null;
                }

                int solidCols = 0;
                string colNote = "none";
                if (keepColliders)
                {
                    solidCols = EnsureSolidTemplateColliders(copy, sourceTag, isTree, isRockLike, isLamp, minY, maxY, footprintR, out colNote);
                }

                var info = new TemplateInfo
                {
                    Key = cacheKey,
                    Source = sourceTag,
                    Prefab = copy,
                    LocalMinY = minY,
                    LocalMaxY = maxY,
                    LocalHeight = maxY - minY,
                    TrunkCollarY = collarY,
                    FootprintRadius = Mathf.Clamp(footprintR, 0.25f, 4.5f),
                    IsTree = isTree,
                    SolidColliderCount = solidCols,
                    ColliderNote = colNote,
                    MatSummary = matSummary,
                };
                _templates[cacheKey] = info;
                return info;
            }
            catch (Exception e)
            {
                if (copy != null) { try { Object.Destroy(copy); } catch { } }
                if (Diag.Enabled) Log.Warning($"[island-foliage] template {sourceTag}: {e.Message}");
                return null;
            }
        }

        static bool IsUsableSolidCollider(Collider col)
        {
            if (col == null || col.isTrigger) return false;
            var mc = col.TryCast<MeshCollider>();
            if (mc != null)
            {
                var sm = mc.sharedMesh;
                return sm != null && sm.vertexCount >= 3;
            }
            var bc = col.TryCast<BoxCollider>();
            if (bc != null)
            {
                var sz = bc.size;
                return sz.x > 0.02f && sz.y > 0.02f && sz.z > 0.02f && sz.x < 24f && sz.y < 36f && sz.z < 24f;
            }
            var sc = col.TryCast<SphereCollider>();
            if (sc != null) return sc.radius > 0.02f && sc.radius < 12f;
            var cc = col.TryCast<CapsuleCollider>();
            if (cc != null) return cc.radius > 0.02f && cc.radius < 10f && cc.height > 0.02f;
            return true;
        }

        static bool HasUsableSolidColliderInSubtree(GameObject go)
        {
            if (go == null) return false;
            var cols = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (IsUsableSolidCollider(cols[i])) return true;
            }
            return false;
        }

        static bool IsLocalActiveUpTo(Transform tr, Transform root)
        {
            var cur = tr;
            while (cur != null && cur != root)
            {
                if (!cur.gameObject.activeSelf) return false;
                cur = cur.parent;
            }
            return cur == root;
        }

        static int EnsureSolidTemplateColliders(GameObject root, string sourceTag, bool isTree, bool isRock, bool isLamp,
            float minY, float maxY, float footprintR, out string colNote)
        {
            colNote = "none";
            if (root == null) return 0;

            int existingCount = 0;
            var cols = root.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (!IsUsableSolidCollider(c))
                {
                    if (c != null) { try { Object.DestroyImmediate(c); } catch { } }
                    continue;
                }
                // Activate pure collider-holder children that were authored inactive on gadget placement subtrees
                if (!IsLocalActiveUpTo(c.transform, root.transform))
                {
                    bool hasVisualRenderer = c.GetComponentInChildren<MeshRenderer>(true) != null;
                    if (!hasVisualRenderer)
                    {
                        var cur = c.transform;
                        while (cur != null && cur != root.transform)
                        {
                            cur.gameObject.SetActive(true);
                            cur = cur.parent;
                        }
                    }
                    else
                    {
                        continue;
                    }
                }
                c.enabled = true;
                c.gameObject.layer = 0;
                existingCount++;
            }

            if (existingCount > 0)
            {
                colNote = "native";
                return existingCount;
            }

            // Visual-only prefab with 0 solid colliders: measure accurate LOD0 local bounds and synthesize solid layer-0 collider(s)!
            var rootInv = root.transform.worldToLocalMatrix;
            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            MeshFilter bestReadableMf = null;
            int bestReadableVerts = 0;

            for (int i = 0; i < filters.Length; i++)
            {
                var mf = filters[i];
                if (mf == null || mf.sharedMesh == null) continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;
                string nl = mf.gameObject.name.ToLowerInvariant();
                if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3") || nl.Contains("billboard")) continue;
                if (IsHelperGlowSubmesh(mr, nl)) continue;

                var mesh = mf.sharedMesh;
                var mb = mesh.bounds;
                var m = rootInv * mf.transform.localToWorldMatrix;
                for (int c = 0; c < 8; c++)
                {
                    var corner = mb.center + Vector3.Scale(mb.extents, new Vector3(
                        (c & 1) == 0 ? -1f : 1f,
                        (c & 2) == 0 ? -1f : 1f,
                        (c & 4) == 0 ? -1f : 1f));
                    var lp = m.MultiplyPoint3x4(corner);
                    if (lp.x < bMin.x) bMin.x = lp.x; if (lp.x > bMax.x) bMax.x = lp.x;
                    if (lp.y < bMin.y) bMin.y = lp.y; if (lp.y > bMax.y) bMax.y = lp.y;
                    if (lp.z < bMin.z) bMin.z = lp.z; if (lp.z > bMax.z) bMax.z = lp.z;
                }

                try
                {
                    if (mesh.isReadable && mesh.vertexCount >= 3 && mesh.vertexCount > bestReadableVerts && mesh.triangles.Length <= 36000)
                    {
                        bestReadableMf = mf;
                        bestReadableVerts = mesh.vertexCount;
                    }
                }
                catch { }
            }

            if (bMin.y > bMax.y)
            {
                bMin = new Vector3(-footprintR, minY, -footprintR);
                bMax = new Vector3(footprintR, maxY, footprintR);
            }

            float cx = (bMin.x + bMax.x) * 0.5f;
            float cz = (bMin.z + bMax.z) * 0.5f;
            float h = Mathf.Max(0.40f, bMax.y - bMin.y);
            float rx = Mathf.Max(0.25f, (bMax.x - bMin.x) * 0.5f);
            float rz = Mathf.Max(0.25f, (bMax.z - bMin.z) * 0.5f);
            float extR = (rx + rz) * 0.5f;
            string sl = (sourceTag ?? "").ToLowerInvariant();
            bool isShroom = sl.Contains("shroom") || sl.Contains("mushroom");

            // Use an exact MeshCollider ONLY when the mesh is CPU-readable (Unity cannot cook non-readable asset-bundle meshes at runtime!)
            if (bestReadableMf != null && (isRock || isShroom) && !isTree)
            {
                try
                {
                    var mc = bestReadableMf.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = bestReadableMf.sharedMesh;
                    mc.convex = false;
                    mc.isTrigger = false;
                    mc.enabled = true;
                    bestReadableMf.gameObject.layer = 0;
                    colNote = "synth:mesh";
                    return 1;
                }
                catch { }
            }

            GameObject MakeColChild(string childName)
            {
                var cg = new GameObject(childName);
                cg.layer = 0;
                cg.transform.SetParent(root.transform, false);
                cg.transform.localPosition = Vector3.zero;
                cg.transform.localRotation = Quaternion.identity;
                cg.transform.localScale = Vector3.one;
                return cg;
            }

            if (isTree)
            {
                int count = 0;
                float trunkR = Mathf.Clamp(footprintR * 0.44f, 0.34f, 1.35f);
                float trunkH = Mathf.Clamp(h * 0.78f, Mathf.Max(trunkR * 2.1f, 2.0f), Mathf.Max(trunkR * 2.1f, h));
                var trunkGo = MakeColChild("AutoCol_Trunk");
                var cap = trunkGo.AddComponent<CapsuleCollider>();
                cap.direction = 1;
                cap.radius = trunkR;
                cap.height = trunkH;
                cap.center = new Vector3(cx, bMin.y + trunkH * 0.5f, cz);
                cap.isTrigger = false;
                count++;

                if (h <= 8.5f && extR >= 0.85f)
                {
                    var crownGo = MakeColChild("AutoCol_Crown");
                    var sph = crownGo.AddComponent<SphereCollider>();
                    sph.radius = Mathf.Clamp(extR * 0.52f, 0.55f, 2.10f);
                    sph.center = new Vector3(cx, bMin.y + h * 0.72f, cz);
                    sph.isTrigger = false;
                    count++;
                }
                colNote = count > 1 ? "synth:trunk+crown" : "synth:trunk";
                return count;
            }

            if (isShroom)
            {
                float stemR = Mathf.Clamp(extR * 0.32f, 0.24f, 0.90f);
                float stemH = Mathf.Max(stemR * 2.05f, h * 0.82f);
                var stemGo = MakeColChild("AutoCol_ShroomStem");
                var stem = stemGo.AddComponent<CapsuleCollider>();
                stem.direction = 1;
                stem.radius = stemR;
                stem.height = stemH;
                stem.center = new Vector3(cx, bMin.y + stemH * 0.48f, cz);
                stem.isTrigger = false;

                float capH = Mathf.Clamp(h * 0.24f, 0.28f, 1.05f);
                var capGo = MakeColChild("AutoCol_ShroomCap");
                var cap = capGo.AddComponent<BoxCollider>();
                cap.size = new Vector3(Mathf.Clamp(rx * 1.48f, 0.65f, 3.80f), capH, Mathf.Clamp(rz * 1.48f, 0.65f, 3.80f));
                cap.center = new Vector3(cx, bMax.y - capH * 0.55f, cz);
                cap.isTrigger = false;
                colNote = "synth:shroom";
                return 2;
            }

            if (isLamp)
            {
                float lampR = Mathf.Clamp(footprintR * 0.48f, 0.26f, 0.90f);
                float lampH = Mathf.Max(lampR * 2.1f, h * 0.92f);
                var lampGo = MakeColChild("AutoCol_Lamp");
                var cap = lampGo.AddComponent<CapsuleCollider>();
                cap.direction = 1;
                cap.radius = lampR;
                cap.height = lampH;
                cap.center = new Vector3(cx, bMin.y + lampH * 0.5f, cz);
                cap.isTrigger = false;
                colNote = "synth:lamp";
                return 1;
            }

            if (isRock)
            {
                var rockGo = MakeColChild("AutoCol_Rock");
                var sph = rockGo.AddComponent<SphereCollider>();
                sph.radius = Mathf.Clamp(Mathf.Min(extR * 0.78f, h * 0.52f), 0.38f, 3.20f);
                sph.center = new Vector3(cx, bMin.y + h * 0.46f, cz);
                sph.isTrigger = false;
                colNote = "synth:rock";
                return 1;
            }

            // 3D Bushes, woody shrubs, reef bushes & corals: solid fitted Sphere/Capsule volume on layer 0
            var bushGo = MakeColChild("AutoCol_Bush");
            if (h > extR * 1.55f)
            {
                float br = Mathf.Clamp(extR * 0.68f, 0.35f, 1.45f);
                float bh = Mathf.Max(br * 2.05f, h * 0.85f);
                var bc = bushGo.AddComponent<CapsuleCollider>();
                bc.direction = 1;
                bc.radius = br;
                bc.height = bh;
                bc.center = new Vector3(cx, bMin.y + bh * 0.5f, cz);
                bc.isTrigger = false;
                colNote = "synth:bushCap";
            }
            else
            {
                float br = Mathf.Clamp(Mathf.Min(extR * 0.72f, h * 0.48f), 0.38f, 1.65f);
                var bs = bushGo.AddComponent<SphereCollider>();
                bs.radius = br;
                bs.center = new Vector3(cx, bMin.y + Mathf.Clamp(h * 0.44f, 0.34f, 1.45f), cz);
                bs.isTrigger = false;
                colNote = "synth:bushSph";
            }
            return 1;
        }

        static void StripNonVisualComponents(GameObject root, bool keepSolidColliders)
        {
            if (root == null) return;
            var transforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = transforms.Length - 1; i >= 0; i--)
            {
                var tr = transforms[i];
                if (tr == null || tr == root.transform) continue;
                var go = tr.gameObject;
                int layer = go.layer;
                string nl = go.name.ToLowerInvariant();

                // Pure trigger/interaction/VFX helpers never hold solid physics colliders -> always strip
                bool isPureNonSolidHelper = layer == Layers.EnvironmentInteraction
                    || layer == Layers.ActorTrigger || layer == Layers.VacCone || layer == Layers.UI3DElements
                    || nl.Contains("envint") || nl.Contains("environment interaction") || nl.Contains("interactionrenderer")
                    || nl.Contains("preview") || nl.Contains("overlay") || nl.Contains("trigger") || nl.Contains("gadgetsite")
                    || nl.Contains("spawnjoint") || nl.Contains("shadowproxy");
                if (isPureNonSolidHelper)
                {
                    try { Object.DestroyImmediate(go); } catch { }
                    continue;
                }

                // GadgetPlacement / *blocker* / *placement* / *footprint* children often hold the ONLY solid Collider on SR2 decor prefabs!
                bool isPlacementOrBlocker = layer == Layers.GadgetPlacement
                    || nl.Contains("blocker") || nl.Contains("footprint") || nl.Contains("placement");
                if (isPlacementOrBlocker)
                {
                    if (keepSolidColliders && HasUsableSolidColliderInSubtree(go))
                    {
                        // Preserve solid physics collider(s), move to Default layer 0, and strip any gizmo/blocker debug renderer directly on helper nodes
                        bool isHelperName = nl.Contains("blocker") || nl.Contains("footprint") || nl.Contains("placement") || nl.Contains("collider");
                        if (isHelperName)
                        {
                            var helperMr = go.GetComponent<MeshRenderer>();
                            if (helperMr != null) { try { Object.DestroyImmediate(helperMr); } catch { } }
                            var helperMf = go.GetComponent<MeshFilter>();
                            if (helperMf != null) { try { Object.DestroyImmediate(helperMf); } catch { } }
                        }
                        go.layer = 0;
                    }
                    else
                    {
                        try { Object.DestroyImmediate(go); } catch { }
                    }
                }
            }

            var allComps = root.GetComponentsInChildren<Component>(true);
            for (int i = allComps.Length - 1; i >= 0; i--)
            {
                var c = allComps[i];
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
                    // Never allow cloned decor lamps/props to render real-time HDRP point-light shadow maps!
                    try { lt.shadows = LightShadows.None; lt.range = Mathf.Min(lt.range, 16f); } catch { }
                    continue;
                }
                var col = c.TryCast<Collider>();
                if (col != null)
                {
                    if (!keepSolidColliders || !IsUsableSolidCollider(col))
                    {
                        try { Object.DestroyImmediate(col); } catch { }
                    }
                    else
                    {
                        col.enabled = true;
                        col.gameObject.layer = 0;
                    }
                    continue;
                }
                string tn = "";
                try { tn = c.GetIl2CppType().Name; } catch { }
                if (tn == "HDAdditionalLightData") continue;
                try { Object.DestroyImmediate(c); } catch { }
            }

            foreach (var tr in root.GetComponentsInChildren<Transform>(true))
            {
                if (tr != null && tr.gameObject.layer != 0)
                    tr.gameObject.layer = 0;
            }
        }

        static bool IsHelperGlowSubmesh(MeshRenderer mr, string lowerName)
        {
            if (lowerName.Contains("cone") || lowerName.Contains("halo") || lowerName.Contains("beam")
                || lowerName.Contains("flare") || lowerName.Contains("godray"))
                return true;
            var mats = mr.sharedMaterials;
            if (mats != null && mats.Length > 0)
            {
                bool allGlow = true;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    string mn = m != null ? (m.name ?? "").ToLowerInvariant() : "";
                    if (!mn.Contains("conelight") && !mn.Contains("lampcone") && !mn.Contains("lightcone"))
                    { allGlow = false; break; }
                }
                if (allGlow) return true;
            }
            return false;
        }

        static void MeasureTemplateBounds(GameObject root, out float minY, out float maxY, out float footprintRadius)
        {
            minY = float.MaxValue;
            maxY = float.MinValue;
            float maxR = 0.35f;

            var rootInv = root.transform.worldToLocalMatrix;
            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            var solidCorners = new List<Vector3>(32);

            void CollectCorners(bool strictLod0)
            {
                solidCorners.Clear();
                for (int i = 0; i < filters.Length; i++)
                {
                    var mf = filters[i];
                    if (mf == null || mf.sharedMesh == null) continue;
                    var mr = mf.GetComponent<MeshRenderer>();
                    if (mr == null || !mr.enabled) continue;
                    string nl = mf.gameObject.name.ToLowerInvariant();
                    if (strictLod0)
                    {
                        if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3") || nl.Contains("billboard")) continue;
                        if (IsHelperGlowSubmesh(mr, nl)) continue;
                    }

                    var mb = mf.sharedMesh.bounds;
                    var m = rootInv * mf.transform.localToWorldMatrix;
                    for (int c = 0; c < 8; c++)
                    {
                        var corner = mb.center + Vector3.Scale(mb.extents, new Vector3(
                            (c & 1) == 0 ? -1f : 1f,
                            (c & 2) == 0 ? -1f : 1f,
                            (c & 4) == 0 ? -1f : 1f));
                        solidCorners.Add(m.MultiplyPoint3x4(corner));
                    }
                }
            }

            // Pass 1: measure true solid LOD0 geometry (ignoring volumetric lamp cones / distant LODs)
            CollectCorners(true);
            if (solidCorners.Count == 0) CollectCorners(false);

            for (int i = 0; i < solidCorners.Count; i++)
            {
                float y = solidCorners[i].y;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }

            // Never fall back to Renderer.bounds on inactive template GameObjects (stale/zero world bounds)!
            if (minY > maxY) { minY = 0f; maxY = 1f; }

            // Pass 2: with final minY/maxY known, measure true base trunk/footing radius near the bottom
            float baseBandY = minY + Mathf.Min(2.0f, (maxY - minY) * 0.30f + 0.45f);
            for (int i = 0; i < solidCorners.Count; i++)
            {
                var lp = solidCorners[i];
                if (lp.y <= baseBandY)
                {
                    float r = Mathf.Sqrt(lp.x * lp.x + lp.z * lp.z);
                    if (r > maxR) maxR = r;
                }
            }
            footprintRadius = Mathf.Clamp(maxR * 0.52f, 0.30f, 3.2f);
        }

        /// <summary>
        /// Measures the lowest localY where actual solid trunk/base vertices reach horizontal radius &gt;= 0.28 m
        /// (falling back to LOD0 sub-mesh bounds when m_IsReadable == false) so tapered/pointed stems never hover!
        /// </summary>
        static float MeasureTrunkCollarY(GameObject root, float minY, float maxY, out bool hasReadableVerts)
        {
            hasReadableVerts = false;
            const float MinCollarR = 0.28f;
            const float MinCollarRSq = MinCollarR * MinCollarR;

            var rootInv = root.transform.worldToLocalMatrix;
            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            float vertCollarY = float.MaxValue;
            float boundsCollarY = float.MaxValue;
            float scanCeilingY = minY + Mathf.Min(4.5f, Mathf.Max(1.2f, (maxY - minY) * 0.45f));

            for (int i = 0; i < filters.Length; i++)
            {
                var mf = filters[i];
                if (mf == null || mf.sharedMesh == null) continue;
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;
                string nl = mf.gameObject.name.ToLowerInvariant();
                if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3") || nl.Contains("billboard")) continue;
                if (IsHelperGlowSubmesh(mr, nl)) continue;

                var mesh = mf.sharedMesh;
                var m = rootInv * mf.transform.localToWorldMatrix;

                // Sub-mesh bounds collar check (works even on non-readable asset-bundle meshes)
                var mb = mesh.bounds;
                float subMinY = float.MaxValue, subMaxR = 0f;
                for (int c = 0; c < 8; c++)
                {
                    var corner = mb.center + Vector3.Scale(mb.extents, new Vector3(
                        (c & 1) == 0 ? -1f : 1f,
                        (c & 2) == 0 ? -1f : 1f,
                        (c & 4) == 0 ? -1f : 1f));
                    var lp = m.MultiplyPoint3x4(corner);
                    if (lp.y < subMinY) subMinY = lp.y;
                    float r = Mathf.Sqrt(lp.x * lp.x + lp.z * lp.z);
                    if (r > subMaxR) subMaxR = r;
                }
                if (subMaxR >= MinCollarR && subMinY < boundsCollarY)
                    boundsCollarY = subMinY;

                // Exact vertex collar check when mesh is CPU-readable
                try
                {
                    if (mesh.isReadable)
                    {
                        var verts = mesh.vertices;
                        if (verts != null && verts.Length > 0)
                        {
                            hasReadableVerts = true;
                            for (int v = 0; v < verts.Length; v++)
                            {
                                var lp = m.MultiplyPoint3x4(verts[v]);
                                if (lp.y > scanCeilingY) continue;
                                if (lp.x * lp.x + lp.z * lp.z >= MinCollarRSq && lp.y < vertCollarY)
                                    vertCollarY = lp.y;
                            }
                        }
                    }
                }
                catch { }
            }

            if (hasReadableVerts && vertCollarY < float.MaxValue * 0.5f)
                return vertCollarY;
            if (boundsCollarY < float.MaxValue * 0.5f)
                return boundsCollarY;
            return minY;
        }

        enum GroundingMode
        {
            Tree,
            Rock,
            CliffRock,
            ShroomOrFlower,
            Bush,
            Lamp,
        }

        static readonly Vector2[] Ring8Dirs =
        {
            new Vector2(1f, 0f),
            new Vector2(0.70710678f, 0.70710678f),
            new Vector2(0f, 1f),
            new Vector2(-0.70710678f, 0.70710678f),
            new Vector2(-1f, 0f),
            new Vector2(-0.70710678f, -0.70710678f),
            new Vector2(0f, -1f),
            new Vector2(0.70710678f, -0.70710678f),
        };

        static bool TryRaycastTerrain(float lx, float lz, out Vector3 worldHit, out Vector3 worldNormal)
        {
            var col = ClassicIsland.TerrainCollider;
            var origin = ClassicIsland.IslandOrigin;
            if (col != null)
            {
                var ray = new Ray(new Vector3(origin.x + lx, origin.y + 140f, origin.z + lz), Vector3.down);
                if (col.Raycast(ray, out var hit, 200f))
                {
                    worldHit = hit.point;
                    worldNormal = hit.normal;
                    return true;
                }
            }
            return ClassicIsland.SampleIslandGround(new Vector3(lx, 0f, lz), out worldHit, out worldNormal);
        }

        /// <summary>
        /// Multi-point footprint sampler on ClassicIsland.TerrainCollider: center + 8 perimeter points (for trees &amp; rocks)
        /// or center + 4 cardinal corners (for bushes, mushrooms, flowers &amp; lamps).
        /// </summary>
        static bool SampleFootprint(float lx, float lz, float footR, bool ring8, float minAllowedWorldY,
            out Vector3 centerHit, out Vector3 centerNormal, out float minGroundY, out float maxGroundY, out Vector3 fittedNormal)
        {
            centerHit = Vector3.zero;
            centerNormal = Vector3.up;
            minGroundY = 0f;
            maxGroundY = 0f;
            fittedNormal = Vector3.up;

            if (!TryRaycastTerrain(lx, lz, out centerHit, out centerNormal)) return false;
            if (centerHit.y < minAllowedWorldY) return false;

            float r = Mathf.Clamp(footR, 0.35f, 4.5f);
            minGroundY = centerHit.y;
            maxGroundY = centerHit.y;

            Vector3 pE = centerHit, pN = centerHit, pW = centerHit, pS = centerHit;
            int step = ring8 ? 1 : 2;
            for (int i = 0; i < 8; i += step)
            {
                var d = Ring8Dirs[i];
                if (!TryRaycastTerrain(lx + d.x * r, lz + d.y * r, out var h, out _)) return false;
                if (h.y < minAllowedWorldY - 1.5f) return false;
                if (h.y < minGroundY) minGroundY = h.y;
                if (h.y > maxGroundY) maxGroundY = h.y;
                if (i == 0) pE = h;
                else if (i == 2) pN = h;
                else if (i == 4) pW = h;
                else if (i == 6) pS = h;
            }

            Vector3 cr = Vector3.Cross(pN - pS, pE - pW);
            float mag = cr.magnitude;
            if (mag > 1e-4f)
            {
                fittedNormal = cr / mag;
                if (fittedNormal.y < 0f) fittedNormal = -fittedNormal;
            }
            else
            {
                fittedNormal = centerNormal;
            }
            return true;
        }

        static GroundingMode ResolveGroundingMode(string kind, TemplateInfo tpl, bool isCliff = false)
        {
            if (isCliff) return GroundingMode.CliffRock;
            string kl = (kind ?? "").ToLowerInvariant();
            if (tpl != null && tpl.IsTree) return GroundingMode.Tree;
            if (kl.Contains("tree") || kl.Contains("palm") || kl.Contains("pine") || kl.Contains("oak") || kl.Contains("cypress"))
                return GroundingMode.Tree;
            if (kl.Contains("lantern") || kl.Contains("lamp") || kl.Contains("waypost"))
                return GroundingMode.Lamp;
            if (kl.Contains("rock") || kl.Contains("boulder") || kl.Contains("cliff") || kl.Contains("pillar") || kl.Contains("stone"))
                return GroundingMode.Rock;
            if (IsShroomOrFlowerTemplate(kl, tpl))
                return GroundingMode.ShroomOrFlower;
            return GroundingMode.Bush;
        }

        /// <summary>
        /// Places a template using strict multi-point TerrainCollider footprint grounding so 0 trees, boulders,
        /// mushrooms, flowers, bushes, or lamps EVER hover on slopes or show downhill air gaps!
        /// </summary>
        static GameObject TryPlaceGroundedProp(TemplateInfo tpl, Transform parent, string objName,
            Vector3 localPos, float yaw, float scale, GroundingMode mode)
        {
            if (tpl == null || tpl.Prefab == null || parent == null) return null;

            Vector3 origin = ClassicIsland.IslandOrigin;
            float footR;
            bool ring8;
            float minSeaY;
            float embedBelowMin;
            float slopeAlignFrac = 0f;

            switch (mode)
            {
                case GroundingMode.Tree:
                    footR = Mathf.Clamp(tpl.FootprintRadius * scale, 0.70f, 3.6f);
                    ring8 = true;
                    minSeaY = origin.y + 1.1f;
                    embedBelowMin = 0.45f;
                    break;
                case GroundingMode.CliffRock:
                    footR = Mathf.Clamp(tpl.FootprintRadius * scale, 0.65f, 4.2f);
                    ring8 = true;
                    minSeaY = origin.y - 2.0f;
                    embedBelowMin = 0.32f;
                    slopeAlignFrac = 0.45f;
                    break;
                case GroundingMode.Rock:
                    footR = Mathf.Clamp(tpl.FootprintRadius * scale, 0.45f, 3.5f);
                    ring8 = true;
                    minSeaY = origin.y + 0.8f;
                    embedBelowMin = 0.32f;
                    slopeAlignFrac = 0.45f;
                    break;
                case GroundingMode.ShroomOrFlower:
                    if (IsTooCloseToRock(localPos.x, localPos.z, 2.2f))
                    {
                        _propSlopeRejectedCount++;
                        return null;
                    }
                    footR = Mathf.Clamp(tpl.FootprintRadius * scale, 0.55f, 2.2f);
                    ring8 = false;
                    minSeaY = origin.y + 1.0f;
                    embedBelowMin = 0.12f;
                    slopeAlignFrac = 0.45f;
                    break;
                case GroundingMode.Lamp:
                    footR = Mathf.Clamp(tpl.FootprintRadius * scale, 0.45f, 1.3f);
                    ring8 = false;
                    minSeaY = origin.y + 1.1f;
                    embedBelowMin = 0.20f;
                    break;
                default: // Bush
                    footR = Mathf.Clamp(tpl.FootprintRadius * scale, 0.55f, 2.2f);
                    ring8 = false;
                    minSeaY = origin.y + 1.0f;
                    embedBelowMin = 0.18f;
                    slopeAlignFrac = 0.42f;
                    break;
            }

            if (!SampleFootprint(localPos.x, localPos.z, footR, ring8, minSeaY,
                out var centerHit, out var centerNormal, out float minGroundY, out float maxGroundY, out var fittedNormal))
            {
                _propSlopeRejectedCount++;
                return null;
            }

            float spread = maxGroundY - minGroundY;
            switch (mode)
            {
                case GroundingMode.Tree:
                    // Strictly reject sloped tree spots where 9-point footprint spread exceeds 0.60 m!
                    if (spread > 0.60f || centerNormal.y < 0.78f)
                    {
                        _propSlopeRejectedCount++;
                        return null;
                    }
                    break;
                case GroundingMode.CliffRock:
                case GroundingMode.Rock:
                    // Skip extreme razor-lip ledges where downhill drop exceeds 60% of rock height
                    if ((centerHit.y - minGroundY) > 0.60f * Mathf.Max(0.8f, tpl.LocalHeight * scale))
                    {
                        _propSlopeRejectedCount++;
                        return null;
                    }
                    break;
                case GroundingMode.ShroomOrFlower:
                    // Multi-stem mushrooms & wide flower clusters ONLY on flat/gentle ground (nrm.y >= 0.92, spread <= 0.18 m)
                    if (centerNormal.y < 0.92f || fittedNormal.y < 0.92f || spread > 0.18f)
                    {
                        _propSlopeRejectedCount++;
                        return null;
                    }
                    break;
                case GroundingMode.Lamp:
                    if (centerNormal.y < 0.80f || spread > 0.38f)
                    {
                        _propSlopeRejectedCount++;
                        return null;
                    }
                    break;
                default: // Bush
                    if (centerNormal.y < 0.78f || spread > 0.55f)
                    {
                        _propSlopeRejectedCount++;
                        return null;
                    }
                    break;
            }

            // Never lift a prefab's authored ground plane (local y = 0) above minGroundY!
            // For trees, seat the measured r>=0.28m TrunkCollarY (or local y=0 if collar is below pivot) strictly at minGroundY - 0.45 m
            // (short <3m bonsai cap collar offset to 22% of height so tiny bonsai never bury their whole crown).
            // For rocks/bushes/mushrooms/lamps, pull positive LocalMinY down so 0 mesh edges ever hover!
            float effTreeCollar = tpl.LocalHeight < 3.0f
                ? Mathf.Min(tpl.TrunkCollarY, tpl.LocalMinY + tpl.LocalHeight * 0.22f)
                : tpl.TrunkCollarY;
            float refBottom = mode == GroundingMode.Tree
                ? Mathf.Max(0f, Mathf.Max(tpl.LocalMinY, effTreeCollar))
                : Mathf.Max(0f, tpl.LocalMinY);
            float worldY = minGroundY - embedBelowMin - refBottom * scale;

            Quaternion rot = Quaternion.Euler(0f, yaw, 0f);
            if (slopeAlignFrac > 0.01f && fittedNormal.y > 0.55f)
            {
                var tilt = Quaternion.FromToRotation(Vector3.up, Vector3.Slerp(Vector3.up, fittedNormal, slopeAlignFrac));
                rot = tilt * rot;
            }

            var inst = Object.Instantiate(tpl.Prefab, parent);
            inst.name = objName;
            inst.transform.SetPositionAndRotation(new Vector3(centerHit.x, worldY, centerHit.z), rot);
            inst.transform.localScale = Vector3.one * scale;
            inst.SetActive(true);

            if (mode == GroundingMode.Rock || mode == GroundingMode.CliffRock)
                _placedRocks.Add((new Vector2(localPos.x, localPos.z), Mathf.Max(0.65f, footR)));

            return inst;
        }

        /// <summary>
        /// Harvests verified broad-rooted live ConservatoryFields scene trees &amp; bushes (fieldsHeroTree01,
        /// fieldsTreeBonsai01..04, fieldsBush02, etc.; ALL pointed-stem FieldsTree01/02/03 &amp; cypresses excluded) — 100% magenta-proof!
        /// </summary>
        static void ScanLiveSceneTemplates()
        {
            if (_sceneTemplatesScanned) return;
            _sceneTemplatesScanned = true;
            PruneDeadTemplates();

            // If a prior build at Conservatory already harvested full healthy DontDestroyOnLoad scene templates,
            // keep all of them intact (especially when island rebuild runs 1,100 m away on Classic Island!).
            if (_heroTreeTpl != null && _sceneBonsaiTrees.Count >= 4
                && _sceneBushes.Count >= 4 && _sceneRocks.Count >= 6 && _sceneLamps.Count >= 2)
                return;

            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool IsUnderModRoot(Transform tr)
                {
                    if (tr == null) return true;
                    if (_foliageRoot != null && tr.IsChildOf(_foliageRoot)) return true;
                    if (_templateHolder != null && tr.IsChildOf(_templateHolder.transform)) return true;
                    if (ClassicIsland.IslandRoot != null && tr.IsChildOf(ClassicIsland.IslandRoot.transform)) return true;
                    return false;
                }

                void TryHarvestCandidate(GameObject candidate, string categoryHint)
                {
                    if (candidate == null || IsUnderModRoot(candidate.transform)) return;
                    string clean = candidate.name ?? "";
                    int p = clean.IndexOf('(');
                    if (p > 0) clean = clean.Substring(0, p).Trim();
                    string cl = clean.ToLowerInvariant();
                    if (string.IsNullOrEmpty(clean) || IsBlacklistedTemplateName(clean) || !seen.Add(categoryHint + ":" + clean)) return;
                    string cacheKey = "Scene_" + clean;
                    if (_templates.ContainsKey(cacheKey)) return;

                    bool isHero = cl.Contains("fieldsherotree") && !cl.Contains("skirt");
                    if (cl.Contains("skirt") || cl.Contains("lampcone")) return;
                    bool isBonsai = cl.Contains("bonsai");
                    bool isTree = isHero || isBonsai || categoryHint == "tree";
                    bool isBush = categoryHint == "bush";
                    bool isRock = categoryHint == "rock";
                    bool isLamp = categoryHint == "lamp";

                    bool keepSolid = isTree || isBush || isRock || isLamp || ShouldHaveSolidCollider(clean, isTree, isRock, isLamp);
                    var info = BuildSanitizedTemplate(cacheKey, "scene:" + clean, candidate, isTree, keepSolid, isLamp, isRock);
                    if (info == null) return;

                    if (isHero && _heroTreeTpl == null) _heroTreeTpl = info;
                    else if (isBonsai) _sceneBonsaiTrees.Add(info);
                    else if (isTree) _sceneCanopyTrees.Add(info);
                    else if (isBush) _sceneBushes.Add(info);
                    else if (isRock) _sceneRocks.Add(info);
                    else if (isLamp) _sceneLamps.Add(info);
                }

                // Pass 1: Scan LODGroups (including SECTR-deactivated cells) in loaded zoneConservatory / zoneFields
                foreach (var lg in Object.FindObjectsOfType<LODGroup>(true))
                {
                    if (lg == null) continue;
                    var go = lg.gameObject;
                    if (IsUnderModRoot(go.transform)) continue;
                    string sn = go.scene.name ?? "";
                    if (!sn.StartsWith("zoneConservatory", StringComparison.OrdinalIgnoreCase)
                        && !sn.StartsWith("zoneFields", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string nl = go.name.ToLowerInvariant();
                    if (nl.Contains("proxy") || nl.Contains("vista") || nl.Contains("cliffwall") || nl.Contains("fruit")) continue;

                    if (nl.Contains("fieldsherotree"))
                    {
                        if (_heroTreeTpl == null) TryHarvestCandidate(go, "tree");
                    }
                    else if (nl.Contains("fieldstreebonsai"))
                    {
                        if (_sceneBonsaiTrees.Count < 4) TryHarvestCandidate(go, "tree");
                    }
                    else if (nl.Contains("fieldsbush02") || nl.Contains("fieldsbush01") || nl.Contains("fieldsbush"))
                    {
                        if (_sceneBushes.Count < 6) TryHarvestCandidate(go, "bush");
                    }
                }

                // Pass 2: General live MeshRenderer scan for additional healthy broad-rooted trees, bushes, rocks & lamps
                foreach (var mr in Object.FindObjectsOfType<MeshRenderer>())
                {
                    if (mr == null || !mr.enabled) continue;
                    if (IsUnderModRoot(mr.transform)) continue;
                    string sn = mr.gameObject.scene.name ?? "";
                    if (!sn.StartsWith("zoneConservatory", StringComparison.OrdinalIgnoreCase)
                        && !sn.StartsWith("zoneFields", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string nl = mr.gameObject.name.ToLowerInvariant();
                    if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3")
                        || nl.Contains("proxy") || nl.Contains("collider") || nl.Contains("blocker")
                        || nl.Contains("shadow") || nl.Contains("vista") || nl.Contains("cliffwall"))
                        continue;

                    GameObject candidate = mr.gameObject;
                    var lg = mr.GetComponentInParent<LODGroup>();
                    if (lg != null && lg.gameObject.transform.childCount <= 12)
                        candidate = lg.gameObject;

                    string cn = candidate.name.ToLowerInvariant();
                    if (IsBlacklistedTemplateName(cn)) continue;
                    bool isTree = (cn.Contains("tree") || cn.Contains("palm") || cn.Contains("pine") || cn.Contains("oak"))
                                  && !cn.Contains("stump") && !cn.Contains("log") && !cn.Contains("fruit") && !cn.Contains("branch")
                                  && !cn.Contains("fieldstree0");
                    bool isBush = !isTree && (cn.Contains("bush") || cn.Contains("shrub") || cn.Contains("fern"));
                    bool isRock = !isTree && !isBush && (cn.Contains("boulder") || cn.Contains("rockcluster") || cn.Contains("decofieldsrock") || cn.Contains("rock01") || cn.Contains("rock02"));
                    bool isLamp = !isTree && !isBush && !isRock && (cn.Contains("lamp") || cn.Contains("lantern"));

                    if (!isTree && !isBush && !isRock && !isLamp) continue;
                    if (isTree && _sceneCanopyTrees.Count >= 10 && _sceneBonsaiTrees.Count >= 4 && _heroTreeTpl != null) continue;
                    if (isBush && _sceneBushes.Count >= 10) continue;
                    if (isRock && _sceneRocks.Count >= 8) continue;
                    if (isLamp && _sceneLamps.Count >= 4) continue;

                    var b = mr.bounds;
                    if (isTree && (b.size.y < 3.0f || b.size.y > 26f || b.size.x > 22f)) continue;
                    if (isBush && (b.size.y < 0.35f || b.size.y > 4.5f || b.size.x > 6.0f)) continue;
                    if (isRock && (b.size.y < 0.45f || b.size.y > 7.5f || b.size.x > 9.5f)) continue;
                    if (isLamp && (b.size.y < 0.7f || b.size.y > 6.0f)) continue;

                    TryHarvestCandidate(candidate, isTree ? "tree" : isBush ? "bush" : isRock ? "rock" : "lamp");
                }
            }
            catch (Exception e)
            {
                if (Diag.Enabled) Log.Warning("[island-foliage] ScanLiveSceneTemplates: " + e.Message);
            }
        }

        static TemplateInfo PickHealthyTemplate(string biome, string kind, int seedIndex, bool isTier0Horizon = false, string explicitName = null)
        {
            string b = string.IsNullOrEmpty(biome) ? "cove" : biome;
            string k = (kind ?? "bush").ToLowerInvariant();
            bool isTree = k.Contains("tree") || k.Contains("palm") || k.Contains("cypress") || k.Contains("pine") || k.Contains("oak");
            bool isRock = k.Contains("rock") || k.Contains("boulder") || k.Contains("cliff") || k.Contains("pillar") || k.Contains("stone");
            bool isLantern = k.Contains("lantern") || k.Contains("lamp") || k.Contains("waypost");
            bool isCoral = k.Contains("coral") || k.Contains("reef") || k.Contains("shroom") || k.Contains("mushroom");
            bool isWoodyShrub = k == "woody_shrub";
            bool keepCol = isTree || isRock || isLantern || isWoodyShrub || isCoral || ShouldHaveSolidCollider(k, isTree, isRock, isLantern);

            // For trees, weave iconic broad-rooted live ConservatoryFields trees (fieldsHeroTree01, fieldsTreeBonsai01..04)
            // directly alongside verified broad-rooted biome GadgetDefinitions (0 FieldsTree01/02/03 teardrops or spire cypresses!)
            if (isTree)
            {
                if (isTier0Horizon && _heroTreeTpl != null && (b == "cove" || b == "rad" || b == "mosaic") && (seedIndex % 5 == 0))
                    return _heroTreeTpl;

                if (_sceneBonsaiTrees.Count > 0 && (b == "quantum" || b == "mosaic" || b == "quicksilver") && (seedIndex % 3 == 0))
                    return _sceneBonsaiTrees[Math.Abs(seedIndex) % _sceneBonsaiTrees.Count];

                if (_sceneCanopyTrees.Count > 0 && (seedIndex % 2 == 0 || b == "mosaic" || b == "quantum"))
                    return _sceneCanopyTrees[Math.Abs(seedIndex / 2) % _sceneCanopyTrees.Count];
            }

            if (isWoodyShrub)
            {
                if (_sceneBushes.Count > 0 && (seedIndex % 2 == 0))
                    return _sceneBushes[Math.Abs(seedIndex) % _sceneBushes.Count];
                if (!HealthyWoodyShrubPools.TryGetValue(b, out var wPool) || wPool.Length == 0)
                    wPool = HealthyWoodyShrubPools["cove"];
                for (int t = 0; t < wPool.Length; t++)
                {
                    var wi = GetHealthyGadgetTemplate(wPool[(Math.Abs(seedIndex) + t) % wPool.Length], false, true, false, false);
                    if (wi != null) return wi;
                }
                if (_sceneBushes.Count > 0) return _sceneBushes[Math.Abs(seedIndex) % _sceneBushes.Count];
                return null;
            }

            // Lush live fieldsBush02 mixed naturally into shrub groves
            if (!isTree && !isRock && !isLantern && !isCoral && _sceneBushes.Count > 0 && (seedIndex % 3 == 0))
                return _sceneBushes[Math.Abs(seedIndex) % _sceneBushes.Count];

            // 1. Explicit GadgetDefinition if named specifically in manifest (blocked if blacklisted cypress!)
            if (!string.IsNullOrEmpty(explicitName) && !IsBlacklistedTemplateName(explicitName))
            {
                string el = explicitName.ToLowerInvariant();
                if (el != "flora" && el != "tree" && el != "bush" && el != "rock" && el != "lantern"
                    && el != "grass" && el != "coral" && el != "cliff_boulder" && el != "cliff_rock"
                    && el != "roadside" && el != "shrub" && el != "flower")
                {
                    bool exKeepCol = ShouldHaveSolidCollider(explicitName, isTree, isRock, isLantern);
                    var ex = GetHealthyGadgetTemplate(explicitName, isTree, exKeepCol, isLantern, isRock);
                    if (ex != null) return ex;
                }
            }

            // 2. Biome-matched healthy GadgetDefinition pool
            var dict = isLantern ? HealthyLanternPools
                : isTree ? HealthyTreePools
                : isRock ? HealthyRockPools
                : isCoral ? HealthyCoralPools
                : HealthyBushPools;

            if (!dict.TryGetValue(b, out var pool) || pool.Length == 0)
                pool = dict["cove"];

            for (int t = 0; t < pool.Length; t++)
            {
                string itemName = pool[(Math.Abs(seedIndex) + t) % pool.Length];
                // Decide solid collision per actual prefab (solid for trees/mushrooms/shrubs/bushes/corals/rocks/lamps; walk-through for flat wildflowers!)
                bool itemKeepCol = ShouldHaveSolidCollider(itemName, isTree, isRock, isLantern);
                var info = GetHealthyGadgetTemplate(itemName, isTree, itemKeepCol, isLantern, isRock);
                if (info != null) return info;
            }

            // 3. Guaranteed healthy live ConservatoryFields scene fallback
            if (isTree && _sceneCanopyTrees.Count > 0) return _sceneCanopyTrees[Math.Abs(seedIndex) % _sceneCanopyTrees.Count];
            if (isTree && _sceneBonsaiTrees.Count > 0) return _sceneBonsaiTrees[Math.Abs(seedIndex) % _sceneBonsaiTrees.Count];
            if (isRock && _sceneRocks.Count > 0) return _sceneRocks[Math.Abs(seedIndex) % _sceneRocks.Count];
            if (isLantern && _sceneLamps.Count > 0) return _sceneLamps[Math.Abs(seedIndex) % _sceneLamps.Count];
            if (_sceneBushes.Count > 0) return _sceneBushes[Math.Abs(seedIndex) % _sceneBushes.Count];
            return null;
        }

        // ------------------------------------------------------------------ adopt existing landmarks / gates / cliffs

        static void EnforceNoShadowLights(Transform root)
        {
            if (root == null) return;
            var lights = root.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                var lt = lights[i];
                if (lt == null) continue;
                try { lt.shadows = LightShadows.None; lt.range = Mathf.Min(lt.range, 16f); } catch { }
            }
        }

        static void AdoptExistingIslandProps(Transform islandRoot, float radius, float cellSize)
        {
            Vector3 origin = ClassicIsland.IslandOrigin;

            var landmarks = islandRoot.Find("Landmarks");
            if (landmarks != null)
            {
                var children = CollectDirectChildren(landmarks);
                for (int i = 0; i < children.Count; i++)
                {
                    var ch = children[i];
                    if (ch == null) continue;
                    EnforceNoShadowLights(ch);
                    string nl = ch.name.ToLowerInvariant();
                    // Never stuff whole-island curb or terrain surface meshes into a single chunk!
                    if (nl.Contains("curb") || nl.Contains("surf")) continue;
                    Vector3 lp = ch.position - origin;
                    bool isHorizonLandmark = (nl.Contains("mosaic") && nl.Contains("crystal"))
                        || (nl.Contains("crystal") && (lp.y >= 32f || ch.localScale.x >= 1.35f))
                        || nl.Contains("arch");
                    if (isHorizonLandmark)
                    {
                        ch.SetParent(_tier0Root, true);
                        Tier0LandmarkCount++;
                    }
                    else
                    {
                        int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                        ch.SetParent(_chunks[cIdx].MidRoot.transform, true);
                        _chunks[cIdx].MidObjectCount++;
                        Tier1AdoptedPropCount++;
                    }
                }
            }

            var gates = islandRoot.Find("QuicksilverGates");
            if (gates != null)
            {
                var children = CollectDirectChildren(gates);
                for (int i = 0; i < children.Count; i++)
                {
                    var ch = children[i];
                    if (ch == null) continue;
                    EnforceNoShadowLights(ch);
                    Vector3 lp = ch.position - origin;
                    int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                    ch.SetParent(_chunks[cIdx].MidRoot.transform, true);
                    _chunks[cIdx].MidObjectCount++;
                    Tier1AdoptedPropCount++;
                }
            }

            foreach (var groupName in new[] { "NativeCliffs", "NativeFlora" })
            {
                var grp = islandRoot.Find(groupName);
                if (grp == null) continue;
                var children = CollectDirectChildren(grp);
                for (int i = 0; i < children.Count; i++)
                {
                    var ch = children[i];
                    if (ch == null) continue;
                    EnforceNoShadowLights(ch);
                    Vector3 lp = ch.position - origin;
                    int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                    ch.SetParent(_chunks[cIdx].MidRoot.transform, true);
                    _chunks[cIdx].MidObjectCount++;
                    Tier1AdoptedPropCount++;
                    if (groupName == "NativeCliffs")
                    {
                        _adoptedCliffCount++;
                        float approxR = Mathf.Clamp(ch.localScale.x * 1.85f, 1.2f, 4.5f);
                        _placedRocks.Add((new Vector2(lp.x, lp.z), approxR));
                    }
                    else _adoptedFloraCount++;
                }
            }
        }

        static List<Transform> CollectDirectChildren(Transform parent)
        {
            int n = parent.childCount;
            var list = new List<Transform>(n);
            for (int i = 0; i < n; i++) list.Add(parent.GetChild(i));
            return list;
        }

        // ------------------------------------------------------------------ Tier-0 horizon + Tier-1 forest groves & cliffs

        static void BuildForestsAndCliffs(float radius, float cellSize)
        {
            var rng = new System.Random(1402026);
            var seenGroves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Place Native Cliffs (80 coastal & canyon boulders -> Tier-1 Mid chunks; skip if already adopted)
            if (_adoptedCliffCount == 0)
            for (int i = 0; i < _cliffAnchors.Count; i++)
            {
                var sp = _cliffAnchors[i];
                var tpl = PickHealthyTemplate(sp.Biome, "cliff", i, false, sp.Kind);
                if (tpl == null) continue;

                float scale = Mathf.Clamp(sp.Scale, 0.9f, 3.6f);
                int cIdx = ResolveChunkIndex(sp, radius, cellSize);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    string.IsNullOrEmpty(sp.Id) ? $"Cliff_{sp.Biome}_{i}" : sp.Id,
                    sp.LocalPos, sp.Yaw, scale, GroundingMode.CliffRock);
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                Tier1CliffCount++;
            }

            // 2. Partition Wave-2 native_scatter (689 anchors):
            //    - tier == 0 trees -> Tier-0 Always-Active Horizon Silhouette Canopy Trees (~60!)
            //    - tier == 1 trees -> Tier-1 Multi-Species Forest Groves
            //    - rocks first, then bushes/shrooms/flowers/lanterns -> Tier-1 chunks (so mushrooms/flowers stay >= 2.2 m clear of all boulders!)
            //    - grass anchors -> skipped here (rendered by native SR2 instanced grass!)
            if (_adoptedFloraCount > 50) return;
            var tier0Trees = new List<FoliageAnchor>();
            var tier1Trees = new List<FoliageAnchor>();
            var rockAnchors = new List<FoliageAnchor>();
            var otherAnchors = new List<FoliageAnchor>();

            for (int i = 0; i < _scatterAnchors.Count; i++)
            {
                var a = _scatterAnchors[i];
                string kl = (a.Kind ?? "").ToLowerInvariant();
                if (kl == "grass") continue;
                bool isTree = kl.Contains("tree") || kl.Contains("palm") || kl.Contains("cypress") || kl.Contains("pine") || kl.Contains("oak");
                if (isTree)
                {
                    if (a.Tier == 0) tier0Trees.Add(a);
                    else tier1Trees.Add(a);
                }
                else if (kl.Contains("rock") || kl.Contains("boulder") || kl.Contains("cliff") || kl.Contains("pillar") || kl.Contains("stone"))
                {
                    rockAnchors.Add(a);
                }
                else
                {
                    otherAnchors.Add(a);
                }
            }

            // If manifest didn't pre-tag tier==0, promote up to 60 well-spaced ridge trees
            if (tier0Trees.Count == 0 && tier1Trees.Count > 0)
            {
                tier1Trees.Sort((a, b) => (b.LocalPos.y * 0.6f + b.Scale * 10f).CompareTo(a.LocalPos.y * 0.6f + a.Scale * 10f));
                for (int i = tier1Trees.Count - 1; i >= 0 && tier0Trees.Count < TargetTier0Trees; i--)
                {
                    var cand = tier1Trees[i];
                    if (IsTooCloseToAnyTree(cand.LocalPos.x, cand.LocalPos.z, 24f)) continue;
                    tier0Trees.Add(cand);
                    tier1Trees.RemoveAt(i);
                }
            }

            // 3. Place ALL ~60 Tier-0 Always-Active Horizon Silhouette Trees (9-point footprint grounded, 0 cypresses!)
            for (int i = 0; i < tier0Trees.Count; i++)
            {
                var sp = tier0Trees[i];
                if (!IsClearForProp(sp.LocalPos.x, sp.LocalPos.z, 1.5f, 2.0f, 0.5f)) continue;

                var tpl = PickHealthyTemplate(sp.Biome, "tree", i, true, sp.Kind);
                if (tpl == null) continue;

                // Hero trees are already monumental (~16-22 m), so keep hero scale balanced around 0.65..0.95x
                float scale = (tpl == _heroTreeTpl)
                    ? Mathf.Clamp(sp.Scale * 0.62f, 0.65f, 0.95f)
                    : Mathf.Clamp(sp.Scale * 1.15f, 1.05f, 1.65f);

                var inst = TryPlaceGroundedProp(tpl, _tier0Root, $"Tier0Tree_{sp.Biome}_{Tier0TreeCount + 1}",
                    sp.LocalPos, sp.Yaw, scale, GroundingMode.Tree);
                if (inst == null) continue;
                _placedTrees.Add(new Vector2(sp.LocalPos.x, sp.LocalPos.z));
                if (!string.IsNullOrEmpty(sp.GroveId)) seenGroves.Add(sp.GroveId);
                Tier0TreeCount++;
            }

            // 4. Place ALL Tier-1 forest grove trees (9-point footprint grounded, skipping steep walls > 0.90 m spread)
            bool manifestRichGroves = tier1Trees.Count >= 120;
            for (int i = 0; i < tier1Trees.Count; i++)
            {
                var sp = tier1Trees[i];
                if (!IsClearForProp(sp.LocalPos.x, sp.LocalPos.z, 1.4f, 1.8f, 0.4f)) continue;
                if (IsTooCloseToAnyTree(sp.LocalPos.x, sp.LocalPos.z, 2.6f)) continue;

                var tpl = PickHealthyTemplate(sp.Biome, "tree", i + 37, false, sp.Kind);
                if (tpl == null) continue;

                int cIdx = ResolveChunkIndex(sp, radius, cellSize);
                float scale = Mathf.Clamp(sp.Scale, 0.80f, 1.55f);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    string.IsNullOrEmpty(sp.Id) ? $"Tree_{sp.Biome}_{i}" : sp.Id,
                    sp.LocalPos, sp.Yaw, scale, GroundingMode.Tree);
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                _placedTrees.Add(new Vector2(sp.LocalPos.x, sp.LocalPos.z));
                if (!string.IsNullOrEmpty(sp.GroveId)) seenGroves.Add(sp.GroveId);
                Tier1TreeCount++;

                if (!manifestRichGroves)
                    PopulateLightUnderstory(sp.LocalPos, sp.Biome, radius, cellSize, i * 19 + 3, rng, 1, 3);
            }

            Tier1GroveCount = Math.Max(seenGroves.Count, Tier0TreeCount);

            // 5a. Place ALL scatter rocks/boulders FIRST (9-point grounded, 45% slope tilt) so _placedRocks is populated
            for (int i = 0; i < rockAnchors.Count; i++)
            {
                var sp = rockAnchors[i];
                if (!IsClearForProp(sp.LocalPos.x, sp.LocalPos.z, 0.75f, 1.6f, 0.0f)) continue;

                var tpl = PickHealthyTemplate(sp.Biome, "rock", i + 71, false, sp.Kind);
                if (tpl == null) continue;

                int cIdx = ResolveChunkIndex(sp, radius, cellSize);
                float scale = Mathf.Clamp(sp.Scale, 0.55f, 1.65f);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    string.IsNullOrEmpty(sp.Id) ? $"Rock_{sp.Biome}_{i}" : sp.Id,
                    sp.LocalPos, sp.Yaw, scale, GroundingMode.Rock);
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                Tier1ShrubRockCount++;
            }

            // 5b. Place bushes, shrubs, mushrooms, flowers & plaza lanterns (5-point grounded; mushrooms/flowers strictly flat & >= 2.2 m off boulders)
            for (int i = 0; i < otherAnchors.Count; i++)
            {
                var sp = otherAnchors[i];
                string kl = (sp.Kind ?? "bush").ToLowerInvariant();
                bool isLantern = kl.Contains("lantern") || kl.Contains("lamp");
                float pathPad = isLantern ? 0.35f : 0.70f;
                if (!IsClearForProp(sp.LocalPos.x, sp.LocalPos.z, pathPad, 1.5f, 0.0f)) continue;

                var tpl = PickHealthyTemplate(sp.Biome, kl, i + 101, false, sp.Kind);
                if (tpl == null) continue;

                int cIdx = ResolveChunkIndex(sp, radius, cellSize);
                float scale = Mathf.Clamp(sp.Scale, 0.55f, 1.50f);
                var mode = ResolveGroundingMode(kl, tpl);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    string.IsNullOrEmpty(sp.Id) ? $"Flora_{sp.Biome}_{i}" : sp.Id,
                    sp.LocalPos, sp.Yaw, scale, mode);
                // If a mushroom/wide flower was rejected due to slope or nearby boulder, try a slope-tolerant woody shrub instead
                if (inst == null && mode == GroundingMode.ShroomOrFlower)
                {
                    var wTpl = PickHealthyTemplate(sp.Biome, "woody_shrub", i + 211);
                    if (wTpl != null)
                        inst = TryPlaceGroundedProp(wTpl, _chunks[cIdx].MidRoot.transform,
                            string.IsNullOrEmpty(sp.Id) ? $"Shrub_{sp.Biome}_{i}" : sp.Id,
                            sp.LocalPos, sp.Yaw, Mathf.Clamp(scale, 0.65f, 1.15f), GroundingMode.Bush);
                }
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                Tier1ShrubRockCount++;
            }

            // 6. Dress Rad Crater & Glitch Gorge floors/rims (island_surf_biome) with grounded glowing ferns, shrooms & alien flora
            BuildBiomeCraterDressing(radius, cellSize);

            // 7. Dress bare upper hillsides (island_surf_cliff/grass, y = 12..52 m) with 9-point grounded pine/bonsai/canopy trees
            BuildHillsideCanopyDressing(radius, cellSize);
        }

        sealed class SurfaceTriPool
        {
            public Vector3[] Verts;
            public int[] Tris;
            public List<int> ValidTris;
            public List<Vector3> ValidNrms;
            public List<float> CumArea;
            public float TotalArea;

            public bool IsValid => ValidTris != null && ValidTris.Count > 0 && TotalArea > 1f;

            public Vector3 Sample(System.Random rng, out Vector3 nrm)
            {
                float pick = (float)(rng.NextDouble() * TotalArea);
                int lo = 0, hi = CumArea.Count - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (CumArea[mid] < pick) lo = mid + 1;
                    else hi = mid;
                }
                int ti = ValidTris[lo];
                Vector3 a = Verts[Tris[ti]], b = Verts[Tris[ti + 1]], c = Verts[Tris[ti + 2]];
                float r1 = (float)rng.NextDouble(), r2 = (float)rng.NextDouble();
                if (r1 + r2 > 1f) { r1 = 1f - r1; r2 = 1f - r2; }
                nrm = ValidNrms[lo];
                return a + (b - a) * r1 + (c - a) * r2;
            }
        }

        static SurfaceTriPool BuildSurfaceTriPool(string meshName, float minY, float maxY, float minNormalY)
        {
            if (Res.Bytes(meshName + ".csm") == null) return null;
            if (!Res.Data.TryGetValue(meshName, out var surf))
            {
                Res.Mesh(meshName);
                if (!Res.Data.TryGetValue(meshName, out surf)) return null;
            }
            if (surf.v == null || surf.t == null || surf.t.Length < 3) return null;

            var verts = surf.v;
            var tris = surf.t;
            int triCount = tris.Length / 3;
            var validTris = new List<int>(triCount / 2 + 16);
            var validNrms = new List<Vector3>(triCount / 2 + 16);
            var cumArea = new List<float>(triCount / 2 + 16);
            float totalArea = 0f;

            for (int t = 0; t < triCount; t++)
            {
                int i0 = tris[t * 3], i1 = tris[t * 3 + 1], i2 = tris[t * 3 + 2];
                Vector3 a = verts[i0], b = verts[i1], c = verts[i2];
                float yc = (a.y + b.y + c.y) * 0.3333333f;
                if (yc < minY || yc > maxY) continue;

                Vector3 cr = Vector3.Cross(b - a, c - a);
                float mag = cr.magnitude;
                if (mag < 1e-5f) continue;
                Vector3 n = cr / mag;
                if (n.y < 0f) n = -n;
                if (n.y < minNormalY) continue;

                totalArea += 0.5f * mag;
                validTris.Add(t * 3);
                validNrms.Add(n);
                cumArea.Add(totalArea);
            }

            if (validTris.Count == 0 || totalArea < 1f) return null;
            return new SurfaceTriPool
            {
                Verts = verts,
                Tris = tris,
                ValidTris = validTris,
                ValidNrms = validNrms,
                CumArea = cumArea,
                TotalArea = totalArea,
            };
        }

        static void BuildBiomeCraterDressing(float radius, float cellSize)
        {
            var biomePool = BuildSurfaceTriPool("island_surf_biome", 1.25f, 45f, 0.66f);
            if (biomePool == null || !biomePool.IsValid) return;

            var rng = new System.Random(140611);
            var placed = new List<Vector2>(64);
            int radPlaced = 0, glitchPlaced = 0;
            const int TargetRad = 22;
            const int TargetGlitch = 22;

            bool TooClose(float x, float z, float minD)
            {
                float m2 = minD * minD;
                for (int i = 0; i < placed.Count; i++)
                {
                    float dx = x - placed[i].x, dz = z - placed[i].y;
                    if (dx * dx + dz * dz < m2) return true;
                }
                return false;
            }

            for (int attempt = 0; attempt < 1800 && (radPlaced < TargetRad || glitchPlaced < TargetGlitch); attempt++)
            {
                Vector3 lp = biomePool.Sample(rng, out Vector3 triNrm);
                string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                bool isRad = biome == "rad";
                bool isGlitch = biome == "glitch";
                if (!isRad && !isGlitch) continue;
                if (isRad && radPlaced >= TargetRad) continue;
                if (isGlitch && glitchPlaced >= TargetGlitch) continue;

                if (!IsClearForProp(lp.x, lp.z, 1.05f, 2.2f, 0.0f)) continue;
                if (IsInsideBiomeGrassClearCircle(lp.x, lp.z, 0.25f)) continue;
                if (TooClose(lp.x, lp.z, 5.2f)) continue;

                string kind = isGlitch
                    ? ((glitchPlaced % 3 == 0) ? "shroom" : "bush")
                    : ((radPlaced % 4 == 0) ? "shroom" : "bush");
                if (kind == "shroom" && (triNrm.y < 0.90f || IsTooCloseToRock(lp.x, lp.z, 2.2f))) continue;

                var tpl = PickHealthyTemplate(biome, kind, attempt * 13 + 7);
                if (tpl == null) continue;

                int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                float scale = kind == "shroom"
                    ? (0.68f + (float)rng.NextDouble() * 0.32f)
                    : (0.68f + (float)rng.NextDouble() * 0.40f);
                var mode = ResolveGroundingMode(kind, tpl);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    $"BiomeFlora_{biome}_{BiomeFloraCount + 1}",
                    lp, (float)(rng.NextDouble() * 360.0), scale, mode);
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                placed.Add(new Vector2(lp.x, lp.z));
                Tier1ShrubRockCount++;
                BiomeFloraCount++;
                if (isRad) radPlaced++;
                else glitchPlaced++;
            }
        }

        static void BuildHillsideCanopyDressing(float radius, float cellSize)
        {
            var hillPool = BuildSurfaceTriPool("island_surf_cliff", 10.5f, 53.0f, 0.72f);
            if (hillPool == null || !hillPool.IsValid) return;

            var rng = new System.Random(140733);
            int placed = 0;
            const int TargetHillTrees = 28;

            for (int attempt = 0; attempt < 1400 && placed < TargetHillTrees; attempt++)
            {
                Vector3 lp = hillPool.Sample(rng, out _);
                if (lp.y < 10.5f || lp.y > 52.5f) continue;
                if (!IsClearForProp(lp.x, lp.z, 2.2f, 4.0f, 0.9f)) continue;
                if (IsBlockedSurfaceForPatch(lp.x, lp.z, 1.5f, 2.4f, 2.2f)) continue;
                if (IsTooCloseToAnyTree(lp.x, lp.z, 13.5f)) continue;
                if (IsNearBiomeVantage(lp.x, lp.z, 10.0f)) continue;

                string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                var tpl = PickHealthyTemplate(biome, "tree", attempt * 11 + 19, false);
                if (tpl == null) continue;

                int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                float scale = (tpl == _heroTreeTpl)
                    ? (0.62f + (float)rng.NextDouble() * 0.18f)
                    : (0.85f + (float)rng.NextDouble() * 0.42f);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    $"HillTree_{biome}_{placed + 1}", lp, (float)(rng.NextDouble() * 360.0), scale, GroundingMode.Tree);
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                _placedTrees.Add(new Vector2(lp.x, lp.z));
                Tier1TreeCount++;
                placed++;

                // Tuck 1-2 grounded root woody shrubs/rocks around hillside trees
                PopulateLightUnderstory(lp, biome, radius, cellSize, 7000 + placed * 17, rng, 0, 2);
            }
        }

        static void PopulateLightUnderstory(Vector3 centerLocal, string biome, float radius, float cellSize,
            int seedBase, System.Random rng, int companionTrees, int understoryCount)
        {
            for (int c = 0; c < companionTrees; c++)
            {
                float ang = (float)(rng.NextDouble() * Math.PI * 2.0);
                float dist = 3.8f + (float)rng.NextDouble() * 3.0f;
                var lp = new Vector3(centerLocal.x + Mathf.Cos(ang) * dist, centerLocal.y, centerLocal.z + Mathf.Sin(ang) * dist);
                if (!IsClearForProp(lp.x, lp.z, 1.8f, 2.2f, 0.8f)) continue;
                if (IsTooCloseToAnyTree(lp.x, lp.z, 3.2f)) continue;

                var tpl = PickHealthyTemplate(biome, "tree", seedBase + c + 1);
                if (tpl == null) continue;

                int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    $"GroveComp_{biome}_{seedBase}_{c}", lp, (float)(rng.NextDouble() * 360.0),
                    0.75f + (float)rng.NextDouble() * 0.30f, GroundingMode.Tree);
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                _placedTrees.Add(new Vector2(lp.x, lp.z));
                Tier1TreeCount++;
            }

            for (int u = 0; u < understoryCount; u++)
            {
                float ang = (float)(u * (Math.PI * 2.0 / Math.Max(1, understoryCount)) + rng.NextDouble() * 0.8);
                float dist = 1.8f + (float)rng.NextDouble() * 2.8f;
                var lp = new Vector3(centerLocal.x + Mathf.Cos(ang) * dist, centerLocal.y, centerLocal.z + Mathf.Sin(ang) * dist);
                if (!IsClearForProp(lp.x, lp.z, 0.85f, 1.8f, 0.0f)) continue;

                string kind = (u % 3 == 0) ? "rock" : "woody_shrub";
                var tpl = PickHealthyTemplate(biome, kind, seedBase + u * 5 + 3);
                if (tpl == null) continue;

                int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                float scale = kind == "rock" ? (0.50f + (float)rng.NextDouble() * 0.42f) : (0.72f + (float)rng.NextDouble() * 0.40f);
                var mode = kind == "rock" ? GroundingMode.Rock : GroundingMode.Bush;
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    $"Understory_{biome}_{seedBase}_{u}", lp, (float)(rng.NextDouble() * 360.0), scale, mode);
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                Tier1ShrubRockCount++;
            }
        }

        // ------------------------------------------------------------------ crafted roadside borders, curbstones & trail lanterns

        static void BuildRoadsideDressing(float radius, float cellSize)
        {
            var rng = new System.Random(140888);
            var placedRoad = new List<Vector2>();

            bool TooCloseRoad(float x, float z, float minD)
            {
                float m2 = minD * minD;
                for (int i = 0; i < placedRoad.Count; i++)
                {
                    float dx = x - placedRoad[i].x, dz = z - placedRoad[i].y;
                    if (dx * dx + dz * dz < m2) return true;
                }
                return false;
            }

            // 1. Place all curated Wave-2 manifest path_borders (multi-point grounded!)
            for (int i = 0; i < _roadsideAnchors.Count; i++)
            {
                var sp = _roadsideAnchors[i];
                if (IsInsideClearCircle(sp.LocalPos.x, sp.LocalPos.z, 0f)) continue;

                string kl = (sp.Kind ?? "bush").ToLowerInvariant();
                var tpl = PickHealthyTemplate(sp.Biome, kl, i + 503, false, sp.Kind);
                if (tpl == null) continue;

                int cIdx = ResolveChunkIndex(sp, radius, cellSize);
                float scale = kl.Contains("rock")
                    ? Mathf.Clamp(sp.Scale * 0.62f, 0.42f, 0.92f)
                    : Mathf.Clamp(sp.Scale, 0.65f, 1.25f);
                var mode = ResolveGroundingMode(kl, tpl);
                var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                    string.IsNullOrEmpty(sp.Id) ? $"PathBorder_{i}" : sp.Id,
                    sp.LocalPos, sp.Yaw, scale, mode);
                if (inst == null && mode == GroundingMode.ShroomOrFlower)
                {
                    var wTpl = PickHealthyTemplate(sp.Biome, "woody_shrub", i + 607);
                    if (wTpl != null)
                        inst = TryPlaceGroundedProp(wTpl, _chunks[cIdx].MidRoot.transform,
                            string.IsNullOrEmpty(sp.Id) ? $"PathBorderShrub_{i}" : sp.Id,
                            sp.LocalPos, sp.Yaw, Mathf.Clamp(scale, 0.65f, 1.05f), GroundingMode.Bush);
                }
                if (inst == null) continue;
                _chunks[cIdx].MidObjectCount++;
                placedRoad.Add(new Vector2(sp.LocalPos.x, sp.LocalPos.z));
                RoadsideCount++;
            }

            // 2. Supplement long footpath stretches with warm SR2 trail lanterns, boulder+bush clusters & framing trees
            float trackHw = Mathf.Max(4.8f, ClassicIsland.QuicksilverTrackWidth * 0.5f);
            int itemSeq = 0;
            for (int p = 0; p < _paths.Count; p++)
            {
                var pl = _paths[p];
                var pts = pl.Points;
                if (pts.Count < 2) continue;

                float accum = 5f;
                float treeAccum = 14f;
                float lanternAccum = 18f;
                int side = (p % 2 == 0) ? 1 : -1;
                int treeSide = -side;

                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    Vector3 a = pts[i];
                    Vector3 b = pts[i + 1];
                    Vector3 seg = b - a;
                    seg.y = 0f;
                    float segLen = seg.magnitude;
                    if (segLen < 0.25f) continue;
                    Vector3 fwd = seg / segLen;
                    Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

                    float cursor = 0f;
                    while (cursor < segLen)
                    {
                        float step = 3.0f;
                        cursor += step;
                        if (cursor > segLen) break;
                        accum += step;
                        treeAccum += step;
                        lanternAccum += step;

                        Vector3 basePt = Vector3.Lerp(a, b, cursor / segLen);
                        int sec = ResolveBiomeSector(basePt);
                        string biome = SectorToBiomeKey(sec);

                        if (lanternAccum >= 42f)
                        {
                            lanternAccum = 0f;
                            float lat = pl.HalfWidth + 1.25f + (float)rng.NextDouble() * 0.55f;
                            Vector3 lp = basePt + right * (side * lat);
                            if (!TooCloseRoad(lp.x, lp.z, 7.0f)
                                && !IsInsideClearCircle(lp.x, lp.z, 0f)
                                && MinDistToPathCenter(lp.x, lp.z, out float hwL) >= hwL + 0.75f
                                && MinDistToTrackCenter(lp.x, lp.z) >= trackHw + 2.0f
                                && (_pathGrid == null || !_pathGrid.ContainsOrNear(lp.x, lp.z, 0.35f)))
                            {
                                var lTpl = PickHealthyTemplate(biome, "lantern", ++itemSeq);
                                if (lTpl != null)
                                {
                                    int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                                    float yaw = Mathf.Atan2(-right.x * side, -right.z * side) * Mathf.Rad2Deg;
                                    var inst = TryPlaceGroundedProp(lTpl, _chunks[cIdx].MidRoot.transform,
                                        $"TrailLantern_{p}_{itemSeq}", lp, yaw, 0.94f + (float)rng.NextDouble() * 0.14f, GroundingMode.Lamp);
                                    if (inst != null)
                                    {
                                        _chunks[cIdx].MidObjectCount++;
                                        placedRoad.Add(new Vector2(lp.x, lp.z));
                                        RoadsideCount++;
                                    }
                                }
                            }
                            side = -side;
                        }

                        if (accum >= 11.5f)
                        {
                            accum = (float)rng.NextDouble() * 2.4f;
                            int curSide = side;
                            side = -side;
                            float lat = pl.HalfWidth + 0.90f + (float)rng.NextDouble() * 1.35f;
                            Vector3 lp = basePt + right * (curSide * lat);

                            if (!TooCloseRoad(lp.x, lp.z, 4.8f)
                                && !IsInsideClearCircle(lp.x, lp.z, 0f)
                                && MinDistToPathCenter(lp.x, lp.z, out float hwC) >= hwC + 0.75f
                                && MinDistToTrackCenter(lp.x, lp.z) >= trackHw + 1.8f
                                && (_pathGrid == null || !_pathGrid.ContainsOrNear(lp.x, lp.z, 0.35f))
                                && (_trackGrid == null || !_trackGrid.ContainsOrNear(lp.x, lp.z, 0.85f)))
                            {
                                itemSeq++;
                                bool isRock = (itemSeq % 2 == 0);
                                var tpl = PickHealthyTemplate(biome, isRock ? "rock" : "bush", itemSeq * 7);
                                if (tpl != null)
                                {
                                    int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                                    float scale = isRock ? (0.42f + (float)rng.NextDouble() * 0.34f) : (0.72f + (float)rng.NextDouble() * 0.36f);
                                    var mode = isRock ? GroundingMode.Rock : ResolveGroundingMode("bush", tpl);
                                    var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                                        isRock ? $"RoadCurb_{p}_{itemSeq}" : $"RoadBush_{p}_{itemSeq}",
                                        lp, (float)(rng.NextDouble() * 360.0), scale, mode);
                                    if (inst == null && mode == GroundingMode.ShroomOrFlower)
                                    {
                                        var wTpl = PickHealthyTemplate(biome, "woody_shrub", itemSeq * 13);
                                        if (wTpl != null)
                                            inst = TryPlaceGroundedProp(wTpl, _chunks[cIdx].MidRoot.transform,
                                                $"RoadShrub_{p}_{itemSeq}", lp, (float)(rng.NextDouble() * 360.0), scale, GroundingMode.Bush);
                                    }
                                    if (inst != null)
                                    {
                                        _chunks[cIdx].MidObjectCount++;
                                        placedRoad.Add(new Vector2(lp.x, lp.z));
                                        RoadsideCount++;

                                        // Pair ~50% of edging boulders with a slope-tolerant woody shrub tucked slightly outward
                                        if (isRock && (itemSeq % 4 == 0))
                                        {
                                            Vector3 cp = lp + right * (curSide * (1.05f + (float)rng.NextDouble() * 0.65f))
                                                + fwd * ((float)(rng.NextDouble() - 0.5) * 1.4f);
                                            if (!IsInsideClearCircle(cp.x, cp.z, 0f)
                                                && MinDistToPathCenter(cp.x, cp.z, out float hwB) >= hwB + 0.90f
                                                && MinDistToTrackCenter(cp.x, cp.z) >= trackHw + 1.8f)
                                            {
                                                var bTpl = PickHealthyTemplate(biome, "woody_shrub", itemSeq * 11 + 3);
                                                if (bTpl != null)
                                                {
                                                    int bIdx = ChunkIndexForLocal(cp.x, cp.z, radius, cellSize);
                                                    var cInst = TryPlaceGroundedProp(bTpl, _chunks[bIdx].MidRoot.transform,
                                                        $"RoadClusterBush_{p}_{itemSeq}", cp,
                                                        (float)(rng.NextDouble() * 360.0), 0.68f + (float)rng.NextDouble() * 0.34f, GroundingMode.Bush);
                                                    if (cInst != null)
                                                    {
                                                        _chunks[bIdx].MidObjectCount++;
                                                        RoadsideCount++;
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        if (treeAccum >= 34.0f)
                        {
                            treeAccum = (float)rng.NextDouble() * 5.0f;
                            int tSide = treeSide;
                            treeSide = -treeSide;
                            float lat = pl.HalfWidth + 3.0f + (float)rng.NextDouble() * 2.6f;
                            Vector3 lp = basePt + right * (tSide * lat);
                            if (IsClearForProp(lp.x, lp.z, 2.2f, 3.8f, 0.8f)
                                && !IsBlockedSurfaceForPatch(lp.x, lp.z, 1.4f, 1.8f, 2.0f)
                                && !IsTooCloseToAnyTree(lp.x, lp.z, 6.8f)
                                && !IsNearBiomeVantage(lp.x, lp.z, 9.5f))
                            {
                                var tTpl = PickHealthyTemplate(biome, "tree", ++itemSeq * 5 + p);
                                if (tTpl != null)
                                {
                                    int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                                    float tScale = (tTpl == _heroTreeTpl)
                                        ? 0.62f
                                        : (0.78f + (float)rng.NextDouble() * 0.42f);
                                    var tInst = TryPlaceGroundedProp(tTpl, _chunks[cIdx].MidRoot.transform,
                                        $"RoadTree_{p}_{itemSeq}", lp, (float)(rng.NextDouble() * 360.0), tScale, GroundingMode.Tree);
                                    if (tInst != null)
                                    {
                                        _chunks[cIdx].MidObjectCount++;
                                        _placedTrees.Add(new Vector2(lp.x, lp.z));
                                        Tier1TreeCount++;
                                        RoadsideCount++;
                                    }
                                }
                            }
                        }
                    }
                }
            }

            // 3. Dress the full 1,070 m Quicksilver track embankments with boulder+bush vignettes & framing trees!
            BuildTracksideDressing(radius, cellSize, rng, placedRoad);
        }

        static void BuildTracksideDressing(float radius, float cellSize, System.Random rng, List<Vector2> placedRoad)
        {
            var worldPts = ClassicIsland.QuicksilverTrackWaypoints;
            int n = worldPts != null ? worldPts.Length : 0;
            if (n < 3) return;

            Vector3 origin = ClassicIsland.IslandOrigin;
            float trackHw = Mathf.Max(4.8f, ClassicIsland.QuicksilverTrackWidth * 0.5f);

            bool TooCloseAny(float x, float z, float minD)
            {
                float m2 = minD * minD;
                for (int i = 0; i < placedRoad.Count; i++)
                {
                    float dx = x - placedRoad[i].x, dz = z - placedRoad[i].y;
                    if (dx * dx + dz * dz < m2) return true;
                }
                return false;
            }

            float clusterAccum = 6f;
            float treeAccum = 12f;
            int side = 1;
            int treeSide = -1;
            int seq = 0;

            for (int i = 0; i < n; i++)
            {
                Vector3 a = worldPts[i] - origin;
                Vector3 b = worldPts[(i + 1) % n] - origin;
                Vector3 seg = b - a;
                seg.y = 0f;
                float segLen = seg.magnitude;
                if (segLen < 0.5f) continue;
                Vector3 fwd = seg / segLen;
                Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

                float cursor = 0f;
                while (cursor < segLen)
                {
                    float step = 3.5f;
                    cursor += step;
                    if (cursor > segLen) break;
                    clusterAccum += step;
                    treeAccum += step;

                    Vector3 basePt = Vector3.Lerp(a, b, cursor / segLen);
                    string biome = SectorToBiomeKey(ResolveBiomeSector(basePt));

                    // Embankment boulder + flowering bush cluster outside track curb (>= trackHw + 1.45 m)
                    if (clusterAccum >= 14.5f)
                    {
                        clusterAccum = (float)rng.NextDouble() * 3.0f;
                        int curSide = side;
                        side = -side;

                        // Occasionally place on both sides at scenic stretches
                        int passes = (seq % 4 == 0) ? 2 : 1;
                        for (int pass = 0; pass < passes; pass++)
                        {
                            int sgn = pass == 0 ? curSide : -curSide;
                            float lat = trackHw + 2.00f + (float)rng.NextDouble() * 2.60f;
                            Vector3 lp = basePt + right * (sgn * lat);

                            if (TooCloseAny(lp.x, lp.z, 4.8f)) continue;
                            if (IsInsideClearCircle(lp.x, lp.z, 0.25f)) continue;
                            if (MinDistToTrackCenter(lp.x, lp.z) < trackHw + 1.45f) continue;
                            if (MinDistToPathCenter(lp.x, lp.z, out float hwP) < hwP + 0.90f) continue;
                            if (_trackGrid != null && _trackGrid.ContainsOrNear(lp.x, lp.z, 0.70f)) continue;
                            if (_curbGrid != null && _curbGrid.ContainsOrNear(lp.x, lp.z, 0.55f)) continue;
                            if (_pathGrid != null && _pathGrid.ContainsOrNear(lp.x, lp.z, 0.45f)) continue;
                            if (_stoneGrid != null && _stoneGrid.ContainsOrNear(lp.x, lp.z, 0.65f)) continue;

                            seq++;
                            bool isRock = (seq % 2 == 0);
                            var tpl = PickHealthyTemplate(biome, isRock ? "rock" : "woody_shrub", seq * 9 + 5);
                            if (tpl == null) continue;

                            int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                            float sc = isRock ? (0.48f + (float)rng.NextDouble() * 0.44f) : (0.76f + (float)rng.NextDouble() * 0.40f);
                            var inst = TryPlaceGroundedProp(tpl, _chunks[cIdx].MidRoot.transform,
                                isRock ? $"TrackRock_{seq}" : $"TrackBush_{seq}",
                                lp, (float)(rng.NextDouble() * 360.0), sc, isRock ? GroundingMode.Rock : GroundingMode.Bush);
                            if (inst == null) continue;
                            _chunks[cIdx].MidObjectCount++;
                            placedRoad.Add(new Vector2(lp.x, lp.z));
                            TracksideCount++;

                            // Pair ~65% of trackside rocks with a lush woody shrub tucked slightly further off the curb
                            if (isRock && (seq % 3 != 0))
                            {
                                Vector3 cp = lp + right * (sgn * (1.15f + (float)rng.NextDouble() * 0.90f))
                                    + fwd * ((float)(rng.NextDouble() - 0.5) * 1.8f);
                                if (!IsInsideClearCircle(cp.x, cp.z, 0.1f)
                                    && MinDistToTrackCenter(cp.x, cp.z) >= trackHw + 1.75f
                                    && MinDistToPathCenter(cp.x, cp.z, out float hwB) >= hwB + 0.90f
                                    && (_trackGrid == null || !_trackGrid.ContainsOrNear(cp.x, cp.z, 0.70f)))
                                {
                                    var bTpl = PickHealthyTemplate(biome, "woody_shrub", seq * 13 + 7);
                                    if (bTpl != null)
                                    {
                                        int bIdx = ChunkIndexForLocal(cp.x, cp.z, radius, cellSize);
                                        var bInst = TryPlaceGroundedProp(bTpl, _chunks[bIdx].MidRoot.transform,
                                            $"TrackClusterBush_{seq}", cp,
                                            (float)(rng.NextDouble() * 360.0), 0.72f + (float)rng.NextDouble() * 0.38f, GroundingMode.Bush);
                                        if (bInst != null)
                                        {
                                            _chunks[bIdx].MidObjectCount++;
                                            TracksideCount++;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    // Framing pine / bonsai / canopy / hero trees lining track embankments & outer canyon hills (9-point grounded)
                    if (treeAccum >= 30.0f)
                    {
                        treeAccum = (float)rng.NextDouble() * 6.0f;
                        int tSide = treeSide;
                        treeSide = -treeSide;
                        float lat = trackHw + 4.4f + (float)rng.NextDouble() * 5.2f;
                        Vector3 lp = basePt + right * (tSide * lat);

                        if (IsClearForProp(lp.x, lp.z, 2.2f, 3.8f, 0.8f)
                            && !IsBlockedSurfaceForPatch(lp.x, lp.z, 1.5f, 1.8f, 2.0f)
                            && !IsTooCloseToAnyTree(lp.x, lp.z, 7.2f)
                            && !IsNearBiomeVantage(lp.x, lp.z, 9.5f))
                        {
                            seq++;
                            bool useHero = _heroTreeTpl != null && (seq % 11 == 0) && lat >= trackHw + 7.2f;
                            var tTpl = useHero ? _heroTreeTpl : PickHealthyTemplate(biome, "tree", seq * 7 + 3, false);
                            if (tTpl != null)
                            {
                                int cIdx = ChunkIndexForLocal(lp.x, lp.z, radius, cellSize);
                                float tScale = (tTpl == _heroTreeTpl)
                                    ? (0.64f + (float)rng.NextDouble() * 0.16f)
                                    : (0.84f + (float)rng.NextDouble() * 0.44f);
                                var tInst = TryPlaceGroundedProp(tTpl, _chunks[cIdx].MidRoot.transform,
                                    $"TrackTree_{biome}_{seq}", lp, (float)(rng.NextDouble() * 360.0), tScale, GroundingMode.Tree);
                                if (tInst != null)
                                {
                                    _chunks[cIdx].MidObjectCount++;
                                    _placedTrees.Add(new Vector2(lp.x, lp.z));
                                    Tier1TreeCount++;
                                    TracksideCount++;
                                }
                            }
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------------ sculpted ordinary meadow grass meshes & native SR2 grass/flower/pebble harvester

        static void EnsureSculptedMeadowMeshes()
        {
            // Three organic multi-blade ordinary meadow grass patch meshes (22-32 curved tapered blades each,
            // 0.84..1.32 m base width, 0.38..0.90 m height, deep root skirts so 0 blades hover on hillsides,
            // upward-blended stylized HDRP normals for soft sunlit meadow shading with 0 dark backfaces,
            // and root-to-tip vertex color sway gradients for native SR2 wind & player pushdown).
            if (_meadowWideMesh == null)
                _meadowWideMesh = BuildMeadowPatchMesh("ClassicMeadow_WideCarpet", 32, 0.66f, 0.38f, 0.86f, 0.032f, 0.050f, 0.06f, 141101, false);
            if (_meadowTallMesh == null)
                _meadowTallMesh = BuildMeadowPatchMesh("ClassicMeadow_TallPlume", 26, 0.54f, 0.44f, 0.90f, 0.028f, 0.044f, 0.06f, 141207, false);
            if (_meadowSlopeMesh == null)
                _meadowSlopeMesh = BuildMeadowPatchMesh("ClassicMeadow_SlopePatch", 22, 0.42f, 0.38f, 0.76f, 0.030f, 0.048f, 0.08f, 141313, false);
        }

        static Mesh BuildMeadowPatchMesh(string meshName, int bladeCount, float patchRadius,
            float minH, float maxH, float minHalfW, float maxHalfW, float rootSkirt, int seed, bool doubleSided)
        {
            var rng = new System.Random(seed);
            int vertsPerBlade = doubleSided ? 18 : 9;
            int trisPerBlade = doubleSided ? 42 : 21;
            var verts = new List<Vector3>(bladeCount * vertsPerBlade);
            var nrms = new List<Vector3>(bladeCount * vertsPerBlade);
            var uvs = new List<Vector2>(bladeCount * vertsPerBlade);
            var cols = new List<Color>(bladeCount * vertsPerBlade);
            var tris = new List<int>(bladeCount * trisPerBlade);

            // Organic sub-tuft centers (1 near center + 3..4 naturally staggered outer sub-tufts) so patches
            // read as continuous, natural multi-tuft meadow grass rather than stiff rings or geometric stars.
            int tuftCount = bladeCount >= 28 ? 5 : (bladeCount >= 24 ? 4 : 3);
            var tuftCenters = new Vector2[tuftCount];
            tuftCenters[0] = new Vector2((float)(rng.NextDouble() - 0.5) * patchRadius * 0.22f,
                                         (float)(rng.NextDouble() - 0.5) * patchRadius * 0.22f);
            float baseAng = (float)(rng.NextDouble() * Math.PI * 2.0);
            for (int t = 1; t < tuftCount; t++)
            {
                float a = baseAng + (t - 1) * (Mathf.PI * 2f / (tuftCount - 1)) + (float)(rng.NextDouble() - 0.5) * 0.55f;
                float r = patchRadius * (0.42f + (float)rng.NextDouble() * 0.34f);
                tuftCenters[t] = new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
            }

            // Gentle prevailing breeze direction shared subtly within each patch for cohesive sweeping grass flow
            Vector3 breezeDir = new Vector3(0.86f, 0f, 0.51f);
            float[] rowT = { 0.00f, 0.25f, 0.54f, 0.80f };
            float[] rowW = { 1.00f, 0.86f, 0.60f, 0.29f };
            float[] rowL = { 0.00f, 0.09f, 0.30f, 0.64f };

            for (int b = 0; b < bladeCount; b++)
            {
                Vector2 rootXZ;
                Vector2 tuftOrigin;
                if (b < (bladeCount * 7) / 10)
                {
                    int ti = b % tuftCount;
                    tuftOrigin = tuftCenters[ti];
                    float jr = patchRadius * (0.04f + 0.28f * Mathf.Sqrt((float)rng.NextDouble()));
                    float ja = (float)(rng.NextDouble() * Math.PI * 2.0);
                    rootXZ = tuftOrigin + new Vector2(Mathf.Cos(ja) * jr, Mathf.Sin(ja) * jr);
                }
                else
                {
                    // Uniform disk fill blades bridge gaps between sub-tufts for seamless meadow density
                    float fr = patchRadius * (0.14f + 0.84f * Mathf.Sqrt((float)rng.NextDouble()));
                    float fa = b * 2.3999632f + (float)(rng.NextDouble() * 0.45);
                    rootXZ = new Vector2(Mathf.Cos(fa) * fr, Mathf.Sin(fa) * fr);
                    tuftOrigin = Vector2.zero;
                }

                // Clamp inside patchRadius cleanly
                float rootMag = rootXZ.magnitude;
                if (rootMag > patchRadius) rootXZ *= (patchRadius / rootMag);
                Vector3 root = new Vector3(rootXZ.x, 0f, rootXZ.y);

                // Stratified natural blade heights: tall arching hero blades + dense mid layer + low under-blades
                float tierRoll = (b + 0.37f) / bladeCount;
                float hFrac;
                if (tierRoll < 0.28f) hFrac = 0.0f + (float)rng.NextDouble() * 0.34f;       // low lush under-layer
                else if (tierRoll < 0.72f) hFrac = 0.30f + (float)rng.NextDouble() * 0.42f; // mid meadow body
                else hFrac = 0.68f + (float)rng.NextDouble() * 0.32f;                       // tall sweeping plumes
                float h = Mathf.Lerp(minH, maxH, hFrac);

                // Slightly slimmer tall blades, fuller low blades — authentic ordinary meadow grass proportions
                float hw = Mathf.Lerp(maxHalfW, minHalfW, hFrac * 0.65f) * (0.86f + (float)rng.NextDouble() * 0.28f);

                // Fan organically outward from local sub-tuft + random azimuth + gentle wind bias
                Vector2 outV = rootXZ - tuftOrigin;
                float outAng = outV.sqrMagnitude > 1e-4f
                    ? Mathf.Atan2(outV.y, outV.x)
                    : (float)(rng.NextDouble() * Math.PI * 2.0);
                float randAng = (float)(rng.NextDouble() * Math.PI * 2.0);
                float ang = outAng + Mathf.DeltaAngle(outAng * Mathf.Rad2Deg, randAng * Mathf.Rad2Deg) * Mathf.Deg2Rad * 0.48f;

                Vector3 rawDir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                Vector3 archDir = (rawDir + breezeDir * (0.14f + 0.14f * hFrac)).normalized;
                Vector3 side = new Vector3(-archDir.z, 0f, archDir.x);

                // Subtle 3D cross-blade orientation twist so blades read with volume from every camera angle
                float twistAng = ((float)rng.NextDouble() - 0.5f) * 0.52f;
                Vector3 bladeSide = (side * Mathf.Cos(twistAng) + archDir * Mathf.Sin(twistAng)).normalized;
                Vector3 bladeFace = Vector3.Cross(Vector3.up, bladeSide).normalized;

                float lean = h * (0.24f + (float)rng.NextDouble() * 0.34f);
                float curl = ((float)rng.NextDouble() - 0.5f) * 0.14f * h;
                // Gentle radial dome normal from patch center keeps whole patch lit like a cohesive velvety meadow
                Vector3 radialDome = rootMag > 0.02f ? new Vector3(rootXZ.x / patchRadius, 0f, rootXZ.y / patchRadius) : Vector3.zero;
                float tipDroop = lean > h * 0.42f ? (lean - h * 0.42f) * 0.24f : 0f;

                void EmitBladeSide(bool flipBack)
                {
                    int bi = verts.Count;
                    float faceSign = flipBack ? -1f : 1f;
                    for (int r = 0; r < 4; r++)
                    {
                        float t = rowT[r];
                        float y = (r == 0) ? -rootSkirt : (h * t);
                        Vector3 center = root + Vector3.up * y
                            + archDir * (lean * rowL[r])
                            + bladeSide * (curl * t * t);
                        float w = hw * rowW[r];

                        // Upward-blended stylized HDRP normal: 80-86% skyward so sunlit meadows glow softly with 0 harsh dark backfaces
                        float upBias = Mathf.Lerp(0.84f, 0.74f, t);
                        Vector3 n = (Vector3.up * upBias + radialDome * 0.18f + (bladeFace * faceSign) * (0.12f * (1f - t * 0.4f)) + archDir * (0.12f * t)).normalized;

                        // Vertex color drives SR2 native wind sway (_usevertexcolorforsway = 1): strictly 0 at root, parabolic ramp to tip!
                        float sway = (r == 0) ? 0f : Mathf.Pow(t, 1.45f);
                        Color vc = new Color(sway, sway, sway, sway);

                        verts.Add(center - bladeSide * w);
                        verts.Add(center + bladeSide * w);
                        nrms.Add(n);
                        nrms.Add(n);
                        uvs.Add(new Vector2(0.02f, t));
                        uvs.Add(new Vector2(0.98f, t));
                        cols.Add(vc);
                        cols.Add(vc);
                    }

                    Vector3 tipPos = root + Vector3.up * (h - tipDroop) + archDir * lean + bladeSide * curl;
                    Vector3 tipNrm = (Vector3.up * 0.72f + radialDome * 0.18f + archDir * 0.24f + (bladeFace * faceSign) * 0.08f).normalized;
                    verts.Add(tipPos);
                    nrms.Add(tipNrm);
                    uvs.Add(new Vector2(0.50f, 1.00f));
                    cols.Add(Color.white);

                    if (!flipBack)
                    {
                        for (int r = 0; r < 3; r++)
                        {
                            int a = bi + r * 2;
                            tris.Add(a + 0); tris.Add(a + 2); tris.Add(a + 1);
                            tris.Add(a + 1); tris.Add(a + 2); tris.Add(a + 3);
                        }
                        tris.Add(bi + 6); tris.Add(bi + 8); tris.Add(bi + 7);
                    }
                    else
                    {
                        for (int r = 0; r < 3; r++)
                        {
                            int a = bi + r * 2;
                            tris.Add(a + 0); tris.Add(a + 1); tris.Add(a + 2);
                            tris.Add(a + 1); tris.Add(a + 3); tris.Add(a + 2);
                        }
                        tris.Add(bi + 6); tris.Add(bi + 7); tris.Add(bi + 8);
                    }
                }

                EmitBladeSide(false);
                if (doubleSided) EmitBladeSide(true);
            }

            var mesh = new Mesh { name = meshName };
            mesh.vertices = verts.ToArray();
            mesh.normals = nrms.ToArray();
            mesh.uv = uvs.ToArray();
            mesh.colors = cols.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            // Expand bounds slightly for GPU wind sway headroom so camera frustum culling never pops swaying edge blades
            var bnd = mesh.bounds;
            bnd.Expand(new Vector3(0.45f, 0.45f, 0.45f));
            mesh.bounds = bnd;
            mesh.RecalculateTangents();
            mesh.UploadMeshData(true);
            mesh.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(mesh);
            return mesh;
        }

        static Texture2D BuildMeadowBladeTex()
        {
            // 128x128 solid-alpha (alpha = 1.0 everywhere so 3D tapered blades never alpha-clip thin at 100+ m!)
            // painterly grass blade shading map: darker grounded root AO -> lush mid body -> sunlit tip + subtle central midrib!
            var tex = Gfx.Generated("ClassicMeadow_BladeTex", 128, 128, (x, y) =>
            {
                float u = (x + 0.5f) / 128f;
                float v = (y + 0.5f) / 128f;
                float edgeDist = Mathf.Abs(u - 0.5f) * 2f; // 0 at midrib, 1 at edge

                // Smooth root-to-tip ambient occlusion & sunlight ramp (never muddy dark, never washed-out white)
                float rootAo = Mathf.Lerp(0.68f, 1.00f, Mathf.Pow(v, 0.62f));
                float midrib = Mathf.Exp(-edgeDist * edgeDist * 14f) * 0.055f * (0.35f + 0.65f * v);
                float edgeShade = -edgeDist * edgeDist * 0.055f;
                float grain = Mathf.Sin(u * 25.1327f) * 0.012f;

                float r = Mathf.Clamp01(rootAo * Mathf.Lerp(0.88f, 1.00f, v) + midrib + edgeShade + grain);
                float g = Mathf.Clamp01(rootAo * Mathf.Lerp(0.95f, 1.00f, v) + midrib + edgeShade + grain);
                float b = Mathf.Clamp01(rootAo * Mathf.Lerp(0.84f, 0.94f, v) + midrib * 0.6f + edgeShade);
                return new Color(r, g, b, 1f);
            }, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.anisoLevel = 4;
            return tex;
        }

        static Texture2D BuildBiomeOverlayTex(string key, Color baseCol, Color sunlitCol, Color deepCol, int seed)
        {
            // Seamless 128x128 tileable painterly world-space grass overlay for SR2's Grass TopOverlay shader
            var tex = Gfx.Generated(key, 128, 128, (x, y) =>
            {
                float fx = x / 128f;
                float fy = y / 128f;
                float n1 = TileValueNoise(fx * 4f, fy * 4f, 4, seed);
                float n2 = TileValueNoise(fx * 8f, fy * 8f, 8, seed + 19);
                float n3 = TileValueNoise(fx * 16f, fy * 16f, 16, seed + 47);
                float m = n1 * 0.58f + n2 * 0.28f + n3 * 0.14f;
                Color c = m < 0.45f
                    ? Color.Lerp(deepCol, baseCol, m / 0.45f)
                    : Color.Lerp(baseCol, sunlitCol, (m - 0.45f) / 0.55f);
                c.a = 1f;
                return c;
            }, false);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.anisoLevel = 4;
            return tex;
        }

        static float TileValueNoise(float x, float y, int period, int seed)
        {
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
            float fx = x - xi, fy = y - yi;
            fx = fx * fx * (3f - 2f * fx);
            fy = fy * fy * (3f - 2f * fy);
            int x0 = ((xi % period) + period) % period, y0 = ((yi % period) + period) % period;
            int x1 = (x0 + 1) % period, y1 = (y0 + 1) % period;
            float a = Hash2(x0 + seed * 17, y0 + seed * 31);
            float b = Hash2(x1 + seed * 17, y0 + seed * 31);
            float c = Hash2(x0 + seed * 17, y1 + seed * 31);
            float d = Hash2(x1 + seed * 17, y1 + seed * 31);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        static Material GetOrCreateSculptedMeadowMat(string cacheKey, Texture2D customOverlay, Color sssColor, float topDetailMask)
        {
            if (_grassMatCache.TryGetValue(cacheKey, out var cached) && cached != null && IsHealthyMaterial(cached))
                return cached;

            var src = Mat.Find("objFieldsGrass_Green");
            if (src == null || !IsHealthyMaterial(src)) return null;

            var clone = new Material(src)
            {
                name = "ClassicSlimes_" + cacheKey,
                hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
            try { clone.enableInstancing = true; } catch { }
            // Keep exact compiled SR/AMP/Paintlight/StaticUV/Grass TopOverlay keyword set (proven non-magenta on Yellow/Rainbow/GreenInst!)
            clone.Kw("_DEPTHOFFSET_ON", false);
            clone.Kw("_CONSERVATIVE_DEPTH_OFFSET", false);
            clone.Flt("_DepthOffsetEnable", 0f);
            clone.Flt("_ConservativeDepthOffsetEnable", 0f);
            clone.Flt("_IgnoreDistanceFade", 1f);
            clone.Flt("_atlasSize", 1f);
            clone.Flt("_AlphaClipThreshold", 0.25f);
            clone.Tx("_MainTex", BuildMeadowBladeTex());
            if (clone.HasProperty("_MainTex"))
            {
                clone.SetTextureScale("_MainTex", Vector2.one);
                clone.SetTextureOffset("_MainTex", Vector2.zero);
            }
            if (customOverlay != null) clone.Tx("_TopOverlay", customOverlay);
            clone.Flt("_TopOverlayDetailMask", topDetailMask);
            clone.Col("_SSSColor", sssColor);
            clone.Flt("_SSSBaseIntensity", 0.36f);
            clone.Flt("_SSSNearSunBoostIntensity", 0.94f);
            clone.Flt("_LeafSwayStrength", 0.65f);
            clone.Flt("_BendStrength", 4.2f);
            clone.Flt("_GrassPushdownStrength", 0.80f);
            Visuals.Mats[cacheKey] = clone;
            Mat.Track(clone);
            _grassMatCache[cacheKey] = clone;
            return clone;
        }

        static void HarvestNativeGrassAndFlowers()
        {
            _instStyles.Clear();
            _biomeWideSculpted.Clear();
            _biomeTallSculpted.Clear();
            _biomeSlopeSculpted.Clear();
            _biomeLargeGrass.Clear();
            _biomeSmallGrass.Clear();
            _biomeFlowers.Clear();
            _pebbleStyleIdx = -1;
            _decoColorPropId = 0;
            _decoUseColorMpb = false;

            EnsureSculptedMeadowMeshes();

            var meshByName = new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);
            int decoManagersFound = 0;

            // 1. Inspect live DecoInstanceManagers first (gets exact grass meshes + colorPropertyID!)
            int fallbackColorPropId = 0;
            try
            {
                var managers = Object.FindObjectsOfType<DecoInstanceManager>(true);
                if (managers != null)
                {
                    for (int i = 0; i < managers.Length; i++)
                    {
                        var dm = managers[i];
                        if (dm == null) continue;
                        decoManagersFound++;
                        if (dm.decoMesh != null && !string.IsNullOrEmpty(dm.decoMesh.name) && !meshByName.ContainsKey(dm.decoMesh.name))
                            meshByName[dm.decoMesh.name] = dm.decoMesh;

                        bool isGrassDeco = dm.decoMesh != null
                            && dm.decoMesh.name.IndexOf("grass", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (isGrassDeco && dm.colorPropertyID != 0)
                        {
                            bool hasBrightColor = dm.instanceColours != null && dm.instanceColours.Length > 0
                                && (dm.instanceColours[0].x + dm.instanceColours[0].y + dm.instanceColours[0].z > 0.1f);
                            if (!_decoUseColorMpb && dm.gameObject.activeInHierarchy && dm.canRender && dm.pointsAmount > 0 && hasBrightColor)
                            {
                                _decoColorPropId = dm.colorPropertyID;
                                _decoUseColorMpb = true;
                                _cachedDecoColorPropId = _decoColorPropId;
                            }
                            else if (fallbackColorPropId == 0 && (hasBrightColor || dm.instanceColours == null || dm.instanceColours.Length == 0))
                            {
                                fallbackColorPropId = dm.colorPropertyID;
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                if (Diag.Enabled) Log.Warning("[island-foliage] DecoInstanceManager scan: " + e.Message);
            }

            // On island rebuild while Beatrix is 1,100 m away from Conservatory (SECTR cells inactive),
            // retain valid grass colorPropertyID from inactive DecoInstanceManagers or process-cached ID!
            if (!_decoUseColorMpb)
            {
                int resolvedProp = fallbackColorPropId != 0 ? fallbackColorPropId : _cachedDecoColorPropId;
                if (resolvedProp != 0)
                {
                    _decoColorPropId = resolvedProp;
                    _decoUseColorMpb = true;
                    _cachedDecoColorPropId = resolvedProp;
                }
            }

            // 2. Scan Resources.FindObjectsOfTypeAll<Mesh>() by verified ConservatoryFields names
            string[] wantedMeshes =
            {
                "mesh_grassFields01B", "mesh_grassFields02B", "mesh_grassFields01", "mesh_grassFields02",
                "decoFieldsFlower02", "decoFieldsFlower03", "decoFieldsFlower04", "decoFieldsFlower04B",
                "decoFieldsFlower05", "decoFieldsFlower06", "decoFieldsFlower19",
                "decoFieldsRock06",
            };
            var wantSet = new HashSet<string>(wantedMeshes, StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
                {
                    if (m == null || string.IsNullOrEmpty(m.name)) continue;
                    if (wantSet.Contains(m.name) && !meshByName.ContainsKey(m.name))
                        meshByName[m.name] = m;
                }
            }
            catch { }

            Mesh GetMesh(params string[] names)
            {
                foreach (var n in names)
                    if (meshByName.TryGetValue(n, out var m) && m != null) return m;
                return null;
            }

            Material GetInstancedGrassMat(params string[] names)
            {
                foreach (var n in names)
                {
                    if (_grassMatCache.TryGetValue(n, out var cached) && cached != null && IsHealthyMaterial(cached))
                        return cached;
                    var m = Mat.Find(n);
                    if (m == null || !IsHealthyMaterial(m)) continue;

                    var clone = new Material(m)
                    {
                        name = "ClassicSlimes_GrassInst_" + n,
                        hideFlags = HideFlags.DontUnloadUnusedAsset,
                    };
                    try { clone.enableInstancing = true; } catch { }
                    clone.Kw("_DEPTHOFFSET_ON", false);
                    clone.Kw("_CONSERVATIVE_DEPTH_OFFSET", false);
                    clone.Flt("_DepthOffsetEnable", 0f);
                    clone.Flt("_ConservativeDepthOffsetEnable", 0f);
                    clone.Flt("_IgnoreDistanceFade", 1f);
                    clone.Flt("_GrassPushdownStrength", 0.78f);
                    Visuals.Mats["GrassInst_" + n] = clone;
                    Mat.Track(clone);
                    _grassMatCache[n] = clone;
                    return clone;
                }
                return null;
            }

            Material GetInstancedMat(params string[] names)
            {
                foreach (var n in names)
                {
                    if (_instMatCache.TryGetValue(n, out var cached) && cached != null && IsHealthyMaterial(cached))
                        return cached;
                    var m = Mat.Find(n);
                    if (m == null || !IsHealthyMaterial(m)) continue;
                    if (m.enableInstancing)
                    {
                        _instMatCache[n] = m;
                        return m;
                    }
                    var clone = new Material(m) { name = "ClassicSlimes_Inst_" + n, hideFlags = HideFlags.DontUnloadUnusedAsset };
                    try { clone.enableInstancing = true; } catch { }
                    Visuals.Mats["Inst_" + n] = clone;
                    Mat.Track(clone);
                    _instMatCache[n] = clone;
                    return clone;
                }
                return null;
            }

            // Build 3 sculpted ordinary meadow grass materials on SR2's native Grass TopOverlay shader (wind + SSS + pushdown + GPU instancing!):
            //   1. MeadowBlade_Green : rich sunlit SR2 meadow green (native envFieldsGrass_Green overlay!)
            //   2. MeadowBlade_Warm  : sunlit spring-lime / golden-olive meadow harmony (Quantum Ruins, sunlit Cove/Rad crests)
            //   3. MeadowBlade_Mint  : fresh emerald-mint / sage meadow harmony (Glitch Gorge, Canyon Track, Crystal Peak slopes)
            var matMeadowGreen = GetOrCreateSculptedMeadowMat("MeadowBlade_Green", null, new Color(0.24f, 0.72f, 0.28f, 0f), -0.40f);
            var matMeadowWarm = GetOrCreateSculptedMeadowMat("MeadowBlade_Warm",
                BuildBiomeOverlayTex("MeadowOverlay_Warm",
                    new Color(0.36f, 0.65f, 0.22f, 1f),
                    new Color(0.58f, 0.73f, 0.25f, 1f),
                    new Color(0.24f, 0.50f, 0.17f, 1f), 401),
                new Color(0.56f, 0.78f, 0.22f, 0f), -0.20f);
            var matMeadowMint = GetOrCreateSculptedMeadowMat("MeadowBlade_Mint",
                BuildBiomeOverlayTex("MeadowOverlay_Mint",
                    new Color(0.24f, 0.65f, 0.43f, 1f),
                    new Color(0.40f, 0.76f, 0.58f, 1f),
                    new Color(0.16f, 0.49f, 0.34f, 1f), 709),
                new Color(0.26f, 0.76f, 0.56f, 0f), -0.20f);

            // Verified native SR2 grass carpet meshes (blended with our sculpted multi-blade meadow carpets!)
            var meshShortLarge = GetMesh("mesh_grassFields02B", "mesh_grassFields02");
            var meshTallLarge = GetMesh("mesh_grassFields02", "mesh_grassFields02B");
            var meshShortSmall = GetMesh("mesh_grassFields01B", "mesh_grassFields01");
            var meshTallSmall = GetMesh("mesh_grassFields01", "mesh_grassFields01B");

            var styleDedupe = new Dictionary<(IntPtr, IntPtr, int), int>();

            int AddStyle(string key, Mesh mesh, Material mat, float footR, float sMin, float sMax, float hBoost,
                float sink, float maxSlopeSink, float slopeAlign, float maxDistSq, bool useCol, bool isSculpted, bool preserveAccent, string src)
            {
                if (mesh == null || mat == null) return -1;
                int bucket = (isSculpted ? 16 : 0) + (preserveAccent ? 8 : 0) + (maxDistSq > LodTier1DistSq ? 4 : (maxDistSq > LodFlowerDistSq ? 2 : 1));
                var dedupeKey = (mesh.Pointer, mat.Pointer, bucket);
                if (styleDedupe.TryGetValue(dedupeKey, out int existing)) return existing;

                float minY = 0f;
                if (!isSculpted)
                {
                    try { minY = mesh.bounds.min.y; } catch { }
                }
                int idx = _instStyles.Count;
                _instStyles.Add(new InstancedStyle
                {
                    Key = key,
                    Mesh = mesh,
                    Mat = mat,
                    FootprintRadius = footR,
                    MeshMinY = minY,
                    ScaleMin = sMin,
                    ScaleMax = sMax,
                    HeightBoost = hBoost,
                    BaseSink = sink,
                    MaxSlopeSink = maxSlopeSink,
                    SlopeAlign = slopeAlign,
                    MaxDistSq = maxDistSq,
                    UseColorProp = useCol,
                    IsSculpted = isSculpted,
                    PreserveAccentColor = preserveAccent,
                    SourceTag = src,
                });
                styleDedupe[dedupeKey] = idx;
                return idx;
            }

            // Register sculpted ordinary meadow grass styles (shared across biomes -> ultra-low draw calls per chunk!)
            // Scales tuned so world patch widths are 0.74..1.53 m and settled blade heights sit at natural lush knee-height (0.30..0.86 m)
            // so meadows feel deep and sweeping while slimes & garden flora remain happily visible above/among the blades!
            int scWideGreen = AddStyle("scW_green", _meadowWideMesh, matMeadowGreen, 0.72f, 0.90f, 1.16f, 0.94f, 0.05f, 0.08f, 0.80f, LodTier0DistSq, true, true, false, "ClassicMeadow_WideCarpet+MeadowBlade_Green");
            int scWideWarm  = AddStyle("scW_warm",  _meadowWideMesh, matMeadowWarm,  0.72f, 0.88f, 1.14f, 0.94f, 0.05f, 0.08f, 0.80f, LodTier0DistSq, true, true, false, "ClassicMeadow_WideCarpet+MeadowBlade_Warm");
            int scWideMint  = AddStyle("scW_mint",  _meadowWideMesh, matMeadowMint,  0.72f, 0.88f, 1.14f, 0.94f, 0.05f, 0.08f, 0.80f, LodTier0DistSq, true, true, false, "ClassicMeadow_WideCarpet+MeadowBlade_Mint");

            int scTallGreen = AddStyle("scT_green", _meadowTallMesh, matMeadowGreen, 0.58f, 0.86f, 1.12f, 0.94f, 0.05f, 0.08f, 0.76f, LodTier1DistSq, true, true, false, "ClassicMeadow_TallPlume+MeadowBlade_Green");
            int scTallWarm  = AddStyle("scT_warm",  _meadowTallMesh, matMeadowWarm,  0.58f, 0.85f, 1.10f, 0.94f, 0.05f, 0.08f, 0.76f, LodTier1DistSq, true, true, false, "ClassicMeadow_TallPlume+MeadowBlade_Warm");
            int scTallMint  = AddStyle("scT_mint",  _meadowTallMesh, matMeadowMint,  0.58f, 0.85f, 1.10f, 0.94f, 0.05f, 0.08f, 0.76f, LodTier1DistSq, true, true, false, "ClassicMeadow_TallPlume+MeadowBlade_Mint");

            int scSlopeGreen = AddStyle("scS_green", _meadowSlopeMesh, matMeadowGreen, 0.45f, 0.88f, 1.14f, 0.96f, 0.05f, 0.08f, 0.78f, LodTier1DistSq, true, true, false, "ClassicMeadow_SlopePatch+MeadowBlade_Green");
            int scSlopeWarm  = AddStyle("scS_warm",  _meadowSlopeMesh, matMeadowWarm,  0.45f, 0.86f, 1.12f, 0.96f, 0.05f, 0.08f, 0.78f, LodTier1DistSq, true, true, false, "ClassicMeadow_SlopePatch+MeadowBlade_Warm");
            int scSlopeMint  = AddStyle("scS_mint",  _meadowSlopeMesh, matMeadowMint,  0.45f, 0.86f, 1.12f, 0.96f, 0.05f, 0.08f, 0.78f, LodTier1DistSq, true, true, false, "ClassicMeadow_SlopePatch+MeadowBlade_Mint");

            void AddWeighted(List<int> list, int styleIdx, int weight)
            {
                if (styleIdx < 0) return;
                for (int w = 0; w < weight; w++) list.Add(styleIdx);
            }

            void RegisterBiomeSculpted(string biome, int wGreen, int wWarm, int wMint)
            {
                var wide = new List<int>(10);
                var tall = new List<int>(10);
                var slope = new List<int>(10);
                AddWeighted(wide, scWideGreen, wGreen); AddWeighted(wide, scWideWarm, wWarm); AddWeighted(wide, scWideMint, wMint);
                AddWeighted(tall, scTallGreen, wGreen); AddWeighted(tall, scTallWarm, wWarm); AddWeighted(tall, scTallMint, wMint);
                AddWeighted(slope, scSlopeGreen, wGreen); AddWeighted(slope, scSlopeWarm, wWarm); AddWeighted(slope, scSlopeMint, wMint);
                _biomeWideSculpted[biome] = wide;
                _biomeTallSculpted[biome] = tall;
                _biomeSlopeSculpted[biome] = slope;
            }

            // Natural SR2 meadow green foundation across ALL 6 biomes with harmonious biome accents:
            RegisterBiomeSculpted("cove",        6, 1, 0); // sunlit Arrival Harbor green lawns
            RegisterBiomeSculpted("rad",         5, 1, 1); // vibrant emerald-lime Rad Crater slopes & floor
            RegisterBiomeSculpted("quantum",     4, 3, 0); // sunlit green + warm golden-olive Quantum terraces
            RegisterBiomeSculpted("mosaic",      4, 0, 3); // lush alpine meadow green + cool mint slopes
            RegisterBiomeSculpted("quicksilver", 4, 0, 3); // rich emerald-sage Canyon Track embankments
            RegisterBiomeSculpted("glitch",      3, 0, 5); // lush soft mint-emerald Glitch Gorge meadows

            // Authentic native SR2 grass carpets blended underneath/alongside sculpted blades (green-led with tasteful accents!)
            void RegisterBiomeNativeGrass(string biome, string primaryMatName, int primaryWeight, string accentMatName = null, int accentWeight = 0, string tertiaryMatName = null, int tertiaryWeight = 0)
            {
                var largeList = new List<int>(10);
                var smallList = new List<int>(10);

                var mPrimary = GetInstancedGrassMat(primaryMatName, "objFieldsGrass_Green");
                var mAccent = !string.IsNullOrEmpty(accentMatName) ? GetInstancedGrassMat(accentMatName) : null;
                var mTertiary = !string.IsNullOrEmpty(tertiaryMatName) ? GetInstancedGrassMat(tertiaryMatName) : null;

                if (mPrimary != null)
                {
                    bool pIsAccent = !string.Equals(primaryMatName, "objFieldsGrass_Green", StringComparison.OrdinalIgnoreCase);
                    string nSL = meshShortLarge != null ? meshShortLarge.name : "null";
                    string nTL = meshTallLarge != null ? meshTallLarge.name : "null";
                    string nTS = meshTallSmall != null ? meshTallSmall.name : "null";

                    // Natural lush scale (0.90..1.18x large, 0.90..1.18x detail) — no more stubby 0.78x micro-clumps!
                    int tallL = AddStyle($"gL_{biome}_tall", meshTallLarge, mPrimary, 1.72f, 0.90f, 1.18f, 1.18f, 0.05f, 0.08f, 0.92f, LodTier0DistSq, true, false, pIsAccent, $"{nTL}+{mPrimary.name}");
                    int shortL = AddStyle($"gL_{biome}_short", meshShortLarge, mPrimary, 1.72f, 0.92f, 1.16f, 1.28f, 0.05f, 0.08f, 0.92f, LodTier0DistSq, true, false, pIsAccent, $"{nSL}+{mPrimary.name}");
                    int tallS = AddStyle($"gS_{biome}_tall", meshTallSmall, mPrimary, 0.72f, 0.90f, 1.18f, 1.18f, 0.05f, 0.08f, 0.84f, LodTier1DistSq, true, false, pIsAccent, $"{nTS}+{mPrimary.name}");
                    AddWeighted(largeList, tallL, primaryWeight * 2);
                    AddWeighted(largeList, shortL, primaryWeight);
                    AddWeighted(smallList, tallS, primaryWeight * 2);
                }

                if (mAccent != null && mAccent != mPrimary && accentWeight > 0)
                {
                    string nTL = meshTallLarge != null ? meshTallLarge.name : "null";
                    string nTS = meshTallSmall != null ? meshTallSmall.name : "null";
                    int accL = AddStyle($"gL_{biome}_acc", meshTallLarge, mAccent, 1.72f, 0.90f, 1.15f, 1.16f, 0.05f, 0.08f, 0.92f, LodTier0DistSq, true, false, true, $"{nTL}+{mAccent.name}");
                    int accS = AddStyle($"gS_{biome}_acc", meshTallSmall, mAccent, 0.72f, 0.90f, 1.16f, 1.18f, 0.05f, 0.08f, 0.84f, LodTier1DistSq, true, false, true, $"{nTS}+{mAccent.name}");
                    AddWeighted(largeList, accL, accentWeight);
                    AddWeighted(smallList, accS, accentWeight);
                }

                if (mTertiary != null && mTertiary != mPrimary && mTertiary != mAccent && tertiaryWeight > 0)
                {
                    string nTL = meshTallLarge != null ? meshTallLarge.name : "null";
                    string nTS = meshTallSmall != null ? meshTallSmall.name : "null";
                    int terL = AddStyle($"gL_{biome}_ter", meshTallLarge, mTertiary, 1.72f, 0.88f, 1.14f, 1.15f, 0.05f, 0.08f, 0.92f, LodTier0DistSq, true, false, true, $"{nTL}+{mTertiary.name}");
                    int terS = AddStyle($"gS_{biome}_ter", meshTallSmall, mTertiary, 0.72f, 0.88f, 1.15f, 1.16f, 0.05f, 0.08f, 0.84f, LodTier1DistSq, true, false, true, $"{nTS}+{mTertiary.name}");
                    AddWeighted(largeList, terL, tertiaryWeight);
                    AddWeighted(smallList, terS, tertiaryWeight);
                }

                _biomeLargeGrass[biome] = largeList;
                _biomeSmallGrass[biome] = smallList;
            }

            // Native SR2 carpets reinforce lush green meadows across every biome, keeping alien colors as tasteful accents!
            RegisterBiomeNativeGrass("cove",        "objFieldsGrass_Green", 3);
            RegisterBiomeNativeGrass("rad",         "objFieldsGrass_Green", 3);
            RegisterBiomeNativeGrass("quantum",     "objFieldsGrass_Green", 2, "objFieldsGrass_Yellow", 1);
            RegisterBiomeNativeGrass("mosaic",      "objFieldsGrass_Green", 2, "objFieldsGrass_Rainbow", 2);
            RegisterBiomeNativeGrass("quicksilver", "objFieldsGrass_Green", 3, "objFieldsGrass_Blue", 1);
            RegisterBiomeNativeGrass("glitch",      "objFieldsGrass_Green", 2, "objFieldsGrass_Purple", 2, "objFieldsGrass_Pink", 1);

            // Native SR2 wildflower clusters (decoFieldsFlower02..19 + objFieldsFlowers01, LodTier 2 <= 76 m)
            var flowerMat = GetInstancedMat("objFieldsFlowers01", "objOvergrownFlowers01");
            if (flowerMat != null)
            {
                void RegisterBiomeFlowers(string biome, params string[] meshNames)
                {
                    var list = new List<int>(meshNames.Length);
                    foreach (var mn in meshNames)
                    {
                        var fm = GetMesh(mn);
                        if (fm == null) continue;
                        int idx = AddStyle($"fl_{biome}_{mn}", fm, flowerMat, 0.60f, 0.84f, 1.24f, 1.0f, 0.05f, 0.08f, 0.90f, LodFlowerDistSq, false, false, true, $"{mn}+{flowerMat.name}");
                        if (idx >= 0) list.Add(idx);
                    }
                    _biomeFlowers[biome] = list;
                }

                RegisterBiomeFlowers("cove", "decoFieldsFlower04", "decoFieldsFlower04B", "decoFieldsFlower02");
                RegisterBiomeFlowers("rad", "decoFieldsFlower02", "decoFieldsFlower04", "decoFieldsFlower04B");
                RegisterBiomeFlowers("quantum", "decoFieldsFlower02", "decoFieldsFlower03");
                RegisterBiomeFlowers("mosaic", "decoFieldsFlower04B", "decoFieldsFlower05", "decoFieldsFlower06");
                RegisterBiomeFlowers("quicksilver", "decoFieldsFlower06", "decoFieldsFlower19", "decoFieldsFlower04B");
                RegisterBiomeFlowers("glitch", "decoFieldsFlower05", "decoFieldsFlower06", "decoFieldsFlower19");
            }

            // Native SR2 roadside pebbles (decoFieldsRock06 + objDecoFieldsRocks01, LodTier 2 <= 52 m)
            var pebbleMesh = GetMesh("decoFieldsRock06");
            var pebbleMat = GetInstancedMat("objDecoFieldsRocks01");
            if (pebbleMesh != null && pebbleMat != null)
            {
                _pebbleStyleIdx = AddStyle("pebbles_road", pebbleMesh, pebbleMat, 0.60f, 0.45f, 0.85f, 1.0f, 0.06f, 0.08f, 0.92f, LodPebbleDistSq, false, false, true, "decoFieldsRock06+objDecoFieldsRocks01");
            }

            int grassMeshesOk = (meshShortLarge != null ? 1 : 0) + (meshTallLarge != null ? 1 : 0)
                              + (meshShortSmall != null ? 1 : 0) + (meshTallSmall != null ? 1 : 0);
            int sculptedOk = (scWideGreen >= 0 ? 1 : 0) + (scTallGreen >= 0 ? 1 : 0) + (scSlopeGreen >= 0 ? 1 : 0);
            _grassSourceNote = $"meadowHybrid:sculpt={sculptedOk}/3(22-32b),nat={grassMeshesOk}/4,deco={decoManagersFound},styles={_instStyles.Count},colProp={(_decoUseColorMpb ? _decoColorPropId.ToString() : "null")}";
        }

        static MaterialPropertyBlock GetOnesMpb(int count)
        {
            if (!_decoUseColorMpb || _decoColorPropId == 0 || count <= 0) return null;
            if (_onesMpbCache.TryGetValue(count, out var cached)) return cached;
            var mpb = new MaterialPropertyBlock();
            var arr = new Il2CppStructArray<Vector4>(count);
            for (int i = 0; i < count; i++) arr[i] = Vector4.one;
            mpb.SetVectorArray(_decoColorPropId, arr);
            _onesMpbCache[count] = mpb;
            return mpb;
        }

        static Vector4 ComputeMeadowTint(float lx, float lz, bool preserveAccent, System.Random rng)
        {
            float micro = 0.96f + (float)rng.NextDouble() * 0.08f;
            if (preserveAccent)
                return new Vector4(micro, micro, micro, 1f);

            // Smooth inverse-distance biome blend across all 6 Classic Island biomes so transitions never form hard seams
            float wSum = 0f;
            Vector3 loSum = Vector3.zero;
            Vector3 hiSum = Vector3.zero;
            var biomes = ClassicIsland.Biomes;
            for (int i = 0; i < biomes.Length; i++)
            {
                var b = biomes[i];
                float dx = lx - b.LocalCenter.x;
                float dz = lz - b.LocalCenter.z;
                float rad = Mathf.Max(42f, b.Radius * 2.2f);
                float d2 = dx * dx + dz * dz;
                float w = 1f / (1f + (d2 / (rad * rad)) * (d2 / (rad * rad)));
                Vector3 lo, hi;
                switch (BiomeKeyToSector(b.Key))
                {
                    case 1: // rad: rich emerald-lime meadow
                        lo = new Vector3(0.82f, 1.00f, 0.80f);
                        hi = new Vector3(0.98f, 1.14f, 0.84f);
                        break;
                    case 2: // quantum: warm sunlit meadow green & golden-olive
                        lo = new Vector3(0.95f, 0.99f, 0.76f);
                        hi = new Vector3(1.12f, 1.07f, 0.72f);
                        break;
                    case 3: // mosaic: crisp sunlit alpine meadow
                        lo = new Vector3(0.88f, 1.00f, 0.88f);
                        hi = new Vector3(1.04f, 1.09f, 0.98f);
                        break;
                    case 4: // quicksilver: lush canyon emerald-sage
                        lo = new Vector3(0.84f, 0.98f, 0.86f);
                        hi = new Vector3(1.00f, 1.08f, 0.96f);
                        break;
                    case 5: // glitch: soft mint-pastel meadow
                        lo = new Vector3(0.86f, 1.02f, 0.94f);
                        hi = new Vector3(1.04f, 1.08f, 1.08f);
                        break;
                    default: // cove: bright sunlit SR2 Rainbow-Fields meadow green
                        lo = new Vector3(0.90f, 0.98f, 0.82f);
                        hi = new Vector3(1.08f, 1.10f, 0.88f);
                        break;
                }
                loSum += lo * w;
                hiSum += hi * w;
                wSum += w;
            }

            Vector3 baseLo = wSum > 1e-4f ? (loSum / wSum) : new Vector3(0.90f, 0.98f, 0.82f);
            Vector3 baseHi = wSum > 1e-4f ? (hiSum / wSum) : new Vector3(1.08f, 1.10f, 0.88f);

            // Multi-scale sunlit dapple mottling across sweeping meadows
            float n1 = MeadowNoise(lx * 0.028f + 3.7f, lz * 0.028f - 8.1f);
            float n2 = MeadowNoise(lx * 0.085f - 12.3f, lz * 0.085f + 5.4f);
            float sun = Mathf.Clamp01(n1 * 0.70f + n2 * 0.30f);
            Vector3 c = Vector3.Lerp(baseLo, baseHi, sun) * micro;
            return new Vector4(
                Mathf.Clamp(c.x, 0.72f, 1.15f),
                Mathf.Clamp(c.y, 0.82f, 1.16f),
                Mathf.Clamp(c.z, 0.68f, 1.14f),
                1f);
        }

        // ------------------------------------------------------------------ grass, wildflower & pebble placement + batching

        static void BuildGrassAndFlowerCarpets(float radius, float cellSize)
        {
            // Build pure-RAM area-weighted triangle pools across all 3 grass-bearing terrain meshes (~12 ms total!):
            //   1. island_surf_grass  (open meadows, lawns, ridges up to +55 m — ~152,360 m2)
            //   2. island_surf_biome  (Rad Crater & Glitch Gorge floors & rims — ~10,608 m2)
            //   3. island_surf_cliff  (grassy hillsides & canyon embankments, nrm.y >= 0.64 — ~35,044 m2)
            var meadowPool = BuildSurfaceTriPool("island_surf_grass", 1.30f, 56f, 0.64f);
            if (meadowPool == null || !meadowPool.IsValid) return;

            var biomePool = BuildSurfaceTriPool("island_surf_biome", 1.25f, 45f, 0.64f);
            var hillPool = BuildSurfaceTriPool("island_surf_cliff", 2.00f, 55f, 0.64f);

            bool hasSculptedGrass = _biomeWideSculpted.Values.Any(l => l.Count > 0) || _biomeSlopeSculpted.Values.Any(l => l.Count > 0);
            bool hasNativeGrass = _biomeLargeGrass.Values.Any(l => l.Count > 0) || _biomeSmallGrass.Values.Any(l => l.Count > 0);
            if (!hasSculptedGrass && !hasNativeGrass)
            {
                BuildFallbackSculptedGrass(meadowPool, biomePool, hillPool, radius, cellSize);
                return;
            }

            var rng = new System.Random(140999);
            Vector3 origin = ClassicIsland.IslandOrigin;
            float trackHw = Mathf.Max(4.8f, ClassicIsland.QuicksilverTrackWidth * 0.5f);

            // Per-chunk, per-style matrix & per-instance tint lists (zero per-frame allocations!)
            var chunkMatrices = new Dictionary<int, List<Matrix4x4>>[ChunkCount];
            var chunkColors = new Dictionary<int, List<Vector4>>[ChunkCount];
            for (int i = 0; i < ChunkCount; i++)
            {
                chunkMatrices[i] = new Dictionary<int, List<Matrix4x4>>();
                chunkColors[i] = new Dictionary<int, List<Vector4>>();
            }

            // Footprint-aware strict exclusion mask: keeps paved stone plazas, cobble paths, stone curbs,
            // 10m Canyon Track asphalt, sandy beaches, portal pads, arches, map nodes & garden soil beds 100% grass-free!
            bool IsGrassSpotBlocked(float lx, float lz, float patchFootR, bool inBiomeSurface, out float dPath, out float pathHw, out float dTrack)
            {
                dPath = MinDistToPathCenter(lx, lz, out pathHw);
                dTrack = MinDistToTrackCenter(lx, lz);

                float pathMin = pathHw + Mathf.Max(0.84f, patchFootR * 0.92f);
                if (dPath < pathMin) return true;

                float trackMin = trackHw + Mathf.Max(1.32f, patchFootR * 0.95f + 0.55f);
                if (dTrack < trackMin) return true;

                float circlePad = Mathf.Max(0f, patchFootR - 0.50f);
                if (inBiomeSurface)
                {
                    if (IsInsideBiomeGrassClearCircle(lx, lz, circlePad)) return true;
                }
                else
                {
                    if (IsInsideGrassClearCircle(lx, lz, circlePad)) return true;
                }

                float pathGridPad = Mathf.Max(0.45f, patchFootR * 0.85f);
                float plazaGridPad = Mathf.Max(0.58f, patchFootR * 0.92f);
                float trackGridPad = Mathf.Max(0.65f, patchFootR * 0.95f);
                float curbGridPad = Mathf.Max(0.52f, patchFootR * 0.85f);
                float sandGridPad = Mathf.Max(0.75f, patchFootR * 0.95f);
                if (IsBlockedSurfaceForPatch(lx, lz, pathGridPad, plazaGridPad, trackGridPad, curbGridPad, sandGridPad))
                    return true;

                if (patchFootR >= 1.15f && IsTooCloseToRock(lx, lz, 0.30f))
                    return true;

                return false;
            }

            // 5-point (center + N, S, E, W) TerrainCollider corner sampler returning exact corner positions & fitted slope plane
            bool SamplePatch5(float lx, float lz, float patchR,
                out Vector3 pC, out Vector3 cNrm, out Vector3 pN, out Vector3 pS, out Vector3 pE, out Vector3 pW,
                out float minY, out float maxY, out Vector3 planeNrm)
            {
                pC = pN = pS = pE = pW = Vector3.zero;
                cNrm = planeNrm = Vector3.up;
                minY = maxY = 0f;

                if (!TryRaycastTerrain(lx, lz, out pC, out cNrm)) return false;
                if (pC.y < origin.y + 1.05f) return false;

                if (!TryRaycastTerrain(lx, lz + patchR, out pN, out _)) return false;
                if (!TryRaycastTerrain(lx, lz - patchR, out pS, out _)) return false;
                if (!TryRaycastTerrain(lx + patchR, lz, out pE, out _)) return false;
                if (!TryRaycastTerrain(lx - patchR, lz, out pW, out _)) return false;

                minY = Mathf.Min(pC.y, Mathf.Min(Mathf.Min(pN.y, pS.y), Mathf.Min(pE.y, pW.y)));
                if (minY < origin.y + 0.85f) return false;
                maxY = Mathf.Max(pC.y, Mathf.Max(Mathf.Max(pN.y, pS.y), Mathf.Max(pE.y, pW.y)));

                Vector3 cr = Vector3.Cross(pN - pS, pE - pW);
                float mag = cr.magnitude;
                if (mag > 1e-4f)
                {
                    planeNrm = cr / mag;
                    if (planeNrm.y < 0f) planeNrm = -planeNrm;
                }
                else
                {
                    planeNrm = cNrm;
                }
                return true;
            }

            // Solves exact center Y so ALL 5 sampled corners on a patch oriented along patchUp sit strictly <= terrain surface
            static float SolveTiltedGroundY(Vector3 patchUp, float patchR, Vector3 pC, Vector3 pN, Vector3 pS, Vector3 pE, Vector3 pW)
            {
                float invUpY = 1f / Mathf.Max(0.55f, patchUp.y);
                float syC = pC.y;
                float syN = pN.y + (patchUp.z * patchR) * invUpY;
                float syS = pS.y - (patchUp.z * patchR) * invUpY;
                float syE = pE.y + (patchUp.x * patchR) * invUpY;
                float syW = pW.y - (patchUp.x * patchR) * invUpY;
                return Mathf.Min(syC, Mathf.Min(Mathf.Min(syN, syS), Mathf.Min(syE, syW)));
            }

            void PushInstanced(int cIdx, int styleIdx, Vector3 worldPos, Vector3 patchUp, float yaw, float scale, Vector4 tint)
            {
                var st = _instStyles[styleIdx];
                Quaternion rot = Quaternion.FromToRotation(Vector3.up, patchUp) * Quaternion.Euler(0f, yaw, 0f);
                Vector3 scVec = new Vector3(scale, scale * st.HeightBoost, scale);
                Matrix4x4 mtx = Matrix4x4.TRS(worldPos, rot, scVec);

                var mDict = chunkMatrices[cIdx];
                if (!mDict.TryGetValue(styleIdx, out var mList)) { mList = new List<Matrix4x4>(192); mDict[styleIdx] = mList; }
                mList.Add(mtx);

                if (st.UseColorProp && _decoUseColorMpb && _decoColorPropId != 0)
                {
                    var cDict = chunkColors[cIdx];
                    if (!cDict.TryGetValue(styleIdx, out var cList)) { cList = new List<Vector4>(192); cDict[styleIdx] = cList; }
                    cList.Add(tint);
                }
            }

            // Places a sculpted multi-blade ordinary grass patch (WideCarpet -> auto-downgrades to compact SlopePatch on sharp crests!)
            // with smooth skyward-clamped slope alignment and slope-proportional root sink (0.05 m + slope * 0.08 m) -> 0 floating roots!
            bool TryAddGroundedSculpted(string biome, int tierPref, float lx, float lz, float yaw, float scaleMult)
            {
                // tierPref: 0 = WideCarpet (32 blades), 1 = TallPlume (26 blades), 2 = SlopePatch (22 blades)
                var poolDict = tierPref == 0 ? _biomeWideSculpted : (tierPref == 1 ? _biomeTallSculpted : _biomeSlopeSculpted);
                if (poolDict.TryGetValue(biome, out var pool) && pool.Count > 0)
                {
                    int styleIdx = pool[rng.Next(pool.Count)];
                    var st = _instStyles[styleIdx];
                    float sc = Mathf.Lerp(st.ScaleMin, st.ScaleMax, (float)rng.NextDouble()) * scaleMult;
                    float patchR = st.FootprintRadius * sc;
                    if (SamplePatch5(lx, lz, patchR, out var pC, out _, out var pN, out var pS, out var pE, out var pW, out _, out _, out var planeNrm)
                        && planeNrm.y >= (tierPref == 0 ? 0.70f : 0.63f))
                    {
                        float slopeSin = Mathf.Sqrt(Mathf.Max(0f, 1f - planeNrm.y * planeNrm.y));
                        // Conform patch base closely to hillside while clamping slightly skyward so blades still reach sunward naturally!
                        float align = Mathf.Clamp(st.SlopeAlign - slopeSin * 0.14f, 0.62f, 0.88f);
                        Vector3 patchUp = Vector3.Slerp(Vector3.up, planeNrm, align).normalized;
                        float groundedY = SolveTiltedGroundY(patchUp, patchR, pC, pN, pS, pE, pW);
                        float maxRidgeDrop = tierPref == 0 ? 0.22f : 0.25f;
                        if ((pC.y - groundedY) <= maxRidgeDrop)
                        {
                            float sink = st.BaseSink + slopeSin * st.MaxSlopeSink; // 0.05m + slope * 0.08m
                            float posY = groundedY - sink;
                            Vector4 tint = ComputeMeadowTint(lx, lz, st.PreserveAccentColor, rng);
                            PushInstanced(ChunkIndexForLocal(lx, lz, radius, cellSize), styleIdx,
                                new Vector3(pC.x, posY, pC.z), patchUp, yaw, sc, tint);
                            return true;
                        }
                    }

                    if (tierPref != 2) _grassDowngradedCount++;
                    else { _grassSlopeRejectedCount++; return false; }
                }

                // Downgrade to compact 22-blade SlopePatch with deep -0.08 m root skirt for sharp crests & steep embankments
                if (!_biomeSlopeSculpted.TryGetValue(biome, out var sPool) || sPool.Count == 0) return false;
                int sIdx = sPool[rng.Next(sPool.Count)];
                var sst = _instStyles[sIdx];
                float ssc = Mathf.Lerp(sst.ScaleMin, sst.ScaleMax, (float)rng.NextDouble()) * scaleMult;
                float rS = sst.FootprintRadius * ssc;
                if (!SamplePatch5(lx, lz, rS, out var spC, out _, out var spN, out var spS, out var spE, out var spW, out _, out _, out var sPlaneNrm)
                    || sPlaneNrm.y < 0.62f)
                {
                    _grassSlopeRejectedCount++;
                    return false;
                }
                float sSlopeSin = Mathf.Sqrt(Mathf.Max(0f, 1f - sPlaneNrm.y * sPlaneNrm.y));
                float sAlign = Mathf.Clamp(sst.SlopeAlign - sSlopeSin * 0.12f, 0.64f, 0.88f);
                Vector3 sUp = Vector3.Slerp(Vector3.up, sPlaneNrm, sAlign).normalized;
                float sGroundedY = SolveTiltedGroundY(sUp, rS, spC, spN, spS, spE, spW);
                if ((spC.y - sGroundedY) > 0.24f)
                {
                    _grassSlopeRejectedCount++;
                    return false;
                }
                float sSink = sst.BaseSink + sSlopeSin * sst.MaxSlopeSink;
                Vector4 sTint = ComputeMeadowTint(lx, lz, sst.PreserveAccentColor, rng);
                PushInstanced(ChunkIndexForLocal(lx, lz, radius, cellSize), sIdx,
                    new Vector3(spC.x, sGroundedY - sSink, spC.z), sUp, yaw, ssc, sTint);
                return true;
            }

            // Places an authentic cloned vanilla SR2 grass carpet (mesh_grassFields02/02B/01) using TRUE curvature
            // relative to the tilted slope plane (fixing the old 3.9° bug that downgraded 7,449 carpets into tiny tufts!).
            bool TryAddGroundedNativeGrass(string biome, bool preferLarge, float lx, float lz, float yaw, float scaleMult)
            {
                if (preferLarge && _biomeLargeGrass.TryGetValue(biome, out var lPool) && lPool.Count > 0)
                {
                    int styleIdx = lPool[rng.Next(lPool.Count)];
                    var st = _instStyles[styleIdx];
                    float sc = Mathf.Lerp(st.ScaleMin, st.ScaleMax, (float)rng.NextDouble()) * scaleMult;
                    float rL = st.FootprintRadius * sc;
                    if (SamplePatch5(lx, lz, rL, out var pC, out _, out var pN, out var pS, out var pE, out var pW, out _, out _, out var planeNrm)
                        && planeNrm.y >= 0.74f)
                    {
                        float slopeSin = Mathf.Sqrt(Mathf.Max(0f, 1f - planeNrm.y * planeNrm.y));
                        Vector3 patchUp = Vector3.Slerp(Vector3.up, planeNrm, st.SlopeAlign).normalized;
                        float groundedY = SolveTiltedGroundY(patchUp, rL, pC, pN, pS, pE, pW);
                        // Check true convexity/ridge curvature relative to the tilted plane (<= 0.19 m), NOT raw slope height!
                        if ((pC.y - groundedY) <= 0.19f)
                        {
                            float sink = st.BaseSink + slopeSin * st.MaxSlopeSink + Mathf.Max(0f, st.MeshMinY) * sc;
                            Vector4 tint = ComputeMeadowTint(lx, lz, st.PreserveAccentColor, rng);
                            PushInstanced(ChunkIndexForLocal(lx, lz, radius, cellSize), styleIdx,
                                new Vector3(pC.x, groundedY - sink, pC.z), patchUp, yaw, sc, tint);
                            return true;
                        }
                    }
                    _grassDowngradedCount++;
                }

                if (!_biomeSmallGrass.TryGetValue(biome, out var sPool) || sPool.Count == 0) return false;
                int sIdx = sPool[rng.Next(sPool.Count)];
                var sst = _instStyles[sIdx];
                float ssc = Mathf.Lerp(sst.ScaleMin, sst.ScaleMax, (float)rng.NextDouble()) * scaleMult;
                float rS = sst.FootprintRadius * ssc;
                if (!SamplePatch5(lx, lz, rS, out var spC, out _, out var spN, out var spS, out var spE, out var spW, out _, out _, out var sPlaneNrm)
                    || sPlaneNrm.y < 0.64f)
                {
                    _grassSlopeRejectedCount++;
                    return false;
                }
                float sSlopeSin = Mathf.Sqrt(Mathf.Max(0f, 1f - sPlaneNrm.y * sPlaneNrm.y));
                Vector3 sUp = Vector3.Slerp(Vector3.up, sPlaneNrm, sst.SlopeAlign).normalized;
                float sGroundedY = SolveTiltedGroundY(sUp, rS, spC, spN, spS, spE, spW);
                if ((spC.y - sGroundedY) > 0.20f)
                {
                    _grassSlopeRejectedCount++;
                    return false;
                }
                float sSink = sst.BaseSink + sSlopeSin * sst.MaxSlopeSink + Mathf.Max(0f, sst.MeshMinY) * ssc;
                Vector4 sTint = ComputeMeadowTint(lx, lz, sst.PreserveAccentColor, rng);
                PushInstanced(ChunkIndexForLocal(lx, lz, radius, cellSize), sIdx,
                    new Vector3(spC.x, sGroundedY - sSink, spC.z), sUp, yaw, ssc, sTint);
                return true;
            }

            // Places a wildflower cluster ONLY on flat/gentle boulder-free ground (nrm.y >= 0.90, spread <= 0.18 m)!
            bool TryAddGroundedFlower(string biome, float lx, float lz, float yaw, float scaleScale)
            {
                if (IsTooCloseToRock(lx, lz, 2.0f)) return false;
                if (!_biomeFlowers.TryGetValue(biome, out var fPool) || fPool.Count == 0) return false;
                int styleIdx = fPool[rng.Next(fPool.Count)];
                var st = _instStyles[styleIdx];
                float sc = Mathf.Clamp(Mathf.Lerp(st.ScaleMin, st.ScaleMax, (float)rng.NextDouble()) * scaleScale, 0.75f, 1.15f);
                float rF = 0.62f * sc;
                if (!SamplePatch5(lx, lz, rF, out var pC, out var cNrm, out var pN, out var pS, out var pE, out var pW, out float minY, out float maxY, out var planeNrm))
                    return false;
                if (cNrm.y < 0.91f || planeNrm.y < 0.91f || (maxY - minY) > 0.18f || (pC.y - minY) > 0.10f)
                    return false;

                float planeMinY = SolveTiltedGroundY(planeNrm, rF, pC, pN, pS, pE, pW);
                float embed = 0.09f + Mathf.Max(0f, st.MeshMinY) * sc;
                float posY = Mathf.Min(planeMinY, minY) - embed;
                PushInstanced(ChunkIndexForLocal(lx, lz, radius, cellSize), styleIdx,
                    new Vector3(pC.x, posY, pC.z), planeNrm, yaw, sc, Vector4.one);
                return true;
            }

            bool TryAddGroundedPebble(float lx, float lz, float yaw, float sc)
            {
                if (_pebbleStyleIdx < 0) return false;
                var st = _instStyles[_pebbleStyleIdx];
                float rP = 0.50f * sc;
                if (!SamplePatch5(lx, lz, rP, out var pC, out var cNrm, out var pN, out var pS, out var pE, out var pW, out float minY, out float maxY, out var planeNrm))
                    return false;
                if (cNrm.y < 0.66f || (maxY - minY) > 0.32f) return false;
                float planeMinY = SolveTiltedGroundY(planeNrm, rP, pC, pN, pS, pE, pW);
                float embed = 0.08f + Mathf.Max(0f, st.MeshMinY) * sc;
                float posY = Mathf.Min(planeMinY, minY) - embed;
                PushInstanced(ChunkIndexForLocal(lx, lz, radius, cellSize), _pebbleStyleIdx,
                    new Vector3(pC.x, posY, pC.z), planeNrm, yaw, sc, Vector4.one);
                return true;
            }

            int sculptedPlaced = 0, nativePlaced = 0, biomePlaced = 0, hillPlaced = 0, flowerPlaced = 0, pebblePlaced = 0;

            // ---- Pass 1: Sweeping Open Meadows & Arrival Harbor Lawns (island_surf_grass — 152,360 m2) ----
            if (hasSculptedGrass)
            {
                // 1a. Wide 32-blade sculpted ordinary meadow carpets (LodTier 0 -> visible out to 132 m!)
                int mWide = 0;
                for (int attempt = 0; attempt < TargetMeadowWideSculpted * 4 && mWide < TargetMeadowWideSculpted; attempt++)
                {
                    Vector3 lp = meadowPool.Sample(rng, out Vector3 nrm);
                    if (lp.y < 1.35f || nrm.y < 0.68f) continue;
                    if (IsGrassSpotBlocked(lp.x, lp.z, 1.12f, false, out float dPath, out float pathHw, out float dTrack)) continue;

                    string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                    float noise = MeadowNoise(lp.x * 0.040f, lp.z * 0.040f);
                    bool richLawn = biome == "cove" || dPath <= pathHw + 14f || dTrack <= trackHw + 16f;
                    float prob = richLawn ? Mathf.Lerp(0.94f, 1.00f, noise) : Mathf.Lerp(0.76f, 1.00f, noise);
                    if ((float)rng.NextDouble() > prob) continue;

                    if (!TryAddGroundedSculpted(biome, 0, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f)) continue;
                    mWide++;
                    sculptedPlaced++;
                }

                // 1b. Tall 26-blade sweeping ordinary grass plumes filling near/mid meadows (LodTier 1 -> 96 m)
                int mTall = 0;
                for (int attempt = 0; attempt < TargetMeadowTallSculpted * 4 && mTall < TargetMeadowTallSculpted; attempt++)
                {
                    Vector3 lp = meadowPool.Sample(rng, out Vector3 nrm);
                    if (lp.y < 1.30f || nrm.y < 0.64f) continue;
                    if (IsGrassSpotBlocked(lp.x, lp.z, 0.90f, false, out float dPath, out float pathHw, out float dTrack)) continue;

                    string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                    float noise = MeadowNoise(lp.x * 0.065f + 9.2f, lp.z * 0.065f - 4.1f);
                    bool richLawn = biome == "cove" || dPath <= pathHw + 12f || dTrack <= trackHw + 14f;
                    float prob = richLawn ? Mathf.Lerp(0.92f, 1.00f, noise) : Mathf.Lerp(0.72f, 1.00f, noise);
                    if ((float)rng.NextDouble() > prob) continue;

                    int tier = (nrm.y < 0.80f) ? 2 : 1;
                    if (!TryAddGroundedSculpted(biome, tier, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f)) continue;
                    mTall++;
                    sculptedPlaced++;
                }
            }

            if (hasNativeGrass)
            {
                // 1c. Authentic SR2 wide grass carpets blended seamlessly beneath our sculpted meadow blades (LodTier 0 -> 132 m)
                int mNatL = 0;
                for (int attempt = 0; attempt < TargetMeadowNativeLarge * 4 && mNatL < TargetMeadowNativeLarge; attempt++)
                {
                    Vector3 lp = meadowPool.Sample(rng, out Vector3 nrm);
                    if (lp.y < 1.35f || nrm.y < 0.72f) continue;
                    if (IsGrassSpotBlocked(lp.x, lp.z, 1.95f, false, out float dPath, out float pathHw, out float dTrack)) continue;

                    float noise = MeadowNoise(lp.x * 0.045f - 3.3f, lp.z * 0.045f + 6.7f);
                    bool nearEdge = dPath <= pathHw + 12f || dTrack <= trackHw + 15f;
                    float prob = nearEdge ? Mathf.Lerp(0.88f, 1.00f, noise) : Mathf.Lerp(0.70f, 1.00f, noise);
                    if ((float)rng.NextDouble() > prob) continue;

                    string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                    if (!TryAddGroundedNativeGrass(biome, true, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f)) continue;
                    mNatL++;
                    nativePlaced++;
                }

                // 1d. Authentic SR2 medium tufts weaving silhouette variety into the meadow floor (LodTier 1 -> 96 m)
                int mNatS = 0;
                for (int attempt = 0; attempt < TargetMeadowNativeDetail * 4 && mNatS < TargetMeadowNativeDetail; attempt++)
                {
                    Vector3 lp = meadowPool.Sample(rng, out Vector3 nrm);
                    if (lp.y < 1.30f || nrm.y < 0.66f) continue;
                    if (IsGrassSpotBlocked(lp.x, lp.z, 0.90f, false, out _, out _, out _)) continue;

                    string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                    if (!TryAddGroundedNativeGrass(biome, false, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f)) continue;
                    mNatS++;
                    nativePlaced++;
                }
            }

            // ---- Pass 2: Emerald Rad Crater & Glitch Gorge Floors/Rims (island_surf_biome — 10,608 m2, 3.3x denser!) ----
            if (biomePool != null && biomePool.IsValid)
            {
                if (hasSculptedGrass)
                {
                    int bWide = 0;
                    for (int attempt = 0; attempt < TargetBiomeWideSculpted * 5 && bWide < TargetBiomeWideSculpted; attempt++)
                    {
                        Vector3 lp = biomePool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 1.30f || nrm.y < 0.68f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 0.95f, true, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedSculpted(biome, 0, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.98f)) continue;
                        bWide++;
                        biomePlaced++;
                        sculptedPlaced++;
                    }

                    int bTall = 0;
                    for (int attempt = 0; attempt < TargetBiomeTallSculpted * 5 && bTall < TargetBiomeTallSculpted; attempt++)
                    {
                        Vector3 lp = biomePool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 1.25f || nrm.y < 0.64f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 0.72f, true, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        int tier = (nrm.y < 0.80f) ? 2 : 1;
                        if (!TryAddGroundedSculpted(biome, tier, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.98f)) continue;
                        bTall++;
                        biomePlaced++;
                        sculptedPlaced++;
                    }
                }

                if (hasNativeGrass)
                {
                    int bNatL = 0;
                    for (int attempt = 0; attempt < TargetBiomeNativeLarge * 5 && bNatL < TargetBiomeNativeLarge; attempt++)
                    {
                        Vector3 lp = biomePool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 1.30f || nrm.y < 0.74f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 1.75f, true, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedNativeGrass(biome, true, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.96f)) continue;
                        bNatL++;
                        biomePlaced++;
                        nativePlaced++;
                    }

                    int bNatS = 0;
                    for (int attempt = 0; attempt < TargetBiomeNativeDetail * 5 && bNatS < TargetBiomeNativeDetail; attempt++)
                    {
                        Vector3 lp = biomePool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 1.25f || nrm.y < 0.65f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 0.82f, true, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedNativeGrass(biome, false, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.98f)) continue;
                        bNatS++;
                        biomePlaced++;
                        nativePlaced++;
                    }
                }
            }

            // ---- Pass 3: Grassy Hillsides & Canyon Embankments (island_surf_cliff, nrm.y >= 0.64 — 35,044 m2, 3.5x denser!) ----
            if (hillPool != null && hillPool.IsValid)
            {
                if (hasSculptedGrass)
                {
                    int hWide = 0;
                    for (int attempt = 0; attempt < TargetHillsideWideSculpted * 5 && hWide < TargetHillsideWideSculpted; attempt++)
                    {
                        Vector3 lp = hillPool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 2.20f || lp.y > 54.0f || nrm.y < 0.72f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 1.05f, false, out _, out _, out float dTrack)) continue;

                        float noise = MeadowNoise(lp.x * 0.050f + 13.1f, lp.z * 0.050f + 2.9f);
                        float prob = dTrack <= trackHw + 22f ? Mathf.Lerp(0.90f, 1.00f, noise) : Mathf.Lerp(0.76f, 1.00f, noise);
                        if ((float)rng.NextDouble() > prob) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedSculpted(biome, 0, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.96f)) continue;
                        hWide++;
                        hillPlaced++;
                        sculptedPlaced++;
                    }

                    int hSlope = 0;
                    for (int attempt = 0; attempt < TargetHillsideSlopeSculpted * 5 && hSlope < TargetHillsideSlopeSculpted; attempt++)
                    {
                        Vector3 lp = hillPool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 2.00f || lp.y > 54.0f || nrm.y < 0.64f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 0.74f, false, out _, out _, out float dTrack)) continue;

                        bool nearTrack = dTrack <= trackHw + 22f;
                        float noise = MeadowNoise(lp.x * 0.065f - 6.4f, lp.z * 0.065f + 14.2f);
                        float slopeBias = Mathf.InverseLerp(0.62f, 0.80f, nrm.y);
                        float prob = nearTrack ? Mathf.Lerp(0.92f, 1.00f, noise) : Mathf.Lerp(0.72f, 1.00f, noise * 0.65f + slopeBias * 0.35f);
                        if ((float)rng.NextDouble() > prob) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedSculpted(biome, 2, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1.02f)) continue;
                        hSlope++;
                        hillPlaced++;
                        sculptedPlaced++;
                    }
                }

                if (hasNativeGrass)
                {
                    int hNatL = 0;
                    for (int attempt = 0; attempt < TargetHillsideNativeLarge * 5 && hNatL < TargetHillsideNativeLarge; attempt++)
                    {
                        Vector3 lp = hillPool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 2.40f || lp.y > 54.0f || nrm.y < 0.74f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 1.85f, false, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedNativeGrass(biome, true, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.96f)) continue;
                        hNatL++;
                        hillPlaced++;
                        nativePlaced++;
                    }

                    int hNatS = 0;
                    for (int attempt = 0; attempt < TargetHillsideNativeDetail * 5 && hNatS < TargetHillsideNativeDetail; attempt++)
                    {
                        Vector3 lp = hillPool.Sample(rng, out Vector3 nrm);
                        if (lp.y < 2.10f || lp.y > 54.0f || nrm.y < 0.65f) continue;
                        if (IsGrassSpotBlocked(lp.x, lp.z, 0.85f, false, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedNativeGrass(biome, false, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.98f)) continue;
                        hNatS++;
                        hillPlaced++;
                        nativePlaced++;
                    }
                }
            }

            // ---- Pass C1: Meadow Wildflowers (strictly flat/gentle nrm.y >= 0.91, spread <= 0.18 m, >= 2 m off boulders!) ----
            int mFlowers = 0;
            for (int attempt = 0; attempt < TargetMeadowFlowers * 8 && mFlowers < TargetMeadowFlowers; attempt++)
            {
                Vector3 lp = meadowPool.Sample(rng, out Vector3 nrm);
                if (lp.y < 1.30f || nrm.y < 0.91f) continue;
                if (IsGrassSpotBlocked(lp.x, lp.z, 0.72f, false, out float dPath, out float pathHw, out float dTrack)) continue;

                bool onVerge = dPath <= pathHw + 8.0f || dTrack <= trackHw + 10.0f;
                float clump = MeadowNoise(lp.x * 0.11f - 17f, lp.z * 0.11f + 23f);
                if (!onVerge && clump < 0.40f) continue;

                string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                if (!TryAddGroundedFlower(biome, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f)) continue;
                mFlowers++;
                flowerPlaced++;
            }

            // ---- Pass C2: Biome Crater & Gorge Wildflowers (flat/gentle boulder-free pockets in Rad & Glitch!) ----
            if (biomePool != null && biomePool.IsValid)
            {
                int bFlowers = 0;
                for (int attempt = 0; attempt < TargetBiomeFlowers * 9 && bFlowers < TargetBiomeFlowers; attempt++)
                {
                    Vector3 lp = biomePool.Sample(rng, out Vector3 nrm);
                    if (lp.y < 1.30f || nrm.y < 0.91f) continue;
                    if (IsGrassSpotBlocked(lp.x, lp.z, 0.65f, true, out _, out _, out _)) continue;

                    string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                    if (!TryAddGroundedFlower(biome, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1.02f)) continue;
                    bFlowers++;
                    flowerPlaced++;
                }
            }

            // ---- Pass C3: Upper Hillside Flat-Crown Wildflowers (nrm.y >= 0.91, spread <= 0.18 m) ----
            if (hillPool != null && hillPool.IsValid)
            {
                int hFlowers = 0;
                for (int attempt = 0; attempt < TargetHillsideFlowers * 10 && hFlowers < TargetHillsideFlowers; attempt++)
                {
                    Vector3 lp = hillPool.Sample(rng, out Vector3 nrm);
                    if (lp.y < 2.40f || lp.y > 53.5f || nrm.y < 0.91f) continue;
                    if (IsGrassSpotBlocked(lp.x, lp.z, 0.65f, false, out _, out _, out _)) continue;

                    string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                    if (!TryAddGroundedFlower(biome, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.98f)) continue;
                    hFlowers++;
                    flowerPlaced++;
                }
            }

            // ---- Pass D1: Dedicated Trackside Ordinary Meadow Grass & Wildflower Ribbon hugging ALL 1,070 m of the Canyon Track ----
            var trackWorldPts = ClassicIsland.QuicksilverTrackWaypoints;
            int trackN = trackWorldPts != null ? trackWorldPts.Length : 0;
            if (trackN >= 3)
            {
                float totalTrackLen = 0f;
                for (int i = 0; i < trackN; i++)
                {
                    Vector3 s = trackWorldPts[(i + 1) % trackN] - trackWorldPts[i];
                    s.y = 0f;
                    totalTrackLen += s.magnitude;
                }
                if (totalTrackLen < 10f) totalTrackLen = 1070f;

                int tGrass = 0, tFlow = 0;
                for (int i = 0; i < trackN; i++)
                {
                    Vector3 a = trackWorldPts[i] - origin;
                    Vector3 b = trackWorldPts[(i + 1) % trackN] - origin;
                    Vector3 seg = b - a; seg.y = 0f;
                    float segLen = seg.magnitude;
                    if (segLen < 0.5f) continue;
                    Vector3 fwd = seg / segLen;
                    Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

                    int segGrassCap = Math.Max(3, Mathf.CeilToInt(TargetTracksideRibbonGrass * (segLen / totalTrackLen) * 1.10f));
                    int segGrassPlaced = 0;
                    for (int k = 0; k < segGrassCap * 4 && segGrassPlaced < segGrassCap && tGrass < TargetTracksideRibbonGrass; k++)
                    {
                        float t = (float)rng.NextDouble();
                        int side = (k & 1) == 0 ? 1 : -1;
                        // Strictly outside 10m track asphalt + curbs (lat >= trackHw + 1.45 m) sweeping up the embankment!
                        float lat = trackHw + 1.45f + (float)rng.NextDouble() * 5.40f;
                        Vector3 lp = Vector3.Lerp(a, b, t) + right * (side * lat);
                        bool outerBand = lat > trackHw + 2.85f;
                        float reqFoot = outerBand ? 0.85f : 0.62f;
                        if (IsGrassSpotBlocked(lp.x, lp.z, reqFoot, false, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        bool ok = hasSculptedGrass
                            ? TryAddGroundedSculpted(biome, outerBand ? 1 : 2, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1.02f)
                            : TryAddGroundedNativeGrass(biome, false, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f);
                        if (!ok) continue;
                        segGrassPlaced++;
                        tGrass++;
                        if (hasSculptedGrass) sculptedPlaced++;
                        else nativePlaced++;
                    }

                    int segFlowCap = Math.Max(1, Mathf.CeilToInt(TargetTracksideRibbonFlowers * (segLen / totalTrackLen) * 1.12f));
                    int segFlowPlaced = 0;
                    for (int k = 0; k < segFlowCap * 5 && segFlowPlaced < segFlowCap && tFlow < TargetTracksideRibbonFlowers; k++)
                    {
                        float t = (float)rng.NextDouble();
                        int side = (k & 1) == 0 ? 1 : -1;
                        float lat = trackHw + 1.45f + (float)rng.NextDouble() * 3.10f;
                        Vector3 lp = Vector3.Lerp(a, b, t) + right * (side * lat);
                        if (IsGrassSpotBlocked(lp.x, lp.z, 0.62f, false, out _, out _, out _)) continue;

                        string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                        if (!TryAddGroundedFlower(biome, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f)) continue;
                        segFlowPlaced++;
                        tFlow++;
                        flowerPlaced++;
                    }
                }
            }

            // ---- Pass D2: Dedicated Pathside Ordinary Meadow Grass & Wildflower Ribbon hugging ALL 13 carved footpaths ----
            float totalPathLen = 0f;
            for (int p = 0; p < _paths.Count; p++)
            {
                var pts = _paths[p].Points;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    Vector3 s = pts[i + 1] - pts[i]; s.y = 0f;
                    totalPathLen += s.magnitude;
                }
            }
            if (totalPathLen < 10f) totalPathLen = 900f;

            if (_paths.Count > 0)
            {
                int pGrass = 0, pFlow = 0;
                for (int p = 0; p < _paths.Count; p++)
                {
                    var pl = _paths[p];
                    var pts = pl.Points;
                    for (int i = 0; i + 1 < pts.Count; i++)
                    {
                        Vector3 a = pts[i], b = pts[i + 1];
                        Vector3 seg = b - a; seg.y = 0f;
                        float segLen = seg.magnitude;
                        if (segLen < 0.5f) continue;
                        Vector3 fwd = seg / segLen;
                        Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

                        int segGrassCap = Math.Max(2, Mathf.CeilToInt(TargetPathsideRibbonGrass * (segLen / totalPathLen) * 1.12f));
                        int segGrassPlaced = 0;
                        for (int k = 0; k < segGrassCap * 4 && segGrassPlaced < segGrassCap && pGrass < TargetPathsideRibbonGrass; k++)
                        {
                            float t = (float)rng.NextDouble();
                            int side = (k & 1) == 0 ? 1 : -1;
                            float lat = pl.HalfWidth + 0.92f + (float)rng.NextDouble() * 3.10f;
                            Vector3 lp = Vector3.Lerp(a, b, t) + right * (side * lat);
                            bool outerBand = lat > pl.HalfWidth + 1.95f;
                            float reqFoot = outerBand ? 0.80f : 0.60f;
                            if (IsGrassSpotBlocked(lp.x, lp.z, reqFoot, true, out _, out _, out _)) continue;

                            string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                            bool ok = hasSculptedGrass
                                ? TryAddGroundedSculpted(biome, outerBand ? 1 : 2, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1.00f)
                                : TryAddGroundedNativeGrass(biome, false, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 1f);
                            if (!ok) continue;
                            segGrassPlaced++;
                            pGrass++;
                            if (hasSculptedGrass) sculptedPlaced++;
                            else nativePlaced++;
                        }

                        int segFlowCap = Math.Max(1, Mathf.CeilToInt(TargetPathsideRibbonFlowers * (segLen / totalPathLen) * 1.15f));
                        int segFlowPlaced = 0;
                        for (int k = 0; k < segFlowCap * 5 && segFlowPlaced < segFlowCap && pFlow < TargetPathsideRibbonFlowers; k++)
                        {
                            float t = (float)rng.NextDouble();
                            int side = (k & 1) == 0 ? 1 : -1;
                            float lat = pl.HalfWidth + 0.90f + (float)rng.NextDouble() * 2.15f;
                            Vector3 lp = Vector3.Lerp(a, b, t) + right * (side * lat);
                            if (IsGrassSpotBlocked(lp.x, lp.z, 0.60f, true, out _, out _, out _)) continue;

                            string biome = SectorToBiomeKey(ResolveBiomeSector(lp));
                            if (!TryAddGroundedFlower(biome, lp.x, lp.z, (float)(rng.NextDouble() * 360.0), 0.98f)) continue;
                            segFlowPlaced++;
                            pFlow++;
                            flowerPlaced++;
                        }
                    }
                }
            }

            // ---- Pass E: Native SR2 Roadside & Trackside Pebbles (decoFieldsRock06) 5-point grounded ----
            if (_pebbleStyleIdx >= 0)
            {
                var st = _instStyles[_pebbleStyleIdx];
                int pathPeb = 0;
                for (int p = 0; p < _paths.Count && pathPeb < TargetPathPebbles; p++)
                {
                    var pl = _paths[p];
                    var pts = pl.Points;
                    for (int i = 0; i + 1 < pts.Count && pathPeb < TargetPathPebbles; i++)
                    {
                        Vector3 a = pts[i], b = pts[i + 1];
                        Vector3 seg = b - a; seg.y = 0f;
                        float segLen = seg.magnitude;
                        if (segLen < 0.5f) continue;
                        Vector3 fwd = seg / segLen;
                        Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

                        int segCap = Math.Max(1, Mathf.CeilToInt(TargetPathPebbles * (segLen / totalPathLen) * 1.12f));
                        int segDone = 0;
                        for (int k = 0; k < segCap * 3 && segDone < segCap && pathPeb < TargetPathPebbles; k++)
                        {
                            float t = (float)rng.NextDouble();
                            int side = (k & 1) == 0 ? 1 : -1;
                            float lat = pl.HalfWidth + 0.45f + (float)rng.NextDouble() * 1.50f;
                            Vector3 lp = Vector3.Lerp(a, b, t) + right * (side * lat);
                            if (IsInsideClearCircle(lp.x, lp.z, 0f)) continue;
                            if (MinDistToPathCenter(lp.x, lp.z, out float hwP) < hwP + 0.35f) continue;
                            if (MinDistToTrackCenter(lp.x, lp.z) < trackHw + 1.25f) continue;

                            float sc = Mathf.Lerp(st.ScaleMin, st.ScaleMax, (float)rng.NextDouble());
                            if (!TryAddGroundedPebble(lp.x, lp.z, (float)(rng.NextDouble() * 360.0), sc)) continue;
                            segDone++;
                            pathPeb++;
                            pebblePlaced++;
                        }
                    }
                }

                float totalTrackLenP = 0f;
                for (int i = 0; i < trackN; i++)
                {
                    Vector3 s = trackWorldPts[(i + 1) % trackN] - trackWorldPts[i];
                    s.y = 0f;
                    totalTrackLenP += s.magnitude;
                }
                if (totalTrackLenP < 10f) totalTrackLenP = 1070f;

                int trackPeb = 0;
                for (int i = 0; i < trackN && trackPeb < TargetTrackPebbles; i++)
                {
                    Vector3 a = trackWorldPts[i] - origin;
                    Vector3 b = trackWorldPts[(i + 1) % trackN] - origin;
                    Vector3 seg = b - a; seg.y = 0f;
                    float segLen = seg.magnitude;
                    if (segLen < 0.5f) continue;
                    Vector3 fwd = seg / segLen;
                    Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);

                    int segCap = Math.Max(1, Mathf.CeilToInt(TargetTrackPebbles * (segLen / totalTrackLenP) * 1.12f));
                    int segDone = 0;
                    for (int k = 0; k < segCap * 3 && segDone < segCap && trackPeb < TargetTrackPebbles; k++)
                    {
                        float t = (float)rng.NextDouble();
                        int side = (k & 1) == 0 ? 1 : -1;
                        float lat = trackHw + 1.25f + (float)rng.NextDouble() * 2.45f;
                        Vector3 lp = Vector3.Lerp(a, b, t) + right * (side * lat);
                        if (IsInsideClearCircle(lp.x, lp.z, 0f)) continue;
                        if (MinDistToTrackCenter(lp.x, lp.z) < trackHw + 1.25f) continue;
                        if (MinDistToPathCenter(lp.x, lp.z, out float hwP) < hwP + 0.50f) continue;
                        if (_trackGrid != null && _trackGrid.ContainsOrNear(lp.x, lp.z, 0.25f)) continue;
                        if (_curbGrid != null && _curbGrid.ContainsOrNear(lp.x, lp.z, 0.18f)) continue;

                        float sc = Mathf.Lerp(st.ScaleMin, st.ScaleMax * 1.10f, (float)rng.NextDouble());
                        if (!TryAddGroundedPebble(lp.x, lp.z, (float)(rng.NextDouble() * 360.0), sc)) continue;
                        segDone++;
                        trackPeb++;
                        pebblePlaced++;
                    }
                }
            }

            // Pack per-chunk matrix & per-instance color lists into <=1023 GPU-instanced batches with distance LOD tiering
            const int MaxPerBatch = 1023;
            for (int cIdx = 0; cIdx < ChunkCount; cIdx++)
            {
                var ch = _chunks[cIdx];
                foreach (var kv in chunkMatrices[cIdx])
                {
                    var style = _instStyles[kv.Key];
                    var list = kv.Value;
                    chunkColors[cIdx].TryGetValue(kv.Key, out var colList);
                    bool hasPerInstCol = style.UseColorProp && _decoUseColorMpb && _decoColorPropId != 0
                        && colList != null && colList.Count == list.Count;

                    int total = list.Count;
                    int offset = 0;
                    while (offset < total)
                    {
                        int n = Math.Min(MaxPerBatch, total - offset);
                        var arr = new Il2CppStructArray<Matrix4x4>(n);
                        for (int j = 0; j < n; j++) arr[j] = list[offset + j];

                        MaterialPropertyBlock mpb = null;
                        if (hasPerInstCol)
                        {
                            mpb = new MaterialPropertyBlock();
                            var cArr = new Il2CppStructArray<Vector4>(n);
                            for (int j = 0; j < n; j++) cArr[j] = colList[offset + j];
                            mpb.SetVectorArray(_decoColorPropId, cArr);
                        }
                        else if (style.UseColorProp)
                        {
                            mpb = GetOnesMpb(n);
                        }

                        ch.InstancedBatches.Add(new InstancedBatch
                        {
                            Mesh = style.Mesh,
                            Mat = style.Mat,
                            Matrices = arr,
                            Count = n,
                            Props = mpb,
                            MaxDistSq = style.MaxDistSq,
                        });
                        ch.GrassInstanceCount += n;
                        ch.GrassBatchCount++;
                        GrassInstancedBatchCount++;
                        _hasInstancedBatches = true;
                        offset += n;
                    }
                }
            }

            SculptedGrassPatches = sculptedPlaced;
            NativeGrassPatches = nativePlaced;
            TotalGrassPatches = sculptedPlaced + nativePlaced;
            BiomeGrassPatches = biomePlaced;
            HillsideGrassPatches = hillPlaced;
            TotalFlowerPatches = flowerPlaced;
            TotalPebblePatches = pebblePlaced;
        }

        // ------------------------------------------------------------------ fallback sculpted 3D curved grass (only if native SR2 grass shader unavailable)

        static void BuildFallbackSculptedGrass(SurfaceTriPool meadowPool, SurfaceTriPool biomePool, SurfaceTriPool hillPool,
            float radius, float cellSize)
        {
            if (_meadowFallbackDoubleMesh == null)
                _meadowFallbackDoubleMesh = BuildMeadowPatchMesh("ClassicMeadow_Fallback", 24, 0.56f, 0.38f, 0.84f, 0.032f, 0.048f, 0.06f, 141999, true);

            var grassMat = BuildFallbackFoliageMat("IslandGrassFallback",
                new Color(0.20f, 0.48f, 0.18f, 1f), new Color(0.46f, 0.78f, 0.28f, 1f));
            if (grassMat == null || _meadowFallbackDoubleMesh == null) return;

            var chunkLists = new List<Matrix4x4>[ChunkCount];
            for (int i = 0; i < ChunkCount; i++) chunkLists[i] = new List<Matrix4x4>(400);

            var rng = new System.Random(140999);
            float trackHw = Mathf.Max(4.8f, ClassicIsland.QuicksilverTrackWidth * 0.5f);
            int placed = 0;

            void PopulatePool(SurfaceTriPool pool, int target)
            {
                if (pool == null || !pool.IsValid) return;
                int done = 0;
                for (int attempt = 0; attempt < target * 3 && done < target; attempt++)
                {
                    Vector3 lp = pool.Sample(rng, out Vector3 nrm);
                    if (lp.y < 1.30f || nrm.y < 0.64f) continue;
                    if (IsInsideGrassClearCircle(lp.x, lp.z, 0.30f)) continue;
                    if (IsBlockedSurfaceForPatch(lp.x, lp.z, 0.75f, 0.75f, 0.85f, 0.65f, 0.85f)) continue;
                    if (MinDistToPathCenter(lp.x, lp.z, out float hw) < hw + 0.85f) continue;
                    if (MinDistToTrackCenter(lp.x, lp.z) < trackHw + 1.40f) continue;

                    if (!TryRaycastTerrain(lp.x, lp.z, out var hit, out var hitNrm)) continue;
                    float slopeSin = Mathf.Sqrt(Mathf.Max(0f, 1f - hitNrm.y * hitNrm.y));
                    Vector3 patchUp = Vector3.Slerp(Vector3.up, hitNrm, 0.78f).normalized;
                    float sink = 0.05f + slopeSin * 0.08f;
                    float sc = 0.96f + (float)rng.NextDouble() * 0.36f;
                    Quaternion rot = Quaternion.FromToRotation(Vector3.up, patchUp) * Quaternion.Euler(0f, (float)(rng.NextDouble() * 360.0), 0f);
                    Matrix4x4 mtx = Matrix4x4.TRS(new Vector3(hit.x, hit.y - sink, hit.z), rot, new Vector3(sc, sc * 1.05f, sc));
                    chunkLists[ChunkIndexForLocal(lp.x, lp.z, radius, cellSize)].Add(mtx);
                    done++;
                    placed++;
                }
            }

            PopulatePool(meadowPool, (FallbackSculptedTufts * 65) / 100);
            PopulatePool(biomePool, (FallbackSculptedTufts * 12) / 100);
            PopulatePool(hillPool, (FallbackSculptedTufts * 23) / 100);

            const int MaxPerBatch = 1023;
            for (int cIdx = 0; cIdx < ChunkCount; cIdx++)
            {
                var list = chunkLists[cIdx];
                if (list.Count == 0) continue;
                var ch = _chunks[cIdx];
                int offset = 0;
                while (offset < list.Count)
                {
                    int n = Math.Min(MaxPerBatch, list.Count - offset);
                    var arr = new Il2CppStructArray<Matrix4x4>(n);
                    for (int j = 0; j < n; j++) arr[j] = list[offset + j];
                    ch.InstancedBatches.Add(new InstancedBatch
                    {
                        Mesh = _meadowFallbackDoubleMesh,
                        Mat = grassMat,
                        Matrices = arr,
                        Count = n,
                        Props = null,
                        MaxDistSq = LodTier0DistSq,
                    });
                    ch.GrassInstanceCount += n;
                    ch.GrassBatchCount++;
                    GrassInstancedBatchCount++;
                    _hasInstancedBatches = true;
                    offset += n;
                }
            }

            SculptedGrassPatches = placed;
            TotalGrassPatches = placed;
            _grassSourceNote = "fallbackSculpted24bInst";
        }

        static Material BuildFallbackFoliageMat(string key, Color rootCol, Color tipCol)
        {
            if (_fallbackMatCache.TryGetValue(key, out var cached) && cached != null && IsHealthyMaterial(cached))
                return cached;

            // Opaque GPU-instanced DefaultHDMaterial (unstripped variant, paired with double-sided tapered 3D blade mesh -> 0 alpha-clip / 0 magenta!)
            var m = Mat.Clone(key, "DefaultHDMaterial", "Newbuck", "WaterShipInBottle_Opaque");
            if (m == null) m = Mat.CloneByShader(key, "HDRP/Lit");
            if (m == null) return null;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            try { m.enableInstancing = true; } catch { }

            var tex = Gfx.Generated(key + "_tex", 64, 64, (x, y) =>
            {
                float u = (x + 0.5f) / 64f, v = (y + 0.5f) / 64f;
                float edge = Mathf.Abs(u - 0.5f) * 2f;
                float midrib = Mathf.Exp(-edge * edge * 12f) * 0.06f;
                Color c = Color.Lerp(rootCol, tipCol, Mathf.Pow(v, 0.70f));
                return new Color(Mathf.Clamp01(c.r + midrib), Mathf.Clamp01(c.g + midrib), Mathf.Clamp01(c.b + midrib * 0.5f), 1f);
            }, false);
            tex.wrapMode = TextureWrapMode.Clamp;

            m.Tx("_BaseColorMap", tex);
            m.Col("_BaseColor", Color.white);
            m.Kw("_MASKMAP", false);
            if (m.HasProperty("_MaskMap")) m.SetTexture("_MaskMap", null);
            m.Flt("_Metallic", 0f); m.Flt("_MetallicRemapMin", 0f); m.Flt("_MetallicRemapMax", 0f);
            m.Flt("_Smoothness", 0.08f); m.Flt("_SmoothnessRemapMin", 0.08f); m.Flt("_SmoothnessRemapMax", 0.08f);
            m.Flt("_ReceivesSSR", 0f); m.Kw("_DISABLE_SSR", true);
            m.Flt("_SurfaceType", 0f); m.Flt("_AlphaCutoffEnable", 0f); m.Kw("_ALPHATEST_ON", false);
            m.Flt("_DoubleSidedEnable", 0f); m.Kw("_DOUBLESIDED_ON", false); m.Flt("_CullMode", 2f);
            m.renderQueue = 2225;
            m.Col("_EmissiveColor", Color.black); m.Col("_EmissiveColorLDR", Color.black);
            Visuals.Mats[key] = m;
            Mat.Track(m);
            _fallbackMatCache[key] = m;
            return m;
        }

        // ------------------------------------------------------------------ geometry & noise math

        static float MeadowNoise(float x, float z)
        {
            int xi = Mathf.FloorToInt(x), zi = Mathf.FloorToInt(z);
            float fx = x - xi, fz = z - zi;
            fx = fx * fx * (3f - 2f * fx);
            fz = fz * fz * (3f - 2f * fz);
            float a = Hash2(xi, zi), b = Hash2(xi + 1, zi), c = Hash2(xi, zi + 1), d = Hash2(xi + 1, zi + 1);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
        }

        static float Hash2(int x, int z)
        {
            unchecked
            {
                int h = x * 374761393 + z * 668265263 + 140991;
                h = (h ^ (h >> 13)) * 1274126177;
                return ((h ^ (h >> 16)) & 0xffff) / 65535f;
            }
        }

        static bool PointInTri2D(float px, float pz, float ax, float az, float bx, float bz, float cx, float cz)
        {
            float v0x = cx - ax, v0z = cz - az;
            float v1x = bx - ax, v1z = bz - az;
            float v2x = px - ax, v2z = pz - az;
            float dot00 = v0x * v0x + v0z * v0z;
            float dot01 = v0x * v1x + v0z * v1z;
            float dot02 = v0x * v2x + v0z * v2z;
            float dot11 = v1x * v1x + v1z * v1z;
            float dot12 = v1x * v2x + v1z * v2z;
            float denom = dot00 * dot11 - dot01 * dot01;
            if (Mathf.Abs(denom) < 1e-8f) return false;
            float inv = 1f / denom;
            float u = (dot11 * dot02 - dot01 * dot12) * inv;
            float v = (dot00 * dot12 - dot01 * dot02) * inv;
            return u >= -0.001f && v >= -0.001f && (u + v) <= 1.001f;
        }

        static float DistSqSeg2D(float px, float pz, float ax, float az, float bx, float bz)
        {
            float abx = bx - ax, abz = bz - az;
            float len2 = abx * abx + abz * abz;
            float t = len2 > 1e-6f ? Mathf.Clamp01(((px - ax) * abx + (pz - az) * abz) / len2) : 0f;
            float qx = ax + abx * t;
            float qz = az + abz * t;
            float dx = px - qx, dz = pz - qz;
            return dx * dx + dz * dz;
        }

        // ------------------------------------------------------------------ diagnostic dump

        static void DumpDiagReport()
        {
            try
            {
                var sb = new StringBuilder(4096);
                sb.AppendLine($"ClassicIslandFoliage Report (build={_lastBuildMs:F1}ms, near={NearLoadDist:F0}/{NearUnloadDist:F0}m, mid={MidLoadDist:F0}/{MidUnloadDist:F0}m)");
                sb.AppendLine("Summary: " + DiagSummary());
                sb.AppendLine($"Paths: {_paths.Count}, PathBorders: {_roadsideAnchors.Count}, Scatter: {_scatterAnchors.Count}, Cliffs: {_cliffAnchors.Count}, MapNodes: {_mapNodeLocals.Count}, Arches: {_archLocals.Count}, Wayposts: {_waypostLocals.Count}");
                sb.AppendLine($"Dressing: road={RoadsideCount}, track={TracksideCount}, biomeFlora={BiomeFloraCount}, rocksTracked={_placedRocks.Count}, grassTotal={TotalGrassPatches} (sculpted={SculptedGrassPatches}, native={NativeGrassPatches}, biome={BiomeGrassPatches}, hillside={HillsideGrassPatches}, downgraded={_grassDowngradedCount}, slopeRej={_grassSlopeRejectedCount}), propSlopeRej={_propSlopeRejectedCount}, flowers={TotalFlowerPatches}, pebbles={TotalPebblePatches}");
                sb.AppendLine($"SurfaceExclusionGrids: path={_pathGrid != null} stone={_stoneGrid != null} sand={_sandGrid != null} track={_trackGrid != null} curb={_curbGrid != null}");
                sb.AppendLine($"SceneTemplates: hero={(_heroTreeTpl != null ? _heroTreeTpl.Source : "none")} canopy={_sceneCanopyTrees.Count} bonsai={_sceneBonsaiTrees.Count} bushes={_sceneBushes.Count} rocks={_sceneRocks.Count} lamps={_sceneLamps.Count}");
                sb.AppendLine($"InstancedStyles ({_instStyles.Count}):");
                foreach (var st in _instStyles)
                    sb.AppendLine($"  - {st.Key}: src={st.SourceTag} footR={st.FootprintRadius:F2} lod={Mathf.Sqrt(st.MaxDistSq):F0}m minY={st.MeshMinY:F2} mat={(st.Mat != null ? st.Mat.name : "null")} inst={(st.Mat != null && st.Mat.enableInstancing)}");
                sb.AppendLine($"Accepted Templates ({_templates.Count}):");
                foreach (var kv in _templates.OrderBy(k => k.Key))
                {
                    var t = kv.Value;
                    sb.AppendLine($"  + {t.Key} [{t.Source}] minY={t.LocalMinY:F2} collarY={t.TrunkCollarY:F2} h={t.LocalHeight:F2} r={t.FootprintRadius:F2} cols={t.SolidColliderCount}({t.ColliderNote ?? "none"}) mats=[{t.MatSummary}]");
                }
                if (_rejectedTemplates.Count > 0)
                    sb.AppendLine($"Rejected Templates ({_rejectedTemplates.Count}): {string.Join(", ", _rejectedTemplates.OrderBy(x => x))}");
                File.WriteAllText(Path.Combine(Diag.Dir, "islandfoliage.txt"), sb.ToString());
            }
            catch { }
        }
    }
}
