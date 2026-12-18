using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppMonomiPark.SlimeRancher.Slime.SquashWobble;
using UnityEngine;
using UnityEngine.Rendering;
using V = System.Numerics.Vector3;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// SimpleGlass has no slime vertex warp. Bake the SAME body mesh (not the old SR1 sphere),
    /// then mirror SR/AMP/Slime/Body's wobble + local contact squash before drawing its clear coat.
    /// The native body, rubber bone, animation and contact physics remain completely untouched.
    /// </summary>
    internal sealed class ElasticGlassRig : IDisposable
    {
        static readonly List<ElasticGlassRig> Live = new();
        static readonly HashSet<string> Unreadable = new();
        static readonly HashSet<IntPtr> BakeOk = new(), BakeNo = new();
        internal static bool Show = true;
        internal static double TotalMs;

        internal static void ClearSession()
        {
            for (int i = Live.Count - 1; i >= 0; i--)
                try { Live[i]?.Dispose(); } catch { }
            Live.Clear();
            Unreadable.Clear();
            BakeOk.Clear();
            BakeNo.Clear();
            _irisFrame = -1;
            TotalMs = 0d;
        }

        static bool IsFinite(Vector4 v) =>
            float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z) && float.IsFinite(v.w);
        static readonly int HeldId = Shader.PropertyToID("_HeldInVac");
        static readonly int AlphaId = Shader.PropertyToID("_AlphaVertexOffset");
        readonly Transform _root;
        readonly List<Coat> _coats = new();
        SquashWobbleViaShader _warp;
        float _scanAt;
        bool _failed;
        internal bool Disposed { get; private set; }
        internal int _errors;
        int _index = -1, _vertices;
        float _maxWarp;
        double _ms;

        internal ElasticGlassRig(Transform root) { _root = root; Live.Add(this); }

        internal void Sync()
        {
            if (_failed || _root == null || Time.unscaledTime < _scanAt) return;
            _scanAt = Time.unscaledTime + 0.8f;
            if (_warp == null) _warp = _root.GetComponentInChildren<SquashWobbleViaShader>(true);
            var seen = new HashSet<IntPtr>();
            foreach (var r in _root.GetComponentsInChildren<Renderer>(true))
            {
                if (!U.Alive(r)) continue;
                if (r.name == "MosaicElasticGlass" || r.name == SlimeFacets.CoatName) continue;
                var m = r.sharedMaterial;
                if (m == null) continue;
                if (m.name == "QuantumHoloBody") { seen.Add(r.Pointer); continue; }
                // Tile bodies (slime body shader) plus every glass part of a mosaic largo (ears, spikes, rings, petals).
                if (!m.name.Contains("Mosaic") || m.shader == null || !m.shader.name.StartsWith("SR/AMP/Slime/", StringComparison.Ordinal)) continue;
                if (m.shader.name != "SR/AMP/Slime/Body" && !m.name.Contains("_MosaicPart")) continue;
                var skin = r.TryCast<SkinnedMeshRenderer>();
                var filter = skin == null ? r.GetComponent<MeshFilter>() : null;
                var src = skin != null ? skin.sharedMesh : filter != null ? filter.sharedMesh : null;
                if (src == null) continue;
                // The elastic coat copies and warps the vertices on the CPU. An unreadable game mesh cannot be copied, but a
                // skinned one can still be BAKED into our own readable mesh every frame, so its glass warps with the body
                // (Ringtail ears/tail, Angler fins, Flutter wings). Only unskinned unreadable parts keep the rigid GPU coat.
                bool gpu = !src.isReadable;
                if (gpu && skin != null) gpu = !CanBake(skin, src);
                if (gpu && Unreadable.Add(src.name)) ClassicSlimesMod.Log.Msg($"Elastic mosaic glass: mesh {src.name} ({m.name}) is not readable, rigid GPU coat");
                // SR1's facet shell (SlimeFacets): the plain Mosaic slime over its smooth body; a largo on its body only (ears,
                // tails and other parts keep the smooth coat), its tile surfaces smooth under the glass
                bool facet = false;
                if (!gpu && SlimeFacets.IsPlainBody(m)) { m = SlimeFacets.SwapBody(r, m); facet = SlimeFacets.On; }
                else if (SlimeFacets.IsLargoSurface(m))
                {
                    m = SlimeFacets.SwapLargo(r, m);
                    facet = !gpu && SlimeFacets.On && SlimeFacets.Largos && SlimeFacets.IsBodyMesh(_root, src);
                }
                seen.Add(r.Pointer);
                bool found = false;
                for (int i = _coats.Count - 1; i >= 0; i--)
                {
                    var c = _coats[i];
                    if (!U.Alive(c.Source) || c.Source.Pointer != r.Pointer) continue;
                    bool shellAlive = !c.Facet || c.Shell == null || c.Shell.Mesh != null;
                    if (U.Alive(c.Renderer) && shellAlive && c.Original == src && c.Facet == facet && (!facet || c.Version == SlimeFacets.Version))
                    {
                        c.Material = m;
                        found = true;
                    }
                    else { c.Dispose(); _coats.RemoveAt(i); }
                }
                if (!found) _coats.Add(new Coat(r, skin, src, m, gpu, facet ? _root : null));
            }
            for (int i = _coats.Count - 1; i >= 0; i--)
            {
                var c = _coats[i];
                if (!U.Alive(c.Source) || !U.Alive(c.Renderer) || !seen.Contains(c.Source.Pointer))
                { c.Dispose(); _coats.RemoveAt(i); }
            }
        }

        /// <summary>
        /// A skinned part whose game mesh is not readable can still be baked on the CPU: BakeMesh writes the posed vertices
        /// into OUR readable mesh, so the coat can warp with the body. Probed once per mesh name; when the engine refuses,
        /// the part keeps the rigid GPU coat (no regression).
        /// </summary>
        static bool CanBake(SkinnedMeshRenderer skin, Mesh src)
        {
            IntPtr id = src.Pointer;
            if (BakeOk.Contains(id)) return true;
            if (BakeNo.Contains(id)) return false;
            bool ok = false;
            Mesh probe = null;
            try
            {
                probe = new Mesh { hideFlags = HideFlags.HideAndDontSave };
                skin.BakeMesh(probe, true);
                ok = probe.vertexCount > 0 && probe.vertexCount == src.vertexCount;
            }
            catch { ok = false; }
            finally { if (probe != null) Object.Destroy(probe); }
            (ok ? BakeOk : BakeNo).Add(id);
            ClassicSlimesMod.Log.Msg(ok
                ? $"Elastic mosaic glass: mesh {src.name} bakes on the CPU - elastic coat (was rigid)"
                : $"Elastic mosaic glass: mesh {src.name} cannot be CPU-baked - rigid GPU coat");
            return ok;
        }

        public void Dispose()
        {
            Disposed = true;
            Live.Remove(this);
            foreach (var c in _coats) c.Dispose();
            _coats.Clear();
        }

        internal string Info() => $"elastic glass {_coats.Count} LODs / {_vertices} visible verts, index {_index}, warp {_maxWarp:F3}, {_ms:F2} ms (all {TotalMs:F2} ms), show {Show}";

        /// <summary>Rescan every live rig on its next LateUpdate (slimefacets settings changed).</summary>
        internal static void Resync() { foreach (var r in Live) r._scanAt = 0f; }

        internal static string Census()
        {
            int coats = 0, facets = 0, drawn = 0;
            foreach (var r in Live)
                foreach (var c in r._coats)
                {
                    coats++;
                    if (c.Shell == null) continue;
                    facets++;
                    if (c.Renderer != null && c.Renderer.enabled) drawn++;
                }
            return $"{Live.Count} rigs, {coats} coats, {facets} facet shells ({drawn} drawn)";
        }

        static int _irisFrame = -1;
        static readonly int ReflectionId = Shader.PropertyToID("_Reflection");
        static readonly Il2CppStructArray<Plane> _frustumPlanes = new(6);

        internal static void UpdateAll(SlimeSquashWobbleController ctrl)
        {
            if (Live.Count == 0 || ctrl == null) return;
            long start = Stopwatch.GetTimestamp();
            bool hasPlanes = false;
            try
            {
                var cam = Camera.main;
                if (U.Alive(cam)) { GeometryUtility.CalculateFrustumPlanes(cam, _frustumPlanes); hasPlanes = true; }
            }
            catch { }
            if (Time.frameCount != _irisFrame && Visuals.MosaicIrisSpeed != 0f)
            {
                // the rainbow reflection slowly runs over the glass (one shared material, once per frame)
                _irisFrame = Time.frameCount;
                float t = Time.time * Visuals.MosaicIrisSpeed;
                var ofs = new Vector2(t - Mathf.Floor(t), (t * 0.37f) - Mathf.Floor(t * 0.37f));
                var glass = Visuals.MosaicElasticGlassMaterial(false);
                if (glass != null && glass.HasProperty(ReflectionId)) glass.SetTextureOffset(ReflectionId, ofs);
                var lglass = Visuals.MosaicElasticGlassMaterial(true);
                if (lglass != null && lglass != glass && lglass.HasProperty(ReflectionId)) lglass.SetTextureOffset(ReflectionId, ofs);
            }
            var centres = ctrl.squashWobbleCentres; var normals = ctrl.squashNormals;
            var positions = ctrl.squashPositions; var offsets = ctrl.wobbleOffsets;
            if (centres == null || normals == null || positions == null || offsets == null) return;
            var cfg = new Warp { Influence = ctrl._squashInfluenceMultiplier, Bulge = ctrl._squashBulgeMultiplier * 0.3f,
                MaskMin = ctrl._bulgeMaskMin, MaskRange = ctrl._bulgeMaskMax - ctrl._bulgeMaskMin };
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                var rig = Live[i];
                if (rig == null || !U.Alive(rig._root))
                {
                    if (rig != null) try { rig.Dispose(); } catch { Live.RemoveAt(i); }
                    else Live.RemoveAt(i);
                    continue;
                }
                if (rig._failed) continue;
                try
                {
                    rig._index = rig._warp != null ? rig._warp.slimeGlobalArrayIndex : -1;
                    int ix = rig._index;
                    bool valid = ix >= 0 && ix < centres.Length && ix < normals.Length && ix < positions.Length && ix < offsets.Length;
                    var w = cfg;
                    if (valid)
                    {
                        var c = centres[ix]; var n = normals[ix]; var s = positions[ix]; var o = offsets[ix];
                        if (IsFinite(c) && IsFinite(n) && IsFinite(s) && IsFinite(o))
                        {
                            w.Center = Vec(c); w.Normal = Vec(n); w.Surface = Vec(s); w.Delta = Vec(o) - w.Center;
                            w.Radius = c.w * w.Influence; w.Squash = n.w > 0f ? n.w * s.w : 0f; w.Wobble = o.w > 0f;
                            w.Dir = Unit(w.Delta); w.UnitNormal = Unit(w.Normal);
                            w.NormalSq = V.Dot(w.Normal, w.Normal);
                        }
                        else valid = false;
                    }
                    rig.Tick(w, valid, hasPlanes);
                    rig._errors = 0;
                }
                catch (Exception e)
                {
                    // A transient error (e.g. a bake mesh lost to Resources.UnloadUnusedAssets) must not strip the
                    // shell for good: hide the coats, force a resync, and only give up after repeated failures.
                    try
                    {
                        foreach (var c in rig._coats)
                            if (U.Alive(c.Renderer)) c.Renderer.enabled = false;
                        rig._scanAt = 0f;
                        if (++rig._errors >= 5)
                        {
                            rig._failed = true;
                            foreach (var c in rig._coats)
                                if (U.Alive(c.Source)) SlimeFacets.RestoreTiles(c.Source);
                        }
                    }
                    catch { }
                    if (rig._errors == 1) ClassicSlimesMod.Log.Warning("Elastic mosaic glass: " + e);
                }
            }
            TotalMs = TotalMs * 0.9 + 0.1 * (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }

        void Tick(Warp w, bool valid, bool hasPlanes)
        {
            long start = Stopwatch.GetTimestamp();
            _vertices = 0; _maxWarp = 0f;
            foreach (var c in _coats)
            {
                if (!U.Alive(c.Source) || !U.Alive(c.Renderer) || !U.Alive(c.Transform))
                {
                    _scanAt = 0f;
                    continue;
                }
                // Unity LOD culling does NOT change Renderer.enabled. Mirror actual source visibility;
                // otherwise three inactive, unskinned low-detail spheres would also draw a rigid clear coat.
                bool holo = c.Source.sharedMaterial != null && c.Source.sharedMaterial.name == "QuantumHoloBody";
                bool draw = Show && !holo && c.Source.enabled && c.Source.gameObject.activeInHierarchy && !c.Source.forceRenderingOff && (c.InLodGroup || c.Source.isVisible);
                c.Renderer.enabled = draw;
                // Skip CPU BakeMesh/Shell upload for truly offscreen renderers (with live frustum AABB test so rapid camera turns never show a 1-frame stale pose)
                bool vis = c.Source.isVisible || c.Renderer.isVisible
                    || (hasPlanes && GeometryUtility.TestPlanesAABB(_frustumPlanes, c.Source.bounds));
                if (!draw || c.Gpu || (c.BakedOnce && !vis)) continue;
                if (c.Shell != null && c.Shell.Mesh == null) { c.Renderer.enabled = false; _scanAt = 0f; continue; }
                c.Source.GetPropertyBlock(c.Properties);
                var mat = c.Material;
                bool held = c.Properties.HasFloat(HeldId) ? c.Properties.GetFloat(HeldId) != 0f : mat != null && mat.HasProperty(HeldId) && mat.GetFloat(HeldId) != 0f;
                float alpha = c.Properties.HasFloat(AlphaId) ? c.Properties.GetFloat(AlphaId) : mat != null && mat.HasProperty(AlphaId) ? mat.GetFloat(AlphaId) : 0f;
                // useScale: true = vertices in the renderer's own local space. With false Unity keeps the
                // transform's scale inside the vertices, and the coat (a child of that transform) gets it twice:
                // on 2x largos that drew a second, double-size glass bubble around the slime.
                if (c.Skin != null)
                {
                    var curMesh = c.Skin.sharedMesh;
                    if (curMesh == null) { c.Renderer.enabled = false; continue; }
                    if (curMesh != c.Original) { c.Renderer.enabled = false; _scanAt = 0f; continue; }
                    // The facet coat's bake target is not on any MeshFilter, so Resources.UnloadUnusedAssets (menu /
                    // Esc / scene load) can destroy it; rebuild instead of throwing BakeMesh(null) and losing the shell.
                    if (!c.EnsureBakeMesh()) { c.Renderer.enabled = false; continue; }
                    c.Skin.BakeMesh(c.Mesh, true);
                }
                else if (c.Shell == null)
                {
                    if (!c.EnsureBakeMesh() || c.Rest == null) { c.Renderer.enabled = false; continue; }
                    c.Mesh.vertices = c.Rest;
                }
                var verts = c.Skin != null || c.Shell == null ? c.Mesh.vertices : c.Rest;
                if (verts == null || verts.Length == 0) { c.Renderer.enabled = false; continue; }
                var vs = MemoryMarshal.Cast<Vector3, V>(verts.AsSpan());
                var m = c.Transform.localToWorldMatrix; var inv = c.Transform.worldToLocalMatrix;
                var localDelta = Direction(inv, w.Delta);
                bool warp = valid && !held && !c.Rigid;
                if (c.Shell != null)
                {
                    // Mosaic slime / largo body: the SR1 facet shell rides on the baked body's triangles, then gets the same warp
                    var sh = c.Shell;
                    sh.Place(vs);
                    var ps = sh.Positions; var pn = sh.Normals; var lift = sh.Lift;
                    for (int j = 0; j < ps.Length; j++)
                    {
                        var p = ps[j];
                        var displacement = warp ? Displace(p, w, m, inv, localDelta) : V.Zero;
                        _maxWarp = MathF.Max(_maxWarp, displacement.Length());
                        ps[j] = p + displacement + pn[j] * (lift[j] * alpha);
                    }
                    sh.Upload();
                    c.BakedOnce = true;
                    _vertices += ps.Length;
                    continue;
                }
                var ns = c.Skin != null ? c.Mesh.normals : c.Normals;
                var normals = ns != null ? MemoryMarshal.Cast<Vector3, V>(ns.AsSpan()) : default;
                bool hasN = normals.Length >= vs.Length;
                for (int j = 0; j < vs.Length; j++)
                {
                    var p = vs[j];
                    var displacement = warp ? Displace(p, w, m, inv, localDelta) : V.Zero;
                    _maxWarp = MathF.Max(_maxWarp, displacement.Length());
                    float a = j < c.Alpha.Length ? 1f - c.Alpha[j] : 0f;
                    vs[j] = p + displacement + (hasN ? normals[j] : V.Zero) * (a * a * alpha + 0.012f);
                }
                c.Mesh.vertices = verts;
                c.Mesh.RecalculateBounds();
                c.BakedOnce = true;
                _vertices += verts.Length;
            }
            _ms = _ms * 0.9 + 0.1 * (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
        }

        /// <summary>SR/AMP/Slime/Body's vertex warp: the wobble along the movement, then the local contact squash (+ bulge).</summary>
        static V Displace(V p, in Warp w, in Matrix4x4 m, in Matrix4x4 inv, V localDelta)
        {
            var displacement = V.Zero;
            if (w.Wobble)
            {
                var q = Unit(Point(m, p) - w.Center);
                float t = Smooth((V.Dot(w.Dir, q) * 0.5f + 0.2f) * 1.428571f);
                float vertical = 1f - q.Y * q.Y;
                displacement = localDelta * (t * (0.5f * vertical + 0.5f * t) * 0.5f);
            }
            var pv = p + displacement;
            if (w.Squash != 0f && w.NormalSq > 0.000001f && w.Radius > 0.000001f)
            {
                var world = Point(m, pv); var d = world - w.Surface;
                float influence = Smooth(1f - d.Length() / w.Radius);
                float bulge = Smooth(MathF.Abs(w.MaskRange) > 0.000001f ? (influence - w.MaskMin) / w.MaskRange : 0f);
                var projection = Point(inv, world - w.Normal * (V.Dot(d, w.Normal) / w.NormalSq));
                var rel = world - w.Center;
                var worldRadial = Unit(rel - w.UnitNormal * V.Dot(rel, w.UnitNormal));
                var localBulge = Direction(inv, worldRadial * (w.Bulge * bulge));
                displacement += ((projection - pv) * influence + localBulge) * w.Squash;
            }
            return displacement;
        }

        struct Warp
        {
            internal V Center, Normal, Surface, Delta, Dir, UnitNormal;
            internal float Influence, Bulge, MaskMin, MaskRange, Radius, Squash, NormalSq;
            internal bool Wobble;
        }
        static V Vec(Vector4 v) => new(v.x, v.y, v.z);
        static V Unit(V p) { float s = p.LengthSquared(); return s > 1e-12f ? p * (1f / MathF.Sqrt(s)) : V.Zero; }
        static float Smooth(float t) { t = Math.Clamp(t, 0f, 1f); return t * t * (3f - 2f * t); }
        static V Point(Matrix4x4 m, V p) => new(m.m00*p.X + m.m01*p.Y + m.m02*p.Z + m.m03, m.m10*p.X + m.m11*p.Y + m.m12*p.Z + m.m13, m.m20*p.X + m.m21*p.Y + m.m22*p.Z + m.m23);
        static V Direction(Matrix4x4 m, V p) => new(m.m00*p.X + m.m01*p.Y + m.m02*p.Z, m.m10*p.X + m.m11*p.Y + m.m12*p.Z, m.m20*p.X + m.m21*p.Y + m.m22*p.Z);

        sealed class Coat : IDisposable
        {
            internal readonly Renderer Source;
            internal readonly SkinnedMeshRenderer Skin;
            internal readonly Mesh Original;
            internal Mesh Mesh;
            internal readonly UnityEngine.Renderer Renderer;
            /// <summary>Unreadable source mesh: the coat draws the original mesh on the GPU (skinned by the source bones), no CPU warp.</summary>
            internal readonly bool Gpu;
            internal readonly Transform Transform;
            internal readonly Il2CppStructArray<Vector3> Rest, Normals;
            internal readonly float[] Alpha;
            internal readonly MaterialPropertyBlock Properties = new();
            internal Material Material;
            /// <summary>The source shader has no slime vertex warp ("_NoWobble" parts): the coat must not warp either.</summary>
            internal readonly bool Rigid;
            /// <summary>Mosaic slime / largo body (SlimeFacets): Shell = the SR1 facet shell, drawn instead of the body copy (null: its fit failed).</summary>
            internal readonly bool Facet;
            internal readonly int Version;
            internal readonly SlimeFacets.Shell Shell;
            internal readonly bool InLodGroup;
            internal bool BakedOnce;
            readonly LODGroup _lodGroup;
            readonly GameObject _go;
            readonly IntPtr _rendererPtr;
            internal Coat(UnityEngine.Renderer source, SkinnedMeshRenderer skin, Mesh original, Material material, bool gpu = false, Transform facets = null)
            {
                Source = source; Skin = skin; Original = original; Material = material; Transform = source.transform; Gpu = gpu;
                // Unreadable parts baked on the CPU warp with the body (that is why they are baked); readable "_NoWobble"
                // parts stay rigid so their glass keeps matching their rigid source mesh.
                Rigid = gpu || original.isReadable && material.shader != null && material.shader.name.Contains("NoWobble");
                Facet = facets != null; Version = SlimeFacets.Version;
                _go = new GameObject("MosaicElasticGlass") { layer = source.gameObject.layer };
                _go.transform.SetParent(Transform, false);
                if (gpu)
                {
                    Alpha = Array.Empty<float>();
                    if (skin != null)
                    {
                        var s = _go.AddComponent<SkinnedMeshRenderer>();
                        s.sharedMesh = original; s.bones = skin.bones; s.rootBone = skin.rootBone;
                        s.localBounds = skin.localBounds; s.updateWhenOffscreen = skin.updateWhenOffscreen;
                        Renderer = s;
                    }
                    else
                    {
                        _go.transform.localScale = Vector3.one * 1.015f;   // a hair outside the part
                        _go.AddComponent<MeshFilter>().sharedMesh = original;
                        Renderer = _go.AddComponent<MeshRenderer>();
                    }
                }
                else
                {
                    if (original.isReadable)
                    {
                        Rest = original.vertices; Normals = original.normals;
                        var colors = original.colors; Alpha = new float[original.vertexCount];
                        for (int i = 0; i < Alpha.Length; i++) Alpha[i] = colors != null && i < colors.Length ? colors[i].a : 1f;
                    }
                    else
                    {
                        // Unreadable skinned part baked on the CPU each frame: no rest data, a uniform thin glass coat.
                        Rest = null; Normals = null; Alpha = Array.Empty<float>();
                    }
                    Mesh = Bake(original);
                    if (Facet) Shell = SlimeFacets.Shell.Create(facets, source, skin, original, Rest, Normals, Alpha);
                    if (Shell != null) _go.name = SlimeFacets.CoatName;
                    _go.AddComponent<MeshFilter>().sharedMesh = Shell != null ? Shell.Mesh : Mesh;
                    Renderer = _go.AddComponent<MeshRenderer>();
                }
                bool isLargo = false;
                try { var eat = source.GetComponentInParent<Il2Cpp.SlimeEat>(); isLargo = eat != null && eat.SlimeDefinition != null && eat.SlimeDefinition.IsLargo; } catch { }
                bool isRadMosaic = material != null && (material == GordoFacets.RadiantTiles || material == GordoFacets.RadiantSmoothMat);
                if (!isRadMosaic)
                {
                    try { var ap = source.GetComponentInParent<Il2Cpp.SlimeAppearanceApplicator>(); isRadMosaic = ap != null && RadiantLooks.IsRadiantAppearance(ap.Appearance); } catch { }
                }
                Renderer.sharedMaterial = (Shell != null ? (isRadMosaic ? GordoFacets.RadiantGlass() : GordoFacets.Glass(isLargo)) : null)
                    ?? Visuals.MosaicElasticGlassMaterial(isLargo);
                Renderer.shadowCastingMode = ShadowCastingMode.Off; Renderer.receiveShadows = false;
                Renderer.reflectionProbeUsage = source.reflectionProbeUsage;
                Renderer.lightProbeUsage = source.lightProbeUsage; Renderer.renderingLayerMask = source.renderingLayerMask;
                Renderer.enabled = false;
                _rendererPtr = Renderer != null ? Renderer.Pointer : IntPtr.Zero;
                _lodGroup = source.GetComponentInParent<LODGroup>();
                if (_lodGroup != null && Renderer != null) InLodGroup = SyncLodGroup(_lodGroup, source.Pointer, _rendererPtr, Renderer, true);
            }

            static bool SyncLodGroup(LODGroup lg, IntPtr matchPtr, IntPtr coatPtr, Renderer coat, bool add)
            {
                if (lg == null || coatPtr == IntPtr.Zero) return false;
                try
                {
                    var lods = lg.GetLODs();
                    if (lods == null || lods.Length == 0) return false;
                    bool anyChanged = false, present = false;
                    for (int i = 0; i < lods.Length; i++)
                    {
                        var lod = lods[i];
                        var rs = lod.renderers;
                        if (rs == null) continue;
                        var list = new List<Renderer>(rs.Length + 1);
                        bool hasMatch = false, hasCoat = false, lodChanged = false;
                        foreach (var r in rs)
                        {
                            if (!U.Alive(r)) { lodChanged = true; continue; }
                            if (r.Pointer == coatPtr)
                            {
                                hasCoat = true;
                                if (add) { list.Add(r); present = true; }
                                else lodChanged = true;
                                continue;
                            }
                            if (matchPtr != IntPtr.Zero && r.Pointer == matchPtr) hasMatch = true;
                            list.Add(r);
                        }
                        if (add && hasMatch && !hasCoat && coat != null) { list.Add(coat); lodChanged = true; present = true; }
                        if (lodChanged)
                        {
                            lod.renderers = Gc.Array(list);
                            Gc.ForceWindow(() => { lods[i] = lod; });
                            anyChanged = true;
                        }
                    }
                    if (anyChanged) lg.SetLODs(lods);
                    return add ? present : anyChanged;
                }
                catch { return false; }
            }
            /// <summary>The CPU bake target. <see cref="HideFlags.DontUnloadUnusedAsset"/> keeps it alive: on a facet coat it
            /// is not on any MeshFilter (that draws <see cref="SlimeFacets.Shell.Mesh"/>), so a native reference never protects
            /// it and Resources.UnloadUnusedAssets would otherwise destroy it (then BakeMesh(null) killed the whole shell).
            /// An unreadable source cannot be instantiated into a readable copy; a fresh mesh is the BakeMesh target instead.</summary>
            static Mesh Bake(Mesh original)
            {
                var m = original.isReadable ? Object.Instantiate(original) : new Mesh();
                m.name = "MosaicElasticGlassMesh";
                m.hideFlags = HideFlags.DontUnloadUnusedAsset;
                m.MarkDynamic();
                return m;
            }

            /// <summary>Rebuilds the bake target if it was destroyed; false when it cannot (the coat is then hidden, not fatal).</summary>
            internal bool EnsureBakeMesh()
            {
                if (Mesh != null) return true;
                if (Original == null) return false;
                try { Mesh = Bake(Original); } catch { return false; }
                return Mesh != null;
            }

            public void Dispose()
            {
                if (_lodGroup != null && InLodGroup) SyncLodGroup(_lodGroup, IntPtr.Zero, _rendererPtr, Renderer, false);
                if (_go != null) Object.Destroy(_go);
                if (Mesh != null) Object.Destroy(Mesh);
                if (Shell != null && Shell.Mesh != null) Object.Destroy(Shell.Mesh);
            }
        }
    }

    // Native controller fills the shader arrays in LateUpdate. Run after it, not one frame behind it.
    [HarmonyPatch(typeof(SlimeSquashWobbleController), nameof(SlimeSquashWobbleController.LateUpdate))]
    static class ElasticMosaicUpdate
    {
        static void Postfix(SlimeSquashWobbleController __instance) => ElasticGlassRig.UpdateAll(__instance);
    }
}
