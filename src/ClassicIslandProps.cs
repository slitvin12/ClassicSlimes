using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// Builds Classic Island's HDRP/Lit, HDRP/Unlit, and native SR2 Paintlight/Triplanar surface materials,
    /// sculpted 3D stone curbs and landmarks (monoliths, ruin arches, wayposts, crystal spires, Quicksilver gates),
    /// sanitized native SR2 cliff rocks, and delegates wild SR1 food groves to <see cref="ClassicIslandGroves"/>.
    /// </summary>
    public static class ClassicIslandProps
    {
        public static List<ClassicIslandGroves.FoodGrove> FoodGroves => ClassicIslandGroves.Groves;
        public static int PropCount { get; private set; }
        public static int ArchCount { get; private set; }
        public static int WaypostCount { get; private set; }
        public static int CurbCount { get; private set; }
        public static int CliffCount { get; private set; }
        public static int FloraCount { get; private set; }
        public static int GateCount { get; private set; }
        public static int FoodGroveCount => ClassicIslandGroves.GroveCount;

        sealed class SurfaceBinding
        {
            public string Key;
            public Material Mat;
            public Texture Albedo;
            public Texture Normal;
            public string Source = "uninitialized";
            public float TileScale = 1f;
            public float Smoothness;
            public float Metallic;
        }

        static readonly Dictionary<string, SurfaceBinding> _surfaces = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Material> _surfaceMatPool = new(StringComparer.OrdinalIgnoreCase);
        static Material _terrainMat, _portalStoneMat, _ruinStoneMat, _curbStoneMat, _portalVortexMat;
        static Material _qsGateMat, _qsGateEnergyMat, _qsGateSparkMat;
        static Material _crystalRadMat, _crystalMosaicMat, _crystalGlitchMat, _crystalRockBaseMat, _planterSoilMat;
        static GameObject _templateHolder;
        internal static readonly List<(Vector2 pos, float rad)> PlacedLandmarkFootprints = new();
        static readonly Dictionary<string, GameObject> _sanitizedTemplates = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, float> _templateMinY = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, float> _templateCollarY = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, float> _templateHeight = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, float> _templateFootRadius = new(StringComparer.OrdinalIgnoreCase);

        internal static Material PortalVortexMat => _portalVortexMat;
        static MelonLogger.Instance Log => ClassicSlimesMod.Log;

        public static void Register()
        {
            ClassicIslandGroves.Register();
        }

        public static void Clear()
        {
            ClassicIslandGroves.Clear();
            PlacedLandmarkFootprints.Clear();
            PropCount = 0;
            ArchCount = 0;
            WaypostCount = 0;
            CurbCount = 0;
            CliffCount = 0;
            FloraCount = 0;
            GateCount = 0;
        }

        // ------------------------------------------------------------------ HDRP materials

        static bool IsShaderHealthy(Shader sh) =>
            sh != null && sh.isSupported && !string.IsNullOrEmpty(sh.name)
            && sh.name.IndexOf("Error", StringComparison.OrdinalIgnoreCase) < 0
            && !sh.name.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase);

        static void ConfigureOpaqueHdrpLit(Material m)
        {
            if (m == null) return;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            m.Flt("_SurfaceType", 0f);
            m.Flt("_AlphaCutoffEnable", 0f);
            m.Kw("_ALPHATEST_ON", false);
            m.Kw("_SURFACE_TYPE_TRANSPARENT", false);
            m.Flt("_CullMode", 2f);
            m.Flt("_DoubleSidedEnable", 0f);
            m.Kw("_DOUBLESIDED_ON", false);
            m.Flt("_ZWrite", 1f);
            m.renderQueue = 2225;
        }

        static Material CloneOpaqueHdrpLit(string key)
        {
            string poolKey = key + "|HDRP/Lit";
            if (_surfaceMatPool.TryGetValue(poolKey, out var pooled) && pooled != null
                && IsShaderHealthy(pooled.shader) && string.Equals(pooled.shader.name, "HDRP/Lit", StringComparison.Ordinal))
            {
                ConfigureOpaqueHdrpLit(pooled);
                Visuals.Mats[key] = pooled;
                return pooled;
            }

            var m = Mat.Clone(key, "DefaultHDMaterial", "Newbuck", "WaterShipInBottle_Opaque", "rope");
            if (m == null) m = Mat.CloneByShader(key, "HDRP/Lit");
            if (m == null) return null;
            ConfigureOpaqueHdrpLit(m);
            _surfaceMatPool[poolKey] = m;
            Visuals.Mats[key] = m;
            return Mat.Track(m);
        }

        static void ApplyScalarPbr(Material m, Texture alb, Texture nrm, float metallic, float smoothness, Color baseColor, float normalScale, Vector2 tileScale)
        {
            if (m == null) return;
            m.Col("_BaseColor", baseColor);
            if (alb != null)
            {
                m.Tx("_BaseColorMap", alb);
                if (m.HasProperty("_BaseColorMap")) m.SetTextureScale("_BaseColorMap", tileScale);
            }
            if (nrm != null)
            {
                m.Tx("_NormalMap", nrm);
                if (m.HasProperty("_NormalMap")) m.SetTextureScale("_NormalMap", tileScale);
                m.Flt("_NormalScale", normalScale);
                m.Kw("_NORMALMAP", true);
                m.Kw("_NORMALMAP_TANGENT_SPACE", true);
            }
            else
            {
                m.Kw("_NORMALMAP", false);
                if (m.HasProperty("_NormalMap")) m.SetTexture("_NormalMap", null);
            }

            // SR2's stripped HDRP/Lit ignores _MASKMAP, so force _MASKMAP off and drive scalar PBR directly
            m.Kw("_MASKMAP", false);
            if (m.HasProperty("_MaskMap")) m.SetTexture("_MaskMap", null);
            m.Flt("_Metallic", metallic);
            m.Flt("_MetallicRemapMin", metallic);
            m.Flt("_MetallicRemapMax", metallic);
            m.Flt("_Smoothness", smoothness);
            m.Flt("_SmoothnessRemapMin", smoothness);
            m.Flt("_SmoothnessRemapMax", smoothness);
            m.Flt("_CoatMask", 0f);
            m.Flt("_ReceivesSSR", smoothness > 0.45f ? 1f : 0f);
            m.Kw("_DISABLE_SSR", smoothness <= 0.45f);
            m.Col("_EmissiveColor", Color.black);
            m.Col("_EmissiveColorLDR", Color.black);
            m.Col("_EmissionColor", Color.black);
        }

        static void ApplyPbrMaps(Material m, string albedoName, string normalName, float metallic, float smoothness, Color baseColor, bool repeat, float normalScale = 1.0f)
        {
            if (m == null) return;
            var alb = Res.Tex(albedoName, false, repeat);
            var nrm = Res.Tex(normalName, true, repeat);
            ApplyScalarPbr(m, alb, nrm, metallic, smoothness, baseColor, normalScale, Vector2.one);
        }

        // ------------------------------------------------------------------ native SR2 Paintlight/Triplanar + StaticUV texture harvesting

        static Texture2D HarvestNativeTex(string[] matNames, string[] matTexProps, string[] directTexNames, out string sourceTag)
        {
            sourceTag = "embedded";
            if (matNames != null && matTexProps != null)
            {
                foreach (var mn in matNames)
                {
                    var srcMat = Mat.Find(mn);
                    if (srcMat == null) continue;
                    foreach (var prop in matTexProps)
                    {
                        if (!srcMat.HasProperty(prop)) continue;
                        var rawTex = srcMat.GetTexture(prop);
                        var tx = rawTex != null ? rawTex.TryCast<Texture2D>() : null;
                        if (U.Alive(tx) && tx.width >= 256 && tx.wrapMode == TextureWrapMode.Repeat)
                        {
                            sourceTag = $"native-Mat:{mn}.{prop}";
                            return tx;
                        }
                    }
                }
            }
            if (directTexNames != null)
            {
                var all = Resources.FindObjectsOfTypeAll<Texture2D>();
                foreach (var want in directTexNames)
                {
                    foreach (var tx in all)
                    {
                        if (!U.Alive(tx) || tx.width < 256 || tx.wrapMode != TextureWrapMode.Repeat) continue;
                        if (!string.Equals(tx.name, want, StringComparison.OrdinalIgnoreCase)) continue;
                        sourceTag = $"native-Tex:{tx.name}";
                        return tx;
                    }
                }
            }
            return null;
        }

        static Material TryCloneNativeTriplanar(string key, float seaY, float topCoverage, float rampLowOfs, float rampHighOfs,
            float topTexScale, float baseNrmScale, out string sourceTag, params string[] templateNames)
        {
            sourceTag = null;
            foreach (var tpl in templateNames)
            {
                var src = Mat.Find(tpl);
                if (src == null || !IsShaderHealthy(src.shader)) continue;

                string shName = src.shader.name;
                string poolKey = "IslandSurf_" + key + "|" + shName;
                Material m;
                if (_surfaceMatPool.TryGetValue(poolKey, out var pooled) && pooled != null
                    && IsShaderHealthy(pooled.shader) && string.Equals(pooled.shader.name, shName, StringComparison.Ordinal))
                {
                    m = pooled;
                    try
                    {
                        m.CopyPropertiesFromMaterial(src);
                        var srcKw = src.shaderKeywords;
                        if (srcKw != null) m.shaderKeywords = srcKw;
                    }
                    catch { }
                }
                else
                {
                    m = new Material(src)
                    {
                        name = "ClassicSlimes_IslandSurf_" + key,
                        hideFlags = HideFlags.DontUnloadUnusedAsset,
                    };
                    _surfaceMatPool[poolKey] = m;
                    Mat.Track(m);
                }

                // Force vertex-color masking OFF (our sculpted meshes use uniform surface partitions, no SR2 vertex-paint mask)
                m.Kw("_ENABLEVERTEXCOLORMASKING_ON", false);
                m.Flt("_EnableVertexColorMasking", 0f);
                m.Flt("_TopCoverage", topCoverage);
                m.Flt("_RampLowerStop", seaY + rampLowOfs);
                m.Flt("_RampUpperStop", seaY + rampHighOfs);
                if (topTexScale > 0f && m.HasProperty("_TopTexture"))
                    m.SetTextureScale("_TopTexture", new Vector2(topTexScale, topTexScale));
                if (baseNrmScale > 0f && m.HasProperty("_BaseNormal"))
                    m.SetTextureScale("_BaseNormal", new Vector2(baseNrmScale, baseNrmScale));
                // Force opaque non-clipped rendering so beaches/cliffs/ruins never punch alpha-clip holes
                m.Kw("_ALPHATEST_ON", false);
                m.Flt("_AlphaCutoffEnable", 0f);
                m.Flt("_SurfaceType", 0f);
                m.Flt("_CullMode", 2f);
                m.Flt("_ZWrite", 1f);
                m.renderQueue = 2225;
                Visuals.Mats["IslandSurf_" + key] = m;
                sourceTag = "native-Triplanar:" + tpl;
                return m;
            }
            return null;
        }

        static Texture PickFirstMatTex(Material m, params string[] props)
        {
            if (m == null) return null;
            foreach (var p in props)
            {
                if (!m.HasProperty(p)) continue;
                var t = m.GetTexture(p);
                if (t != null) return t;
            }
            return null;
        }

        /// <summary>
        /// Harvests authentic native SR2 Paintlight/Triplanar &amp; StaticUV materials/textures from loaded
        /// zoneConservatory/zoneFields assets for Classic Island's 6 partitioned tiled surface meshes.
        /// Rebuilt on every Conservatory reload so scene-local textures stay live and height ramps match seaY (-7.0).
        /// </summary>
        public static void RefreshNativeTextures(float seaY = -7.0f)
        {
            _surfaces.Clear();

            // 1. GRASS — Strategy A: native SR2 triplanar Conservatory hills (auto rock/grass slope blend, 0 UV seams!)
            //    Fallback Strategy B: opaque HDRP/Lit harvesting envFieldsGrass01 + envRockWall01_NRM
            BindTriplanarOrHarvest("grass", seaY,
                triplanarTemplates: new[] { "envFieldsareaHills_Green", "envFieldsareaHills_Rainbow", "envFieldsareaHills_Green_DirtDetail" },
                topCoverage: 2.0f, rampLowOfs: 1f, rampHighOfs: 38f, topTexScale: 0.18f, baseNrmScale: 0.05f,
                albMats: new[] { "envFieldsareaHills_Green", "envFieldsareaHills_Rainbow", "envFieldsareaHills_Green_DirtDetail" },
                albProps: new[] { "_TopTexture", "_TopDetailTexture" },
                albDirect: new[] { "envFieldsGrass01", "envFieldsGrass02" },
                nrmMats: new[] { "envFieldsareaHills_Green", "envFieldsareaHills_DarkRock" },
                nrmProps: new[] { "_BaseNormal", "_Normal" },
                nrmDirect: new[] { "envRockWall01_NRM" },
                fallbackAlb: "island_grass_tile_albedo", fallbackNrm: "island_grass_tile_normal",
                tint: new Color(0.92f, 0.95f, 0.90f, 1f), metallic: 0f, smoothness: 0.07f, normalScale: 0.45f, tileScale: 1.0f);

            // 2. CLIFF — Strategy A: native SR2 triplanar striated dark cliff rock / cave wall
            //    Fallback Strategy B: opaque HDRP/Lit harvesting envFieldsStone01/mtnRock01/objRockLayeredReef01 + envRockWall01_NRM
            BindTriplanarOrHarvest("cliff", seaY,
                triplanarTemplates: new[] { "envFieldsareaHills_DarkRock", "envCavesWalls01", "envFieldsCliff01", "envMagma_DarkRock" },
                topCoverage: 0.20f, rampLowOfs: 0f, rampHighOfs: 44f, topTexScale: 0f, baseNrmScale: 0.08f,
                albMats: new[] { "envFieldsareaHills_DarkRock", "objMtnRockFields01", "objRockLayeredReef01", "envCavesWalls01" },
                albProps: new[] { "_BaseTexture", "_SideOverlayTexture" },
                albDirect: new[] { "envFieldsStone01", "mtnRock01", "objRockLayeredReef01", "envCavesWalls02", "envSeaTop03" },
                nrmMats: new[] { "envFieldsareaHills_DarkRock", "objMtnRockFields01", "envCavesWalls01", "envFieldsareaHills_Green" },
                nrmProps: new[] { "_BaseNormal", "_Normal" },
                nrmDirect: new[] { "envRockWall01_NRM", "nrm_mtnRock01", "objRockLayered01_NRM", "envCavesWalls01_nrm" },
                fallbackAlb: "island_cliff_tile_albedo", fallbackNrm: "island_cliff_tile_normal",
                tint: new Color(0.88f, 0.86f, 0.84f, 1f), metallic: 0f, smoothness: 0.12f, normalScale: 1.20f, tileScale: 0.85f);

            // 3. SAND — Strategy B: opaque HDRP/Lit harvesting native envSand01B + envRockWall01_NRM (0 AlphaClip hole risk!)
            BindHarvestedHdrpSurface("sand",
                albMats: new[] { "envReefSand01", "envReefSand01_transition", "envFieldsCliff01" },
                albProps: new[] { "_TopTexture", "_TopDetailTexture" },
                albDirect: new[] { "envSand01B", "envSand01C" },
                nrmMats: new[] { "envFieldsareaHills_Green", "envFieldsareaHills_DarkRock" },
                nrmProps: new[] { "_BaseNormal", "_Normal" },
                nrmDirect: new[] { "envRockWall01_NRM" },
                fallbackAlb: "island_sand_tile_albedo", fallbackNrm: "island_sand_tile_normal",
                tint: new Color(0.96f, 0.92f, 0.84f, 1f), metallic: 0f, smoothness: 0.10f, normalScale: 0.35f, tileScale: 1.0f);

            // 4. STONE — Warm weathered outdoor temple flagstones (2K seamless island_cobble_tile on matte HDRP/Lit;
            //    NEVER Viktor's indoor pink lab grid envTechLabFloorBrick01 or white-grout objGreenhouseBlocks!).
            //    Falls back to native triplanar envLabyrinthWallFlat01_ruins if embedded cobble maps are absent.
            BindOutdoorStoneSurface(seaY);

            // 5. PATH — Strategy A: native SR2 triplanar Conservatory/Fields packed-earth dirt trail (envFieldsareaHills_Dirt)
            //    Fallback Strategy B: opaque HDRP/Lit harvesting envFieldsDirt01/02 + envRockWall01_NRM
            BindTriplanarOrHarvest("path", seaY,
                triplanarTemplates: new[] { "envFieldsareaHills_Dirt", "envFieldsareaHills_Green_DirtDetail" },
                topCoverage: 2.0f, rampLowOfs: 1f, rampHighOfs: 38f, topTexScale: 0.22f, baseNrmScale: 0.06f,
                albMats: new[] { "envFieldsareaHills_Dirt", "envCavesWalls01" },
                albProps: new[] { "_TopTexture", "_TopDetailTexture" },
                albDirect: new[] { "envFieldsDirt01", "envFieldsDirt02", "envSand01B" },
                nrmMats: new[] { "envFieldsareaHills_Dirt", "envFieldsareaHills_Green" },
                nrmProps: new[] { "_BaseNormal", "_Normal" },
                nrmDirect: new[] { "envRockWall01_NRM" },
                fallbackAlb: "island_path_tile_albedo", fallbackNrm: "island_path_tile_normal",
                tint: new Color(0.94f, 0.90f, 0.84f, 1f), metallic: 0f, smoothness: 0.09f, normalScale: 0.75f, tileScale: 1.0f);

            // 6. TRACK — crisp 2K embedded metallic slate + cyan edge trim (native rock fallback if missing)
            BindEmbeddedPreferredSurface("track", "island_track_albedo", "island_track_normal",
                fallbackMats: new[] { "envCavesWalls01", "envMagma_DarkRock" },
                fallbackProps: new[] { "_BaseTexture" },
                fallbackDirect: new[] { "envCavesWalls02", "envSeaTop03" },
                tint: new Color(0.94f, 0.96f, 1.00f, 1f), metallic: 0.12f, smoothness: 0.26f, normalScale: 1.15f, tileScale: 1.0f);

            // 7. BIOME — Strategy A: native SR2 triplanar mossy cavern rock (envCavesWalls01 / envFieldsareaHills_DarkRock)
            //    with _TopTexture = envFieldsGrass01 at 0.55 coverage so Rad Crater & Glitch Gorge blend organically
            //    into surrounding Conservatory hills! Fallback: embedded 2K organic mossy basalt island_biome_tile_*.
            BindBiomeMossyRockSurface(seaY);

            int nativeHits = _surfaces.Values.Count(b => b.Source.StartsWith("native-", StringComparison.Ordinal));
            Log.Msg($"[island] native surface harvest (seaY={seaY:F1}): nativeBound={nativeHits}/{_surfaces.Count} ["
                + string.Join(", ", _surfaces.Values.Select(v => $"{v.Key}={v.Source}")) + "]");
        }

        static void BindOutdoorStoneSurface(float seaY)
        {
            if (Res.Bytes("island_cobble_tile_albedo.png") != null)
            {
                BindEmbeddedPreferredSurface("stone", "island_cobble_tile_albedo", "island_cobble_tile_normal",
                    fallbackMats: new[] { "objFieldsRuinSlimeStatue01", "envCavesWalls01" },
                    fallbackProps: new[] { "_BaseTexture", "_TopTexture" },
                    fallbackDirect: new[] { "objRuinSlimeStatue01", "envFieldsStone01" },
                    tint: new Color(0.95f, 0.92f, 0.87f, 1f), metallic: 0f, smoothness: 0.14f, normalScale: 0.65f, tileScale: 1.0f);
                return;
            }

            // Fallback: native SR2 ancient ruins triplanar block shader (vertex masking & UV variation forced off)
            var triMat = TryCloneNativeTriplanar("stone", seaY,
                topCoverage: 0.20f, rampLowOfs: 1f, rampHighOfs: 38f, topTexScale: 0f, baseNrmScale: 0f, out var triSrc,
                "envLabyrinthWallFlat01_ruins_noColorVar", "envLabyrinthWallFlat01_ruins", "envLabyrinthWallBrick01_ruins");
            if (triMat != null)
            {
                triMat.Kw("_VARIATIONBYUV_ON", false);
                triMat.Flt("_VariationByUV", 0f);
                _surfaces["stone"] = new SurfaceBinding
                {
                    Key = "stone",
                    Mat = triMat,
                    Albedo = PickFirstMatTex(triMat, "_BaseTexture", "_TopTexture", "_SideOverlayTexture"),
                    Normal = PickFirstMatTex(triMat, "_BaseNormal", "_TopNormal", "_Normal"),
                    Source = triSrc,
                    TileScale = 1.0f,
                    Smoothness = 0.14f,
                    Metallic = 0f,
                };
                return;
            }

            BindHarvestedHdrpSurface("stone",
                albMats: new[] { "objFieldsRuinSlimeStatue01", "envCavesWalls01" },
                albProps: new[] { "_BaseTexture", "_TopTexture" },
                albDirect: new[] { "objRuinSlimeStatue01", "envFieldsStone01" },
                nrmMats: new[] { "objFieldsRuinSlimeStatue01", "envCavesWalls01" },
                nrmProps: new[] { "_BaseNormal", "_Normal" },
                nrmDirect: new[] { "envRockWall01_NRM", "envCavesWalls01_nrm" },
                fallbackAlb: "island_stone_albedo", fallbackNrm: "island_stone_normal",
                tint: new Color(0.95f, 0.92f, 0.87f, 1f), metallic: 0f, smoothness: 0.14f, normalScale: 0.65f, tileScale: 1.0f);
        }

        static void BindBiomeMossyRockSurface(float seaY)
        {
            var triMat = TryCloneNativeTriplanar("biome", seaY,
                topCoverage: 0.55f, rampLowOfs: 1f, rampHighOfs: 38f, topTexScale: 0.18f, baseNrmScale: 0.08f, out var triSrc,
                "envCavesWalls01", "envFieldsareaHills_DarkRock", "envMagma_DarkRock");
            if (triMat != null)
            {
                // Soften moss/rock slope edge so Rad Crater & Glitch Gorge floors melt organically into surrounding hills
                triMat.Flt("_TopCoverage", 0.55f);
                triMat.Flt("_TopEdgeContrast", 0.45f);

                // Harvest authentic Conservatory grass top textures from envFieldsareaHills_Green so moss matches adjacent hills
                var grassSrc = Mat.Find("envFieldsareaHills_Green");
                if (grassSrc == null) grassSrc = Mat.Find("envFieldsareaHills_Rainbow");
                Texture2D topGrass = HarvestNativeTex(
                    new[] { "envFieldsareaHills_Green", "envFieldsareaHills_Rainbow" },
                    new[] { "_TopTexture" },
                    new[] { "envFieldsGrass01", "envFieldsGrass02" },
                    out _);
                string topTag = "";
                if (topGrass != null && triMat.HasProperty("_TopTexture"))
                {
                    triMat.SetTexture("_TopTexture", topGrass);
                    triMat.SetTextureScale("_TopTexture", new Vector2(0.18f, 0.18f));
                    topTag = "+top:" + topGrass.name;
                }
                if (grassSrc != null)
                {
                    if (grassSrc.HasProperty("_TopDetailTexture") && triMat.HasProperty("_TopDetailTexture"))
                    {
                        var td = grassSrc.GetTexture("_TopDetailTexture");
                        if (td != null)
                        {
                            triMat.SetTexture("_TopDetailTexture", td);
                            triMat.SetTextureScale("_TopDetailTexture", new Vector2(0.067f, 0.067f));
                        }
                    }
                    if (grassSrc.HasProperty("_TopOverlay") && triMat.HasProperty("_TopOverlay"))
                    {
                        var to = grassSrc.GetTexture("_TopOverlay");
                        if (to != null)
                        {
                            triMat.SetTexture("_TopOverlay", to);
                            triMat.SetTextureScale("_TopOverlay", new Vector2(0.03f, 0.03f));
                        }
                    }
                }

                _surfaces["biome"] = new SurfaceBinding
                {
                    Key = "biome",
                    Mat = triMat,
                    Albedo = PickFirstMatTex(triMat, "_TopTexture", "_BaseTexture", "_SideOverlayTexture"),
                    Normal = PickFirstMatTex(triMat, "_BaseNormal", "_TopNormal", "_Normal"),
                    Source = triSrc + topTag,
                    TileScale = 0.18f,
                    Smoothness = 0.12f,
                    Metallic = 0f,
                };
                return;
            }

            // Fallback: embedded 2K organic mossy volcanic basalt (zero hex-Voronoi linoleum)
            BindEmbeddedPreferredSurface("biome", "island_biome_tile_albedo", "island_biome_tile_normal",
                fallbackMats: new[] { "envCavesWalls01", "envMagma_DarkRock", "envFieldsareaHills_DarkRock" },
                fallbackProps: new[] { "_BaseTexture" },
                fallbackDirect: new[] { "envCavesWalls02", "envSeaTop03" },
                tint: new Color(0.92f, 0.95f, 0.92f, 1f), metallic: 0.02f, smoothness: 0.12f, normalScale: 0.85f, tileScale: 1.0f);
        }

        static void BindTriplanarOrHarvest(string key, float seaY, string[] triplanarTemplates,
            float topCoverage, float rampLowOfs, float rampHighOfs, float topTexScale, float baseNrmScale,
            string[] albMats, string[] albProps, string[] albDirect,
            string[] nrmMats, string[] nrmProps, string[] nrmDirect,
            string fallbackAlb, string fallbackNrm, Color tint, float metallic, float smoothness, float normalScale, float tileScale)
        {
            var triMat = TryCloneNativeTriplanar(key, seaY, topCoverage, rampLowOfs, rampHighOfs, topTexScale, baseNrmScale, out var triSrc, triplanarTemplates);
            if (triMat != null)
            {
                _surfaces[key] = new SurfaceBinding
                {
                    Key = key,
                    Mat = triMat,
                    Albedo = PickFirstMatTex(triMat, "_TopTexture", "_BaseTexture", "_SideOverlayTexture"),
                    Normal = PickFirstMatTex(triMat, "_BaseNormal", "_TopNormal", "_Normal"),
                    Source = triSrc,
                    TileScale = topTexScale > 0f ? topTexScale : baseNrmScale,
                    Smoothness = smoothness,
                    Metallic = metallic,
                };
                return;
            }
            BindHarvestedHdrpSurface(key, albMats, albProps, albDirect, nrmMats, nrmProps, nrmDirect,
                fallbackAlb, fallbackNrm, tint, metallic, smoothness, normalScale, tileScale);
        }

        static void BindHarvestedHdrpSurface(string key,
            string[] albMats, string[] albProps, string[] albDirect,
            string[] nrmMats, string[] nrmProps, string[] nrmDirect,
            string fallbackAlb, string fallbackNrm, Color tint, float metallic, float smoothness, float normalScale, float tileScale)
        {
            var mat = CloneOpaqueHdrpLit("IslandSurf_" + key);
            var b = new SurfaceBinding { Key = key, Mat = mat, TileScale = tileScale, Smoothness = smoothness, Metallic = metallic };
            _surfaces[key] = b;
            if (mat == null) return;

            var alb = HarvestNativeTex(albMats, albProps, albDirect, out string albSrc);
            var nrm = HarvestNativeTex(nrmMats, nrmProps, nrmDirect, out string nrmSrc);
            Texture SafeEmbedTex(string primary, string backup, bool linear)
            {
                if (Res.Bytes(primary + ".png") != null) return Res.Tex(primary, linear, true);
                if (Res.Bytes(backup + ".png") != null) return Res.Tex(backup, linear, true);
                return null;
            }

            if (alb != null)
            {
                Texture useNrm = nrm != null ? (Texture)nrm : SafeEmbedTex(fallbackNrm, "island_stone_normal", true);
                b.Source = albSrc + (nrm != null ? "+" + nrmSrc : "+embedNrm");
                b.Albedo = alb;
                b.Normal = useNrm;
                ApplyScalarPbr(mat, alb, useNrm, metallic, smoothness, tint, normalScale, new Vector2(tileScale, tileScale));
            }
            else
            {
                Texture eAlb = SafeEmbedTex(fallbackAlb, "island_stone_albedo", false);
                Texture eNrm = SafeEmbedTex(fallbackNrm, "island_stone_normal", true);
                b.Source = "embedded-2K:" + (eAlb != null ? eAlb.name : fallbackAlb);
                b.Albedo = eAlb;
                b.Normal = eNrm;
                ApplyScalarPbr(mat, eAlb, eNrm, metallic, smoothness, tint, normalScale, new Vector2(tileScale, tileScale));
            }
        }

        static void BindEmbeddedPreferredSurface(string key, string embedAlb, string embedNrm,
            string[] fallbackMats, string[] fallbackProps, string[] fallbackDirect,
            Color tint, float metallic, float smoothness, float normalScale, float tileScale)
        {
            var mat = CloneOpaqueHdrpLit("IslandSurf_" + key);
            var b = new SurfaceBinding { Key = key, Mat = mat, TileScale = tileScale, Smoothness = smoothness, Metallic = metallic };
            _surfaces[key] = b;
            if (mat == null) return;

            Texture alb = Res.Bytes(embedAlb + ".png") != null ? Res.Tex(embedAlb, false, true) : null;
            Texture nrm = Res.Bytes(embedNrm + ".png") != null ? Res.Tex(embedNrm, true, true) : null;
            if (alb != null)
            {
                if (nrm == null) nrm = Res.Tex("island_stone_normal", true, true);
                b.Source = "embedded-2K:" + embedAlb;
            }
            else
            {
                var nat = HarvestNativeTex(fallbackMats, fallbackProps, fallbackDirect, out string natSrc);
                if (nat != null)
                {
                    alb = nat;
                    Texture natNrm = HarvestNativeTex(fallbackMats, new[] { "_BaseNormal", "_Normal" }, new[] { "envRockWall01_NRM", "envCavesWalls01_nrm" }, out _);
                    nrm = natNrm != null ? natNrm : Res.Tex("island_stone_normal", true, true);
                    b.Source = natSrc;
                }
                else
                {
                    alb = Res.Tex("island_stone_albedo", false, true);
                    nrm = Res.Tex("island_stone_normal", true, true);
                    b.Source = "embedded-2K:island_stone_albedo";
                }
            }
            b.Albedo = alb;
            b.Normal = nrm;
            ApplyScalarPbr(mat, alb, nrm, metallic, smoothness, tint, normalScale, new Vector2(tileScale, tileScale));
        }

        public static Material SurfaceMaterial(string key)
        {
            if (!_surfaces.TryGetValue(key, out var b) || b.Mat == null)
                RefreshNativeTextures(ClassicIsland.IslandOrigin.y);
            if (_surfaces.TryGetValue(key, out b) && b.Mat != null)
                return b.Mat;
            return TerrainMaterial();
        }

        public static string DumpTextures()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"ClassicIsland Surface Materials (count={_surfaces.Count}, seaY={ClassicIsland.IslandOrigin.y:F1})");
            int nativeCnt = 0;
            foreach (var kv in _surfaces.OrderBy(k => k.Key))
            {
                var b = kv.Value;
                if (b.Source.StartsWith("native-", StringComparison.Ordinal)) nativeCnt++;
                string sh = b.Mat != null && b.Mat.shader != null ? b.Mat.shader.name : "null";
                string an = b.Albedo != null ? $"{b.Albedo.name} ({b.Albedo.width}x{b.Albedo.height})" : "null";
                string nn = b.Normal != null ? $"{b.Normal.name} ({b.Normal.width}x{b.Normal.height})" : "null";
                string extras = "";
                if (b.Mat != null && sh.Contains("Paintlight", StringComparison.OrdinalIgnoreCase))
                {
                    var side = PickFirstMatTex(b.Mat, "_SideOverlayTexture", "_BaseTexture");
                    if (side != null && side != b.Albedo)
                        extras = $" | side={side.name} ({side.width}x{side.height})";
                }
                sb.AppendLine($"  [{kv.Key}] src={b.Source} | shader={sh} | alb={an} | nrm={nn}{extras} | tile={b.TileScale:F2} sm={b.Smoothness:F2} met={b.Metallic:F2}");
            }
            string text = sb.ToString();
            try { File.WriteAllText(Path.Combine(Diag.Dir, "islandtex.txt"), text); } catch { }
            return $"island tex: {nativeCnt}/{_surfaces.Count} native SR2 surfaces -> islandtex.txt";
        }

        public static Material TerrainMaterial()
        {
            if (_terrainMat != null) return _terrainMat;
            _terrainMat = CloneOpaqueHdrpLit("IslandTerrain");
            string alb = Res.Bytes("island_grass_tile_albedo.png") != null ? "island_grass_tile_albedo" : "island_stone_albedo";
            string nrm = Res.Bytes("island_grass_tile_normal.png") != null ? "island_grass_tile_normal" : "island_stone_normal";
            ApplyPbrMaps(_terrainMat, alb, nrm, 0f, 0.08f, new Color(0.86f, 0.88f, 0.84f, 1f), true, 1.05f);
            return _terrainMat;
        }

        public static Material PortalStoneMaterial()
        {
            if (_portalStoneMat != null) return _portalStoneMat;
            _portalStoneMat = CloneOpaqueHdrpLit("IslandPortalStone");
            ApplyPbrMaps(_portalStoneMat, "island_stone_albedo", "island_stone_normal", 0f, 0.20f, new Color(0.92f, 0.92f, 0.90f, 1f), true, 1.20f);
            if (_portalStoneMat != null)
            {
                var runeGlow = new Color(0.03f, 0.11f, 0.14f, 1f);
                _portalStoneMat.Col("_EmissiveColor", runeGlow);
                _portalStoneMat.Col("_EmissiveColorLDR", runeGlow);
                _portalStoneMat.Flt("_EmissiveExposureWeight", 0.90f);
            }
            return _portalStoneMat;
        }

        public static Material RuinStoneMaterial()
        {
            if (_ruinStoneMat != null) return _ruinStoneMat;
            _ruinStoneMat = CloneOpaqueHdrpLit("IslandRuinStone");
            ApplyPbrMaps(_ruinStoneMat, "island_stone_albedo", "island_stone_normal", 0f, 0.16f, new Color(0.92f, 0.87f, 0.78f, 1f), true, 1.05f);
            return _ruinStoneMat;
        }

        /// <summary>
        /// Matte weathered carved-ashlar material for 3D bevelled plaza/track curbs (island_stone_curbs.csm).
        /// Mapped cleanly to Band 1 (v in [0.320..0.595], u = arc_m / 4.5) of island_stone_albedo/normal so every
        /// curb forms carved sandstone masonry framing the mossy temple flagstones without trim-band bleed.
        /// </summary>
        public static Material CurbStoneMaterial()
        {
            if (_curbStoneMat != null) return _curbStoneMat;
            _curbStoneMat = CloneOpaqueHdrpLit("IslandCurbStone");
            ApplyPbrMaps(_curbStoneMat, "island_stone_albedo", "island_stone_normal", 0f, 0.15f, new Color(0.89f, 0.84f, 0.76f, 1f), true, 0.90f);
            return _curbStoneMat;
        }

        public static Material PortalVortexMaterial()
        {
            if (_portalVortexMat != null) return _portalVortexMat;
            var m = Mat.Clone("IslandPortalVortex", "DefaultHDParticleMaterial");
            if (m == null) m = Mat.CloneByShader("IslandPortalVortex", "HDRP/Unlit");
            if (m == null) return null;
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            var tex = Res.Tex("island_portal_vortex", false, false);
            if (tex != null)
            {
                m.Tx("_UnlitColorMap", tex);
                m.Tx("_MainTex", tex);
            }
            m.Col("_UnlitColor", new Color(0.95f, 1.65f, 1.85f, 0.92f));
            m.Col("_EmissiveColor", new Color(0.55f, 1.95f, 2.20f, 1f));
            m.Flt("_SurfaceType", 1f);
            m.Kw("_SURFACE_TYPE_TRANSPARENT", true);
            m.Flt("_CullMode", 0f);
            m.Flt("_DoubleSidedEnable", 1f);
            m.Kw("_DOUBLESIDED_ON", true);
            m.Flt("_ZWrite", 0f);
            m.renderQueue = 3000;
            Visuals.Mats["IslandPortalVortex"] = m;
            _portalVortexMat = Mat.Track(m);
            return _portalVortexMat;
        }

        static Material BuildCrystalMaterial(string key, Color baseCol, Color emissiveHdr, float smoothness, float metallic, float normalScale = 0.16f)
        {
            var m = CloneOpaqueHdrpLit(key);
            if (m == null) return null;
            m.Col("_BaseColor", baseCol);
            var nrm = Res.Tex("island_stone_normal", true, true);
            if (nrm != null && normalScale > 0.01f)
            {
                m.Tx("_NormalMap", nrm);
                m.Flt("_NormalScale", normalScale);
                m.Kw("_NORMALMAP", true);
                m.Kw("_NORMALMAP_TANGENT_SPACE", true);
            }
            else
            {
                m.Kw("_NORMALMAP", false);
                if (m.HasProperty("_NormalMap")) m.SetTexture("_NormalMap", null);
            }
            m.Kw("_MASKMAP", false);
            if (m.HasProperty("_MaskMap")) m.SetTexture("_MaskMap", null);
            m.Flt("_Metallic", metallic);
            m.Flt("_MetallicRemapMin", metallic);
            m.Flt("_MetallicRemapMax", metallic);
            m.Flt("_Smoothness", smoothness);
            m.Flt("_SmoothnessRemapMin", smoothness);
            m.Flt("_SmoothnessRemapMax", smoothness);
            m.Flt("_ReceivesSSR", smoothness > 0.45f ? 1f : 0f);
            m.Kw("_DISABLE_SSR", smoothness <= 0.45f);
            m.Kw("_EMISSIVE_COLOR_MAP", false);
            m.Col("_EmissiveColor", emissiveHdr);
            m.Col("_EmissiveColorLDR", emissiveHdr);
            m.Flt("_UseEmissiveIntensity", 0f);
            m.Flt("_EmissiveExposureWeight", 0.90f);
            return m;
        }

        public static Material CrystalMaterial(string kind)
        {
            string kl = (kind ?? "").ToLowerInvariant();
            if (kl.Contains("rad") || kl.Contains("emerald"))
            {
                if (_crystalRadMat == null)
                    _crystalRadMat = BuildCrystalMaterial(
                        "IslandCrystalRad",
                        new Color(0.10f, 0.72f, 0.28f, 1f),
                        new Color(0.03f, 0.36f, 0.10f, 1f),
                        0.90f, 0.24f, 0.14f);
                return _crystalRadMat;
            }
            if (kl.Contains("glitch") || kl.Contains("anomaly"))
            {
                if (_crystalGlitchMat == null)
                    _crystalGlitchMat = BuildCrystalMaterial(
                        "IslandCrystalGlitch",
                        new Color(0.14f, 0.54f, 0.82f, 1f),
                        new Color(0.06f, 0.32f, 0.56f, 1f),
                        0.92f, 0.28f, 0.14f);
                return _crystalGlitchMat;
            }
            if (_crystalMosaicMat == null)
                _crystalMosaicMat = BuildCrystalMaterial(
                    "IslandCrystalMosaic",
                    new Color(0.62f, 0.24f, 0.84f, 1f),
                    new Color(0.28f, 0.10f, 0.44f, 1f),
                    0.92f, 0.26f, 0.14f);
            return _crystalMosaicMat;
        }

        /// <summary>
        /// Matte weathered dark basalt rock outcrop material for `island_crystal_base.csm` so biome crystal clusters
        /// erupt organically from dark fractured rock rather than neon-colored plastic bases!
        /// </summary>
        public static Material CrystalRockBaseMaterial()
        {
            if (_crystalRockBaseMat != null) return _crystalRockBaseMat;
            _crystalRockBaseMat = CloneOpaqueHdrpLit("IslandCrystalRockBase");
            if (_crystalRockBaseMat == null) return RuinStoneMaterial();
            Texture alb = HarvestNativeTex(
                new[] { "envFieldsareaHills_DarkRock", "envCavesWalls01", "objMtnRockFields01" },
                new[] { "_BaseTexture", "_SideOverlayTexture" },
                new[] { "envFieldsStone01", "mtnRock01", "envCavesWalls02" },
                out _);
            Texture nrm = HarvestNativeTex(
                new[] { "envFieldsareaHills_DarkRock", "envCavesWalls01", "objMtnRockFields01" },
                new[] { "_BaseNormal", "_Normal" },
                new[] { "envRockWall01_NRM", "nrm_mtnRock01", "envCavesWalls01_nrm" },
                out _);
            if (alb == null) alb = Res.Bytes("island_cliff_tile_albedo.png") != null ? Res.Tex("island_cliff_tile_albedo", false, true) : Res.Tex("island_stone_albedo", false, true);
            if (nrm == null) nrm = Res.Bytes("island_cliff_tile_normal.png") != null ? Res.Tex("island_cliff_tile_normal", true, true) : Res.Tex("island_stone_normal", true, true);
            ApplyScalarPbr(_crystalRockBaseMat, alb, nrm, 0.04f, 0.14f, new Color(0.68f, 0.70f, 0.76f, 1f), 1.15f, new Vector2(1.4f, 1.4f));
            return _crystalRockBaseMat;
        }

        /// <summary>
        /// Rich dark moist garden loam material for `island_planter_soil.csm` inside stone-plaza courtyard tree planters.
        /// </summary>
        public static Material PlanterSoilMaterial()
        {
            if (_planterSoilMat != null) return _planterSoilMat;
            _planterSoilMat = CloneOpaqueHdrpLit("IslandPlanterSoil");
            if (_planterSoilMat == null) return RuinStoneMaterial();
            Texture alb = HarvestNativeTex(
                new[] { "envFieldsareaHills_Dirt", "envFieldsareaHills_Green_DirtDetail" },
                new[] { "_TopTexture", "_TopDetailTexture" },
                new[] { "envFieldsDirt01", "envFieldsDirt02" },
                out _);
            Texture nrm = HarvestNativeTex(
                new[] { "envFieldsareaHills_Dirt", "envFieldsareaHills_Green" },
                new[] { "_BaseNormal", "_Normal" },
                new[] { "envRockWall01_NRM" },
                out _);
            if (alb == null) alb = Res.Bytes("island_path_tile_albedo.png") != null ? Res.Tex("island_path_tile_albedo", false, true) : Res.Tex("island_stone_albedo", false, true);
            if (nrm == null) nrm = Res.Bytes("island_path_tile_normal.png") != null ? Res.Tex("island_path_tile_normal", true, true) : Res.Tex("island_stone_normal", true, true);
            ApplyScalarPbr(_planterSoilMat, alb, nrm, 0f, 0.08f, new Color(0.56f, 0.44f, 0.34f, 1f), 0.90f, new Vector2(1.2f, 1.2f));
            return _planterSoilMat;
        }

        public static Material QsGateMaterial()
        {
            if (_qsGateMat != null) return _qsGateMat;
            _qsGateMat = BuildCrystalMaterial(
                "IslandQsGate",
                new Color(0.30f, 0.42f, 0.56f, 1f),
                new Color(0.02f, 0.08f, 0.16f, 1f),
                0.70f, 0.72f, 0.32f);
            return _qsGateMat;
        }

        public static Material QsGateEnergyMaterial()
        {
            if (_qsGateEnergyMat != null) return _qsGateEnergyMat;
            _qsGateEnergyMat = BuildCrystalMaterial(
                "IslandQsGateEnergy",
                new Color(0.36f, 0.94f, 1.00f, 1f),
                new Color(0.24f, 1.15f, 1.45f, 1f),
                0.92f, 0.16f, 0f);
            return _qsGateEnergyMat;
        }

        static Material QsGateSparkMaterial()
        {
            if (_qsGateSparkMat != null) return _qsGateSparkMat;
            var m = Mat.Clone("IslandQsGateSpark", "Gold Slime Sparkle");
            if (m == null) return null;
            m.Col("_TintColor", new Color(0.45f, 0.90f, 1.00f, 0.85f));
            _qsGateSparkMat = m;
            return _qsGateSparkMat;
        }

        // ------------------------------------------------------------------ population

        public static void Populate(Transform islandRoot)
        {
            Clear();
            if (islandRoot == null) return;

            // Attach whole-island 3D bevelled stone curbs directly under IslandRoot (NEVER under Landmarks,
            // so ClassicIslandFoliage.AdoptExistingIslandProps does not stuff it into a single center chunk!)
            PlaceStoneCurbs(islandRoot);

            var propsRoot = new GameObject("Landmarks").transform;
            propsRoot.SetParent(islandRoot, false);
            var gatesRoot = new GameObject("QuicksilverGates").transform;
            gatesRoot.SetParent(islandRoot, false);
            var cliffsRoot = new GameObject("NativeCliffs").transform;
            cliffsRoot.SetParent(islandRoot, false);
            var foodsRoot = new GameObject("FoodGroves").transform;
            foodsRoot.SetParent(islandRoot, false);

            PlaceLandmarks(propsRoot);
            PlaceQuicksilverGates(gatesRoot);
            PlaceNativeCliffs(cliffsRoot);
            // Note: Native flora, multi-tree groves, roadside borders, and 3D grass carpets are built & streamed by ClassicIslandFoliage.Build(islandRoot)
            ClassicIslandGroves.Build(foodsRoot);

            ClassicSlimesMod.Log.Msg($"[island] populated landmarks={PropCount} (arches={ArchCount}, wayposts={WaypostCount}), curbs={CurbCount}, gates={GateCount}, cliffs={CliffCount}, foodGroves={FoodGroveCount}");
        }

        static void PlaceStoneCurbs(Transform islandRoot)
        {
            if (Res.Bytes("island_stone_curbs.csm") == null) return;
            var curbMesh = Res.Mesh("island_stone_curbs");
            if (curbMesh == null) return;

            var go = new GameObject("ClassicIsland_StoneCurbs");
            go.layer = 0;
            go.isStatic = false;
            go.transform.SetParent(islandRoot, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            go.AddComponent<MeshFilter>().sharedMesh = curbMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = CurbStoneMaterial();
            mr.shadowCastingMode = ShadowCastingMode.On;
            mr.receiveShadows = true;

            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = curbMesh;
            mc.convex = false;
            mc.isTrigger = false;

            CurbCount = 1;
            int tris = curbMesh.triangles != null ? curbMesh.triangles.Length / 3 : 0;
            Log.Msg($"[island] attached 3D stone curbs directly under IslandRoot (verts={curbMesh.vertexCount}, tris={tris})");
        }

        static List<ClassicIsland.SpotEntry> CollectLandmarkSpots()
        {
            var spots = new List<ClassicIsland.SpotEntry>(ClassicIsland.ManifestProps.Count + 24);
            bool hasArches = false, hasWayposts = false;
            foreach (var sp in ClassicIsland.ManifestProps)
            {
                if (sp == null) continue;
                spots.Add(sp);
                string kl = (sp.Kind ?? "").ToLowerInvariant();
                if (kl.Contains("arch")) hasArches = true;
                else if (kl.Contains("waypost") || kl.Contains("signpost")) hasWayposts = true;
            }
            if (!hasArches || !hasWayposts)
                AppendExtraManifestLandmarks(spots, !hasArches, !hasWayposts);
            return spots;
        }

        static void AppendExtraManifestLandmarks(List<ClassicIsland.SpotEntry> target, bool wantArches, bool wantWayposts)
        {
            try
            {
                byte[] bytes = Res.Bytes("classic_island_manifest.json");
                if (bytes == null && Diag.Enabled)
                {
                    string ext = @"D:\SR2ModDev\_xfer\classic_island_manifest.json";
                    if (File.Exists(ext)) bytes = File.ReadAllBytes(ext);
                }
                if (bytes == null || bytes.Length < 8) return;
                using var doc = JsonDocument.Parse(bytes);
                if (!doc.RootElement.TryGetProperty("props", out var propsEl) || propsEl.ValueKind != JsonValueKind.Object)
                    return;

                if (wantArches && propsEl.TryGetProperty("ruin_arches", out var arches) && arches.ValueKind == JsonValueKind.Array)
                {
                    int idx = 0;
                    foreach (var it in arches.EnumerateArray())
                        target.Add(ParseExtraSpot(it, "ruin_arch", $"ruin_arch_{++idx}"));
                }
                if (wantWayposts && propsEl.TryGetProperty("wayposts", out var ways) && ways.ValueKind == JsonValueKind.Array)
                {
                    int idx = 0;
                    foreach (var it in ways.EnumerateArray())
                        target.Add(ParseExtraSpot(it, "waypost", $"waypost_{++idx}"));
                }
            }
            catch (Exception e)
            {
                Log.Warning("[island] extra landmark manifest read: " + e.Message);
            }
        }

        static ClassicIsland.SpotEntry ParseExtraSpot(JsonElement item, string defaultKind, string defaultId)
        {
            Vector3 pos = Vector3.zero;
            if (item.ValueKind == JsonValueKind.Object)
            {
                JsonElement pe;
                if (item.TryGetProperty("pos", out pe) || item.TryGetProperty("position", out pe))
                {
                    if (pe.ValueKind == JsonValueKind.Array && pe.GetArrayLength() >= 3)
                        pos = new Vector3(pe[0].GetSingle(), pe[1].GetSingle(), pe[2].GetSingle());
                    else if (pe.ValueKind == JsonValueKind.Object)
                        pos = new Vector3(
                            pe.TryGetProperty("x", out var px) ? px.GetSingle() : 0f,
                            pe.TryGetProperty("y", out var py) ? py.GetSingle() : 0f,
                            pe.TryGetProperty("z", out var pz) ? pz.GetSingle() : 0f);
                }
            }
            float yaw = 0f;
            if (item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("yaw", out var yv) && yv.ValueKind == JsonValueKind.Number) yaw = yv.GetSingle();
                else if (item.TryGetProperty("yaw_deg", out var yv2) && yv2.ValueKind == JsonValueKind.Number) yaw = yv2.GetSingle();
            }
            float scale = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("scale", out var sv) && sv.ValueKind == JsonValueKind.Number
                ? sv.GetSingle() : 1f;
            string id = defaultId;
            if (item.ValueKind == JsonValueKind.Object)
            {
                if (item.TryGetProperty("id", out var idv) && idv.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(idv.GetString()))
                    id = idv.GetString();
                else if (item.TryGetProperty("name", out var nv) && nv.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(nv.GetString()))
                    id = nv.GetString();
            }
            string biome = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("biome", out var bv) && bv.ValueKind == JsonValueKind.String
                ? (bv.GetString() ?? "") : "";
            return new ClassicIsland.SpotEntry
            {
                Id = id,
                Kind = defaultKind,
                Biome = biome,
                LocalPos = pos,
                Yaw = yaw,
                Scale = scale,
            };
        }

        // 9-point footprint sampler (center + 8 perimeter points at footprintRadius) on ClassicIsland.TerrainCollider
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

        static bool SampleFootprint9(Vector3 localCenter, float footprintRadius,
            out Vector3 centerHit, out float minGroundY, out float maxGroundY, out Vector3 avgNormal, out int hitCount)
        {
            centerHit = ClassicIsland.IslandOrigin + localCenter;
            avgNormal = Vector3.up;
            minGroundY = float.MaxValue;
            maxGroundY = float.MinValue;
            hitCount = 0;

            if (!ClassicIsland.SampleIslandGround(localCenter, out var cHit, out var cNrm))
                return false;

            centerHit = cHit;
            minGroundY = cHit.y;
            maxGroundY = cHit.y;
            Vector3 nrmSum = cNrm;
            hitCount = 1;

            float r = Mathf.Max(0.25f, footprintRadius);
            for (int i = 0; i < Ring8Dirs.Length; i++)
            {
                var d = Ring8Dirs[i];
                var probe = new Vector3(localCenter.x + d.x * r, localCenter.y, localCenter.z + d.y * r);
                if (ClassicIsland.SampleIslandGround(probe, out var h, out var n))
                {
                    if (h.y < minGroundY) minGroundY = h.y;
                    if (h.y > maxGroundY) maxGroundY = h.y;
                    nrmSum += n;
                    hitCount++;
                }
            }
            avgNormal = nrmSum.sqrMagnitude > 1e-4f ? nrmSum.normalized : Vector3.up;
            return true;
        }

        // Twin-pillar footprint sampler for wide span arches & Quicksilver gates (center + both pillar bases + optional outer buttresses)
        static bool SampleArchFootprint(Vector3 localCenter, float yawDeg, float scale, float pillarHalfSpan, float pillarRadius,
            out Vector3 centerHit, out float minGroundY, out float maxGroundY, out Vector3 avgNormal, float outerButtressHalfSpan = 0f)
        {
            centerHit = ClassicIsland.IslandOrigin + localCenter;
            avgNormal = Vector3.up;
            minGroundY = float.MaxValue;
            maxGroundY = float.MinValue;

            if (!ClassicIsland.SampleIslandGround(localCenter, out var cHit, out var cNrm))
                return false;

            centerHit = cHit;
            minGroundY = cHit.y;
            maxGroundY = cHit.y;
            Vector3 nrmSum = cNrm;

            Quaternion rot = Quaternion.Euler(0f, yawDeg, 0f);
            Vector3 right = rot * Vector3.right;
            Vector3 fwd = rot * Vector3.forward;
            float span = pillarHalfSpan * scale;
            float pr = Mathf.Max(0.45f, pillarRadius * scale);

            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 pBase = localCenter + right * (side * span);
                if (ClassicIsland.SampleIslandGround(pBase, out var ph, out var pn))
                {
                    if (ph.y < minGroundY) minGroundY = ph.y;
                    if (ph.y > maxGroundY) maxGroundY = ph.y;
                    nrmSum += pn;
                }
                for (int k = 0; k < 4; k++)
                {
                    float ox = (k == 0 ? 1f : k == 1 ? -1f : 0f) * pr;
                    float oz = (k == 2 ? 1f : k == 3 ? -1f : 0f) * pr;
                    Vector3 probe = pBase + right * ox + fwd * oz;
                    if (ClassicIsland.SampleIslandGround(probe, out var h, out var n))
                    {
                        if (h.y < minGroundY) minGroundY = h.y;
                        if (h.y > maxGroundY) maxGroundY = h.y;
                        nrmSum += n;
                    }
                }
                if (outerButtressHalfSpan > 0.1f)
                {
                    Vector3 bBase = localCenter + right * (side * outerButtressHalfSpan * scale);
                    for (int bk = -1; bk <= 1; bk++)
                    {
                        Vector3 bProbe = bBase + fwd * (bk * 0.65f * scale);
                        if (ClassicIsland.SampleIslandGround(bProbe, out var bh, out var bn))
                        {
                            if (bh.y < minGroundY) minGroundY = bh.y;
                            if (bh.y > maxGroundY) maxGroundY = bh.y;
                            nrmSum += bn;
                        }
                    }
                }
            }
            avgNormal = nrmSum.sqrMagnitude > 1e-4f ? nrmSum.normalized : Vector3.up;
            return true;
        }

        static void PlaceLandmarks(Transform parent)
        {
            var monoMesh = Res.Mesh("island_ruin_monolith");
            var crystalMesh = Res.Mesh("island_crystal_spire");
            var crystalBaseMesh = Res.Bytes("island_crystal_base.csm") != null ? Res.Mesh("island_crystal_base") : null;
            var archMesh = Res.Bytes("island_ruin_arch.csm") != null ? Res.Mesh("island_ruin_arch") : null;
            var waypostMesh = Res.Bytes("island_waypost.csm") != null ? Res.Mesh("island_waypost") : null;
            var crystalRockMat = crystalBaseMesh != null ? CrystalRockBaseMaterial() : null;
            var litBiomes = new HashSet<string>();

            var spots = CollectLandmarkSpots();
            int skippedLip = 0;
            foreach (var sp in spots)
            {
                string kl = (sp.Kind ?? "").ToLowerInvariant();
                bool isCrystal = kl.Contains("crystal") || kl.Contains("spire");
                bool isArch = !isCrystal && kl.Contains("arch");
                bool isWaypost = !isCrystal && !isArch && (kl.Contains("waypost") || kl.Contains("signpost"));

                Mesh mesh;
                Material mat;
                string fallbackName;

                if (isCrystal)
                {
                    mesh = crystalMesh;
                    mat = CrystalMaterial(kl + "_" + sp.Biome);
                    fallbackName = "CrystalSpire";
                }
                else if (isArch)
                {
                    mesh = archMesh;
                    mat = RuinStoneMaterial();
                    fallbackName = "RuinArch";
                }
                else if (isWaypost)
                {
                    mesh = waypostMesh;
                    mat = RuinStoneMaterial();
                    fallbackName = "TrailWaypost";
                }
                else
                {
                    mesh = monoMesh;
                    mat = RuinStoneMaterial();
                    fallbackName = "RuinMonolith";
                }
                if (mesh == null) continue;

                float scale = Mathf.Clamp(sp.Scale, 0.45f, 2.5f);
                var mb = mesh.bounds;
                float meshMinY = (isCrystal && crystalBaseMesh != null) ? crystalBaseMesh.bounds.min.y : mb.min.y;
                float meshHeight = Mathf.Max(0.5f, mb.max.y - meshMinY);
                float scaledMinY = meshMinY * scale;
                float scaledHeight = meshHeight * scale;

                // Measure true BASE COLLAR radius (do NOT let overhead arrow signboards inflate waypost footing radius!)
                float baseFootR = isWaypost ? 0.56f
                    : isCrystal ? (crystalBaseMesh != null ? 1.72f : 1.55f)
                    : !isArch ? 1.04f
                    : 1.08f;

                Vector3 pos = ClassicIsland.IslandOrigin + sp.LocalPos;
                Quaternion rot = Quaternion.Euler(0f, sp.Yaw, 0f);

                if (isArch)
                {
                    // Sample BOTH main temple piers (+-3.60 m) AND outer colonnade buttress wings (+-4.46 m)
                    // Keep architectural arches strictly upright (0 deg tilt) with deep -1.05 m foundations!
                    if (SampleArchFootprint(sp.LocalPos, sp.Yaw, scale, 3.60f, 1.05f,
                        out var cHit, out float minGY, out _, out _, outerButtressHalfSpan: 4.55f))
                    {
                        float maxAllowedY = minGY - 0.35f - scaledMinY;
                        pos = new Vector3(cHit.x, Mathf.Min(cHit.y, maxAllowedY), cHit.z);
                    }
                    Vector3 rightA = rot * Vector3.right;
                    Vector3 lpA = pos - ClassicIsland.IslandOrigin;
                    PlacedLandmarkFootprints.Add((new Vector2(lpA.x - rightA.x * 3.85f * scale, lpA.z - rightA.z * 3.85f * scale), 1.85f * scale));
                    PlacedLandmarkFootprints.Add((new Vector2(lpA.x + rightA.x * 3.85f * scale, lpA.z + rightA.z * 3.85f * scale), 1.85f * scale));
                }
                else
                {
                    if (SampleFootprint9(sp.LocalPos, baseFootR * scale,
                        out var cHit, out float minGY, out _, out var avgNrm, out int hitCount))
                    {
                        if (hitCount < 5 || (cHit.y - minGY) > 0.60f * scaledHeight)
                        {
                            skippedLip++;
                            continue;
                        }
                        // Seat meshBottomY (pos.y + scaledMinY) strictly at or below minGY - 0.35 m so ZERO base corners float!
                        float maxAllowedY = minGY - 0.35f - scaledMinY;
                        float seatedY = Mathf.Min(cHit.y - 0.04f, maxAllowedY);
                        pos = new Vector3(cHit.x, seatedY, cHit.z);

                        // Architectural Uprightness Rule: Monoliths & Wayposts stay 100% plumb (0 deg tilt).
                        // Natural crystal outcrops get a gentle hillside settle clamped <= 4.0 deg (0 deg on flat stone plazas).
                        if (isCrystal && !ClassicIsland.IsPointOnStonePlaza(sp.LocalPos.x, sp.LocalPos.z))
                        {
                            Quaternion fullTilt = Quaternion.FromToRotation(Vector3.up, avgNrm);
                            Quaternion gentleTilt = Quaternion.RotateTowards(Quaternion.identity, fullTilt, 4.0f);
                            rot = gentleTilt * rot;
                        }
                    }
                    Vector3 lpO = pos - ClassicIsland.IslandOrigin;
                    PlacedLandmarkFootprints.Add((new Vector2(lpO.x, lpO.z), baseFootR * scale + 0.35f));
                }

                var go = new GameObject(string.IsNullOrEmpty(sp.Id) ? fallbackName : sp.Id);
                go.layer = 0;
                go.transform.SetParent(parent, false);
                go.transform.SetPositionAndRotation(pos, rot);
                go.transform.localScale = Vector3.one * scale;

                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;

                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = mesh;
                mc.convex = false;
                mc.isTrigger = false;

                // Dual-material Crystal Spire upgrade: attach sculpted dark weathered basalt rock crag base (-1.45 m skirt)
                if (isCrystal && crystalBaseMesh != null && crystalRockMat != null)
                {
                    var baseGo = new GameObject("CrystalRockBase");
                    baseGo.layer = 0;
                    baseGo.transform.SetParent(go.transform, false);
                    baseGo.transform.localPosition = Vector3.zero;
                    baseGo.transform.localRotation = Quaternion.identity;
                    baseGo.transform.localScale = Vector3.one;
                    baseGo.AddComponent<MeshFilter>().sharedMesh = crystalBaseMesh;
                    var bmr = baseGo.AddComponent<MeshRenderer>();
                    bmr.sharedMaterial = crystalRockMat;
                    bmr.shadowCastingMode = ShadowCastingMode.On;
                    bmr.receiveShadows = true;
                    var bmc = baseGo.AddComponent<MeshCollider>();
                    bmc.sharedMesh = crystalBaseMesh;
                    bmc.convex = false;
                    bmc.isTrigger = false;
                }

                // One accent HDRP point light per glowing crystal biome so Dusk/Night looks magical without light spam
                if (isCrystal && !string.IsNullOrEmpty(sp.Biome) && litBiomes.Add(sp.Biome))
                {
                    AddBiomeLight(go.transform, sp.Biome);
                }

                if (isArch) ArchCount++;
                else if (isWaypost) WaypostCount++;
                PropCount++;
            }
            if (skippedLip > 0)
                Log.Msg($"[island] skipped {skippedLip} razor-lip landmark placements");
        }

        static void AddBiomeLight(Transform parent, string biome)
        {
            try
            {
                var lgo = new GameObject("BiomeGlowLight");
                lgo.transform.SetParent(parent, false);
                lgo.transform.localPosition = new Vector3(0f, 3.2f, 0f);
                var lt = lgo.AddComponent<Light>();
                lt.type = LightType.Point;
                lt.range = 20f;
                lt.intensity = 1200f;
                lt.shadows = LightShadows.None;
                lt.color = biome switch
                {
                    "rad" => new Color(0.28f, 1.00f, 0.36f, 1f),
                    "glitch" => new Color(0.40f, 0.86f, 1.00f, 1f),
                    "quantum" => new Color(1.00f, 0.84f, 0.32f, 1f),
                    _ => new Color(0.95f, 0.56f, 1.00f, 1f),
                };
            }
            catch { }
        }

        static void PlaceQuicksilverGates(Transform parent)
        {
            var gateMesh = Res.Mesh("island_qs_gate");
            var gateEnergyMesh = Res.Bytes("island_qs_gate_energy.csm") != null ? Res.Mesh("island_qs_gate_energy") : null;
            var gateMat = QsGateMaterial();
            var energyMat = gateEnergyMesh != null ? QsGateEnergyMaterial() : null;
            if (gateMesh == null) return;

            float gateMinY = gateMesh.bounds.min.y;
            float pylonHalfSpan = gateMesh.bounds.extents.x > 5.8f ? 5.15f : 4.10f;
            for (int i = 0; i < ClassicIsland.ManifestGates.Count; i++)
            {
                var sp = ClassicIsland.ManifestGates[i];
                float scale = Mathf.Clamp(sp.Scale, 0.7f, 1.6f);

                // Guarantee exact perpendicular alignment across the 10 m Canyon Track spline!
                float gateYaw = sp.Yaw;
                Vector3 tan = sp.Tangent.sqrMagnitude > 0.01f
                    ? new Vector3(sp.Tangent.x, 0f, sp.Tangent.z).normalized
                    : (Quaternion.Euler(0f, sp.Yaw, 0f) * Vector3.forward);
                if (tan.sqrMagnitude > 0.01f)
                    gateYaw = Mathf.Atan2(tan.x, tan.z) * Mathf.Rad2Deg;

                Vector3 pos = ClassicIsland.IslandOrigin + sp.LocalPos;
                // Sample BOTH widened curb-clamping pylons (+-5.15 m) & outer buttresses (+-5.75 m) so ZERO footing floats on 3.2 deg banks!
                if (SampleArchFootprint(sp.LocalPos, gateYaw, scale, pylonHalfSpan, 1.10f,
                    out var cHit, out float minGY, out _, out _, outerButtressHalfSpan: pylonHalfSpan + 0.62f))
                {
                    float maxAllowedY = minGY - 0.35f - gateMinY * scale;
                    pos = new Vector3(cHit.x, Mathf.Min(cHit.y, maxAllowedY), cHit.z);
                }
                else if (ClassicIsland.SampleIslandGround(sp.LocalPos, out var hit, out _))
                {
                    pos = hit;
                }

                // Keep every gate strictly upright laterally (0 deg roll/pitch) with deep -1.15 m foundations absorbing track bank
                var rot = Quaternion.Euler(0f, gateYaw, 0f);
                var go = new GameObject(string.IsNullOrEmpty(sp.Id) ? $"QuicksilverGate_{i + 1}" : sp.Id);
                go.layer = 0;
                go.transform.SetParent(parent, false);
                go.transform.SetPositionAndRotation(pos, rot);
                go.transform.localScale = Vector3.one * scale;

                go.AddComponent<MeshFilter>().sharedMesh = gateMesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = gateMat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                mr.receiveShadows = true;

                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = gateMesh;
                mc.convex = false;
                mc.isTrigger = false;

                // Dual-material glowing cyan inner plasma ring & wing energy conduits
                if (gateEnergyMesh != null && energyMat != null)
                {
                    var eGo = new GameObject("GateEnergyConduit");
                    eGo.layer = 0;
                    eGo.transform.SetParent(go.transform, false);
                    eGo.transform.localPosition = Vector3.zero;
                    eGo.transform.localRotation = Quaternion.identity;
                    eGo.transform.localScale = Vector3.one;
                    eGo.AddComponent<MeshFilter>().sharedMesh = gateEnergyMesh;
                    var emr = eGo.AddComponent<MeshRenderer>();
                    emr.sharedMaterial = energyMat;
                    emr.shadowCastingMode = ShadowCastingMode.Off;
                    emr.receiveShadows = false;
                }

                try
                {
                    var sparkMat = QsGateSparkMaterial();
                    if (sparkMat != null)
                    {
                        Gfx.Sparkles("GateSparks", go.transform, new Vector3(0f, 2.8f, 0f), sparkMat,
                            new Color(0.50f, 0.95f, 1.00f, 1f), new Color(0.95f, 0.98f, 1.00f, 1f),
                            9f, 1.5f, 0.06f, 0.16f, 2.8f, 24, 0.35f);
                    }
                }
                catch { }

                Vector3 rightG = rot * Vector3.right;
                Vector3 lpG = pos - ClassicIsland.IslandOrigin;
                PlacedLandmarkFootprints.Add((new Vector2(lpG.x - rightG.x * pylonHalfSpan * scale, lpG.z - rightG.z * pylonHalfSpan * scale), 1.75f * scale));
                PlacedLandmarkFootprints.Add((new Vector2(lpG.x + rightG.x * pylonHalfSpan * scale, lpG.z + rightG.z * pylonHalfSpan * scale), 1.75f * scale));

                ClassicIslandSpawns.RegisterGate(pos, tan, go.name);
                GateCount++;
            }
        }

        // ------------------------------------------------------------------ native SR2 flora & rocks cloner

        // Verified ConservatoryFields-healthy broad-rooted decor pools (zero inverted-cone floating cypresses;
        // CreateSanitizedTemplate also rejects any broken/magenta shader!)
        static readonly Dictionary<string, string[]> BiomeTreePools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "ShortPalm", "MediumPalm", "YoungCedaroak" },
            ["rad"] = new[] { "GreenPineTree1", "GreenPineTree2", "YoungCedaroak" },
            ["quantum"] = new[] { "YoungCedaroak", "MediumPalm", "GreenPineTree1" },
            ["mosaic"] = new[] { "MediumPalm", "ShortPalm", "YoungCedaroak" },
            ["quicksilver"] = new[] { "YoungCedaroak", "GreenPineTree1", "GreenPineTree2" },
            ["glitch"] = new[] { "GreenPineTree2", "GreenPineTree1", "YoungCedaroak" },
        };

        static readonly Dictionary<string, string[]> BiomeBushPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "EmeraldShrubs", "GoldpetalFlowers", "YellowReefBush" },
            ["rad"] = new[] { "EmeraldShrubs", "AzureGlowShroom", "GreenGrass" },
            ["quantum"] = new[] { "AmberShrubs", "GoldpetalFlowers", "OchrePoppies" },
            ["mosaic"] = new[] { "StarbloomFlowers", "PinkGlowFlowers", "EmeraldShrubs" },
            ["quicksilver"] = new[] { "AzureShrubs", "BlueReefBush", "StarbloomFlowers" },
            ["glitch"] = new[] { "IndigoShrubs", "IndigoFlowers", "TallVioletSwirlShroom", "PinkGlowShroom" },
        };

        static readonly Dictionary<string, string[]> BiomeGrassPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "GreenGrass", "RainbowGrass" },
            ["rad"] = new[] { "GreenGrass", "EmeraldShrubs" },
            ["quantum"] = new[] { "AmberGrass", "GoldpetalFlowers" },
            ["mosaic"] = new[] { "RainbowGrass", "PrismaticGrass", "PinkGrass" },
            ["quicksilver"] = new[] { "AzureGrass", "RainbowGrass" },
            ["glitch"] = new[] { "IndigoGrass", "PrismaticGrass" },
        };

        static readonly Dictionary<string, string[]> BiomeRockPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "CoastalRock", "RockCluster", "SmallBoulder" },
            ["rad"] = new[] { "RockCluster", "RockClump", "SmallBoulder" },
            ["quantum"] = new[] { "SmallBoulder", "RockFragments", "CoastalRock" },
            ["mosaic"] = new[] { "CoastalRock", "RockCluster", "SmallBoulder" },
            ["quicksilver"] = new[] { "CoastalRockPillar", "SharpBoulder", "RockCluster" },
            ["glitch"] = new[] { "SharpBoulder", "RockClump", "CoastalRock" },
        };

        static readonly Dictionary<string, string[]> BiomeCoralPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "CoralColumns", "PinkCoralColumns", "YellowReefBush", "CoastalRock" },
            ["rad"] = new[] { "AzureGlowShroom", "EmeraldShrubs", "RockCluster" },
            ["quantum"] = new[] { "GoldpetalFlowers", "SmallBoulder", "AmberShrubs" },
            ["mosaic"] = new[] { "PinkCoralColumns", "StarbloomFlowers", "CoastalRock" },
            ["quicksilver"] = new[] { "BlueReefBush", "CoastalRockPillar", "SharpBoulder" },
            ["glitch"] = new[] { "TallVioletSwirlShroom", "PinkGlowShroom", "SharpBoulder" },
        };

        static readonly Dictionary<string, string[]> BiomeLanternPools = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cove"] = new[] { "ConservatoryLamp", "LanternBeach" },
            ["rad"] = new[] { "ConservatoryLamp", "LabyrinthStandingLamp" },
            ["quantum"] = new[] { "LabyrinthStandingLamp", "ConservatoryLamp" },
            ["mosaic"] = new[] { "FlowerLamp", "ConservatoryLamp" },
            ["quicksilver"] = new[] { "ElectricLampPillar", "LabyrinthStandingLamp" },
            ["glitch"] = new[] { "ElectricLampPillar", "LabyrinthStandingLamp" },
        };

        internal static string[] PickDecorPool(string biome, string kind)
        {
            string b = string.IsNullOrEmpty(biome) ? "cove" : biome;
            string k = (kind ?? "").ToLowerInvariant();
            if (k.Contains("coral") || k.Contains("reef") || k.Contains("shroom"))
                return BiomeCoralPools.TryGetValue(b, out var ca) && ca.Length > 0 ? ca : BiomeCoralPools["cove"];
            if (k.Contains("cliff") || k.Contains("boulder") || k.Contains("arch") || k.Contains("pillar"))
                return BiomeRockPools.TryGetValue(b, out var ra) && ra.Length > 0 ? ra : BiomeRockPools["cove"];
            var dict = k switch
            {
                "lantern" => BiomeLanternPools,
                "tree" => BiomeTreePools,
                "bush" => BiomeBushPools,
                "grass" => BiomeGrassPools,
                "rock" => BiomeRockPools,
                _ => BiomeBushPools,
            };
            if (dict.TryGetValue(b, out var arr) && arr.Length > 0) return arr;
            return dict["cove"];
        }

        internal static float GetTemplateMinY(string key) =>
            !string.IsNullOrEmpty(key) && _templateMinY.TryGetValue(key, out float v) ? v : 0f;

        internal static float GetTemplateCollarY(string key) =>
            !string.IsNullOrEmpty(key) && _templateCollarY.TryGetValue(key, out float v) ? v : GetTemplateMinY(key);

        internal static float GetTemplateHeight(string key) =>
            !string.IsNullOrEmpty(key) && _templateHeight.TryGetValue(key, out float v) ? v : 2.0f;

        internal static float GetTemplateFootRadius(string key) =>
            !string.IsNullOrEmpty(key) && _templateFootRadius.TryGetValue(key, out float v) ? v : 1.25f;

        internal static bool IsBannedSpireOrTeardropTree(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string nl = name.ToLowerInvariant();
            return nl.Contains("cypress")
                || nl.Contains("fieldstree01")
                || nl.Contains("fieldstree02")
                || nl.Contains("fieldstree03");
        }

        /// <summary>
        /// Measures the lowest local Y where actual mesh vertices have horizontal radius &gt;= minCollarRadius,
        /// so narrow pointed stems/tips are ignored and the solid base collar seats cleanly into sloped terrain.
        /// Falls back to bounds minY when a GPU mesh is non-readable.
        /// </summary>
        internal static float MeasureBaseCollarY(GameObject root, float fallbackMinY, float minCollarRadius = 0.28f)
        {
            if (root == null) return fallbackMinY;
            float rSqMin = minCollarRadius * minCollarRadius;
            float bestY = float.MaxValue;
            var rootInv = root.transform.worldToLocalMatrix;

            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                string nl = mr.gameObject.name.ToLowerInvariant();
                if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3") || nl.Contains("shadow") || nl.Contains("cone"))
                    continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null) continue;
                var sm = mf.sharedMesh;
                if (sm == null) continue;
                try
                {
                    if (!sm.isReadable) continue;
                    var verts = sm.vertices;
                    if (verts == null || verts.Length == 0) continue;
                    var m = rootInv * mr.transform.localToWorldMatrix;
                    int stride = verts.Length > 4096 ? verts.Length / 2048 : 1;
                    for (int i = 0; i < verts.Length; i += stride)
                    {
                        var pt = m.MultiplyPoint3x4(verts[i]);
                        if (pt.x * pt.x + pt.z * pt.z >= rSqMin && pt.y < bestY)
                            bestY = pt.y;
                    }
                }
                catch { }
            }
            return bestY < float.MaxValue * 0.5f ? Mathf.Max(fallbackMinY, bestY) : fallbackMinY;
        }

        internal static bool HasHealthyMaterials(GameObject root)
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
                    var m = mats[i];
                    if (m == null) return false;
                    var sh = m.shader;
                    if (sh == null || !sh.isSupported) return false;
                    string sn = sh.name ?? "";
                    if (sn.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0
                        || sn.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                hasRenderer = true;
            }
            // Disable any ParticleSystemRenderer carrying a stripped/error shader so templates can never emit magenta quads
            foreach (var psr in root.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                if (psr == null) continue;
                var mats = psr.sharedMaterials;
                bool bad = mats == null || mats.Length == 0;
                if (!bad)
                {
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var m = mats[i];
                        if (m == null || !IsShaderHealthy(m.shader)) { bad = true; break; }
                    }
                }
                if (bad)
                {
                    psr.enabled = false;
                    var ps = psr.GetComponent<ParticleSystem>();
                    if (ps != null)
                        try { ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear); } catch { }
                }
            }
            return hasRenderer;
        }

        static void ComputeLocalMetrics(GameObject root, out float minY, out float height, out float footRadius)
        {
            minY = 0f;
            height = 2.0f;
            footRadius = 1.25f;
            if (root == null) return;

            float loY = float.MaxValue, hiY = float.MinValue;
            float maxHorizR = 0f;
            var rootInv = root.transform.worldToLocalMatrix;

            // Measure true MeshFilter.sharedMesh.bounds in template local space (NEVER Renderer.bounds on inactive templates!)
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                string nl = mr.gameObject.name.ToLowerInvariant();
                if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3") || nl.Contains("shadow") || nl.Contains("cone"))
                    continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var b = mf.sharedMesh.bounds;
                var m = rootInv * mr.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                    var pt = m.MultiplyPoint3x4(c);
                    if (pt.y < loY) loY = pt.y;
                    if (pt.y > hiY) hiY = pt.y;
                    float r = Mathf.Sqrt(pt.x * pt.x + pt.z * pt.z);
                    if (r > maxHorizR) maxHorizR = r;
                }
            }
            if (loY >= float.MaxValue * 0.5f)
            {
                // Fallback if every renderer had LOD1/2 in its name
                foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (mr == null || !mr.enabled) continue;
                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    var b = mf.sharedMesh.bounds;
                    var m = rootInv * mr.transform.localToWorldMatrix;
                    for (int i = 0; i < 8; i++)
                    {
                        var c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                        var pt = m.MultiplyPoint3x4(c);
                        if (pt.y < loY) loY = pt.y;
                        if (pt.y > hiY) hiY = pt.y;
                        float r = Mathf.Sqrt(pt.x * pt.x + pt.z * pt.z);
                        if (r > maxHorizR) maxHorizR = r;
                    }
                }
            }

            if (loY < float.MaxValue * 0.5f)
            {
                minY = loY;
                height = Mathf.Max(0.35f, hiY - loY);
                footRadius = Mathf.Clamp(maxHorizR * 0.85f, 0.45f, 4.5f);
            }
        }

        internal static GameObject GetSanitizedDecorTemplate(string decorName)
        {
            if (string.IsNullOrEmpty(decorName) || IsBannedSpireOrTeardropTree(decorName)) return null;
            if (_sanitizedTemplates.TryGetValue(decorName, out var cached))
            {
                if (U.Alive(cached) && HasHealthyMaterials(cached)) return cached;
                if (U.Alive(cached)) { try { Object.Destroy(cached); } catch { } }
                _sanitizedTemplates.Remove(decorName);
            }

            GameObject srcPrefab = null;
            foreach (var gd in Resources.FindObjectsOfTypeAll<GadgetDefinition>())
            {
                if (gd == null || gd.prefab == null) continue;
                if (string.Equals(gd.name, decorName, StringComparison.OrdinalIgnoreCase)) { srcPrefab = gd.prefab; break; }
            }
            if (srcPrefab == null) return null;

            return CreateSanitizedTemplate(decorName, srcPrefab);
        }

        static GameObject CreateSanitizedTemplate(string key, GameObject srcPrefab)
        {
            if (srcPrefab == null) return null;
            if (_templateHolder == null)
            {
                _templateHolder = new GameObject("ClassicSlimes_IslandPropTemplates");
                _templateHolder.SetActive(false);
                Object.DontDestroyOnLoad(_templateHolder);
                _templateHolder.hideFlags = HideFlags.HideAndDontSave;
            }

            try
            {
                // Instantiate inside inactive holder so Gadget / IdHandler / RegionMember Awake() NEVER executes!
                var copy = Object.Instantiate(srcPrefab, _templateHolder.transform);
                copy.name = "Tpl_" + key;
                copy.transform.localPosition = Vector3.zero;
                copy.transform.localRotation = Quaternion.identity;
                copy.transform.localScale = Vector3.one;
                bool wantSolidCol = ShouldHaveSolidCollider(key);
                StripNonVisualComponents(copy, wantSolidCol);
                // Reject any template with missing, unsupported, or Hidden/InternalErrorShader (neon magenta) materials!
                if (!HasHealthyMaterials(copy))
                {
                    if (Diag.Enabled) Log.Warning($"[island] rejected broken-shader template '{key}'");
                    Object.Destroy(copy);
                    return null;
                }
                ComputeLocalMetrics(copy, out float minY, out float height, out float footR);
                float collarY = MeasureBaseCollarY(copy, minY, 0.28f);
                if (wantSolidCol)
                    EnsureSolidCollider(copy, key, minY, height, footR);
                _templateMinY[key] = minY;
                _templateCollarY[key] = collarY;
                _templateHeight[key] = height;
                _templateFootRadius[key] = footR;
                _sanitizedTemplates[key] = copy;
                return copy;
            }
            catch (Exception e)
            {
                Log.Warning($"[island] sanitize template {key}: {e.Message}");
                return null;
            }
        }

        internal static bool ShouldHaveSolidCollider(string keyOrName)
        {
            if (string.IsNullOrEmpty(keyOrName)) return true;
            string nl = keyOrName.ToLowerInvariant();
            if (nl.Contains("lamp") || nl.Contains("lantern") || nl.Contains("shroom") || nl.Contains("mushroom")
                || nl.Contains("bush") || nl.Contains("shrub") || nl.Contains("coral") || nl.Contains("reef") || nl.Contains("fern")
                || nl.Contains("tree") || nl.Contains("palm") || nl.Contains("pine") || nl.Contains("cedar")
                || nl.Contains("bonsai") || nl.Contains("oak") || nl.Contains("rock") || nl.Contains("boulder")
                || nl.Contains("cliff") || nl.Contains("stone") || nl.Contains("pillar"))
                return true;
            if (nl.Contains("flower") || nl.Contains("popp") || nl.Contains("starbloom") || nl.Contains("goldpetal")
                || nl.Contains("grass") || nl.Contains("clover") || nl.Contains("pebble"))
                return false;
            return true;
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
                if (mc != null && mc.sharedMesh == null) continue;
                return true;
            }
            return false;
        }

        static bool HasValidSolidCollider(GameObject root)
        {
            if (root == null) return false;
            var cols = root.GetComponentsInChildren<Collider>(true);
            if (cols == null) return false;
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (c == null || !c.enabled || c.isTrigger) continue;
                var mc = c.TryCast<MeshCollider>();
                if (mc != null && (mc.sharedMesh == null || mc.sharedMesh.vertexCount == 0)) continue;
                return true;
            }
            return false;
        }

        static void EnsureSolidCollider(GameObject root, string key, float minY, float height, float footRadius)
        {
            if (root == null || HasValidSolidCollider(root)) return;

            string nl = (key ?? root.name ?? "").ToLowerInvariant();
            float h = Mathf.Max(0.35f, height);
            float fr = Mathf.Clamp(footRadius, 0.28f, 4.5f);

            if (nl.Contains("tree") || nl.Contains("palm") || nl.Contains("pine") || nl.Contains("cedar") || nl.Contains("bonsai") || nl.Contains("oak"))
            {
                var cap = root.AddComponent<CapsuleCollider>();
                float trunkH = Mathf.Clamp(h * 0.78f, 1.6f, 6.0f);
                float trunkR = Mathf.Clamp(fr * 0.30f, 0.34f, 0.80f);
                cap.center = new Vector3(0f, minY + trunkH * 0.5f, 0f);
                cap.radius = trunkR;
                cap.height = Mathf.Max(trunkH, trunkR * 2.1f);
                cap.direction = 1;
                cap.isTrigger = false;
                cap.enabled = true;
            }
            else if (nl.Contains("shroom") || nl.Contains("mushroom"))
            {
                if (!TryAddPrimaryMeshCollider(root))
                {
                    var stem = root.AddComponent<CapsuleCollider>();
                    float stemR = Mathf.Clamp(fr * 0.38f, 0.24f, 0.75f);
                    stem.center = new Vector3(0f, minY + h * 0.45f, 0f);
                    stem.radius = stemR;
                    stem.height = Mathf.Max(h * 0.85f, stemR * 2.1f);
                    stem.direction = 1;
                    stem.isTrigger = false;
                    var capGo = new GameObject("ShroomCapCollider");
                    capGo.layer = 0;
                    capGo.transform.SetParent(root.transform, false);
                    capGo.transform.localPosition = new Vector3(0f, minY + h * 0.78f, 0f);
                    var sph = capGo.AddComponent<SphereCollider>();
                    sph.radius = Mathf.Clamp(fr * 0.82f, 0.42f, 1.75f);
                    sph.isTrigger = false;
                }
            }
            else if (nl.Contains("bush") || nl.Contains("shrub") || nl.Contains("reef") || nl.Contains("coral"))
            {
                if (h > fr * 2.1f)
                {
                    var cap = root.AddComponent<CapsuleCollider>();
                    float r = Mathf.Clamp(fr * 0.70f, 0.34f, 1.35f);
                    cap.center = new Vector3(0f, minY + h * 0.50f, 0f);
                    cap.radius = r;
                    cap.height = Mathf.Max(h * 0.92f, r * 2.1f);
                    cap.direction = 1;
                    cap.isTrigger = false;
                }
                else
                {
                    var sph = root.AddComponent<SphereCollider>();
                    sph.center = new Vector3(0f, minY + h * 0.48f, 0f);
                    sph.radius = Mathf.Clamp(Mathf.Max(fr * 0.72f, h * 0.42f), 0.38f, 1.85f);
                    sph.isTrigger = false;
                }
            }
            else
            {
                if (!TryAddPrimaryMeshCollider(root))
                {
                    var sph = root.AddComponent<SphereCollider>();
                    sph.center = new Vector3(0f, minY + h * 0.48f, 0f);
                    sph.radius = Mathf.Clamp(Mathf.Max(fr * 0.75f, h * 0.45f), 0.35f, 2.5f);
                    sph.isTrigger = false;
                }
            }

            foreach (var tr in root.GetComponentsInChildren<Transform>(true))
                if (tr != null && tr.gameObject.layer != 0) tr.gameObject.layer = 0;
        }

        static bool TryAddPrimaryMeshCollider(GameObject root)
        {
            if (root == null) return false;
            MeshFilter bestMf = null;
            int bestVerts = 0;
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled) continue;
                string nl = (mr.gameObject.name ?? "").ToLowerInvariant();
                if (nl.Contains("lod1") || nl.Contains("lod2") || nl.Contains("lod3") || nl.Contains("shadow") || nl.Contains("cone"))
                    continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
                int vc = mf.sharedMesh.vertexCount;
                if (vc > bestVerts && vc <= 25000)
                {
                    bestVerts = vc;
                    bestMf = mf;
                }
            }
            if (bestMf == null) return false;
            try
            {
                var mc = bestMf.gameObject.AddComponent<MeshCollider>();
                mc.sharedMesh = bestMf.sharedMesh;
                mc.convex = false;
                mc.isTrigger = false;
                mc.enabled = true;
                bestMf.gameObject.layer = 0;
                return true;
            }
            catch { return false; }
        }

        static void StripNonVisualComponents(GameObject root, bool keepSolidColliders = true)
        {
            if (root == null) return;
            // Remove SR2 helper/interaction/preview children, while preserving any child that holds a genuine solid physics Collider!
            var transforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = transforms.Length - 1; i >= 0; i--)
            {
                var tr = transforms[i];
                if (tr == null || tr == root.transform) continue;
                var go = tr.gameObject;
                int layer = go.layer;
                string nl = go.name.ToLowerInvariant();
                bool isNonSolidHelper = layer == Layers.EnvironmentInteraction
                    || layer == Layers.ActorTrigger || layer == Layers.VacCone || layer == Layers.UI3DElements
                    || nl.Contains("envint") || nl.Contains("environment interaction") || nl.Contains("interactionrenderer")
                    || nl.Contains("preview") || nl.Contains("overlay") || nl.Contains("trigger")
                    || nl.Contains("gadgetsite") || nl.Contains("shadowproxy") || nl.Contains("footprint");
                bool isPlacementOrBlocker = layer == Layers.GadgetPlacement
                    || nl.Contains("blocker") || nl.Contains("placement");

                if (!isNonSolidHelper && !isPlacementOrBlocker) continue;

                if (keepSolidColliders && HasSolidColliderInSubtree(go))
                {
                    // Preserve the solid physics collider on layer 0, but strip any helper/blocker preview MeshRenderer!
                    var hmr = go.GetComponent<MeshRenderer>();
                    if (hmr != null) try { Object.DestroyImmediate(hmr); } catch { }
                    var hmf = go.GetComponent<MeshFilter>();
                    if (hmf != null) try { Object.DestroyImmediate(hmf); } catch { }
                    if (!go.activeSelf) go.SetActive(true);
                    go.layer = 0;
                }
                else
                {
                    try { Object.DestroyImmediate(go); } catch { }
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
                if (c.TryCast<Light>() != null) continue;
                var col = c.TryCast<Collider>();
                if (col != null)
                {
                    var mc = col.TryCast<MeshCollider>();
                    bool emptyMeshCol = mc != null && (mc.sharedMesh == null || mc.sharedMesh.vertexCount == 0);
                    if (!keepSolidColliders || col.isTrigger || emptyMeshCol)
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
            foreach (var tr in root.GetComponentsInChildren<Transform>(true))
            {
                if (tr == null) continue;
                if (tr.gameObject.layer != 0) tr.gameObject.layer = 0;
            }
        }

        static GameObject PickSceneFallbackRock(string biome, int index, out string usedKey)
        {
            string key = "SceneFallbackRock_" + (biome ?? "any") + "_" + (index % 3);
            usedKey = key;
            if (_sanitizedTemplates.TryGetValue(key, out var cached) && cached != null) return cached;

            try
            {
                var cands = new List<GameObject>();
                foreach (var mr in Object.FindObjectsOfType<MeshRenderer>())
                {
                    if (mr == null || !mr.enabled) continue;
                    string sn = mr.gameObject.scene.name ?? "";
                    if (!sn.StartsWith("zoneConservatory", StringComparison.OrdinalIgnoreCase) && !sn.StartsWith("zoneFields", StringComparison.OrdinalIgnoreCase)) continue;
                    string n = mr.gameObject.name.ToLowerInvariant();
                    if (!(n.Contains("rock") || n.Contains("boulder") || n.Contains("stone"))) continue;
                    if (IsBannedSpireOrTeardropTree(n) || n.Contains("proxy") || n.Contains("lod1") || n.Contains("lod2") || n.Contains("collider") || n.Contains("skirt")) continue;
                    var mf = mr.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    var b = mf.sharedMesh.bounds;
                    if (b.size.y < 0.6f || b.size.y > 12f || b.size.x > 12f) continue;
                    cands.Add(mr.gameObject);
                    if (cands.Count >= 18) break;
                }
                if (cands.Count > 0)
                    return CreateSanitizedTemplate(key, cands[index % cands.Count]);
            }
            catch { }
            usedKey = null;
            return null;
        }

        static void PlaceNativeCliffs(Transform parent)
        {
            if (ClassicIsland.ManifestCliffs.Count == 0) return;
            var placedCliffs = new List<(Vector2 pos, float rad)>(ClassicIsland.ManifestCliffs.Count);
            int idx = 0;
            int skippedLip = 0;
            int skippedClear = 0;
            foreach (var sp in ClassicIsland.ManifestCliffs)
            {
                idx++;
                string usedKey = null;
                GameObject tpl = null;
                string biome = string.IsNullOrEmpty(sp.Biome) ? "cove" : sp.Biome;
                string kind = (sp.Kind ?? "cliff_rock").ToLowerInvariant();
                if (!string.IsNullOrEmpty(sp.Kind) && !kind.StartsWith("cliff", StringComparison.Ordinal) && kind != "rock" && kind != "boulder")
                {
                    tpl = GetSanitizedDecorTemplate(sp.Kind);
                    if (tpl != null) usedKey = sp.Kind;
                }
                if (tpl == null)
                {
                    var pool = PickDecorPool(biome, "rock");
                    for (int t = 0; t < pool.Length && tpl == null; t++)
                    {
                        string cand = pool[(idx + t) % pool.Length];
                        tpl = GetSanitizedDecorTemplate(cand);
                        if (tpl != null) usedKey = cand;
                    }
                }
                if (tpl == null)
                    tpl = PickSceneFallbackRock(biome, idx, out usedKey);
                if (tpl == null) continue;

                float scale = Mathf.Clamp(sp.Scale, 0.9f, 3.8f);
                float baseCollarY = GetTemplateCollarY(usedKey) * scale;
                float scaledHeight = GetTemplateHeight(usedKey) * scale;
                float footR = GetTemplateFootRadius(usedKey) * scale;

                // Keep cliff boulders completely off stone temple plazas, cobble paths, Canyon Track, portal pads, Map Nodes & landmarks!
                float lx = sp.LocalPos.x, lz = sp.LocalPos.z;
                if (ClassicIsland.IsPointOnStonePlaza(lx, lz, footR * 0.55f)
                    || ClassicIsland.MinDistToPathsXZ(lx, lz) < footR + 2.65f
                    || ClassicIsland.MinDistToTrackXZ(lx, lz) < footR + 5.75f
                    || (new Vector2(lx - ClassicIsland.LocalArrivalPortal.x, lz - ClassicIsland.LocalArrivalPortal.z)).sqrMagnitude < (footR + 14.5f) * (footR + 14.5f))
                {
                    skippedClear++;
                    continue;
                }
                bool blocked = false;
                for (int m = 0; m < ClassicIsland.ManifestMapNodes.Count; m++)
                {
                    var mn = ClassicIsland.ManifestMapNodes[m].LocalPos;
                    float md = footR + 5.2f;
                    if ((lx - mn.x) * (lx - mn.x) + (lz - mn.z) * (lz - mn.z) < md * md) { blocked = true; break; }
                }
                if (!blocked)
                {
                    for (int l = 0; l < PlacedLandmarkFootprints.Count; l++)
                    {
                        var lm = PlacedLandmarkFootprints[l];
                        float md = footR + lm.rad + 0.65f;
                        if ((lx - lm.pos.x) * (lx - lm.pos.x) + (lz - lm.pos.y) * (lz - lm.pos.y) < md * md) { blocked = true; break; }
                    }
                }
                if (!blocked)
                {
                    for (int c = 0; c < placedCliffs.Count; c++)
                    {
                        var pc = placedCliffs[c];
                        float md = (footR + pc.rad) * 0.58f;
                        if ((lx - pc.pos.x) * (lx - pc.pos.x) + (lz - pc.pos.y) * (lz - pc.pos.y) < md * md) { blocked = true; break; }
                    }
                }
                if (blocked)
                {
                    skippedClear++;
                    continue;
                }

                // Sample center + 8 perimeter points on TerrainCollider across the scaled boulder footprint
                if (!SampleFootprint9(sp.LocalPos, footR,
                    out var cHit, out float minGY, out _, out var avgNrm, out int hitCount))
                    continue;
                if (cHit.y < ClassicIsland.IslandOrigin.y - 2.0f) continue;

                // Reject extreme razor-lip boulders whose downhill drop exceeds 52% of the rock's height
                if (hitCount < 5 || (cHit.y - minGY) > 0.52f * scaledHeight)
                {
                    skippedLip++;
                    continue;
                }

                // Seat the solid base collar strictly at minGroundY - 0.35 m so ZERO downhill air gaps
                // or narrow bottom spikes ever show, and cap natural rock tilt to <= 22 deg!
                float seatedY = (minGY - 0.35f) - baseCollarY;
                Vector3 pos = new Vector3(cHit.x, seatedY, cHit.z);
                Quaternion rawSlopeRot = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(Vector3.up, avgNrm), 0.42f);
                Quaternion slopeRot = Quaternion.RotateTowards(Quaternion.identity, rawSlopeRot, 22f);
                Quaternion finalRot = slopeRot * Quaternion.Euler(0f, sp.Yaw, 0f);

                var inst = Object.Instantiate(tpl, parent);
                inst.name = string.IsNullOrEmpty(sp.Id) ? $"Cliff_{biome}_{idx}" : sp.Id;
                inst.transform.SetPositionAndRotation(pos, finalRot);
                inst.transform.localScale = Vector3.one * scale;
                inst.SetActive(true);
                placedCliffs.Add((new Vector2(lx, lz), footR));
                CliffCount++;
            }
            if (skippedLip > 0 || skippedClear > 0)
                Log.Msg($"[island] cliff boulders placed={CliffCount}, skippedLip={skippedLip}, skippedClearance={skippedClear}");
        }

        // ------------------------------------------------------------------ Automated 3D Placement, Grounding & Visual Beauty Scanner (islandaudit)

        sealed class AuditItem
        {
            public int RootId;
            public string Name;
            public string Category;
            public Transform Tr;
            public bool IsArch;
            public bool IsConservatory;
            public bool IsSpan;
            public float LocalSpanHalf;
            public float LocalPillarR;
            public float LocalMinY;
            public float LocalMaxY;
            public float LocalFootR;
            public float WorldMinY;
            public float WorldMaxY;
            public float WorldFootR;
            public Vector3 LocalPos;
            public float TiltDeg;
            public float MaxCornerGap;
            public float ExposedH;
            public float ExpectedH;
            public bool HasGround;
            public float GateOffCenter;
            public float GateYawErr;
            public string ExtraNote;
        }

        sealed class SolidFootprint
        {
            public int RootId;
            public string Name;
            public string Category;
            public Vector2 PosXZ;
            public float Radius;
            public bool IsNaturalOnly;
        }

        static readonly HashSet<string> BuiltinPrimitiveMeshNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Cube", "Sphere", "Cylinder", "Capsule", "Plane", "Quad"
        };

        public static string RunIslandAudit()
        {
            if (!ClassicIsland.IsIslandBuilt || ClassicIsland.IslandRoot == null)
                return "islandaudit: Classic Island is not built (load ConservatoryFields first)";

            Physics.SyncTransforms();

            var ic = CultureInfo.InvariantCulture;
            Vector3 origin = ClassicIsland.IslandOrigin;
            var items = new List<AuditItem>(512);
            var seenRoots = new HashSet<IntPtr>();
            var catCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            int nextRootId = 1;

            void RegisterCandidate(Transform tr, string groupHint, bool isConservatory)
            {
                if (tr == null || !seenRoots.Add(tr.Pointer)) return;
                string cat = ClassifyAuditObject(tr, groupHint, out bool isArch, out bool isSpan, out float spanHalf, out float pillarR);
                if (!MeasureAuditGeometry(tr, cat, out float lMinY, out float lMaxY, out float lFootR, out float lFullR, out float wMinY, out float wMaxY, out int meshCnt))
                    return;
                if (meshCnt == 0) return;

                if (cat == "QsGate")
                    spanHalf = lFullR > 5.8f ? 5.15f : 4.10f;

                float scaleApprox = Mathf.Max(0.01f, Mathf.Max(Mathf.Abs(tr.lossyScale.x), Mathf.Abs(tr.lossyScale.z)));
                float worldFootR = lFootR * scaleApprox;
                if (isSpan) worldFootR = pillarR * scaleApprox;

                var it = new AuditItem
                {
                    RootId = nextRootId++,
                    Name = tr.name ?? cat,
                    Category = cat,
                    Tr = tr,
                    IsArch = isArch,
                    IsConservatory = isConservatory,
                    IsSpan = isSpan,
                    LocalSpanHalf = spanHalf,
                    LocalPillarR = pillarR,
                    LocalMinY = lMinY,
                    LocalMaxY = lMaxY,
                    LocalFootR = lFootR,
                    WorldMinY = wMinY,
                    WorldMaxY = wMaxY,
                    WorldFootR = worldFootR,
                    LocalPos = tr.position - origin,
                    TiltDeg = Vector3.Angle(tr.up, Vector3.up),
                    ExpectedH = Mathf.Max(0.01f, wMaxY - wMinY),
                };
                items.Add(it);
                catCounts[cat] = catCounts.TryGetValue(cat, out int c) ? c + 1 : 1;
            }

            // 1. Collect Conservatory Portal + Island objects across all containers & 8x8 streamed chunks (active + inactive!)
            if (ClassicIsland.ConservatoryPortalRoot != null)
                RegisterCandidate(ClassicIsland.ConservatoryPortalRoot.transform, "Portal", true);

            int curbVerts = 0, curbTris = 0;
            var rootTr = ClassicIsland.IslandRoot.transform;
            for (int i = 0; i < rootTr.childCount; i++)
            {
                var ch = rootTr.GetChild(i);
                if (ch == null) continue;
                string cn = ch.name ?? "";
                if (string.Equals(cn, "ClassicIsland_ReturnPortal", StringComparison.OrdinalIgnoreCase))
                {
                    RegisterCandidate(ch, "Portal", false);
                }
                else if (string.Equals(cn, "ClassicIsland_StoneCurbs", StringComparison.OrdinalIgnoreCase))
                {
                    var cmf = ch.GetComponent<MeshFilter>();
                    if (cmf != null && cmf.sharedMesh != null)
                    {
                        curbVerts = cmf.sharedMesh.vertexCount;
                        curbTris = cmf.sharedMesh.triangles != null ? cmf.sharedMesh.triangles.Length / 3 : 0;
                    }
                }
                else if (string.Equals(cn, "Landmarks", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cn, "QuicksilverGates", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cn, "NativeCliffs", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cn, "FoodGroves", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cn, "MapNodes", StringComparison.OrdinalIgnoreCase))
                {
                    for (int k = 0; k < ch.childCount; k++)
                        RegisterCandidate(ch.GetChild(k), cn, false);
                }
                else if (string.Equals(cn, "ClassicIsland_FoliageStreamer", StringComparison.OrdinalIgnoreCase))
                {
                    for (int k = 0; k < ch.childCount; k++)
                    {
                        var sub = ch.GetChild(k);
                        if (sub == null) continue;
                        string sn = sub.name ?? "";
                        if (string.Equals(sn, "Foliage_Tier0_Horizon", StringComparison.OrdinalIgnoreCase)
                            || sn.EndsWith("_Mid", StringComparison.OrdinalIgnoreCase))
                        {
                            for (int m = 0; m < sub.childCount; m++)
                                RegisterCandidate(sub.GetChild(m), sn, false);
                        }
                    }
                }
            }

            // 2. Run Check 1 (4-Corner / Twin-Pillar Grounding & Overly Buried) + Check 2 (Architectural Uprightness, Gate Alignment & Solid Colliders)
            var floatingIssues = new List<string>();
            var buriedIssues = new List<string>();
            var crookedIssues = new List<string>();
            var gateIssues = new List<string>();
            var missingColliderIssues = new List<string>();
            var gateRows = new List<string>();
            var portalRows = new List<string>();

            var solidFootprints = new List<SolidFootprint>(items.Count + 32);

            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var tr = it.Tr;

                // Solid physics collider check for every Tree, GroveTree, Mushroom, Bush, CliffRock & Landmark/Architecture
                if (RequiresSolidColliderCategory(it.Category))
                {
                    CountSolidCollidersForAudit(tr.gameObject, out int solidCols, out int wrongLayerCols);
                    if (solidCols == 0)
                    {
                        missingColliderIssues.Add($"  [NoSolidCollider] [{it.Category}] {it.Name} local=({it.LocalPos.x.ToString("F1", ic)},{it.LocalPos.y.ToString("F2", ic)},{it.LocalPos.z.ToString("F1", ic)})");
                    }
                    else if (wrongLayerCols > 0)
                    {
                        missingColliderIssues.Add($"  [WrongColliderLayer] [{it.Category}] {it.Name} solidCols={solidCols} wrongLayer={wrongLayerCols} local=({it.LocalPos.x.ToString("F1", ic)},{it.LocalPos.y.ToString("F2", ic)},{it.LocalPos.z.ToString("F1", ic)})");
                    }
                }

                // Architectural uprightness check (> 5.0 deg)
                if (it.IsArch && it.TiltDeg > 5.0f)
                {
                    crookedIssues.Add($"  [{it.Category}] {it.Name} tilt={it.TiltDeg.ToString("F2", ic)}deg at local=({it.LocalPos.x.ToString("F1", ic)},{it.LocalPos.y.ToString("F1", ic)},{it.LocalPos.z.ToString("F1", ic)})");
                }

                // 4-corner or 8-corner twin-pillar base raycast check
                float maxGap = float.MinValue;
                int cornerHits = 0;
                if (it.IsSpan)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        for (int sx = -1; sx <= 1; sx += 2)
                        {
                            for (int sz = -1; sz <= 1; sz += 2)
                            {
                                Vector3 localCorner = new Vector3(side * it.LocalSpanHalf + sx * it.LocalPillarR, it.LocalMinY, sz * it.LocalPillarR);
                                Vector3 worldCorner = tr.TransformPoint(localCorner);
                                if (RaycastAuditGround(worldCorner, it.IsConservatory, out float gy))
                                {
                                    float gap = worldCorner.y - gy;
                                    if (gap > maxGap) maxGap = gap;
                                    cornerHits++;
                                }
                            }
                        }
                    }
                }
                else
                {
                    float cornerR = it.Category == "Portal"
                        ? (it.IsConservatory ? 3.80f : 2.60f)
                        : Mathf.Max(0.18f, it.LocalFootR);
                    float diag = cornerR * 0.70710678f;
                    for (int sx = -1; sx <= 1; sx += 2)
                    {
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 worldCorner = tr.TransformPoint(new Vector3(sx * diag, it.LocalMinY, sz * diag));
                            if (RaycastAuditGround(worldCorner, it.IsConservatory, out float gy))
                            {
                                float gap = worldCorner.y - gy;
                                if (gap > maxGap) maxGap = gap;
                                cornerHits++;
                            }
                        }
                    }

                    // Conservatory Portal: also verify front bottom step (Step 5 apron at z=-0.74, forward=+6.55m)
                    if (it.IsConservatory && it.Category == "Portal")
                    {
                        float stepMaxGap = float.MinValue;
                        float stepMinClear = float.MaxValue;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            Vector3 stepPt = tr.TransformPoint(new Vector3(side * 1.95f, -0.74f, 6.55f));
                            if (RaycastAuditGround(stepPt, true, out float sgy))
                            {
                                float sg = stepPt.y - sgy;
                                if (sg > stepMaxGap) stepMaxGap = sg;
                                float topClear = (tr.position.y - 0.66f) - sgy;
                                if (topClear < stepMinClear) stepMinClear = topClear;
                            }
                        }
                        if (stepMaxGap > float.MinValue * 0.5f)
                        {
                            it.ExtraNote = $"step5Gap={stepMaxGap.ToString("F2", ic)}m step5TopClear={stepMinClear.ToString("F2", ic)}m";
                            if (stepMaxGap > 0.12f)
                                floatingIssues.Add($"  [PortalStairs] {it.Name} Step5 floating gap={stepMaxGap.ToString("F2", ic)}m at world=({tr.position.x.ToString("F1", ic)},{tr.position.y.ToString("F2", ic)},{tr.position.z.ToString("F1", ic)})");
                        }
                    }
                }

                it.MaxCornerGap = cornerHits > 0 ? maxGap : 0f;
                if (cornerHits > 0 && maxGap > 0.04f)
                {
                    floatingIssues.Add($"  [{it.Category}] {it.Name} maxCornerGap=+{maxGap.ToString("F3", ic)}m (hits={cornerHits}) local=({it.LocalPos.x.ToString("F1", ic)},{it.LocalPos.y.ToString("F2", ic)},{it.LocalPos.z.ToString("F1", ic)}) footR={it.WorldFootR.ToString("F2", ic)}m");
                }

                // Center buried check
                if (RaycastAuditGround(tr.position, it.IsConservatory, out float centerGy))
                {
                    it.HasGround = true;
                    it.ExposedH = it.WorldMaxY - centerGy;
                    bool checkBuried = it.Category != "GroveBed" && it.Category != "Flower" && it.Category != "Bush" && it.Category != "Mushroom" && it.ExpectedH >= 0.75f;
                    if (checkBuried && (it.ExposedH < 0.25f || (it.ExpectedH >= 1.5f && it.ExposedH < it.ExpectedH * 0.30f)))
                    {
                        buriedIssues.Add($"  [{it.Category}] {it.Name} exposed={it.ExposedH.ToString("F2", ic)}m/{it.ExpectedH.ToString("F2", ic)}m ({(100f * it.ExposedH / it.ExpectedH).ToString("F0", ic)}%) local=({it.LocalPos.x.ToString("F1", ic)},{it.LocalPos.y.ToString("F2", ic)},{it.LocalPos.z.ToString("F1", ic)})");
                    }
                }

                // Portal summary table
                if (it.Category == "Portal")
                {
                    portalRows.Add($"  {it.Name} world=({tr.position.x.ToString("F2", ic)},{tr.position.y.ToString("F2", ic)},{tr.position.z.ToString("F2", ic)}) tilt={it.TiltDeg.ToString("F2", ic)}deg baseGap={it.MaxCornerGap.ToString("F3", ic)}m exposed={it.ExposedH.ToString("F2", ic)}m {it.ExtraNote}");
                }

                // Quicksilver Gate track alignment check
                if (it.Category == "QsGate")
                {
                    bool onTrack = ClassicIsland.TryGetNearestTrackFlow(tr.position, out var tc, out var tt, 24f);
                    float offC = onTrack ? Vector2.Distance(new Vector2(tr.position.x, tr.position.z), new Vector2(tc.x, tc.z)) : 99f;
                    Vector3 gFwd = new Vector3(tr.forward.x, 0f, tr.forward.z);
                    float yawErr = 99f;
                    if (onTrack && gFwd.sqrMagnitude > 1e-4f && tt.sqrMagnitude > 1e-4f)
                    {
                        float dot = Mathf.Clamp(Mathf.Abs(Vector3.Dot(gFwd.normalized, tt.normalized)), 0f, 1f);
                        yawErr = Mathf.Acos(dot) * Mathf.Rad2Deg;
                    }
                    it.GateOffCenter = offC;
                    it.GateYawErr = yawErr;
                    gateRows.Add($"  {it.Name} local=({it.LocalPos.x.ToString("F1", ic)},{it.LocalPos.y.ToString("F1", ic)},{it.LocalPos.z.ToString("F1", ic)}) offCenter={offC.ToString("F2", ic)}m yawErr={yawErr.ToString("F2", ic)}deg tilt={it.TiltDeg.ToString("F2", ic)}deg pillarGap={it.MaxCornerGap.ToString("F3", ic)}m");
                    if (!onTrack || offC > 0.75f || yawErr > 3.0f)
                    {
                        gateIssues.Add($"  [QsGate] {it.Name} offCenter={offC.ToString("F2", ic)}m yawErr={yawErr.ToString("F2", ic)}deg local=({it.LocalPos.x.ToString("F1", ic)},{it.LocalPos.y.ToString("F1", ic)},{it.LocalPos.z.ToString("F1", ic)})");
                    }
                }

                // Collect solid footprints on the island for Check 3 (overlaps + road/track/portal/node encroachment)
                if (!it.IsConservatory && it.Category != "Flower" && it.Category != "Bush" && it.Category != "Mushroom")
                {
                    bool natOnly = it.Category == "Tree" || it.Category == "CliffRock";
                    if (it.IsSpan)
                    {
                        float pr = Mathf.Clamp(it.WorldFootR, 0.55f, 1.85f);
                        for (int side = -1; side <= 1; side += 2)
                        {
                            Vector3 pw = tr.TransformPoint(new Vector3(side * it.LocalSpanHalf, 0f, 0f)) - origin;
                            solidFootprints.Add(new SolidFootprint
                            {
                                RootId = it.RootId,
                                Name = it.Name + (side < 0 ? "[L]" : "[R]"),
                                Category = it.Category,
                                PosXZ = new Vector2(pw.x, pw.z),
                                Radius = pr,
                                IsNaturalOnly = false,
                            });
                        }
                    }
                    else if (it.WorldFootR >= 0.35f)
                    {
                        float sr = it.Category == "Tree"
                            ? Mathf.Clamp(it.WorldFootR, 0.42f, 0.85f)
                            : it.Category == "GroveTree"
                                ? Mathf.Clamp(it.WorldFootR, 0.55f, 1.25f)
                                : Mathf.Clamp(it.WorldFootR, 0.35f, 3.20f);
                        solidFootprints.Add(new SolidFootprint
                        {
                            RootId = it.RootId,
                            Name = it.Name,
                            Category = it.Category,
                            PosXZ = new Vector2(it.LocalPos.x, it.LocalPos.z),
                            Radius = sr,
                            IsNaturalOnly = natOnly,
                        });
                    }
                }
            }

            // 3. Check 3 — Pairwise Overlaps & Path / Track / Portal / MapNode Encroachment
            var overlapIssues = new List<string>();
            var encroachIssues = new List<string>();

            for (int i = 0; i < solidFootprints.Count; i++)
            {
                var a = solidFootprints[i];
                for (int j = i + 1; j < solidFootprints.Count; j++)
                {
                    var b = solidFootprints[j];
                    if (a.RootId == b.RootId) continue;
                    float dx = a.PosXZ.x - b.PosXZ.x;
                    float dz = a.PosXZ.y - b.PosXZ.y;
                    float factor = (a.IsNaturalOnly && b.IsNaturalOnly) ? 0.48f : 0.60f;
                    float minD = (a.Radius + b.Radius) * factor;
                    if (dx * dx + dz * dz < minD * minD)
                    {
                        float dist = Mathf.Sqrt(dx * dx + dz * dz);
                        overlapIssues.Add($"  [{a.Category}] {a.Name} <-> [{b.Category}] {b.Name} dist={dist.ToString("F2", ic)}m < min={minD.ToString("F2", ic)}m at local=({a.PosXZ.x.ToString("F1", ic)},{a.PosXZ.y.ToString("F1", ic)})");
                    }
                }

                // Encroachment checks (skip structures explicitly designed to sit on/over pads & corridors)
                if (a.Category == "Portal" || a.Category == "MapNode" || a.Category == "RuinArch" || a.Category == "QsGate")
                    continue;

                float trackD = ClassicIsland.MinDistToTrackXZ(a.PosXZ.x, a.PosXZ.y);
                if (trackD < 5.05f)
                {
                    encroachIssues.Add($"  [Track] [{a.Category}] {a.Name} dist={trackD.ToString("F2", ic)}m < 5.05m local=({a.PosXZ.x.ToString("F1", ic)},{a.PosXZ.y.ToString("F1", ic)})");
                }

                float pathD = ClassicIsland.MinDistToPathsXZ(a.PosXZ.x, a.PosXZ.y);
                float pathLim = (a.Category == "Waypost" || a.Category == "Lamp") ? 1.95f : 2.25f;
                if (pathD < pathLim)
                {
                    encroachIssues.Add($"  [Path] [{a.Category}] {a.Name} dist={pathD.ToString("F2", ic)}m < {pathLim.ToString("F2", ic)}m local=({a.PosXZ.x.ToString("F1", ic)},{a.PosXZ.y.ToString("F1", ic)})");
                }

                float dSpawn = Vector2.Distance(a.PosXZ, new Vector2(ClassicIsland.LocalArrivalSpawn.x, ClassicIsland.LocalArrivalSpawn.z));
                float dPortal = Vector2.Distance(a.PosXZ, new Vector2(ClassicIsland.LocalArrivalPortal.x, ClassicIsland.LocalArrivalPortal.z));
                if (dSpawn < 4.0f || dPortal < 5.5f)
                {
                    encroachIssues.Add($"  [PortalPad] [{a.Category}] {a.Name} dSpawn={dSpawn.ToString("F2", ic)}m dPortal={dPortal.ToString("F2", ic)}m local=({a.PosXZ.x.ToString("F1", ic)},{a.PosXZ.y.ToString("F1", ic)})");
                }

                for (int m = 0; m < ClassicIsland.ManifestMapNodes.Count; m++)
                {
                    var mn = ClassicIsland.ManifestMapNodes[m];
                    float dNode = Vector2.Distance(a.PosXZ, new Vector2(mn.LocalPos.x, mn.LocalPos.z));
                    if (dNode < 2.6f)
                    {
                        encroachIssues.Add($"  [MapNode:{mn.Id}] [{a.Category}] {a.Name} dist={dNode.ToString("F2", ic)}m < 2.60m local=({a.PosXZ.x.ToString("F1", ic)},{a.PosXZ.y.ToString("F1", ic)})");
                    }
                }
            }

            // 4. Check 4 — Renderer, Mesh, Material, Shader & Visible Primitive Health across EVERY renderer (active + inactive!)
            int totalRenderers = 0;
            var badRendererIssues = new List<string>();
            var primitiveIssues = new List<string>();

            void ScanRenderers(GameObject scanRoot, string label)
            {
                if (scanRoot == null) return;
                var rends = scanRoot.GetComponentsInChildren<Renderer>(true);
                if (rends == null) return;
                for (int i = 0; i < rends.Length; i++)
                {
                    var r = rends[i];
                    if (r == null) continue;
                    var psr = r.TryCast<ParticleSystemRenderer>();
                    if (psr != null && !psr.enabled) continue;
                    totalRenderers++;

                    string path = GetShortHierarchyPath(r.transform, scanRoot.transform, label);
                    try
                    {
                        var mr = r.TryCast<MeshRenderer>();
                        if (mr != null && mr.enabled)
                        {
                            var mf = mr.GetComponent<MeshFilter>();
                            var sm = mf != null ? mf.sharedMesh : null;
                            if (sm == null || sm.vertexCount == 0)
                            {
                                badRendererIssues.Add($"  [NullOrEmptyMesh] {path}");
                            }
                            else
                            {
                                string mn = sm.name ?? "";
                                if (BuiltinPrimitiveMeshNames.Contains(mn))
                                {
                                    string nl = (r.gameObject.name ?? "").ToLowerInvariant();
                                    bool allowedVfxQuad = string.Equals(mn, "Quad", StringComparison.OrdinalIgnoreCase)
                                        && (nl.Contains("vortex") || nl.Contains("glow") || nl.Contains("ring") || nl.Contains("spark") || nl.Contains("beam") || nl.Contains("vfx"));
                                    if (!allowedVfxQuad)
                                        primitiveIssues.Add($"  [Primitive:{mn}] {path}");
                                }
                            }
                        }

                        if (!r.enabled) continue;
                        var mats = r.sharedMaterials;
                        if (mats == null || mats.Length == 0)
                        {
                            badRendererIssues.Add($"  [NoMaterials] {path}");
                        }
                        else
                        {
                            for (int m = 0; m < mats.Length; m++)
                            {
                                var mat = mats[m];
                                if (mat == null)
                                {
                                    badRendererIssues.Add($"  [NullMaterial[{m}]] {path}");
                                    continue;
                                }
                                var sh = mat.shader;
                                string sn = sh != null ? (sh.name ?? "") : "NULL";
                                if (sh == null || !sh.isSupported
                                    || sn.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0
                                    || sn.StartsWith("Hidden/", StringComparison.OrdinalIgnoreCase))
                                {
                                    badRendererIssues.Add($"  [BadShader:{sn}] mat='{mat.name}' on {path}");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        badRendererIssues.Add($"  [ScanException] {path}: {ex.Message}");
                    }
                }
            }

            ScanRenderers(ClassicIsland.IslandRoot, "Island");
            ScanRenderers(ClassicIsland.ConservatoryPortalRoot, "ConsPortal");

            // 5. Write detailed audit report to UserData\ClassicSlimes\island_audit.txt
            string outPath = Path.Combine(Diag.Dir, "island_audit.txt");
            var sb = new StringBuilder(8192);
            sb.AppendLine($"=== Classic Island 3D Placement & Visual Beauty Audit ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
            sb.AppendLine($"Origin: ({origin.x.ToString("F1", ic)}, {origin.y.ToString("F1", ic)}, {origin.z.ToString("F1", ic)})  Radius: {ClassicIsland.IslandRadius.ToString("F0", ic)}m  Curbs: {curbVerts}v/{curbTris}t");
            sb.AppendLine($"AuditedObjects: {items.Count}  TotalRenderers: {totalRenderers}");
            sb.AppendLine("Categories: " + string.Join(", ", catCounts.Select(kv => $"{kv.Key}={kv.Value}")));
            sb.AppendLine($"SUMMARY: floating={floatingIssues.Count} buried={buriedIssues.Count} crooked={crookedIssues.Count} gateErr={gateIssues.Count} overlaps={overlapIssues.Count} encroach={encroachIssues.Count} badRenderers={badRendererIssues.Count} primitives={primitiveIssues.Count} MissingSolidColliders={missingColliderIssues.Count}");
            sb.AppendLine();

            void WriteSection(string title, List<string> lines)
            {
                sb.AppendLine($"--- {title} ({lines.Count}) ---");
                if (lines.Count == 0) sb.AppendLine("  (none - PASS)");
                else for (int i = 0; i < lines.Count; i++) sb.AppendLine(lines[i]);
                sb.AppendLine();
            }

            WriteSection("PORTALS", portalRows);
            WriteSection("QUICKSILVER GATES", gateRows);
            WriteSection("FLOATING BASE CORNERS (gap > 0.04m)", floatingIssues);
            WriteSection("OVERLY BURIED OBJECTS", buriedIssues);
            WriteSection("CROOKED ARCHITECTURAL STRUCTURES (tilt > 5.0 deg)", crookedIssues);
            WriteSection("MISALIGNED QUICKSILVER GATES (offCenter > 0.75m or yawErr > 3.0 deg)", gateIssues);
            WriteSection("MISSING SOLID COLLIDERS (Tree / GroveTree / Mushroom / Bush / Landmarks)", missingColliderIssues);
            WriteSection("PAIRWISE SOLID PROP OVERLAPS", overlapIssues);
            WriteSection("PATH / TRACK / PORTAL / MAPNODE ENCROACHMENTS", encroachIssues);
            WriteSection("BROKEN RENDERERS / NULL MESH / MISSING OR ERROR SHADERS", badRendererIssues);
            WriteSection("VISIBLE UNITY BUILT-IN PRIMITIVE MESHES", primitiveIssues);

            try
            {
                Directory.CreateDirectory(Diag.Dir);
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception e)
            {
                Log.Warning("[islandaudit] failed writing report: " + e.Message);
            }

            string summary = $"islandaudit: objects={items.Count} renderers={totalRenderers} | floating={floatingIssues.Count} buried={buriedIssues.Count} crooked={crookedIssues.Count} gateErr={gateIssues.Count} missingCol={missingColliderIssues.Count} overlaps={overlapIssues.Count} encroach={encroachIssues.Count} badMat={badRendererIssues.Count} prims={primitiveIssues.Count} -> {outPath}";
            return summary;
        }

        static bool RequiresSolidColliderCategory(string cat) =>
            cat == "Tree" || cat == "GroveTree" || cat == "Mushroom" || cat == "Bush"
            || cat == "CliffRock" || cat == "Monolith" || cat == "RuinArch"
            || cat == "Waypost" || cat == "QsGate" || cat == "Portal"
            || cat == "MapNode" || cat == "Crystal" || cat == "Lamp";

        static void CountSolidCollidersForAudit(GameObject root, out int solidCount, out int wrongLayerCount)
        {
            solidCount = 0;
            wrongLayerCount = 0;
            if (root == null) return;
            var cols = root.GetComponentsInChildren<Collider>(true);
            if (cols == null) return;
            var rootTr = root.transform;
            for (int i = 0; i < cols.Length; i++)
            {
                var c = cols[i];
                if (c == null || !c.enabled || c.isTrigger) continue;
                bool locallyActive = true;
                for (var cur = c.transform; cur != null && cur != rootTr; cur = cur.parent)
                {
                    if (!cur.gameObject.activeSelf) { locallyActive = false; break; }
                }
                if (!locallyActive) continue;
                var mc = c.TryCast<MeshCollider>();
                if (mc != null && (mc.sharedMesh == null || mc.sharedMesh.vertexCount == 0)) continue;
                solidCount++;
                if (c.gameObject.layer != 0) wrongLayerCount++;
            }
        }

        static bool RaycastAuditGround(Vector3 worldPos, bool isConservatory, out float groundY)
        {
            groundY = 0f;
            if (isConservatory)
            {
                if (ClassicIsland.RaycastWorldGroundExcludingMod(new Vector3(worldPos.x, worldPos.y + 12f, worldPos.z), 36f, out var ch))
                {
                    groundY = ch.point.y;
                    return true;
                }
                return false;
            }
            if (ClassicIsland.TerrainCollider != null)
            {
                var ray = new Ray(new Vector3(worldPos.x, ClassicIsland.IslandOrigin.y + 140f, worldPos.z), Vector3.down);
                if (ClassicIsland.TerrainCollider.Raycast(ray, out var th, 200f))
                {
                    groundY = th.point.y;
                    return true;
                }
            }
            return false;
        }

        static string ClassifyAuditObject(Transform tr, string groupHint, out bool isArch, out bool isSpan, out float spanHalf, out float pillarR)
        {
            isArch = false;
            isSpan = false;
            spanHalf = 0f;
            pillarR = 0.8f;

            if (string.Equals(groupHint, "Portal", StringComparison.OrdinalIgnoreCase))
            {
                isArch = true;
                return "Portal";
            }
            if (string.Equals(groupHint, "MapNodes", StringComparison.OrdinalIgnoreCase))
            {
                isArch = true;
                return "MapNode";
            }
            string nl = (tr.name ?? "").ToLowerInvariant();
            if (string.Equals(groupHint, "FoodGroves", StringComparison.OrdinalIgnoreCase))
            {
                bool isTree = nl.Contains("lemon") || nl.Contains("pogo") || nl.Contains("cuberry");
                if (!isTree)
                {
                    for (int i = 0; i < tr.childCount; i++)
                    {
                        string cn = (tr.GetChild(i).name ?? "").ToLowerInvariant();
                        if (cn.Contains("lemon") || cn.Contains("pogo") || cn.Contains("cuberry") || cn.Contains("planter"))
                        {
                            isTree = true;
                            break;
                        }
                    }
                }
                return isTree ? "GroveTree" : "GroveBed";
            }

            string mnl = "";
            var mf0 = tr.GetComponent<MeshFilter>();
            if (mf0 != null && mf0.sharedMesh != null) mnl = (mf0.sharedMesh.name ?? "").ToLowerInvariant();

            if (nl.Contains("qs_gate") || nl.Contains("quicksilvergate") || mnl.Contains("island_qs_gate"))
            {
                isArch = true; isSpan = true; spanHalf = 5.15f; pillarR = 0.72f;
                return "QsGate";
            }
            if (nl.Contains("ruin_arch") || nl.Contains("ruinarch") || mnl.Contains("island_ruin_arch"))
            {
                isArch = true; isSpan = true; spanHalf = 3.60f; pillarR = 0.85f;
                return "RuinArch";
            }
            if (nl.Contains("monolith") || nl.Contains("mono_") || mnl.Contains("island_ruin_monolith"))
            {
                isArch = true;
                return "Monolith";
            }
            if (nl.Contains("waypost") || nl.Contains("signpost") || nl.StartsWith("wp_", StringComparison.Ordinal) || mnl.Contains("island_waypost"))
            {
                isArch = true;
                return "Waypost";
            }
            if (nl.Contains("lamp") || nl.Contains("lantern"))
            {
                isArch = true;
                return "Lamp";
            }
            if (nl.Contains("crystal") || nl.Contains("spire") || mnl.Contains("island_crystal"))
                return "Crystal";

            // Inspect child object & mesh tokens too so generic foliage wrappers (Flora_*, BiomeFlora_*, RoadBush_*, PathBorder*)
            // classify accurately into Mushroom vs Bush vs walk-through Flower vs Tree vs CliffRock!
            var childSb = new StringBuilder(nl.Length + mnl.Length + 64);
            childSb.Append(nl).Append(' ').Append(mnl);
            var childMfs = tr.GetComponentsInChildren<MeshFilter>(true);
            if (childMfs != null)
            {
                int lim = Math.Min(childMfs.Length, 12);
                for (int i = 0; i < lim; i++)
                {
                    var cmf = childMfs[i];
                    if (cmf == null) continue;
                    childSb.Append(' ').Append((cmf.gameObject.name ?? "").ToLowerInvariant());
                    if (cmf.sharedMesh != null)
                        childSb.Append(' ').Append((cmf.sharedMesh.name ?? "").ToLowerInvariant());
                }
            }
            string sig = childSb.ToString();

            if (sig.Contains("lamp") || sig.Contains("lantern"))
            {
                isArch = true;
                return "Lamp";
            }
            if (sig.Contains("shroom") || sig.Contains("mushroom"))
                return "Mushroom";
            if (sig.Contains("tree") || sig.Contains("palm") || sig.Contains("pine") || sig.Contains("cedar") || sig.Contains("bonsai") || sig.Contains("oak") || nl.Contains("grove"))
                return "Tree";
            if (sig.Contains("cliff") || sig.Contains("boulder") || sig.Contains("rock") || sig.Contains("curbstone") || sig.Contains("stone") || nl.StartsWith("roadcurb", StringComparison.Ordinal))
                return "CliffRock";
            // Classify pure wildflowers before generic RoadBush_* root name fallback
            bool childHasFlower = false;
            bool childHasSolidBush = false;
            if (childMfs != null)
            {
                int lim = Math.Min(childMfs.Length, 12);
                for (int i = 0; i < lim; i++)
                {
                    var cmf = childMfs[i];
                    if (cmf == null) continue;
                    string tok = ((cmf.gameObject.name ?? "") + " " + (cmf.sharedMesh != null ? (cmf.sharedMesh.name ?? "") : "")).ToLowerInvariant();
                    if (tok.Contains("bush") || tok.Contains("shrub") || tok.Contains("coral") || tok.Contains("reef") || tok.Contains("fern"))
                        childHasSolidBush = true;
                    if (tok.Contains("flower") || tok.Contains("popp") || tok.Contains("starbloom") || tok.Contains("goldpetal") || tok.Contains("grass") || tok.Contains("clover"))
                        childHasFlower = true;
                }
            }
            if (childHasSolidBush) return "Bush";
            if (childHasFlower) return "Flower";
            if (sig.Contains("bush") || sig.Contains("shrub") || sig.Contains("coral") || sig.Contains("reef") || sig.Contains("fern"))
                return "Bush";
            if (sig.Contains("flower") || sig.Contains("popp") || sig.Contains("starbloom") || sig.Contains("goldpetal") || sig.Contains("grass"))
                return "Flower";
            return "Prop";
        }

        static bool IsAuditVfxOrLodChild(string lowerName, string category)
        {
            if (lowerName.Contains("lod1") || lowerName.Contains("lod2") || lowerName.Contains("lod3")
                || lowerName.Contains("shadow") || lowerName.Contains("vortex") || lowerName.Contains("spark")
                || lowerName.Contains("particle") || lowerName.Contains("holo") || lowerName.Contains("orbit")
                || lowerName.Contains("beam") || lowerName.Contains("pulse") || lowerName.Contains("beacon")
                || lowerName.Contains("shimmer") || lowerName.Contains("burst") || lowerName.Contains("plantersoil")
                || lowerName.Contains("energyconduit") || lowerName.Contains("glow") || lowerName.Contains("cone"))
                return true;
            if (category == "MapNode" && lowerName.Contains("ring"))
                return true;
            return false;
        }

        static bool MeasureAuditGeometry(Transform root, string category,
            out float localMinY, out float localMaxY, out float localFootR, out float localFullR,
            out float worldMinY, out float worldMaxY, out int meshCount)
        {
            localMinY = float.MaxValue;
            localMaxY = float.MinValue;
            localFootR = 0f;
            localFullR = 0f;
            worldMinY = float.MaxValue;
            worldMaxY = float.MinValue;
            meshCount = 0;

            var mfs = root.GetComponentsInChildren<MeshFilter>(true);
            if (mfs == null || mfs.Length == 0) return false;

            var rootInv = root.worldToLocalMatrix;
            var usedFilters = new List<(MeshFilter mf, Mesh sm, Matrix4x4 toRoot)>(mfs.Length);

            for (int pass = 0; pass < 2 && usedFilters.Count == 0; pass++)
            {
                bool strict = pass == 0;
                for (int i = 0; i < mfs.Length; i++)
                {
                    var mf = mfs[i];
                    if (mf == null) continue;
                    var mr = mf.GetComponent<MeshRenderer>();
                    if (mr == null || !mr.enabled) continue;
                    var sm = mf.sharedMesh;
                    if (sm == null || sm.vertexCount == 0) continue;
                    string nl = (mf.gameObject.name ?? "").ToLowerInvariant();
                    if (strict && IsAuditVfxOrLodChild(nl, category)) continue;

                    Matrix4x4 wMat = mf.transform.localToWorldMatrix;
                    Matrix4x4 toRoot = rootInv * wMat;
                    usedFilters.Add((mf, sm, toRoot));

                    var b = sm.bounds;
                    for (int c = 0; c < 8; c++)
                    {
                        var pt = b.center + Vector3.Scale(b.extents, new Vector3(
                            (c & 1) == 0 ? -1f : 1f,
                            (c & 2) == 0 ? -1f : 1f,
                            (c & 4) == 0 ? -1f : 1f));
                        var lp = toRoot.MultiplyPoint3x4(pt);
                        var wp = wMat.MultiplyPoint3x4(pt);
                        if (lp.y < localMinY) localMinY = lp.y;
                        if (lp.y > localMaxY) localMaxY = lp.y;
                        if (wp.y < worldMinY) worldMinY = wp.y;
                        if (wp.y > worldMaxY) worldMaxY = wp.y;
                        float r = Mathf.Sqrt(lp.x * lp.x + lp.z * lp.z);
                        if (r > localFullR) localFullR = r;
                    }
                }
            }

            meshCount = usedFilters.Count;
            if (meshCount == 0 || localMinY > localMaxY) return false;

            // Compute accurate lower base-collar radius from readable meshes (ignores overhead tree canopies & waypost signboards!)
            float bandTop = localMinY + Mathf.Min(0.85f, Mathf.Max(0.25f, (localMaxY - localMinY) * 0.25f));
            float readableFootR = 0f;
            bool anyReadable = false;
            for (int i = 0; i < usedFilters.Count; i++)
            {
                var (_, sm, toRoot) = usedFilters[i];
                try
                {
                    if (!sm.isReadable) continue;
                    var verts = sm.vertices;
                    if (verts == null || verts.Length == 0) continue;
                    anyReadable = true;
                    int stride = verts.Length > 4096 ? verts.Length / 2048 : 1;
                    for (int v = 0; v < verts.Length; v += stride)
                    {
                        var lp = toRoot.MultiplyPoint3x4(verts[v]);
                        if (lp.y <= bandTop)
                        {
                            float r = Mathf.Sqrt(lp.x * lp.x + lp.z * lp.z);
                            if (r > readableFootR) readableFootR = r;
                        }
                    }
                }
                catch { }
            }

            if (anyReadable && readableFootR > 0.12f)
            {
                localFootR = Mathf.Min(readableFootR, localFullR);
            }
            else
            {
                localFootR = category switch
                {
                    "Tree" => Mathf.Clamp(localFullR * 0.26f, 0.28f, 0.72f),
                    "GroveTree" => Mathf.Clamp(localFullR * 0.30f, 0.35f, 0.85f),
                    "Lamp" => Mathf.Clamp(localFullR * 0.40f, 0.22f, 0.48f),
                    "MapNode" => Mathf.Clamp(localFullR * 0.62f, 0.55f, 1.20f),
                    "GroveBed" => Mathf.Clamp(localFullR * 0.68f, 0.75f, 1.45f),
                    "CliffRock" => Mathf.Clamp(localFullR * 0.58f, 0.50f, 2.40f),
                    "Bush" => Mathf.Clamp(localFullR * 0.55f, 0.28f, 1.10f),
                    "Mushroom" => Mathf.Clamp(localFullR * 0.45f, 0.25f, 0.90f),
                    "Flower" => Mathf.Clamp(localFullR * 0.45f, 0.18f, 0.65f),
                    _ => Mathf.Clamp(localFullR * 0.60f, 0.35f, 2.00f),
                };
            }
            return true;
        }

        static string GetShortHierarchyPath(Transform tr, Transform stopAt, string rootLabel)
        {
            var parts = new List<string>(6);
            var cur = tr;
            int guard = 0;
            while (cur != null && cur != stopAt && guard++ < 8)
            {
                parts.Add(cur.name ?? "?");
                cur = cur.parent;
            }
            parts.Add(rootLabel);
            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}
