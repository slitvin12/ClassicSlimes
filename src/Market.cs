using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CottonLibrary;
using HarmonyLib;
using Il2Cpp;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.UI;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ClassicSlimes
{
    /// <summary>Plort market of the classic plorts: makes room on the board (vanilla has 25 slots, CottonForge trims the
    /// rest) + dev info (prices, board slots, board layout dump).</summary>
    public static class Market
    {
        internal static string LastGrow = "not run";

        sealed class ArcSample
        {
            public float[] X;
            public float[] Z;
            public Quaternion[] Rot;
            public float BoardW;
            public float Scale;
            public bool NeedsApply;
        }
        static readonly Dictionary<IntPtr, ArcSample> Arcs = new();

        internal static void ClearSession()
        {
            Arcs.Clear();
            LastGrow = "not run";
        }

        static void SampleArc(ArcSample arc, float x, out float z, out Quaternion rot)
        {
            int n = arc?.X != null ? arc.X.Length : 0;
            if (n <= 0) { z = 0f; rot = Quaternion.identity; return; }
            if (n == 1) { z = arc.Z[0]; rot = arc.Rot[0]; return; }
            int k = 0;
            while (k < n - 2 && x > arc.X[k + 1]) k++;
            float dx = arc.X[k + 1] - arc.X[k];
            float t = Math.Abs(dx) > 1e-4f ? (x - arc.X[k]) / dx : 0f;
            rot = Quaternion.SlerpUnclamped(arc.Rot[k], arc.Rot[k + 1], t);
            if (n == 2)
            {
                z = Mathf.LerpUnclamped(arc.Z[0], arc.Z[1], t);
                return;
            }
            int i0 = k == 0 ? 0 : (k >= n - 2 ? n - 3 : (t < 0.5f ? k - 1 : k));
            int i1 = i0 + 1, i2 = i0 + 2;
            float x0 = arc.X[i0], x1 = arc.X[i1], x2 = arc.X[i2];
            float d0 = (x0 - x1) * (x0 - x2);
            float d1 = (x1 - x0) * (x1 - x2);
            float d2 = (x2 - x0) * (x2 - x1);
            if (Mathf.Abs(d0) <= 1e-4f || Mathf.Abs(d1) <= 1e-4f || Mathf.Abs(d2) <= 1e-4f)
            {
                z = Mathf.LerpUnclamped(arc.Z[k], arc.Z[k + 1], t);
                return;
            }
            float l0 = (x - x1) * (x - x2) / d0;
            float l1 = (x - x0) * (x - x2) / d1;
            float l2 = (x - x0) * (x - x1) / d2;
            float zInterp = arc.Z[i0] * l0 + arc.Z[i1] * l1 + arc.Z[i2] * l2;
            z = float.IsFinite(zInterp) ? zInterp : Mathf.LerpUnclamped(arc.Z[k], arc.Z[k + 1], t);
        }

        internal static void ApplyArcAfterLayout(MarketUI ui)
        {
            if (ui == null || ui.pricesPanels == null || !Arcs.TryGetValue(ui.Pointer, out var arc) || !arc.NeedsApply) return;
            Arcs.Remove(ui.Pointer);
            try
            {
                var grt = ui.pricesPanelGroup != null ? ui.pricesPanelGroup.GetComponent<RectTransform>() : null;
                if (grt != null) UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(grt);
                float grtW = grt != null && grt.rect.width > 100f ? grt.rect.width : arc.BoardW;
                foreach (var e in ui.pricesPanels)
                {
                    var rtP = e?.panel != null ? e.panel.GetComponent<RectTransform>() : null;
                    if (rtP == null) continue;
                    // Map panel center X from PricesPanelsGroup space into MainPanel [0..BoardW] space.
                    float xInBoard = arc.BoardW * 0.5f + (rtP.anchoredPosition.x - grtW * 0.5f) * arc.Scale;
                    SampleArc(arc, xInBoard, out float z, out var rot);
                    var ap3 = rtP.anchoredPosition3D;
                    ap3.z = z;
                    rtP.anchoredPosition3D = ap3;
                    rtP.localRotation = rot;
                }
            }
            catch (Exception e) { MelonLoader.MelonLogger.Warning("[ClassicSlimes] market arc postfix: " + e.Message); }
        }

        /// <summary>Runs before MarketUI.Start (and before CottonForge's trim): the board is a horizontal row of
        /// PricesPanel columns (one-column grids of square cells inside a ~276 px tall visible glass aperture); vanilla
        /// uses 9 of the 10 columns, with the center two columns capped at 2 cells so the 3D deposit chute never blocks
        /// them. Expands horizontally (enabling PricesPanel10, and cloning 1–2 extra columns for 29–34 plorts with
        /// slightly smaller square cells and tighter HorizontalLayoutGroup spacing) while keeping EVERY column at max
        /// 3 rows (never overflowing the bottom bezel!) and capping every column over the center 3D chute to 2 rows.</summary>
        internal static void Grow(MarketUI ui)
        {
            if (ui == null || ui._config == null || ui._config._plorts == null || ui.pricesPanels == null) return;
            var seen = new HashSet<string>();
            var unique = new List<Il2CppMonomiPark.SlimeRancher.UI.PlortEntry>();
            bool dup = false;
            foreach (var p in ui._config._plorts)
            {
                if (p == null) { dup = true; continue; }
                string id = p.IdentType != null ? (p.IdentType.ReferenceId ?? p.IdentType.name) : null;
                if (!string.IsNullOrEmpty(id) && !seen.Add(id)) { dup = true; continue; }
                unique.Add(p);
            }
            if (dup) ui._config._plorts = Gc.Array(unique);
            int need = unique.Count;
            var list = new List<MarketUI.PricesPanelEntry>();
            var used = new HashSet<IntPtr>();
            int slots = 0, tallest = 0, cutoutRowCap = 0;
            foreach (var e in ui.pricesPanels)
            {
                if (e == null || e.panel == null) continue;
                list.Add(e); used.Add(e.panel.Pointer); slots += e.entryCount; tallest = Math.Max(tallest, e.entryCount);
            }
            int before = slots;
            if (need <= slots) { LastGrow = $"need {need} <= {slots} slots"; return; }

            // Detect whether this board has a physical 3D chute cutout (vanilla techMarket caps PricesPanel5/6 at 2 < 3).
            foreach (var e in list)
                if (e.entryCount > 0 && e.entryCount < tallest)
                    cutoutRowCap = cutoutRowCap == 0 ? e.entryCount : Math.Min(cutoutRowCap, e.entryCount);
            bool hasCutout = cutoutRowCap > 0;
            if (tallest <= 0) tallest = 3;

            // Enable any unused sibling columns already present on the prefab (vanilla has PricesPanel10 unused).
            int added = 0;
            GameObject templatePanel = null;
            if (ui.pricesPanelGroup != null)
            {
                var g = ui.pricesPanelGroup.transform;
                for (int i = 0; i < g.childCount; i++)
                {
                    var c = g.GetChild(i).gameObject;
                    if (c.GetComponent<UnityEngine.UI.GridLayoutGroup>() == null) continue;
                    if (c.transform.childCount == 0) templatePanel = c;
                    if (used.Contains(c.Pointer)) continue;
                    var e = new MarketUI.PricesPanelEntry { panel = c, entryCount = 0 };
                    if (!c.activeSelf) c.SetActive(true);
                    list.Add(e); used.Add(c.Pointer); added++;
                }
            }
            if (templatePanel == null && list.Count > 0) templatePanel = list[list.Count - 1].panel;

            float boardW = 1075f;
            float baseCellW = 82f, baseSpY = 10f, baseHSp = 25f;
            try
            {
                var rt = ui.GetComponent<RectTransform>();
                if (rt != null && rt.rect.width > 100f) boardW = rt.rect.width;
                var gl0 = list.Count > 0 ? list[0].panel.GetComponent<UnityEngine.UI.GridLayoutGroup>() : null;
                if (gl0 != null) { baseCellW = gl0.cellSize.x; baseSpY = gl0.spacing.y; }
                var hlg0 = ui.pricesPanelGroup != null ? ui.pricesPanelGroup.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>() : null;
                if (hlg0 != null) baseHSp = hlg0.spacing;
            }
            catch { }

            // Snapshot the vanilla panels' 3D curved-screen arc (X center -> local Z depth & Y rotation) BEFORE
            // changing HorizontalLayoutGroup spacing or cloning extra columns. HorizontalLayoutGroup only updates X/Y,
            // so shifted/cloned columns must be re-placed along this concave arc to stay flush with the 3D glass.
            list.Sort((a, b) => a.panel.transform.GetSiblingIndex().CompareTo(b.panel.transform.GetSiblingIndex()));
            int origArcN = list.Count;
            var origX = new float[origArcN];
            var origZ = new float[origArcN];
            var origRot = new Quaternion[origArcN];
            float origTotalW = origArcN * baseCellW + Math.Max(0, origArcN - 1) * baseHSp;
            float origLeftX = (boardW - origTotalW) * 0.5f;
            float firstRealX = origArcN > 0 ? (list[0].panel.GetComponent<RectTransform>()?.anchoredPosition.x ?? 0f) : 0f;
            float lastRealX = origArcN > 1 ? (list[origArcN - 1].panel.GetComponent<RectTransform>()?.anchoredPosition.x ?? 0f) : 0f;
            bool useRealX = origArcN >= 2 && Math.Abs(lastRealX - firstRealX) > 100f;
            if (useRealX)
            {
                float prev = float.NegativeInfinity;
                for (int k = 0; k < origArcN; k++)
                {
                    var rtP = list[k].panel.GetComponent<RectTransform>();
                    if (rtP == null || rtP.anchoredPosition.x <= prev + 1f) { useRealX = false; break; }
                    prev = rtP.anchoredPosition.x;
                }
            }
            for (int k = 0; k < origArcN; k++)
            {
                var rtP = list[k].panel.GetComponent<RectTransform>();
                origX[k] = useRealX && rtP != null
                    ? rtP.anchoredPosition.x
                    : origLeftX + baseCellW * 0.5f + k * (baseCellW + baseHSp);
                origZ[k] = rtP != null ? rtP.anchoredPosition3D.z : 0f;
                origRot[k] = rtP != null ? rtP.localRotation : Quaternion.identity;
            }
            var arc = new ArcSample { X = origX, Z = origZ, Rot = origRot, BoardW = boardW, Scale = 1f, NeedsApply = false };

            // Compute column count, horizontal spacing & uniform scale (keeping native 82x82 cellSize so PriceEntry's
            // fixed-offset CoinIcon/ChangeIcon/Amount never squish 3-digit prices like "438"!) while keeping EVERY
            // column <= 3 rows inside the vanilla 276 px screen aperture and locking chute-overlapping cols to 2 rows:
            //   10 cols: 82x82, hSp=25, scale=1.00 -> 1045 px (cols 4,5 over chute -> 28 slots)
            //   11 cols: 82x82, hSp=14, scale=1.00 -> 1042 px (cols 4,5,6 over chute [438..636] -> 30 slots!)
            //   12 cols: 82x82, hSp=14, scale=0.92 -> 1047 px (cols 4..7 or 5..6 over chute -> 32..34 slots)
            int MaxColsCapacity(int nCols, out float hSp, out float groupScale, out int[] colMax)
            {
                hSp = baseHSp;
                groupScale = 1f;
                if (nCols == 11)
                {
                    hSp = 14f;
                    groupScale = 1f;
                }
                else if (nCols >= 12)
                {
                    hSp = 14f;
                    float rawW = nCols * baseCellW + (nCols - 1) * hSp;
                    groupScale = Mathf.Clamp((boardW - 24f) / rawW, 0.72f, 1f);
                }

                colMax = new int[nCols];
                float effCellW = baseCellW * groupScale;
                float effHSp = hSp * groupScale;
                float totalW = nCols * effCellW + (nCols - 1) * effHSp;
                float leftX = (boardW - totalW) * 0.5f;
                float centerX = boardW * 0.5f;
                // Physical 3D deposit chute sits at [438..636] in 1075 px canvas space (centerX ± 99 px).
                float chuteHalf = (nCols == 12 && need > 32) ? 92f : 102f;
                int cap = 0;
                for (int i = 0; i < nCols; i++)
                {
                    float x0 = leftX + i * (effCellW + effHSp);
                    float x1 = x0 + effCellW;
                    bool overChute = hasCutout && x1 > centerX - chuteHalf && x0 < centerX + chuteHalf;
                    colMax[i] = overChute ? cutoutRowCap : tallest;
                    cap += colMax[i];
                }
                return cap;
            }

            int targetCols = list.Count;
            float useHSp = baseHSp, useScale = 1f;
            int[] colCaps;
            int totalCap = MaxColsCapacity(targetCols, out useHSp, out useScale, out colCaps);
            while (totalCap < need && targetCols < 12 && ui.pricesPanelGroup != null && templatePanel != null)
            {
                targetCols++;
                totalCap = MaxColsCapacity(targetCols, out useHSp, out useScale, out colCaps);
            }

            // Clone extra empty PricesPanel columns if needed (e.g. PricesPanel11 for 29-30 plorts).
            int cloned = 0;
            while (list.Count < targetCols && ui.pricesPanelGroup != null && templatePanel != null)
            {
                var clone = Object.Instantiate(templatePanel, ui.pricesPanelGroup.transform, false);
                clone.name = "PricesPanel" + (list.Count + 1);
                // Strip any pre-existing children just in case template wasn't empty.
                for (int k = clone.transform.childCount - 1; k >= 0; k--)
                    Object.DestroyImmediate(clone.transform.GetChild(k).gameObject);
                clone.SetActive(true);
                list.Add(new MarketUI.PricesPanelEntry { panel = clone, entryCount = 0 });
                cloned++;
            }

            // Sort list left-to-right by sibling index so colCaps[i] matches exact screen X order.
            list.Sort((a, b) => a.panel.transform.GetSiblingIndex().CompareTo(b.panel.transform.GetSiblingIndex()));
            totalCap = MaxColsCapacity(list.Count, out useHSp, out useScale, out colCaps);

            // Allocate slots strictly within colCaps (keeping center chute columns locked at 2 and all others <= 3):
            // Fill rows 1..cutoutRowCap across all columns first, then fill row 3 on unobstructed side columns left-to-right.
            for (int i = 0; i < list.Count; i++) list[i].entryCount = 0;
            slots = 0;
            int baseFill = hasCutout ? cutoutRowCap : tallest;
            for (int r = 1; r <= baseFill && slots < need; r++)
            {
                for (int i = 0; i < list.Count && slots < need; i++)
                {
                    if (list[i].entryCount < colCaps[i]) { list[i].entryCount++; slots++; }
                }
            }
            for (int r = baseFill + 1; r <= tallest && slots < need; r++)
            {
                for (int i = 0; i < list.Count && slots < need; i++)
                {
                    if (list[i].entryCount < colCaps[i]) { list[i].entryCount++; slots++; }
                }
            }
            // Overflow fallback only for huge modpacks (> 34 plorts): add 4th row strictly on non-chute outer columns.
            while (slots < need && list.Count > 0)
            {
                int bestIdx = -1;
                float bestDist = -1f, mid = (list.Count - 1) * 0.5f;
                for (int i = 0; i < list.Count; i++)
                {
                    if (hasCutout && colCaps[i] <= cutoutRowCap) continue;
                    float d = Mathf.Abs(i - mid);
                    if (bestIdx < 0 || list[i].entryCount < list[bestIdx].entryCount
                        || (list[i].entryCount == list[bestIdx].entryCount && d > bestDist + 0.01f))
                    {
                        bestIdx = i;
                        bestDist = d;
                    }
                }
                if (bestIdx < 0) break;
                list[bestIdx].entryCount++;
                slots++;
            }

            int maxUsedRows = 0;
            foreach (var e in list) if (e.entryCount > maxUsedRows) maxUsedRows = e.entryCount;

            // Keep native 82x82 cellSize intact; adjust HorizontalLayoutGroup spacing (and uniform group scale only
            // when >= 12 cols or >= 4 rows in huge modpacks) so 3-digit prices stay crisp and within the 3D aperture.
            try
            {
                if (maxUsedRows > tallest)
                {
                    float maxAperture = tallest * baseCellW + (tallest - 1) * baseSpY; // 266 px
                    float rowScale = maxAperture / (maxUsedRows * baseCellW + (maxUsedRows - 1) * baseSpY);
                    useScale = Mathf.Min(useScale, Mathf.Clamp(rowScale, 0.70f, 1f));
                }

                var hlg = ui.pricesPanelGroup != null ? ui.pricesPanelGroup.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>() : null;
                if (hlg != null) hlg.spacing = useHSp;

                if (ui.pricesPanelGroup != null && useScale < 0.999f)
                {
                    var grt = ui.pricesPanelGroup.GetComponent<RectTransform>();
                    if (grt != null)
                    {
                        // Pin top-center so uniform scaling keeps row 1 at the top edge; keep localScale.z = 1 so Z maps 1:1.
                        grt.anchorMin = new Vector2(0.5f, 1f);
                        grt.anchorMax = new Vector2(0.5f, 1f);
                        grt.pivot = new Vector2(0.5f, 1f);
                        grt.anchoredPosition = Vector2.zero;
                        grt.sizeDelta = new Vector2(boardW / useScale, 400.85f / useScale);
                        grt.localScale = new Vector3(useScale, useScale, 1f);
                    }
                }

                // Re-project every column's Z depth & Y rotation onto the 3D curved glass arc at its new X position
                // (and save the arc so MarketUI.Start Postfix re-applies it using final post-layout anchoredPosition.x).
                if (origArcN >= 2 && (list.Count != origArcN || Math.Abs(useHSp - baseHSp) > 0.01f || useScale < 0.999f))
                {
                    arc.Scale = useScale;
                    arc.NeedsApply = true;
                    Arcs[ui.Pointer] = arc;
                    float effCellW = baseCellW * useScale;
                    float effHSp = useHSp * useScale;
                    float newTotalW = list.Count * effCellW + Math.Max(0, list.Count - 1) * effHSp;
                    float newLeftX = (boardW - newTotalW) * 0.5f;
                    for (int j = 0; j < list.Count; j++)
                    {
                        var rtP = list[j].panel.GetComponent<RectTransform>();
                        if (rtP == null) continue;
                        float newX = newLeftX + effCellW * 0.5f + j * (effCellW + effHSp);
                        SampleArc(arc, newX, out float z, out var rot);
                        var ap3 = rtP.anchoredPosition3D;
                        ap3.z = z;
                        rtP.anchoredPosition3D = ap3;
                        rtP.localRotation = rot;
                    }
                }
            }
            catch { }

            ui.pricesPanels = Gc.Array(list);
            var colCounts = new List<string>(list.Count);
            foreach (var e in list) colCounts.Add(e.entryCount.ToString());
            LastGrow = $"need {need}, slots {before} -> {slots} (+{added} unused, +{cloned} cloned, cell={baseCellW:0}x{baseCellW:0}, hSp={useHSp:0}, scl={useScale:0.00}, rows={maxUsedRows}, cols=[{string.Join(",", colCounts)}])";
            MelonLoader.MelonLogger.Msg("[ClassicSlimes] Market board: " + LastGrow);
        }

        [HarmonyPatch(typeof(MarketUI), nameof(MarketUI.Start))]
        static class GrowPatch
        {
            [HarmonyPrefix, HarmonyPriority(Priority.Last)]   // after CottonForge adds the plorts (400), before its trim (int.MinValue)
            static void Prefix(MarketUI __instance)
            {
                if (Cfg.MarketBoard == null || !Cfg.MarketBoard.Value) return;
                try { Grow(__instance); } catch (Exception e) { MelonLoader.MelonLogger.Warning("[ClassicSlimes] market board: " + e.Message); }
            }

            [HarmonyPostfix]
            static void Postfix(MarketUI __instance)
            {
                if (Cfg.MarketBoard == null || !Cfg.MarketBoard.Value) return;
                try { ApplyArcAfterLayout(__instance); } catch (Exception e) { MelonLoader.MelonLogger.Warning("[ClassicSlimes] market board arc: " + e.Message); }
            }
        }

        internal static void ApplyBaseConfig(PlortEconomyDirector econ)
        {
            if (econ == null || econ._currValueMap == null) return;
            foreach (var s in SlimeFactory.Specs)
            {
                if (s?.Plort == null || !econ._currValueMap.ContainsKey(s.Plort)) continue;
                var entry = econ._currValueMap[s.Plort];
                if (entry == null) continue;
                entry.BaseValue = s.PlortValue;
                entry.FullSaturation = s.PlortSaturation;
            }
        }

        /// <summary>
        /// Ensures classic plorts always use the rebalanced BaseValue/FullSaturation and recalibrates legacy saved
        /// prices from pre-1.4.0 saves (which used 2x-3x higher SR1 values and 6-9 saturation) on load so players
        /// immediately see balanced SR2 prices without waiting for a midnight cycle.
        /// </summary>
        internal static void SyncRebalancedPrices(PlortEconomyDirector econ, WorldModel worldModel, int day)
        {
            if (econ == null || econ._currValueMap == null) return;
            float mAmp = U.Alive(econ._settings) ? econ._settings.MarketNoiseAmplitude : 0.3f;
            float iAmp = U.Alive(econ._settings) ? econ._settings.IndivNoiseAmplitude : 0.3f;
            // Vanilla max multiplier = 2.0 * (1 + MarketNoiseAmplitude) * (1 + IndivNoiseAmplitude) (~3.38x at 0.3/0.3).
            // Add 5% headroom so legitimate vanilla price peaks are never falsely recalibrated.
            float maxMult = 2f * (1f + Mathf.Max(0f, mAmp)) * (1f + Mathf.Max(0f, iAmp)) * 1.05f;
            int recalibrated = 0;
            foreach (var s in SlimeFactory.Specs)
            {
                if (s?.Plort == null || !econ._currValueMap.ContainsKey(s.Plort)) continue;
                var entry = econ._currValueMap[s.Plort];
                if (entry == null) continue;
                entry.BaseValue = s.PlortValue;
                entry.FullSaturation = s.PlortSaturation;

                if (worldModel == null) continue;
                if (worldModel.marketSaturation != null && !worldModel.marketSaturation.ContainsKey(s.Plort))
                    worldModel.marketSaturation[s.Plort] = s.PlortSaturation * 0.5f;

                float maxNormal = s.PlortValue * maxMult;
                if (maxNormal > 0f && (entry.CurrValue > maxNormal || entry.PrevValue > maxNormal))
                {
                    float target = econ.GetTargetValue(worldModel, s.Plort, s.PlortValue, s.PlortSaturation, day);
                    if (target > 0f)
                    {
                        float prevTarget = econ.GetTargetValue(worldModel, s.Plort, s.PlortValue, s.PlortSaturation, Math.Max(0, day - 1));
                        entry.CurrValue = target;
                        entry.PrevValue = prevTarget;
                        if (worldModel.currentDayPlortValues != null) worldModel.currentDayPlortValues[s.Plort] = target;
                        if (worldModel.previousDayPlortValues != null) worldModel.previousDayPlortValues[s.Plort] = prevTarget;
                        recalibrated++;
                    }
                }
            }
            if (recalibrated > 0)
            {
                MelonLoader.MelonLogger.Msg($"[ClassicSlimes] Market: recalibrated legacy saved prices for {recalibrated} classic plort(s)");
                try { econ.DidUpdateDelegate?.Invoke(); } catch { }
            }
        }

        [HarmonyPatch(typeof(PlortEconomyDirector), nameof(PlortEconomyDirector.ResetPrices))]
        static class RebalanceSavePatch
        {
            static void Prefix(PlortEconomyDirector __instance)
            {
                try { ApplyBaseConfig(__instance); }
                catch { }
            }

            static void Postfix(PlortEconomyDirector __instance, WorldModel worldModel, int day)
            {
                try { SyncRebalancedPrices(__instance, worldModel, day); }
                catch (Exception e) { MelonLoader.MelonLogger.Warning("[ClassicSlimes] market rebalance sync: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(PlortEconomyDirector), nameof(PlortEconomyDirector.SetModel))]
        static class RebalanceSetModelPatch
        {
            static void Postfix(PlortEconomyDirector __instance, WorldModel model)
            {
                try
                {
                    ApplyBaseConfig(__instance);
                    var sc = SceneContext.Instance;
                    int day = U.Alive(sc) && U.Alive(sc.TimeDirector) ? sc.TimeDirector.CurrDay() : 1;
                    SyncRebalancedPrices(__instance, model, Math.Max(1, day));
                }
                catch (Exception e) { MelonLoader.MelonLogger.Warning("[ClassicSlimes] market SetModel sync: " + e.Message); }
            }
        }

        public static string Info()
        {
            var sb = new StringBuilder("market: grow=" + LastGrow);
            var econ = SceneContext.Instance != null ? SceneContext.Instance.PlortEconomyDirector : null;
            foreach (var s in SlimeFactory.Specs)
            {
                if (s.Plort == null) continue;
                int cur = 0, delta = 0; bool ok = false; string ex = "";
                try { ok = econ != null && econ.TryGetMarketValues(s.Plort, out cur, out delta); } catch (Exception e) { ex = " ex:" + e.Message; }
                bool sell = false;
                try { sell = Library.IsSellable(s.Plort); } catch { }
                string cfgStr = "";
                try
                {
                    if (econ?._currValueMap != null && econ._currValueMap.ContainsKey(s.Plort))
                    {
                        var ce = econ._currValueMap[s.Plort];
                        if (ce != null) cfgStr = $" (base={ce.BaseValue:0.#},sat={ce.FullSaturation:0.#})";
                    }
                }
                catch { }
                sb.Append($" | {s.Plort.name} sellable={sell} price={(ok ? cur.ToString() : "none")} d={delta}{cfgStr}{ex}");
            }
            foreach (var ui in Resources.FindObjectsOfTypeAll<MarketUI>())
            {
                if (ui == null || !ui.gameObject.scene.IsValid()) continue;
                int slots = 0, panels = 0;
                if (ui.pricesPanels != null) foreach (var p in ui.pricesPanels) if (p != null) { slots += p.entryCount; panels++; }
                var names = new List<string>();
                if (ui._config != null && ui._config._plorts != null) foreach (var e in ui._config._plorts) names.Add(e?.IdentType != null ? e.IdentType.name : "null");
                sb.Append($" | board {DiagX.Path(ui.transform)} active={ui.gameObject.activeInHierarchy} pos={ui.transform.position} fwd={ui.transform.forward} panels={panels} slots={slots} entries={names.Count}: {string.Join(",", names)}");
            }
            return sb.ToString();
        }

        /// <summary>Dev: unlock state of every board entry (MarketUI.IsPlortUnlocked + the pedia ident map behind it).</summary>
        public static string Locks()
        {
            var sb = new StringBuilder("marketlock:");
            var pd = SceneContext.Instance != null ? SceneContext.Instance.PediaDirector : null;
            if (pd == null) return "marketlock: no pedia director";
            foreach (var ui in Object.FindObjectsOfType<MarketUI>())
            {
                if (ui == null || ui._config == null || ui._config._plorts == null) continue;
                foreach (var e in ui._config._plorts)
                {
                    if (e == null || e.IdentType == null) continue;
                    bool mk = false, pu = false, sold = false; string en = "-";
                    try { mk = ui.IsPlortUnlocked(e); sold = ui.HasPlortBeenSold(e); } catch (Exception x) { en = "ex " + x.Message; }
                    try { pu = pd.IsUnlocked(e.IdentType); var pe = pd.GetEntry(e.IdentType); if (pe != null) en = pe.name; } catch { }
                    sb.Append($" {e.IdentType.name}={(mk ? 1 : 0)}/{(sold ? 1 : 0)}/{(pu ? 1 : 0)}:{en}");
                }
                break;
            }
            int custom = 0;
            try
            {
                if (pd._customIdentToEntryMap != null)
                    foreach (var it in pd._customIdentToEntryMap)
                    {
                        if (it == null) continue;
                        custom++;
                        if (custom <= 40) sb.Append($" | map {(it.Ident != null ? it.Ident.name : "null")}->{(it.Entry != null ? it.Entry.name : "null")}");
                    }
            }
            catch (Exception x) { sb.Append(" map ex " + x.Message); }
            sb.Append($" | custom map {custom}, identDict {(pd._identDict != null ? pd._identDict.Count : -1)}");
            return sb.ToString();
        }

        /// <summary>Dev: spawns plorts right inside the nearest market intake (ScorePlort trigger), as if the rancher shot them in.</summary>
        public static string Sell(string ident, int n)
        {
            IdentifiableType t = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<IdentifiableType>())
                if (x != null && string.Equals(x.name, ident, StringComparison.OrdinalIgnoreCase)) { t = x; break; }
            if (t == null || t.prefab == null) return "sellplort: unknown " + ident;
            var cam = Camera.main;
            var from = cam != null ? cam.transform.position : Vector3.zero;
            ScorePlort best = null; float bd = float.MaxValue;
            foreach (var sp in Object.FindObjectsOfType<ScorePlort>())
            {
                if (sp == null) continue;
                float d = (sp.transform.position - from).sqrMagnitude;
                if (d < bd) { bd = d; best = sp; }
            }
            if (best == null) return "sellplort: no market intake loaded";
            var col = best.GetComponent<Collider>();
            var pos = col != null ? col.bounds.center : best.transform.position;
            int made = 0;
            for (int i = 0; i < Math.Max(1, n); i++)
                if (Foods.SpawnActor(t, pos + Vector3.up * (0.1f * i), Quaternion.identity) != null) made++;
            return $"sellplort: {made} x {t.name} into {DiagX.Path(best.transform)} at {pos} ({Mathf.Sqrt(bd):0} m)";
        }

        public static string DumpUI()
        {
            var sb = new StringBuilder();
            foreach (var ui in Object.FindObjectsOfType<MarketUI>())
            {
                sb.AppendLine($"MarketUI {DiagX.Path(ui.transform)} group={(ui.pricesPanelGroup != null ? DiagX.Path(ui.pricesPanelGroup.transform) : "null")} prefab={(ui.priceEntryPrefab != null ? ui.priceEntryPrefab.name : "null")} empty={(ui.priceEntryEmptyPrefab != null ? ui.priceEntryEmptyPrefab.name : "null")}");
                if (ui.pricesPanels != null)
                    foreach (var p in ui.pricesPanels) sb.AppendLine($"  panel {(p?.panel != null ? DiagX.Path(p.panel.transform) : "null")} count={p?.entryCount}");
                Dump(sb, ui.transform, 0, 6);
                if (ui.priceEntryPrefab != null) { sb.AppendLine("entry prefab:"); Dump(sb, ui.priceEntryPrefab.transform, 1, 3); }
            }
            File.WriteAllText(Path.Combine(Diag.Dir, "marketui.txt"), sb.ToString());
            return "marketui.txt written (" + sb.Length + " chars)";
        }

        static void Dump(StringBuilder sb, Transform t, int depth, int max)
        {
            var rt = t.TryCast<RectTransform>();
            var comps = new List<string>();
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null) continue;
                string n = c.GetIl2CppType().Name;
                var hv = c.TryCast<UnityEngine.UI.HorizontalOrVerticalLayoutGroup>();
                if (hv != null) n += $"(sp={hv.spacing} ctrlW={hv.childControlWidth} ctrlH={hv.childControlHeight} expW={hv.childForceExpandWidth} expH={hv.childForceExpandHeight} pad={hv.padding.left},{hv.padding.right},{hv.padding.top},{hv.padding.bottom})";
                var gl = c.TryCast<UnityEngine.UI.GridLayoutGroup>();
                if (gl != null) n += $"(cell={gl.cellSize} sp={gl.spacing} constraint={gl.constraint}:{gl.constraintCount})";
                var le = c.TryCast<UnityEngine.UI.LayoutElement>();
                if (le != null) n += $"(prefH={le.preferredHeight} minH={le.minHeight} flexH={le.flexibleHeight})";
                var cs = c.TryCast<UnityEngine.UI.ContentSizeFitter>();
                if (cs != null) n += $"(fitH={cs.verticalFit} fitW={cs.horizontalFit})";
                comps.Add(n);
            }
            string r = rt != null ? $" pos={rt.anchoredPosition} lz={rt.localPosition.z:0.0} ry={rt.localEulerAngles.y:0.0} size={rt.rect.size} amin={rt.anchorMin} amax={rt.anchorMax} piv={rt.pivot} scl={rt.localScale}" : $" lpos={t.localPosition}";
            sb.AppendLine($"{new string(' ', depth * 2)}{t.name} act={t.gameObject.activeSelf}{r} [{string.Join(", ", comps)}]");
            int n2 = t.childCount;
            if (depth >= max) { if (n2 > 0) sb.AppendLine($"{new string(' ', depth * 2 + 2)}... {n2} children"); return; }
            for (int i = 0; i < n2; i++)
            {
                if (i >= 6 && depth >= 3) { sb.AppendLine($"{new string(' ', depth * 2 + 2)}... +{n2 - i} more"); break; }
                Dump(sb, t.GetChild(i), depth + 1, max);
            }
        }
    }
}
