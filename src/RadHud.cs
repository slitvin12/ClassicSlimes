using System;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher.UI;
using UnityEngine;

namespace ClassicSlimes
{
    /// <summary>
    /// SR2 still contains SR1's radiation meter (HUD "Rad Meter": StatusBar + RadMeter with the rad symbol), it is just
    /// switched off. It is placed above the health meter and enabled; RadMeter itself shows it only while irradiated.
    /// Radiation also wears off over time like in SR1 (if the game does not already do it).
    /// </summary>
    public static class RadHud
    {
        public static float LastExposure = -100f;
        public static Vector2 Offset = new(0f, 78f);
        static RadMeter _meter;
        static IntPtr _meterPtr;
        static float _next, _nextFind, _prevRads = -1f, _lastRecoverTime = -1f, _recoverAccum;
        static float _suppressUntil;
        static bool _logged, _placed, _hasLastPlayerPos, _wasDead, _wasSceneLoading;
        static Vector3 _lastPlayerPos;
        static IntPtr _lastPlayerPtr, _lastSceneGroupPtr;
        static PlayerDeathHandler _deathHandler;
        static SECTR_PointSource _geiger;
        static IntPtr _geigerPlayerPtr;

        public static bool HasGeigerSource => _geiger != null;
        public static bool IsGeigerPlaying { get { try { return _geiger != null && _geiger.IsPlaying; } catch { return false; } } }
        /// <summary>True briefly during player death/knockout fade so standing near a Rad slime does not re-irradiate Beatrix.</summary>
        public static bool IsSuppressed => _wasDead || Time.unscaledTime < _suppressUntil;

        public static void ClearSession()
        {
            if (_geiger != null) Snd.SetPlaying(_geiger, false);
            _geiger = null;
            _geigerPlayerPtr = IntPtr.Zero;
            _deathHandler = null;
            HideMeter();
            _meter = null;
            _meterPtr = IntPtr.Zero;
            _placed = false;
            LastExposure = -100f;
            _prevRads = -1f;
            _lastRecoverTime = -1f;
            _recoverAccum = 0f;
            _next = 0f;
            _nextFind = 0f;
            _suppressUntil = 0f;
            _logged = false;
            _hasLastPlayerPos = false;
            _wasDead = false;
            _wasSceneLoading = false;
            _lastPlayerPtr = IntPtr.Zero;
            _lastSceneGroupPtr = IntPtr.Zero;
        }

        static void HideMeter()
        {
            if (_meter == null) return;
            try
            {
                var bar = _meter.energyBar != null ? _meter.energyBar : _meter.GetComponent<StatusBar>();
                if (bar != null)
                {
                    _meter.energyBar = bar;
                    bar.currValue = 0f;
                    bar.Refresh();
                }
                _meter.oldRad = 0;
                _meter.wasVisible = false;
                _meter.forceUpdate = false;
                if (_meter.icon != null) _meter.icon.enabled = false;
                var tr = _meter.transform;
                for (int i = 0; i < tr.childCount; i++)
                {
                    var c = tr.GetChild(i);
                    if (c != null && c.gameObject.activeSelf) c.gameObject.SetActive(false);
                }
                if (_meter.gameObject.activeSelf) _meter.gameObject.SetActive(false);
            }
            catch { }
        }

        static void SyncMeter(PlayerState ps)
        {
            if (ps == null) { HideMeter(); return; }
            if (_meter == null)
            {
                if (Time.unscaledTime < _nextFind) return;
                _nextFind = Time.unscaledTime + 2f;
                _meter = Find();
                _meterPtr = _meter != null ? _meter.Pointer : IntPtr.Zero;
                _placed = false;
            }
            else if (_meter.Pointer != _meterPtr)
            {
                _meterPtr = _meter.Pointer;
                _placed = false;
            }
            if (_meter == null) return;

            int rads = 0;
            try { rads = Math.Max(0, ps.GetCurrRad()); } catch { }
            bool wantVisible = Cfg.RadHud.Value && rads > 0 && !IsSuppressed;

            if (!wantVisible)
            {
                HideMeter();
                return;
            }

            try
            {
                if (!_placed)
                {
                    Place();
                    _placed = true;
                }
                _meter.player = ps;
                var bar = _meter.energyBar != null ? _meter.energyBar : _meter.GetComponent<StatusBar>();
                if (bar != null)
                {
                    _meter.energyBar = bar;
                    int maxRads = 100;
                    try { if (ps._model != null && ps._model.maxRads > 0) maxRads = ps._model.maxRads; } catch { }
                    if (bar.maxValue < 1f) bar.maxValue = maxRads;
                }
                if (!_meter.gameObject.activeSelf) _meter.gameObject.SetActive(true);
                var tr = _meter.transform;
                for (int i = 0; i < tr.childCount; i++)
                {
                    var c = tr.GetChild(i);
                    if (c != null && !c.gameObject.activeSelf) c.gameObject.SetActive(true);
                }
                if (_meter.icon != null && !_meter.icon.enabled) _meter.icon.enabled = true;
                if (bar != null)
                {
                    bar.currValue = rads;
                    bar.Refresh();
                }
                _meter.oldRad = rads;
                _meter.wasVisible = true;
                _meter.forceUpdate = false;
            }
            catch { }
        }

        public static void ResetExposure(bool clearRads = true)
        {
            LastExposure = -100f;
            _lastRecoverTime = -1f;
            _recoverAccum = 0f;
            if (_geiger != null) Snd.SetPlaying(_geiger, false);
            if (!clearRads) { _prevRads = -1f; return; }
            try
            {
                var sc = SceneContext.Instance;
                var ps = sc != null ? sc.PlayerState : null;
                if (ps != null)
                {
                    if (ps._model != null) ps._model.currRads = 0f;
                    ps.SetRad(0);
                }
            }
            catch { }
            _prevRads = 0f;
            HideMeter();
        }

        public static void OnPlayerDeath()
        {
            _suppressUntil = Time.unscaledTime + 10f;
            ResetExposure(true);
        }

        public static void OnPlayerRespawn()
        {
            _suppressUntil = 0f;
            _hasLastPlayerPos = false;
            ResetExposure(true);
        }

        public static void OnPortalOrSceneChange()
        {
            _suppressUntil = 0f;
            _hasLastPlayerPos = false;
            ResetExposure(true);
        }

        internal static void NotifyExternalWarp(Vector3 newPos)
        {
            _lastPlayerPos = newPos;
            _hasLastPlayerPos = true;
        }

        public static void AudioTick()
        {
            try
            {
                var sys = SystemContext.Instance;
                var sl = sys != null ? sys.SceneLoader : null;
                if (sl != null)
                {
                    bool loading = sl.IsSceneLoadInProgress || sl.IsCurrentSceneGroupMainMenu();
                    var sg = sl.CurrentSceneGroup;
                    IntPtr sgPtr = sg != null ? sg.Pointer : IntPtr.Zero;
                    if (sgPtr != IntPtr.Zero)
                    {
                        if (_lastSceneGroupPtr != IntPtr.Zero && sgPtr != _lastSceneGroupPtr)
                            ResetExposure(false);
                        _lastSceneGroupPtr = sgPtr;
                    }
                    if (loading)
                    {
                        if (!_wasSceneLoading)
                        {
                            _wasSceneLoading = true;
                            ResetExposure(false);
                        }
                        if (_geiger != null) Snd.SetPlaying(_geiger, false);
                        HideMeter();
                        return;
                    }
                    if (_wasSceneLoading)
                    {
                        // Preserve PlayerV12.Radiation loaded from the save: only reset exposure timers & Geiger audio
                        _wasSceneLoading = false;
                        _hasLastPlayerPos = false;
                        if (!_wasDead) _suppressUntil = 0f;
                        ResetExposure(false);
                    }
                }
            }
            catch { }

            var sc = SceneContext.Instance;
            var ps = sc != null ? sc.PlayerState : null;
            var pl = U.Player;
            if (pl == null || ps == null)
            {
                if (_geiger != null) Snd.SetPlaying(_geiger, false);
                HideMeter();
                if (pl == null)
                {
                    _geiger = null;
                    _geigerPlayerPtr = IntPtr.Zero;
                    _deathHandler = null;
                    _hasLastPlayerPos = false;
                    _wasDead = false;
                    _suppressUntil = 0f;
                    _lastPlayerPtr = IntPtr.Zero;
                }
                return;
            }

            // Detect player object swap or portal/teleporter/respawn warps (> 20 m single-frame jump)
            var pPos = pl.transform.position;
            if (_lastPlayerPtr != pl.Pointer)
            {
                bool hadPrev = _lastPlayerPtr != IntPtr.Zero;
                _lastPlayerPtr = pl.Pointer;
                _lastPlayerPos = pPos;
                _hasLastPlayerPos = true;
                _deathHandler = pl.GetComponent<PlayerDeathHandler>();
                if (_deathHandler == null) _deathHandler = pl.GetComponentInChildren<PlayerDeathHandler>();
                if (hadPrev) OnPlayerRespawn();
            }
            else if (_hasLastPlayerPos)
            {
                if ((pPos - _lastPlayerPos).sqrMagnitude > 20f * 20f)
                    ResetExposure(true);
                _lastPlayerPos = pPos;
            }
            else
            {
                _lastPlayerPos = pPos;
                _hasLastPlayerPos = true;
            }

            // Zero-Harmony death/knockout & respawn polling (avoids colliding with Lycoreia/ICF-folded methods)
            bool dead = false;
            try
            {
                if (ps.GetCurrHealth() <= 0) dead = true;
                else if (_deathHandler != null && _deathHandler._isPlayerDead != null && _deathHandler._isPlayerDead.Value) dead = true;
            }
            catch { }
            if (dead)
            {
                if (!_wasDead) { _wasDead = true; OnPlayerDeath(); }
                else _suppressUntil = Time.unscaledTime + 1.5f;
            }
            else if (_wasDead)
            {
                _wasDead = false;
                OnPlayerRespawn();
            }

            // Keep RadMeter strictly synchronized every frame whenever unbound, visible, or irradiated so the prefab's "50" preview can never appear
            bool meterActive = _meter != null && _meter.gameObject.activeSelf;
            int curRads = 0;
            try { curRads = Math.Max(0, ps.GetCurrRad()); } catch { }
            if (_meter == null || meterActive || curRads > 0) SyncMeter(ps);

            bool exposed = !IsSuppressed && Time.timeScale > 0f && (Time.time - LastExposure) < 0.25f;
            try
            {
                if (_geiger == null || _geigerPlayerPtr != pl.Pointer)
                {
                    if (_geiger != null) Snd.SetPlaying(_geiger, false);
                    _geigerPlayerPtr = pl.Pointer;
                    var existing = pl.transform.Find("ClassicSlimesRadGeiger");
                    _geiger = existing != null ? existing.GetComponent<SECTR_PointSource>() : null;
                    if (_geiger == null) _geiger = Snd.Loop(pl, Snd.RadGeiger, "ClassicSlimesRadGeiger");
                }
                if (_geiger != null) Snd.SetPlaying(_geiger, exposed);
            }
            catch { }
        }

        static RadMeter Find()
        {
            foreach (var m in Resources.FindObjectsOfTypeAll<RadMeter>())
                if (m != null && m.gameObject.scene.IsValid()) return m;
            return null;
        }

        public static void Place()
        {
            if (_meter == null) return;
            var rt = _meter.GetComponent<RectTransform>();
            var parent = _meter.transform.parent;
            RectTransform health = null;
            if (parent != null)
                for (int i = 0; i < parent.childCount; i++)
                {
                    var c = parent.GetChild(i);
                    if (c != null && c.name.StartsWith("Health", StringComparison.OrdinalIgnoreCase)) { health = c.GetComponent<RectTransform>(); break; }
                }
            if (rt == null) return;
            if (health != null)
            {
                rt.anchorMin = health.anchorMin; rt.anchorMax = health.anchorMax; rt.pivot = health.pivot;
                rt.sizeDelta = health.sizeDelta; rt.localScale = health.localScale;
                rt.anchoredPosition = health.anchoredPosition + Offset;
            }
            if (!_logged) { _logged = true; ClassicSlimesMod.Log.Msg($"Rad meter ready at {rt.anchoredPosition} (health {(health != null ? health.anchoredPosition.ToString() : "?")})"); }
        }

        public static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.1f;
            try
            {
                var sys = SystemContext.Instance;
                var sl = U.Alive(sys) ? sys.SceneLoader : null;
                if (_wasSceneLoading || (U.Alive(sl) && (sl.IsSceneLoadInProgress || sl.IsCurrentSceneGroupMainMenu())))
                {
                    HideMeter();
                    return;
                }
            }
            catch { }
            var sc = SceneContext.Instance;
            var ps = sc != null ? sc.PlayerState : null;
            if (ps == null) { HideMeter(); return; }
            try
            {
                if (Time.timeScale > 0f) Recover(ps);
                else _lastRecoverTime = Time.time;
                SyncMeter(ps);
            }
            catch (Exception e) { if (Diag.Enabled) ClassicSlimesMod.Log.Warning("RadHud: " + e.Message); }
        }

        static void Recover(PlayerState ps)
        {
            if (ps == null) return;
            float now = Time.time;
            float dt = _lastRecoverTime >= 0f ? Mathf.Clamp(now - _lastRecoverTime, 0f, 0.5f) : 0.1f;
            _lastRecoverTime = now;

            var model = ps._model;
            int curInt = Math.Max(0, ps.GetCurrRad());
            float curFloat = model != null ? model.currRads : curInt;
            if (curInt <= 0 && curFloat <= 0.001f)
            {
                if (model != null && model.currRads != 0f) model.currRads = 0f;
                _recoverAccum = 0f;
                _prevRads = 0f;
                return;
            }

            bool selfRecovered = _prevRads >= 0f && curFloat < _prevRads - 0.02f;
            if (selfRecovered)
            {
                if (model != null && model.currRads < 0.05f)
                {
                    model.currRads = 0f;
                    try { ps.SetRad(0); } catch { }
                    curFloat = 0f;
                }
                _recoverAccum = 0f;
            }
            else if ((now - LastExposure) > 2.5f && dt > 0f)
            {
                float rate = Mathf.Max(0.5f, Cfg.RadRecoveryPerSecond.Value);
                float drop = rate * dt;
                try { ps.RemoveRads(drop); } catch { }

                if (model != null)
                {
                    // Fallback if SR2's RemoveRads did not decrement currRads, and clamp near-zero so CeilToInt reaches exact 0
                    if (model.currRads >= curFloat - 1e-4f)
                        model.currRads = Mathf.Max(0f, curFloat - drop);
                    if (model.currRads < 0.05f)
                    {
                        model.currRads = 0f;
                        try { ps.SetRad(0); } catch { }
                    }
                    curFloat = model.currRads;
                    _recoverAccum = 0f;
                }
                else
                {
                    int afterInt = Math.Max(0, ps.GetCurrRad());
                    if (afterInt >= curInt)
                    {
                        _recoverAccum += drop;
                        int whole = Mathf.FloorToInt(_recoverAccum);
                        if (whole > 0)
                        {
                            _recoverAccum -= whole;
                            int nextVal = Math.Max(0, curInt - whole);
                            try { ps.SetRad(nextVal); } catch { }
                            afterInt = nextVal;
                        }
                    }
                    else _recoverAccum = 0f;
                    curFloat = afterInt;
                }
            }
            else if ((now - LastExposure) <= 2.5f)
            {
                _recoverAccum = 0f;
            }
            _prevRads = curFloat;
        }
    }
}
