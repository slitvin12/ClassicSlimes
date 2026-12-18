using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppInterop.Runtime;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>
    /// SlimeFace.ExpressionFaces is an IL2CPP array of the value type SlimeExpressionFace, which Il2CppInterop
    /// mis-exposes as a reference array. These helpers read/write the elements through raw memory.
    /// </summary>
    public static unsafe class Faces
    {
        static bool _init, _valid;
        static int _elem, _offEx, _offEyes, _offMouth;

        static void Init()
        {
            if (_init) return;
            _init = true;
            var cls = Il2CppClassPointerStore<SlimeExpressionFace>.NativeClassPtr;
            if (cls == IntPtr.Zero) { ClassicSlimesMod.Log.Error("[faces] SlimeExpressionFace native class missing"); return; }
            var fEx = IL2CPP.GetIl2CppField(cls, "SlimeExpression");
            var fEyes = IL2CPP.GetIl2CppField(cls, "Eyes");
            var fMouth = IL2CPP.GetIl2CppField(cls, "Mouth");
            if (fEx == IntPtr.Zero || fEyes == IntPtr.Zero || fMouth == IntPtr.Zero)
            {
                ClassicSlimesMod.Log.Error("[faces] SlimeExpressionFace field layout changed — raw face access disabled");
                return;
            }
            uint align = 0;
            _elem = (int)IL2CPP.il2cpp_class_value_size(cls, ref align);
            int hdr = 2 * IntPtr.Size; // value-type field offsets include the boxed object header
            _offEx = (int)IL2CPP.il2cpp_field_get_offset(fEx) - hdr;
            _offEyes = (int)IL2CPP.il2cpp_field_get_offset(fEyes) - hdr;
            _offMouth = (int)IL2CPP.il2cpp_field_get_offset(fMouth) - hdr;
            _valid = _elem > 0
                && _offEx >= 0 && _offEx + 4 <= _elem
                && _offEyes >= 0 && _offEyes + IntPtr.Size <= _elem
                && _offMouth >= 0 && _offMouth + IntPtr.Size <= _elem;
            ClassicSlimesMod.Log.Msg($"[faces] valid={_valid} elem={_elem} ex={_offEx} eyes={_offEyes} mouth={_offMouth}");
        }

        static IntPtr Arr(SlimeFace f)
        {
            if (!U.Alive(f)) return IntPtr.Zero;
            var a = f.ExpressionFaces;
            return a == null ? IntPtr.Zero : a.Pointer;
        }

        static int Len(IntPtr arr)
        {
            if (arr == IntPtr.Zero) return 0;
            long len = *(long*)(arr + 3 * IntPtr.Size);
            return len > 0 && len <= 4096 ? (int)len : 0;
        }
        static IntPtr Elem(IntPtr arr, int i) => arr + 4 * IntPtr.Size + i * _elem;

        static Material M(IntPtr p) => p == IntPtr.Zero ? null : new Material(p);

        public static List<(SlimeFace.SlimeExpression, Material, Material)> Read(SlimeFace f)
        {
            Init();
            var r = new List<(SlimeFace.SlimeExpression, Material, Material)>();
            if (f == null || !_valid) return r;
            var arr = Arr(f);
            int n = Len(arr);
            for (int i = 0; i < n; i++)
            {
                var e = Elem(arr, i);
                r.Add(((SlimeFace.SlimeExpression)(*(int*)(e + _offEx)), M(*(IntPtr*)(e + _offEyes)), M(*(IntPtr*)(e + _offMouth))));
            }
            return r;
        }

        static void Set(IntPtr arr, IntPtr addr, Material m) =>
            IL2CPP.il2cpp_gc_wbarrier_set_field(arr, addr, !U.Alive(m) ? IntPtr.Zero : m.Pointer);

        /// <summary>Clones a face and remaps every eye/mouth material (null func or null result keeps the original).
        /// Results are cached per source material so shared materials stay shared.</summary>
        public static SlimeFace Clone(SlimeFace src, string name, Func<Material, Material> eyes, Func<Material, Material> mouth)
        {
            Init();
            if (src == null || !_valid) return null;
            var f = Object.Instantiate(src);
            f.name = name;
            f.hideFlags |= HideFlags.HideAndDontSave;
            var arr = Arr(f);
            int n = Len(arr);
            var ce = new Dictionary<IntPtr, (Material Mat, IntPtr Ptr)>();
            var cm = new Dictionary<IntPtr, (Material Mat, IntPtr Ptr)>();
            var srcE = new Material[n];
            var srcM = new Material[n];
            var curE = new Material[n];
            var curM = new Material[n];
            for (int i = 0; i < n; i++)
            {
                var e = Elem(arr, i);
                srcE[i] = M(*(IntPtr*)(e + _offEyes));
                srcM[i] = M(*(IntPtr*)(e + _offMouth));
            }
            int srcNullE = 0, srcNullM = 0;
            for (int i = 0; i < n; i++)
            {
                var e = Elem(arr, i);
                if (*(IntPtr*)(e + _offEyes) == IntPtr.Zero) srcNullE++;
                if (*(IntPtr*)(e + _offMouth) == IntPtr.Zero) srcNullM++;
                curE[i] = Remap(arr, e + _offEyes, srcE[i], eyes, ce);
                curM[i] = Remap(arr, e + _offMouth, srcM[i], mouth, cm);
            }
            // a null slot renders with Unity's magenta error material: fill gaps with the HAPPY (default) eyes / mouth,
            // falling back to the first real ones
            Material firstE = null, fillSrcE = null;
            for (int i = 0; i < n; i++)
            {
                var e = Elem(arr, i);
                if ((SlimeFace.SlimeExpression)(*(int*)(e + _offEx)) != SlimeFace.SlimeExpression.HAPPY) continue;
                firstE = curE[i];
                fillSrcE = srcE[i];
            }
            for (int i = 0; i < n; i++)
            {
                if (firstE == null) firstE = curE[i];
                if (fillSrcE == null) fillSrcE = srcE[i];
            }
            // stock faces leave the mouth of a few expressions empty on purpose: SR2 then keeps animating an *instance*
            // of the current mouth and destroys it afterwards. Filling those slots with our shared mouth made the game
            // destroy the shared material (magenta mouths), so empty mouth slots stay empty.
            for (int i = 0; i < n; i++) { if (srcE[i] == null) srcE[i] = fillSrcE; }
            int filled = 0;
            for (int i = 0; i < n; i++)
            {
                var e = Elem(arr, i);
                if (*(IntPtr*)(e + _offEyes) == IntPtr.Zero && firstE != null)
                {
                    Set(arr, e + _offEyes, firstE);
                    curE[i] = firstE;
                    filled++;
                }
            }
            ClassicSlimesMod.Log.Msg($"[faces] {name}: {n} expressions, source null eyes/mouths {srcNullE}/{srcNullM}, filled {filled}, new mats {ce.Count}/{cm.Count}");
            f.UpdateCache();
            _regs.Add(new Reg { Face = f, Name = name, Eyes = eyes, Mouth = mouth, SrcE = srcE, SrcM = srcM, CurE = curE, CurM = curM, CE = ce, CM = cm });
            return f;
        }

        static readonly List<Material> _exprPinned = new();

        /// <summary>Clones a face and remaps each expression's eye/mouth material keyed by (sourcePointer, expression).</summary>
        public static SlimeFace CloneByExpr(SlimeFace src, string name,
            Func<SlimeFace.SlimeExpression, Material, Material> eyes,
            Func<SlimeFace.SlimeExpression, Material, Material> mouth)
        {
            Init();
            if (!U.Alive(src) || !_valid) return null;
            var f = Object.Instantiate(src);
            f.name = name;
            f.hideFlags |= HideFlags.HideAndDontSave;
            var arr = Arr(f);
            int n = Len(arr);
            var ce = new Dictionary<(IntPtr, SlimeFace.SlimeExpression), (Material Mat, IntPtr Ptr)>();
            var cm = new Dictionary<(IntPtr, SlimeFace.SlimeExpression), (Material Mat, IntPtr Ptr)>();
            var exprs = new SlimeFace.SlimeExpression[n];
            var srcE = new Material[n];
            var srcM = new Material[n];
            var curE = new Material[n];
            var curM = new Material[n];
            Material happyEye = null, anyEye = null, happySrcEye = null, anySrcEye = null;
            for (int i = 0; i < n; i++)
            {
                var e = Elem(arr, i);
                var ex = (SlimeFace.SlimeExpression)(*(int*)(e + _offEx));
                exprs[i] = ex;
                IntPtr pe = *(IntPtr*)(e + _offEyes);
                var se = M(pe);
                srcE[i] = se;
                if (pe != IntPtr.Zero && eyes != null)
                {
                    if (!ce.TryGetValue((pe, ex), out var entry))
                    {
                        var me = U.Alive(se) ? eyes(ex, se) : null;
                        if (U.Alive(me)) { Mat.Track(me); Protected.Add(me.Pointer); _exprPinned.Add(me); }
                        entry = (me, U.Alive(me) ? me.Pointer : IntPtr.Zero);
                        ce[(pe, ex)] = entry;
                    }
                    if (U.Alive(entry.Mat))
                    {
                        Set(arr, e + _offEyes, entry.Mat);
                        curE[i] = entry.Mat;
                        if (ex == SlimeFace.SlimeExpression.HAPPY) { happyEye = entry.Mat; happySrcEye = se; }
                        if (anyEye == null) { anyEye = entry.Mat; anySrcEye = se; }
                    }
                    else curE[i] = se;
                }
                else if (pe != IntPtr.Zero)
                {
                    curE[i] = se;
                    if (ex == SlimeFace.SlimeExpression.HAPPY) { happyEye = se; happySrcEye = se; }
                    if (anyEye == null) { anyEye = se; anySrcEye = se; }
                }
                IntPtr pm = *(IntPtr*)(e + _offMouth);
                var sm = M(pm);
                srcM[i] = sm;
                if (pm != IntPtr.Zero && mouth != null)
                {
                    if (!cm.TryGetValue((pm, ex), out var entry))
                    {
                        var mm = U.Alive(sm) ? mouth(ex, sm) : null;
                        if (U.Alive(mm)) { Mat.Track(mm); Protected.Add(mm.Pointer); _exprPinned.Add(mm); }
                        entry = (mm, U.Alive(mm) ? mm.Pointer : IntPtr.Zero);
                        cm[(pm, ex)] = entry;
                    }
                    if (U.Alive(entry.Mat)) { Set(arr, e + _offMouth, entry.Mat); curM[i] = entry.Mat; }
                    else curM[i] = sm;
                }
                else if (pm != IntPtr.Zero) curM[i] = sm;
            }
            var fillEye = happyEye != null ? happyEye : anyEye;
            var fillSrcEye = happySrcEye != null ? happySrcEye : anySrcEye;
            if (fillEye != null)
            {
                for (int i = 0; i < n; i++)
                {
                    var e = Elem(arr, i);
                    if (*(IntPtr*)(e + _offEyes) == IntPtr.Zero)
                    {
                        Set(arr, e + _offEyes, fillEye);
                        curE[i] = fillEye;
                        if (srcE[i] == null) srcE[i] = fillSrcEye;
                    }
                }
            }
            f.UpdateCache();
            _regs.Add(new Reg
            {
                Face = f, Name = name,
                EyesByExpr = eyes, MouthByExpr = mouth, Exprs = exprs,
                SrcE = srcE, SrcM = srcM, CurE = curE, CurM = curM,
                CEByExpr = ce, CMByExpr = cm
            });
            return f;
        }

        // ------------------------------------------------------------------ self-heal
        // Something in the game occasionally destroys cloned face materials (seen with mouthHappy clones); a destroyed
        // slot renders with the magenta error material. Every 2 s the registered faces are checked and dead slots are
        // re-created from their source material.
        sealed class Reg
        {
            public SlimeFace Face; public string Name;
            public Func<Material, Material> Eyes, Mouth;
            public Func<SlimeFace.SlimeExpression, Material, Material> EyesByExpr, MouthByExpr;
            public SlimeFace.SlimeExpression[] Exprs;
            public Material[] SrcE, SrcM, CurE, CurM;
            public Dictionary<IntPtr, (Material Mat, IntPtr Ptr)> CE, CM;
            public Dictionary<(IntPtr, SlimeFace.SlimeExpression), (Material Mat, IntPtr Ptr)> CEByExpr, CMByExpr;
        }
        static readonly List<Reg> _regs = new();
        /// <summary>Native pointers of the eye/mouth materials made for our faces (see DestroyGuard).</summary>
        public static readonly HashSet<IntPtr> Protected = new();
        public static int Healed;
        static readonly HashSet<string> _healLogged = new();

        /// <summary>Number of destroyed materials among the ones made for the registered faces (diagnostics).</summary>
        public static int DeadCount()
        {
            int d = 0;
            foreach (var r in _regs)
            {
                if (r.CE != null) foreach (var entry in r.CE.Values) if (!ReferenceEquals(entry.Mat, null) && !U.Alive(entry.Mat)) d++;
                if (r.CM != null) foreach (var entry in r.CM.Values) if (!ReferenceEquals(entry.Mat, null) && !U.Alive(entry.Mat)) d++;
                if (r.CEByExpr != null) foreach (var entry in r.CEByExpr.Values) if (!ReferenceEquals(entry.Mat, null) && !U.Alive(entry.Mat)) d++;
                if (r.CMByExpr != null) foreach (var entry in r.CMByExpr.Values) if (!ReferenceEquals(entry.Mat, null) && !U.Alive(entry.Mat)) d++;
            }
            return d;
        }

        public static bool IsOurs(SlimeFace f)
        {
            if (!U.Alive(f)) return false;
            var p = f.Pointer;
            foreach (var r in _regs) if (U.Alive(r.Face) && r.Face.Pointer == p) return true;
            return false;
        }

        static bool Alive(Material m) => U.Alive(m);

        public static void Tick()
        {
            if (!_valid) return;
            foreach (var r in _regs)
            {
                if (!U.Alive(r.Face)) continue;
                var arr = Arr(r.Face);
                int n = Math.Min(Len(arr), r.SrcE.Length);
                bool changed = false;
                if (r.CEByExpr != null)
                {
                    for (int i = 0; i < n; i++)
                    {
                        var e = Elem(arr, i);
                        var ex = r.Exprs != null && i < r.Exprs.Length ? r.Exprs[i] : SlimeFace.SlimeExpression.HAPPY;
                        changed |= HealByExpr(arr, e + _offEyes, ex, r.SrcE[i], ref r.CurE[i], r.EyesByExpr, r.CEByExpr, r.Name + ".eyes");
                        changed |= HealByExpr(arr, e + _offMouth, ex, r.SrcM[i], ref r.CurM[i], r.MouthByExpr, r.CMByExpr, r.Name + ".mouth");
                    }
                }
                else
                {
                    for (int i = 0; i < n; i++)
                    {
                        var e = Elem(arr, i);
                        changed |= Heal(arr, e + _offEyes, r.SrcE[i], ref r.CurE[i], r.Eyes, r.CE, r.Name + ".eyes");
                        changed |= Heal(arr, e + _offMouth, r.SrcM[i], ref r.CurM[i], r.Mouth, r.CM, r.Name + ".mouth");
                    }
                }
                if (changed) r.Face.UpdateCache();
            }
        }

        static bool HealByExpr(IntPtr arr, IntPtr addr, SlimeFace.SlimeExpression ex, Material src, ref Material curTracked,
            Func<SlimeFace.SlimeExpression, Material, Material> fn,
            Dictionary<(IntPtr, SlimeFace.SlimeExpression), (Material Mat, IntPtr Ptr)> cache, string what)
        {
            var cur = *(IntPtr*)addr;
            if (cur != IntPtr.Zero && Alive(curTracked) && curTracked.Pointer == cur) return false;
            if (cur == IntPtr.Zero && !Alive(src)) return false;
            if (cur != IntPtr.Zero)
            {
                var live = M(cur);
                if (Alive(live)) { curTracked = live; return false; }
            }
            Material m = null;
            if (Alive(src))
            {
                var key = (src.Pointer, ex);
                if (cache.TryGetValue(key, out var entry))
                {
                    if (Alive(entry.Mat)) m = entry.Mat;
                    else
                    {
                        if (entry.Ptr != IntPtr.Zero) Protected.Remove(entry.Ptr);
                        cache.Remove(key);
                    }
                }
                if (m == null)
                {
                    try { m = fn != null ? fn(ex, src) : src; } catch (Exception exx) { ClassicSlimesMod.Log.Warning("[faces] heal: " + exx.Message); }
                    if (Alive(m) && fn != null)
                    {
                        cache[key] = (m, m.Pointer);
                        Mat.Track(m);
                        Protected.Add(m.Pointer);
                        _exprPinned.Add(m);
                    }
                }
            }
            if (!Alive(m)) return false;
            Set(arr, addr, m);
            curTracked = m;
            Healed++;
            if (_healLogged.Add(what + m.name)) ClassicSlimesMod.Log.Msg($"[faces] healed {what} slot ({(cur == IntPtr.Zero ? "empty" : "destroyed material")}) -> {m.name}");
            return true;
        }

        static bool Heal(IntPtr arr, IntPtr addr, Material src, ref Material curTracked, Func<Material, Material> fn, Dictionary<IntPtr, (Material Mat, IntPtr Ptr)> cache, string what)
        {
            var cur = *(IntPtr*)addr;
            // Fast zero-alloc check: if slot pointer matches our live tracked Material, nothing to do
            if (cur != IntPtr.Zero && Alive(curTracked) && curTracked.Pointer == cur) return false;
            // Intentionally empty slot (e.g. stock empty mouth) with no source material
            if (cur == IntPtr.Zero && !Alive(src)) return false;
            if (cur != IntPtr.Zero)
            {
                var live = M(cur);
                if (Alive(live)) { curTracked = live; return false; }
            }
            Material m = null;
            if (Alive(src))
            {
                IntPtr srcPtr = src.Pointer;
                if (cache.TryGetValue(srcPtr, out var entry))
                {
                    if (Alive(entry.Mat)) m = entry.Mat;
                    else
                    {
                        if (entry.Ptr != IntPtr.Zero) Protected.Remove(entry.Ptr);
                        cache.Remove(srcPtr);
                    }
                }
                if (m == null)
                {
                    try { m = fn != null ? fn(src) : src; } catch (Exception ex) { ClassicSlimesMod.Log.Warning("[faces] heal: " + ex.Message); }
                    if (Alive(m) && fn != null)
                    {
                        cache[srcPtr] = (m, m.Pointer);
                        Mat.Track(m);
                        Protected.Add(m.Pointer);
                    }
                }
            }
            if (!Alive(m)) return false;
            Set(arr, addr, m);
            curTracked = m;
            Healed++;
            if (_healLogged.Add(what + m.name)) ClassicSlimesMod.Log.Msg($"[faces] healed {what} slot ({(cur == IntPtr.Zero ? "empty" : "destroyed material")}) -> {m.name}");
            return true;
        }

        static Material Remap(IntPtr arr, IntPtr addr, Material src, Func<Material, Material> fn, Dictionary<IntPtr, (Material Mat, IntPtr Ptr)> cache)
        {
            if (!Alive(src)) return null;
            if (fn == null) return src;
            IntPtr p = src.Pointer;
            if (!cache.TryGetValue(p, out var entry))
            {
                Material nm;
                try { nm = fn(src); } catch (Exception ex) { ClassicSlimesMod.Log.Warning("[faces] remap: " + ex.Message); nm = null; }
                entry = (nm, Alive(nm) ? nm.Pointer : IntPtr.Zero);
                cache[p] = entry;
            }
            if (Alive(entry.Mat))
            {
                Mat.Track(entry.Mat);
                Protected.Add(entry.Mat.Pointer);
                Set(arr, addr, entry.Mat);
                return entry.Mat;
            }
            return src;
        }
    }
}
