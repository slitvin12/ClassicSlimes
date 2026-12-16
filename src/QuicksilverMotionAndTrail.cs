using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// Direct zero-allocation accessor for ClassicIsland's 1,050 m Quicksilver Canyon Circuit flow API.
    /// </summary>
    internal static class QuicksilverTrackBridge
    {
        public static bool TryGetFlow(Vector3 worldPos, float maxDist, out Vector3 centerPoint, out Vector3 tangent, out float trackWidth)
        {
            trackWidth = Mathf.Max(4f, ClassicIsland.QuicksilverTrackWidth);
            if (!QuicksilverGlideHelpers.IsFinite(worldPos)
                || !ClassicIsland.TryGetNearestTrackFlow(worldPos, out centerPoint, out tangent, maxDist)
                || !QuicksilverGlideHelpers.IsFinite(centerPoint)
                || !QuicksilverGlideHelpers.IsFinite(tangent))
            {
                centerPoint = worldPos;
                tangent = Vector3.forward;
                return false;
            }
            tangent.y = 0f;
            if (tangent.sqrMagnitude < 1e-4f)
            {
                tangent = Vector3.forward;
                return false;
            }
            tangent.Normalize();
            return true;
        }
    }

    /// <summary>
    /// Smooth 60-144 FPS dynamic banking (roll into turns), speed/acceleration pitch forward lean,
    /// and subtle aerodynamic speed-streamlining applied on the Quicksilver's visual Appearance root
    /// (pivoted at the ground contact patch, zero drift, full clean restore on Disable/Vacpack).
    /// </summary>
    internal sealed class QuicksilverPostureRig
    {
        Transform _root, _vis;
        Vector3 _restPos, _restScale, _wrotePos, _wroteScale;
        Quaternion _restRot, _wroteRot;
        bool _ready, _applied, _tried;
        float _born;

        public float RollDeg { get; private set; }
        public float PitchDeg { get; private set; }
        public bool HasVisualRoot => _ready && _vis != null;

        public void OnEnable()
        {
            _born = Time.time;
        }

        public void Init(Transform root)
        {
            _root = root;
            _ready = false;
            _applied = false;
            _tried = false;
            _born = Time.time;
        }

        void TryBind()
        {
            if (_ready || _root == null) return;
            if (!_tried && Time.time - _born < 0.15f) return;
            _tried = true;

            Transform vis = _root.Find("Appearance");
            if (vis == null)
            {
                var smr = _root.GetComponentInChildren<SkinnedMeshRenderer>(true);
                if (smr != null) vis = JellyRig.VisRoot(_root, smr);
            }
            if (vis == null) return;

            _vis = vis;
            _restPos = _wrotePos = vis.localPosition;
            _restRot = _wroteRot = vis.localRotation;
            _restScale = _wroteScale = vis.localScale;
            _ready = true;
        }

        public void Tick(float dt, bool active, float yawRateDegPerSec, float horizSpeed, float forwardAccel)
        {
            if (!float.IsFinite(dt) || dt <= 0f) return;
            dt = Mathf.Min(dt, 0.1f);
            if (!float.IsFinite(yawRateDegPerSec)) yawRateDegPerSec = 0f;
            if (!float.IsFinite(horizSpeed)) horizSpeed = 0f;
            if (!float.IsFinite(forwardAccel)) forwardAccel = 0f;
            if (!float.IsFinite(RollDeg)) RollDeg = 0f;
            if (!float.IsFinite(PitchDeg)) PitchDeg = 0f;
            if (_ready && _vis == null) { _ready = false; _applied = false; _tried = false; }
            if (!_ready) TryBind();

            float targetRoll = 0f;
            float targetPitch = 0f;
            float targetSpeed01 = 0f;

            if (active)
            {
                // Left-handed Unity: +yaw = turning RIGHT; leaning RIGHT into the turn = negative Z roll.
                float speedFactor = Mathf.Lerp(0.05f, 0.24f, Mathf.InverseLerp(2.0f, 16.0f, horizSpeed));
                targetRoll = Mathf.Clamp(-yawRateDegPerSec * speedFactor, -28f, 28f);

                // Aerodynamic forward lean (+X pitch tips the top/crest forward into the wind)
                float cruisePitch = Mathf.Lerp(0f, 8.8f, Mathf.InverseLerp(3.0f, 18.0f, horizSpeed));
                float accelPitch = Mathf.Clamp(forwardAccel * 0.42f, -3.5f, 4.2f);
                targetPitch = Mathf.Clamp(cruisePitch + accelPitch, -3.5f, 12.0f);
                targetSpeed01 = Mathf.InverseLerp(6.0f, 20.0f, horizSpeed);
            }

            float kRoll = 1f - Mathf.Exp(-dt * (active ? 11.5f : 14f));
            float kPitch = 1f - Mathf.Exp(-dt * (active ? 9.5f : 12f));
            RollDeg = Mathf.Lerp(RollDeg, targetRoll, kRoll);
            PitchDeg = Mathf.Lerp(PitchDeg, targetPitch, kPitch);

            if (!_ready || _vis == null) return;

            if (!active && Mathf.Abs(RollDeg) < 0.08f && Mathf.Abs(PitchDeg) < 0.08f)
            {
                if (_applied) RestoreVisualOnly();
                return;
            }

            // Detect if SR2's appearance system replaced or adjusted the rest transform
            if (_applied)
            {
                if ((_vis.localPosition - _wrotePos).sqrMagnitude > 1e-5f) _restPos = _vis.localPosition;
                if (Quaternion.Angle(_vis.localRotation, _wroteRot) > 0.15f) _restRot = _vis.localRotation;
                if ((_vis.localScale - _wroteScale).sqrMagnitude > 1e-5f) _restScale = _vis.localScale;
            }
            else
            {
                _restPos = _vis.localPosition;
                _restRot = _vis.localRotation;
                _restScale = _vis.localScale;
            }

            // Pivot right at Appearance origin (the bottom contact patch of the slime), so it stays planted while leaning
            var leanRot = Quaternion.Euler(PitchDeg, 0f, RollDeg);
            // Subtle liquid-mercury streamline at high speeds (volume-preserving slight crouch & elongation)
            float sy = 1f - 0.065f * targetSpeed01;
            float sz = 1f + 0.085f * targetSpeed01;
            float sx = 1f / Mathf.Sqrt(Mathf.Max(0.5f, sy * sz));

            _vis.localPosition = _restPos;
            _vis.localRotation = leanRot * _restRot;
            _vis.localScale = new Vector3(_restScale.x * sx, _restScale.y * sy, _restScale.z * sz);
            _wrotePos = _vis.localPosition;
            _wroteRot = _vis.localRotation;
            _wroteScale = _vis.localScale;
            _applied = true;
        }

        void RestoreVisualOnly()
        {
            if (!_applied || _vis == null) { _applied = false; return; }
            try
            {
                _vis.localPosition = _restPos;
                _vis.localRotation = _restRot;
                _vis.localScale = _restScale;
            }
            catch { }
            _applied = false;
        }

        public void Restore()
        {
            RollDeg = 0f;
            PitchDeg = 0f;
            RestoreVisualOnly();
        }
    }

    /// <summary>
    /// 2-layer SR1-inspired HDRP Mercury-Lightning Slipstream VFX for Quicksilver slimes:
    /// 1) Primary Liquid-Silver / Electric-Cyan Ribbon (alpha-blended HDRP unlit, tapered widthCurve,
    ///    multi-stop Gradient, high corner/cap fidelity) + Inner Electric-White Additive Plasma Core.
    /// 2) Secondary Electric Spark / Ion Wake (world-space fx_star4 rateOverDistance sparks ONLY at
    ///    sprint/charged speed + zero-GC banked ground-skim glints).
    /// Includes smooth deceleration fade-out (zero blunt stub cutoff) and strict single-frame
    /// vertical/rescue displacement guard (&gt; 2.5 m/frame) to guarantee zero sky-streaks!
    /// </summary>
    internal sealed class QuicksilverTrailRig
    {
        const float MaxFrameJump = 2.5f;
        const float MaxFrameJumpSqr = MaxFrameJump * MaxFrameJump; // clear ribbons whenever vertical or rescue jump > 2.5 m/frame

        static AnimationCurve _mainWidthCurve, _coreWidthCurve;
        static Gradient _gradCruise, _gradSprint, _gradCharged;
        static Gradient _gradRadCruise, _gradRadSprint, _gradRadCharged;
        static Gradient _gradCoreNormal, _gradCoreCharged, _gradCoreRad, _gradCoreRadCharged;
        static bool _curvesBuilt;

        Transform _owner;
        TrailRenderer _mainRibbon, _coreRibbon;
        ParticleSystem _ionWake;

        Vector3 _lastWorldPos;
        bool _hasLastPos;
        bool _ribbonOn;
        bool _coreOn;
        int _clearGraceFrames;
        int _appliedMainPreset = -1;
        int _appliedCorePreset = -1;
        bool _lastSparkRadiant;
        float _curMainTime = 0.22f;
        float _curCoreTime = 0.14f;
        float _curWidthMul = 0.05f;
        float _curCoreWidthMul = 0.02f;
        float _fadeEnvelope;
        float _coreFadeEnvelope;
        float _offElapsed;
        float _curSparkRate;
        float _nextBankGlintAt;

        public float CurrentTrailTime => _curMainTime;
        public float CurrentSparkRate => _curSparkRate;

        static void EnsureSharedAssets()
        {
            if (_curvesBuilt) return;
            _curvesBuilt = true;

            // Smooth aerodynamic slipstream taper: full body profile -> sleek whip-like point to 0.0
            _mainWidthCurve = MakeCurve(
                (0.00f, 1.00f),
                (0.10f, 0.94f),
                (0.32f, 0.64f),
                (0.62f, 0.26f),
                (0.84f, 0.07f),
                (1.00f, 0.00f));

            _coreWidthCurve = MakeCurve(
                (0.00f, 1.00f),
                (0.12f, 0.82f),
                (0.42f, 0.34f),
                (0.74f, 0.08f),
                (1.00f, 0.00f));

            // Normal Quicksilver: cool liquid-silver -> crisp electric cyan -> deep azure tail
            // Gentle 0.0 -> peak alpha entry at t=0..0.05 so the head melts cleanly out of the chrome body
            _gradCruise = MakeGradient(
                new[] { (0.00f, new Color(0.88f, 0.96f, 1.00f)), (0.28f, new Color(0.36f, 0.82f, 1.00f)), (0.68f, new Color(0.12f, 0.48f, 0.92f)), (1.00f, new Color(0.06f, 0.20f, 0.68f)) },
                new[] { (0.00f, 0.00f), (0.055f, 0.74f), (0.40f, 0.52f), (0.78f, 0.16f), (1.00f, 0.00f) });

            _gradSprint = MakeGradient(
                new[] { (0.00f, new Color(0.94f, 0.98f, 1.00f)), (0.24f, new Color(0.24f, 0.88f, 1.00f)), (0.62f, new Color(0.08f, 0.52f, 0.98f)), (1.00f, new Color(0.05f, 0.20f, 0.80f)) },
                new[] { (0.00f, 0.00f), (0.05f, 0.86f), (0.38f, 0.66f), (0.76f, 0.24f), (1.00f, 0.00f) });

            _gradCharged = MakeGradient(
                new[] { (0.00f, new Color(0.98f, 1.00f, 1.00f)), (0.22f, new Color(0.28f, 0.94f, 1.00f)), (0.58f, new Color(0.10f, 0.46f, 1.00f)), (1.00f, new Color(0.18f, 0.16f, 0.94f)) },
                new[] { (0.00f, 0.00f), (0.045f, 0.92f), (0.40f, 0.76f), (0.78f, 0.30f), (1.00f, 0.00f) });

            // Radiant Quicksilver: rose-pearl / prismatic-aqua -> solar-gold / violet when supercharged
            _gradRadCruise = MakeGradient(
                new[] { (0.00f, new Color(1.00f, 0.90f, 0.96f)), (0.32f, new Color(0.92f, 0.50f, 0.94f)), (0.70f, new Color(0.28f, 0.80f, 0.98f)), (1.00f, new Color(0.22f, 0.38f, 0.92f)) },
                new[] { (0.00f, 0.00f), (0.055f, 0.76f), (0.40f, 0.54f), (0.78f, 0.18f), (1.00f, 0.00f) });

            _gradRadSprint = MakeGradient(
                new[] { (0.00f, new Color(1.00f, 0.94f, 0.97f)), (0.28f, new Color(0.98f, 0.44f, 0.88f)), (0.66f, new Color(0.28f, 0.86f, 1.00f)), (1.00f, new Color(0.34f, 0.22f, 0.92f)) },
                new[] { (0.00f, 0.00f), (0.05f, 0.86f), (0.38f, 0.68f), (0.76f, 0.24f), (1.00f, 0.00f) });

            _gradRadCharged = MakeGradient(
                new[] { (0.00f, new Color(1.00f, 0.96f, 0.76f)), (0.26f, new Color(0.98f, 0.64f, 0.30f)), (0.62f, new Color(0.92f, 0.30f, 0.88f)), (1.00f, new Color(0.38f, 0.16f, 0.94f)) },
                new[] { (0.00f, 0.00f), (0.045f, 0.92f), (0.40f, 0.76f), (0.78f, 0.30f), (1.00f, 0.00f) });

            // Inner additive plasma core gradients (balanced for non-clipped HDRP glow day & night)
            _gradCoreNormal = MakeGradient(
                new[] { (0.00f, new Color(0.96f, 0.99f, 1.00f)), (0.35f, new Color(0.48f, 0.90f, 1.00f)), (1.00f, new Color(0.14f, 0.46f, 0.92f)) },
                new[] { (0.00f, 0.00f), (0.055f, 0.86f), (0.46f, 0.48f), (1.00f, 0.00f) });

            _gradCoreCharged = MakeGradient(
                new[] { (0.00f, new Color(1.00f, 1.00f, 1.00f)), (0.30f, new Color(0.46f, 0.96f, 1.00f)), (1.00f, new Color(0.20f, 0.42f, 0.98f)) },
                new[] { (0.00f, 0.00f), (0.05f, 0.94f), (0.50f, 0.62f), (1.00f, 0.00f) });

            _gradCoreRad = MakeGradient(
                new[] { (0.00f, new Color(1.00f, 0.96f, 0.99f)), (0.35f, new Color(0.96f, 0.64f, 0.92f)), (1.00f, new Color(0.40f, 0.72f, 0.98f)) },
                new[] { (0.00f, 0.00f), (0.055f, 0.86f), (0.46f, 0.48f), (1.00f, 0.00f) });

            _gradCoreRadCharged = MakeGradient(
                new[] { (0.00f, new Color(1.00f, 0.98f, 0.84f)), (0.30f, new Color(0.98f, 0.70f, 0.40f)), (1.00f, new Color(0.80f, 0.28f, 0.96f)) },
                new[] { (0.00f, 0.00f), (0.05f, 0.94f), (0.50f, 0.62f), (1.00f, 0.00f) });
        }

        static AnimationCurve MakeCurve(params (float t, float v)[] pts)
        {
            var c = new AnimationCurve();
            for (int i = 0; i < pts.Length; i++) c.AddKey(pts[i].t, pts[i].v);
            return c;
        }

        static Gradient MakeGradient((float t, Color c)[] cols, (float t, float a)[] alphas)
        {
            var g = new Gradient();
            var ck = new Il2CppStructArray<GradientColorKey>(cols.Length);
            for (int i = 0; i < cols.Length; i++) ck[i] = new GradientColorKey(cols[i].c, cols[i].t);
            var ak = new Il2CppStructArray<GradientAlphaKey>(alphas.Length);
            for (int i = 0; i < alphas.Length; i++) ak[i] = new GradientAlphaKey(alphas[i].a, alphas[i].t);
            g.SetKeys(ck, ak);
            return g;
        }

        public void Init(Transform owner, bool radiant)
        {
            _owner = owner;
            _lastSparkRadiant = radiant;
            _hasLastPos = false;
            _ribbonOn = false;
            _coreOn = false;
            _fadeEnvelope = 0f;
            _coreFadeEnvelope = 0f;
            _offElapsed = 0f;
            _clearGraceFrames = 2;
            _appliedMainPreset = -1;
            _appliedCorePreset = -1;
            EnsureSharedAssets();

            float s = Mathf.Max(0.3f, owner.lossyScale.x);
            _curWidthMul = 0.04f * s;
            _curCoreWidthMul = 0.02f * s;

            // Slime transform.position is body center (baseY + 0.50*scale), so y ~= 0 aligns straight with body core!
            // Layer 1A: Primary Liquid-Silver / Electric-Cyan Ribbon
            _mainRibbon = CreateRibbon("QsSlipstreamMain", owner, new Vector3(0f, 0.04f, -0.18f), Visuals.QsStreakMat,
                _mainWidthCurve, 0.56f * s, 0.14f, LineTextureMode.Tile, new Vector2(0.55f, 1f));

            // Layer 1B: Inner Electric-White Additive Plasma Core
            _coreRibbon = CreateRibbon("QsSlipstreamCore", owner, new Vector3(0f, 0.04f, -0.12f), Visuals.QsStreakCoreMat,
                _coreWidthCurve, 0.22f * s, 0.10f, LineTextureMode.Stretch, Vector2.one);

            // Layer 2: World-Space High-Speed Electric Spark / Ion Wake (0 idle spam!)
            var c0 = radiant ? new Color(1.00f, 0.90f, 0.96f, 1f) : new Color(0.88f, 0.99f, 1.00f, 1f);
            var c1 = radiant ? new Color(0.95f, 0.44f, 1.00f, 1f) : new Color(0.18f, 0.82f, 1.00f, 1f);
            var sparkMat = Visuals.QsSparkMat;
            if (sparkMat == null) sparkMat = Visuals.StarMat;
            _ionWake = Gfx.Trail("QsIonWake", owner, new Vector3(0f, -0.10f, -0.24f), sparkMat,
                c0, c1, 0f, 0.34f, 0.08f * s, 0.19f * s, 0.24f * s, 48);
            if (_ionWake != null)
            {
                try
                {
                    var main = _ionWake.main;
                    main.gravityModifierMultiplier = -0.08f;
                    main.startSpeed = Gfx.Range(0.25f, 1.15f);
                    var em = _ionWake.emission;
                    em.rateOverTimeMultiplier = 0f;
                    SetRateOverDistance(_ionWake, 0f);
                }
                catch { }
            }
        }

        static TrailRenderer CreateRibbon(string name, Transform parent, Vector3 localPos, Material mat,
            AnimationCurve widthCurve, float widthMul, float time, LineTextureMode texMode, Vector2 texScale)
        {
            if (parent == null || mat == null) return null;
            try
            {
                var go = new GameObject(name);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = localPos;
                var tr = go.AddComponent<TrailRenderer>();
                tr.sharedMaterial = mat;
                tr.time = time;
                tr.widthCurve = widthCurve;
                tr.widthMultiplier = widthMul;
                tr.minVertexDistance = 0.06f;
                tr.numCornerVertices = 6;
                tr.numCapVertices = 4;
                tr.alignment = LineAlignment.View;
                tr.textureMode = texMode;
                tr.textureScale = texScale;
                tr.shadowCastingMode = ShadowCastingMode.Off;
                tr.receiveShadows = false;
                tr.generateLightingData = false;
                tr.autodestruct = false;
                tr.Clear();
                tr.emitting = false;
                return tr;
            }
            catch (Exception e)
            {
                ClassicSlimesMod.Log.Warning($"QsRibbon {name}: {e.Message}");
                return null;
            }
        }

        static void SetRateOverDistance(ParticleSystem ps, float rate)
        {
            if (ps == null) return;
            try
            {
                var em = ps.emission;
                em.rateOverDistanceMultiplier = rate;
            }
            catch
            {
                try
                {
                    var em = ps.emission;
                    em.rateOverDistance = new ParticleSystem.MinMaxCurve(rate);
                }
                catch { }
            }
        }

        public void ClearImmediate()
        {
            _ribbonOn = false;
            _coreOn = false;
            _fadeEnvelope = 0f;
            _coreFadeEnvelope = 0f;
            _offElapsed = 0f;
            _clearGraceFrames = 2;
            _hasLastPos = false;
            _curSparkRate = 0f;
            if (_mainRibbon != null) { _mainRibbon.emitting = false; _mainRibbon.Clear(); }
            if (_coreRibbon != null) { _coreRibbon.emitting = false; _coreRibbon.Clear(); }
            if (_ionWake != null)
            {
                SetRateOverDistance(_ionWake, 0f);
                try { _ionWake.Clear(true); } catch { }
            }
        }

        public void Dispose()
        {
            ClearImmediate();
            if (_ionWake != null)
            {
                try { _ionWake.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); } catch { }
            }
            _owner = null;
        }

        /// <summary>Zero-allocation teleport / vertical-spike / rescue-snap guard (&gt; 2.5 m/frame) callable from both FixedUpdate and LateUpdate.</summary>
        public bool CheckTeleportGuard(Vector3 worldPos)
        {
            if (!QuicksilverGlideHelpers.IsFinite(worldPos))
            {
                ClearImmediate();
                return true;
            }
            if (!_hasLastPos)
            {
                _lastWorldPos = worldPos;
                _hasLastPos = true;
                return false;
            }
            var delta = worldPos - _lastWorldPos;
            if (Mathf.Abs(delta.y) > MaxFrameJump || delta.sqrMagnitude > MaxFrameJumpSqr)
            {
                ClearImmediate();
                _lastWorldPos = worldPos;
                _hasLastPos = true;
                return true;
            }
            return false;
        }

        public void EmitBurst(Vector3 center, Vector3 forward, float scale, int count, bool charged, bool radiant)
        {
            if (_ionWake == null || count <= 0 || !QuicksilverGlideHelpers.IsFinite(center) || !QuicksilverGlideHelpers.IsFinite(forward) || !float.IsFinite(scale)) return;
            try
            {
                Color32 cA = radiant
                    ? (charged ? new Color32(255, 240, 140, 255) : new Color32(255, 210, 245, 255))
                    : (charged ? new Color32(235, 252, 255, 255) : new Color32(190, 244, 255, 255));
                Color32 cB = radiant
                    ? (charged ? new Color32(235, 78, 255, 255) : new Color32(85, 224, 255, 255))
                    : (charged ? new Color32(55, 195, 255, 255) : new Color32(70, 185, 255, 255));

                for (int i = 0; i < count; i++)
                {
                    var rnd = UnityEngine.Random.insideUnitSphere;
                    var p = center + rnd * (0.32f * scale);
                    var vel = (-forward * U.Rand(1.2f, 3.8f)) + rnd * 2.2f + Vector3.up * U.Rand(0.3f, 1.4f);
                    float sz = U.Rand(0.10f, 0.23f) * scale;
                    float life = U.Rand(0.22f, 0.42f);
                    _ionWake.Emit(p, vel, sz, life, (i & 1) == 0 ? cA : cB);
                }
            }
            catch { }
        }

        public void Tick(float dt, Vector3 worldPos, Vector3 forward, float speed, float bankDeg, float scale,
            bool heldOrSeated, bool kinematic, bool charged, bool surging, bool radiant)
        {
            if (_owner == null || !float.IsFinite(dt) || dt <= 0f) return;
            if (!QuicksilverGlideHelpers.IsFinite(worldPos) || !QuicksilverGlideHelpers.IsFinite(forward)
                || !float.IsFinite(speed) || !float.IsFinite(bankDeg) || !float.IsFinite(scale))
            {
                ClearImmediate();
                return;
            }
            scale = Mathf.Max(0.3f, scale);

            // 1. Strict teleport / warp / rescue / vacpack guard -> zero sky-streaks!
            if (heldOrSeated || kinematic)
            {
                if (_ribbonOn || _curSparkRate > 0f) ClearImmediate();
                _lastWorldPos = worldPos;
                _hasLastPos = true;
                return;
            }
            if (CheckTeleportGuard(worldPos)) return;
            _lastWorldPos = worldPos;

            if (_clearGraceFrames > 0)
            {
                _clearGraceFrames--;
                if (_mainRibbon != null) { _mainRibbon.emitting = false; _mainRibbon.Clear(); }
                if (_coreRibbon != null) { _coreRibbon.emitting = false; _coreRibbon.Clear(); }
                SetRateOverDistance(_ionWake, 0f);
                return;
            }

            // 2. Smoothly scaled trail duration & deceleration fade-out envelope (zero abrupt stub cutoff!)
            float safeDt = Mathf.Clamp(dt, 0.001f, 0.1f);
            float speed01 = Mathf.InverseLerp(1.6f, 15.0f, speed);
            float targetMainTime = (charged || surging)
                ? Mathf.Lerp(0.42f, 0.84f, Mathf.Max(speed01, surging ? 0.85f : 0.40f))
                : Mathf.Lerp(0.22f, 0.56f, speed01);
            float targetCoreTime = targetMainTime * ((charged || surging) ? 0.72f : 0.62f);

            float k = 1f - Mathf.Exp(-safeDt * 7.0f);
            _curMainTime = Mathf.Lerp(_curMainTime, targetMainTime, k);
            _curCoreTime = Mathf.Lerp(_curCoreTime, targetCoreTime, k);

            // Smooth fade envelope: ramps cleanly when accelerating and tapers gracefully to 0 when slowing to rest
            float targetMainFade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 2.40f, speed));
            if (charged || surging)
                targetMainFade = Mathf.Max(targetMainFade, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.40f, 1.35f, speed)) * 0.88f);
            float mainFadeK = 1f - Mathf.Exp(-safeDt * (targetMainFade > _fadeEnvelope ? 10.5f : 4.6f));
            _fadeEnvelope = Mathf.Lerp(_fadeEnvelope, targetMainFade, mainFadeK);
            if (targetMainFade <= 0f && _fadeEnvelope < 0.006f) _fadeEnvelope = 0f;

            float targetCoreFade = (charged || surging)
                ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.85f, 2.80f, speed))
                : Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2.80f, 5.80f, speed));
            targetCoreFade *= _fadeEnvelope;
            float coreFadeK = 1f - Mathf.Exp(-safeDt * (targetCoreFade > _coreFadeEnvelope ? 9.5f : 5.4f));
            _coreFadeEnvelope = Mathf.Lerp(_coreFadeEnvelope, targetCoreFade, coreFadeK);
            if (targetCoreFade <= 0f && _coreFadeEnvelope < 0.006f) _coreFadeEnvelope = 0f;

            // Emit while moving or tapering out; stop emitting smoothly once nearly at rest and let existing tail dissolve
            bool wantOn = _ribbonOn ? (_fadeEnvelope > 0.045f || speed > 0.60f) : (speed > 1.50f);
            if (wantOn != _ribbonOn)
            {
                _ribbonOn = wantOn;
                if (wantOn)
                {
                    _offElapsed = 0f;
                    _curWidthMul = Mathf.Min(_curWidthMul, 0.06f * scale);
                    if (_mainRibbon != null) { _mainRibbon.Clear(); _mainRibbon.emitting = true; }
                }
                else
                {
                    // Stop adding vertices without hard-clearing so the narrowed ribbon fades away smoothly
                    if (_mainRibbon != null) _mainRibbon.emitting = false;
                }
            }

            if (!_ribbonOn)
            {
                _offElapsed += safeDt;
                if (_fadeEnvelope <= 0.01f && _offElapsed > _curMainTime + 0.08f)
                {
                    if (_mainRibbon != null) _mainRibbon.Clear();
                    if (_coreRibbon != null) _coreRibbon.Clear();
                }
            }

            // Dynamic ribbon width scaling (~0.52 * scale at speed -> tapers smoothly to wispy thread as slime rests)
            float baseMainMul = (0.48f + 0.11f * speed01 + ((charged || surging) ? 0.09f : 0f)) * scale;
            float targetMul = baseMainMul * _fadeEnvelope;
            _curWidthMul = Mathf.Lerp(_curWidthMul, targetMul, 1f - Mathf.Exp(-safeDt * 10f));

            int mainPreset = (radiant ? 3 : 0) + ((charged || surging) ? 2 : speed > 9.5f ? 1 : 0);
            int corePreset = (radiant ? 2 : 0) + ((charged || surging) ? 1 : 0);

            if (_mainRibbon != null)
            {
                _mainRibbon.time = _curMainTime;
                _mainRibbon.widthMultiplier = _curWidthMul;
                if (mainPreset != _appliedMainPreset)
                {
                    _appliedMainPreset = mainPreset;
                    _mainRibbon.colorGradient = mainPreset switch
                    {
                        0 => _gradCruise,
                        1 => _gradSprint,
                        2 => _gradCharged,
                        3 => _gradRadCruise,
                        4 => _gradRadSprint,
                        _ => _gradRadCharged
                    };
                }
            }

            if (_coreRibbon != null)
            {
                bool wantCore = _ribbonOn && (_coreOn ? _coreFadeEnvelope > 0.04f : _coreFadeEnvelope > 0.12f);
                if (wantCore != _coreOn)
                {
                    _coreOn = wantCore;
                    if (wantCore)
                    {
                        _curCoreWidthMul = Mathf.Min(_curCoreWidthMul, 0.02f * scale);
                        _coreRibbon.Clear();
                        _coreRibbon.emitting = true;
                    }
                    else
                    {
                        _coreRibbon.emitting = false;
                    }
                }
                _coreRibbon.time = _curCoreTime;
                float baseCoreMul = Mathf.Lerp(0.15f, 0.26f, speed01) * ((charged || surging) ? 1.24f : 1f) * scale;
                float targetCoreMul = baseCoreMul * _coreFadeEnvelope;
                _curCoreWidthMul = Mathf.Lerp(_curCoreWidthMul, targetCoreMul, 1f - Mathf.Exp(-safeDt * 11f));
                _coreRibbon.widthMultiplier = _curCoreWidthMul;
                if (corePreset != _appliedCorePreset)
                {
                    _appliedCorePreset = corePreset;
                    _coreRibbon.colorGradient = corePreset switch
                    {
                        0 => _gradCoreNormal,
                        1 => _gradCoreCharged,
                        2 => _gradCoreRad,
                        _ => _gradCoreRadCharged
                    };
                }
            }

            // 3. Layer 2: Electric Spark / Ion Wake — ONLY when sprinting fast (> 5.5 m/s) or charged/surging!
            if (_ionWake != null)
            {
                if (radiant != _lastSparkRadiant)
                {
                    _lastSparkRadiant = radiant;
                    try
                    {
                        var mm = _ionWake.main;
                        mm.startColor = new ParticleSystem.MinMaxGradient(
                            radiant ? new Color(1.00f, 0.90f, 0.96f, 1f) : new Color(0.88f, 0.99f, 1.00f, 1f),
                            radiant ? new Color(0.95f, 0.44f, 1.00f, 1f) : new Color(0.18f, 0.82f, 1.00f, 1f));
                    }
                    catch { }
                }

                float wantRate = 0f;
                if (charged || surging)
                {
                    wantRate = speed > 2.5f ? Mathf.Lerp(3.2f, 7.6f, Mathf.InverseLerp(2.5f, 16f, speed)) : 0f;
                }
                else if (speed > 5.5f)
                {
                    wantRate = Mathf.Lerp(1.6f, 5.2f, Mathf.InverseLerp(5.5f, 15.5f, speed));
                }

                if (Mathf.Abs(wantRate - _curSparkRate) > 0.20f || (wantRate == 0f && _curSparkRate > 0f))
                {
                    _curSparkRate = wantRate;
                    SetRateOverDistance(_ionWake, wantRate);
                }

                // Crisp ground-skim ionized glints on hard high-speed banked turns (zero allocations!)
                if (speed > 7.5f && Mathf.Abs(bankDeg) > 10.5f && Time.time >= _nextBankGlintAt)
                {
                    _nextBankGlintAt = Time.time + ((charged || surging) ? 0.055f : 0.095f);
                    try
                    {
                        var right = Vector3.Cross(Vector3.up, forward);
                        if (right.sqrMagnitude < 1e-4f) right = Vector3.right;
                        else right.Normalize();
                        float outsideSign = bankDeg > 0f ? 1f : -1f; // sparks spray off the outside edge of the carved turn!
                        // worldPos is body center (baseY + 0.50*scale), so -0.36*scale skims right at ~0.14 m above the road
                        var skimPos = worldPos - Vector3.up * (0.36f * scale) - forward * (0.28f * scale) + right * (outsideSign * 0.24f * scale);
                        var skimVel = (-forward * (speed * 0.22f)) + right * (outsideSign * U.Rand(0.8f, 2.2f)) + Vector3.up * U.Rand(0.6f, 1.8f);
                        Color32 col = radiant
                            ? (charged ? new Color32(255, 224, 120, 255) : new Color32(255, 165, 245, 255))
                            : (charged ? new Color32(220, 252, 255, 255) : new Color32(130, 235, 255, 255));
                        _ionWake.Emit(skimPos, skimVel, U.Rand(0.08f, 0.16f) * scale, U.Rand(0.20f, 0.36f), col);
                    }
                    catch { }
                }
            }
        }
    }

    /// <summary>
    /// Shared zero-bounce, ultra-low-friction PhysicsMaterial and smooth terrain-contour / obstacle-feeler /
    /// circuit-racing helper utilities for QuicksilverSlime.
    /// </summary>
    internal static class QuicksilverGlideHelpers
    {
        static PhysicsMaterial _glideMat;
        static int _waterMask = -1;

        public static bool IsFinite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

        public static Quaternion SafeLookRotation(Vector3 forward, Vector3 up, Quaternion fallback)
        {
            if (!IsFinite(up) || up.sqrMagnitude < 1e-6f) up = Vector3.up;
            else up.Normalize();
            if (!IsFinite(forward) || forward.sqrMagnitude < 1e-6f)
                forward = Vector3.ProjectOnPlane(Vector3.forward, up);
            else
                forward = Vector3.ProjectOnPlane(forward, up);
            if (forward.sqrMagnitude < 1e-6f)
                forward = Vector3.ProjectOnPlane(Mathf.Abs(up.z) < 0.9f ? Vector3.forward : Vector3.right, up);
            if (forward.sqrMagnitude < 1e-6f) return fallback;
            var q = Quaternion.LookRotation(forward.normalized, up);
            return float.IsFinite(q.x) && float.IsFinite(q.y) && float.IsFinite(q.z) && float.IsFinite(q.w) ? q : fallback;
        }

        public static int WaterMask
        {
            get
            {
                if (_waterMask < 0)
                {
                    int w = LayerMask.NameToLayer("Water");
                    _waterMask = 1 << (w >= 0 ? w : 4);
                }
                return _waterMask;
            }
        }

        /// <summary>
        /// True when a world position on Classic Island lies at or below the Slime Sea kill margin
        /// (relative to ClassicIsland.IslandOrigin.y ~= -7.0f; never assumes Y &lt; 0 is underwater!).
        /// </summary>
        public static bool IsIslandSea(Vector3 worldPt, float margin = 1.35f) =>
            ClassicIsland.Built && ClassicIsland.IsOnIsland(worldPt) && worldPt.y < ClassicIsland.IslandOrigin.y + margin;

        /// <summary>
        /// True when a ground point is submerged under SR2 Water layer OR below Classic Island's Slime Sea level.
        /// </summary>
        public static bool IsUnderwater(Vector3 groundPt, float probeAbove = 2.4f, float islandSeaMargin = 1.35f)
        {
            if (IsIslandSea(groundPt, islandSeaMargin)) return true;
            return Physics.Raycast(groundPt + Vector3.up * probeAbove, Vector3.down, Mathf.Max(0.2f, probeAbove - 0.15f), WaterMask, QueryTriggerInteraction.Collide);
        }

        public static PhysicsMaterial GlidePhysMat
        {
            get
            {
                if (_glideMat != null) return _glideMat;
                try
                {
                    var pm = new PhysicsMaterial("ClassicSlimes_QsGlide");
                    pm.bounciness = 0f;
                    pm.bounceCombine = PhysicsMaterialCombine.Minimum;
                    pm.dynamicFriction = 0.03f;
                    pm.staticFriction = 0.03f;
                    pm.frictionCombine = PhysicsMaterialCombine.Minimum;
                    pm.hideFlags = HideFlags.HideAndDontSave;
                    Object.DontDestroyOnLoad(pm);
                    _glideMat = pm;
                }
                catch { }
                return _glideMat;
            }
        }

        public enum ProbeResult { Clear, Wall, Drop }

        /// <summary>
        /// Samples a forward feeler ray with chest-height SphereCast + 2-step ground/cliff/water contour check.
        /// Returns clearFraction in [0..1] so proportional steering curves smoothly around rocks, trees,
        /// corral walls, and cliff edges instead of bonking into them!
        /// </summary>
        public static ProbeResult ProbeFeeler(Vector3 pos, float baseY, Vector3 dirXZ, float scale, float lookDist,
            float maxDrop, out float clearFraction, out RaycastHit hitInfo)
        {
            hitInfo = default;
            clearFraction = 1f;
            if (!IsFinite(pos) || !IsFinite(dirXZ) || !float.IsFinite(baseY) || !float.IsFinite(scale) || !float.IsFinite(lookDist) || lookDist <= 1e-3f)
                return ProbeResult.Wall;
            dirXZ.y = 0f;
            if (dirXZ.sqrMagnitude < 1e-6f) return ProbeResult.Wall;
            dirXZ.Normalize();
            scale = Mathf.Max(0.3f, scale);
            float stepLen = 0.5f * lookDist;
            float curY = baseY;
            var prevXZ = new Vector3(pos.x, 0f, pos.z);

            for (int step = 1; step <= 2; step++)
            {
                var nextXZ = new Vector3(pos.x, 0f, pos.z) + dirXZ * (stepLen * step);
                var chestFrom = new Vector3(prevXZ.x, curY + 0.44f * scale, prevXZ.z);
                if (Physics.SphereCast(chestFrom, 0.25f * scale, dirXZ, out var hit, stepLen, U.GroundMask, QueryTriggerInteraction.Ignore))
                {
                    if (hit.normal.y < 0.72f)
                    {
                        hitInfo = hit;
                        clearFraction = Mathf.Clamp01(((step - 1) * stepLen + hit.distance) / Mathf.Max(0.1f, lookDist));
                        return ProbeResult.Wall;
                    }
                }

                float maxRise = stepLen * 0.80f + 0.36f * scale;
                var pTop = new Vector3(nextXZ.x, curY + maxRise + 0.46f * scale, nextXZ.z);
                var toTop = pTop - chestFrom;
                float toTopLen = toTop.magnitude;
                if (toTopLen > 1e-3f && Physics.Raycast(chestFrom, toTop / toTopLen, out var ceilHit, toTopLen, U.GroundMask, QueryTriggerInteraction.Ignore))
                {
                    if (ceilHit.normal.y >= -0.2f && ceilHit.normal.y < 0.72f)
                    {
                        hitInfo = ceilHit;
                        clearFraction = Mathf.Clamp01((step - 0.5f) * 0.5f);
                        return ProbeResult.Wall;
                    }
                    if (ceilHit.normal.y < -0.2f)
                        pTop.y = Mathf.Max(curY + 0.55f * scale, ceilHit.point.y - 0.12f * scale);
                }

                float castDown = Mathf.Max(0.85f * scale, (pTop.y - curY) + maxDrop * scale);
                if (!Physics.Raycast(pTop, Vector3.down, out var g, castDown, U.GroundMask, QueryTriggerInteraction.Ignore))
                {
                    clearFraction = (step - 1) * 0.45f;
                    return ProbeResult.Drop;
                }
                if (g.point.y - curY > stepLen * 0.82f + 0.36f * scale)
                {
                    hitInfo = g;
                    clearFraction = (step - 0.5f) * 0.45f;
                    return ProbeResult.Wall;
                }
                if (g.point.y > curY + 0.14f * scale && g.normal.y < 0.72f)
                {
                    hitInfo = g;
                    clearFraction = (step - 0.5f) * 0.45f;
                    return ProbeResult.Wall;
                }
                if (g.point.y <= curY + 0.14f * scale && g.normal.y < 0.50f)
                {
                    clearFraction = (step - 1) * 0.45f;
                    return ProbeResult.Drop;
                }
                if (IsIslandSea(g.point, 1.35f))
                {
                    clearFraction = (step - 1) * 0.45f;
                    return ProbeResult.Drop;
                }
                if (Physics.Raycast(pTop, Vector3.down, out var wHit, g.distance, WaterMask, QueryTriggerInteraction.Collide)
                    && (g.distance - wHit.distance > 0.55f * scale))
                {
                    clearFraction = (step - 1) * 0.45f;
                    return ProbeResult.Drop;
                }
                if (Physics.CheckSphere(g.point + Vector3.up * (0.50f * scale), 0.22f * scale, U.GroundMask, QueryTriggerInteraction.Ignore))
                {
                    hitInfo = g;
                    clearFraction = (step - 0.5f) * 0.45f;
                    return ProbeResult.Wall;
                }

                curY = g.point.y;
                prevXZ = nextXZ;
            }
            return ProbeResult.Clear;
        }
    }
}
