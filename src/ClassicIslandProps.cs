using System;
using System.Collections.Generic;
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
        static Material _terrainMat, _portalStoneMat, _ruinStoneMat, _curbStoneMat, _portalVortexMat, _qsGateMat, _qsGateSparkMat;
        static Material _crystalRadMat, _crystalMosaicMat, _crystalGlitchMat;
        static GameObject _templateHolder;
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
                        if (tx != null && tx.width >= 256)
                        {
                            try { tx.wrapMode = TextureWrapMode.Repeat; } catch { }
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
                        if (tx == null || tx.width < 256) continue;
                        if (!string.Equals(tx.name, want, StringComparison.OrdinalIgnoreCase)) continue;
                        try { tx.wrapMode = TextureWrapMode.Repeat; } catch { }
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

        static Material BuildCrystalMaterial(string key, Color baseCol, Color emissiveHdr, float smoothness, float metallic)
        {
            var m = CloneOpaqueHdrpLit(key);
            if (m == null) return null;
            m.Col("_BaseColor", baseCol);
            var nrm = Res.Tex("island_stone_normal", true, true);
            if (nrm != null)
            {
                m.Tx("_NormalMap", nrm);
                m.Flt("_NormalScale", 0.55f);
                m.Kw("_NORMALMAP", true);
                m.Kw("_NORMALMAP_TANGENT_SPACE", true);
            }
            m.Kw("_MASKMAP", false);
            if (m.HasProperty("_MaskMap")) m.SetTexture("_MaskMap", null);
            m.Flt("_Metallic", metallic);
            m.Flt("_MetallicRemapMin", metallic);
            m.Flt("_MetallicRemapMax", metallic);
            m.Flt("_Smoothness", smoothness);
            m.Flt("_SmoothnessRemapMin", smoothness);
            m.Flt("_SmoothnessRemapMax", smoothness);
            m.Kw("_EMISSIVE_COLOR_MAP", false);
            m.Col("_EmissiveColor", emissiveHdr);
            m.Col("_EmissiveColorLDR", emissiveHdr);
            m.Flt("_UseEmissiveIntensity", 0f);
            m.Flt("_EmissiveExposureWeight", 0.92f);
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
                        new Color(0.10f, 0.62f, 0.22f, 1f),
                        new Color(0.03f, 0.44f, 0.10f, 1f),
                        0.80f, 0.15f);
                return _crystalRadMat;
            }
            if (kl.Contains("glitch") || kl.Contains("anomaly"))
            {
                if (_crystalGlitchMat == null)
                    _crystalGlitchMat = BuildCrystalMaterial(
                        "IslandCrystalGlitch",
                        new Color(0.14f, 0.46f, 0.70f, 1f),
                        new Color(0.08f, 0.36f, 0.58f, 1f),
                        0.82f, 0.22f);
                return _crystalGlitchMat;
            }
            if (_crystalMosaicMat == null)
                _crystalMosaicMat = BuildCrystalMaterial(
                    "IslandCrystalMosaic",
                    new Color(0.64f, 0.26f, 0.80f, 1f),
                    new Color(0.34f, 0.12f, 0.48f, 1f),
                    0.84f, 0.18f);
            return _crystalMosaicMat;
        }

        public static Material QsGateMaterial()
        {
            if (_qsGateMat != null) return _qsGateMat;
            _qsGateMat = BuildCrystalMaterial(
                "IslandQsGate",
                new Color(0.28f, 0.48f, 0.68f, 1f),
                new Color(0.06f, 0.30f, 0.62f, 1f),
                0.78f, 0.62f);
            return _qsGateMat;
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
                if (bytes == null)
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

        // Twin-pillar footprint sampler for wide span arches & Quicksilver gates (center + both pillar bases)
        static bool SampleArchFootprint(Vector3 localCenter, float yawDeg, float scale, float pillarHalfSpan, float pillarRadius,
            out Vector3 centerHit, out float minGroundY, out float maxGroundY, out Vector3 avgNormal)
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
            }
            avgNormal = nrmSum.sqrMagnitude > 1e-4f ? nrmSum.normalized : Vector3.up;
            return true;
        }

        static void PlaceLandmarks(Transform parent)
        {
            var monoMesh = Res.Mesh("island_ruin_monolith");
            var crystalMesh = Res.Mesh("island_crystal_spire");
            var archMesh = Res.Bytes("island_ruin_arch.csm") != null ? Res.Mesh("island_ruin_arch") : null;
            var waypostMesh = Res.Bytes("island_waypost.csm") != null ? Res.Mesh("island_waypost") : null;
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
                float meshMinY = mb.min.y;
                float meshHeight = Mathf.Max(0.5f, mb.size.y);
                float scaledMinY = meshMinY * scale;
                float scaledHeight = meshHeight * scale;
                float footR = Mathf.Clamp(Mathf.Max(mb.extents.x, mb.extents.z) * 0.90f, 0.45f, 3.0f);

                Vector3 pos = ClassicIsland.IslandOrigin + sp.LocalPos;
                Quaternion rot = Quaternion.Euler(0f, sp.Yaw, 0f);

                if (isArch)
                {
                    // Sample both arch pillar bases (pillars centered around x = +/-4.0 m, radius ~1.05 m)
                    if (SampleArchFootprint(sp.LocalPos, sp.Yaw, scale, 4.0f, 1.05f,
                        out var cHit, out float minGY, out _, out _))
                    {
                        // Guarantee bottom of recessed footings (pos.y + scaledMinY) sits >= 0.32 m below minGY
                        float maxAllowedY = minGY - 0.32f - scaledMinY;
                        pos = new Vector3(cHit.x, Mathf.Min(cHit.y, maxAllowedY), cHit.z);
                    }
                }
                else
                {
                    if (SampleFootprint9(sp.LocalPos, footR * scale,
                        out var cHit, out float minGY, out _, out var avgNrm, out int hitCount))
                    {
                        if (hitCount < 5 || (cHit.y - minGY) > 0.60f * scaledHeight)
                        {
                            skippedLip++;
                            continue;
                        }
                        // Seat meshBottomY (pos.y + scaledMinY) at or below minGY - 0.32 m, while keeping y=0 groundline flush
                        float maxAllowedY = minGY - 0.32f - scaledMinY;
                        float seatedY = Mathf.Min(cHit.y - 0.04f, maxAllowedY);
                        pos = new Vector3(cHit.x, seatedY, cHit.z);
                        // Gentle 25% terrain-normal blend for organic crystal clusters on hillsides; keep stone architecture plumb
                        if (isCrystal)
                            rot = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(Vector3.up, avgNrm), 0.25f) * rot;
                    }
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
            var gateMat = QsGateMaterial();
            if (gateMesh == null) return;

            float gateMinY = gateMesh.bounds.min.y;
            for (int i = 0; i < ClassicIsland.ManifestGates.Count; i++)
            {
                var sp = ClassicIsland.ManifestGates[i];
                float scale = Mathf.Clamp(sp.Scale, 0.7f, 1.6f);
                Vector3 pos = ClassicIsland.IslandOrigin + sp.LocalPos;
                if (SampleArchFootprint(sp.LocalPos, sp.Yaw, scale, 4.1f, 1.05f,
                    out var cHit, out float minGY, out _, out _))
                {
                    float maxAllowedY = minGY - 0.32f - gateMinY * scale;
                    pos = new Vector3(cHit.x, Mathf.Min(cHit.y, maxAllowedY), cHit.z);
                }
                else if (ClassicIsland.SampleIslandGround(sp.LocalPos, out var hit, out _))
                {
                    pos = hit;
                }

                var rot = Quaternion.Euler(0f, sp.Yaw, 0f);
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

                try
                {
                    var sparkMat = QsGateSparkMaterial();
                    if (sparkMat != null)
                    {
                        Gfx.Sparkles("GateSparks", go.transform, new Vector3(0f, 2.3f, 0f), sparkMat,
                            new Color(0.50f, 0.95f, 1.00f, 1f), new Color(0.95f, 0.98f, 1.00f, 1f),
                            9f, 1.5f, 0.06f, 0.16f, 2.1f, 24, 0.35f);
                    }
                }
                catch { }

                Vector3 tan = sp.Tangent.sqrMagnitude > 0.01f ? sp.Tangent.normalized : (rot * Vector3.forward);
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
                if (cached != null && HasHealthyMaterials(cached)) return cached;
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
                StripNonVisualComponents(copy);
                // Reject any template with missing, unsupported, or Hidden/InternalErrorShader (neon magenta) materials!
                if (!HasHealthyMaterials(copy))
                {
                    if (Diag.Enabled) Log.Warning($"[island] rejected broken-shader template '{key}'");
                    Object.Destroy(copy);
                    return null;
                }
                ComputeLocalMetrics(copy, out float minY, out float height, out float footR);
                float collarY = MeasureBaseCollarY(copy, minY, 0.28f);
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

        static void StripNonVisualComponents(GameObject root)
        {
            if (root == null) return;
            // First remove SR2 helper/interaction/blocker children (e.g. layer 23 EnvironmentInteractionBasicQuad, layer 26 GadgetPlacementBlocker)
            var transforms = root.GetComponentsInChildren<Transform>(true);
            for (int i = transforms.Length - 1; i >= 0; i--)
            {
                var tr = transforms[i];
                if (tr == null || tr == root.transform) continue;
                var go = tr.gameObject;
                int layer = go.layer;
                string nl = go.name.ToLowerInvariant();
                if (layer == Layers.EnvironmentInteraction || layer == Layers.GadgetPlacement
                    || layer == Layers.ActorTrigger || layer == Layers.VacCone || layer == Layers.UI3DElements
                    || nl.Contains("envint") || nl.Contains("environment interaction") || nl.Contains("interactionrenderer")
                    || nl.Contains("blocker") || nl.Contains("footprint") || nl.Contains("placement")
                    || nl.Contains("preview") || nl.Contains("overlay") || nl.Contains("trigger") || nl.Contains("gadgetsite"))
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
                    if (col.isTrigger) Object.DestroyImmediate(col);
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
            int idx = 0;
            int skippedLip = 0;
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

                // Sample center + 8 perimeter points on TerrainCollider across the scaled boulder footprint
                if (!SampleFootprint9(sp.LocalPos, footR,
                    out var cHit, out float minGY, out _, out var avgNrm, out int hitCount))
                    continue;
                if (cHit.y < ClassicIsland.IslandOrigin.y - 2.0f) continue;

                // Reject extreme razor-lip boulders whose downhill drop exceeds 60% of the rock's height
                if (hitCount < 5 || (cHit.y - minGY) > 0.60f * scaledHeight)
                {
                    skippedLip++;
                    continue;
                }

                // Seat the solid base collar (r >= 0.28 m) strictly at minGroundY - 0.32 m so ZERO downhill air gaps
                // or narrow bottom spikes ever show, and align natural cliff boulders 45% toward the terrain slope normal!
                float seatedY = (minGY - 0.32f) - baseCollarY;
                Vector3 pos = new Vector3(cHit.x, seatedY, cHit.z);
                Quaternion slopeRot = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(Vector3.up, avgNrm), 0.45f);
                Quaternion finalRot = slopeRot * Quaternion.Euler(0f, sp.Yaw, 0f);

                var inst = Object.Instantiate(tpl, parent);
                inst.name = string.IsNullOrEmpty(sp.Id) ? $"Cliff_{biome}_{idx}" : sp.Id;
                inst.transform.SetPositionAndRotation(pos, finalRot);
                inst.transform.localScale = Vector3.one * scale;
                inst.SetActive(true);
                CliffCount++;
            }
            if (skippedLip > 0)
                Log.Msg($"[island] skipped {skippedLip} razor-lip cliff boulders (centerY - minGroundY > 0.60*height)");
        }
    }
}
