using System;
using System.Collections;
using CottonLibrary;
using Il2CppInterop.Runtime.Injection;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(ClassicSlimes.ClassicSlimesMod), "Classic Slimes", "1.4.1", "ClassicSlimes")]
[assembly: MelonGame("MonomiPark", "SlimeRancher2")]
[assembly: MelonAdditionalDependencies("CottonLibrary")]

namespace ClassicSlimes
{
    public class ClassicSlimesMod : CottonModInstance<ClassicSlimesMod>
    {
        public static MelonLogger.Instance Log;
        static bool _created, _postLoaded;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            Cfg.Init();
            Visuals.DomeStyle = Cfg.RadDomeStyle.Value;
            try { Behaviours.Register(); ClassicIsland.Register(); }
            catch (Exception e) { Log.Error("Register types failed: " + e); }
            try { Library.AddLanguages("localized"); }
            catch (Exception e) { Log.Error("AddLanguages failed: " + e); }
            Log.Msg("Classic Slimes initialized");
        }

        public override void SaveDirectorLoading(Il2CppMonomiPark.SlimeRancher.AutoSaveDirector saveDirector)
        {
            // Covers every Cotton mod's SaveDirectorLoaded and all largo generation (same frame), see Gc.
            bool paused = Gc.Pause("menu: slime and largo generation");
            MelonCoroutines.Start(ResumeNextFrame(paused));
        }

        static IEnumerator ResumeNextFrame(bool paused)
        {
            yield return null;
            try { EnsurePostProcessed(); }
            finally { if (paused) Gc.Resume("largo generation finished"); }
            Log.Msg("Largo generation finished");
        }

        internal static void EnsurePostProcessed()
        {
            if (_postLoaded || !_created) return;
            var gc = Il2Cpp.GameContext.Instance;
            if (gc == null || gc.SlimeDefinitions == null || gc.SlimeDefinitions.Slimes == null) return;
            bool ok = true;
            try { Gc.Window("largo post-processing", SlimeFactory.PostProcessLargos); }
            catch (Exception e) { ok = false; Log.Error("PostProcessLargos failed: " + e); }
            try { Gc.Window("largo diets", Foods.RefreshLargoDiets); }
            catch (Exception e) { ok = false; Log.Error("RefreshLargoDiets failed: " + e); }
            if (ok) _postLoaded = true;
        }

        internal static void ClearAllSessions()
        {
            try { ClassicRadiantSidecar.ClearSession(); } catch { }
            try { ClassicDroneCloudSidecar.ClearSession(); } catch { }
            try { CoopCompat.ClearSession(); } catch { }
            try { PediaArt.ClearSession(); } catch { }
            try { RadiantLooks.ClearSession(); } catch { }
            try { Gordos.ClearSession(); } catch { }
            try { Spawns.ClearSession(); } catch { }
            try { Foods.ClearSession(); } catch { }
            try { GordoSnareBaitPatch.ClearSession(); } catch { }
            try { Swirl.ClearSession(); } catch { }
            try { Behaviours.ClearSession(); } catch { }
            try { ClassicIsland.ClearSession(); } catch { }
            try { Market.ClearSession(); } catch { }
            try { DevSpawn.ClearSession(); } catch { }
            try { DevCmd.ClearSession(); } catch { }
            try { Experiments.ClearSession(); } catch { }
        }

        public override void SaveDirectorLoaded()
        {
            if (_created) return;
            _created = true;
            if (Diag.Enabled)
            {
                try { Diag.Static(); } catch (Exception e) { Log.Error("Diag.Static failed: " + e); }
            }
            try { Foods.Setup(); Foods.EnsureResourceGrowerPersistence(); }
            catch (Exception e) { Log.Error("Foods.Setup failed: " + e); }
            LargoLook.Register();
            try { SlimeFactory.CreateAll(); }
            catch (Exception e) { Log.Error("CreateAll failed: " + e); }

            try { Gordos.CreateAll(); }
            catch (Exception e) { Log.Error("Gordos.CreateAll failed: " + e); }
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            if (sceneName == "MainMenuEnvironment")
            {
                ClearAllSessions();
            }
            else if (sceneName == "PlayerCore")
            {
                // Ensures New Game (where PushGame / OnSavedGameLoaded does not fire) gets post-processed largos,
                // food pedia links, radiant spawn bags/pedia, and persistence entries immediately.
                EnsurePostProcessed();
                try { Foods.EnsurePediaDirectorLinks(); } catch { }
                try { Foods.EnsureResourceGrowerPersistence(); } catch { }
                try { RadiantLooks.RegisterRadiantSpawns(); } catch { }
                try { RadiantLooks.EnsureRadiantPediaCategory(); } catch { }
                try { PediaArt.RegisterPersistence(); } catch { }
            }
            try { Gordos.OnSceneLoaded(sceneName); }
            catch (Exception e) { Log.Error("Gordos.OnSceneLoaded failed: " + e); }
            if (sceneName != "MainMenuEnvironment")
            {
                try { ClassicIsland.OnSceneLoaded(sceneName); }
                catch (Exception e) { Log.Error("ClassicIsland.OnSceneLoaded failed: " + e); }
            }
        }

        public override void OnSavedGameLoaded()
        {
            EnsurePostProcessed();
            try { Foods.EnsurePediaDirectorLinks(); } catch { }
            try { Foods.EnsureResourceGrowerPersistence(); } catch { }
            try { ClassicRadiantSidecar.RestoreIntoCurrentModel(); } catch { }
            try { RadiantLooks.RegisterRadiantSpawns(); } catch { }
            try { RadiantLooks.EnsureRadiantPediaCategory(); } catch { }
            try { PediaArt.RegisterPersistence(); } catch { }
            try { Behaviours.AttachToLive(); } catch (Exception e) { Log.Error("AttachToLive failed: " + e); }
            try { Gordos.OnSavedGameLoaded(); } catch (Exception e) { Log.Error("Gordos.OnSavedGameLoaded failed: " + e); }
            try { ClassicIsland.OnSavedGameLoaded(); } catch (Exception e) { Log.Error("ClassicIsland.OnSavedGameLoaded failed: " + e); }
            if (Diag.Enabled) MelonCoroutines.Start(RuntimeDiag());
        }

        public override void OnUpdate()
        {
            try { Mat.Tick(); } catch (Exception e) { Log.Warning("Mat.Tick: " + e.Message); }
            RadHud.AudioTick();
            RadHud.Tick();
            try { GordoFacets.Tick(); } catch { }
            try { PediaArt.Tick(); } catch { }
            try { ClassicIsland.Tick(); } catch (Exception e) { if (Diag.Enabled) Log.Warning("ClassicIsland.Tick: " + e.Message); }
            if (Diag.Enabled) DevCmd.Tick();
        }

        public override void PreGameSaving()
        {
            try { GlitchSlime.RevertAllForSave(); } catch (Exception e) { Log.Warning("PreGameSaving: " + e.Message); }
            try { Foods.EnsureResourceGrowerPersistence(); } catch (Exception e) { Log.Warning("PreGameSaving growers: " + e.Message); }
            try { Gordos.PruneOrphanSpawnModels(); } catch (Exception e) { Log.Warning("PreGameSaving gordos: " + e.Message); }
            try { ClassicIsland.OnPreGameSaving(); } catch (Exception e) { Log.Warning("PreGameSaving island: " + e.Message); }
        }

        static IEnumerator RuntimeDiag()
        {
            float t = 0f;
            while (t < 8f) { t += Time.unscaledDeltaTime; yield return null; }
            try { Diag.Runtime(); } catch (Exception e) { Log.Error("Diag.Runtime failed: " + e); }
            try { DiagX.Run(); } catch (Exception e) { Log.Error("DiagX failed: " + e); }
            try { Gallery.DumpProps(); } catch (Exception e) { Log.Error("Gallery.DumpProps failed: " + e); }
        }
    }
}
