using System;
using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher;
using Il2CppMonomiPark.SlimeRancher.Player.PlayerItems;
using MelonLoader;
using UnityEngine;

namespace ClassicSlimes
{
    /// <summary>
    /// Reflection-only integration with Lycoreia 2.2.x (and legacy SR2MP): tracks live co-op role,
    /// Guest join/snapshot readiness, Classic Island authority, zero-boxing actor simulation ownership,
    /// safe spawn announcements, foreign-actor kills, vacpack capture locks, modal overlays, and
    /// SceneGroup-aware remote player avatars with zero compile-time dependency.
    /// Solo play works identically without any co-op mod.
    /// </summary>
    internal static class CoopCompat
    {
        const float LycoreiaLeaderRange = 118f;

        static float _nextProbe, _nextPoll;
        static bool _bound, _probedNoCoop, _hasLycoreia, _hasSr2mp, _apiRegistered;
        static bool _isCoop, _isHost, _isGuest;
        static int _lastLycoreiaPollFrame = -1;

        // Role, session & UI state delegates (compiled once in Probe, zero per-call boxing)
        static Func<bool> _fnHost, _fnClient, _fnClientConnecting, _fnModIsGuest, _fnDirectLaunchJoining;
        static Func<bool> _fnGuestSnapApplied, _fnApplyingActive, _fnWorldInternal;
        static Func<bool> _fnOverlayOpen, _fnTypingOpen;
        static Func<string> _fnSessionKey, _fnLocalId;

        // Actor & spawn delegates
        static Func<Vector3, bool> _fnSpawnLeader;
        static Func<GameObject, bool, bool> _fnPublishDirect;
        static Action<GameObject> _fnAnnounce;
        static Func<GameObject, object> _fnActorLinkOf;
        static Func<object, bool> _fnLinkLocallyOwned, _fnLinkLocalVacPred;
        static Func<object, long> _fnLinkId;
        static Func<object, object> _fnLinkEntry;
        static Func<object, string> _fnEntryOwner;
        static Func<object, bool> _fnEntryHeldByOwner;
        static Func<long, bool> _fnHasCaptureReservation, _fnRequestKill;

        // Remote avatar delegates
        static Func<IDictionary> _fnAvatarsAll;
        static Func<int> _fnLocalSceneGroup;
        static Func<object, bool> _fnAvatarHasState;
        static Func<object, int> _fnAvatarSceneGroup;
        static Func<object, GameObject> _fnAvatarRoot;
        static Func<object, Transform> _fnAvatarTransform;
        static Func<object, Vector3> _fnAvatarMapPos;

        // ThreadStatic hook depth fields (main-thread only)
        static FieldInfo _fldVacExpelDepth, _fldHostConsumeDepth;

        // Backwards-compatible role properties
        public static bool IsCoop { get { Poll(); return _isCoop; } }
        public static bool IsHost { get { Poll(); return _isHost; } }
        public static bool IsGuest { get { Poll(); return _isGuest; } }

        // Clear semantic aliases & session-state helpers
        public static bool IsCoopActive { get { Poll(); return _isCoop; } }
        public static bool IsCoopHost { get { Poll(); return _isHost; } }
        public static bool IsCoopClient { get { Poll(); return _isGuest; } }
        public static bool HasCoopMod { get { Poll(); return _hasLycoreia || _hasSr2mp; } }

        /// <summary>True offline or on Host; on a Lycoreia Guest, true only after the initial actor snapshot has been applied.</summary>
        public static bool IsGuestSnapshotReady
        {
            get
            {
                Poll();
                if (!_isGuest) return true;
                if (_fnGuestSnapApplied == null) return true;
                try { return _fnGuestSnapApplied(); }
                catch { return false; }
            }
        }

        /// <summary>True while Lycoreia is applying incoming network packets or creating/destroying internal replicas.</summary>
        public static bool IsApplyingNetworkState
        {
            get
            {
                Poll();
                if (!_isCoop) return false;
                try
                {
                    if (_fnApplyingActive != null && _fnApplyingActive()) return true;
                    if (_fnWorldInternal != null && _fnWorldInternal()) return true;
                }
                catch { }
                return false;
            }
        }

        /// <summary>True when Lycoreia chat, menu, wheel, popup, or input gate is currently capturing input.</summary>
        public static bool IsOverlayOrTypingOpen
        {
            get
            {
                Poll();
                if (!_hasLycoreia) return false;
                try
                {
                    if (_fnOverlayOpen != null && _fnOverlayOpen()) return true;
                    if (_fnTypingOpen != null && _fnTypingOpen()) return true;
                }
                catch { }
                return false;
            }
        }

        /// <summary>Stable per-host session key (e.g. "lyc_&lt;hostId&gt;") while in a Lycoreia session, or empty string offline/connecting.</summary>
        public static string SessionKey
        {
            get
            {
                Poll();
                if (!_isCoop || _fnSessionKey == null) return "";
                try { return _fnSessionKey() ?? ""; }
                catch { return ""; }
            }
        }

        /// <summary>Strict authority rule for Classic Island wild slimes, groves, hygiene &amp; save-clean: offline or Host only.</summary>
        public static bool IsIslandSpawnAuthority
        {
            get
            {
                Poll();
                return !_isCoop || _isHost;
            }
        }

        /// <summary>Clears the role cache on Main Menu transitions / session teardown so stale role state never leaks.</summary>
        public static void ClearSession()
        {
            _nextPoll = 0f;
            _lastLycoreiaPollFrame = -1;
            _isHost = _isGuest = _isCoop = false;
            if (_hasSr2mp) _fnAnnounce = null;
        }

        static void Poll()
        {
            if (!_bound)
            {
                if (_probedNoCoop) return;
                float nowP = Time.unscaledTime;
                if (nowP >= _nextProbe || _nextProbe - nowP > 10f)
                {
                    _nextProbe = nowP + 5f;
                    try { Probe(); } catch { }
                    if (!_bound && !_hasLycoreia && !_hasSr2mp) _probedNoCoop = true;
                }
                if (!_bound) return;
            }
            if (_hasLycoreia)
            {
                int f = Time.frameCount;
                if (f == _lastLycoreiaPollFrame) return;
                _lastLycoreiaPollFrame = f;
            }
            else
            {
                float now = Time.unscaledTime;
                if (now < _nextPoll && _nextPoll - now <= 0.5f) return;
                _nextPoll = now + 0.25f;
            }
            try
            {
                bool h = _fnHost != null && _fnHost();
                bool c = (_fnClient != null && _fnClient())
                    || (_fnClientConnecting != null && _fnClientConnecting())
                    || (_fnModIsGuest != null && _fnModIsGuest())
                    || (_fnDirectLaunchJoining != null && _fnDirectLaunchJoining());
                _isHost = h;
                _isGuest = !h && c;
                _isCoop = h || c;
            }
            catch
            {
                _isHost = _isGuest = _isCoop = false;
            }
        }

        static void Probe()
        {
            Assembly lyc = null, sr2mp = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string n = a.FullName;
                if (n == null) continue;
                if (n.StartsWith("Lycoreia,", StringComparison.Ordinal)) lyc = a;
                else if (n.StartsWith("SR2MP,", StringComparison.Ordinal)) sr2mp = a;
            }
            if (lyc != null)
            {
                _hasLycoreia = true;
                const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

                var modType = lyc.GetType("Lycoreia.Mod");
                var apiType = lyc.GetType("Lycoreia.Api.LycoreiaApi");
                var facadeServer = lyc.GetType("Lycoreia.Compat.ModFacade+Server");
                var facadeClient = lyc.GetType("Lycoreia.Compat.ModFacade+Client");

                _fnHost ??= StaticBoolFlag(facadeServer, "IsRunning")
                    ?? StaticBoolFlag(modType, "IsHost");
                _fnClient ??= StaticBoolFlag(facadeClient, "IsConnected")
                    ?? StaticBoolFlag(modType, "IsNetworkActive");
                _fnClientConnecting ??= StaticBoolFlag(facadeClient, "IsConnecting");
                _fnModIsGuest ??= StaticBoolFlag(modType, "IsGuest");
                _fnDirectLaunchJoining ??= CompileDirectLaunchJoining(lyc.GetType("Lycoreia.Owned.Components.UI.DirectLaunch"));

                _fnGuestSnapApplied ??= CompileStaticSubBool(modType, "Guest", "Applied");
                _fnApplyingActive ??= StaticBoolFlag(lyc.GetType("Lycoreia.Net.Applying"), "Active");
                _fnWorldInternal ??= StaticBoolFlag(lyc.GetType("Lycoreia.Game.GameActorWorld"), "Internal");
                _fnOverlayOpen ??= StaticBoolFlag(apiType, "OverlayOpen");
                _fnTypingOpen ??= StaticBoolFlag(apiType, "TypingOpen");
                _fnSessionKey ??= StaticStringFlag(apiType, "SessionKey");
                _fnLocalId ??= StaticStringFlag(modType, "LocalId");

                if (!_apiRegistered && apiType != null)
                {
                    _apiRegistered = true;
                    try
                    {
                        var reg = apiType.GetMethod("Register", S, null, new[] { typeof(string), typeof(string) }, null);
                        if (reg != null)
                        {
                            string ver = typeof(ClassicSlimesMod).Assembly.GetCustomAttribute<MelonInfoAttribute>()?.Version ?? "1.4.0";
                            reg.Invoke(null, new object[] { "Classic Slimes", ver });
                        }
                    }
                    catch { }
                }

                if (_fnSpawnLeader == null)
                {
                    var m = lyc.GetType("Lycoreia.Game.ActorRuntime")?.GetMethod("IsSpawnLeader", S, null, new[] { typeof(Vector3) }, null);
                    if (m != null && m.ReturnType == typeof(bool))
                        _fnSpawnLeader = (Func<Vector3, bool>)Delegate.CreateDelegate(typeof(Func<Vector3, bool>), m);
                }

                var instHook = lyc.GetType("Lycoreia.Game.Hooks.InstantiateActorHook");
                if (_fnPublishDirect == null && instHook != null)
                {
                    var pubM = instHook.GetMethod("Publish", S, null, new[] { typeof(GameObject), typeof(bool), typeof(string).MakeByRefType() }, null);
                    _fnPublishDirect = CompilePublishDirect(pubM);
                }
                if (_fnAnnounce == null && instHook != null)
                {
                    var m = instHook.GetMethod("Postfix", S, null, new[] { typeof(GameObject) }, null);
                    if (m != null && m.ReturnType == typeof(void))
                        _fnAnnounce = (Action<GameObject>)Delegate.CreateDelegate(typeof(Action<GameObject>), m);
                }

                if (_fnActorLinkOf == null)
                {
                    var linkType = lyc.GetType("Lycoreia.Game.ActorLink");
                    var ofMethod = linkType?.GetMethod("Of", S, null, new[] { typeof(GameObject) }, null);
                    var fnOf = CompileStaticObjMethod(ofMethod);
                    var fnOwned = CompileMemberGetter<bool>(linkType, "LocallyOwned");
                    var fnPred = CompileMemberGetter<bool>(linkType, "LocalVacuumPrediction");
                    if (fnOf != null && fnOwned != null && fnPred != null)
                    {
                        _fnActorLinkOf = fnOf;
                        _fnLinkLocallyOwned = fnOwned;
                        _fnLinkLocalVacPred = fnPred;
                        _fnLinkId = CompileMemberGetter<long>(linkType, "Id");
                        _fnLinkEntry = CompileMemberGetter<object>(linkType, "Entry");
                    }
                }

                if (_fnEntryOwner == null)
                {
                    var entryType = lyc.GetType("Lycoreia.Actors.ActorEntry");
                    if (entryType != null)
                    {
                        _fnEntryOwner = CompileMemberGetter<string>(entryType, "Owner");
                        _fnEntryHeldByOwner = CompileMemberGetter<bool>(entryType, "HeldByOwner");
                    }
                }

                _fnHasCaptureReservation ??= CompileCaptureReservation(modType);
                _fnRequestKill ??= CompileRequestKill(modType);

                if (_fnAvatarsAll == null)
                {
                    var avatarsType = lyc.GetType("Lycoreia.Game.Avatars.RemoteAvatars");
                    var avatarType = lyc.GetType("Lycoreia.Game.Avatars.RemoteAvatar");
                    var allFld = avatarsType?.GetField("All", S);
                    if (allFld != null && avatarType != null)
                    {
                        _fnAvatarsAll = CompileStaticFieldGetter<IDictionary>(allFld);
                        _fnAvatarRoot = CompileMemberGetter<GameObject>(avatarType, "Root");
                        _fnAvatarTransform = CompileMemberGetter<Transform>(avatarType, "transform");
                        _fnAvatarHasState = CompileMemberGetter<bool>(avatarType, "HasState");
                        _fnAvatarSceneGroup = CompileMemberGetter<int>(avatarType, "SceneGroup");
                        _fnAvatarMapPos = CompileMemberGetter<Vector3>(avatarType, "MapPosition");
                    }
                    var sgMethod = avatarsType?.GetMethod("LocalSceneGroup", S, null, Type.EmptyTypes, null);
                    if (sgMethod != null && sgMethod.ReturnType == typeof(int))
                        _fnLocalSceneGroup = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), sgMethod);
                }

                _fldVacExpelDepth ??= lyc.GetType("Lycoreia.Game.Hooks.VacuumExpelHook")?.GetField("Depth", S);
                _fldHostConsumeDepth ??= lyc.GetType("Lycoreia.Game.Hooks.SlimeFoodAuthorityHook")?.GetField("HostConsumeDepth", S);

                _bound = _fnHost != null && _fnClient != null;
                if (_bound) ClassicSlimesMod.Log?.Msg("Co-op compatibility active: Lycoreia detected");
                return;
            }

            if (sr2mp != null)
            {
                _hasSr2mp = true;
                const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                var main = sr2mp.GetType("SR2MP.Main");
                var globals = sr2mp.GetType("SR2MP.GlobalVariables");
                _fnHost ??= InstanceBoolFlag(main, "Server", "IsRunning");
                _fnClient ??= InstanceBoolFlag(main, "Client", "IsConnected");
                if (_fnAnnounce == null)
                {
                    try
                    {
                        var mgr = globals?.GetField("ActorManager", S)?.GetValue(null);
                        var reg = mgr?.GetType().GetMethod("RegisterSpawnOverNetwork", I, null, new[] { typeof(GameObject) }, null);
                        if (reg != null && reg.ReturnType == typeof(void))
                            _fnAnnounce = (Action<GameObject>)Delegate.CreateDelegate(typeof(Action<GameObject>), mgr, reg);
                    }
                    catch { }
                }
                _bound = _fnHost != null && _fnClient != null;
                if (_bound) ClassicSlimesMod.Log?.Msg("Co-op compatibility active: SR2MP detected");
            }
        }

        // ------------------------------------------------------------------ Expression / Delegate Compilers

        static Func<bool> StaticBoolFlag(Type holder, string name)
        {
            if (holder == null) return null;
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var prop = holder.GetProperty(name, S)?.GetGetMethod(true);
                if (prop != null && prop.ReturnType == typeof(bool))
                    return (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), prop);
                var fld = holder.GetField(name, S);
                if (fld != null && fld.FieldType == typeof(bool))
                    return Expression.Lambda<Func<bool>>(Expression.Field(null, fld)).Compile();
            }
            catch { }
            return null;
        }

        static Func<string> StaticStringFlag(Type holder, string name)
        {
            if (holder == null) return null;
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var prop = holder.GetProperty(name, S)?.GetGetMethod(true);
                if (prop != null && prop.ReturnType == typeof(string))
                    return (Func<string>)Delegate.CreateDelegate(typeof(Func<string>), prop);
                var fld = holder.GetField(name, S);
                if (fld != null && fld.FieldType == typeof(string))
                    return Expression.Lambda<Func<string>>(Expression.Field(null, fld)).Compile();
            }
            catch { }
            return null;
        }

        static Func<bool> InstanceBoolFlag(Type holder, string instanceProp, string flag)
        {
            if (holder == null) return null;
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var p = holder.GetProperty(instanceProp, S);
            if (p == null) return null;
            var flagProp = p.PropertyType.GetProperty(flag, I)?.GetGetMethod(true);
            if (flagProp == null || flagProp.ReturnType != typeof(bool)) return null;
            return () =>
            {
                var inst = p.GetValue(null);
                return inst != null && (bool)flagProp.Invoke(inst, null);
            };
        }

        static Func<bool> CompileStaticSubBool(Type holder, string staticMember, string subMember)
        {
            if (holder == null) return null;
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                MemberInfo m1 = (MemberInfo)holder.GetProperty(staticMember, S) ?? holder.GetField(staticMember, S);
                if (m1 == null) return null;
                Type t1 = m1 is PropertyInfo p1 ? p1.PropertyType : ((FieldInfo)m1).FieldType;
                MemberInfo m2 = (MemberInfo)t1.GetProperty(subMember, I) ?? t1.GetField(subMember, I);
                if (m2 == null) return null;
                Type t2 = m2 is PropertyInfo p2 ? p2.PropertyType : ((FieldInfo)m2).FieldType;
                if (t2 != typeof(bool)) return null;

                var v1 = Expression.Variable(t1, "o");
                Expression read1 = m1 is PropertyInfo pi1 ? (Expression)Expression.Property(null, pi1) : Expression.Field(null, (FieldInfo)m1);
                Expression read2 = m2 is PropertyInfo pi2 ? (Expression)Expression.Property(v1, pi2) : Expression.Field(v1, (FieldInfo)m2);
                var body = Expression.Block(
                    new[] { v1 },
                    Expression.Assign(v1, read1),
                    Expression.Condition(Expression.NotEqual(v1, Expression.Constant(null, t1)), read2, Expression.Constant(false)));
                return Expression.Lambda<Func<bool>>(body).Compile();
            }
            catch { return null; }
        }

        static Func<bool> CompileDirectLaunchJoining(Type directLaunchType)
        {
            if (directLaunchType == null) return null;
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var pBusy = directLaunchType.GetProperty("IsBusy", S);
                var fWatch = directLaunchType.GetField("watchConnection", S);
                if (pBusy == null || fWatch == null || pBusy.PropertyType != typeof(bool) || fWatch.FieldType != typeof(bool))
                    return null;
                var body = Expression.AndAlso(Expression.Property(null, pBusy), Expression.Field(null, fWatch));
                return Expression.Lambda<Func<bool>>(body).Compile();
            }
            catch { return null; }
        }

        static Func<GameObject, object> CompileStaticObjMethod(MethodInfo m)
        {
            if (m == null) return null;
            try
            {
                var p = Expression.Parameter(typeof(GameObject), "go");
                var body = Expression.Convert(Expression.Call(m, p), typeof(object));
                return Expression.Lambda<Func<GameObject, object>>(body, p).Compile();
            }
            catch { return null; }
        }

        static Func<object, T> CompileMemberGetter<T>(Type ownerType, string memberName)
        {
            if (ownerType == null) return null;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                MemberInfo mem = (MemberInfo)ownerType.GetProperty(memberName, I) ?? ownerType.GetField(memberName, I);
                if (mem == null) return null;
                var p = Expression.Parameter(typeof(object), "inst");
                var cast = Expression.Convert(p, ownerType);
                Expression access = mem is PropertyInfo pi ? (Expression)Expression.Property(cast, pi) : Expression.Field(cast, (FieldInfo)mem);
                if (access.Type != typeof(T)) access = Expression.Convert(access, typeof(T));
                return Expression.Lambda<Func<object, T>>(access, p).Compile();
            }
            catch { return null; }
        }

        static Func<T> CompileStaticFieldGetter<T>(FieldInfo fld)
        {
            if (fld == null) return null;
            try
            {
                Expression access = Expression.Field(null, fld);
                if (access.Type != typeof(T)) access = Expression.Convert(access, typeof(T));
                return Expression.Lambda<Func<T>>(access).Compile();
            }
            catch { return null; }
        }

        static Func<GameObject, bool, bool> CompilePublishDirect(MethodInfo m)
        {
            if (m == null || m.ReturnType != typeof(bool)) return null;
            try
            {
                var pGo = Expression.Parameter(typeof(GameObject), "go");
                var pEx = Expression.Parameter(typeof(bool), "exempt");
                var vReason = Expression.Variable(typeof(string), "reason");
                var call = Expression.Call(m, pGo, pEx, vReason);
                var body = Expression.Block(new[] { vReason }, call);
                return Expression.Lambda<Func<GameObject, bool, bool>>(body, pGo, pEx).Compile();
            }
            catch { return null; }
        }

        static Func<long, bool> CompileCaptureReservation(Type modType)
        {
            if (modType == null) return null;
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var pActors = modType.GetProperty("Actors", S);
                if (pActors == null) return null;
                var fCap = pActors.PropertyType.GetField("Captures", I);
                if (fCap == null) return null;
                var mHas = fCap.FieldType.GetMethod("HasReservation", I, null, new[] { typeof(long) }, null);
                if (mHas == null || mHas.ReturnType != typeof(bool)) return null;

                var pId = Expression.Parameter(typeof(long), "id");
                var vAct = Expression.Variable(pActors.PropertyType, "a");
                var vCap = Expression.Variable(fCap.FieldType, "c");
                var body = Expression.Block(
                    new[] { vAct, vCap },
                    Expression.Assign(vAct, Expression.Property(null, pActors)),
                    Expression.Condition(
                        Expression.Equal(vAct, Expression.Constant(null, pActors.PropertyType)),
                        Expression.Constant(false),
                        Expression.Block(
                            Expression.Assign(vCap, Expression.Field(vAct, fCap)),
                            Expression.Condition(
                                Expression.Equal(vCap, Expression.Constant(null, fCap.FieldType)),
                                Expression.Constant(false),
                                Expression.Call(vCap, mHas, pId)))));
                return Expression.Lambda<Func<long, bool>>(body, pId).Compile();
            }
            catch { return null; }
        }

        static Func<long, bool> CompileRequestKill(Type modType)
        {
            if (modType == null) return null;
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var pActors = modType.GetProperty("Actors", S);
                if (pActors == null) return null;
                var mKill = pActors.PropertyType.GetMethod("RequestKill", I, null, new[] { typeof(long) }, null);
                if (mKill == null || mKill.ReturnType != typeof(bool)) return null;

                var pId = Expression.Parameter(typeof(long), "id");
                var vAct = Expression.Variable(pActors.PropertyType, "a");
                var body = Expression.Block(
                    new[] { vAct },
                    Expression.Assign(vAct, Expression.Property(null, pActors)),
                    Expression.Condition(
                        Expression.Equal(vAct, Expression.Constant(null, pActors.PropertyType)),
                        Expression.Constant(false),
                        Expression.Call(vAct, mKill, pId)));
                return Expression.Lambda<Func<long, bool>>(body, pId).Compile();
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ Actor Ownership & Simulation

        /// <summary>True when offline, or when this peer simulates the rigidbody (Host/owner, not a kinematic remote replica).</summary>
        public static bool IsLocallySimulated(Rigidbody rb)
        {
            Poll();
            if (!_isCoop) return rb == null || !rb.isKinematic;
            if (!U.Alive(rb)) return false;
            var go = rb.gameObject;
            if (!U.Alive(go)) return false;
            if (_fnActorLinkOf != null && _fnLinkLocallyOwned != null)
            {
                try
                {
                    var link = _fnActorLinkOf(go);
                    if (link != null) return _fnLinkLocallyOwned(link);
                }
                catch { }
            }
            if (_isGuest && !IsGuestSnapshotReady) return false;
            return !rb.isKinematic;
        }

        /// <summary>True when offline, or when this peer owns/simulates the given actor GameObject.</summary>
        public static bool IsLocallySimulated(GameObject go)
        {
            Poll();
            if (!_isCoop) return true;
            if (!U.Alive(go)) return false;
            if (_fnActorLinkOf != null && _fnLinkLocallyOwned != null)
            {
                try
                {
                    var link = _fnActorLinkOf(go);
                    if (link != null) return _fnLinkLocallyOwned(link);
                }
                catch { }
            }
            if (_isGuest && !IsGuestSnapshotReady) return false;
            var rb = go.GetComponent<Rigidbody>();
            return rb != null ? !rb.isKinematic : _isHost;
        }

        /// <summary>True when the actor is already registered in Lycoreia's live ActorTable.</summary>
        public static bool IsNetworkRegistered(GameObject go)
        {
            Poll();
            if (!_isCoop || !U.Alive(go) || _fnActorLinkOf == null) return false;
            try { return _fnActorLinkOf(go) != null; }
            catch { return false; }
        }

        /// <summary>True when a remote peer is currently holding this actor in their vacpack or holds a Host capture reservation on it.</summary>
        public static bool IsHeldByRemotePlayer(GameObject go)
        {
            Poll();
            if (!_isCoop || !U.Alive(go) || _fnActorLinkOf == null) return false;
            try
            {
                var link = _fnActorLinkOf(go);
                if (link == null) return false;

                if (_fnLinkEntry != null && _fnEntryHeldByOwner != null && _fnEntryOwner != null)
                {
                    var entry = _fnLinkEntry(link);
                    if (entry != null && _fnEntryHeldByOwner(entry))
                    {
                        string owner = _fnEntryOwner(entry) ?? "";
                        string me = _fnLocalId != null ? (_fnLocalId() ?? "") : "";
                        if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, me, StringComparison.Ordinal))
                            return true;
                    }
                }

                if (_isHost && _fnLinkId != null && _fnHasCaptureReservation != null)
                {
                    long id = _fnLinkId(link);
                    if (id != 0L && _fnHasCaptureReservation(id))
                        return true;
                }
            }
            catch { }
            return false;
        }

        // ------------------------------------------------------------------ Spawn Authority & Lifecycle

        /// <summary>
        /// True when offline, or when this peer has spawn authority for <paramref name="pos"/>.
        /// Classic Island is strictly Host-only (prevents duplicate spawns &amp; Guest HostSpawnBudget storms).
        /// Outside Classic Island, Guests never claim authority before snapshot completion or when no player is within Lycoreia's 120 m leader range.
        /// </summary>
        public static bool IsSpawnAuthority(Vector3 pos)
        {
            Poll();
            if (!_isCoop) return true;
            if (ClassicIsland.IsInOffshoreZone(pos)) return _isHost;
            if (_isGuest && !IsGuestSnapshotReady) return false;
            if (_fnSpawnLeader != null)
            {
                try
                {
                    // Lycoreia SpawnLeader returns true on BOTH peers when zero players are within 120 m;
                    // fall back to Host-only in that empty-range case so Guest never spawns uncoordinated actors.
                    if (_isGuest && DistToNearestPlayer(pos) > LycoreiaLeaderRange) return false;
                    return _fnSpawnLeader(pos);
                }
                catch { }
            }
            return _isHost;
        }

        /// <summary>Publishes an actor instantiated via GameModel/InstantiateActorFromModel to the co-op session (idempotent &amp; apply-guarded).</summary>
        public static void AnnounceSpawn(GameObject go)
        {
            Poll();
            if (!_isCoop || !U.Alive(go)) return;
            if (IsApplyingNetworkState) return;
            if (_isGuest && !IsGuestSnapshotReady) return;
            if (IsNetworkRegistered(go)) return;

            if (_hasLycoreia && _fnPublishDirect != null)
            {
                try { _fnPublishDirect(go, _isGuest); }
                catch { }
                return;
            }

            if (_fnAnnounce == null && _hasSr2mp)
            {
                try
                {
                    foreach (var m in MelonMod.RegisteredMelons)
                    {
                        var asm = m.MelonAssembly?.Assembly;
                        if (asm == null || !string.Equals(asm.GetName().Name, "SR2MP", StringComparison.OrdinalIgnoreCase)) continue;
                        var globals = asm.GetType("SR2MP.GlobalVariables");
                        var mgr = globals?.GetField("ActorManager", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null);
                        var reg = mgr?.GetType().GetMethod("RegisterSpawnOverNetwork", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(GameObject) }, null);
                        if (reg != null && reg.ReturnType == typeof(void))
                            _fnAnnounce = (Action<GameObject>)Delegate.CreateDelegate(typeof(Action<GameObject>), mgr, reg);
                        break;
                    }
                }
                catch { }
            }
            if (_fnAnnounce == null) return;
            bool incDepth = _isGuest && _fldVacExpelDepth != null;
            int prevDepth = 0;
            if (incDepth)
            {
                try { prevDepth = (int)(_fldVacExpelDepth.GetValue(null) ?? 0); _fldVacExpelDepth.SetValue(null, prevDepth + 1); }
                catch { incDepth = false; }
            }
            try { _fnAnnounce(go); }
            catch { }
            finally
            {
                if (incDepth) try { _fldVacExpelDepth.SetValue(null, prevDepth); } catch { }
            }
        }

        /// <summary>
        /// Destroys a scene/shared actor safely across co-op peers:
        /// Host uses Lycoreia HostConsumeDepth so foreign-owned actors broadcast ActorDestroy to all peers;
        /// Guest routes foreign-owned actors through Lycoreia ActorSync.RequestKill instead of getting silently suppressed.
        /// </summary>
        public static void DestroySharedActor(GameObject go, string source, bool okForNonNetwork = false)
        {
            if (!U.Alive(go)) return;
            Poll();

            if (_isCoop && _hasLycoreia && _isGuest && _fnActorLinkOf != null && _fnLinkLocallyOwned != null && _fnLinkId != null && _fnRequestKill != null)
            {
                try
                {
                    var link = _fnActorLinkOf(go);
                    if (link != null && !_fnLinkLocallyOwned(link))
                    {
                        long id = _fnLinkId(link);
                        if (id != 0L) _fnRequestKill(id);
                        return;
                    }
                }
                catch { }
            }

            bool incHost = _isCoop && _isHost && _fldHostConsumeDepth != null;
            int prevDepth = 0;
            if (incHost)
            {
                try { prevDepth = (int)(_fldHostConsumeDepth.GetValue(null) ?? 0); _fldHostConsumeDepth.SetValue(null, prevDepth + 1); }
                catch { incHost = false; }
            }
            try { Destroyer.DestroyActor(go, source, okForNonNetwork); }
            finally
            {
                if (incHost) try { _fldHostConsumeDepth.SetValue(null, prevDepth); } catch { }
            }
        }

        /// <summary>
        /// Destroys the swapped fruit on Phase Lemon trigger.
        /// Calls DestroySharedActor BEFORE marking ResourceCycle ROTTEN so Lycoreia's DestroyActorHook
        /// does not short-circuit into local-only rotten cleanup and skip broadcasting HostConsume/RequestKill!
        /// </summary>
        public static void DestroyPhaseFruit(GameObject go)
        {
            if (!U.Alive(go)) return;
            if (IsHeldByRemotePlayer(go)) return;
            DestroySharedActor(go, "ClassicSlimes.LemonPhasor", false);
            try
            {
                if (U.Alive(go))
                {
                    var rc = go.GetComponent<ResourceCycle>();
                    if (rc != null && rc._model != null) rc._model.state = ResourceCycle.State.ROTTEN;
                }
            }
            catch { }
        }

        /// <summary>True when held by the local player's vacpack (works on Host, predicted Guest, and ownership-transferred Guest; rejects remote-held actors).</summary>
        public static bool IsHeldByLocalVac(Vacuumable vac)
        {
            if (!U.Alive(vac) || !vac.IsHeld()) return false;
            Poll();
            if (!_isCoop) return true;

            try
            {
                var go = vac.gameObject;
                if (!U.Alive(go)) return false;
                if (IsHeldByRemotePlayer(go)) return false;

                var sc = SceneContext.Instance;
                var ps = sc != null ? sc.PlayerState : null;
                var vi = ps != null ? ps.VacuumItem : null;
                if (vi == null)
                {
                    var pl = U.Player;
                    if (U.Alive(pl))
                    {
                        var pic = pl.GetComponent<PlayerItemController>();
                        if (pic != null) vi = pic._vacuumItem;
                    }
                }
                if (vi == null) return false;

                if (U.Alive(vi._held))
                    return vi._held.Pointer == go.Pointer;
                if (vac.Size == VacuumableSize.LARGE) return false;

                if (_fnActorLinkOf != null && _fnLinkLocalVacPred != null && _fnLinkLocallyOwned != null)
                {
                    var link = _fnActorLinkOf(go);
                    if (link != null)
                    {
                        if (_fnLinkLocalVacPred(link)) return true;
                        if (!_fnLinkLocallyOwned(link)) return false;
                    }
                }
                return vi._vacPressed && vi._vacMode == VacuumItem.VacMode.VAC && U.DistToPlayer(vac.transform.position) < Mathf.Max(8f, vi.MaxVacDist + 2f);
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ Remote Players & Island Proximity

        static int GetLocalSceneGroup()
        {
            if (_fnLocalSceneGroup == null) return -1;
            try { return _fnLocalSceneGroup(); }
            catch { return -1; }
        }

        static bool TryGetRemoteAvatarPosition(object av, int localScene, out GameObject root, out Vector3 pos)
        {
            root = null;
            pos = Vector3.zero;
            if (av == null) return false;
            try
            {
                if (_fnAvatarHasState != null && !_fnAvatarHasState(av)) return false;
                if (_fnAvatarSceneGroup != null && localScene >= 0)
                {
                    int avScene = _fnAvatarSceneGroup(av);
                    if (avScene >= 0 && avScene != localScene) return false;
                }

                var r = _fnAvatarRoot != null ? _fnAvatarRoot(av) : null;
                if (U.Alive(r) && r.activeInHierarchy)
                {
                    var avTr = _fnAvatarTransform != null ? _fnAvatarTransform(av) : null;
                    var tr = U.Alive(avTr) ? avTr : r.transform;
                    if (U.Alive(tr))
                    {
                        var p = tr.position;
                        if (float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z))
                        {
                            root = r;
                            pos = p;
                            return true;
                        }
                    }
                }

                if (_fnAvatarMapPos != null)
                {
                    var mp = _fnAvatarMapPos(av);
                    if (float.IsFinite(mp.x) && float.IsFinite(mp.y) && float.IsFinite(mp.z))
                    {
                        root = U.Alive(r) ? r : null;
                        pos = mp;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>Nearest active player (local player or same-SceneGroup remote co-op avatar) to <paramref name="pos"/>.</summary>
        public static GameObject NearestPlayer(Vector3 pos, out Vector3 playerPos, out float dist)
        {
            var local = U.Player;
            GameObject best = U.Alive(local) ? local : null;
            if (best != null)
            {
                playerPos = best.transform.position;
                dist = Vector3.Distance(pos, playerPos);
            }
            else
            {
                playerPos = pos;
                dist = float.MaxValue;
            }

            Poll();
            if (!_isCoop || _fnAvatarsAll == null) return best;

            try
            {
                var dict = _fnAvatarsAll();
                if (dict != null && dict.Count > 0)
                {
                    int localScene = GetLocalSceneGroup();
                    foreach (var av in dict.Values)
                    {
                        if (!TryGetRemoteAvatarPosition(av, localScene, out var root, out var rp)) continue;
                        float d = Vector3.Distance(pos, rp);
                        if (d < dist)
                        {
                            dist = d;
                            playerPos = rp;
                            best = root;
                        }
                    }
                }
            }
            catch { }

            return best;
        }

        public static Vector3 NearestPlayerPos(Vector3 pos)
        {
            NearestPlayer(pos, out var playerPos, out _);
            return playerPos;
        }

        public static float DistToNearestPlayer(Vector3 pos)
        {
            NearestPlayer(pos, out _, out float dist);
            return dist;
        }

        /// <summary>True when at least one remote co-op player in the current SceneGroup is within <paramref name="radius"/> of <paramref name="center"/>.</summary>
        public static bool IsRemotePlayerNear(Vector3 center, float radius)
        {
            Poll();
            if (!_isCoop || _fnAvatarsAll == null || radius <= 0f) return false;
            float r2 = radius * radius;
            try
            {
                var dict = _fnAvatarsAll();
                if (dict == null || dict.Count == 0) return false;
                int localScene = GetLocalSceneGroup();
                foreach (var av in dict.Values)
                {
                    if (!TryGetRemoteAvatarPosition(av, localScene, out _, out var rp)) continue;
                    if ((rp - center).sqrMagnitude <= r2) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>True when a remote co-op player in the current SceneGroup (ConservatoryFields) is currently on Classic Island.</summary>
        public static bool IsRemotePlayerNearIsland()
        {
            Poll();
            if (!_isCoop || !ClassicIsland.Built || _fnAvatarsAll == null) return false;
            try
            {
                var dict = _fnAvatarsAll();
                if (dict == null || dict.Count == 0) return false;
                int localScene = GetLocalSceneGroup();
                foreach (var av in dict.Values)
                {
                    if (!TryGetRemoteAvatarPosition(av, localScene, out _, out var rp)) continue;
                    if (ClassicIsland.IsOnIsland(rp)) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>True when either the local player OR any same-SceneGroup remote co-op player is on Classic Island.</summary>
        public static bool IsAnyPlayerOnIsland() =>
            ClassicIsland.IsPlayerOnIsland() || IsRemotePlayerNearIsland();
    }
}
