using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Newtonsoft.Json;
using NuclearOption.SavedMission;
using UnityEngine;

namespace NOMissionMemory
{
    /// <summary>
    /// Remembers the last-launched mission customisations (parameters tab +
    /// faction tab: money per player, income, reserves, AI limits...) per
    /// mission, in a JSON file that survives game restarts, and reapplies
    /// them automatically when the mission is selected again.
    ///
    /// Flow (verified against the shipping assembly):
    /// - MissionsPicker.SelectMission loads the Mission object; the customize
    ///   menu tabs populate lazily from it when opened, so mutating the
    ///   Mission right after selection makes restored values show up in the
    ///   UI *and* apply even if the menu is never opened.
    /// - MissionsPicker.ConfirmPressed fires the launch; snapshotting there
    ///   captures exactly what the player last flew with.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.nomissionmemory";
        public const string PluginName = "Mission Memory";
        public const string PluginVersion = "0.1.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> ShowToast;

        private static string storePath;
        private static MemoryFile store = new MemoryFile();

        private void Awake()
        {
            Log = Logger;

            Enabled = Config.Bind("General", "Enabled", true,
                "Capture mission customisations on launch and restore them on mission select.");

            ShowToast = Config.Bind("General", "ShowToast", true,
                "Show a small on-screen note when settings are restored or saved.");

            storePath = Path.Combine(Paths.ConfigPath, "local.nomissionmemory.json");
            LoadStore();

            var harmony = new Harmony(PluginGuid);

            MethodInfo select = AccessTools.Method(typeof(MissionsPicker), "SelectMission");
            MethodInfo confirm = AccessTools.Method(typeof(MissionsPicker), "ConfirmPressed");
            if (select == null || confirm == null)
            {
                Log.LogError("MissionsPicker.SelectMission/ConfirmPressed not found — mod inert.");
                return;
            }

            harmony.Patch(select, postfix: new HarmonyMethod(
                AccessTools.Method(typeof(Plugin), nameof(SelectMissionPostfix))));
            harmony.Patch(confirm, prefix: new HarmonyMethod(
                AccessTools.Method(typeof(Plugin), nameof(ConfirmPressedPrefix))));

            var host = new GameObject("NOMissionMemory_Host");
            host.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(host);
            host.AddComponent<Toast>();

            Log.LogInfo($"{PluginName} {PluginVersion} loaded. {store.missions.Count} mission(s) remembered. Store: {storePath}");
        }

        // ------------------------------------------------------------------
        // Hooks

        private static void SelectMissionPostfix(MissionsPicker __instance)
        {
            if (!Enabled.Value) return;

            try
            {
                Mission mission = __instance.Mission;
                if (mission == null || !mission.HasFullLoaded) return;

                string key = KeyFor(mission);
                if (!store.missions.TryGetValue(key, out MissionMemory memory)) return;

                int factionsRestored = ApplyMemory(mission, memory);
                Log.LogInfo($"Restored settings for '{mission.Name}' ({factionsRestored} faction(s)).");
                Toast.Show($"Mission Memory: restored your last settings for {mission.Name}");
            }
            catch (Exception e)
            {
                Log.LogWarning($"Restore failed: {e}");
            }
        }

        private static void ConfirmPressedPrefix(MissionsPicker __instance)
        {
            if (!Enabled.Value) return;

            try
            {
                Mission mission = __instance.Mission;
                if (mission == null || !mission.HasFullLoaded) return;

                store.missions[KeyFor(mission)] = CaptureMemory(mission);
                SaveStore();
                Log.LogInfo($"Saved settings for '{mission.Name}'.");
            }
            catch (Exception e)
            {
                Log.LogWarning($"Capture failed: {e}");
            }
        }

        // ------------------------------------------------------------------
        // Mission <-> memory mapping

        private static string KeyFor(Mission mission)
        {
            if (mission.LoadKey.HasValue)
            {
                MissionKey k = mission.LoadKey.Value;
                return $"{k.Key ?? ""}|{k.Name ?? mission.Name}";
            }
            return $"|{mission.Name}";
        }

        private static MissionMemory CaptureMemory(Mission mission)
        {
            var memory = new MissionMemory { savedAtUtc = DateTime.UtcNow.ToString("o") };

            MissionSettings s = mission.missionSettings;
            memory.settings = new SettingsMemory
            {
                playerMode = (int)s.playerMode,
                allowRespawn = s.allowRespawn,
                playerStartingRank = s.playerStartingRank,
                rankMultiplier = s.rankMultiplier,
                successfulSortieBonus = s.successfulSortieBonus,
                nuclearEscalationThreshold = s.nuclearEscalationThreshold,
                strategicEscalationThreshold = s.strategicEscalationThreshold,
                minRankTacticalWarhead = s.minRankTacticalWarhead,
                minRankStrategicWarhead = s.minRankStrategicWarhead,
                wrecksMaxNumber = s.wrecksMaxNumber,
                wrecksDecayTime = s.wrecksDecayTime,
            };

            foreach (MissionFaction f in mission.factions)
            {
                if (f == null || string.IsNullOrEmpty(f.factionName)) continue;
                memory.factions[f.factionName] = new FactionMemory
                {
                    startingBalance = f.startingBalance,
                    playerJoinAllowance = f.playerJoinAllowance,
                    playerTaxRate = f.playerTaxRate,
                    regularIncome = f.regularIncome,
                    excessFundsDistributePercent = f.excessFundsDistributePercent,
                    killReward = f.killReward,
                    airSkillMultiplier = f.airSkillMultiplier,
                    surfaceSkillMultiplier = f.surfaceSkillMultiplier,
                    startingWarheads = f.startingWarheads,
                    reserveWarheads = f.reserveWarheads,
                    reserveAirframes = f.reserveAirframes,
                    extraReservesPerPlayer = f.extraReservesPerPlayer,
                    AIAircraftLimit = f.AIAircraftLimit,
                    reduceAIPerFriendlyPlayer = f.reduceAIPerFriendlyPlayer,
                    addAIPerEnemyPlayer = f.addAIPerEnemyPlayer,
                    preventJoin = f.preventJoin,
                    preventDonation = f.preventDonation,
                };
            }

            return memory;
        }

        /// <summary>Returns the number of factions that matched by name.</summary>
        private static int ApplyMemory(Mission mission, MissionMemory memory)
        {
            SettingsMemory sm = memory.settings;
            MissionSettings s = mission.missionSettings;
            if (sm != null && s != null)
            {
                s.playerMode = (PlayerMode)sm.playerMode;
                s.allowRespawn = sm.allowRespawn;
                s.playerStartingRank = sm.playerStartingRank;
                s.rankMultiplier = sm.rankMultiplier;
                s.successfulSortieBonus = sm.successfulSortieBonus;
                s.nuclearEscalationThreshold = sm.nuclearEscalationThreshold;
                s.strategicEscalationThreshold = sm.strategicEscalationThreshold;
                s.minRankTacticalWarhead = sm.minRankTacticalWarhead;
                s.minRankStrategicWarhead = sm.minRankStrategicWarhead;
                s.wrecksMaxNumber = sm.wrecksMaxNumber;
                s.wrecksDecayTime = sm.wrecksDecayTime;
            }

            int matched = 0;
            foreach (MissionFaction f in mission.factions)
            {
                if (f == null || string.IsNullOrEmpty(f.factionName)) continue;
                if (!memory.factions.TryGetValue(f.factionName, out FactionMemory fm)) continue;

                f.startingBalance = fm.startingBalance;
                f.playerJoinAllowance = fm.playerJoinAllowance;
                f.playerTaxRate = fm.playerTaxRate;
                f.regularIncome = fm.regularIncome;
                f.excessFundsDistributePercent = fm.excessFundsDistributePercent;
                f.killReward = fm.killReward;
                f.airSkillMultiplier = fm.airSkillMultiplier;
                f.surfaceSkillMultiplier = fm.surfaceSkillMultiplier;
                f.startingWarheads = fm.startingWarheads;
                f.reserveWarheads = fm.reserveWarheads;
                f.reserveAirframes = fm.reserveAirframes;
                f.extraReservesPerPlayer = fm.extraReservesPerPlayer;
                f.AIAircraftLimit = fm.AIAircraftLimit;
                f.reduceAIPerFriendlyPlayer = fm.reduceAIPerFriendlyPlayer;
                f.addAIPerEnemyPlayer = fm.addAIPerEnemyPlayer;
                f.preventJoin = fm.preventJoin;
                f.preventDonation = fm.preventDonation;
                matched++;
            }

            return matched;
        }

        // ------------------------------------------------------------------
        // Store I/O

        private static void LoadStore()
        {
            try
            {
                if (File.Exists(storePath))
                    store = JsonConvert.DeserializeObject<MemoryFile>(File.ReadAllText(storePath)) ?? new MemoryFile();
            }
            catch (Exception e)
            {
                Log.LogWarning($"Could not read {storePath}, starting fresh: {e.Message}");
                store = new MemoryFile();
            }
        }

        private static void SaveStore()
        {
            try
            {
                File.WriteAllText(storePath, JsonConvert.SerializeObject(store, Formatting.Indented));
            }
            catch (Exception e)
            {
                Log.LogWarning($"Could not write {storePath}: {e.Message}");
            }
        }
    }

    // ----------------------------------------------------------------------
    // Persisted shapes

    internal class MemoryFile
    {
        public int version = 1;
        public Dictionary<string, MissionMemory> missions = new Dictionary<string, MissionMemory>();
    }

    internal class MissionMemory
    {
        public string savedAtUtc;
        public SettingsMemory settings = new SettingsMemory();
        public Dictionary<string, FactionMemory> factions = new Dictionary<string, FactionMemory>();
    }

    internal class SettingsMemory
    {
        public int playerMode;
        public bool allowRespawn;
        public int playerStartingRank;
        public float rankMultiplier;
        public float successfulSortieBonus;
        public float nuclearEscalationThreshold;
        public float strategicEscalationThreshold;
        public int minRankTacticalWarhead;
        public int minRankStrategicWarhead;
        public int wrecksMaxNumber;
        public float wrecksDecayTime;
    }

    internal class FactionMemory
    {
        public float startingBalance;
        public float playerJoinAllowance;
        public float playerTaxRate;
        public float regularIncome;
        public float excessFundsDistributePercent;
        public float killReward;
        public float airSkillMultiplier;
        public float surfaceSkillMultiplier;
        public int startingWarheads;
        public int reserveWarheads;
        public int reserveAirframes;
        public int extraReservesPerPlayer;
        public int AIAircraftLimit;
        public float reduceAIPerFriendlyPlayer;
        public float addAIPerEnemyPlayer;
        public bool preventJoin;
        public bool preventDonation;
    }

    // ----------------------------------------------------------------------

    /// <summary>Small transient on-screen note, top-centre, menu-friendly.</summary>
    internal class Toast : MonoBehaviour
    {
        private static string text;
        private static float until;
        private GUIStyle style;

        public static void Show(string message)
        {
            if (!Plugin.ShowToast.Value) return;
            text = message;
            until = Time.unscaledTime + 4f;
        }

        private void OnGUI()
        {
            float remaining = until - Time.unscaledTime;
            if (remaining <= 0f || text == null) return;

            if (style == null)
            {
                style = new GUIStyle
                {
                    fontSize = 16,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter,
                };
            }

            float alpha = Mathf.Clamp01(remaining / 0.5f);
            var rect = new Rect(0, Screen.height * 0.06f, Screen.width, 24f);

            style.normal.textColor = new Color(0f, 0f, 0f, alpha);
            GUI.Label(new Rect(rect.x + 1, rect.y + 1, rect.width, rect.height), text, style);
            style.normal.textColor = new Color(0.55f, 0.85f, 1f, alpha);
            GUI.Label(rect, text, style);
        }
    }
}
