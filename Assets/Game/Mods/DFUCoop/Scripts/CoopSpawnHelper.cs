using System.Collections.Generic;
using DaggerfallConnect;
using DaggerfallConnect.Arena2;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Questing;

namespace CoopMod
{
    // Moves the local player from Purgatory into the real world. Purely local - each client runs its own
    // DFU world, no server approval needed. Position then syncs via the proxy's NetworkTransform.
    public static class CoopSpawnHelper
    {
        public enum StartType
        {
            Normal,
            RandomDungeon,
            RandomCity,
            RandomWorld
        }

        // Start destination. A random start's place is picked at choice time so it can be shared: companions
        // go to the exact same place (see CoopWorldState.StartTogether).
        public struct Destination
        {
            public StartType Type;
            public int Region;      // -1 = none (Normal Start, or no place found)
            public int MapIndex;
        }

        public static Destination Choose(StartType type)
        {
            Destination destination = new Destination { Type = type, Region = -1, MapIndex = -1 };
            System.Func<DFRegion.LocationTypes, bool> filter;
            switch (type)
            {
                case StartType.RandomDungeon:
                    filter = IsDungeonType;
                    break;
                case StartType.RandomCity:
                    filter = t => t == DFRegion.LocationTypes.TownCity;
                    break;
                case StartType.RandomWorld:
                    filter = null;  // any location type
                    break;
                default:
                    return destination;
            }
            PickRandom(filter, out destination.Region, out destination.MapIndex);
            return destination;
        }

        public static bool IsImplemented(StartType type)
        {
            return true;
        }

        // Start is delayed after the click: window closes, bonfire quiet a few seconds, then departure.
        // Otherwise the same click (or the next) lands on the start's first message.
        public const float DepartDelay = 5f;

        private static CoopSpawnRedirect departHost;
        private static float departDeadline;
        private static UnityEngine.Coroutine departRoutine;

        // Between choosing a start and leaving. (Capped at the departure's max duration: a departure cut short
        // - Purgatory reset by a death or new game - must not leave the bonfire dead.)
        public static bool Departing
        {
            get { return departHost != null && UnityEngine.Time.unscaledTime < departDeadline; }
        }

        // New character in Purgatory: any departure in progress is over
        public static void CancelDeparture()
        {
            if (departHost != null && departRoutine != null)
                departHost.StopCoroutine(departRoutine);
            departRoutine = null;
            departHost = null;
        }

        public static void BeginStart(StartType type)
        {
            BeginStart(Choose(type));
        }

        public static void BeginStart(Destination destination)
        {
            if (Departing || !CoopSpawnRedirect.InPurgatory)
                return;

            if (CoopSpawnRedirect.Instance == null)
            {
                DoStart(destination);
                return;
            }

            departHost = CoopSpawnRedirect.Instance;
            departDeadline = UnityEngine.Time.unscaledTime + DepartDelay + 65f;
            DaggerfallUI.AddHUDText("The flames stir. You will be on your way in a moment...", DepartDelay);
            departRoutine = departHost.StartCoroutine(Depart(destination));
        }

        private static System.Collections.IEnumerator Depart(Destination destination)
        {
            yield return new UnityEngine.WaitForSecondsRealtime(DepartDelay);

            // Not underneath a window the player opened meanwhile
            float waited = 0f;
            while (waited < 60f && !(DaggerfallUI.UIManager.TopWindow is DaggerfallWorkshop.Game.UserInterfaceWindows.DaggerfallHUD))
            {
                waited += UnityEngine.Time.unscaledDeltaTime;
                yield return null;
            }

            // Place builds in one long step: show a line for it (see CoopLoadingNotice)
            CoopLoadingNotice.Show("The flames take you...");
            yield return new UnityEngine.WaitForEndOfFrame();
            yield return null;

            departHost = null;
            DoStart(destination);
        }

        // New-game cinematics, held back from character creation, play after leaving Purgatory and before
        // anything there speaks
        private static string[] heldCinematics;

        public static void HoldCinematics(string[] names)
        {
            heldCinematics = names;
        }

        private static void PlayHeldCinematics()
        {
            string[] names = heldCinematics;
            heldCinematics = null;
            if (names == null || names.Length == 0)
                return;

            System.Action play = () =>
            {
                // Pushed in reverse so they play in order
                var uiManager = DaggerfallUI.UIManager;
                for (int i = names.Length - 1; i >= 0; i--)
                {
                    var cinematic = (DaggerfallWorkshop.Game.UserInterfaceWindows.DaggerfallVidPlayerWindow)
                        DaggerfallWorkshop.Game.UserInterfaceWindows.UIWindowFactory.GetInstanceWithArgs(
                            DaggerfallWorkshop.Game.UserInterfaceWindows.UIWindowType.VidPlayer, new object[] { uiManager, names[i] });
                    uiManager.PushWindow(cinematic);
                }
            };
            if (CoopSpawnRedirect.Instance != null)
                CoopSpawnRedirect.Instance.AfterArrival(0.5f, play);
            else
                play();
        }

        public static void DoStart(Destination destination)
        {
            StartType type = destination.Type;
            // Leave Purgatory only once; a second start would warp again
            if (!CoopSpawnRedirect.InPurgatory)
                return;

            PlayHeldCinematics();

            switch (type)
            {
                case StartType.Normal:
                    DoNormalStart();
                    break;
                case StartType.RandomDungeon:
                    DoRandomStart(destination, true);
                    ShowIntro("You awaken in a dark, cold place, and you haven't a clue how you got here.");
                    break;
                case StartType.RandomCity:
                    DoRandomStart(destination, false); // in the streets, even if the city has a dungeon
                    ShowIntro("You step foot in a place you don't recognize. Maybe I should ask around?");
                    break;
                case StartType.RandomWorld:
                    DoRandomStart(destination, true);
                    ShowIntro("You awaken in an unknown location, and you haven't a clue how you got here.");
                    break;
            }

            MeetMentor(type);
        }

        // Prenni'dine sees each player off: once in (and past the start's messages), he waits a few steps
        // ahead with a line about where they landed, then vanishes (see CoopMentorNpc)
        private static void MeetMentor(StartType type)
        {
            if (CoopFamiliar.Active)
                return;

            const string opening = "You see Prenni'dine, the Harlequin.";
            const string closing = "The jovial character slips quickly into the shadows and vanishes without a trace.";
            if (CoopSpawnRedirect.Instance != null)
                CoopSpawnRedirect.Instance.AfterArrival(4f, () => CoopMentorNpc.AppearBeforePlayer(MentorVoice(type), opening, closing, MentorWords(type)));
            else
                CoopMentorNpc.AppearBeforePlayer(MentorVoice(type), opening, closing, MentorWords(type));
        }

        // His recordings for a start: files in Resources/NpcVoice, <name>_1, <name>_2 ... one per box below
        private static string MentorVoice(StartType type)
        {
            switch (type)
            {
                case StartType.RandomDungeon: return "dungeon";
                case StartType.RandomCity: return "city";
                case StartType.RandomWorld: return "world";
                default: return "normal";
            }
        }

        // What he says: one entry per message box. Picked when he appears, so it can name the place (or tell
        // where a random start landed).
        private static string[] MentorWords(StartType type)
        {
            switch (type)
            {
                case StartType.RandomDungeon:
                    return new[]
                    {
                        "Dark. Eerie. Uncertain. I do adore this scenario ... Especially because I'll be leaving it right away.",
                        "Be on your guard. Stay in the light ... Or stay out of it.",
                        "Can't trust either one. Dahaha!",
                    };

                case StartType.RandomCity:
                    return new[]
                    {
                        "Welcome to " + PlaceName() + ". Try not to get overwhelmed with the sights and the sounds of a bustling town like this one.",
                        "I'm ... Known around here, so I think I will take leave ... quickly ...",
                        "Don't take what isn't yours! Unless it's better off that way! Dahaha!",
                    };

                case StartType.RandomWorld:
                    return new[]
                    {
                        "Where ... ARE we?",
                        "Well ... I suppose it's up to you to find that out.",
                        "Well, you're here. Keep your wits. Equip your mits.",
                        "Behind you! ... Nay, but a jest! A change of trousers for you? Dahaha!",
                    };

                default:
                    return new[]
                    {
                        "Ah, you've chosen Privateer's Hold. This is a mysterious place, but one that many have come to know quite well.",
                        "Take a moment to breathe in front of the fire. Gather your things - Make absolute certain you've equipped your best tools and implements. You wouldn't want to be caught unprepared.",
                        "Beware of walking bones ... Dahaha!",
                    };
            }
        }

        // The town the player stands in
        private static string PlaceName()
        {
            PlayerGPS gps = GameManager.HasInstance ? GameManager.Instance.PlayerGPS : null;
            return gps != null && gps.HasCurrentLocation && !string.IsNullOrEmpty(gps.CurrentLocation.Name)
                ? gps.CurrentLocation.Name
                : "this town";
        }

        // Random-start intro text in DFU's message box. Normal Start keeps the Privateer's Hold tutorial text.
        private static void ShowIntro(string text)
        {
            // A few seconds after arrival, so it's read with the place in view, not over a loading screen
            if (CoopSpawnRedirect.Instance != null)
                CoopSpawnRedirect.Instance.AfterArrival(3f, () => DaggerfallUI.MessageBox(text));
            else
                DaggerfallUI.MessageBox(text);
        }

        private static bool IsDungeonType(DFRegion.LocationTypes t)
        {
            return t == DFRegion.LocationTypes.DungeonLabyrinth
                || t == DFRegion.LocationTypes.DungeonKeep
                || t == DFRegion.LocationTypes.DungeonRuin;
        }

        // Same sequence as StartGameBehaviour.StartNewCharacter for placing a fresh character,
        // undoing CoopSpawnRedirect's Purgatory hold.
        private static void DoNormalStart()
        {
            DFPosition mapPixel = new DFPosition(DaggerfallUnity.Settings.StartCellX, DaggerfallUnity.Settings.StartCellY);

            DFLocation location = new DFLocation();
            ContentReader.MapSummary mapSummary;
            bool hasLocation = DaggerfallUnity.Instance.ContentReader.HasLocation(mapPixel.X, mapPixel.Y, out mapSummary);
            if (hasLocation)
                hasLocation = DaggerfallUnity.Instance.ContentReader.GetLocation(mapSummary.RegionIndex, mapSummary.MapIndex, out location);

            bool startInDungeon = DaggerfallUnity.Settings.StartInDungeon && hasLocation && location.HasDungeon;
            PlaceAtLocation(mapPixel, location, startInDungeon);

            // Tutorial and main quest text likewise wait until the player is in
            if (CoopSpawnRedirect.Instance != null)
                CoopSpawnRedirect.Instance.AfterArrival(3f, () => StartHeldQuests(true));
            else
                StartHeldQuests(true);
        }

        // Starting quests were held back in Purgatory (see CoopSpawnRedirect). Everyone gets the main quest.
        // Only Normal Start gets the tutorial and the main quest's opening scroll (both about Privateer's
        // Hold); random starts have their own intro.
        private static void StartHeldQuests(bool normalStart)
        {
            // Familiar going alone: no quests
            if (CoopFamiliar.Active)
                return;

            QuestMachine questMachine = QuestMachine.Instance;

            if (normalStart && questMachine.FindQuests(CoopSpawnRedirect.TutorialQuestName).Length == 0)
                questMachine.StartQuest(CoopSpawnRedirect.TutorialQuestName);

            if (questMachine.FindQuests(CoopSpawnRedirect.MainQuestStarterName).Length == 0)
            {
                questMachine.StartQuest(CoopSpawnRedirect.MainQuestStarterName);

                if (!normalStart)
                {
                    // Its first step hasn't run yet, so the scroll can still be stopped
                    foreach (ulong uid in questMachine.FindQuests(CoopSpawnRedirect.MainQuestStarterName))
                    {
                        Quest quest = questMachine.GetQuest(uid);
                        if (quest != null)
                            quest.CoopSuppressedPopups.Add(CoopSpawnRedirect.MainQuestIntroMessageId);
                    }
                }
            }
        }

        // Uniformly random location matching typeFilter (null = any) across all regions
        private static bool PickRandom(System.Func<DFRegion.LocationTypes, bool> typeFilter, out int region, out int mapIndex)
        {
            region = -1;
            mapIndex = -1;
            var mapFileReader = DaggerfallUnity.Instance.ContentReader.MapFileReader;
            var candidates = new List<(int region, int mapIndex)>();

            int regionCount = mapFileReader.RegionCount;
            for (int r = 0; r < regionCount; r++)
            {
                DFRegion dfRegion = mapFileReader.GetRegion(r);
                for (int i = 0; i < dfRegion.LocationCount; i++)
                {
                    if (typeFilter == null || typeFilter(dfRegion.MapTable[i].LocationType))
                        candidates.Add((r, i));
                }
            }

            if (candidates.Count == 0)
            {
                UnityEngine.Debug.LogWarning("[CoopSpawnHelper] No matching locations found for random start.");
                return false;
            }

            var pick = candidates[UnityEngine.Random.Range(0, candidates.Count)];
            region = pick.region;
            mapIndex = pick.mapIndex;
            return true;
        }

        // Place the player at the chosen start location
        private static void DoRandomStart(Destination destination, bool allowDungeonStart)
        {
            DFLocation location;
            if (destination.Region < 0
                || !DaggerfallUnity.Instance.ContentReader.GetLocation(destination.Region, destination.MapIndex, out location))
            {
                UnityEngine.Debug.LogWarning("[CoopSpawnHelper] Failed to load chosen random location - falling back to Normal Start.");
                DoNormalStart();
                return;
            }

            DFPosition mapPixel = MapsFile.LongitudeLatitudeToMapPixel(location.MapTableData.Longitude, location.MapTableData.Latitude);
            bool startInDungeon = allowDungeonStart && location.HasDungeon;
            PlaceAtLocation(mapPixel, location, startInDungeon);

            StartHeldQuests(false);
        }

        private static void PlaceAtLocation(DFPosition mapPixel, DFLocation location, bool startInDungeon)
        {
            StreamingWorld streamingWorld = GameManager.Instance.StreamingWorld;
            PlayerEnterExit playerEnterExit = GameManager.Instance.PlayerEnterExit;

            // Clean slate. StartDungeonInterior doesn't remove an existing dungeon, so a second start would stack them.
            playerEnterExit.DisableAllParents(true);

            if (startInDungeon)
            {
                // As StartNewCharacter: keep the exterior world suppressed while inside the dungeon, or it loads
                // underneath and moves the player to the terrain origin.
                streamingWorld.TeleportToCoordinates(mapPixel.X, mapPixel.Y);
                streamingWorld.suppressWorld = true;
                playerEnterExit.EnableDungeonParent();
                playerEnterExit.StartDungeonInterior(location);
            }
            else
            {
                // World loads over the next frames and places the player itself at a start marker (or terrain origin
                // if there's no location object).
                playerEnterExit.EnableExteriorParent();

                // Area map disabled itself when this character started in the starting dungeon; nothing on this path
                // tells it the player is outdoors again
                foreach (ExteriorAutomap areaMap in UnityEngine.Resources.FindObjectsOfTypeAll<ExteriorAutomap>())
                {
                    if (areaMap != null && areaMap.gameObject.scene.IsValid())
                        areaMap.gameObject.SetActive(true);
                }
                streamingWorld.TeleportToCoordinates(mapPixel.X, mapPixel.Y, StreamingWorld.RepositionMethods.RandomStartMarker);
                streamingWorld.suppressWorld = false;
            }

            DaggerfallUI.Instance.FadeBehaviour.FadeHUDFromBlack();

            CoopSpawnRedirect.ResyncFloatingOrigin();

            // Dungeons only, where the final position is already known. Outdoors the current position is still
            // the old one, and restoring it 2 s later drops the player through the ground.
            if (startInDungeon && CoopSpawnRedirect.Instance != null)
            {
                var t = GameManager.Instance.PlayerObject.transform;
                CoopSpawnRedirect.Instance.ProtectAndReposition(t.position, t.rotation, 2f);
            }
        }
    }
}
