using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.Injection;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.Slime;
using Il2CppMonomiPark.SlimeRancher.Slime.SquashWobble;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    public static class Behaviours
    {
        public static void Register()
        {
            ClassInjector.RegisterTypeInIl2Cpp<Billboard>();
            ClassInjector.RegisterTypeInIl2Cpp<SphereBillboard>();
            ClassInjector.RegisterTypeInIl2Cpp<RadSlime>();
            ClassInjector.RegisterTypeInIl2Cpp<QuantumGhost>();
            ClassInjector.RegisterTypeInIl2Cpp<QuantumSlime>();
            ClassInjector.RegisterTypeInIl2Cpp<MosaicGlint>();
            ClassInjector.RegisterTypeInIl2Cpp<MosaicSlime>();
            ClassInjector.RegisterTypeInIl2Cpp<QuicksilverSlime>();
            ClassInjector.RegisterTypeInIl2Cpp<GlitchSlime>();
            ClassInjector.RegisterTypeInIl2Cpp<PhaseLemonTree>();
        }

        // Behaviours are NOT put on prefabs: Cotton clones/merges prefab components for every largo
        // (MergeComponents + Il2Cpp reflection), and the coreclr crashes seen during largo generation made
        // keeping injected MonoBehaviours out of that path the safer choice. They are attached to each
        // spawned actor instead (SlimeEat.Awake postfix below).
        static readonly Dictionary<IntPtr, Action<GameObject>> _byDef = new();

        public static void Add<T>(SlimeDefinition def) where T : Component
        {
            if (def == null) return;
            Action<GameObject> add = go => { if (go.GetComponent<T>() == null) go.AddComponent<T>(); };
            _byDef[def.Pointer] = _byDef.TryGetValue(def.Pointer, out var prev) ? prev + add : add;
        }

        public static int Mapped => _byDef.Count;

        internal static void OnSlimeAwake(SlimeEat eat)
        {
            if (_byDef.Count == 0 || eat == null) return;
            var d = eat.SlimeDefinition;
            if (d != null && _byDef.TryGetValue(d.Pointer, out var add)) add(eat.gameObject);
        }

        internal static void AttachToLive()
        {
            if (_byDef.Count == 0) return;
            foreach (var e in Object.FindObjectsOfType<SlimeEat>(true))
                if (e != null) try { OnSlimeAwake(e); } catch { }
        }

        internal static void RefreshSquashWobble(GameObject go, bool clearAndRescan = false)
        {
            if (go == null) return;
            try
            {
                foreach (var sw in go.GetComponentsInChildren<SquashWobbleViaShader>(true))
                {
                    if (sw == null) continue;
                    bool needConfirm = clearAndRescan;
                    var list = sw.renderers;
                    if (list != null)
                    {
                        if (clearAndRescan)
                        {
                            list.Clear();
                        }
                        else
                        {
                            for (int i = list.Count - 1; i >= 0; i--)
                            {
                                var r = list[i];
                                if (ReferenceEquals(r, null) || r.WasCollected || r == null)
                                {
                                    list.RemoveAt(i);
                                    needConfirm = true;
                                }
                            }
                            if (list.Count == 0) needConfirm = true;
                        }
                    }
                    else
                    {
                        needConfirm = true;
                    }
                    if (needConfirm) sw.ConfirmRenderers();
                    list = sw.renderers;
                    if (list != null)
                    {
                        for (int i = list.Count - 1; i >= 0; i--)
                        {
                            var r = list[i];
                            if (ReferenceEquals(r, null) || r.WasCollected || r == null) list.RemoveAt(i);
                        }
                    }
                }
            }
            catch { }
        }

        internal static bool TryUnlockPediaOnVacHold(GameObject go, Vacuumable vac, bool isRadiantAppearance, bool requireHeld = true)
        {
            if (go == null) return false;
            if (requireHeld)
            {
                if (vac == null || !vac.IsHeld() || vac.Size == VacuumableSize.NORMAL || !CoopCompat.IsHeldByLocalVac(vac)) return false;
            }
            var sc = SceneContext.Instance;
            var pd = sc != null ? sc.PediaDirector : null;
            if (sc == null || pd == null) return false;

            try
            {
                var ident = go.GetComponent<Identifiable>();
                IdentifiableType identType = ident != null ? ident.identType : null;
                SlimeDefinition def = identType != null ? identType.TryCast<SlimeDefinition>() : null;
                if (def == null)
                {
                    var eat = go.GetComponent<SlimeEat>();
                    if (eat != null) def = eat.SlimeDefinition;
                }
                if (identType == null && def != null) identType = def;
                if (identType == null) return true;

                // Base Slimepedia unlock for nozzle-held pure slimes (e.g. Glitch, Quicksilver)
                if (def == null || !def.IsLargo)
                {
                    try { if (!pd.IsUnlocked(identType)) pd.Unlock(identType, true); } catch { }
                    try
                    {
                        var baseEntry = pd.GetEntry(identType);
                        if (baseEntry != null && !pd.IsUnlocked(baseEntry)) pd.Unlock(baseEntry, true);
                    }
                    catch { }
                }

                // Radiant Slimepedia & collection unlock for nozzle-held pure & largo Radiants
                var sr = go.GetComponent<SlimeRadiant>();
                var appComp = go.GetComponent<SlimeAppearanceApplicator>();
                SlimeAppearance app = U.Alive(appComp) ? appComp.Appearance : null;
                if (!isRadiantAppearance && U.Alive(app) && RadiantLooks.IsRadiantAppearance(app))
                    isRadiantAppearance = true;
                bool isRad = isRadiantAppearance || (sr != null && sr.IsRadiant);
                if (!isRad) return true;

                SlimeDefinition radiantBase = sr != null && sr.IsRadiant ? sr.RadiantBaseType : null;
                if (radiantBase == null && def != null)
                {
                    if (!def.IsLargo) radiantBase = def;
                    else
                    {
                        string appName = U.Alive(app) ? (app.name ?? "") : "";
                        var bases = def.BaseSlimes;
                        if (bases != null)
                        {
                            for (int i = 0; i < bases.Length; i++)
                            {
                                var bs = bases[i];
                                if (bs != null && !string.IsNullOrEmpty(bs.name) && appName.Contains(bs.name + "Radiant", StringComparison.Ordinal))
                                {
                                    radiantBase = bs;
                                    break;
                                }
                            }
                        }
                    }
                }
                if (radiantBase == null) return true;

                if (sr != null && !sr.IsRadiant)
                {
                    // Never permanently stamp RadiantBaseType onto a slime wearing a GlitchSlime disguise
                    if (!U.Alive(app) || !GlitchSlime.IsDisguiseAppearance(app))
                    {
                        try { sr.SetRadiant(radiantBase); } catch { }
                    }
                }

                var rsd = sc.RadiantSlimeDirector;
                if (rsd != null)
                {
                    if (ident != null && sr != null && sr.IsRadiant && !sr.IsCollected)
                    {
                        try { rsd.CollectAndRegister(ident); } catch { }
                    }
                    if (sr != null && !sr.IsCollected)
                    {
                        double nowWorld = 0.0;
                        try { if (sc.TimeDirector != null) nowWorld = sc.TimeDirector.WorldTime(); } catch { }
                        try { rsd.RegisterNewRadiantAsCollected(radiantBase, nowWorld); } catch { }
                        try { sr.IsCollected = true; } catch { }
                    }
                    try { rsd.UnlockRadiantPediaEntry(radiantBase); } catch { }
                }

                try
                {
                    var pl = U.Player;
                    var vacItem = pl != null ? pl.GetComponentInChildren<Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem>(true) : null;
                    if (vacItem != null && vacItem.RadiantSlimePediaEntry != null && !pd.IsUnlocked(vacItem.RadiantSlimePediaEntry))
                        pd.Unlock(vacItem.RadiantSlimePediaEntry, true);
                }
                catch { }
                try
                {
                    if (PediaArt.RadiantBySlime.TryGetValue(radiantBase.Pointer, out var radEntry) && radEntry != null)
                    {
                        RadiantLooks.EnsureRadiantPediaCategory();
                        if (!pd.IsUnlocked(radEntry)) pd.Unlock(radEntry, true);
                    }
                }
                catch { }
            }
            catch (Exception e)
            {
                if (Diag.Enabled) ClassicSlimesMod.Log.Warning("TryUnlockPediaOnVacHold: " + e.Message);
                return false;
            }
            return true;
        }

        internal static void ClearSession()
        {
            CoopCompat.ClearSession();
            RadSlime.ClearSession();
            RadHud.ClearSession();
            QuantumSlime.ClearSession();
            MosaicSlime.ClearSession();
            ElasticGlassRig.ClearSession();
            SlimeFacets.ClearSession();
            QuicksilverSlime.ClearSession();
            GlitchSlime.ClearSession();
        }
    }

    [HarmonyPatch(typeof(SlimeEat), nameof(SlimeEat.Awake))]
    static class SlimeEatAwakePatch
    {
        static void Postfix(SlimeEat __instance)
        {
            try { Behaviours.OnSlimeAwake(__instance); }
            catch (Exception e) { ClassicSlimesMod.Log.Warning("Attach behaviours: " + e.Message); }
        }
    }

    // =====================================================================================================
    /// <summary>SR1 RadSource + RadSlimeExpand: radiation aura that periodically expands (x1.5) and collapses when sprayed with water.</summary>
    public class RadSlime : MonoBehaviour
    {
        public RadSlime(IntPtr ptr) : base(ptr) { }

        // SR1 RadAura: transform scale 3.2 on a sphere of RADIUS 1; our sphere mesh has diameter 1 -> 6.4 (3.0 on 4-6x gordo)
        const float AuraScale = 6.4f, GordoAuraScale = 3.0f;
        const float CoreRatio = 0.62f;
        public static readonly List<RadSlime> All = new();
        public bool NoExpand;

        IntPtr _absorberPlayerPtr;
        bool _started;
        float BaseAuraScale => _isGordo ? GordoAuraScale : AuraScale;

        internal static void ClearSession()
        {
            All.Clear();
            _radSpeaker = null;
            _radSpeakerFrame = -1;
        }

        void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
        }

        void OnDisable()
        {
            if (_radSpeaker == this) _radSpeaker = null;
            Snd.SetPlaying(_loop, false);
            Gfx.SetEmitting(_motes, false);
            if (_aura != null) _aura.SetActive(false);
            if (_core != null) _core.SetActive(false);
            _absorber = null;
            _absorberPlayerPtr = IntPtr.Zero;
        }

        void OnDestroy()
        {
            All.RemoveAll(r => !U.Alive(r) || r == this);
            if (_radSpeaker == this) _radSpeaker = null;
            Snd.SetPlaying(_loop, false);
            Gfx.SetEmitting(_motes, false);
        }

        public void OnWater()
        {
            _expandedUntil = 0f;
            _nextExpand = Mathf.Max(_nextExpand, Time.time + 2f);
        }

        public void OnGordoBurst()
        {
            _gordoBursted = true;
            _factor = 0f;
            _expandedUntil = 0f;
            if (_radSpeaker == this) _radSpeaker = null;
            if (_aura != null) _aura.SetActive(false);
            if (_core != null) _core.SetActive(false);
            Gfx.SetEmitting(_motes, false);
            Snd.SetPlaying(_loop, false);
        }

        static int _radSpeakerFrame = -1;
        static RadSlime _radSpeaker;
        static bool IsAudioLeader(RadSlime me)
        {
            if (Time.frameCount != _radSpeakerFrame)
            {
                _radSpeakerFrame = Time.frameCount;
                _radSpeaker = null;
                float best = float.MaxValue;
                var pl = U.Player;
                if (pl != null)
                {
                    var pp = pl.transform.position;
                    for (int i = All.Count - 1; i >= 0; i--)
                    {
                        var r = All[i];
                        if (!U.Alive(r)) { All.RemoveAt(i); continue; }
                        if (!r._started || r._loop == null || !r.isActiveAndEnabled || r._factor <= 0.02f || (r._vac != null && r._vac.IsHeld())) continue;
                        var ge = r._gordo;
                        if (ge != null && (ge.HasPopped() || ge.GetEatenCount() == GordoEat.ALREADY_BURST_FLAG)) continue;
                        float maxRange = r._isGordo ? 36f : (r._isLargo ? 28f : 24f);
                        float d2 = (r.transform.position - pp).sqrMagnitude;
                        if (d2 < maxRange * maxRange && d2 < best) { best = d2; _radSpeaker = r; }
                    }
                }
            }
            return _radSpeaker == me;
        }

        public static string AudioDiag()
        {
            var sp = _radSpeaker;
            bool hasLoop = sp != null && sp._loop != null;
            bool loopPlay = false;
            try { loopPlay = hasLoop && sp._loop.IsPlaying; } catch { }
            int auraClips = 0, geigerClips = 0;
            try { var ra = Snd.RadAura; if (ra != null && ra.AudioClips != null) auraClips = ra.AudioClips.Count; } catch { }
            try { var rg = Snd.RadGeiger; if (rg != null && rg.AudioClips != null) geigerClips = rg.AudioClips.Count; } catch { }
            float curRad = -1f;
            try
            {
                var sc = SceneContext.Instance;
                var ps = sc != null ? sc.PlayerState : null;
                if (ps != null) curRad = ps.GetCurrRad();
            }
            catch { }
            float expAgo = Time.time - RadHud.LastExposure;
            return $"radAll={All.Count} speaker={(sp != null ? sp.name : "none")} loop={hasLoop}/{loopPlay} auraClips={auraClips} geiger={RadHud.HasGeigerSource}/{RadHud.IsGeigerPlaying} geigerClips={geigerClips} expAgo={expAgo:0.00}s curRad={curRad:0.0}";
        }

        /// <summary>Dev: switch the dome look of every live rad slime.</summary>
        public static void RestyleAll()
        {
            foreach (var r in All)
            {
                if (!U.Alive(r) || !r._started) continue;
                r.BuildAuraVisuals();
                if (!r.isActiveAndEnabled)
                {
                    if (r._aura != null) r._aura.SetActive(false);
                    if (r._core != null) r._core.SetActive(false);
                    Gfx.SetEmitting(r._motes, false);
                }
            }
        }

        /// <summary>SR1 heat haze: a boiling refraction volume just inside the glass dome (only with the refracting dome).</summary>
        void MakeHaze()
        {
            if (_aura == null || _isGordo || Visuals.DomeIsBillboard(Visuals.DomeStyle) || !Cfg.RadHaze.Value) return;
            var m = Visuals.RadHazeMat;
            if (m != null) Visuals.Sphere("RadHaze", _aura.transform, Vector3.zero, 0.97f, m);
        }
        /// <summary>Dev: an extra sphere (clone of any material, key "RadDist") inside every live aura, e.g. a distortion test.</summary>
        public static void DevExtra(string template, float rel)
        {
            Material m = null;
            if (template != "off")
            {
                m = Mat.Clone("RadDist", template);
                if (m == null) return;
                m.hideFlags = HideFlags.DontUnloadUnusedAsset;
                Visuals.Mats["RadDist"] = m;
            }
            foreach (var r in All)
            {
                if (r == null || r._aura == null) continue;
                var old = r._aura.transform.Find("RadDist");
                if (old != null) Destroy(old.gameObject);
                if (m != null) Visuals.Sphere("RadDist", r._aura.transform, Vector3.zero, rel, m);
            }
        }

        const float ExpandFactor = 1.5f, ExpandingTime = 3f, ExpandedTime = 10f, CalmingTime = 0.2f, RecoveryTime = 1.2f;

        GameObject _aura, _core;
        ParticleSystem _motes;
        SECTR_PointSource _loop;
        SlimeEmotions _emo;
        SlimeAppearanceApplicator _app;
        Vacuumable _vac;
        CalmedByWaterSpray _calm;
        PlayerRadAbsorber _absorber;
        bool _isLargo, _isGordo, _radiantDome, _vacUnlocked;
        float _factor = 1f, _nextExpand, _expandedUntil, _fallbackTick, _phase;

        bool WantsRadiantDome()
        {
            if (_isGordo || _app == null || _app.Appearance == null) return false;
            var app = _app.Appearance;
            if (!_isLargo) return RadiantLooks.IsRadiantAppearance(app);
            var n = app.name ?? "";
            return n.Contains("RadRadiant", StringComparison.Ordinal);
        }

        void BuildAuraVisuals()
        {
            if (_aura != null) Destroy(_aura);
            if (_core != null) Destroy(_core);
            float scale = BaseAuraScale;
            if (_isGordo)
            {
                _aura = Visuals.MakeGordoDome(transform, new Vector3(0f, 0.5f, 0f), scale, _radiantDome);
                _core = null;
            }
            else
            {
                _aura = Visuals.MakeDome(transform, new Vector3(0f, 0.5f, 0f), scale, -1, _isLargo, _radiantDome);
                _core = MakeCore();
                MakeHaze();
            }
            Color c0 = _radiantDome ? new Color(0.45f, 0.96f, 1.00f, 1f) : new Color(0.75f, 1f, 0.40f, 1f);
            Color c1 = _radiantDome ? new Color(0.32f, 0.42f, 1.00f, 1f) : new Color(0.25f, 1f, 0.30f, 1f);
            var moteMat = _radiantDome ? Visuals.RadMoteRadiantMat : Visuals.RadMoteMat;
            if (_motes == null)
            {
                float rate = _isGordo ? 22f : (_isLargo ? 5f : 14f);
                float size0 = _isGordo ? 0.10f : 0.07f;
                float size1 = _isGordo ? 0.22f : 0.16f;
                float radius = _isGordo ? scale * 0.42f : 2.3f;
                int max = _isGordo ? 56 : (_isLargo ? 18 : 40);
                _motes = Gfx.Sparkles("RadMotes", transform, new Vector3(0f, 0.45f, 0f), moteMat, c0, c1, rate, 2.2f, size0, size1, radius, max, _isGordo ? 0.22f : 0.16f);
                if (_motes != null)
                {
                    try
                    {
                        var mm = _motes.main;
                        mm.gravityModifierMultiplier = -0.05f;
                        if (_isGordo) mm.scalingMode = ParticleSystemScalingMode.Hierarchy;
                    }
                    catch { }
                }
            }
            else
            {
                try
                {
                    var mm = _motes.main;
                    mm.startColor = new ParticleSystem.MinMaxGradient(c0, c1);
                    var r = _motes.GetComponent<ParticleSystemRenderer>();
                    if (r != null && moteMat != null) r.sharedMaterial = moteMat;
                }
                catch { }
            }
        }

        void Start()
        {
            _emo = GetComponent<SlimeEmotions>();
            _app = GetComponent<SlimeAppearanceApplicator>();
            _vac = GetComponent<Vacuumable>();
            _calm = GetComponent<CalmedByWaterSpray>();
            _gordo = GetComponent<GordoEat>();
            _gordoChecked = true;
            _isGordo = _gordo != null || GetComponent<GordoIdentifiable>() != null;
            try
            {
                var eat = GetComponent<SlimeEat>();
                _isLargo = !_isGordo && ((eat != null && eat.SlimeDefinition != null && eat.SlimeDefinition.IsLargo) || transform.lossyScale.x > 1.35f);
            }
            catch { }
            _radiantDome = WantsRadiantDome();
            BuildAuraVisuals();
            _phase = U.Rand(0f, 10f);
            if (!All.Contains(this)) All.Add(this);
            _loop = Snd.Loop(gameObject, Snd.RadAura);
            _nextExpand = Time.time + Delay();
            if (_gordo != null && (_gordo.HasPopped() || _gordo.GetEatenCount() == GordoEat.ALREADY_BURST_FLAG))
                OnGordoBurst();
            _started = true;
        }

        static int _rippleFrame = -1;
        /// <summary>The refraction ripples of the shared dome material crawl over the glass all the time (SR1 heat haze).</summary>
        static void ScrollRipples()
        {
            if (_rippleFrame == Time.frameCount) return;
            _rippleFrame = Time.frameCount;
            if (Visuals.DomeStyle != 0) return;
            float t = Time.time;
            var ofs = new Vector2(t * Visuals.RippleSpeed.x, t * Visuals.RippleSpeed.y);
            var m = Visuals.RadDomeMat;
            if (m != null && m.HasProperty("_NormalMap")) m.SetTextureOffset("_NormalMap", ofs);
            var lm = Visuals.LargoDome0();
            if (lm != null && lm != m && lm.HasProperty("_NormalMap")) lm.SetTextureOffset("_NormalMap", ofs);
            Visuals.ScrollExtraDomeNormals(ofs);
        }

        /// <summary>Dev / tests: start the SR1 expansion (x1.5 for 3 + 10 s) now.</summary>
        public void ForceExpand() { _nextExpand = 0f; _expandedUntil = 0f; }

        float Delay() => Mathf.Lerp(30f, 180f, 1f - U.Agitation(_emo));

        /// <summary>SR1 inner glow sphere: only with the SR2-style bubble looks (the SR1 refracting aura is one sphere).</summary>
        GameObject MakeCore() => Visuals.DomeHasCore(Visuals.DomeStyle)
            ? Visuals.Sphere("RadCore", transform, new Vector3(0f, 0.5f, 0f), AuraScale * CoreRatio, Visuals.RadCoreMat)
            : null;

        GordoEat _gordo;
        bool _gordoChecked, _gordoBursted;

        void Update()
        {
            float dt = Time.deltaTime;
            if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
            else if (dt > 0.25f) dt = 0.25f;
            if (!_gordoChecked) { _gordoChecked = true; _gordo = GetComponent<GordoEat>(); }
            if (!_isGordo)
            {
                bool wantRad = WantsRadiantDome();
                if (wantRad != _radiantDome) { _radiantDome = wantRad; BuildAuraVisuals(); }
            }
            bool burstedGordo = _gordo != null && (_gordo.HasPopped() || _gordo.GetEatenCount() == GordoEat.ALREADY_BURST_FLAG);
            if (burstedGordo)
            {
                if (!_gordoBursted) { _gordoBursted = true; OnGordoBurst(); }
                return;
            }
            _gordoBursted = false;
            bool calmed = _calm != null && _calm.IsCalmed();
            bool held = _vac != null && _vac.IsHeld();
            if (!_isGordo && _isLargo)
            {
                if (held) { if (!_vacUnlocked) _vacUnlocked = Behaviours.TryUnlockPediaOnVacHold(gameObject, _vac, _radiantDome); }
                else _vacUnlocked = false;
            }
            if (calmed)
            {
                _expandedUntil = 0f;
                _nextExpand += dt;
            }
            else if (!NoExpand && Time.time >= _nextExpand && Time.time >= _expandedUntil)
            {
                _expandedUntil = Time.time + ExpandingTime + ExpandedTime;
                _nextExpand = _expandedUntil + Delay();
                if (_motes != null && !held) { try { _motes.Emit(14); } catch { } }   // puff of radiation as it swells
            }
            float target = calmed ? 0f : (Time.time < _expandedUntil ? ExpandFactor : 1f);
            float rate = target < _factor
                ? (target < 1f ? 1f / CalmingTime : (ExpandFactor - 1f) / ExpandingTime)
                : (_factor < 1f ? 1f / RecoveryTime : (ExpandFactor - 1f) / ExpandingTime);
            _factor = Mathf.MoveTowards(_factor, target, rate * dt);

            bool show = !held && _factor > 0.02f;
            float baseScale = BaseAuraScale;
            // slow "breathing" of the aura (per slime phase), on top of the SR1 expansion
            float pulse = 1f + 0.035f * Mathf.Sin((Time.time + _phase) * 2.4f);
            ScrollRipples();
            if (_aura != null)
            {
                if (_aura.activeSelf != show) _aura.SetActive(show);
                if (show)
                {
                    if (!_isGordo && Visuals.DomeIsBillboard(Visuals.DomeStyle))
                    {
                        _aura.transform.localScale = Vector3.one * (baseScale * _factor * pulse);
                    }
                    else
                    {
                        // jelly wobble: the three axes swell and shrink out of step, so the dome never sits still
                        float w = Time.time + _phase * 3f;
                        var jelly = new Vector3(1f + 0.05f * Mathf.Sin(w * 2.1f), 1f + 0.055f * Mathf.Sin(w * 2.7f + 1.1f), 1f + 0.05f * Mathf.Sin(w * 1.75f + 2.3f));
                        _aura.transform.localScale = jelly * (baseScale * _factor * pulse);
                        // slow spin + sway: the refraction ripples of the glass dome crawl like SR1's heat haze
                        float t = Time.time + _phase * 7f;
                        _aura.transform.localRotation = Quaternion.Euler(14f * Mathf.Sin(t * 0.37f), t * Visuals.DomeSpin, 10f * Mathf.Sin(t * 0.29f + 1.3f));
                    }
                }
            }
            if (_core != null)
            {
                if (_core.activeSelf != show) _core.SetActive(show);
                if (show) _core.transform.localScale = Vector3.one * (baseScale * CoreRatio * Mathf.Max(_factor, 0.4f) * pulse);
            }
            Gfx.SetEmitting(_motes, show);
            Snd.SetPlaying(_loop, show && IsAudioLeader(this));

            if (dt <= 0f || !show || !Cfg.RadAuraDamagesPlayer.Value || RadHud.IsSuppressed) return;
            float worldScale = Mathf.Abs(transform.lossyScale.x);
            if (!float.IsFinite(worldScale) || worldScale < 0.05f) return;
            // BaseAuraScale is the DIAMETER of the (unit-diameter) aura sphere: irradiate only inside what is drawn
            float radius = 0.5f * baseScale * _factor * worldScale;
            var center = transform.position + Vector3.up * (0.5f * Mathf.Abs(transform.lossyScale.y));
            if (U.DistToPlayer(center) > radius + 0.35f) return;
            var p = U.Player;
            if (p == null) { _absorber = null; _absorberPlayerPtr = IntPtr.Zero; return; }
            if (p.Pointer != _absorberPlayerPtr)
            {
                _absorberPlayerPtr = p.Pointer;
                _absorber = p.GetComponent<PlayerRadAbsorber>();
                if (_absorber == null) _absorber = p.GetComponentInChildren<PlayerRadAbsorber>();
            }
            RadHud.LastExposure = Time.time;
            if (_absorber != null) _absorber.Absorb(gameObject, Cfg.RadPerSecond.Value * dt);
            else
            {
                var ps = SceneContext.Instance != null ? SceneContext.Instance.PlayerState : null;
                if (ps != null)
                {
                    int over = ps.AddRads(Cfg.RadPerSecond.Value * dt);
                    if ((over > 0 || ps.GetCurrRad() >= 100) && Time.time > _fallbackTick)
                    {
                        _fallbackTick = Time.time + 2f;
                        Dmg.Player(Cfg.RadDamagePerTick.Value, gameObject, "RadAbsorb", "SlimeAttack");
                    }
                }
                else if (Time.time > _fallbackTick) { _fallbackTick = Time.time + 2f; Dmg.Player(Cfg.RadDamagePerTick.Value, gameObject, "RadAbsorb", "SlimeAttack"); }
            }
        }
    }

    // =====================================================================================================
    /// <summary>SR1 QuantumSlimeSuperposition: emits "ghosts" (other possible realities) and, when agitated, swaps reality with one of them.</summary>
    public class QuantumSlime : MonoBehaviour
    {
        public QuantumSlime(IntPtr ptr) : base(ptr) { }

        const int MaxGhosts = 5;
        readonly List<QuantumGhost> _ghosts = new();
        SlimeEmotions _emo;
        Vacuumable _vac;
        CalmedByWaterSpray _calm;
        Rigidbody _rb;
        float _nextGhost, _nextTeleport, _born;
        // glass body: no vertex-shader wobble, so the whole slime squashes / stretches instead (body, face, spiral)
        readonly JellyRig _jelly = new();
        bool _jellyTried;
        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp] public JellyRig Jelly => _jelly;
        public string JellyInfo() => _jelly.Ok ? _jelly.Info() : $"jelly off (tried {_jellyTried})";

        bool _everBound, _vacUnlocked;

        void OnEnable()
        {
            _born = Time.time;
            try { FlushPendingWallRestores(); } catch { }
        }

        void LateUpdate()
        {
            if (!_jellyTried)
            {
                if ((!_everBound && Time.time - _born < 0.3f) || !Cfg.QuantumJelly.Value) return;
                _jellyTried = true;
                _everBound = true;
                if (_spiral == null && Cfg.QuantumJelly.Value) try { MakeSpiral(null, false); } catch { }
                try { _jelly.Init(transform, _spiralBody != null ? _spiralBody : JellyBody()); }
                catch (Exception e) { ClassicSlimesMod.Log.Warning("Quantum jelly: " + e.Message); }
                return;
            }
            if (!_jelly.Ok) return;
            try { _jelly.Tick(); }
            catch (Exception e) { _jelly.Fail(); ClassicSlimesMod.Log.Warning("Quantum jelly: " + e.Message); }
        }

        // largos keep their opaque wobbling body: no glass, no rig
        SkinnedMeshRenderer JellyBody()
        {
            var jelly = Visuals.QuantumJellyMade;
            if (jelly == null) return null;
            foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (r != null && r.sharedMaterial == jelly) return r;
            return null;
        }

        void Start()
        {
            _emo = GetComponent<SlimeEmotions>();
            _vac = GetComponent<Vacuumable>();
            _calm = GetComponent<CalmedByWaterSpray>();
            _rb = GetComponent<Rigidbody>();
            _nextGhost = Time.time + U.Rand(3f, 8f);
            _nextTeleport = Time.time + TeleportDelay();
            try { MakeSpiral(null, false); } catch (Exception e) { ClassicSlimesMod.Log.Warning("Quantum spiral: " + e.Message); }
        }

        float GhostDelay() => Mathf.Lerp(20f, 5f, U.Agitation(_emo));
        float TeleportDelay() => Mathf.Lerp(30f, 5f, U.Agitation(_emo));

        void Update()
        {
            if (_spiral != null && !_spiralPlaced) PlaceSpiral();
            if (_spiral != null && _spiralPlaced && SpiralSpin != 0f)
                _spiral.transform.localRotation = _spiralRot * Quaternion.Euler(0f, 0f, (Spiral3D.Clockwise ? 1f : -1f) * Time.time * SpiralSpin);
            try { UpdatePhase(); } catch (Exception e) { if (!_phaseErr) { _phaseErr = true; ClassicSlimesMod.Log.Warning("Quantum phase: " + e.Message); } }
            try { UpdateWalls(); } catch (Exception e) { if (!_wallErr) { _wallErr = true; ClassicSlimesMod.Log.Warning("Quantum walls: " + e.Message); } }
            _ghosts.RemoveAll(g => g == null);
            bool vacHeld = _vac != null && _vac.IsHeld() && _vac.Size != VacuumableSize.NORMAL;
            if (vacHeld) { if (!_vacUnlocked) _vacUnlocked = Behaviours.TryUnlockPediaOnVacHold(gameObject, _vac, false); }
            else _vacUnlocked = false;
            if (!Cfg.QuantumTeleports.Value) { if (_ghosts.Count > 0) ClearGhosts(false); return; }
            bool held = _vac != null && (_vac.IsHeld() || _vac.IsCaptive());
            bool calmed = _calm != null && _calm.IsCalmed();
            if (held || calmed)
            {
                if (_ghosts.Count > 0) ClearGhosts(calmed);
                _nextTeleport = Mathf.Max(_nextTeleport, Time.time + 3f);
                return;
            }
            float s = transform.lossyScale.x;
            if (Time.time >= _nextGhost)
            {
                _nextGhost = Time.time + GhostDelay();
                // a ghost is another place the slime could be: while it is solid (not hungry) never beyond a corral wall,
                // and never submerged under water or Classic Island's Y=-7 Slime Sea
                if (_ghosts.Count < MaxGhosts && U.Grounded(transform, s) && U.GroundPoint(transform.position, 2f * s, 10f, out var p)
                    && !QuicksilverGlideHelpers.IsUnderwater(p, 2.4f, 1.75f)
                    && (Phasing || !CrossesWall(transform.position, p + Vector3.up * (0.5f * s), s)))
                    SpawnGhost(p);
            }
            if (Time.time >= _nextTeleport)
            {
                _nextTeleport = Time.time + TeleportDelay();
                if ((!CoopCompat.IsCoop || CoopCompat.IsLocallySimulated(_rb)) && U.Agitation(_emo) > 0.1f && _ghosts.Count > 0)
                {
                    var target = ReachableGhost();
                    if (target != null) TeleportTo(target);
                }
            }
        }

        // ------------------------------------------------------------- hologram "phase" blink
        // SR1 quantum shader: now and then the slime drops out of phase - the body turns into a see-through hologram
        // (same shape, still animated: the body materials are swapped for a transparent scanline/static material with a
        // jumping glitch band) for a second or two, flickering back to solid for a frame now and then. Between phases it
        // has short glitch twitches. Fallback (no body material found): hide the renderers and show a scanline sphere.
        class Swap { public Renderer R; public int[] Idx; public Material[] Orig; }
        GameObject _holo;
        Material _holoMat;
        readonly List<Swap> _swapped = new();
        readonly List<Renderer> _hidden = new();
        readonly List<Renderer> _faces = new();   // eyes / mouth renderers: drop out now and then while see-through
        float _nextPhase, _phaseEnd, _nextFlick, _nextGlitch, _nextJump;
        bool _bodyOff, _fullPhase, _phaseErr, _wallErr;
        Vector2 _holoOfs;
        /// <summary>Dev (phase .. hold): no solid flicker-ins during a phase, so screenshots always catch the hologram.</summary>
        public static bool DevHold;
        /// <summary>Dev (qnophase): no hologram phases / glitch twitches at all.</summary>
        public static bool DevNoPhase;

        float PhaseDelay() => Mathf.Lerp(14f, 4f, U.Agitation(_emo)) * U.Rand(0.7f, 1.3f);

        internal static void ClearSession()
        {
            Walls.Clear();
            WallSet.Clear();
            _wallsAt = -999f;
            QuantumGhost.ClearAll();
        }

        Material HoloInstance()
        {
            if (_holoMat != null) return _holoMat;
            var src = Visuals.HoloMat;
            if (src == null) return null;
            _holoMat = new Material(src) { name = "QuantumHoloBody", hideFlags = HideFlags.DontUnloadUnusedAsset };
            _holoMat.SetTextureScale("_UnlitColorMap", new Vector2(1f, 1.5f));
            return _holoMat;
        }

        void UpdatePhase()
        {
            float now = Time.time;
            bool held = _vac != null && _vac.IsHeld();
            if (DevNoPhase) { if (_phaseEnd > 0f) EndPhase(); return; }
            if (_phaseEnd > 0f)
            {
                if (now >= _phaseEnd || held || !Cfg.QuantumHologram.Value) { EndPhase(); return; }
                if (_fullPhase && !DevHold && now >= _nextFlick)
                {
                    // mostly hologram, short flicker-ins of the solid body (the delay belongs to the state being entered)
                    bool off = !_bodyOff;
                    _nextFlick = now + (off ? U.Rand(0.15f, 0.45f) : U.Rand(0.03f, 0.07f));
                    SetBodyOff(off);
                }
                if (now >= _nextJump)
                {
                    // glitch: the torn band skips up / down (it scrolls in between), the face drops out now and then
                    _nextJump = now + U.Rand(0.08f, 0.3f);
                    _holoOfs = new Vector2(U.Rand(0f, 1f), _holoOfs.y + U.Rand(-0.3f, 0.3f));
                    if (_bodyOff) SetFace(U.Rand(0f, 1f) < 0.55f);
                }
                var ofs = new Vector2(_holoOfs.x, _holoOfs.y - now * 0.6f);
                if (_holoMat != null) _holoMat.SetTextureOffset("_UnlitColorMap", ofs);
                if (_holo != null && _holoMat != null)
                {
                    foreach (var r in _holo.GetComponentsInChildren<Renderer>(true))
                        if (r != null && r.sharedMaterial != _holoMat) r.sharedMaterial = _holoMat;
                }
                return;
            }
            if (_nextPhase <= 0f) { _nextPhase = now + U.Rand(3f, 10f); _nextGlitch = now + U.Rand(2f, 5f); }
            if (held || !Cfg.QuantumHologram.Value) return;
            if (now >= _nextPhase) { StartPhase(U.Rand(1.2f, 2.2f)); return; }
            if (now >= _nextGlitch)
            {
                _nextGlitch = now + Mathf.Lerp(8f, 2.5f, U.Agitation(_emo)) * U.Rand(0.7f, 1.3f);
                if (_nextPhase - now > 1f) StartPhase(U.Rand(0.12f, 0.25f), false);
            }
        }

        public void StartPhase(float seconds) => StartPhase(seconds, true);

        void StartPhase(float seconds, bool full)
        {
            float now = Time.time;
            if (_phaseEnd > 0f) { _phaseEnd = Mathf.Max(_phaseEnd, now + seconds); _fullPhase |= full; return; }
            _phaseEnd = now + seconds;
            _fullPhase = full;
            _nextFlick = now + U.Rand(0.25f, 0.5f);
            _nextJump = 0f;
            if (full) _nextPhase = _phaseEnd + PhaseDelay();
            _nextGlitch = Mathf.Max(_nextGlitch, _phaseEnd + U.Rand(1.5f, 4f));
            _swapped.Clear(); _hidden.Clear(); _faces.Clear();
            var holo = HoloInstance();
            var all = GetComponentsInChildren<Renderer>();
            foreach (var r in all)
            {
                if (!Phaseable(r) || holo == null) continue;
                var mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;
                var idx = new List<int>();
                var orig = new Material[mats.Length];
                bool face = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    orig[i] = m;
                    var sh = m != null ? m.shader : null;
                    if (sh == null) continue;
                    if (sh.name.Contains("Slime/Body") || m == Visuals.QuantumJellyMade) idx.Add(i);   // + the glass body
                    else if (sh.name.Contains("Slime/Face")) face = true;
                }
                if (idx.Count > 0) _swapped.Add(new Swap { R = r, Idx = idx.ToArray(), Orig = orig });
                else if (face || r.name == "MosaicElasticGlass" || r.name == "MosaicSlimeFacets") _faces.Add(r);
            }
            if (_swapped.Count == 0)
            {
                _faces.Clear();
                if (_holo == null) _holo = Visuals.MakeHolo(transform);
                if (_holo != null) _holo.SetActive(true);
                foreach (var r in all) if (Phaseable(r)) _hidden.Add(r);
            }
            SetBodyOff(true);
        }

        bool Phaseable(Renderer r)
        {
            if (r == null || !r.enabled || r.TryCast<ParticleSystemRenderer>() != null) return false;
            if (_holo != null && r.transform.IsChildOf(_holo.transform)) return false;
            if (r.GetComponentInParent<RadSlime>() != null && r.name.StartsWith("Rad")) return false;   // largo auras
            return true;
        }

        void SetBodyOff(bool off)
        {
            _bodyOff = off;
            foreach (var s in _swapped)
            {
                if (s.R == null) continue;
                var mats = s.R.sharedMaterials;
                if (mats == null) continue;
                foreach (var i in s.Idx)
                {
                    if (i >= mats.Length) continue;
                    if (off)
                    {
                        if (_holoMat != null) Gc.Set(mats, i, _holoMat);
                    }
                    else if (mats[i] == _holoMat && s.Orig[i] != null)
                    {
                        Gc.Set(mats, i, s.Orig[i]);
                    }
                }
                s.R.sharedMaterials = mats;
            }
            foreach (var r in _hidden) if (r != null) r.enabled = !off;
            if (_spiral != null) _spiral.SetActive(!off);   // the hologram has no spiral inside
            SetFace(!off);
        }

        void SetFace(bool on)
        {
            foreach (var r in _faces) if (r != null) r.enabled = on;
        }

        // ------------------------------------------------------------- SR1 spiral inside the jelly
        GameObject _spiral;
        SkinnedMeshRenderer _spiralBody;
        bool _spiralPlaced;
        /// <summary>Spiral centre from the body centre in body heights (x right, y up, z towards the face), size in body heights.</summary>
        public static Vector3 SpiralOfs = new(0f, 0.10f, 0.27f);   // around the mouth (SR2's face sits high)
        public static float SpiralSize = 1f;
        /// <summary>Slow spin of the spiral about its axis (degrees per second).</summary>
        public static float SpiralSpin = 15f;
        Quaternion _spiralRot = Quaternion.identity;

        bool MakeSpiral(Material mat, bool force)
        {
            if (!force && !Cfg.QuantumJelly.Value) return false;
            var jelly = Visuals.QuantumJellyMat();
            SkinnedMeshRenderer body = null;
            foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var m = r != null ? r.sharedMaterial : null;
                if (m == null) continue;
                if ((jelly != null && m == jelly) || (force && m.shader != null && m.shader.name.Contains("Slime/Body"))) { body = r; break; }
            }
            if (body == null) return false;   // largos keep their opaque body: no spiral
            var sm = mat != null ? mat : Visuals.QuantumSpiralMat;
            if (sm == null) return false;
            RemoveSpiral();
            _spiral = Gfx.MeshObj("QSpiral", transform, Spiral3D.Mesh, sm, Vector3.zero, 1f);
            _spiralBody = body;
            _spiralPlaced = false;
            PlaceSpiral();
            if (_bodyOff) _spiral.SetActive(false);
            return true;
        }

        void PlaceSpiral()
        {
            if (_spiral == null || _spiralBody == null) return;
            var b = U.RootBounds(transform, _spiralBody);
            float h = b.size.y;
            if (h < 0.2f) return;
            // below the bone root, so the spiral follows the jelly (squash / stretch, lean) and the body animations
            var st = _spiral.transform;
            var visRoot = JellyRig.VisRoot(transform, _spiralBody);
            var parent = visRoot != null ? visRoot : transform;
            if (st.parent != parent) st.SetParent(parent, false);
            st.position = transform.TransformPoint(b.center + SpiralOfs * h);
            _spiralRot = Quaternion.Inverse(parent.rotation) * transform.rotation;
            st.localRotation = _spiralRot;
            float rel = Mathf.Max(1e-4f, parent.lossyScale.x / Mathf.Max(1e-4f, transform.lossyScale.x));
            st.localScale = Vector3.one * (h * SpiralSize / rel);
            _spiralPlaced = true;
        }

        public void RemoveSpiral() { if (_spiral != null) Object.Destroy(_spiral); _spiral = null; }
        public bool RebuildSpiral(Material mat) => MakeSpiral(mat, true);
        public void ReplaceSpiral() { _spiralPlaced = false; PlaceSpiral(); }
        public string SpiralInfo()
        {
            if (_spiral == null) return "no spiral";
            if (_spiralBody == null) return $"spiral at {_spiral.transform.localPosition} scale {_spiral.transform.localScale.x:0.00} body <null>";
            var rb = U.RootBounds(transform, _spiralBody);
            return $"spiral at {_spiral.transform.localPosition} scale {_spiral.transform.localScale.x:0.00} body {rb.center} h {rb.size.y:0.00}";
        }

        void EndPhase()
        {
            _phaseEnd = 0f;
            SetBodyOff(false);
            _swapped.Clear(); _hidden.Clear(); _faces.Clear();
            if (_holo != null) _holo.SetActive(false);
        }

        // vacuumed / unloaded mid-phase: never leave the hologram material or a hidden face behind
        void OnDisable()
        {
            if (_phaseEnd > 0f) EndPhase();
            try { RestoreWalls(); } catch { }
            ClearGhosts(false);
            _jelly.Restore();
            _jellyTried = false;
        }

        // ------------------------------------------------------------- phasing through corral walls
        // Hungry (above the game's own cutoff SlimeEmotions.HUNGRY_CUTOFF: the hungry face) -> the slime is "elsewhere"
        // enough to drift through corral walls (collisions with every wall collider of every corral (WallUpgrader
        // standard + upgrade walls) are ignored). Fed again -> solid again at once; if it is still inside a wall it steps
        // back to the side it came from. While solid, its ghosts and teleports never cross a corral wall either.
        // Before 1.3.4 a fed slime swapped places with ghosts that had wandered through the walls, kept ignoring the
        // walls until it was out of the wall (on either side), and new / normally fed slimes (hunger 0.5) counted as hungry.
        static readonly List<Collider> Walls = new();
        static readonly HashSet<IntPtr> WallSet = new();
        static float _wallsAt = -999f;
        readonly List<Collider> _ignored = new();
        readonly List<IntPtr> _ignoredPtrs = new();
        readonly HashSet<IntPtr> _ignoredSet = new();
        readonly Dictionary<IntPtr, Collider> _pendingRestore = new();
        Collider[] _cols;
        float _nextWallCheck;

        static bool CanToggleCollision(Collider a, Collider b) =>
            U.Alive(a) && U.Alive(b)
            && a.enabled && b.enabled && a.gameObject.activeInHierarchy && b.gameObject.activeInHierarchy;

        void FlushPendingWallRestores()
        {
            if (_pendingRestore.Count == 0) return;
            RefreshOwnColliders();
            if (_cols == null || _cols.Length == 0) return;
            var keys = new List<IntPtr>(_pendingRestore.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                IntPtr k = keys[i];
                if (!_pendingRestore.TryGetValue(k, out var w) || !U.Alive(w))
                {
                    _pendingRestore.Remove(k);
                    continue;
                }
                if (!w.enabled || !w.gameObject.activeInHierarchy) continue;
                bool anyLive = false;
                bool allRestored = true;
                foreach (var c in _cols)
                {
                    if (!U.Alive(c)) continue;
                    anyLive = true;
                    if (CanToggleCollision(c, w)) Physics.IgnoreCollision(c, w, false);
                    else allRestored = false;
                }
                if (!anyLive || allRestored) _pendingRestore.Remove(k);
            }
        }
        Vector3 _lastClear;     // last spot where it was not inside a corral wall
        bool _hasClear;
        // corral walls around the slime with their bounds, cached: its ghosts test them every few frames
        readonly List<Collider> _nearWalls = new();
        readonly List<Vector3> _nearMin = new(), _nearMax = new();
        float _nearAt = -999f;
        Vector3 _nearPos;
        public bool Phasing => _ignored.Count > 0;

        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
        static bool IsVerticalCorralWall(Collider c)
        {
            if (c == null || c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy) return false;
            try
            {
                var il2 = c.GetIl2CppType();
                if (il2 != null && string.Equals(il2.Name, "TerrainCollider", StringComparison.Ordinal)) return false;
            }
            catch { }
            string n = c.name ?? "";
            if (n.IndexOf("floor", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("ground", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("terrain", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("plot", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("plaza", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("island", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            var b = c.bounds;
            // Reject flat/horizontal floor slabs so Quantum NEVER disables ground collision!
            if (b.size.y < 0.8f && (b.size.x > 4f || b.size.z > 4f)) return false;
            return true;
        }

        static void RefreshWalls()
        {
            for (int i = 0; i < Walls.Count; i++)
                if (Walls[i] == null) { _wallsAt = -999f; break; }
            if (Time.time - _wallsAt < 10f) return;
            _wallsAt = Time.time;
            Walls.Clear(); WallSet.Clear();
            foreach (var w in Object.FindObjectsOfType<WallUpgrader>())
            {
                if (w == null) continue;
                foreach (var root in new[] { w.StandardWalls, w.UpgradeWalls })
                {
                    if (root == null) continue;
                    foreach (var c in root.GetComponentsInChildren<Collider>(true))
                        if (IsVerticalCorralWall(c) && WallSet.Add(c.Pointer)) Walls.Add(c);
                }
            }
        }

        public static int WallCount { get { RefreshWalls(); return Walls.Count; } }

        void RefreshNearWalls()
        {
            var pos = transform.position;
            if (Time.time - _nearAt < 2f && (pos - _nearPos).sqrMagnitude < 25f) return;
            _nearAt = Time.time; _nearPos = pos;
            RefreshWalls();
            _nearWalls.Clear(); _nearMin.Clear(); _nearMax.Clear();
            foreach (var w in Walls)
            {
                if (w == null) continue;
                var b = w.bounds;
                if (b.SqrDistance(pos) > 1600f) continue;   // 40 m: ghosts appear within 10 m and wander a few metres
                _nearWalls.Add(w); _nearMin.Add(b.min); _nearMax.Add(b.max);
            }
        }

        /// <summary>True when the straight way a -> b (both at body-root height) goes through a corral wall.</summary>
        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
        public bool CrossesWall(Vector3 a, Vector3 b, float scale)
        {
            RefreshNearWalls();
            if (_nearWalls.Count == 0) return false;
            var mid = (a + b) * 0.5f;
            float reach = (b - a).magnitude * 0.5f + 1.5f * scale + 0.5f;
            // the root sits about half a body above the ground: one ray near the feet, one at body height
            var feet = Vector3.up * (-0.2f * scale);
            var body = Vector3.up * (0.4f * scale);
            for (int i = 0; i < _nearWalls.Count; i++)
            {
                if (U.SqrDistance(_nearMin[i], _nearMax[i], mid) > reach * reach) continue;
                var w = _nearWalls[i];
                if (w == null) continue;
                if (U.SegmentHits(w, a + feet, b + feet) || U.SegmentHits(w, a + body, b + body)) return true;
            }
            return false;
        }

        /// <summary>A ghost to swap places with. While solid, the ghosts beyond a corral wall collapse first; hungry
        /// (phasing) -> any ghost, as before.</summary>
        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
        QuantumGhost ReachableGhost()
        {
            if (!Phasing) DropGhostsBeyondWalls();
            _ghosts.RemoveAll(g => g == null);
            return _ghosts.Count > 0 ? _ghosts[U.Rng.Next(_ghosts.Count)] : null;
        }

        /// <summary>Ghosts on the other side of a corral wall from a solid slime collapse (e.g. right after it ate).</summary>
        void DropGhostsBeyondWalls()
        {
            float s = transform.lossyScale.x;
            var from = transform.position;
            for (int i = _ghosts.Count - 1; i >= 0; i--)
            {
                var g = _ghosts[i];
                if (g == null) { _ghosts.RemoveAt(i); continue; }
                if (!CrossesWall(from, g.transform.position + Vector3.up * (0.5f * s), s)) continue;
                _ghosts.RemoveAt(i);
                g.Pop(true);
            }
        }

        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
        Collider FindIgnoredWall()
        {
            if (_ignoredSet.Count == 0) return null;
            float r = 0.55f * Mathf.Max(0.3f, transform.lossyScale.x);
            foreach (var c in Physics.OverlapSphere(transform.position, r, ~0, QueryTriggerInteraction.Ignore))
                if (c != null && _ignoredSet.Contains(c.Pointer)) return c;
            return null;
        }

        void RefreshOwnColliders()
        {
            bool need = _cols == null;
            if (!need)
            {
                for (int i = 0; i < _cols.Length; i++)
                    if (_cols[i] == null) { need = true; break; }
            }
            if (!need) return;
            var l = new List<Collider>();
            foreach (var c in GetComponentsInChildren<Collider>()) if (c != null && !c.isTrigger) l.Add(c);
            _cols = l.ToArray();
        }

        void PruneIgnoredWalls(Vector3 pos)
        {
            for (int i = _ignored.Count - 1; i >= 0; i--)
            {
                var w = _ignored[i];
                IntPtr wp = i < _ignoredPtrs.Count ? _ignoredPtrs[i] : IntPtr.Zero;
                if (!U.Alive(w))
                {
                    if (wp != IntPtr.Zero) _ignoredSet.Remove(wp);
                    _ignored.RemoveAt(i);
                    if (i < _ignoredPtrs.Count) _ignoredPtrs.RemoveAt(i);
                    continue;
                }
                if (!w.enabled || !w.gameObject.activeInHierarchy)
                {
                    // Defer Physics.IgnoreCollision(..., false) until both colliders are active again
                    _pendingRestore[w.Pointer] = w;
                    _ignoredSet.Remove(wp);
                    _ignored.RemoveAt(i);
                    if (i < _ignoredPtrs.Count) _ignoredPtrs.RemoveAt(i);
                    continue;
                }
                if (w.bounds.SqrDistance(pos) > 625f) // > 25 m away: restore collision & stop tracking
                {
                    bool restoredAll = true;
                    if (_cols != null)
                        foreach (var c in _cols)
                        {
                            if (!U.Alive(c)) continue;
                            if (CanToggleCollision(c, w)) Physics.IgnoreCollision(c, w, false);
                            else restoredAll = false;
                        }
                    if (!restoredAll) _pendingRestore[w.Pointer] = w;
                    _ignoredSet.Remove(wp);
                    _ignored.RemoveAt(i);
                    if (i < _ignoredPtrs.Count) _ignoredPtrs.RemoveAt(i);
                }
            }
            if (_ignored.Count == 0 && _ignoredSet.Count > 0) _ignoredSet.Clear();
        }

        void UpdateWalls()
        {
            if (Time.time < _nextWallCheck) return;
            _nextWallCheck = Time.time + 0.3f;
            if (_pendingRestore.Count > 0) FlushPendingWallRestores();
            var pos = transform.position;
            if (!QuicksilverGlideHelpers.IsFinite(pos)) return;
            // Classic Island has no corrals: never phase walls on the island and always restore any carried ignores
            if (ClassicIsland.Built && ClassicIsland.IsOnIsland(pos))
            {
                if (_ignored.Count > 0) RestoreWalls();
                _lastClear = pos; _hasClear = true;
                return;
            }
            if (_ignored.Count > 0) PruneIgnoredWalls(pos);
            bool held = _vac != null && (_vac.IsHeld() || _vac.IsCaptive());
            bool want = Cfg.QuantumPhaseWalls.Value && !held && U.IsHungry(_emo);
            if (want)
            {
                RefreshWalls();
                RefreshOwnColliders();
                foreach (var w in Walls)
                {
                    if (!U.Alive(w) || !w.enabled || !w.gameObject.activeInHierarchy || _ignoredSet.Contains(w.Pointer)) continue;
                    if (w.bounds.SqrDistance(pos) > 400f) continue;
                    bool applied = false;
                    foreach (var c in _cols)
                    {
                        if (!CanToggleCollision(c, w)) continue;
                        Physics.IgnoreCollision(c, w, true);
                        applied = true;
                    }
                    if (!applied) continue;
                    _pendingRestore.Remove(w.Pointer);
                    _ignored.Add(w); _ignoredPtrs.Add(w.Pointer); _ignoredSet.Add(w.Pointer);
                }
                bool inside = _ignored.Count > 0 && FindIgnoredWall() != null;
                if (!inside) { _lastClear = pos; _hasClear = true; }
                else if (_phaseEnd <= 0f && Cfg.QuantumHologram.Value) StartPhase(0.6f);
                return;
            }
            if (_ignored.Count == 0) { _lastClear = pos; _hasClear = true; return; }
            // fed while still inside a wall: it does not finish the pass, it steps back to the side it came from
            // (held by the vacuum -> the vacuum pulls it out; the walls come back once it is out, as before)
            var hitWall = FindIgnoredWall();
            if (hitWall != null && (held || (CoopCompat.IsCoop && !CoopCompat.IsLocallySimulated(_rb)) || !StepBackOutOfWall(hitWall))) return;
            RestoreWalls();
            DropGhostsBeyondWalls();
        }

        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
        bool StepBackOutOfWall(Collider hitWall)
        {
            var pos = transform.position;
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            Vector3 to;
            if (_hasClear && (_lastClear - pos).sqrMagnitude <= 16f && QuicksilverGlideHelpers.IsFinite(_lastClear))
            {
                to = _lastClear + Vector3.up * 0.05f;
            }
            else if (hitWall != null)
            {
                // Fallback when _lastClear is stale/far: step horizontally out of the overlapping corral wall onto solid ground
                var mc = hitWall.TryCast<MeshCollider>();
                var closest = (mc == null || mc.convex) ? hitWall.ClosestPoint(pos) : hitWall.bounds.center;
                var away = pos - closest;
                away.y = 0f;
                if (away.sqrMagnitude < 1e-4f) away = pos - hitWall.bounds.center;
                away.y = 0f;
                if (away.sqrMagnitude < 1e-4f) away = Vector3.forward;
                to = pos + away.normalized * (0.95f * s);
            }
            else return false;

            // Ensure destination sits above solid ground so stepping out of a wall never pushes Quantum through terrain
            if (Physics.Raycast(to + Vector3.up * (1.8f * s), Vector3.down, out var gh, 4.5f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
                to.y = Mathf.Max(to.y, gh.point.y + 0.50f * s);
            else if (!_hasClear)
                return false;

            if (_rb != null) { _rb.position = to; if (!_rb.isKinematic) _rb.linearVelocity = Vector3.zero; }
            transform.position = to;
            if (Cfg.QuantumHologram.Value) StartPhase(U.Rand(0.4f, 0.6f));
            return true;
        }

        void RestoreWalls()
        {
            foreach (var w in _ignored)
            {
                if (!U.Alive(w)) continue;
                bool restoredAll = false;
                if (_cols != null && _cols.Length > 0 && w.enabled && w.gameObject.activeInHierarchy)
                {
                    restoredAll = true;
                    foreach (var c in _cols)
                    {
                        if (!U.Alive(c)) continue;
                        if (CanToggleCollision(c, w)) Physics.IgnoreCollision(c, w, false);
                        else restoredAll = false;
                    }
                }
                if (!restoredAll)
                    _pendingRestore[w.Pointer] = w;
            }
            _ignored.Clear(); _ignoredPtrs.Clear(); _ignoredSet.Clear();
        }

        public void SpawnGhost(Vector3 p)
        {
            var g = Visuals.MakeGhost(this, p);
            if (g == null) return;
            _ghosts.Add(g);
            Snd.Play(Snd.QuantumGhost, p);
        }

        void TeleportTo(QuantumGhost g)
        {
            if (g == null) return;
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            var gPos = g.transform.position;
            if (!QuicksilverGlideHelpers.IsFinite(gPos)) { _ghosts.Remove(g); g.Pop(false); return; }
            if (!Physics.Raycast(gPos + Vector3.up * (1.6f * s), Vector3.down, out var gh, 3.6f * s, U.GroundMask, QueryTriggerInteraction.Ignore)
                || gh.normal.y < 0.55f
                || QuicksilverGlideHelpers.IsUnderwater(gh.point, 2.4f, 1.65f))
            {
                _ghosts.Remove(g);
                g.Pop(true);
                return;
            }
            float slopeLift = 0.06f + Mathf.Clamp((1f - gh.normal.y) * 0.28f * s, 0f, 0.20f * s);
            var to = gh.point + Vector3.up * (0.5f * s + slopeLift);
            if (!QuicksilverGlideHelpers.IsFinite(to)
                || Physics.CheckSphere(to + Vector3.up * (0.18f * s), 0.26f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
            {
                _ghosts.Remove(g);
                g.Pop(true);
                return;
            }
            var from = transform.position + Vector3.up * (0.5f * s);
            Fx.Play("FX Despawn", from);
            Snd.Play(Snd.QuantumWarp, from);
            if (_rb != null) { _rb.position = to; if (!_rb.isKinematic) _rb.linearVelocity = Vector3.zero; }
            transform.position = to;
            Fx.Play("FX Slime Spawn", to + Vector3.up * 0.5f);
            Snd.Play(Snd.QuantumWarp, to);
            _ghosts.Remove(g);
            g.Pop(false);
            // arrives out of phase: a short see-through hologram flicker before it is solid again
            if (Cfg.QuantumHologram.Value) StartPhase(U.Rand(0.6f, 0.9f));
        }

        /// <summary>Dev: swap reality with a ghost right now (spawns one beside the slime if it has none).</summary>
        public void DevTeleport()
        {
            _ghosts.RemoveAll(g => g == null);
            if (_ghosts.Count == 0)
            {
                var cam = Camera.main;
                var gp = transform.position + (cam != null ? cam.transform.right : Vector3.right) * 1.6f;
                if (Physics.Raycast(gp + Vector3.up * 2.0f, Vector3.down, out var gh, 5.0f, U.GroundMask, QueryTriggerInteraction.Ignore))
                    gp = gh.point;
                SpawnGhost(gp);
            }
            if (_ghosts.Count > 0) TeleportTo(_ghosts[U.Rng.Next(_ghosts.Count)]);
        }

        public void OnWater() => ClearGhosts(true);

        void ClearGhosts(bool fx)
        {
            foreach (var g in _ghosts) if (g != null) g.Pop(fx);
            _ghosts.Clear();
        }

        void OnDestroy()
        {
            if (_phaseEnd > 0f) try { EndPhase(); } catch { }
            foreach (var g in _ghosts) if (g != null) g.Pop(false);
            _ghosts.Clear();
            try { RestoreWalls(); } catch { }
            _pendingRestore.Clear();
            _nearWalls.Clear();
            _nearMin.Clear();
            _nearMax.Clear();
            if (_holoMat != null) Object.Destroy(_holoMat);
        }
    }

    public class QuantumGhost : MonoBehaviour
    {
        public QuantumGhost(IntPtr ptr) : base(ptr) { }

        static readonly List<QuantumGhost> All = new();
        public QuantumSlime Owner;
        float _born, _life, _phase, _nextTurn, _nextWallProbe;
        Vector3 _vel, _scale;
        bool _popped;

        internal static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                var g = All[i];
                if (g != null) { g._popped = true; Object.Destroy(g.gameObject); }
            }
            All.Clear();
        }

        void Start()
        {
            All.Add(this);
            _born = Time.time;
            _life = U.Rand(40f, 70f);
            _phase = U.Rand(0f, 10f);
            _scale = transform.localScale;
            // Snap cleanly onto sloped SR2 or Classic Island custom MeshCollider terrain (world Y = -6..+54)
            if (Physics.Raycast(transform.position + Vector3.up * 1.8f, Vector3.down, out var gh, 4.5f, U.GroundMask, QueryTriggerInteraction.Ignore)
                && gh.normal.y >= 0.55f)
            {
                var p = transform.position;
                p.y = gh.point.y;
                transform.position = p;
            }
            Fx.Play("FX Slime Spawn", transform.position + Vector3.up * 0.5f, 0.7f);
        }

        void OnDestroy()
        {
            All.Remove(this);
        }

        void Update()
        {
            if (_popped) return;
            if (Owner == null || !Owner.isActiveAndEnabled) { Pop(false); return; }
            if (Time.time - _born > _life || (Owner.transform.position - transform.position).sqrMagnitude > 45f * 45f)
            {
                Pop(Time.time - _born > _life);
                return;
            }
            float dt = Time.deltaTime;
            if (!float.IsFinite(dt) || dt <= 0f) return;
            if (dt > 0.25f) dt = 0.25f;
            if (Time.time > _nextTurn)
            {
                _nextTurn = Time.time + U.Rand(1.5f, 4f);
                float a = U.Rand(0f, Mathf.PI * 2f);
                _vel = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * U.Rand(0.15f, 0.7f);
            }
            var p = transform.position + _vel * dt;
            bool moved = true;
            if (Physics.Raycast(p + Vector3.up * 1.4f, Vector3.down, out var hit, 3.0f, U.GroundMask, QueryTriggerInteraction.Ignore)
                && hit.normal.y >= 0.58f
                && Mathf.Abs(hit.point.y - transform.position.y) <= 0.90f
                && !QuicksilverGlideHelpers.IsUnderwater(hit.point, 2.4f, 1.65f))
            {
                p.y = hit.point.y;
            }
            else { _vel = -_vel; p = transform.position; moved = false; }
            // the ghost of a solid (not hungry) slime turns back at a corral wall instead of drifting through it
            if (moved && Time.time >= _nextWallProbe && !Owner.Phasing)
            {
                _nextWallProbe = Time.time + 0.1f;
                float s = Owner.transform.lossyScale.x, speed = _vel.magnitude;
                if (speed > 1e-3f)
                {
                    var lift = Vector3.up * (0.5f * s);
                    var ahead = p + _vel * (0.6f * s / speed);
                    if (Owner.CrossesWall(transform.position + lift, ahead + lift, s)) { _vel = -_vel; p = transform.position; }
                }
            }
            transform.position = p;
            if (_vel.sqrMagnitude > 0.001f)
                transform.rotation = Quaternion.Slerp(transform.rotation, QuicksilverGlideHelpers.SafeLookRotation(_vel, Vector3.up, transform.rotation), dt * 2f);
            float t = (Time.time + _phase) * 2.4f;
            float sq = Mathf.Sin(t) * 0.07f;
            float flick = (Mathf.Sin(t * 7.3f) > 0.97f) ? 0.92f : 1f;
            transform.localScale = new Vector3(_scale.x * (1f + sq), _scale.y * (1f - sq), _scale.z * (1f + sq)) * flick;
        }

        public void Pop(bool fx)
        {
            if (_popped) return;
            _popped = true;
            if (fx)
            {
                Fx.Play("FX Despawn", transform.position + Vector3.up * 0.5f, 0.7f);
                Snd.Play(Snd.QuantumGhostPop, transform.position);
            }
            Destroy(gameObject);
        }
    }

    // =====================================================================================================
    /// <summary>SR1 GlintController + MosaicAttractor: shimmering tiles lure slimes in daylight; glints form in the air, ripen, fall and burst into flame.</summary>
    public class MosaicSlime : MonoBehaviour
    {
        public MosaicSlime(IntPtr ptr) : base(ptr) { }

        const int MaxGlints = 3;
        public static readonly List<MosaicSlime> All = new();
        static int _mosaicSpeakerFrame = -1;
        static MosaicSlime _mosaicSpeaker;

        internal static void ClearSession()
        {
            All.Clear();
            _mosaicSpeaker = null;
            _mosaicSpeakerFrame = -1;
            MosaicGlint.ClearAll();
        }
        static bool IsAudioLeader(MosaicSlime me)
        {
            if (Time.frameCount != _mosaicSpeakerFrame)
            {
                _mosaicSpeakerFrame = Time.frameCount;
                _mosaicSpeaker = null;
                float best = 11f * 11f;
                var pl = U.Player;
                if (pl != null)
                {
                    var pp = pl.transform.position;
                    for (int i = All.Count - 1; i >= 0; i--)
                    {
                        var m = All[i];
                        if (m == null) { All.RemoveAt(i); continue; }
                        if (!m.isActiveAndEnabled || (m._vac != null && m._vac.IsHeld())) continue;
                        float d2 = (m.transform.position - pp).sqrMagnitude;
                        if (d2 < best) { best = d2; _mosaicSpeaker = m; }
                    }
                }
            }
            return _mosaicSpeaker == me;
        }

        readonly List<MosaicGlint> _glints = new();
        SlimeEmotions _emo;
        SlimeAppearanceApplicator _app;
        Vacuumable _vac;
        CalmedByWaterSpray _calm;
        Rigidbody _rb;
        SECTR_PointSource _loop;
        bool _isLargo, _lastRadiant, _vacUnlocked;
        double _nextGlint;
        float _nextPull, _nextFlare;
        ParticleSystem _stars;
        readonly GameObject[] _flares = new GameObject[2];
        readonly float[] _flareT = { -1f, -1f };
        readonly float[] _flareSize = new float[2];

        bool IsRadiant => _app != null && RadiantLooks.IsRadiantAppearance(_app.Appearance);

        void Start()
        {
            _emo = GetComponent<SlimeEmotions>();
            _app = GetComponent<SlimeAppearanceApplicator>();
            _vac = GetComponent<Vacuumable>();
            _calm = GetComponent<CalmedByWaterSpray>();
            _rb = GetComponent<Rigidbody>();
            try { var eat = GetComponent<SlimeEat>(); _isLargo = (eat != null && eat.SlimeDefinition != null && eat.SlimeDefinition.IsLargo) || transform.lossyScale.x > 1.35f; } catch { }
            if (!All.Contains(this)) All.Add(this);
            _loop = Snd.Loop(gameObject, Snd.MosaicAura);
            _lastRadiant = IsRadiant;
            // SR1 look: white four-point stars twinkling on the glass + occasional glint flares (opal/cyan-pink on Radiant)
            _stars = Gfx.Sparkles("MosaicStars", transform, new Vector3(0f, 0.55f, 0f), Visuals.StarMat,
                _lastRadiant ? new Color(1f, 0.78f, 0.98f, 1f) : Color.white,
                _lastRadiant ? new Color(0.55f, 0.92f, 1f, 1f) : new Color(0.7f, 0.9f, 1f, 1f),
                _isLargo ? 0.9f : 2.2f, 0.75f, 0.20f, _isLargo ? 0.34f : 0.46f, 0.5f, _isLargo ? 4 : 8);
            for (int i = 0; i < _flares.Length; i++)
            {
                _flares[i] = Gfx.Billboard("MosaicFlare", transform, Visuals.FlareMat, Vector3.zero, 0f);
                _flares[i].SetActive(false);
                var bb = _flares[i].GetComponent<Billboard>(); if (bb != null) bb.Spin = i == 0 ? 60f : -45f;
            }
            _nextFlare = Time.time + U.Rand(0.8f, 2.8f);
            var td = SceneContext.Instance != null ? SceneContext.Instance.TimeDirector : null;
            if (td != null) _nextGlint = td.HoursFromNow(U.Rand(0.15f, 0.7f));
        }

        void Flares(bool show)
        {
            float now = Time.time;
            if (show && now > _nextFlare)
            {
                _nextFlare = now + (_isLargo ? U.Rand(2.8f, 6.5f) : U.Rand(1.0f, 2.8f));
                for (int i = 0; i < _flares.Length; i++)
                {
                    if (_flares[i] == null || _flareT[i] >= 0f) continue;
                    var d = UnityEngine.Random.onUnitSphere; d.y = Mathf.Abs(d.y) * 0.8f + 0.1f;
                    _flares[i].transform.localPosition = new Vector3(0f, 0.5f, 0f) + d.normalized * 0.52f;
                    _flareT[i] = 0f; _flareSize[i] = _isLargo ? U.Rand(0.32f, 0.55f) : U.Rand(0.50f, 0.85f);
                    _flares[i].SetActive(true);
                    break;
                }
            }
            for (int i = 0; i < _flares.Length; i++)
            {
                if (_flares[i] == null || _flareT[i] < 0f) continue;
                _flareT[i] += Time.deltaTime / 0.55f;
                if (_flareT[i] >= 1f || !show) { _flareT[i] = -1f; _flares[i].SetActive(false); continue; }
                float k = Mathf.Sin(_flareT[i] * Mathf.PI);
                _flares[i].transform.localScale = Vector3.one * (_flareSize[i] * k * k);
            }
        }

        void Update()
        {
            _glints.RemoveAll(g => g == null);
            bool rad = IsRadiant;
            if (rad != _lastRadiant)
            {
                _lastRadiant = rad;
                if (_stars != null)
                {
                    try
                    {
                        var mm = _stars.main;
                        mm.startColor = new ParticleSystem.MinMaxGradient(
                            rad ? new Color(1f, 0.78f, 0.98f, 1f) : Color.white,
                            rad ? new Color(0.55f, 0.92f, 1f, 1f) : new Color(0.7f, 0.9f, 1f, 1f));
                    }
                    catch { }
                }
            }
            bool day = U.IsDay();
            bool held = _vac != null && _vac.IsHeld();
            if (_isLargo)
            {
                if (held) { if (!_vacUnlocked) _vacUnlocked = Behaviours.TryUnlockPediaOnVacHold(gameObject, _vac, rad); }
                else _vacUnlocked = false;
            }
            Gfx.SetEmitting(_stars, !held);
            Flares(!held);
            Snd.SetPlaying(_loop, day && !held && IsAudioLeader(this));
            bool sim = !CoopCompat.IsCoop || CoopCompat.IsLocallySimulated(_rb);
            if (sim && day && !held && Time.time > _nextPull) { _nextPull = Time.time + 1.5f; PullSlimes(); }
            if (!sim || !Cfg.MosaicGlints.Value || held) return;
            var td = SceneContext.Instance != null ? SceneContext.Instance.TimeDirector : null;
            if (td == null || !td.HasReached(_nextGlint)) return;
            float agit = U.Agitation(_emo);
            _nextGlint = td.HoursFromNow((_isLargo ? 1.35f : 0.65f) * (1f - 0.75f * agit));
            bool calmed = _calm != null && _calm.IsCalmed();
            if (day && !calmed && _glints.Count < (_isLargo ? 1 : MaxGlints) && MosaicGlint.ActiveCount < MosaicGlint.MaxGlobalGlints)
                SpawnGlint(Mathf.Lerp(7.5f, 30f, agit) * 0.5f);
        }

        public void SpawnGlint(float radius)
        {
            if (MosaicGlint.ActiveCount >= MosaicGlint.MaxGlobalGlints) return;
            for (int i = 0; i < 4; i++)
            {
                float a = U.Rand(0f, Mathf.PI * 2f), r = U.Rand(1.5f, Mathf.Max(2f, radius));
                var p = transform.position + new Vector3(Mathf.Cos(a) * r, U.Rand(2.5f, 4.5f), Mathf.Sin(a) * r);
                if (Physics.Linecast(transform.position + Vector3.up, p, U.GroundMask, QueryTriggerInteraction.Ignore)) continue;
                if (Physics.Raycast(p, Vector3.down, out var gh, 16f, U.GroundMask, QueryTriggerInteraction.Ignore))
                {
                    if (QuicksilverGlideHelpers.IsIslandSea(gh.point, 1.25f)) continue;
                    if (p.y < gh.point.y + 1.1f) p.y = gh.point.y + U.Rand(1.6f, 2.8f);
                }
                else if (ClassicIsland.Built && ClassicIsland.IsOnIsland(transform.position))
                {
                    continue;
                }
                var g = Visuals.MakeGlint(this, p);
                if (g != null) { _glints.Add(g); Snd.PlayThrottled(Snd.GlintSpawn, p, "glintSpawn", 4.5f); }
                return;
            }
        }

        void PullSlimes()
        {
            var cols = Physics.OverlapSphere(transform.position, 9f, U.SlimeMask, QueryTriggerInteraction.Ignore);
            var seen = new HashSet<IntPtr>();
            var eye = transform.position + Vector3.up * 0.5f;
            foreach (var c in cols)
            {
                var rb = c != null ? c.attachedRigidbody : null;
                if (rb == null || rb.isKinematic || rb.gameObject == gameObject || !seen.Add(rb.Pointer)) continue;
                if (CoopCompat.IsCoop && !CoopCompat.IsLocallySimulated(rb)) continue;
                var eat = rb.GetComponent<SlimeEat>();
                if (eat == null || eat.SlimeDefinition == null || eat.SlimeDefinition.name.IndexOf("tarr", StringComparison.OrdinalIgnoreCase) >= 0
                    || rb.GetComponent<MosaicSlime>() != null || rb.GetComponent<QuicksilverSlime>() != null) continue;
                var sj = rb.GetComponent<SafeJointReference>();
                if ((sj != null && sj.Joint != null) || rb.GetComponent<Joint>() != null) continue;
                var v = rb.GetComponent<Vacuumable>();
                if (v != null && v.IsHeld()) continue;
                if (Physics.Linecast(eye, rb.position + Vector3.up * 0.5f, U.GroundMask, QueryTriggerInteraction.Ignore)) continue;
                var dir = transform.position - rb.position;
                dir.y = 0f;
                float d = dir.magnitude;
                if (!float.IsFinite(d) || d < 1.8f) continue;
                rb.AddForce(dir / d * 1.4f + Vector3.up * 0.6f, ForceMode.VelocityChange);
            }
        }

        public void OnWater()
        {
            foreach (var g in _glints) if (g != null) g.Fizzle();
            _glints.Clear();
        }

        // Native contact squash stays active. The glass follows its actual warped vertices, not a scaled sphere.
        ElasticGlassRig _glass;
        readonly JellyRig _jelly = new();
        float _born;
        bool _jellyTried, _everBound;
        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp] public JellyRig Jelly => _jelly;

        void OnEnable()
        {
            _born = Time.time;
            if (!All.Contains(this)) All.Add(this);
        }

        void LateUpdate()
        {
            if (Visuals.MosaicGlassMode == 3)
            {
                if (!_everBound && Time.time - _born < 0.3f) return;
                _everBound = true;
                try
                {
                    if (_glass == null || _glass.Disposed) _glass = new ElasticGlassRig(transform);
                    _glass.Sync();
                }
                catch (Exception e) { ClassicSlimesMod.Log.Warning("Mosaic glass bind: " + e.Message); }
                return;
            }
            if (_glass != null) { _glass.Dispose(); _glass = null; }
            if (!_jellyTried)
            {
                if (Visuals.MosaicGlassMode != 0 || (!_everBound && Time.time - _born < 0.3f) || !Cfg.MosaicJelly.Value) return;
                _jellyTried = true;
                _everBound = true;
                try { _jelly.Init(transform, JellyBody()); } catch (Exception e) { ClassicSlimesMod.Log.Warning("Mosaic jelly: " + e.Message); }
                return;
            }
            if (!_jelly.Ok) return;
            try { _jelly.Tick(); }
            catch (Exception e) { _jelly.Fail(); ClassicSlimesMod.Log.Warning("Mosaic jelly: " + e.Message); }
        }

        SkinnedMeshRenderer JellyBody()
        {
            foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var m = r != null ? r.sharedMaterial : null;
                if (m == null || !m.name.Contains("Mosaic") || m.name.Contains("Glass") || m.name.Contains("Shell") || m.name.Contains("Coat")) continue;
                return r;
            }
            return null;
        }

        public string JellyInfo() => _glass != null ? _glass.Info() : _jelly.Ok ? _jelly.Info() : $"glass pending / jelly off (tried {_jellyTried})";

        void OnDisable()
        {
            if (_glass != null) { _glass.Dispose(); _glass = null; }
            foreach (var r in GetComponentsInChildren<Renderer>(true)) SlimeFacets.RestoreTiles(r);
            _jelly.Restore();
            _jellyTried = false;
            if (_mosaicSpeaker == this) _mosaicSpeaker = null;
            Snd.SetPlaying(_loop, false);
            Gfx.SetEmitting(_stars, false);
            Flares(false);
            foreach (var g in _glints) if (g != null) Object.Destroy(g.gameObject);
            _glints.Clear();
        }

        void OnDestroy()
        {
            All.RemoveAll(m => !U.Alive(m) || m == this);
            if (_mosaicSpeaker == this) _mosaicSpeaker = null;
            Snd.SetPlaying(_loop, false);
            Gfx.SetEmitting(_stars, false);
            if (_glass != null) { _glass.Dispose(); _glass = null; }
            foreach (var g in _glints) if (g != null) Object.Destroy(g.gameObject);
            _glints.Clear();
        }
    }

    public class MosaicGlint : MonoBehaviour
    {
        public MosaicGlint(IntPtr ptr) : base(ptr) { }

        public const int MaxGlobalGlints = 14;
        static readonly List<MosaicGlint> All = new();
        public static int ActiveCount
        {
            get
            {
                for (int i = All.Count - 1; i >= 0; i--)
                    if (All[i] == null) All.RemoveAt(i);
                return All.Count;
            }
        }

        internal static void ClearAll()
        {
            for (int i = All.Count - 1; i >= 0; i--)
            {
                var g = All[i];
                if (g != null) { g._ended = true; Object.Destroy(g.gameObject); }
            }
            All.Clear();
        }

        enum State { Suspended, Ready, Free }
        public MosaicSlime Owner;
        State _state = State.Suspended;
        double _stateEnd;
        float _phase, _spin, _expireAt;
        bool _ended;
        GameObject _core;
        Billboard _coreBb;

        void Start()
        {
            All.Add(this);
            _phase = U.Rand(0f, 6f);
            _expireAt = Time.time + 120f;
            var sc = SceneContext.Instance;
            var td = sc != null ? sc.TimeDirector : null;
            _stateEnd = td != null ? td.HoursFromNow(1f * U.Rand(0.8f, 1.2f)) : 0d;      // SR1: suspended for ~1 game hour
            _core = transform.childCount > 0 ? transform.GetChild(0).gameObject : null;
            _coreBb = _core != null ? _core.GetComponent<Billboard>() : null;
        }

        void Update()
        {
            if (_ended) return;
            if (!U.Alive(Owner) || !Owner.isActiveAndEnabled
                || Time.time >= _expireAt
                || (Owner.transform.position - transform.position).sqrMagnitude > 60f * 60f)
            {
                _ended = true;
                Destroy(gameObject);
                return;
            }
            var sc = SceneContext.Instance;
            var td = sc != null ? sc.TimeDirector : null;
            if (td == null) return;
            float dt = Time.deltaTime;
            if (!float.IsFinite(dt) || dt <= 0f) return;
            if (dt > 0.25f) dt = 0.25f;
            float t = Time.time + _phase;
            float spinSpeed = _state == State.Suspended ? 40f : 160f;
            _spin += dt * spinSpeed;
            if (_coreBb != null) _coreBb.Spin = spinSpeed;
            float pulse = _state == State.Suspended ? 1f + Mathf.Sin(t * 2f) * 0.12f : 1.25f + Mathf.Sin(t * 9f) * 0.25f;
            if (_core != null) _core.transform.localScale = Vector3.one * 1.1f * pulse;

            switch (_state)
            {
                case State.Suspended:
                    transform.position += Vector3.up * (Mathf.Sin(t * 0.8f) * 0.08f * dt);
                    if (td.HasReached(_stateEnd)) { _state = State.Ready; _stateEnd = td.HoursFromNow(0.5f); }
                    break;
                case State.Ready:
                    if (td.HasReached(_stateEnd)) { _state = State.Free; _stateEnd = td.HoursFromNow(0.5f); }
                    break;
                case State.Free:
                    var drift = new Vector3(Mathf.Sin(t * 0.7f), -1.2f, Mathf.Cos(t * 0.6f)) * (0.55f * dt);
                    var next = transform.position + drift;
                    if (QuicksilverGlideHelpers.IsIslandSea(next, 0.20f)
                        || Physics.Linecast(transform.position, next + Vector3.down * 0.22f, QuicksilverGlideHelpers.WaterMask, QueryTriggerInteraction.Collide))
                    { Fizzle(); return; }
                    if (Physics.Linecast(transform.position, next + Vector3.down * 0.22f, out var hit, U.GroundMask, QueryTriggerInteraction.Ignore))
                    {
                        transform.position = hit.point + hit.normal * 0.12f;
                        Burst();
                        return;
                    }
                    if (td.HasReached(_stateEnd)) { Burst(); return; }
                    transform.position = next;
                    break;
            }
        }

        void Burst()
        {
            if (_ended) return;
            _ended = true;
            try
            {
                var p = transform.position;
                Fx.Play("FX FireSlimeDeath", p);
                Snd.PlayThrottled(Snd.GlintBlast, p, "glintBlast", 2.5f);
                int ignited = 0; bool hitPlayer = false;
                if (Cfg.MosaicGlintFire.Value && Time.timeScale > 0f && SceneContext.Instance != null)
                {
                    var src = U.Alive(Owner) ? Owner.gameObject : gameObject;
                    var seen = new HashSet<IntPtr>();
                    foreach (var c in Physics.OverlapSphere(p, 3.5f, U.SlimeMask, QueryTriggerInteraction.Ignore))
                    {
                        var rb = c != null ? c.attachedRigidbody : null;
                        if (rb == null || !seen.Add(rb.Pointer)) continue;
                        if (CoopCompat.IsCoop && !CoopCompat.IsLocallySimulated(rb)) continue;
                        var ig = rb.GetComponent<SlimeIgniteReact>();
                        if (ig != null) { try { ig.Ignite(src); ignited++; } catch { } }
                    }
                    if (U.DistToPlayer(p) < 3.5f) hitPlayer = Dmg.Player(15, src, "BoomSlimeExplode", "SlimeAttack");
                }
                if (Diag.Enabled) ClassicSlimesMod.Log.Msg($"[glint] burst at {p} ignited={ignited} playerHit={hitPlayer} fire={Cfg.MosaicGlintFire.Value}");
            }
            finally
            {
                Destroy(gameObject);
            }
        }

        public void Fizzle()
        {
            if (_ended) return;
            _ended = true;
            Fx.Play("FX waterSplat", transform.position, 0.6f);
            Destroy(gameObject);
        }

        void OnDestroy()
        {
            All.Remove(this);
        }
    }

    // =====================================================================================================
    /// <summary>
    /// Mochi's quicksilver slimes: liquid-mercury chrome that darts about in lightning-quick dashes (leaving a silver
    /// streak) and catches the light with little star glints. Eating energy (rad plorts) overcharges them: the body turns
    /// to electric-blue chrome with SR2's hyper-slime sparks, static crackles around it, dashes turn into zig-zags and
    /// touching it zaps. Over its last two seconds the charge flickers out, then it discharges with a fizzle.
    /// </summary>
    public class QuicksilverSlime : MonoBehaviour
    {
        public QuicksilverSlime(IntPtr ptr) : base(ptr) { }

        class Swap { public Renderer R; public int I; public Material Orig, Applied; }

        SlimeAppearanceApplicator _app;
        Rigidbody _rb;
        Vacuumable _vac;
        SphereCollider _sphereCol;
        PhysicsMaterial _origPhysMat;
        RigidbodyInterpolation _origInterp;
        SECTR_PointSource _loop;
        ParticleSystem _crackle, _shine;
        readonly QuicksilverPostureRig _posture = new();
        readonly QuicksilverTrailRig _trail = new();
        readonly List<Swap> _swaps = new();
        float _chargedUntil, _surgeUntil, _trackExciteUntil, _nextDash, _nextZap, _nextSpark, _nextCrackle, _nextStatic, _nextShine, _zigAt = -1f;
        bool _wasCharged, _chargedLook, _lastRadiant, _rotLocked, _physMatApplied, _interpApplied, _onTrack, _groundedActive;
        Vector3 _zigDir, _upDir = Vector3.up, _smoothedNormal = Vector3.up;

        bool IsRadiant => _app != null && RadiantLooks.IsRadiantAppearance(_app.Appearance);

        // ground runner (SR1 quicksilver never hops: it glides smoothly along hills, banked curves, and the Classic Island circuit)
        /// <summary>SR2 hopping subbehaviours (random move, food leaps) of the quicksilver slimes -> their runner.</summary>
        public static readonly Dictionary<IntPtr, QuicksilverSlime> NoHop = new();
        readonly List<IntPtr> _noHopKeys = new();
        float _yaw, _yawVel, _smoothedYawRate, _prevHorizSpeed, _smoothedAccel;
        float _wanderCurv, _wanderTargetCurv, _nextTurn, _pauseUntil, _nextPause, _goalUntil, _boostUntil;
        float _paceFactor = 1f, _laneBase, _lanePhase, _lastTrackLatErr, _lastClearance;
        Vector3 _home, _goal, _stuckPos;
        float _stuckCheckAt;
        bool _homeSet, _stuckPosSet;
        // chased: it outruns the rancher, jinks out of the vacuum cone and resists the vacuum until it tires out
        // (it has to be kept in the cone for a while), skirting boulders/cliffs and hugging hills without launching
        float _stamina = 1f, _staminaHoldUntil, _tiredUntil, _jinkSide = 1f, _nextJink, _climbUntil, _nextClimbRoll, _fleeUntil, _fledAt = -100f;
        float _avoidUntil, _avoidLockUntil, _avoidSide = 1f;
        Vector3 _climbTop, _climbDir, _avoidDir;
        bool _noForces, _wasTired;
        public static float RunSpeed = 9.5f, ChargedSpeed = 13.5f, FleeSpeed = 16.5f, MaxSpeed = 26f, Grip = 42f, FleeGrip = 72f, TetherRadius = 40f;
        public static float FleeRadius = 14f, ResistTime = 0.85f, TiredTime = 4.2f, ClimbHeight = 1.8f, ClimbSpeed = 6.5f;
        /// <summary>Dev: pretend the vacpack is sucking along the camera's view until then.</summary>
        public static float DevAimUntil;

        internal static void ClearSession()
        {
            NoHop.Clear();
            _plAt = -1f;
            _vacItem = null;
        }

        bool _seated;
        float _seatGraceUntil;
        public bool IsSeated
        {
            get
            {
                var sj = GetComponent<SafeJointReference>();
                var j = GetComponent<Joint>();
                bool hasJoint = (sj != null && sj.Joint != null) || j != null;
                if (_seated && !hasJoint && Time.time >= _seatGraceUntil) _seated = false;
                return _seated || hasJoint || Time.time < _seatGraceUntil;
            }
        }
        public void SetSeated(bool on)
        {
            _seated = on;
            if (on)
            {
                _fleeUntil = 0f; _climbUntil = 0f; _boostUntil = 0f; _surgeUntil = 0f; _avoidUntil = 0f; _avoidLockUntil = 0f; _zigAt = -1f;
                SetNoForces(false);
                SetRunnerConstraints(false);
                _posture.Restore();
                _trail.ClearImmediate();
                if (_rb != null && !_rb.isKinematic) _rb.linearVelocity = Vector3.zero;
            }
        }
        public void EnterSeatGrace(float sec = 0.2f)
        {
            _seatGraceUntil = Time.time + sec;
            _fleeUntil = 0f; _climbUntil = 0f; _boostUntil = 0f; _surgeUntil = 0f; _avoidUntil = 0f; _avoidLockUntil = 0f; _zigAt = -1f;
            SetNoForces(false);
        }

        void SetRunnerConstraints(bool lockRot)
        {
            if (_rb == null) return;
            if (lockRot)
            {
                if (!_rotLocked)
                {
                    _rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;
                    _rotLocked = true;
                }
                if (!_interpApplied && !_rb.isKinematic)
                {
                    _origInterp = _rb.interpolation;
                    _rb.interpolation = RigidbodyInterpolation.Interpolate;
                    _interpApplied = true;
                }
                if (!_physMatApplied && _sphereCol != null && QuicksilverGlideHelpers.GlidePhysMat != null)
                {
                    _origPhysMat = _sphereCol.sharedMaterial;
                    _sphereCol.sharedMaterial = QuicksilverGlideHelpers.GlidePhysMat;
                    _physMatApplied = true;
                }
                if (!_rb.isKinematic) _rb.angularVelocity = Vector3.zero;
            }
            else
            {
                if (_rotLocked)
                {
                    _rb.constraints = RigidbodyConstraints.None;
                    _rotLocked = false;
                }
                if (_interpApplied)
                {
                    try { _rb.interpolation = _origInterp; } catch { }
                    _interpApplied = false;
                }
                if (_physMatApplied)
                {
                    try { if (_sphereCol != null) _sphereCol.sharedMaterial = _origPhysMat; } catch { }
                    _physMatApplied = false;
                }
            }
        }

        public bool Charged => Time.time < _chargedUntil;
        public bool Tired => Time.time < _tiredUntil;
        public bool Surging => Time.time < _surgeUntil || Time.time < _trackExciteUntil;

        void OnEnable()
        {
            _posture.OnEnable();
            _trail.ClearImmediate();
            _stuckPosSet = false;
            _upDir = Vector3.up;
            _smoothedNormal = Vector3.up;
            _smoothedYawRate = 0f;
            _smoothedAccel = 0f;
            RegisterNoHop();
        }

        void Start()
        {
            _app = GetComponent<SlimeAppearanceApplicator>();
            _rb = GetComponent<Rigidbody>();
            _vac = GetComponent<Vacuumable>();
            foreach (var c in GetComponents<SphereCollider>())
                if (c != null && !c.isTrigger) { _sphereCol = c; break; }
            try
            {
                var rbs = GetComponentInChildren<Il2CppMonomiPark.SlimeRancher.Slime.SquashWobble.RubberBoneEffectShader>(true);
                if (rbs != null) rbs.groundStickiness = 0f;
            }
            catch { }
            _loop = Snd.Loop(gameObject, Snd.QsAura);
            float now = Time.time;
            _nextDash = now + U.Rand(1.4f, 4.2f);
            _nextStatic = now + U.Rand(2f, 6f);
            _nextShine = now + U.Rand(0.5f, 2.5f);
            _paceFactor = U.Rand(0.92f, 1.09f);
            _laneBase = U.Rand(-0.16f, 0.16f);
            _lanePhase = U.Rand(0f, Mathf.PI * 2f);
            _lastRadiant = IsRadiant;

            // static crackle: small stars around the body (origin = body center, so y ~= 0 wraps the chrome core)
            _crackle = Gfx.Sparkles("QsCrackle", transform, new Vector3(0f, 0.04f, 0f), Visuals.StarMat,
                _lastRadiant ? new Color(1.00f, 0.90f, 0.65f, 1f) : new Color(0.8f, 0.96f, 1f, 1f),
                _lastRadiant ? new Color(1.00f, 0.42f, 0.85f, 1f) : new Color(0.3f, 0.68f, 1f, 1f),
                0f, 0.2f, 0.1f, 0.26f, 0.55f, 24, 0.5f);
            // chrome shine: a white star glint on the glossy upper dome now and then
            _shine = Gfx.Sparkles("QsShine", transform, new Vector3(0f, 0.34f, 0.12f), Visuals.StarMat,
                Color.white, new Color(0.86f, 0.93f, 1f, 1f), 0f, 0.42f, 0.22f, 0.36f, 0.26f, 3);

            _posture.Init(transform);
            _trail.Init(transform, _lastRadiant);

            _yaw = YawOf(transform.forward);
            _nextPause = now + U.Rand(5f, 10f);
            RegisterNoHop();
        }

        void RegisterNoHop()
        {
            // Always register (QsNoHopMove/QsNoHopFood check Cfg.QuicksilverRuns.Value dynamically) so toggling config or re-enabling works
            try { foreach (var c in GetComponentsInChildren<SlimeRandomMove>(true)) if (c != null) { NoHop[c.Pointer] = this; if (!_noHopKeys.Contains(c.Pointer)) _noHopKeys.Add(c.Pointer); } } catch { }
            try { foreach (var c in GetComponentsInChildren<GotoConsumable>(true)) if (c != null) { NoHop[c.Pointer] = this; if (!_noHopKeys.Contains(c.Pointer)) _noHopKeys.Add(c.Pointer); } } catch { }
        }

        void OnDestroy()
        {
            foreach (var k in _noHopKeys) NoHop.Remove(k);
            _noHopKeys.Clear();
            Snd.SetPlaying(_loop, false);
            Gfx.SetEmitting(_crackle, false);
            Gfx.SetEmitting(_shine, false);
            SetNoForces(false);
            SetRunnerConstraints(false);
            _posture.Restore();
            _trail.Dispose();
            _swaps.Clear();
        }

        static float YawOf(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

        /// <summary>SR2's food search (GotoConsumable) found something: race there instead of leaping.</summary>
        public void RunTo(Vector3 p) { _goal = p; _goalUntil = Time.time + 0.5f; }

        enum Ahead { Clear, Wall, Drop }

        static int WaterMask => QuicksilverGlideHelpers.WaterMask;

        static readonly float[] FleeAngles = { 26f, 48f, 74f, 104f, 134f, 162f };
        static readonly float[] RoamAngles = { 34f, 62f, 94f, 128f, 164f };

        static Ahead Look(Vector3 pos, float baseY, Vector3 dir, float s, float speed, float maxDrop, out RaycastHit wall)
        {
            float look = Mathf.Clamp((1.20f + speed * 0.14f) * s, 1.6f * s, 4.8f * s);
            var r = QuicksilverGlideHelpers.ProbeFeeler(pos, baseY, dir, s, look, maxDrop, out _, out wall);
            return r == QuicksilverGlideHelpers.ProbeResult.Clear ? Ahead.Clear
                : r == QuicksilverGlideHelpers.ProbeResult.Wall ? Ahead.Wall : Ahead.Drop;
        }

        // the rancher as the quicksilvers see it (shared, sensed once per physics step): ground speed, the vacpack's suction
        static float _plAt = -1f, _plSpeed, _vacRange;
        static Vector3 _plPos, _vacEye, _vacFwd, _vacNozzle, _vacNozzleFwd;
        static bool _vacOn;
        static Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem _vacItem;

        static void Sense()
        {
            float t = Time.fixedTime;
            if (t == _plAt) return;
            var pl = U.Player;
            _vacOn = false;
            if (pl == null) { _plAt = -1f; return; }
            var p = pl.transform.position;
            float dt = t - _plAt;
            if (_plAt >= 0f && dt > 0f && dt < 0.5f)
            {
                var d = p - _plPos; d.y = 0f;
                float sp = d.magnitude / dt;
                if (sp < 60f) _plSpeed = Mathf.Lerp(_plSpeed, sp, 1f - Mathf.Exp(-dt * 5f));   // (not a teleport)
            }
            _plAt = t; _plPos = p;
            var cam = Camera.main;
            if (cam == null) return;
            try
            {
                var sc = SceneContext.Instance;
                var ps = sc != null ? sc.PlayerState : null;
                var liveVac = ps != null ? ps.VacuumItem : null;
                if (liveVac != null) _vacItem = liveVac;
                else if (_vacItem != null && !_vacItem.isActiveAndEnabled) _vacItem = null;

                if (_vacItem != null && _vacItem.isActiveAndEnabled
                    && _vacItem._vacMode == Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem.VacMode.VAC)
                {
                    _vacOn = true;
                    _vacRange = Mathf.Max(8f, _vacItem.MaxVacDist);
                }
            }
            catch { _vacItem = null; }
            if (!_vacOn && Time.time < DevAimUntil) { _vacOn = true; _vacRange = 12f; }
            if (!_vacOn) return;
            _vacEye = cam.transform.position;
            _vacFwd = cam.transform.forward;
            var vo = _vacItem != null && _vacItem.VacOrigin != null ? _vacItem.VacOrigin.transform : cam.transform;
            _vacNozzle = vo.position;
            _vacNozzleFwd = vo.forward;
        }

        /// <summary>In the vacpack's suction cone (tracker overlap, barrel cone, or camera aim cone).</summary>
        static bool InVac(Vector3 center) => InVac(null, center);

        static bool InVac(GameObject go, Vector3 center)
        {
            if (!_vacOn) return false;
            try
            {
                var tracker = _vacItem != null ? _vacItem._tracker : null;
                var set = tracker != null ? tracker._gameObjSet : null;
                if (go != null && set != null && set.Contains(go)) return true;
            }
            catch { }
            var toNozzle = center - _vacNozzle;
            float dn = toNozzle.magnitude;
            if (dn < 2.4f) return true;
            if (dn <= _vacRange + 1.5f && Vector3.Angle(_vacNozzleFwd, toNozzle) < (dn < 4.5f ? 42f : 26f))
                return true;
            var to = center - _vacEye;
            float d = to.magnitude;
            if (d > _vacRange + 1.5f || d < 0.01f) return false;
            return Vector3.Angle(_vacFwd, to) < (d < 4.5f ? 40f : 26f);
        }

        /// <summary>True whenever the vacpack has physically grabbed this slime (held, captive spring-joint, launched, or animating into the slot).</summary>
        public bool IsVacCaptured()
        {
            if (_vac == null) return false;
            if (_vac.IsHeld() || _vac.IsLaunched() || _vac.IsCaptive()) return true;
            try
            {
                if (_vacItem != null && _vacItem._animatingConsume != null && _vacItem._animatingConsume.Contains(_vac))
                    return true;
            }
            catch { }
            return GetComponent<Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem.MoveTowards>() != null;
        }

        /// <summary>Stamina: drains while it is in the suction cone (it resists: no vacuum forces), then it is tired out for a moment.</summary>
        void Stamina(float now, float dt, bool aimed, bool charged)
        {
            bool tired = now < _tiredUntil;
            if (_wasTired && !tired) _stamina = 0.5f;   // got half its breath back
            _wasTired = tired;
            if (!tired)
            {
                if (aimed)
                {
                    _staminaHoldUntil = now + 0.45f;
                    _stamina -= dt / (ResistTime * (charged ? 1.35f : 1f));
                    if (_stamina <= 0f) { _stamina = 0f; _tiredUntil = now + TiredTime * (charged ? 0.85f : 1f); tired = true; Exhausted(); }
                }
                else if (now >= _staminaHoldUntil)
                {
                    _stamina = Mathf.Min(1f, _stamina + dt / 6.5f);
                }
            }
            SetNoForces(aimed && !tired);
        }

        void SetNoForces(bool on)
        {
            if (on == _noForces || _vac == null) return;
            _noForces = on;
            try { _vac.PreventForcesFromWeaponVacuum = on; } catch { }
        }

        void Exhausted()
        {
            var p = transform.position + Vector3.up * (0.6f * transform.lossyScale.x);
            Snd.Play(Snd.QsFizzle, p);
            if (_crackle != null) _crackle.Emit(6);
            _boostUntil = 0f;
            _surgeUntil = 0f;
            _trackExciteUntil = 0f;
            _climbUntil = 0f;
            _zigAt = -1f;
            if (Cfg.Diagnostics.Value) ClassicSlimesMod.Log.Msg($"Quicksilver {name} tired out");
        }

        /// <summary>
        /// Immediately damps upward collision pops (slime-vs-slime overtaking bumps, curb lips, rock seams)
        /// right after PhysX contact resolution so high-speed momentum never converts into vertical sky-launches.
        /// Bypassed completely when launched from Beatrix's Vacpack, held, seated, or climbing.
        /// </summary>
        void DampCollisionPop(Collision col)
        {
            if (!Cfg.QuicksilverRuns.Value || _rb == null || _rb.isKinematic || IsSeated || IsVacCaptured() || Time.time < _climbUntil)
                return;
            if (CoopCompat.IsCoop && !CoopCompat.IsLocallySimulated(_rb)) return;
            var v = _rb.linearVelocity;
            if (!QuicksilverGlideHelpers.IsFinite(v) || v.y <= 0.20f) return;

            bool isActorHit = col != null && col.gameObject != null
                && (col.gameObject.layer == 15 || col.rigidbody != null);
            if (isActorHit)
            {
                float cap = _onTrack ? 0.35f : 0.65f;
                if (v.y > cap)
                {
                    v.y = Mathf.Min(v.y * 0.18f, cap);
                    _rb.linearVelocity = v;
                }
                return;
            }

            // Terrain / curb / boulder contact: clamp vertical rebound relative to terrain slope (<= 1.35 m/s)
            var nrm = QuicksilverGlideHelpers.IsFinite(_smoothedNormal) && _smoothedNormal.sqrMagnitude > 1e-4f ? _smoothedNormal : Vector3.up;
            float slopeVy = Vector3.ProjectOnPlane(new Vector3(v.x, 0f, v.z), nrm).y;
            float maxUp = Mathf.Clamp(slopeVy + 0.60f, 0.15f, _onTrack ? 1.15f : 1.35f);
            if (v.y > maxUp)
            {
                v.y = maxUp;
                _rb.linearVelocity = v;
            }
        }

        void OnCollisionEnter(Collision col) { try { DampCollisionPop(col); } catch { } }
        void OnCollisionStay(Collision col) { try { DampCollisionPop(col); } catch { } }

        /// <summary>
        /// Liquid-smooth ground glider: critically-damped yaw steering, 3-ray + fan obstacle/cliff feelers,
        /// continuous 1.6 m convex-crest ground-snap adhesion &amp; slope-relative vy capping (zero sky-launches!),
        /// and tight lane-locked Classic Island Canyon Circuit racing with dynamic pack lanes and Beatrix/gate surges.
        /// </summary>
        void FixedUpdate()
        {
            _groundedActive = false;
            if (IsSeated)
            {
                SetNoForces(false);
                SetRunnerConstraints(false);
                _climbUntil = 0f; _fleeUntil = 0f; _boostUntil = 0f; _surgeUntil = 0f; _avoidUntil = 0f; _avoidLockUntil = 0f;
                return;
            }
            if (!Cfg.QuicksilverRuns.Value || _rb == null || _rb.isKinematic || (CoopCompat.IsCoop && !CoopCompat.IsLocallySimulated(_rb)) || IsVacCaptured())
            {
                SetNoForces(false);
                SetRunnerConstraints(false);
                _climbUntil = 0f; _fleeUntil = 0f; _boostUntil = 0f; _surgeUntil = 0f; _avoidUntil = 0f; _avoidLockUntil = 0f;
                return;
            }

            Sense();
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            float now = Time.time, dt = Time.fixedDeltaTime;
            if (!float.IsFinite(dt) || dt <= 1e-5f) return;
            if (dt > 0.1f) dt = 0.1f;
            if (!float.IsFinite(_yaw)) { _yaw = 0f; _yawVel = 0f; }
            if (!float.IsFinite(_yawVel)) _yawVel = 0f;
            if (!QuicksilverGlideHelpers.IsFinite(_upDir) || _upDir.sqrMagnitude < 1e-4f) _upDir = Vector3.up;
            if (!QuicksilverGlideHelpers.IsFinite(_smoothedNormal) || _smoothedNormal.sqrMagnitude < 1e-4f) _smoothedNormal = Vector3.up;
            var pos = transform.position;
            if (!QuicksilverGlideHelpers.IsFinite(pos)) return;
            _trail.CheckTeleportGuard(pos);

            bool charged = Charged;
            bool surging = Surging;
            bool aimed = InVac(gameObject, pos + Vector3.up * (0.5f * s));
            Stamina(now, dt, aimed, charged);
            bool tired = now < _tiredUntil;
            if (now < _climbUntil) { SetRunnerConstraints(true); Climb(pos, s, charged); return; }
            if (tired && (aimed || (_vacOn && Vector3.Distance(pos, _vacNozzle) < _vacRange + 2.5f))) { SetRunnerConstraints(false); return; }
            SetRunnerConstraints(true);

            // 1. Primary ground contact + continuous 1.6 m convex-crest adhesion raycast
            float adhereMax = Mathf.Max(1.60f, 1.65f * s);
            bool hasGround = Physics.Raycast(pos + Vector3.up * (0.50f * s), Vector3.down, out var gndHit, 1.00f * s + adhereMax, U.GroundMask, QueryTriggerInteraction.Ignore);
            float baseY = hasGround ? gndHit.point.y : pos.y - 0.50f * s;
            float clearance = (pos.y - 0.50f * s) - baseY;
            _lastClearance = hasGround ? clearance : 99f;

            // Check Classic Island Canyon Circuit flow up front so even airborne recovery steers back onto the deck
            bool onTrack = QuicksilverTrackBridge.TryGetFlow(pos, 26f, out var trackCenter, out var trackTan, out float trackWidth);
            _onTrack = onTrack;

            // Boundary / Slime Sea emergency recovery: never let Quicksilver yeet itself off the Canyon Track into the Slime Sea!
            if (QuicksilverGlideHelpers.IsIslandSea(pos, 2.0f)
                || (onTrack && !hasGround && pos.y < trackCenter.y - 3.5f))
            {
                Vector3 recoverTarget = onTrack ? trackCenter : (_homeSet ? _home : pos);
                if (Physics.Raycast(recoverTarget + Vector3.up * 6f, Vector3.down, out var recHit, 16f, U.GroundMask, QueryTriggerInteraction.Ignore)
                    && !QuicksilverGlideHelpers.IsIslandSea(recHit.point, 1.5f))
                {
                    Vector3 safe = recHit.point + Vector3.up * (0.50f * s);
                    _rb.position = safe;
                    transform.position = safe;
                    _rb.linearVelocity = onTrack ? trackTan * 6.5f : Vector3.zero;
                    _rb.angularVelocity = Vector3.zero;
                    _trail.ClearImmediate();
                    if (onTrack) _yaw = YawOf(trackTan);
                    return;
                }
            }

            // Truly airborne (> 1.6 m above ground or no ground below): hard-cap upward vy immediately & pull down!
            if (!hasGround || clearance > adhereMax)
            {
                var airV = _rb.linearVelocity;
                if (!QuicksilverGlideHelpers.IsFinite(airV)) airV = Vector3.zero;
                if (airV.y > 0.65f) airV.y = 0.65f;
                if (airV.y > -0.35f) airV.y = Mathf.MoveTowards(airV.y, -0.35f, 48f * dt);
                if (onTrack && (!aimed || !tired))
                {
                    var toDeck = trackCenter - pos;
                    toDeck.y = 0f;
                    float offDist = toDeck.magnitude;
                    if (offDist > trackWidth * 0.32f)
                    {
                        var inward = toDeck / offDist;
                        var hv = new Vector3(airV.x, 0f, airV.z);
                        float outDot = Vector3.Dot(hv, -inward);
                        if (outDot > 0f) hv += inward * (outDot * 0.85f);
                        hv += inward * Mathf.Min(6.5f, offDist * 0.5f) * dt;
                        airV.x = hv.x;
                        airV.z = hv.z;
                    }
                }
                _rb.linearVelocity = airV;
                _rb.AddForce(Vector3.down * 32f, ForceMode.Acceleration);
                _smoothedNormal = Vector3.Slerp(_smoothedNormal, Vector3.up, 1f - Mathf.Exp(-10f * dt)).normalized;
                _upDir = Vector3.Slerp(_upDir, Vector3.up, 1f - Mathf.Exp(-12f * dt)).normalized;
                _smoothedYawRate = Mathf.Lerp(_smoothedYawRate, 0f, 1f - Mathf.Exp(-8f * dt));
                _rb.MoveRotation(QuicksilverGlideHelpers.SafeLookRotation(Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward, _upDir, _rb.rotation));
                return;
            }

            bool crestAdhesionBand = clearance > 0.32f * s;
            _groundedActive = clearance <= 0.72f * s;
            if (!_homeSet || (pos - _home).sqrMagnitude > 60f * 60f) { _home = pos; _homeSet = true; }

            var curHorizDir = Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward;
            var rawNormal = gndHit.normal.y >= 0.62f ? gndHit.normal : Vector3.up;
            var curVel = _rb.linearVelocity;
            float curHorizSpeed = new Vector2(curVel.x, curVel.z).magnitude;

            // Blend underfoot normal with a 0.85 m forward ground probe to anticipate crests & dips smoothly
            if (curHorizSpeed > 2.5f
                && Physics.Raycast(new Vector3(pos.x, baseY + 0.90f * s, pos.z) + curHorizDir * (0.85f * s),
                    Vector3.down, out var frontNrmHit, 2.2f * s, U.GroundMask, QueryTriggerInteraction.Ignore)
                && frontNrmHit.normal.y >= 0.68f)
            {
                rawNormal = Vector3.Slerp(rawNormal, frontNrmHit.normal, 0.35f).normalized;
            }
            _smoothedNormal = Vector3.Slerp(_smoothedNormal, rawNormal, 1f - Mathf.Exp(-14f * dt)).normalized;

            // Compute signed lateral offset on the 10 m Classic Island raceway
            var trackRight = Vector3.right;
            float lateralErr = 0f;
            float absLat = 0f;
            float softTrackMargin = trackWidth * 0.32f; // 3.2 m on 10 m raceway
            float hardTrackMargin = trackWidth * 0.38f; // 3.8 m hard deck lock
            if (onTrack)
            {
                trackRight = Vector3.Cross(Vector3.up, trackTan);
                if (trackRight.sqrMagnitude > 1e-4f) trackRight.Normalize();
                else trackRight = Vector3.right;
                lateralErr = Vector3.Dot(pos - trackCenter, trackRight);
                absLat = Mathf.Abs(lateralErr);
            }
            _lastTrackLatErr = lateralErr;

            var pl = CoopCompat.NearestPlayer(pos, out var nearPlPos, out _);
            var away = Vector3.zero;
            float plDist = float.MaxValue;
            if (pl != null) { away = pos - nearPlPos; away.y = 0f; plDist = away.magnitude; }

            if (!tired && pl != null)
            {
                if (onTrack && !aimed && plDist < 18f && plDist > 3.8f)
                {
                    // Beatrix approaches near the raceway: excite into a thrilling surge along the track (don't flee up canyon walls!)
                    if (now >= _trackExciteUntil - 0.5f)
                    {
                        bool freshExcite = now >= _trackExciteUntil;
                        _trackExciteUntil = now + 2.5f;
                        if (freshExcite) _trail.EmitBurst(pos + Vector3.up * (0.05f * s), curHorizDir, s, 6, charged, IsRadiant);
                    }
                }
                else if (aimed || plDist < (onTrack ? 3.8f : FleeRadius * (charged ? 0.85f : 1f)))
                {
                    _fleeUntil = Mathf.Max(_fleeUntil, now + 1.8f);
                    _pauseUntil = 0f;
                    _zigAt = -1f;
                }
            }

            bool fleeing = !tired && now < _fleeUntil;
            surging = Surging;
            float maxDrop = fleeing ? 3.5f : (onTrack ? 3.0f : (pos.y > _home.y + 1.5f ? 5f : 2.1f));

            // 3. Choose ideal heading & target speed by mode: Flee > Food > Circuit > Smooth Free Roam
            Vector3 desiredDir = curHorizDir;
            float speed;

            if (fleeing)
            {
                _fledAt = now;
                speed = Mathf.Min(Mathf.Max(FleeSpeed, _plSpeed * 1.35f + 4.2f) * (charged ? 1.22f : 1f), MaxSpeed * (charged ? 1.18f : 1f));
                if (aimed) speed *= Mathf.Lerp(0.44f, 0.70f, _stamina);
                var awayDir = plDist > 0.01f ? away / plDist : curHorizDir;
                if (onTrack)
                {
                    // Fleeing on the raceway stays locked to the circuit corridor (even while resisting vac suction) instead of bolting sideways off canyon cliffs!
                    var along = Vector3.Dot(awayDir, trackTan) >= -0.35f ? trackTan : -trackTan;
                    float fleeCenterPull = absLat > softTrackMargin
                        ? (lateralErr > 0f ? -1f : 1f) * (0.95f + Mathf.Clamp((absLat - softTrackMargin) * 0.85f, 0f, 2.0f))
                        : Mathf.Clamp(-lateralErr / Mathf.Max(2.2f, softTrackMargin), -0.65f, 0.65f);
                    awayDir = (along + trackRight * fleeCenterPull).normalized;
                }

                var idealDir = awayDir;
                if (aimed)
                {
                    if (now > _nextJink) { _nextJink = now + U.Rand(0.35f, 0.75f); if (U.Rng.NextDouble() < 0.55) _jinkSide = -_jinkSide; }
                    // On the raceway, jink laterally within the safe deck width instead of off the edge
                    if (onTrack && absLat > softTrackMargin * 0.75f) _jinkSide = lateralErr > 0f ? -1f : 1f;
                    var side = onTrack ? trackRight : Vector3.Cross(Vector3.up, _vacFwd); side.y = 0f;
                    if (side.sqrMagnitude > 1e-4f)
                    {
                        var sn = side.normalized;
                        float jinkGain = onTrack ? 0.36f : 0.52f;
                        var cand1 = (sn * (jinkGain * _jinkSide) + awayDir).normalized;
                        if (Look(pos, baseY, cand1, s, speed, maxDrop, out _) == Ahead.Clear) idealDir = cand1;
                        else
                        {
                            var cand2 = (sn * (-jinkGain * _jinkSide) + awayDir).normalized;
                            if (Look(pos, baseY, cand2, s, speed, maxDrop, out _) == Ahead.Clear)
                            {
                                _jinkSide = -_jinkSide;
                                idealDir = cand2;
                            }
                        }
                    }
                }
                desiredDir = idealDir;
            }
            else if (now < _goalUntil)
            {
                var toGoal = _goal - pos; toGoal.y = 0f;
                if (toGoal.sqrMagnitude > 0.04f) desiredDir = toGoal.normalized;
                speed = (charged ? ChargedSpeed : RunSpeed) * (now < _boostUntil ? 1.45f : 1f);
                if (tired) speed = RunSpeed * 0.35f;
            }
            else if (onTrack && !tired)
            {
                // Tight lane-keeping along Classic Island's 10 m Canyon Circuit:
                // organic weaving inside +/-2.2 m, progressive centering spring outside +/-3.2 m (deck lock <= 3.8 m)!
                _home = trackCenter;
                _pauseUntil = 0f;

                float laneTarget = Mathf.Clamp((_laneBase + 0.06f * Mathf.Sin(now * 0.45f + _lanePhase)) * trackWidth,
                    -trackWidth * 0.22f, trackWidth * 0.22f);
                float centerPull;
                if (absLat <= softTrackMargin)
                {
                    centerPull = Mathf.Clamp((laneTarget - lateralErr) / Mathf.Max(1.6f, softTrackMargin), -0.92f, 0.92f);
                }
                else
                {
                    // Strengthened centering spring past +/-3.2 m pulls packs cleanly back onto the glowing track deck!
                    float excess = absLat - softTrackMargin;
                    float springMag = 0.95f + Mathf.Clamp(excess * 0.95f, 0f, 2.55f);
                    centerPull = (lateralErr > 0f ? -1f : 1f) * springMag;
                }
                desiredDir = (trackTan + trackRight * centerPull).normalized;

                float baseTrackSpeed = charged ? ChargedSpeed * 1.24f : RunSpeed * 1.22f;
                if (now < _trackExciteUntil) baseTrackSpeed = Mathf.Max(baseTrackSpeed, 15.8f);
                if (now < _surgeUntil) baseTrackSpeed = Mathf.Max(baseTrackSpeed, 20.0f);
                if (now < _boostUntil) baseTrackSpeed *= 1.15f;
                speed = Mathf.Min(baseTrackSpeed * _paceFactor, MaxSpeed * (charged ? 1.12f : 0.96f));
                if (absLat > hardTrackMargin)
                    speed *= Mathf.Lerp(1f, 0.72f, Mathf.InverseLerp(hardTrackMargin, hardTrackMargin + 3.5f, absLat));
            }
            else
            {
                // Off-circuit smooth sweeping roam (graceful curves, no jerky angular snaps)
                if (now > _nextTurn)
                {
                    _nextTurn = now + U.Rand(1.1f, 2.6f);
                    _wanderTargetCurv = U.Rand(-58f, 58f) * (charged ? 1.35f : 1f);
                }
                _wanderCurv = Mathf.Lerp(_wanderCurv, _wanderTargetCurv, 1f - Mathf.Exp(-3.2f * dt));
                desiredDir = Quaternion.Euler(0f, _wanderCurv * 0.25f, 0f) * curHorizDir;

                var toHome = _home - pos; toHome.y = 0f;
                if (toHome.magnitude > TetherRadius)
                {
                    if (now - _fledAt < 3f) _home = pos;
                    else desiredDir = toHome.normalized;
                }

                speed = now < _pauseUntil ? 0f : (charged ? ChargedSpeed : RunSpeed) * (now < _boostUntil || now < _surgeUntil ? 1.42f : 1f) * _paceFactor;
                if (tired) speed = RunSpeed * 0.30f;
                if (now > _nextPause)
                {
                    _nextPause = now + U.Rand(6f, 13f);
                    if (!charged && !fleeing && !surging) _pauseUntil = now + U.Rand(0.5f, 1.5f);
                }
            }

            // 4. Anti-stuck monitor (prevents nose-grinding against rocks/pillars or spinning in place)
            if (!_stuckPosSet) { _stuckPos = pos; _stuckPosSet = true; _stuckCheckAt = now + 0.45f; }
            else if (now >= _stuckCheckAt)
            {
                _stuckCheckAt = now + 0.45f;
                if (speed > 3.0f && (new Vector2(pos.x - _stuckPos.x, pos.z - _stuckPos.z)).sqrMagnitude < 0.35f * 0.35f)
                {
                    _avoidSide = onTrack && absLat > 1.2f ? (lateralErr > 0f ? -1f : 1f) : -_avoidSide;
                    _avoidDir = onTrack
                        ? (trackTan * 0.55f + trackRight * (_avoidSide * 0.85f)).normalized
                        : Quaternion.Euler(0f, _avoidSide * 115f, 0f) * curHorizDir;
                    _avoidLockUntil = now + 0.35f;
                    _avoidUntil = now + 0.50f;
                }
                _stuckPos = pos;
            }

            // 5. 3-Ray + Fan Forward Feeler Obstacle & Cliff-Drop Avoidance (zero-allocation, inward-biased on track)
            if (speed > 0.2f)
            {
                float lookDist = Mathf.Clamp((1.30f + speed * 0.15f) * s, 1.8f * s, 5.2f * s);
                bool keepAvoid = now < _avoidUntil && _avoidDir.sqrMagnitude > 0.25f
                    && (!onTrack || absLat <= hardTrackMargin)
                    && QuicksilverGlideHelpers.ProbeFeeler(pos, baseY, _avoidDir, s, lookDist * 0.85f, maxDrop, out _, out _) == QuicksilverGlideHelpers.ProbeResult.Clear;

                if (keepAvoid && (now < _avoidLockUntil
                    || QuicksilverGlideHelpers.ProbeFeeler(pos, baseY, desiredDir, s, lookDist, maxDrop, out _, out _) != QuicksilverGlideHelpers.ProbeResult.Clear))
                {
                    desiredDir = _avoidDir;
                }
                else
                {
                    var probeC = QuicksilverGlideHelpers.ProbeFeeler(pos, baseY, desiredDir, s, lookDist, maxDrop, out _, out var hitC);
                    var leftDir = Quaternion.Euler(0f, -28f, 0f) * desiredDir;
                    var rightDir = Quaternion.Euler(0f, 28f, 0f) * desiredDir;
                    var probeL = QuicksilverGlideHelpers.ProbeFeeler(pos, baseY, leftDir, s, lookDist * 0.90f, maxDrop, out float fracL, out _);
                    var probeR = QuicksilverGlideHelpers.ProbeFeeler(pos, baseY, rightDir, s, lookDist * 0.90f, maxDrop, out float fracR, out _);

                    if (probeC == QuicksilverGlideHelpers.ProbeResult.Clear)
                    {
                        _avoidUntil = 0f;
                        // Proportional graceful curve-around when a side feeler approaches a rock, curb, tree, wall, or cliff!
                        float repulse = 0f;
                        if (probeL != QuicksilverGlideHelpers.ProbeResult.Clear) repulse += (1f - fracL);
                        if (probeR != QuicksilverGlideHelpers.ProbeResult.Clear) repulse -= (1f - fracR);
                        if (Mathf.Abs(repulse) > 0.04f)
                            desiredDir = Quaternion.Euler(0f, Mathf.Clamp(repulse * 42f, -38f, 38f), 0f) * desiredDir;
                    }
                    else
                    {
                        // Center feeler sees obstacle/drop: prefer steering INWARD toward track centerline when on circuit!
                        float pref = (onTrack && absLat > 1.5f)
                            ? (lateralErr > 0f ? -1f : 1f)
                            : ((fracR > fracL + 0.08f) ? 1f : (fracL > fracR + 0.08f) ? -1f : _avoidSide);
                        var fan = fleeing ? FleeAngles : RoamAngles;
                        bool found = false;
                        for (int ai = 0; ai < fan.Length && !found; ai++)
                        {
                            float ang = fan[ai];
                            for (int si = 0; si < 2; si++)
                            {
                                float sign = si == 0 ? pref : -pref;
                                var cand = Quaternion.Euler(0f, sign * ang, 0f) * desiredDir;
                                if (QuicksilverGlideHelpers.ProbeFeeler(pos, baseY, cand, s, lookDist * 0.92f, maxDrop, out _, out _) != QuicksilverGlideHelpers.ProbeResult.Clear)
                                    continue;
                                desiredDir = cand;
                                _avoidDir = cand;
                                _avoidSide = sign;
                                _avoidLockUntil = now + 0.24f;
                                _avoidUntil = now + 0.48f;
                                found = true;
                                break;
                            }
                        }
                        if (!found)
                        {
                            if (onTrack && absLat > softTrackMargin)
                            {
                                // Always steer directly back onto the track deck instead of climbing surrounding walls
                                desiredDir = (trackTan * 0.45f + trackRight * (lateralErr > 0f ? -0.90f : 0.90f)).normalized;
                                speed *= 0.65f;
                            }
                            else if (fleeing && plDist > 2.4f && Look(pos, baseY, -desiredDir, s, speed, maxDrop, out _) == Ahead.Clear)
                            {
                                desiredDir = -desiredDir;
                                _avoidDir = desiredDir;
                                _avoidLockUntil = now + 0.28f;
                                _avoidUntil = now + 0.52f;
                            }
                            else if (!onTrack && !ClassicIsland.IsOnIsland(pos) && probeC == QuicksilverGlideHelpers.ProbeResult.Wall && !tired
                                && (fleeing || pos.y < _home.y - 2.0f)
                                && TryClimb(now, pos, baseY, desiredDir, s, hitC))
                            {
                                return;
                            }
                            else
                            {
                                desiredDir = Quaternion.Euler(0f, pref * 95f, 0f) * curHorizDir;
                                speed *= 0.42f;
                            }
                        }
                    }
                }
            }

            // 6. Critically-damped agile yaw steering (zero jerky heading snaps!)
            float desiredYaw = YawOf(desiredDir);
            float turnErr = Mathf.Abs(Mathf.DeltaAngle(_yaw, desiredYaw));
            float smoothTime = fleeing ? 0.065f : (onTrack && absLat > softTrackMargin) ? 0.075f : (charged || surging) ? 0.095f : onTrack ? 0.110f : 0.15f;
            float maxYawSpeed = fleeing ? 520f : (onTrack && absLat > softTrackMargin) ? 440f : (charged || surging) ? 350f : onTrack ? 300f : 230f;

            // Slow slightly into very sharp hairpin corners so it hugs curves instead of drifting wide into curbs/rocks
            if (turnErr > 24f && speed > 2f)
                speed *= Mathf.Lerp(1f, fleeing ? 0.52f : 0.64f, Mathf.InverseLerp(24f, 95f, turnErr));

            float prevYaw = _yaw;
            _yaw = Mathf.SmoothDampAngle(_yaw, desiredYaw, ref _yawVel, smoothTime, maxYawSpeed, dt);
            if (!float.IsFinite(_yaw)) { _yaw = float.IsFinite(desiredYaw) ? desiredYaw : 0f; _yawVel = 0f; }
            if (!float.IsFinite(_yawVel)) _yawVel = 0f;
            float instYawRate = dt > 1e-4f ? Mathf.DeltaAngle(prevYaw, _yaw) / dt : 0f;
            _smoothedYawRate = Mathf.Lerp(_smoothedYawRate, instYawRate, 1f - Mathf.Exp(-12f * dt));

            var dir = Quaternion.Euler(0f, _yaw, 0f) * Vector3.forward;

            // On a steep rock face (>42 deg): slide smoothly downhill off the boulder instead of grinding up it
            if (gndHit.normal.y < 0.72f)
            {
                var downXZ = new Vector3(gndHit.normal.x, 0f, gndHit.normal.z);
                if (downXZ.sqrMagnitude > 1e-4f)
                {
                    dir = (downXZ.normalized * 0.70f + dir * 0.30f).normalized;
                    _yaw = YawOf(dir);
                }
            }

            // 7. Terrain-contour velocity projection, convex-crest anticipation & hard anti-launch vy cap!
            var slopeDir = Vector3.ProjectOnPlane(dir, _smoothedNormal);
            slopeDir = slopeDir.sqrMagnitude > 1e-4f ? slopeDir.normalized : dir;

            float crestDist = Mathf.Clamp(speed * 0.09f, 0.60f, 1.85f) * s;
            float aheadChordSlopeY = float.PositiveInfinity;
            var aheadOrigin = new Vector3(pos.x, baseY + 1.35f * s, pos.z) + dir * crestDist;
            if (Physics.Raycast(aheadOrigin, Vector3.down, out var aheadGnd, 3.2f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
            {
                var chord = (dir * crestDist + Vector3.up * (aheadGnd.point.y - baseY)).normalized;
                aheadChordSlopeY = chord.y;
                if (slopeDir.y > chord.y) slopeDir = chord;
            }
            else if (slopeDir.y > 0f)
            {
                aheadChordSlopeY = 0f;
                slopeDir.y = 0f;
                slopeDir.Normalize();
            }
            // Mid-crest check catches tight convex humps right under the nose before leaving the ground
            var midOrigin = new Vector3(pos.x, baseY + 1.10f * s, pos.z) + dir * (crestDist * 0.45f);
            if (Physics.Raycast(midOrigin, Vector3.down, out var midGnd, 2.6f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
            {
                var midChord = (dir * (crestDist * 0.45f) + Vector3.up * (midGnd.point.y - baseY)).normalized;
                if (midChord.y < aheadChordSlopeY) aheadChordSlopeY = midChord.y;
                if (slopeDir.y > midChord.y) slopeDir = midChord;
            }

            // Cap climb slope projection so high-speed ramps never build huge vertical launch velocity
            float maxSlopeY = onTrack ? 0.14f : 0.30f;
            if (slopeDir.y > maxSlopeY)
            {
                slopeDir.y = maxSlopeY;
                slopeDir.Normalize();
            }

            var targetVel = slopeDir * speed;

            // Continuous ground-snap adhesion pull whenever clearance opens over a convex crest (0.03..1.60 m)
            if (crestAdhesionBand)
            {
                float snapPull = Mathf.Clamp((clearance - 0.04f * s) * 15f, 2.5f, 11.0f);
                targetVel.y = Mathf.Min(targetVel.y, -snapPull);
            }
            else if (clearance > 0.03f * s)
            {
                targetVel.y -= Mathf.Clamp((clearance / s - 0.03f) * 24f, 0f, 8.5f);
            }

            var v = _rb.linearVelocity;
            if (!QuicksilverGlideHelpers.IsFinite(v)) v = Vector3.zero;

            // Strengthened lateral deck-lock spring outside +/-3.2 m on the 10 m raceway: damp outward drift immediately
            if (onTrack && (!aimed || !tired) && absLat > softTrackMargin)
            {
                float latVel = Vector3.Dot(v, trackRight);
                if (latVel * lateralErr > 0f)
                {
                    float damp = absLat > hardTrackMargin ? 0.85f : 0.50f;
                    v -= trackRight * (latVel * damp);
                }
                float springPush = Mathf.Clamp((absLat - softTrackMargin) * 5.5f, 0.8f, 9.5f);
                targetVel += trackRight * (lateralErr > 0f ? -springPush : springPush);
            }

            // Hard slope-relative upward velocity cap (<= 1.35 m/s grounded; <= 0.25 m/s in crest-adhesion band)
            float planeVy = Vector3.ProjectOnPlane(v, rawNormal).y;
            float horizSlopeVy = Vector3.ProjectOnPlane(new Vector3(v.x, 0f, v.z), rawNormal).y;
            float terrainVy = Mathf.Min(planeVy, horizSlopeVy);
            if (aheadChordSlopeY < 5f)
                terrainVy = Mathf.Min(terrainVy, aheadChordSlopeY * Mathf.Max(curHorizSpeed, speed * 0.5f));

            float maxUpY = crestAdhesionBand
                ? Mathf.Clamp(terrainVy + 0.15f, -0.50f, 0.25f)
                : (clearance > 0.10f * s
                    ? Mathf.Clamp(terrainVy + 0.30f, 0.05f, 0.55f)
                    : Mathf.Clamp(terrainVy + 0.60f, 0.08f, 1.35f));

            if (targetVel.y > maxUpY) targetVel.y = maxUpY;
            if (v.y > maxUpY) v.y = maxUpY;
            if (!QuicksilverGlideHelpers.IsFinite(targetVel)) targetVel = Vector3.zero;
            _rb.linearVelocity = v;

            var dv = targetVel - v;
            if (clearance > 0.05f * s && dv.y > 0f) dv.y = 0f;
            float gripBase = fleeing ? FleeGrip : (onTrack ? Grip * 1.32f : Grip);
            float maxDv = gripBase * (charged || surging ? 1.45f : 1f) * (tired ? 0.42f : 1f) * dt;
            if (dv.magnitude > maxDv) dv = dv.normalized * maxDv;
            if (v.y + dv.y > maxUpY) dv.y = Mathf.Min(dv.y, maxUpY - v.y);
            if (QuicksilverGlideHelpers.IsFinite(dv))
                _rb.AddForce(dv, ForceMode.VelocityChange);

            // Speed-proportional aerodynamic downforce keeps Quicksilver glued over rolling hills, crests & banked turns
            if (crestAdhesionBand)
            {
                float adhereForce = Mathf.Clamp(36f + speed * 1.45f, 36f, 64f);
                _rb.AddForce(-_smoothedNormal * adhereForce, ForceMode.Acceleration);
            }
            else if (gndHit.normal.y >= 0.62f)
            {
                float downforce = Mathf.Clamp((fleeing ? 28f : 20f) + speed * 1.35f, 20f, 52f);
                _rb.AddForce(-_smoothedNormal * downforce, ForceMode.Acceleration);
            }

            // Track forward acceleration for visual speed-pitch
            float newHorizSpeed = new Vector2(v.x + dv.x, v.z + dv.z).magnitude;
            float instAccel = dt > 1e-4f ? (newHorizSpeed - _prevHorizSpeed) / dt : 0f;
            _prevHorizSpeed = newHorizSpeed;
            _smoothedAccel = Mathf.Lerp(_smoothedAccel, instAccel, 1f - Mathf.Exp(-8f * dt));

            // Smooth terrain-hugging root orientation (banking & forward lean apply at 60-144 FPS in LateUpdate)
            var wantUp = gndHit.normal.y >= 0.68f ? Vector3.Slerp(Vector3.up, _smoothedNormal, 0.58f).normalized : Vector3.up;
            _upDir = Vector3.Slerp(_upDir, wantUp, 1f - Mathf.Exp(-14f * dt)).normalized;
            var lookFwd = Vector3.ProjectOnPlane(dir, _upDir);
            if (lookFwd.sqrMagnitude < 1e-4f) lookFwd = dir;
            if (lookFwd.sqrMagnitude > 1e-6f) lookFwd.Normalize();
            if (lookFwd.y < -0.14f) { lookFwd.y = -0.14f; if (lookFwd.sqrMagnitude > 1e-6f) lookFwd.Normalize(); }
            var rootRot = QuicksilverGlideHelpers.SafeLookRotation(lookFwd, _upDir, _rb.rotation);
            if (!_posture.HasVisualRoot)
            {
                float pDeg = float.IsFinite(_posture.PitchDeg) ? _posture.PitchDeg : 0f;
                float rDeg = float.IsFinite(_posture.RollDeg) ? _posture.RollDeg : 0f;
                rootRot = rootRot * Quaternion.Euler(pDeg, 0f, rDeg);
            }
            _rb.MoveRotation(rootRot);
        }

        /// <summary>Only when boxed in: low step onto a flat ledge up to ClimbHeight bodies on a long cooldown.</summary>
        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
        bool TryClimb(float now, Vector3 pos, float baseY, Vector3 dir, float s, RaycastHit wall)
        {
            if (now < _nextClimbRoll) return false;
            _nextClimbRoll = now + U.Rand(8f, 14f);
            float maxH = ClimbHeight * s;
            var wallDir = wall.collider != null ? -wall.normal : dir;
            wallDir.y = 0f;
            if (wallDir.sqrMagnitude < 0.01f) wallDir = dir;
            if (wallDir.sqrMagnitude < 0.01f) return false;
            wallDir.Normalize();
            var wallPt = wall.collider != null ? wall.point : pos + wallDir * (0.9f * s);
            // headroom (no overhang above it), then a flat ledge top just past its face
            if (Physics.Raycast(pos, Vector3.up, maxH + 0.8f * s, U.GroundMask, QueryTriggerInteraction.Ignore)) return false;
            var probe = new Vector3(wallPt.x, baseY + maxH + 0.8f * s, wallPt.z) + wallDir * (0.8f * s);
            if (Physics.CheckSphere(probe, 0.3f * s, U.GroundMask, QueryTriggerInteraction.Ignore)) return false;   // taller than that
            if (!Physics.Raycast(probe, Vector3.down, out var top, maxH + 0.8f * s, U.GroundMask, QueryTriggerInteraction.Ignore)) return false;
            float h = top.point.y - baseY;
            if (top.normal.y < 0.85f || h < 0.45f * s || h > maxH) return false;
            if (Physics.CheckSphere(top.point + Vector3.up * (0.75f * s), 0.4f * s, U.GroundMask, QueryTriggerInteraction.Ignore)) return false;   // no room up there
            if (Physics.Linecast(new Vector3(pos.x, top.point.y + 0.75f * s, pos.z), top.point + Vector3.up * (0.75f * s), U.GroundMask, QueryTriggerInteraction.Ignore)) return false;
            if (Physics.Raycast(top.point + Vector3.up * 0.5f, Vector3.down, 1f, WaterMask, QueryTriggerInteraction.Collide)) return false;
            _climbTop = top.point;
            _climbDir = wallDir;
            _climbUntil = now + h / (ClimbSpeed * Mathf.Sqrt(s)) + 0.8f;
            _yaw = YawOf(wallDir);
            if (Cfg.Diagnostics.Value) ClassicSlimesMod.Log.Msg($"Quicksilver {name} climbs {h:0.0} m");
            return true;
        }

        /// <summary>Running up the wall (straight up along its face), over the edge at the top.</summary>
        void Climb(Vector3 pos, float s, bool charged)
        {
            if (pos.y >= _climbTop.y + 0.75f * s)
            {
                _climbUntil = 0f;
                var v = _rb.linearVelocity;
                _rb.linearVelocity = _climbDir * (Mathf.Max(RunSpeed, new Vector2(v.x, v.z).magnitude) * 0.8f) + Vector3.up * 0.25f;
                return;
            }
            _rb.linearVelocity = _climbDir * 1.2f + Vector3.up * (ClimbSpeed * (charged ? 1.4f : 1f) * Mathf.Sqrt(s));
            _rb.MoveRotation(Quaternion.Slerp(_rb.rotation, QuicksilverGlideHelpers.SafeLookRotation(_climbDir, Vector3.up, _rb.rotation), 12f * Mathf.Clamp(Time.fixedDeltaTime, 0f, 0.1f)));
        }

        /// <summary>Dev: runner state.</summary>
        public string DevInfo()
        {
            float now = Time.time;
            var v = _rb != null ? _rb.linearVelocity : Vector3.zero;
            return $"{name} v {new Vector2(v.x, v.z).magnitude:0.0}/{v.y:0.0} bank {_posture.RollDeg:0.0} pitch {_posture.PitchDeg:0.0} track {_onTrack} lat {_lastTrackLatErr:0.00}m clr {_lastClearance:0.00}m " +
                   $"trail {_trail.CurrentTrailTime:0.00}s sparks {_trail.CurrentSparkRate:0.0}/m stamina {_stamina:0.00} tired {now < _tiredUntil} flee {now < _fleeUntil} climb {now < _climbUntil} " +
                   $"charged {Charged} grounded {U.Grounded(transform, Mathf.Max(0.3f, transform.lossyScale.x))} rancher {_plSpeed:0.0} m/s vac {_vacOn} in {InVac(transform.position + Vector3.up * 0.5f)} noForces {_noForces} home {Vector3.Distance(_home, transform.position):0}m";
        }

        void OnDisable()
        {
            try { if (_chargedLook) SetChargedLook(false); } catch { }
            Snd.SetPlaying(_loop, false);
            Gfx.SetEmitting(_crackle, false);
            Gfx.SetEmitting(_shine, false);
            try { if (_crackle != null) _crackle.Clear(true); } catch { }
            try { if (_shine != null) _shine.Clear(true); } catch { }
            SetNoForces(false);
            SetRunnerConstraints(false);
            _posture.Restore();
            _trail.ClearImmediate();
            _climbUntil = 0f;
            _surgeUntil = 0f;
            _trackExciteUntil = 0f;
            _groundedActive = false;
        }

        public void Overcharge(float seconds)
        {
            float now = Time.time;
            _chargedUntil = Mathf.Max(_chargedUntil, now) + seconds;
            _surgeUntil = Mathf.Max(_surgeUntil, now + 2.4f);
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            var p = transform.position + Vector3.up * (0.05f * s);
            Fx.Play("FX HyperSlimeCharge", p, 0.6f);
            Snd.Play(Snd.QsHit, p);
            if (_crackle != null) _crackle.Emit(12);
            _trail.EmitBurst(p, transform.forward, s, 10, true, IsRadiant);
            _nextDash = Mathf.Min(_nextDash, now + 0.5f);
        }

        void Update()
        {
            float now = Time.time;
            bool rad = IsRadiant;
            if (rad != _lastRadiant)
            {
                _lastRadiant = rad;
                if (_crackle != null)
                {
                    try
                    {
                        var mm = _crackle.main;
                        mm.startColor = new ParticleSystem.MinMaxGradient(
                            rad ? new Color(1.00f, 0.90f, 0.65f, 1f) : new Color(0.8f, 0.96f, 1f, 1f),
                            rad ? new Color(1.00f, 0.42f, 0.85f, 1f) : new Color(0.3f, 0.68f, 1f, 1f));
                    }
                    catch { }
                }
            }
            bool seated = IsSeated;
            bool held = IsVacCaptured() || seated;
            bool charged = Charged;
            float left = _chargedUntil - now;
            // the charge flickers out over its last two seconds
            bool look = charged && (left > 2f || Mathf.Repeat(now * (left < 0.8f ? 9f : 4.5f), 1f) < 0.62f);
            if (look != _chargedLook) SetChargedLook(look);
            if (_wasCharged && !charged) Discharge();
            _wasCharged = charged;
            Snd.SetPlaying(_loop, charged && !held);
            if (held) return;

            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            var center = transform.position + Vector3.up * (0.6f * s);
            if (now > _nextShine)
            {
                _nextShine = now + U.Rand(1.2f, 3.5f);
                if (_shine != null) _shine.Emit(1);
            }
            bool posed = _rb != null && _rb.isKinematic;
            bool localSim = !CoopCompat.IsCoop || CoopCompat.IsLocallySimulated(_rb);
            if (_zigAt > 0f && now > _zigAt && localSim) Zig(posed);
            if (now > _nextDash)
            {
                _nextDash = now + U.Rand(2.5f, 6f) * (charged ? 0.55f : 1f);
                if (localSim && !posed && !Tired && !_onTrack && now >= _fleeUntil && now >= _climbUntil && U.Grounded(transform, s))
                    Dash(charged, center);
            }
            if (!charged)
            {
                if (now > _nextStatic)   // a little static now and then, even uncharged
                {
                    _nextStatic = now + U.Rand(3f, 8f);
                    if (_crackle != null) _crackle.Emit(U.Rng.Next(1, 3));
                }
                return;
            }
            if (now > _nextCrackle)
            {
                _nextCrackle = now + U.Rand(0.06f, 0.3f);
                if (_crackle != null) _crackle.Emit(U.Rng.Next(1, 4));
            }
            if (now > _nextSpark)
            {
                _nextSpark = now + U.Rand(0.35f, 1.1f);
                Fx.Play("FX Hyper Slime Contact", center + UnityEngine.Random.insideUnitSphere * 0.35f * s, 0.6f);
            }
            if (now > _nextZap && U.DistToPlayer(center) < 1.7f * s)
            {
                _nextZap = now + 1.25f;
                if (Dmg.Player(Cfg.QuicksilverShockDamage.Value, gameObject, "LightningStrike", "SlimeAttack"))
                {
                    Snd.Play(Snd.QsHit, center);
                    var pl = U.Player;
                    if (pl != null) Fx.Play("FX Hyper Slime Contact", pl.transform.position + Vector3.up);
                    if (_crackle != null) _crackle.Emit(8);
                }
            }
        }

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            bool heldOrSeated = IsVacCaptured() || IsSeated;
            bool kinematic = _rb == null || _rb.isKinematic;
            float s = Mathf.Max(0.3f, transform.lossyScale.x);

            var vel = !kinematic ? _rb.linearVelocity : Vector3.zero;
            if (!QuicksilverGlideHelpers.IsFinite(vel)) vel = Vector3.zero;
            bool localSim = !CoopCompat.IsCoop || CoopCompat.IsLocallySimulated(_rb);
            if (localSim && !heldOrSeated && !kinematic && Cfg.QuicksilverRuns.Value && Time.time >= _climbUntil && vel.y > 1.35f)
            {
                vel.y = 1.35f;
                _rb.linearVelocity = vel;
            }
            float worldSpeed = vel.magnitude;
            float horizSpeed = new Vector2(vel.x, vel.z).magnitude;

            bool postureActive = Cfg.QuicksilverRuns.Value && !heldOrSeated && !kinematic && _groundedActive;
            try { _posture.Tick(dt, postureActive, _smoothedYawRate, horizSpeed, _smoothedAccel); }
            catch (Exception e) { if (Diag.Enabled) ClassicSlimesMod.Log.Warning("QsPosture: " + e.Message); }

            try
            {
                _trail.Tick(dt, transform.position, transform.forward, worldSpeed, _posture.RollDeg, s,
                    heldOrSeated, kinematic, Charged, Surging, IsRadiant);
            }
            catch (Exception e) { if (Diag.Enabled) ClassicSlimesMod.Log.Warning("QsTrail: " + e.Message); }
        }

        /// <summary>Overcharged look: swap the quicksilver body/crest materials for the electric-blue (or Radiant plasma) charged copy.</summary>
        void SetChargedLook(bool on)
        {
            _chargedLook = on;
            bool rad = IsRadiant;
            if (on)
            {
                if (_swaps.Count > 0) SetChargedLook(false);
                _chargedLook = true;
                _swaps.Clear();
                foreach (var r in GetComponentsInChildren<Renderer>())
                {
                    if (r == null || r.TryCast<ParticleSystemRenderer>() != null || r.TryCast<TrailRenderer>() != null) continue;
                    var mats = r.sharedMaterials;
                    if (mats == null) continue;
                    bool any = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        var m = mats[i];
                        if (m == null) continue;
                        bool isRadMat = m.name.Contains("QsRadiant", StringComparison.Ordinal);
                        bool isBaseMat = m.name.Contains("Quicksilver", StringComparison.Ordinal);
                        if (!isRadMat && !isBaseMat) continue;
                        var radMat = RadiantLooks.QsRadiantChargedMat;
                        var target = (isRadMat || rad) ? (radMat != null ? radMat : Visuals.QsChargedMat) : Visuals.QsChargedMat;
                        if (target == null || !Fx.HealthyMaterial(target) || m == target) continue;
                        _swaps.Add(new Swap { R = r, I = i, Orig = m, Applied = target });
                        Gc.Set(mats, i, target);
                        any = true;
                    }
                    if (any) r.sharedMaterials = mats;
                }
                return;
            }
            foreach (var sw in _swaps)
            {
                if (sw.R == null || sw.Orig == null) continue;
                var mats = sw.R.sharedMaterials;
                if (mats == null || sw.I >= mats.Length || mats[sw.I] != sw.Applied) continue;   // re-applied by the game meanwhile
                Gc.Set(mats, sw.I, sw.Orig);
                sw.R.sharedMaterials = mats;
            }
            _swaps.Clear();
        }

        void Discharge()
        {
            var p = transform.position + Vector3.up * (0.6f * transform.lossyScale.x);
            Fx.Play("FX Hyper Slime Contact", p, 0.8f);
            Snd.Play(Snd.QsFizzle, p);
            if (_crackle != null) _crackle.Emit(10);
        }

        /// <summary>Dev: dash right now (away from the camera's right so it crosses the view).</summary>
        public void DevDash() => Dash(Charged, transform.position + Vector3.up * (0.05f * Mathf.Max(0.3f, transform.lossyScale.x)));

        static readonly float[] DashAngles = { 45f, -45f, 90f, -90f, 180f };

        void Dash(bool charged, Vector3 center)
        {
            if (_rb == null || _rb.isKinematic) return;
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            Vector3 dir;
            if (_onTrack && QuicksilverTrackBridge.TryGetFlow(transform.position, 26f, out _, out var tTan, out _))
            {
                dir = tTan;
            }
            else
            {
                var pl = U.Player;
                if (!charged && pl != null && U.DistToPlayer(center) < 9f && U.Rng.NextDouble() < 0.7)
                    dir = Quaternion.Euler(0f, U.Rand(-35f, 35f), 0f) * (transform.position - pl.transform.position);
                else
                    dir = Quaternion.Euler(0f, U.Rand(-45f, 45f), 0f) * transform.forward;
            }
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f) dir = Vector3.forward;
            dir.Normalize();
            if (Cfg.QuicksilverRuns.Value)
            {
                var pos = transform.position;
                bool hasGnd = Physics.Raycast(pos + Vector3.up * (0.45f * s), Vector3.down, out var gndHit, 1.45f * s, U.GroundMask, QueryTriggerInteraction.Ignore);
                float baseY = hasGnd ? gndHit.point.y : pos.y - 0.50f * s;
                var gndNormal = (hasGnd && gndHit.normal.y >= 0.70f) ? gndHit.normal : Vector3.up;
                float checkSpd = charged ? ChargedSpeed : RunSpeed;
                if (Look(pos, baseY, dir, s, checkSpd, 2.1f, out _) != Ahead.Clear)
                {
                    bool found = false;
                    foreach (float ang in DashAngles)
                    {
                        var cand = Quaternion.Euler(0f, ang, 0f) * dir;
                        if (Look(pos, baseY, cand, s, checkSpd, 2.1f, out _) == Ahead.Clear)
                        {
                            dir = cand;
                            found = true;
                            break;
                        }
                    }
                    if (!found) return;
                }
                var dashDir = Vector3.ProjectOnPlane(dir, gndNormal);
                dashDir = dashDir.sqrMagnitude > 1e-4f ? dashDir.normalized : dir;
                if (dashDir.y > 0.08f) { dashDir.y = 0.08f; dashDir.Normalize(); }
                _boostUntil = Time.time + 0.85f;
                _surgeUntil = Mathf.Max(_surgeUntil, Time.time + 0.95f);
                _pauseUntil = 0f;
                _rb.AddForce(dashDir * (charged ? 5.2f : 3.8f), ForceMode.VelocityChange);
                var dv = _rb.linearVelocity;
                if (dv.y > 0.25f) { dv.y = 0.25f; _rb.linearVelocity = dv; }
                _trail.EmitBurst(center, dashDir, s, charged ? 8 : 5, charged, IsRadiant);
            }
            else _rb.AddForce(dir * (charged ? 10f : 7f) + Vector3.up * 2.2f, ForceMode.VelocityChange);
            if (!charged) return;
            Snd.Play(Snd.QsFizzle, transform.position);
            if (_crackle != null) _crackle.Emit(4);
            if (!_onTrack && U.Rng.NextDouble() < 0.55)   // lightning zig-zag off-track: crisp evasive carve mid-dash
            {
                float turn = U.Rand(48f, 82f) * (U.Rng.NextDouble() < 0.5 ? -1f : 1f);
                _zigDir = Quaternion.Euler(0f, turn, 0f) * dir;
                _zigAt = Time.time + U.Rand(0.20f, 0.32f);
            }
        }

        void Zig(bool posed)
        {
            _zigAt = -1f;
            if (posed || _rb == null || _onTrack) return;
            var v = _rb.linearVelocity;
            if (Cfg.QuicksilverRuns.Value)
            {
                if (Time.time < _fleeUntil) return;
                float s = Mathf.Max(0.3f, transform.lossyScale.x);
                var pos = transform.position;
                bool hasGnd = Physics.Raycast(pos + Vector3.up * (0.45f * s), Vector3.down, out var gndHit, 1.45f * s, U.GroundMask, QueryTriggerInteraction.Ignore);
                float baseY = hasGnd ? gndHit.point.y : pos.y - 0.50f * s;
                var gndNormal = (hasGnd && gndHit.normal.y >= 0.70f) ? gndHit.normal : Vector3.up;
                var zDir = new Vector3(_zigDir.x, 0f, _zigDir.z);
                if (zDir.sqrMagnitude < 1e-4f) return;
                zDir.Normalize();
                if (Look(pos, baseY, zDir, s, 9.5f, 2.1f, out _) != Ahead.Clear)
                {
                    var ref1 = Vector3.Reflect(zDir, transform.right); ref1.y = 0f;
                    var ref2 = -zDir;
                    if (ref1.sqrMagnitude > 1e-4f && Look(pos, baseY, ref1.normalized, s, 9.5f, 2.1f, out _) == Ahead.Clear)
                        zDir = ref1.normalized;
                    else if (Look(pos, baseY, ref2, s, 9.5f, 2.1f, out _) == Ahead.Clear)
                        zDir = ref2;
                    else
                        return;
                }
                var zigSlope = Vector3.ProjectOnPlane(zDir, gndNormal);
                zigSlope = zigSlope.sqrMagnitude > 1e-4f ? zigSlope.normalized : zDir;
                if (zigSlope.y > 0.18f) { zigSlope.y = 0.18f; zigSlope.Normalize(); }
                var nv = zigSlope * 10.5f;
                nv.y = Mathf.Min(nv.y, Mathf.Min(v.y, 0.15f));
                _rb.linearVelocity = nv;
                _avoidDir = zDir;
                _avoidUntil = Time.time + 0.35f;
                _avoidLockUntil = Time.time + 0.25f;
                _boostUntil = Time.time + 0.45f;
                _trail.EmitBurst(pos + Vector3.up * (0.05f * s), zDir, s, 6, true, IsRadiant);
            }
            else _rb.linearVelocity = _zigDir * 9f + Vector3.up * Mathf.Max(v.y, 1.4f);
            if (_crackle != null) _crackle.Emit(5);
        }
    }

    // =====================================================================================================
    /// <summary>
    /// SR1 GlitchSlime/GlitchImposto: takes the form of nearby slimes (but with the wrong face), flickers, and is debugged
    /// when vacuumed. Glitch bursts tear its pixel body into shifted rows / stripes / scan lines with mint colour flashes
    /// and a spray of pixels; now and then it blinks a few metres away (sometimes snapping back like lag). Water
    /// stabilises it for a while, the rancher close by makes it jittery (and its true form shows through a disguise more
    /// often), and in the vacuum it falls apart until it is debugged.
    /// </summary>
    public class GlitchSlime : MonoBehaviour
    {
        public GlitchSlime(IntPtr ptr) : base(ptr) { }

        static readonly List<GlitchSlime> All = new();
        public static bool DevNoDisguise;
        /// <summary>Dev: hold one body mask (0-2 pixel masks, 3+ tear masks; -1 = animate) with or without the colour flash.</summary>
        public static int DevMask = -1;
        public static bool DevFlash;
        static readonly Dictionary<(IntPtr, bool), (SlimeAppearance App, IntPtr Ptr)> Disguises = new();
        static readonly HashSet<IntPtr> DisguisePtrs = new();
        static List<SlimeFace> _faces;

        internal static bool IsDisguiseAppearance(SlimeAppearance a) => U.Alive(a) && DisguisePtrs.Contains(a.Pointer);

        SlimeAppearanceApplicator _app;
        SlimeAppearance _own, _disguise;
        Vacuumable _vac;
        CalmedByWaterSpray _calm;
        Rigidbody _rb;
        bool _disguised, _debugged, _inBurst, _lastRadiant, _spawnGrounded, _vacUnlocked, _needsReapplyOnEnable;
        float _nextDisguise, _disguiseUntil, _nextFlicker, _flickerEnd, _heldTime;
        float _nextBlink, _rubberAt = -1f, _calmUntil, _nextJitter, _nextWaterFx, _nextHeldFx;
        int _blinkFrame = -10, _swRefreshFrames;
        Vector3 _rubberPos;
        // caught + thrown -> panic
        float _fleeUntil, _nextFleeHop, _nextFleeBlink, _fleePendingAt = -1f;
        bool _wasHeld, _wasLaunched;
        public static float FleeTime = 10f, FleeHop = 11f, FleeLift = 2.3f;
        public bool Fleeing => Time.time < _fleeUntil;
        bool IsRadiant => _own != null && RadiantLooks.IsRadiantAppearance(_own);

        ParticleSystem _pixels, _trail, _burst;
        TrailRenderer _ribbon, _ribbon2;
        static int _maskFrame = -1;
        static float _nextMask, _nextStrip, _burstUntil, _nextBurst;
        static bool _wasBurst, _flashOn, _flashSaved, _flashOnRad, _flashSavedRad;

        static readonly string[] FlashProps = { "_BlueTopColor", "_BlueMiddleColor", "_BlueBottomColor", "_GreenTopColor", "_GreenMiddleColor", "_GreenBottomColor" };
        static readonly Color[] FlashCols =
        {
            new(0.62f, 1f, 0.9f), new(0.5f, 1f, 0.86f), new(0.38f, 0.94f, 0.78f),       // light cells -> SR1 mint
            new(0.16f, 0.36f, 0.66f), new(0.12f, 0.28f, 0.58f), new(0.08f, 0.2f, 0.48f)  // dark cells -> deep blue
        };
        static readonly Color[] FlashColsRad =
        {
            new(1.00f, 0.98f, 0.55f), new(1.00f, 0.86f, 0.30f), new(1.00f, 0.70f, 0.16f), // light cells -> overdrive gold
            new(0.28f, 0.98f, 1.00f), new(0.16f, 0.85f, 1.00f), new(0.68f, 0.22f, 1.00f)  // dark cells -> cyber cyan/violet
        };
        static readonly Color[] _flashOrig = new Color[6];
        static readonly Color[] _flashOrigRad = new Color[6];

        public static bool Bursting => Time.time < _burstUntil;

        /// <summary>Glitch burst on every glitch body (they share one material): torn masks and colour flashes.</summary>
        public static void TriggerBurst(float seconds)
        {
            float end = Time.time + seconds;
            if (end > _burstUntil) _burstUntil = end;
            _nextMask = 0f;
        }

        static void ApplyMaskAndFlash(string matKey, Texture tex, bool wantFlash, ref bool flashOn, ref bool flashSaved, Color[] orig, Color[] cols)
        {
            if (!Visuals.Mats.TryGetValue(matKey, out var m) || m == null) return;
            if (tex != null && m.HasProperty("_ColorMask")) m.SetTexture("_ColorMask", tex);
            if (!flashSaved)
            {
                for (int i = 0; i < FlashProps.Length; i++)
                    orig[i] = m.HasProperty(FlashProps[i]) ? m.GetColor(FlashProps[i]) : Color.white;
                flashSaved = true;
            }
            if (wantFlash == flashOn) return;
            flashOn = wantFlash;
            for (int i = 0; i < FlashProps.Length; i++)
                if (m.HasProperty(FlashProps[i])) m.SetColor(FlashProps[i], wantFlash ? cols[i] : orig[i]);
        }

        /// <summary>
        /// SR1's glitch shader made the pixel cells jump around: swap between a few generated cell masks, and every few
        /// seconds run a burst of torn masks (shifted rows, stripes, scan lines) with mint/blue (or gold/cyan) colour flashes.
        /// </summary>
        static void AnimateMask()
        {
            if (_maskFrame == Time.frameCount) return;
            _maskFrame = Time.frameCount;
            var masks = Visuals.GlitchMasks;
            if (masks == null || masks.Length == 0) return;
            var tears = Visuals.GlitchTears;
            int nt = tears != null ? tears.Length : 0;
            float now = Time.time;
            if (DevMask >= 0)
            {
                var t = DevMask < masks.Length ? masks[DevMask] : DevMask - masks.Length < nt ? tears[DevMask - masks.Length] : null;
                ApplyMaskAndFlash("Glitch", t, DevFlash, ref _flashOn, ref _flashSaved, _flashOrig, FlashCols);
                ApplyMaskAndFlash("GlitchRadiant", t, DevFlash, ref _flashOnRad, ref _flashSavedRad, _flashOrigRad, FlashColsRad);
                return;
            }
            if (now > _nextBurst)
            {
                _nextBurst = now + U.Rand(3f, 8f);
                TriggerBurst(U.Rand(0.15f, 0.4f));
            }
            if (now < _burstUntil && nt > 0)
            {
                _wasBurst = true;
                if (now < _nextMask) return;
                _nextMask = now + U.Rand(0.035f, 0.085f);
                var tex = U.Rng.NextDouble() < 0.75 ? tears[U.Rng.Next(nt)] : masks[U.Rng.Next(masks.Length)];
                bool flash = U.Rng.NextDouble() < 0.4;
                ApplyMaskAndFlash("Glitch", tex, flash, ref _flashOn, ref _flashSaved, _flashOrig, FlashCols);
                ApplyMaskAndFlash("GlitchRadiant", tex, flash, ref _flashOnRad, ref _flashSavedRad, _flashOrigRad, FlashColsRad);
                return;
            }
            if (_wasBurst)
            {
                _wasBurst = false;
                _nextMask = 0f;
                ApplyMaskAndFlash("Glitch", null, false, ref _flashOn, ref _flashSaved, _flashOrig, FlashCols);
                ApplyMaskAndFlash("GlitchRadiant", null, false, ref _flashOnRad, ref _flashSavedRad, _flashOrigRad, FlashColsRad);
            }
            if (now < _nextMask) return;
            bool quick = U.Rng.NextDouble() < 0.25;
            _nextMask = now + (quick ? U.Rand(0.05f, 0.12f) : U.Rand(0.4f, 1.6f));
            var normTex = masks[U.Rng.Next(masks.Length)];
            ApplyMaskAndFlash("Glitch", normTex, false, ref _flashOn, ref _flashSaved, _flashOrig, FlashCols);
            ApplyMaskAndFlash("GlitchRadiant", normTex, false, ref _flashOnRad, ref _flashSavedRad, _flashOrigRad, FlashColsRad);
        }

        /// <summary>SR1's trail shader re-randomised its pixel cells constantly: cycle the generated strips.</summary>
        static void AnimateStrip()
        {
            if (Time.time < _nextStrip) return;
            _nextStrip = Time.time + U.Rand(0.06f, 0.14f);
            var strips = Visuals.GlitchStrips;
            if (strips == null || strips.Length == 0) return;
            for (int i = 0; i < 2; i++)
            {
                if (!Visuals.Mats.TryGetValue("GlitchRibbon" + i, out var m) || m == null) continue;
                m.SetTexture("_MainTex", strips[U.Rng.Next(strips.Length)]);
                m.SetTextureOffset("_MainTex", new Vector2((float)U.Rng.NextDouble(), 0f));
            }
        }

        void SyncTrailPalette(bool rad)
        {
            Color p0 = rad ? new Color(1.00f, 0.86f, 0.24f, 1f) : new Color(0.35f, 1f, 0.9f, 1f);
            Color p1 = rad ? new Color(0.26f, 0.96f, 1.00f, 1f) : new Color(1f, 0.45f, 0.8f, 1f);
            foreach (var ps in new[] { _pixels, _burst, _trail })
            {
                if (ps == null) continue;
                try { var mm = ps.main; mm.startColor = new ParticleSystem.MinMaxGradient(p0, p1); } catch { }
            }
            if (_ribbon != null)
            {
                _ribbon.startColor = rad ? new Color(1.00f, 0.78f, 0.14f, 1f) : new Color(1f, 0.16f, 0.70f, 1f);
                _ribbon.endColor = rad ? new Color(1.00f, 0.32f, 0.72f, 0.1f) : new Color(0.85f, 0.2f, 1f, 0.1f);
            }
            if (_ribbon2 != null)
            {
                _ribbon2.startColor = rad ? new Color(0.28f, 0.98f, 1.00f, 1f) : new Color(0.25f, 1f, 0.40f, 1f);
                _ribbon2.endColor = rad ? new Color(0.55f, 0.22f, 1.00f, 0f) : new Color(0.3f, 1f, 0.9f, 0f);
            }
        }

        void OnEnable()
        {
            if (!All.Contains(this)) All.Add(this);
            _swRefreshFrames = 2;
            _nextDisguise = Mathf.Max(_nextDisguise, Time.time + U.Rand(1.5f, 4.5f));
            // Defer _needsReapplyOnEnable to Update() so ApplyAppearance never runs mid-Unhibernate().
            if (!_needsReapplyOnEnable)
                Behaviours.RefreshSquashWobble(gameObject, false);
        }

        SlimeAppearance ResolveOwnAppearance()
        {
            if (U.Alive(_own)) return _own;
            var spec = SlimeFactory.Spec("Glitch");
            var def = spec != null ? spec.Def : null;
            if (def == null) return null;
            try
            {
                var sr = GetComponent<Il2CppMonomiPark.SlimeRancher.Slime.SlimeRadiant>();
                if (sr != null && sr.IsRadiant && def.RadiantBase != null) { _own = def.RadiantBase; return _own; }
            }
            catch { }
            if (def.AppearancesDefault != null && def.AppearancesDefault.Length > 0)
            {
                _own = def.AppearancesDefault[0];
                return _own;
            }
            return null;
        }

        void Start()
        {
            if (!All.Contains(this)) All.Add(this);
            _app = GetComponent<SlimeAppearanceApplicator>();
            _vac = GetComponent<Vacuumable>();
            _calm = GetComponent<CalmedByWaterSpray>();
            _rb = GetComponent<Rigidbody>();
            _own = _app != null ? _app.Appearance : null;
            _lastRadiant = IsRadiant;

            // the slime's origin is the body centre (body = -0.49..0.49): everything sits on / just behind the body
            _pixels = Gfx.Sparkles("GlitchPixels", transform, new Vector3(0f, PixelY, 0f), Visuals.PixelMat, new Color(0.35f, 1f, 0.9f, 1f), new Color(1f, 0.45f, 0.8f, 1f), 3.5f, 1.1f, 0.06f, 0.13f, 0.6f, 12, 0.15f);
            _burst = Gfx.Trail("GlitchBurst", transform, new Vector3(0f, PixelY, 0f), Visuals.PixelMat, new Color(0.35f, 1f, 0.9f, 1f), new Color(1f, 0.42f, 0.78f, 1f), 0f, 0.75f, 0.07f, 0.17f, 0.5f, 60);
            if (_burst != null) { var main = _burst.main; main.startSpeed = Gfx.Range(0.4f, 1.8f); }
            if (Cfg.GlitchTrail.Value)
            {
                float sc = Mathf.Max(0.3f, transform.lossyScale.x);
                _ribbon = Gfx.Ribbon("GlitchRibbon", transform, new Vector3(0f, RibbonY, 0f), Visuals.RibbonMat(0), RibbonTime, RibbonW * sc, RibbonW * 0.35f * sc,
                    new Color(1f, 0.16f, 0.70f, 1f), new Color(0.85f, 0.2f, 1f, 0.1f));
                _ribbon2 = Gfx.Ribbon("GlitchRibbonTop", transform, new Vector3(0f, Ribbon2Y, 0f), Visuals.RibbonMat(1), Ribbon2Time, Ribbon2W * sc, Ribbon2W * 0.25f * sc,
                    new Color(0.25f, 1f, 0.40f, 1f), new Color(0.3f, 1f, 0.9f, 0f));
                _trail = Gfx.Trail("GlitchTrail", transform, new Vector3(0f, TrailY, 0f), Visuals.PixelMat, new Color(0.35f, 1f, 0.9f, 1f), new Color(1f, 0.3f, 0.78f, 1f), 16f, 1.8f, 0.09f, 0.21f, 0.4f, 120);
            }
            if (_lastRadiant) SyncTrailPalette(true);
            float now = Time.time;
            _nextDisguise = now + U.Rand(4f, 10f);
            _nextBlink = now + U.Rand(8f, 20f);
            _nextJitter = now + U.Rand(1f, 3f);
        }

        void OnDisable()
        {
            // Never call _app.ApplyAppearance() / RefreshSquashWobble() / EnsureGroundedOnSlope() inside OnDisable:
            // during RegionMember.Hibernate() or Destroy() that breaks pooled renderers and hibernation state!
            if (_disguised || (_app != null && _app.Appearance != null && DisguisePtrs.Contains(_app.Appearance.Pointer)))
            {
                _disguised = false;
                _flickerEnd = 0f;
                var own = ResolveOwnAppearance();
                if (_app != null && own != null)
                {
                    try { _app.Appearance = own; } catch { }
                    _needsReapplyOnEnable = true;
                }
            }
            _rubberAt = -1f;
            _heldTime = 0f;
            _fleePendingAt = -1f;
            _fleeUntil = 0f;
            _flickerEnd = 0f;
            Gfx.SetEmitting(_pixels, false);
            Gfx.SetEmitting(_trail, false);
            if (_ribbon != null) { _ribbon.emitting = false; _ribbon.Clear(); }
            if (_ribbon2 != null) { _ribbon2.emitting = false; _ribbon2.Clear(); }
        }

        void OnDestroy()
        {
            All.Remove(this);
            for (int i = All.Count - 1; i >= 0; i--) if (All[i] == null) All.RemoveAt(i);
            try
            {
                if (All.Count == 0)
                {
                    if (_flashOn) ApplyMaskAndFlash("Glitch", null, false, ref _flashOn, ref _flashSaved, _flashOrig, FlashCols);
                    if (_flashOnRad) ApplyMaskAndFlash("GlitchRadiant", null, false, ref _flashOnRad, ref _flashSavedRad, _flashOrigRad, FlashColsRad);
                }
            }
            catch { }
        }

        // trail layout (local, origin = body centre): wide magenta ribbon through the lower body, narrow green one above it
        public static float RibbonY = -0.12f, Ribbon2Y = 0.2f, TrailY = -0.08f, PixelY = 0.05f;
        public static float RibbonTime = 0.9f, RibbonW = 0.95f, Ribbon2Time = 0.7f, Ribbon2W = 0.45f;

        /// <summary>Dev "gtrail": move / resize the trails of the live glitch slimes.</summary>
        public static void DevTrail()
        {
            foreach (var g in All)
            {
                if (g == null) continue;
                float sc = Mathf.Max(0.3f, g.transform.lossyScale.x);
                if (g._ribbon != null)
                {
                    g._ribbon.transform.localPosition = new Vector3(0f, RibbonY, 0f);
                    g._ribbon.time = RibbonTime; g._ribbon.startWidth = RibbonW * sc; g._ribbon.endWidth = RibbonW * 0.35f * sc;
                }
                if (g._ribbon2 != null)
                {
                    g._ribbon2.transform.localPosition = new Vector3(0f, Ribbon2Y, 0f);
                    g._ribbon2.time = Ribbon2Time; g._ribbon2.startWidth = Ribbon2W * sc; g._ribbon2.endWidth = Ribbon2W * 0.25f * sc;
                }
                if (g._trail != null) g._trail.transform.localPosition = new Vector3(0f, TrailY, 0f);
                if (g._pixels != null) g._pixels.transform.localPosition = new Vector3(0f, PixelY, 0f);
                if (g._burst != null) g._burst.transform.localPosition = new Vector3(0f, PixelY, 0f);
            }
        }

        internal static void ClearSession()
        {
            try
            {
                if (_flashOn) ApplyMaskAndFlash("Glitch", null, false, ref _flashOn, ref _flashSaved, _flashOrig, FlashCols);
                if (_flashOnRad) ApplyMaskAndFlash("GlitchRadiant", null, false, ref _flashOnRad, ref _flashSavedRad, _flashOrigRad, FlashColsRad);
            }
            catch { }
            _flashOn = false;
            _flashOnRad = false;
            _maskFrame = -1;
            _nextMask = 0f;
            _nextStrip = 0f;
            _burstUntil = 0f;
            _nextBurst = 0f;
            _wasBurst = false;
            _faces = null;
            var deadKeys = new List<(IntPtr, bool)>();
            foreach (var kv in Disguises)
            {
                var app = kv.Value.App;
                if (!U.Alive(app) || !MaterialsOk(app) || !FaceOk(app._face))
                    deadKeys.Add(kv.Key);
            }
            foreach (var k in deadKeys)
            {
                if (Disguises.TryGetValue(k, out var dead))
                {
                    DisguisePtrs.Remove(dead.Ptr);
                    if (U.Alive(dead.App))
                    {
                        try { Object.Destroy(dead.App); } catch { }
                    }
                }
                Disguises.Remove(k);
            }
            All.Clear();
        }

        public static void ReapplyAll()
        {
            foreach (var g in All.ToArray())
            {
                if (!U.Alive(g) || !U.Alive(g._app)) continue;
                if (!g.gameObject.activeInHierarchy)
                {
                    g._needsReapplyOnEnable = true;
                    continue;
                }
                if (!g._disguised) g._own = g._app.Appearance;
                if (U.Alive(g._own) && !g._disguised) g.Apply(g._own);
            }
        }

        public static void RevertAllForSave()
        {
            var seen = new HashSet<IntPtr>();
            var targets = new List<GlitchSlime>();
            for (int i = All.Count - 1; i >= 0; i--)
            {
                if (!U.Alive(All[i])) { All.RemoveAt(i); continue; }
                if (seen.Add(All[i].Pointer)) targets.Add(All[i]);
            }
            try
            {
                // Also scan inactive/hibernated Glitch slimes so none can leak GlitchDisguise_* into PullActors
                foreach (var g in Object.FindObjectsOfType<GlitchSlime>(true))
                    if (U.Alive(g) && seen.Add(g.Pointer)) targets.Add(g);
            }
            catch { }
            foreach (var g in targets)
            {
                if (!U.Alive(g)) continue;
                bool showingDisguise = g._disguised
                    || (U.Alive(g._app) && U.Alive(g._app.Appearance) && DisguisePtrs.Contains(g._app.Appearance.Pointer));
                if (!showingDisguise) continue;
                g._disguised = false;
                g._flickerEnd = 0f;
                g._nextDisguise = Time.time + U.Rand(8f, 20f);
                var own = g.ResolveOwnAppearance();
                if (!U.Alive(g._app) || !U.Alive(own)) continue;
                if (g.gameObject.activeInHierarchy)
                    g.Apply(own, skipPhysics: true);
                else
                {
                    try { g._app.Appearance = own; } catch { }
                    g._needsReapplyOnEnable = true;
                }
            }
        }

        void Update()
        {
            if (_needsReapplyOnEnable)
            {
                _needsReapplyOnEnable = false;
                var own = ResolveOwnAppearance();
                if (U.Alive(own) && U.Alive(_app)) Apply(own);
            }
            if (_swRefreshFrames > 0)
            {
                _swRefreshFrames--;
                Behaviours.RefreshSquashWobble(gameObject, false);
            }
            try { AnimateMask(); } catch { }
            if (_app != null && _app.Appearance != null && !DisguisePtrs.Contains(_app.Appearance.Pointer) && (_own == null || _app.Appearance.Pointer != _own.Pointer))
            {
                _own = _app.Appearance;
                _disguised = false;
            }
            if (_own == null && _app != null && !_disguised)
            {
                _own = _app.Appearance;
                if (_own == null)
                {
                    var spec = SlimeFactory.Spec("Glitch");
                    var def = spec != null ? spec.Def : null;
                    if (def != null && def.AppearancesDefault != null && def.AppearancesDefault.Length > 0)
                        _own = def.AppearancesDefault[0];
                }
            }
            if (_app == null || _own == null) return;
            bool rad = IsRadiant;
            if (rad != _lastRadiant) { _lastRadiant = rad; SyncTrailPalette(rad); }
            float now = Time.time;
            bool held = _vac != null && _vac.IsHeld();
            bool calm = now < _calmUntil || (_calm != null && _calm.IsCalmed());
            bool show = !held && !_disguised && Time.frameCount > _blinkFrame + 1;   // no streak across a blink
            Gfx.SetEmitting(_pixels, show);
            Gfx.SetEmitting(_trail, show);
            Gfx.SetEmitting(_ribbon, show);
            Gfx.SetEmitting(_ribbon2, show);
            if (_ribbon != null) AnimateStrip();
            bool burst = Bursting;
            if (!calm && burst && !_inBurst && !held && !_disguised && _pixels != null) _pixels.Emit(U.Rng.Next(3, 8));
            _inBurst = burst;
            if (held)
            {
                _rubberAt = -1f;
                _wasHeld = true;
                _fleeUntil = 0f;
                if (_disguised) Reveal(true);
                if (!_vacUnlocked) _vacUnlocked = Behaviours.TryUnlockPediaOnVacHold(gameObject, _vac, IsRadiant);
                _heldTime += Time.deltaTime;
                // falling apart in the vacuum: constant tearing and a pixel spray until it is debugged
                TriggerBurst(0.1f);
                if (now > _nextHeldFx) { _nextHeldFx = now + 0.07f; if (_burst != null) _burst.Emit(2); }
                if (_heldTime > 1.2f && !_debugged && CoopCompat.IsHeldByLocalVac(_vac)) Debug();
                return;
            }
            _vacUnlocked = false;
            _heldTime = 0f;
            // caught (its disguise blown) and thrown or let go: it panics and runs off as soon as it lands
            bool launched = false;
            try { launched = _vac != null && _vac.IsLaunched(); } catch { }
            bool thrown = launched && !_wasLaunched;
            _wasLaunched = launched;
            if ((_wasHeld || thrown) && Cfg.GlitchFlees.Value && _fleePendingAt < 0f) _fleePendingAt = now;
            _wasHeld = false;
            if (!_spawnGrounded && _rb != null && !_rb.isKinematic)
            {
                _spawnGrounded = true;
                EnsureGroundedOnSlope(Mathf.Max(0.3f, transform.lossyScale.x));
            }
            if (_fleePendingAt >= 0f && now - _fleePendingAt > 0.25f && _rb != null && !_rb.isKinematic && U.Grounded(transform, Mathf.Max(0.3f, transform.lossyScale.x)))
                StartFlee();
            if (now < _fleeUntil) { Flee(now); return; }
            if (_rubberAt > 0f && now > _rubberAt)   // lag: snaps back to where it blinked from
            {
                _rubberAt = -1f;
                if (!_disguised && !launched && _rb != null && !_rb.isKinematic && (!CoopCompat.IsCoopActive || CoopCompat.IsLocallySimulated(_rb)))
                    Jump(_rubberPos, false, false);
            }
            if (!Cfg.GlitchDisguise.Value || DevNoDisguise) { if (_disguised) Reveal(false); }
            else if (calm) { if (_disguised) Reveal(true); }
            else if (!_disguised) { if (now > _nextDisguise) Disguise(); }
            else UpdateDisguise(now);
            if (_disguised || calm) return;
            // jittery with the rancher close by: extra little bursts
            float dp = CoopCompat.DistToNearestPlayer(transform.position + Vector3.up * 0.5f);
            if (dp < 5f && now > _nextJitter)
            {
                _nextJitter = now + U.Rand(0.8f, 2.2f);
                TriggerBurst(U.Rand(0.08f, 0.16f));
                if (_pixels != null) _pixels.Emit(U.Rng.Next(2, 5));
            }
            if (now > _nextBlink && dp < 60f) Blink(false);
        }

        void UpdateDisguise(float now)
        {
            if (_disguise == null || !MaterialsOk(_disguise)) { Reveal(false); return; }
            if (_flickerEnd > 0f)
            {
                if (now > _flickerEnd) { _flickerEnd = 0f; Apply(_disguise); }
            }
            else if (now > _nextFlicker)
            {
                // the true form shows through now and then - much more often with the rancher close by
                bool near = CoopCompat.DistToNearestPlayer(transform.position + Vector3.up * 0.5f) < 5f;
                _nextFlicker = now + (near ? U.Rand(0.8f, 2.5f) : U.Rand(3f, 9f));
                _flickerEnd = now + (near ? U.Rand(0.12f, 0.25f) : 0.12f);
                Apply(_own);
                if (_burst != null) _burst.Emit(near ? 6 : 3);
                TriggerBurst(_flickerEnd - now);
            }
            if (now > _disguiseUntil) Reveal(false);
        }

        void Apply(SlimeAppearance a, bool skipPhysics = false)
        {
            if (a == null || _app == null) return;
            try { _app.Appearance = a; _app.ApplyAppearance(); }
            catch (Exception e) { ClassicSlimesMod.Log.Warning("Glitch apply: " + e.Message); }
            _swRefreshFrames = 2;
            Behaviours.RefreshSquashWobble(gameObject, true);
            if (!skipPhysics && (_vac == null || (!_vac.IsHeld() && !_vac.IsLaunched())))
                EnsureGroundedOnSlope(Mathf.Max(0.3f, transform.lossyScale.x));
        }

        /// <summary>Keeps disguised/settled Glitch slimes cleanly above sloped custom MeshCollider terrain without clipping.</summary>
        void EnsureGroundedOnSlope(float s)
        {
            if (_rb == null || _rb.isKinematic) return;
            var pos = transform.position;
            if (!Physics.Raycast(pos + Vector3.up * (1.2f * s), Vector3.down, out var hit, 2.6f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
                return;
            if (hit.normal.y < 0.55f || QuicksilverGlideHelpers.IsUnderwater(hit.point, 2.0f, 1.35f)) return;
            float slopeComp = Mathf.Clamp((1f - hit.normal.y) * 0.35f * s, 0f, 0.22f * s);
            float minCenterY = hit.point.y + 0.50f * s + slopeComp;
            if (pos.y < minCenterY - 0.04f * s)
            {
                pos.y = minCenterY + 0.03f * s;
                _rb.position = pos;
                transform.position = pos;
                var v = _rb.linearVelocity;
                if (v.y < 0f) { v.y = 0f; _rb.linearVelocity = v; }
            }
        }

        public void ForceDisguise() => Disguise();

        void Disguise()
        {
            _nextDisguise = Time.time + U.Rand(6f, 15f);
            var target = PickTarget();
            if (target == null) return;
            _disguise = target;
            _disguised = true;
            _rubberAt = -1f;
            _disguiseUntil = Time.time + U.Rand(25f, 60f);
            _nextFlicker = Time.time + U.Rand(2f, 6f);
            Fx.Play("FX Despawn", transform.position + Vector3.up * 0.5f, 0.6f);
            Snd.Play(Snd.GlitchSplit, transform.position);
            if (_burst != null) _burst.Emit(14);
            Apply(_disguise);
        }

        public void Reveal(bool fx)
        {
            _disguised = false;
            _flickerEnd = 0f;
            _nextDisguise = Time.time + U.Rand(8f, 20f);
            if (fx)
            {
                Fx.Play("FX Despawn", transform.position + Vector3.up * 0.5f, 0.6f);
                Snd.Play(Snd.GlitchSplit, transform.position);
                if (_burst != null) _burst.Emit(12);
                TriggerBurst(0.3f);
            }
            Apply(ResolveOwnAppearance());
        }

        /// <summary>Panic: hops away from the rancher every half second, now and then blinks a few metres further away.</summary>
        public void StartFlee()
        {
            float now = Time.time;
            _fleePendingAt = -1f;
            _fleeUntil = now + FleeTime;
            _nextFleeHop = now + 0.05f;
            _nextFleeBlink = now + U.Rand(0.8f, 1.6f);
            _rubberAt = -1f;
            _nextDisguise = Mathf.Max(_nextDisguise, _fleeUntil + U.Rand(4f, 10f));
            _nextBlink = Mathf.Max(_nextBlink, _fleeUntil + U.Rand(4f, 10f));
            if (_disguised) Reveal(false);
            if (Cfg.Diagnostics.Value) { var pl = U.Player; ClassicSlimesMod.Log.Msg($"Glitch flee {name}: player {(pl != null ? Vector3.Distance(pl.transform.position, transform.position).ToString("0.0") : "-")} m"); }
            Snd.Play(Snd.GlitchSplit, transform.position);
            if (_burst != null) _burst.Emit(12);
            TriggerBurst(0.3f);
        }

        static readonly float[] GlitchFleeAngles = { 0f, 42f, -42f, 82f, -82f, 125f, -125f };

        static bool IsSafeFleeDir(Vector3 pos, Vector3 dir, float s)
        {
            if (Physics.Raycast(pos + Vector3.up * (0.45f * s), dir, out var wallHit, 2.4f * s, U.GroundMask, QueryTriggerInteraction.Ignore)
                && wallHit.normal.y < 0.68f)
                return false;
            var aheadOrigin = pos + dir * (2.2f * s) + Vector3.up * (2.4f * s);
            if (!Physics.Raycast(aheadOrigin, Vector3.down, out var gHit, 5.5f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
                return false;
            if (gHit.normal.y < 0.58f || QuicksilverGlideHelpers.IsUnderwater(gHit.point, 2.4f, 1.65f))
                return false;
            return true;
        }

        void Flee(float now)
        {
            if (_rb == null || _rb.isKinematic || (CoopCompat.IsCoopActive && !CoopCompat.IsLocallySimulated(_rb))) return;
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            var pos = transform.position;
            var pl = CoopCompat.NearestPlayer(pos, out var nearPlPos, out _);
            var away = pl != null ? pos - nearPlPos : Vector3.forward;
            away.y = 0f;
            float dist = away.magnitude;
            if (pl != null && dist > 32f && now > _fleeUntil - FleeTime + 1.5f) { _fleeUntil = now; return; }   // got away
            away = dist > 0.01f ? away / dist : Vector3.forward;
            if (!Physics.Raycast(pos + Vector3.up * (0.45f * s), Vector3.down, out var gndHit, 1.35f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
                return;
            if (now > _nextFleeBlink)
            {
                _nextFleeBlink = now + U.Rand(1.2f, 2.2f);
                var lift = Vector3.up * (0.5f * s);
                if (U.GroundPointToward(pos, away, 4.5f * s, 8f * s, 40f, out var to)
                    && !QuicksilverGlideHelpers.IsUnderwater(to, 2.4f, 1.75f)
                    && !Physics.Linecast(pos + lift, to + lift, U.GroundMask, QueryTriggerInteraction.Ignore))
                {
                    Jump(to, true);
                    return;
                }
            }
            if (now < _nextFleeHop) return;
            _nextFleeHop = now + U.Rand(0.14f, 0.24f);
            var baseDir = Quaternion.Euler(0f, U.Rand(-30f, 30f), 0f) * away;
            var dir = baseDir;
            bool picked = false;
            for (int i = 0; i < GlitchFleeAngles.Length; i++)
            {
                var cand = Quaternion.Euler(0f, GlitchFleeAngles[i], 0f) * baseDir;
                if (IsSafeFleeDir(pos, cand, s)) { dir = cand; picked = true; break; }
            }
            if (!picked) dir = Quaternion.Euler(0f, U.Rng.NextDouble() < 0.5 ? -80f : 80f, 0f) * baseDir;

            var gndNrm = gndHit.normal.y >= 0.60f ? gndHit.normal : Vector3.up;
            var slopeDir = Vector3.ProjectOnPlane(dir, gndNrm);
            slopeDir = slopeDir.sqrMagnitude > 1e-4f ? slopeDir.normalized : dir;
            // Project flee hop cleanly along uphill slopes so it clears terrain without clipping into hillsides
            float hopVy = Mathf.Clamp(Mathf.Max(0f, slopeDir.y) * FleeHop + FleeLift, FleeLift, FleeLift + 2.4f);
            _rb.linearVelocity = new Vector3(slopeDir.x * FleeHop, hopVy, slopeDir.z * FleeHop);
            _rb.MoveRotation(QuicksilverGlideHelpers.SafeLookRotation(dir, Vector3.up, _rb.rotation));
            if (_pixels != null) _pixels.Emit(U.Rng.Next(2, 5));
            if (U.Rng.NextDouble() < 0.4) TriggerBurst(U.Rand(0.06f, 0.14f));
        }

        /// <summary>Water stabilises it: reveals a disguise, then no disguises or blinks for a while.</summary>
        public void OnWater()
        {
            float now = Time.time;
            _calmUntil = now + 10f;
            _fleeUntil = 0f;
            _fleePendingAt = -1f;
            _rubberAt = -1f;
            _nextDisguise = Mathf.Max(_nextDisguise, _calmUntil);
            if (_disguised) { Reveal(true); return; }
            if (now < _nextWaterFx) return;
            _nextWaterFx = now + 0.5f;
            if (_pixels != null) _pixels.Emit(6);
            TriggerBurst(0.2f);
        }

        /// <summary>Teleport glitch: vanishes in a pixel burst and pops up a few metres away; sometimes it lags back.</summary>
        public void Blink(bool dev)
        {
            float now = Time.time;
            _nextBlink = now + U.Rand(10f, 25f);
            if (_rb == null || (_rb.isKinematic && !dev) || (_vac != null && _vac.IsHeld())) return;
            if (!dev && CoopCompat.IsCoopActive && !CoopCompat.IsLocallySimulated(_rb)) return;
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            if (!dev && !U.Grounded(transform, s)) return;
            var from = transform.position;
            var lift = Vector3.up * (0.5f * s);
            for (int i = 0; i < 4; i++)
            {
                if (!U.GroundPoint(from, 2f * s, 5f * s, out var to)) continue;
                if (QuicksilverGlideHelpers.IsUnderwater(to, 2.4f, 1.75f)) continue;
                if (Physics.Linecast(from + lift, to + lift, U.GroundMask, QueryTriggerInteraction.Ignore)) continue;
                Jump(to, true);
                if (U.Rng.NextDouble() < 0.3) { _rubberPos = from; _rubberAt = now + U.Rand(0.3f, 0.45f); }
                return;
            }
        }

        void Jump(Vector3 to, bool big, bool isGroundPoint = true)
        {
            if (!QuicksilverGlideHelpers.IsFinite(to)) return;
            float s = Mathf.Max(0.3f, transform.lossyScale.x);
            var from = transform.position;
            // Re-sample exact MeshCollider surface at destination so both blink targets and rubber-band returns stay grounded without clipping or floating
            float probeUp = isGroundPoint ? 1.5f * s : 1.0f * s;
            float slopeComp = 0.06f;
            if (Physics.Raycast(to + Vector3.up * probeUp, Vector3.down, out var gh, 3.6f * s, U.GroundMask, QueryTriggerInteraction.Ignore))
            {
                if (QuicksilverGlideHelpers.IsUnderwater(gh.point, 2.4f, 1.65f)) return;
                slopeComp = 0.06f + Mathf.Clamp((1f - gh.normal.y) * 0.32f * s, 0f, 0.22f * s);
                to = gh.point + Vector3.up * (0.5f * s + slopeComp);
            }
            else
            {
                if (QuicksilverGlideHelpers.IsUnderwater(to, 2.4f, 1.65f)) return;
                if (isGroundPoint) to += Vector3.up * (0.5f * s + 0.06f);
            }
            if (_burst != null) _burst.Emit(big ? 16 : 9);
            Fx.Play("FX Despawn", from + Vector3.up * (0.5f * s), big ? 0.45f : 0.3f);
            Snd.Play(Snd.GlitchSplit, from);
            Gfx.SetEmitting(_trail, false);
            Gfx.SetEmitting(_ribbon, false);
            Gfx.SetEmitting(_ribbon2, false);
            if (_rb != null) { _rb.position = to; if (!_rb.isKinematic) _rb.linearVelocity = Vector3.zero; }
            transform.position = to;
            _blinkFrame = Time.frameCount;
            if (_burst != null) _burst.Emit(big ? 10 : 6);
            TriggerBurst(big ? 0.3f : 0.18f);
        }

        void Debug()
        {
            if (_debugged) return;
            _debugged = true;
            if (_disguised) Reveal(false);
            bool rad = IsRadiant;
            if (!_vacUnlocked) _vacUnlocked = Behaviours.TryUnlockPediaOnVacHold(gameObject, _vac, rad, requireHeld: false);
            var p = transform.position + Vector3.up * 0.5f;
            if (rad)
            {
                var bigFx = Fx.Play("fxNewbuckExplosion_Large", p);
                if (bigFx == null) bigFx = Fx.Play("fxNewbuckExplosion_Med", p);
                if (bigFx == null) bigFx = Fx.Play("fxNewbuckExplosion_small", p);
                if (bigFx == null) Fx.Play("fxNewbuckExplosion_small", p, 1.5f);
            }
            else Fx.Play("fxNewbuckExplosion_small", p);
            Fx.Play("FX Despawn", p);
            Snd.Play(Snd.GlitchSplit, p);
            if (_ribbon != null) { _ribbon.emitting = false; _ribbon.Clear(); }
            if (_ribbon2 != null) { _ribbon2.emitting = false; _ribbon2.Clear(); }
            if (_burst != null)   // the last pixels stay behind
            {
                try { _burst.Emit(30); _burst.transform.SetParent(null, true); Destroy(_burst.gameObject, 1.5f); } catch { }
                _burst = null;
            }
            try
            {
                int reward = Cfg.GlitchDebugReward.Value * (rad ? 4 : 1);
                var sc = SceneContext.Instance;
                if (reward > 0 && sc != null && sc.PlayerState != null)
                    sc.PlayerState.AddCurrency(CurrencyDefinitionExtensions.GetDefaultCurrencyIfNull(null), reward, true, null);
            }
            catch (Exception e) { ClassicSlimesMod.Log.Warning("Glitch reward: " + e.Message); }
            if (_vac != null && _vac.IsHeld())
            {
                try
                {
                    var pl = U.Player;
                    var vi = U.Alive(pl) ? pl.GetComponentInChildren<Il2CppMonomiPark.SlimeRancher.Player.PlayerItems.VacuumItem>(true) : null;
                    if (U.Alive(vi) && U.Alive(vi._held) && vi._held.Pointer == gameObject.Pointer)
                        vi.ClearHeld();
                    else
                        _vac.Release();
                }
                catch { }
            }
            bool localDestroy = !CoopCompat.IsCoopClient || CoopCompat.IsLocallySimulated(_rb);
            if (localDestroy)
            {
                try
                {
                    foreach (var sw in GetComponentsInChildren<SquashWobbleViaShader>(true))
                    {
                        if (sw == null) continue;
                        try { sw.ClearGlobalArrayIndex(); sw.enabled = false; } catch { }
                    }
                }
                catch { }
            }
            try { CoopCompat.DestroySharedActor(gameObject, "ClassicSlimes.GlitchDebugged", false); }
            catch
            {
                try { Destroyer.DestroyActor(gameObject, "ClassicSlimes.GlitchDebugged", true); }
                catch { Destroy(gameObject); }
            }
        }

        static bool MaterialsOk(SlimeAppearance a)
        {
            if (a == null) return false;
            try
            {
                var structs = a._structures;
                if (structs == null || structs.Length == 0) return false;
                bool hasBody = false;
                foreach (var st in structs)
                {
                    if (st == null || st.Element == null) continue;
                    if (st.Element.Type == SlimeAppearanceElement.ElementType.FACE) continue;
                    var mats = st.DefaultMaterials;
                    if (mats == null || mats.Length == 0)
                    {
                        if (st.Element.Type == SlimeAppearanceElement.ElementType.BODY) return false;
                        continue;
                    }
                    foreach (var m in mats)
                    {
                        if (!Fx.HealthyMaterial(m)) return false;
                        if (m.name == "QuantumHoloBody") return false;
                    }
                    if (st.Element.Type == SlimeAppearanceElement.ElementType.BODY) hasBody = true;
                }
                return hasBody;
            }
            catch { return false; }
        }

        static bool FaceOk(SlimeFace f)
        {
            if (f == null) return false;
            try
            {
                string fn = f.name ?? "";
                if (fn.IndexOf("Tarr", StringComparison.OrdinalIgnoreCase) >= 0
                    || fn.IndexOf("Gordo", StringComparison.OrdinalIgnoreCase) >= 0
                    || fn.IndexOf("Glitch", StringComparison.OrdinalIgnoreCase) >= 0
                    || fn.IndexOf("Quicksilver", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                var exprs = Faces.Read(f);
                if (exprs == null || exprs.Count == 0) return false;
                bool hasHappyEye = false;
                foreach (var (ex, e, m) in exprs)
                {
                    if (e != null && !Fx.HealthyMaterial(e)) return false;
                    if (m != null)
                    {
                        if (!Fx.HealthyMaterial(m)) return false;
                        if ((m.name ?? "").EndsWith("_None", StringComparison.Ordinal)) return false;
                    }
                    if (ex == SlimeFace.SlimeExpression.HAPPY && e != null) hasHappyEye = true;
                }
                return hasHappyEye;
            }
            catch { return false; }
        }

        bool BonesOk(SlimeAppearance a)
        {
            try
            {
                var lookup = _app._boneLookup;
                foreach (var st in a._structures)
                {
                    if (st == null || st.Element == null || st.Element.Prefabs == null) continue;
                    foreach (var o in st.Element.Prefabs)
                    {
                        if (o == null) continue;
                        if (o.RootBone != SlimeAppearance.SlimeBone.NONE && !lookup.ContainsKey(o.RootBone)) return false;
                        if (o.ParentBone != SlimeAppearance.SlimeBone.NONE && !lookup.ContainsKey(o.ParentBone)) return false;
                        if (o.AttachedBones != null) foreach (var b in o.AttachedBones) if (!lookup.ContainsKey(b)) return false;
                    }
                }
                return true;
            }
            catch { return false; }
        }

        SlimeAppearance PickTarget()
        {
            bool rad = IsRadiant;
            var candidates = new List<SlimeAppearance>();
            var seenPtrs = new HashSet<IntPtr>();
            foreach (var c in Physics.OverlapSphere(transform.position, 25f, U.SlimeMask, QueryTriggerInteraction.Ignore))
            {
                var rb = c != null ? c.attachedRigidbody : null;
                if (rb == null || rb.gameObject == gameObject || rb.GetComponent<GlitchSlime>() != null) continue;
                var ap = rb.GetComponent<SlimeAppearanceApplicator>();
                var sd = ap != null ? ap.SlimeDefinition : null;
                var a = ap != null ? ap.Appearance : null;
                if (a == null || DisguisePtrs.Contains(a.Pointer)) continue;
                // Skip largos & Tarrs so Glitch never wears oversized/broken hybrid structures
                if (sd != null && (sd.IsLargo || (sd.name ?? "").IndexOf("Tarr", StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (rad && !RadiantLooks.IsRadiantAppearance(a) && sd != null)
                {
                    var rbApp = sd.RadiantBase;
                    if (rbApp == null) rbApp = sd.RadiantLargo0;
                    if (rbApp != null && MaterialsOk(rbApp)) a = rbApp;
                }
                else if (!rad && RadiantLooks.IsRadiantAppearance(a) && sd != null && sd.AppearancesDefault != null && sd.AppearancesDefault.Length > 0)
                    a = sd.AppearancesDefault[0];
                if (a != null && seenPtrs.Add(a.Pointer)) candidates.Add(a);
            }
            if (candidates.Count == 0)
            {
                foreach (var n in new[] { "Pink", "Tabby", "Phosphor", "Rock", "Cotton", "Honey", "Boom", "Crystal", "Batty", "Angler", "Ringtail", "Hunter" })
                {
                    try
                    {
                        var d = CottonLibrary.Library.GetSlime(n);
                        if (d == null) continue;
                        var defApp = d.AppearancesDefault != null && d.AppearancesDefault.Length > 0 ? d.AppearancesDefault[0] : null;
                        var app = rad ? (d.RadiantBase != null && MaterialsOk(d.RadiantBase) ? d.RadiantBase : defApp) : defApp;
                        if (app != null && seenPtrs.Add(app.Pointer)) candidates.Add(app);
                    }
                    catch { }
                }
            }
            for (int tries = 0; tries < 8 && candidates.Count > 0; tries++)
            {
                var a = candidates[U.Rng.Next(candidates.Count)];
                if (!BonesOk(a) || !MaterialsOk(a)) { candidates.Remove(a); continue; }
                var dis = DisguiseOf(a, rad);
                if (dis != null && MaterialsOk(dis)) return dis;
                candidates.Remove(a);
            }
            return null;
        }

        static SlimeAppearance DisguiseOf(SlimeAppearance a, bool radiant)
        {
            if (Disguises.TryGetValue((a.Pointer, radiant), out var entry))
            {
                var existing = entry.App;
                if (U.Alive(existing) && MaterialsOk(existing) && (existing._face == null || FaceOk(existing._face)))
                    return existing;
                DisguisePtrs.Remove(entry.Ptr);
                if (U.Alive(existing)) { try { Object.Destroy(existing); } catch { } }
                Disguises.Remove((a.Pointer, radiant));
            }
            var d = Object.Instantiate(a);
            d.name = (radiant ? "GlitchRadDisguise_" : "GlitchDisguise_") + a.name;
            d.hideFlags = HideFlags.DontUnloadUnusedAsset;
            if (!radiant) d._appearType = SlimeAppearance.AppearanceType.DEFAULT;
            var face = WrongFace(a._face);
            if (face != null) d._face = face;
            else if (!FaceOk(d._face)) { Object.Destroy(d); return null; }
            Disguises[(a.Pointer, radiant)] = (d, d.Pointer);
            DisguisePtrs.Add(d.Pointer);
            return d;
        }

        static SlimeFace WrongFace(SlimeFace actual)
        {
            if (_faces == null || _faces.Count == 0)
            {
                _faces = new List<SlimeFace>();
                var seen = new HashSet<IntPtr>();
                foreach (var f in Resources.FindObjectsOfTypeAll<SlimeFace>())
                    if (f != null && seen.Add(f.Pointer) && FaceOk(f)) _faces.Add(f);
            }
            IntPtr actPtr = actual != null ? actual.Pointer : IntPtr.Zero;
            var options = new List<SlimeFace>();
            for (int i = _faces.Count - 1; i >= 0; i--)
            {
                var f = _faces[i];
                if (f == null || !FaceOk(f)) { _faces.RemoveAt(i); continue; }
                if (f.Pointer != actPtr) options.Add(f);
            }
            return options.Count > 0 ? options[U.Rng.Next(options.Count)] : null;
        }
    }
}
