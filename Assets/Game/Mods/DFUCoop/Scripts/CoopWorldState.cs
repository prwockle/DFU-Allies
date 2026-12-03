using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Weather;
using DaggerfallConnect.Save;

namespace CoopMod
{
    public partial class CoopWorldState : NetworkBehaviour
    {
        public static CoopWorldState Instance;

        private readonly SyncDictionary<ulong, bool> doorStates = new SyncDictionary<ulong, bool>();
        private readonly SyncHashSet<uint> playersInPausingMenu = new SyncHashSet<uint>();

        // Host weather (WeatherType as byte, same as DFU's ClimateWeathers array)
        [SyncVar(hook = nameof(OnSyncedWeatherChanged))]
        private byte syncedWeather;

        // True only during our own WeatherManager.SetWeather call, so the client-side watcher
        // doesn't mistake it for a local weather change
        private bool applyingServerWeather;
        private Coroutine weatherApplyRoutine;

        // ---- World time sync ----

        // Host world time in seconds (DaggerfallDateTime.ToSeconds), refreshed every few seconds.
        // Clients use it to correct drift and to snap on join.
        [SyncVar(hook = nameof(OnSyncedWorldSecondsChanged))]
        private ulong syncedWorldSeconds;

        // Single-frame change above this = time jump (rest tick 600 s, travel minutes/hours).
        // Normal ticking is deltaTime * 12, well below.
        private const long jumpThresholdSeconds = 60;

        // Client corrects only when further off than this (game seconds)
        private const long driftToleranceSeconds = 10;

        // Host snapshot interval (real seconds)
        private const float timeSnapshotInterval = 2f;

        // After a jump, ignore snapshots this long (real seconds) so a pre-jump snapshot can't pull
        // the clock back
        private const float snapshotIgnoreAfterJump = 3f;

        private long lastWorldSeconds;
        private float nextTimeSnapshotTime;
        private float ignoreTimeSnapshotsUntil;

        private bool cachedWorldPaused = false;
        public bool CachedWorldPaused => cachedWorldPaused;

        // ---- Enemy sync ----

        [Header("Enemy sync (experimental)")]
        [Tooltip("Host setting. When on, players in the same dungeon, building or outdoor map pixel share the same enemies. When off, every player has their own private enemies as before.")]
        public bool enableEnemySync = false;

        [Tooltip("Host setting. When on, shop shelves, house containers and dungeon treasure piles hold the same things for every player, what one player takes is gone for the others, and corpses and dropped piles are remembered for players who arrive later. When off, every player has their own as before.")]
        public bool enableShopSync = false;

        [Tooltip("Host setting. When on, the townspeople walking a town's streets are the same for every player there. When off, every player sees their own random crowd as before.")]
        public bool enableTownSync = false;

        // Host's rule choices, visible to everyone
        [SyncVar] private bool enemySyncEnabled;
        public bool EnemySyncEnabled => enemySyncEnabled;

        [SyncVar] private bool shopSyncEnabled;
        public bool ShopSyncEnabled => shopSyncEnabled;

        [SyncVar] private bool townSyncEnabled;
        public bool TownSyncEnabled => townSyncEnabled;

        // Host's mods (see CoopMods.Describe), for joiners to compare against
        [SyncVar] private string hostMods = "";

        // Host's build of the mod (CoopInfo.Version); joiners on another build are warned
        [SyncVar] private string hostVersion = "";

        private void Awake()
        {
            Instance = this;
        }

        public override void OnStartServer()
        {
            base.OnStartServer();

            CoopEnemyServer.Clear();
            deathVoteOpen = false;
            hostMods = CoopMods.Describe();
            hostVersion = CoopInfo.Version;
            CoopShopSync.ServerClear();
            CoopLights.ServerReset();
            CoopChests.ServerClear();
            CoopDecor.ServerClear();
            enemySyncEnabled = enableEnemySync;
            shopSyncEnabled = enableShopSync;
            townSyncEnabled = enableTownSync;

            // All DFU weather changes go through WeatherManager.SetWeather, which raises this
            WeatherManager.OnWeatherChange += ServerOnLocalWeatherChanged;

            WeatherManager wm = GameManager.Instance.WeatherManager;
            if (wm != null && wm.PlayerWeather != null)
                syncedWeather = (byte)wm.PlayerWeather.WeatherType;

            DaggerfallDateTime now = GetWorldNow();
            if (now != null)
            {
                lastWorldSeconds = (long)now.ToSeconds();
                syncedWorldSeconds = (ulong)lastWorldSeconds;
            }
        }

        public override void OnStopServer()
        {
            base.OnStopServer();
            WeatherManager.OnWeatherChange -= ServerOnLocalWeatherChanged;
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            CoopEnemySync.EnsureExists();
            CoopLights.ClientReset();
            CoopChests.ClientReset();
            CoopModSettings.ClientReset();
            CoopDecor.ClientReset();

            // Joiner is told at once if their mods differ from the host's
            if (!isServer)
            {
                CoopMods.CompareWithHost(hostMods);
                if (hostVersion != CoopInfo.Version)
                {
                    Debug.LogWarning($"[CoopWorldState] Host runs {CoopInfo.ShortName} v{hostVersion}, this game v{CoopInfo.Version}.");
                    DaggerfallUI.AddHUDText($"The host runs {CoopInfo.ShortName} v{hostVersion}; you have v{CoopInfo.Version}.", 12f);
                    DaggerfallUI.AddHUDText("Different versions can go out of step. Use the same one.", 12f);
                }
            }
            doorStates.Callback += OnDoorStateChanged;
            unlockedDoors.Callback += OnDoorUnlocked;
            PlayerEnterExit.OnTransitionDungeonInterior += OnEnteredPlace;
            PlayerEnterExit.OnTransitionInterior += OnEnteredPlace;
            ApplyAllDoors();

            // Rest / fast travel ask the other players first (host's client included)
            TimeAdvanceGate.Intercept = ClientInterceptTimeAdvance;
            DaggerfallRestWindow.CoopOnRestTick = LocalRestTick;
            DaggerfallRestWindow.CoopKeepResting = KeepPartyResting;
            DaggerfallRestWindow.CoopOnRestEnd = LocalRestEnd;
            DaggerfallRestWindow.CoopCoversRest = () => SharedRestShowing;
            DaggerfallRestWindow.CoopDrawOver = DrawOverRestWindow;
            DaggerfallTravelPopUp.OnPostFastTravel += ClientOnPostFastTravel;

            // Host owns weather and clock; never overrides its own
            if (!isServer)
            {
                WeatherManager.OnWeatherChange += ClientOnLocalWeatherChanged;
                StreamingWorld.OnInitWorld += ClientOnInitWorld;
                ScheduleWeatherApply();

                // Snap to host clock on join
                SnapToServerTime(true);
            }
        }

        public override void OnStopClient()
        {
            base.OnStopClient();

            WeatherManager.OnWeatherChange -= ClientOnLocalWeatherChanged;
            StreamingWorld.OnInitWorld -= ClientOnInitWorld;
            PlayerEnterExit.OnTransitionDungeonInterior -= OnEnteredPlace;
            PlayerEnterExit.OnTransitionInterior -= OnEnteredPlace;

            TimeAdvanceGate.Intercept = null;
            DaggerfallRestWindow.CoopOnRestTick = null;
            DaggerfallRestWindow.CoopKeepResting = null;
            DaggerfallRestWindow.CoopOnRestEnd = null;
            DaggerfallRestWindow.CoopCoversRest = null;
            DaggerfallRestWindow.CoopDrawOver = null;
            sharedRestOn = false;
            DaggerfallTravelPopUp.OnPostFastTravel -= ClientOnPostFastTravel;
            ClientCleanupAdvanceState();

            if (GameManager.IsGamePaused)
                GameManager.Instance.PauseGame(false);
        }

        #region Weather

        private void ServerOnLocalWeatherChanged(WeatherType weather)
        {
            syncedWeather = (byte)weather;
        }

        private void OnSyncedWeatherChanged(byte oldValue, byte newValue)
        {
            if (isServer)
                return;

            ScheduleWeatherApply();
        }

        // Client's own WeatherManager changed weather (climate, world init, own roll...).
        // Disagrees with host = put host weather back.
        private void ClientOnLocalWeatherChanged(WeatherType weather)
        {
            if (applyingServerWeather)
                return;

            if ((byte)weather != syncedWeather)
                ScheduleWeatherApply();
        }

        // StreamingWorld init clears weather visuals without OnWeatherChange: re-apply after
        private void ClientOnInitWorld()
        {
            ScheduleWeatherApply();
        }

        private void ScheduleWeatherApply()
        {
            if (weatherApplyRoutine == null)
                weatherApplyRoutine = StartCoroutine(ApplySyncedWeatherWhenReady());
        }

        private IEnumerator ApplySyncedWeatherWhenReady()
        {
            // Let WeatherManager finish this frame first
            // (avoids re-entering SetWeather from inside its own OnWeatherChange)
            yield return null;

            // After world init, WeatherManager sets climate weather once PlayerGPS is ready (only ticks outdoors).
            // Wait for that so ours applies last, with a timeout.
            float timeout = 10f;
            WeatherManager wm = GameManager.Instance.WeatherManager;
            while ((wm == null || wm.UpdateWeatherFromClimateArray) && timeout > 0f)
            {
                timeout -= Time.unscaledDeltaTime;
                yield return null;
                wm = GameManager.Instance.WeatherManager;
            }

            if (wm != null)
                ApplyWeatherNow(wm, (WeatherType)syncedWeather);

            weatherApplyRoutine = null;
        }

        private void ApplyWeatherNow(WeatherManager wm, WeatherType weather)
        {
            applyingServerWeather = true;
            try
            {
                wm.SetWeather(weather);

                // SetWeather always sets outdoor fog on RenderSettings. Player inside = restore interior/dungeon fog
                // (as WeatherManager does on save load). Outdoor fog stays remembered for stepping outside.
                if (GameManager.Instance.IsPlayerInsideBuilding)
                    wm.SetFog(wm.InteriorFogSettings, true);
                else if (GameManager.Instance.IsPlayerInsideDungeon || GameManager.Instance.IsPlayerInsideCastle)
                    wm.SetFog(wm.DungeonFogSettings, true);
            }
            finally
            {
                applyingServerWeather = false;
            }
        }

        #endregion

        #region World Time

        private static DaggerfallDateTime GetWorldNow()
        {
            DaggerfallUnity dfUnity = DaggerfallUnity.Instance;
            if (dfUnity == null)
                return null;

            WorldTime worldTime = dfUnity.WorldTime;
            return worldTime != null ? worldTime.Now : null;
        }

        // Watch the local clock for jumps (rest, travel, any big RaiseTime) and keep the host snapshot fresh.
        private void LateUpdate()
        {
            if (!isServer && !isClient)
                return;

            DaggerfallDateTime now = GetWorldNow();
            if (now == null)
                return;

            long current = (long)now.ToSeconds();
            long delta = current - lastWorldSeconds;
            lastWorldSeconds = current;

            // Forward jumps only. Backward changes (save load etc.) get corrected by the next snapshot.
            if (delta >= jumpThresholdSeconds)
                ReportLocalTimeJump(delta);

            if (isServer && Time.unscaledTime >= nextTimeSnapshotTime)
            {
                nextTimeSnapshotTime = Time.unscaledTime + timeSnapshotInterval;
                syncedWorldSeconds = (ulong)current;
            }

            if (isServer)
                ServerValidateAdvanceRequest();
        }

        private void ReportLocalTimeJump(long seconds)
        {
            ignoreTimeSnapshotsUntil = Time.unscaledTime + snapshotIgnoreAfterJump;

            uint senderNetId = NetworkClient.localPlayer != null ? NetworkClient.localPlayer.netId : 0;

            if (isServer)
                RpcApplyTimeJump(seconds, senderNetId);     // host clock already advanced; tell everyone else
            else
                CmdReportTimeJump(seconds, senderNetId);    // ask host to advance and relay
        }

        [Command(requiresAuthority = false)]
        private void CmdReportTimeJump(long seconds, uint senderNetId)
        {
            if (seconds <= 0)
                return;

            DaggerfallDateTime now = GetWorldNow();
            if (now == null)
                return;

            // Advance host clock and record it so our jump detector doesn't re-report it
            now.RaiseTime(seconds);
            lastWorldSeconds += seconds;
            ignoreTimeSnapshotsUntil = Time.unscaledTime + snapshotIgnoreAfterJump;

            RpcApplyTimeJump(seconds, senderNetId);
        }

        [ClientRpc]
        private void RpcApplyTimeJump(long seconds, uint senderNetId)
        {
            // Host clock already right; the player who jumped already advanced locally
            if (isServer)
                return;

            if (NetworkClient.localPlayer != null && NetworkClient.localPlayer.netId == senderNetId)
                return;

            DaggerfallDateTime now = GetWorldNow();
            if (now == null || seconds <= 0)
                return;

            now.RaiseTime(seconds);
            lastWorldSeconds += seconds;
            ignoreTimeSnapshotsUntil = Time.unscaledTime + snapshotIgnoreAfterJump;
        }

        private void OnSyncedWorldSecondsChanged(ulong oldValue, ulong newValue)
        {
            if (isServer)
                return;

            if (Time.unscaledTime < ignoreTimeSnapshotsUntil)
                return;

            SnapToServerTime(false);
        }

        private static readonly System.Reflection.FieldInfo lastGameMinutesField =
            typeof(DaggerfallWorkshop.Game.Entity.PlayerEntity).GetField("lastGameMinutes",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

        // Set the clock; going backward also resets the player's last-tick minute so DFU doesn't throw.
        private static bool SetClockSafely(DaggerfallDateTime now, ulong targetSeconds)
        {
            if ((long)targetSeconds < (long)now.ToSeconds())
            {
                var pe = GameManager.Instance.PlayerEntity;
                if (lastGameMinutesField == null || pe == null)
                    return false; // can't rewind safely, skip

                now.FromSeconds(targetSeconds);
                lastGameMinutesField.SetValue(pe, now.ToClassicDaggerfallTime());
                return true;
            }

            now.FromSeconds(targetSeconds);
            return true;
        }

        private void SnapToServerTime(bool force)
        {
            if (syncedWorldSeconds == 0)
                return;

            DaggerfallDateTime now = GetWorldNow();
            if (now == null)
                return;

            long drift = (long)syncedWorldSeconds - (long)now.ToSeconds();
            if (!force && System.Math.Abs(drift) <= driftToleranceSeconds)
                return;

            if (!SetClockSafely(now, syncedWorldSeconds))
                return;

            lastWorldSeconds = (long)syncedWorldSeconds;
        }

        #endregion

        #region Shared rest

        // Shared rest: one player rests, everyone rests. Clock runs for all, so all get the sleeper's
        // benefits - no fatigue loss over the hours, plus each hour's recovery.
        private bool partyResting;
        private float partyRestUntil;
        private int partyRestFatigue;           // fatigue doesn't fall below this while resting along
        private float partyRestBlockedLogged = -100f;

        // Rest window, each clock step
        private void LocalRestTick(bool recover)
        {
            if (!isClient || CoopFamiliar.Active)
                return;
            CountRestTick(GetLocalNetId(), recover);
            CmdRestTick(GetLocalNetId(), recover);
        }

        [Command(requiresAuthority = false)]
        private void CmdRestTick(uint senderNetId, bool recover)
        {
            RpcRestTick(senderNetId, recover);
        }

        [ClientRpc]
        private void RpcRestTick(uint senderNetId, bool recover)
        {
            if (senderNetId == GetLocalNetId() || !GameManager.HasInstance)
                return;
            CountRestTick(senderNetId, recover);

            DaggerfallWorkshop.Game.Entity.PlayerEntity player = GameManager.Instance.PlayerEntity;
            // (Purgatory is no reason to skip: time passes there too, and unrested it would drain fatigue and stall the party)
            string notResting = player == null ? "no player entity" : CoopFamiliar.Active ? "a familiar" : null;
            if (notResting != null)
            {
                if (Time.unscaledTime - partyRestBlockedLogged > 10f)
                {
                    partyRestBlockedLogged = Time.unscaledTime;
                    Debug.Log($"[CoopRest] Not resting along with {PlayerProxySync.RestNameOf(senderNetId)}: {notResting}.");
                }
                return;
            }

            // Resting: upcoming time costs no fatigue
            if (!partyResting)
            {
                partyRestFatigue = player.CurrentFatigue;
                Debug.Log($"[CoopRest] Resting along with {PlayerProxySync.RestNameOf(senderNetId)}: now {player.CurrentHealth}/{player.CurrentFatigue}/{player.CurrentMagicka} of {player.MaxHealth}/{player.MaxFatigue}/{player.MaxMagicka}.");
            }
            partyResting = true;
            partyRestUntil = Time.unscaledTime + 5f;
            player.IsResting = true;

            if (!recover || player.CurrentHealth <= 0)
                return;
            PlayerProxySync mine = CoopSkins.LocalProxy();
            if (mine != null && (mine.IsDowned || mine.IsAwaitingRespawn))
                return;

            // One hour's recovery, as the rest window gives it
            player.CurrentHealth += DaggerfallWorkshop.Game.Formulas.FormulaHelper.CalculateHealthRecoveryRate(player);
            player.CurrentFatigue += DaggerfallWorkshop.Game.Formulas.FormulaHelper.CalculateFatigueRecoveryRate(player.MaxFatigue);
            player.CurrentMagicka += DaggerfallWorkshop.Game.Formulas.FormulaHelper.CalculateSpellPointRecoveryRate(player);

            partyRestFatigue = player.CurrentFatigue;
            Debug.Log($"[CoopRest] An hour's recovery from {PlayerProxySync.RestNameOf(senderNetId)}'s rest: now {player.CurrentHealth}/{player.CurrentFatigue}/{player.CurrentMagicka} of {player.MaxHealth}/{player.MaxFatigue}/{player.MaxMagicka}.");

            // Send at once: others are watching the meters, and party rest waits on them
            if (mine != null)
                mine.StatusSoon();
        }

        // Sleeper stopped (no tick for a few seconds): wake up
        private void UpdatePartyRest()
        {
            if (!partyResting)
                return;

            if (Time.unscaledTime < partyRestUntil)
            {
                // Whatever drains fatigue with the clock (mods too) isn't to count while resting along
                if (GameManager.HasInstance && GameManager.Instance.PlayerEntity != null
                    && GameManager.Instance.PlayerEntity.CurrentFatigue < partyRestFatigue)
                    GameManager.Instance.PlayerEntity.CurrentFatigue = partyRestFatigue;
                return;
            }

            partyResting = false;
            if (GameManager.HasInstance && GameManager.Instance.PlayerEntity != null
                && !(DaggerfallUI.UIManager.TopWindow is DaggerfallRestWindow))
                GameManager.Instance.PlayerEntity.IsResting = false;
        }

        #endregion

        #region Shared lights

        // Other mods' torches and dungeon lights (see CoopLights). One message pair carries all of it.
        [Command(requiresAuthority = false)]
        public void CmdLightMsg(uint senderNetId, byte kind, string area, byte[] data)
        {
            CoopLights.ServerMessage(this, senderNetId, kind, area, data);
        }

        // targetNetId 0 = everyone
        [ClientRpc]
        public void RpcLightMsg(uint targetNetId, uint senderNetId, byte kind, string area, byte[] data)
        {
            CoopLights.ClientMessage(this, targetNetId, senderNetId, kind, area, data);
        }

        #endregion

        #region Time Advance Consent

        // Why a request ended (sent to clients)
        private const byte ReasonApproved = 0;
        private const byte ReasonDeclined = 1;
        private const byte ReasonCancelled = 2;
        private const byte ReasonBusy = 3;

        private class AdvanceRequest
        {
            public uint id;
            public uint requesterNetId;
            public TimeAdvanceGate.Kind kind;
            public int destX;
            public int destY;
            public readonly HashSet<uint> waiting = new HashSet<uint>();
            public readonly List<uint> followers = new List<uint>();
            public bool playerRest;     // rest until healed: someone picked the shorter one
        }

        // ---- server only ----
        private AdvanceRequest activeRequest;
        private uint nextAdvanceRequestId = 1;
        private uint pendingFollowTraveler;
        private uint[] pendingFollowers;
        private int pendingFollowX;
        private int pendingFollowY;

        // ---- client only ----
        private System.Action pendingProceed;
        private bool pendingIsTravel;
        private const string TravelLine = "The road carries you onward...";
        private bool waitingForAdvanceResult;
        private DaggerfallMessageBox waitingBox;
        private bool closingWaitingBox;
        private TimeAdvancePromptWindow activePrompt;
        private uint activePromptRequestId;

        private static uint GetLocalNetId()
        {
            return NetworkClient.localPlayer != null ? NetworkClient.localPlayer.netId : 0;
        }

        // ---------- Requester side ----------

        // Called by the rest window / travel popup on confirm.
        // true = "taken over, don't start yet"; proceed() runs once everyone agrees.
        private bool ClientInterceptTimeAdvance(TimeAdvanceGate.Kind kind, int destX, int destY, System.Action proceed)
        {
            if (!isClient || NetworkClient.localPlayer == null)
                return false;

            // An Ancestor travelling alone costs no time, so nobody has a say
            if (kind == TimeAdvanceGate.Kind.Travel && CoopFamiliar.TravelsFree)
            {
                CoopLoadingNotice.Run(TravelLine, proceed);
                return true;
            }

            // Host alone: nobody to ask. (Travel still shows its loading notice.)
            if (isServer && NetworkServer.connections.Count <= 1)
            {
                if (kind != TimeAdvanceGate.Kind.Travel)
                    return false;
                CoopLoadingNotice.Run(TravelLine, proceed);
                return true;
            }

            // Already waiting: swallow repeat clicks
            if (waitingForAdvanceResult)
                return true;

            pendingProceed = proceed;
            pendingIsTravel = kind == TimeAdvanceGate.Kind.Travel;
            waitingForAdvanceResult = true;
            ShowWaitingBox();

            CmdRequestTimeAdvance((byte)kind, GetLocalNetId(), destX, destY);
            return true;
        }

        private void ShowWaitingBox()
        {
            closingWaitingBox = false;

            DaggerfallMessageBox box = DaggerfallUI.MessageBox("WAITING FOR OTHER PLAYERS... (CLICK TO CANCEL)");
            box.ClickAnywhereToClose = true;
            box.OnClose += () => OnWaitingBoxClosed(box);
            waitingBox = box;
        }

        // Player closed the waiting box: cancel the request
        private void OnWaitingBoxClosed(DaggerfallMessageBox box)
        {
            if (waitingBox == box)
                waitingBox = null;

            if (closingWaitingBox || !waitingForAdvanceResult)
                return;

            waitingForAdvanceResult = false;
            pendingProceed = null;
            CmdCancelTimeAdvance(GetLocalNetId());
        }

        private void CloseWaitingBox()
        {
            if (waitingBox == null)
                return;

            DaggerfallMessageBox box = waitingBox;
            waitingBox = null;

            closingWaitingBox = true;
            if (ReferenceEquals(DaggerfallUI.Instance.UserInterfaceManager.TopWindow, box))
                box.CloseWindow();
            closingWaitingBox = false;
        }

        private void ClientCleanupAdvanceState()
        {
            if (activePrompt != null)
            {
                activePrompt.Dismiss();
                activePrompt = null;
            }

            waitingForAdvanceResult = false;
            pendingProceed = null;
            CloseWaitingBox();
        }

        // ---------- Server side ----------

        [Command(requiresAuthority = false)]
        private void CmdRequestTimeAdvance(byte kind, uint requesterNetId, int destX, int destY)
        {
            if (activeRequest != null)
            {
                RpcAdvanceResolved(0, requesterNetId, ReasonBusy);
                return;
            }

            AdvanceRequest req = new AdvanceRequest();
            req.id = nextAdvanceRequestId++;
            req.requesterNetId = requesterNetId;
            req.kind = (TimeAdvanceGate.Kind)kind;
            req.destX = destX;
            req.destY = destY;

            // Everyone connected except the requester must answer
            foreach (var conn in NetworkServer.connections.Values)
            {
                if (conn.identity == null)
                    continue;

                uint id = conn.identity.netId;
                if (id != requesterNetId)
                    req.waiting.Add(id);
            }

            pendingFollowers = null;
            activeRequest = req;

            if (req.waiting.Count == 0)
            {
                ResolveAdvanceRequest(ReasonApproved);
                return;
            }

            RpcShowAdvancePrompt(req.id, kind, requesterNetId, req.waiting.ToArray());
        }

        [Command(requiresAuthority = false)]
        private void CmdRespondTimeAdvance(uint requestId, uint responderNetId, byte response)
        {
            if (activeRequest == null || activeRequest.id != requestId)
                return;

            if (!activeRequest.waiting.Remove(responderNetId))
                return;

            if (response == (byte)TimeAdvancePromptWindow.Response.NotYet)
            {
                ResolveAdvanceRequest(ReasonDeclined);
                return;
            }

            if (response == (byte)TimeAdvancePromptWindow.Response.Follow && activeRequest.kind == TimeAdvanceGate.Kind.Travel)
                activeRequest.followers.Add(responderNetId);

            // Rest until healed = party rest only if everyone asked picks it
            if (activeRequest.kind == TimeAdvanceGate.Kind.RestUntilHealed && response != (byte)TimeAdvancePromptWindow.Response.PartyRest)
                activeRequest.playerRest = true;

            if (activeRequest.waiting.Count == 0)
                ResolveAdvanceRequest(ReasonApproved);
        }

        [Command(requiresAuthority = false)]
        private void CmdCancelTimeAdvance(uint requesterNetId)
        {
            if (activeRequest != null && activeRequest.requesterNetId == requesterNetId)
                ResolveAdvanceRequest(ReasonCancelled);
        }

        private void ResolveAdvanceRequest(byte reason)
        {
            AdvanceRequest req = activeRequest;
            activeRequest = null;

            if (req == null)
                return;

            // Remember followers so they can be teleported when the traveler arrives
            if (reason == ReasonApproved && req.kind == TimeAdvanceGate.Kind.Travel && req.followers.Count > 0)
            {
                pendingFollowTraveler = req.requesterNetId;
                pendingFollowers = req.followers.ToArray();
                pendingFollowX = req.destX;
                pendingFollowY = req.destY;
            }
            else
            {
                pendingFollowers = null;
            }

            // Rest: everyone watches (see CoopWorldState.SharedRest)
            if (reason == ReasonApproved && req.kind != TimeAdvanceGate.Kind.Travel)
            {
                byte mode = req.kind != TimeAdvanceGate.Kind.RestUntilHealed ? (req.destY == 1 ? RestModeLoiter : RestModeTimed)
                    : req.playerRest ? RestModePlayer : RestModeParty;
                RpcRestBegins(req.requesterNetId, mode, req.destX);
            }

            RpcAdvanceResolved(req.id, req.requesterNetId, reason);
        }

        // A connected client still owns the player object with this netId
        private static bool ServerHasPlayer(uint playerNetId)
        {
            foreach (var conn in NetworkServer.connections.Values)
            {
                if (conn.identity != null && conn.identity.netId == playerNetId)
                    return true;
            }

            return false;
        }

        // Drop players who disconnected mid-request so nobody waits forever
        private void ServerValidateAdvanceRequest()
        {
            if (activeRequest == null)
                return;

            if (!ServerHasPlayer(activeRequest.requesterNetId))
            {
                activeRequest = null;
                return;
            }

            activeRequest.waiting.RemoveWhere(id => !ServerHasPlayer(id));

            if (activeRequest.waiting.Count == 0)
                ResolveAdvanceRequest(ReasonApproved);
        }

        // ---------- Everyone else ----------

        [ClientRpc]
        private void RpcShowAdvancePrompt(uint requestId, byte kind, uint requesterNetId, uint[] targetNetIds)
        {
            if (System.Array.IndexOf(targetNetIds, GetLocalNetId()) < 0)
                return;

            // Familiars never block: auto "ok" (not "follow" - their own following brings them along).
            if (CoopFamiliar.Active)
            {
                bool untilHealed = (TimeAdvanceGate.Kind)kind == TimeAdvanceGate.Kind.RestUntilHealed;
                CmdRespondTimeAdvance(requestId, GetLocalNetId(),
                    (byte)(untilHealed ? TimeAdvancePromptWindow.Response.PartyRest : TimeAdvancePromptWindow.Response.Ok));
                return;
            }

            // Follow the leader (CO-OP RULES): auto-accept the host's request - follow on journeys when outdoors
            // (indoors there's nothing to follow from; glued players get pulled along anyway), join the host's rest
            if (requesterNetId == CoopRules.LeaderNetId && CoopRules.Follow != CoopRules.FollowNo)
            {
                TimeAdvanceGate.Kind asked = (TimeAdvanceGate.Kind)kind;
                TimeAdvancePromptWindow.Response answer = TimeAdvancePromptWindow.Response.Ok;
                if (asked == TimeAdvanceGate.Kind.Travel && !GameManager.Instance.PlayerEnterExit.IsPlayerInside)
                    answer = TimeAdvancePromptWindow.Response.Follow;
                else if (asked == TimeAdvanceGate.Kind.RestUntilHealed)
                    answer = TimeAdvancePromptWindow.Response.PartyRest;
                DaggerfallUI.AddHUDText("You follow " + PlayerProxySync.RestNameOf(requesterNetId) + "'s lead.");
                CmdRespondTimeAdvance(requestId, GetLocalNetId(), (byte)answer);
                return;
            }

            if (activePrompt != null)
            {
                activePrompt.Dismiss();
                activePrompt = null;
            }

            bool isTravel = (TimeAdvanceGate.Kind)kind == TimeAdvanceGate.Kind.Travel;
            bool restChoice = (TimeAdvanceGate.Kind)kind == TimeAdvanceGate.Kind.RestUntilHealed;
            string message = isTravel ? "A PLAYER IS TRYING TO TRAVEL."
                : restChoice ? PlayerProxySync.RestNameOf(requesterNetId) + " WANTS TO REST UNTIL HEALED."
                : "A PLAYER IS TRYING TO ADVANCE TIME.";

            // Follow only makes sense outdoors
            bool offerFollow = isTravel && !GameManager.Instance.PlayerEnterExit.IsPlayerInside;

            TimeAdvancePromptWindow prompt = new TimeAdvancePromptWindow(
                DaggerfallUI.Instance.UserInterfaceManager,
                message,
                offerFollow,
                response => OnPromptAnswered(requestId, response),
                restChoice);

            activePrompt = prompt;
            activePromptRequestId = requestId;
            DaggerfallUI.Instance.UserInterfaceManager.PushWindow(prompt);
        }

        private void OnPromptAnswered(uint requestId, TimeAdvancePromptWindow.Response response)
        {
            activePrompt = null;
            CmdRespondTimeAdvance(requestId, GetLocalNetId(), (byte)response);
        }

        [ClientRpc]
        private void RpcAdvanceResolved(uint requestId, uint requesterNetId, byte reason)
        {
            // Close this player's prompt if it belongs to the finished request
            if (activePrompt != null && activePromptRequestId == requestId)
            {
                activePrompt.Dismiss();
                activePrompt = null;
            }

            if (GetLocalNetId() != requesterNetId || !waitingForAdvanceResult)
                return;

            System.Action proceed = pendingProceed;
            pendingProceed = null;
            waitingForAdvanceResult = false;
            CloseWaitingBox();

            switch (reason)
            {
                case ReasonApproved:
                    if (proceed == null)
                        break;
                    // Travel ends in a long load: show notice first (see CoopLoadingNotice)
                    if (pendingIsTravel)
                        CoopLoadingNotice.Run(TravelLine, proceed);
                    else
                        proceed();
                    break;

                case ReasonDeclined:
                    DaggerfallUI.MessageBox("A PLAYER DECLINED TO ADVANCE TIME.");
                    break;

                case ReasonBusy:
                    DaggerfallUI.MessageBox("ANOTHER TIME REQUEST IS ALREADY IN PROGRESS.");
                    break;

                // ReasonCancelled: requester cancelled, nothing to show
            }
        }

        // ---------- Following a traveler ----------

        // Runs on the traveler's machine when fast travel finishes
        private void ClientOnPostFastTravel()
        {
            CmdTravelCompleted(GetLocalNetId());
        }

        [Command(requiresAuthority = false)]
        private void CmdTravelCompleted(uint travelerNetId)
        {
            if (pendingFollowers == null || pendingFollowTraveler != travelerNetId)
                return;

            uint[] followers = pendingFollowers;
            pendingFollowers = null;
            RpcFollowTravel(followers, pendingFollowX, pendingFollowY, travelerNetId);
        }

        [ClientRpc]
        private void RpcFollowTravel(uint[] followerNetIds, int destX, int destY, uint travelerNetId)
        {
            int place = System.Array.IndexOf(followerNetIds, GetLocalNetId());
            if (place < 0)
                return;

            CoopLoadingNotice.Run("You follow close behind...", () =>
            {
                PerformFollowTravel(destX, destY);
                StartCoroutine(ArriveBeside(travelerNetId, place));
            });
        }

        // Travel together, arrive together: once this player's own journey lands at the destination,
        // move them next to the player they followed.
        private IEnumerator ArriveBeside(uint leaderNetId, int place)
        {
            GameManager game = GameManager.Instance;
            yield return null;
            yield return null;

            float waited = 0f;
            while (waited < 180f && (game.StreamingWorld.IsInit || game.PlayerEnterExit.IsRespawning))
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            yield return new WaitForSecondsRealtime(0.5f);

            // Position only comparable once both are in the same map pixel
            Transform leader = null;
            PlayerProxySync proxy = null;
            waited = 0f;
            while (waited < 30f)
            {
                leader = PlayerProxySync.TransformOf(leaderNetId);
                proxy = leader != null ? leader.GetComponent<PlayerProxySync>() : null;
                if (proxy == null || game.PlayerEnterExit.IsPlayerInside)
                    yield break;
                string here = CoopEnemySync.ComputeAreaKey();
                if (here.Length > 0 && proxy.WhereKey == here)
                    break;
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            if (proxy == null || proxy.WhereKey != CoopEnemySync.ComputeAreaKey() || proxy.IsAwaitingRespawn)
                yield break;

            // One step to the side of them (each follower a different side), grounded. The ground under that spot
            // may not be built yet in this game: wait for it, and take only ground near the leader's own height
            // (not a roof or a tree top above, not a wall's stump below).
            float angle = (place * 90f + 90f) * Mathf.Deg2Rad;
            Vector3 spot = leader.position + (leader.right * Mathf.Sin(angle) + leader.forward * Mathf.Cos(angle)) * 1.3f;
            RaycastHit hit;
            bool grounded = false;
            for (float built = 0f; built < 10f; built += Time.unscaledDeltaTime)
            {
                if (Physics.Raycast(spot + Vector3.up * 1f, Vector3.down, out hit, 8f, CoopGroundGuard.SolidMask, QueryTriggerInteraction.Ignore)
                    && hit.point.y > leader.position.y - 3f && hit.point.y < leader.position.y + 1.5f)
                {
                    spot.y = hit.point.y + game.PlayerController.height * 0.5f + 0.15f;
                    grounded = true;
                    break;
                }
                yield return null;
            }
            if (!grounded)
                Debug.LogWarning("[CoopWorldState] Arriving beside the leader: no ground found under the spot; using the leader's height.");

            CharacterController controller = game.PlayerController;
            bool wasEnabled = controller.enabled;
            controller.enabled = false;
            game.PlayerObject.transform.position = spot;
            game.PlayerObject.transform.rotation = Quaternion.Euler(0f, leader.eulerAngles.y, 0f);
            controller.enabled = wasEnabled;
            game.PlayerMotor.FixStanding();
        }

        // Same teleport as DaggerfallTravelPopUp.performFastTravel, minus gold, time and healing
        // (the traveler's time jump reaches everyone via time sync)
        private void PerformFollowTravel(int x, int y)
        {
            if (GameManager.Instance.PlayerEnterExit.IsPlayerInside)
            {
                DaggerfallUI.MessageBox("YOU COULD NOT FOLLOW: YOU ARE NOT OUTDOORS.");
                return;
            }

            DaggerfallUI.Instance.PopToHUD();
            DaggerfallUI.Instance.FadeBehaviour.SmashHUDToBlack();

            if (GameManager.Instance.TransportManager.IsOnShip())
                SaveLoadManager.CacheScene(GameManager.Instance.StreamingWorld.SceneName);

            GameManager.Instance.StreamingWorld.RestoreWorldCompensationHeight(0);
            GameManager.Instance.StreamingWorld.TeleportToCoordinates(x, y, StreamingWorld.RepositionMethods.DirectionFromStartMarker);

            // No spawn burst right after arriving
            GameManager.Instance.PlayerEntity.PreventEnemySpawns = true;

            DaggerfallUI.Instance.FadeBehaviour.FadeHUDFromBlack();
        }

        #endregion

        #region Co-op Save/Load

        // Each player saves under their own character name, in this shared slot name instead of
        // QuickSave, so it can't collide with personal quicksaves.
        public const string CoopSaveName = "CoopSave";

        // Host triggers a real save/load for everyone. Host's pause-menu button only.
        [Command(requiresAuthority = false)]
        public void CmdBroadcastCoopSave()
        {
            RpcDoCoopSave();
        }

        [ClientRpc]
        private void RpcDoCoopSave()
        {
            if (CoopFamiliar.Active)
            {
                CoopFamiliar.RememberSpot(); // no save file, only where it was
                return;
            }
            if (isServer)
                return; // host already saved locally before the Command

            SaveOwnCoopSave();
        }

        [Command(requiresAuthority = false)]
        public void CmdBroadcastCoopLoad()
        {
            // Reloaded world: clear downed state, cancel any death vote, forget known enemies
            ServerClearEveryoneDowned();
            if (deathVoteOpen)
            {
                deathVoteOpen = false;
                RpcDeathVoteResult(outcomeAverted);
            }
            CoopEnemyServer.Reset();
            CoopShopSync.ServerClear();
            CoopChests.ServerClear();
            CoopLights.ServerReset();
            CoopDecor.ServerClear();
            RpcDoCoopLoad();
        }

        [ClientRpc]
        private void RpcDoCoopLoad()
        {
            CoopLoadClientWaitWindow.CloseIfOpen();
            if (CoopFamiliar.Active)
            {
                CoopFamiliar.ReturnToSpot();
                return;
            }
            if (isServer)
                return; // host already loaded locally before the Command

            if (!LoadOwnCoopSave())
                DaggerfallUI.AddHUDText("The others have gone back to the last co-op save. You have none to go back to.");
        }

        void ServerClearEveryoneDowned()
        {
            foreach (NetworkConnectionToClient connection in NetworkServer.connections.Values)
            {
                if (connection == null || connection.identity == null)
                    continue;
                PlayerProxySync player = connection.identity.GetComponent<PlayerProxySync>();
                if (player != null)
                    player.ServerClearDowned();
            }
        }

        // ---- this game's own part in a co-op save ----

        // Character this game's co-op save belongs to. A player who died since is a new character with a
        // new name; loading brings back the old one.
        static string coopSaveCharacter;

        public static string CoopSaveCharacter
        {
            get
            {
                if (!string.IsNullOrEmpty(coopSaveCharacter))
                    return coopSaveCharacter;
                return GameManager.HasInstance && GameManager.Instance.PlayerEntity != null ? GameManager.Instance.PlayerEntity.Name : null;
            }
        }

        public static void RememberCoopSaveCharacter(string name)
        {
            coopSaveCharacter = name;
        }

        public static bool HasOwnCoopSave()
        {
            if (!GameManager.HasInstance || CoopFamiliar.Active)
                return false;
            string name = CoopSaveCharacter;
            return !string.IsNullOrEmpty(name)
                && GameManager.Instance.SaveLoadManager.FindSaveFolderByNames(name, CoopSaveName) != -1;
        }

        public static void SaveOwnCoopSave()
        {
            string name = GameManager.Instance.PlayerEntity.Name;
            // Fresh list from disk: another copy of the game may share the save folder
            SaveLoadManager.Instance.EnumerateSaves();
            SaveLoadManager.Instance.Save(name, CoopSaveName);
            coopSaveCharacter = name;
        }

        // Load this game's co-op save after clearing current-life state (downed, bonfire departure).
        // false = no save.
        public static bool LoadOwnCoopSave()
        {
            if (GameManager.HasInstance)
                GameManager.Instance.SaveLoadManager.EnumerateSaves();
            if (!HasOwnCoopSave())
                return false;

            PlayerProxySync local = NetworkClient.localPlayer != null ? NetworkClient.localPlayer.GetComponent<PlayerProxySync>() : null;
            if (local != null)
                local.PrepareForDeathReload();
            CoopSpawnHelper.CancelDeparture();

            SaveLoadManager.Instance.Load(CoopSaveCharacter, CoopSaveName);
            return true;
        }

        // Pause menu CO-OP SAVE / CO-OP LOAD
        public static void PauseMenuCoopSave()
        {
            if (Instance == null)
                return;

            if (NetworkServer.active)
            {
                if (GameManager.Instance.SaveLoadManager.IsSavingPrevented)
                {
                    DaggerfallUI.MessageBox(TextManager.Instance.GetLocalizedText("cannotSaveNow"));
                    return;
                }
                // Familiar host: no own save, still saves for everyone else
                if (!CoopFamiliar.Active)
                    SaveOwnCoopSave();
                Instance.CmdBroadcastCoopSave();
            }
            else
            {
                Instance.CmdRequestCoopSaveFromHost(GameManager.Instance.PlayerEntity.Name);
                DaggerfallUI.MessageBox("REQUEST SENT TO HOST.");
            }
        }

        public static void PauseMenuCoopLoad()
        {
            if (Instance == null)
                return;

            if (NetworkServer.active)
            {
                // Familiar host: nothing to load, still loads for everyone else
                if (!CoopFamiliar.Active && !LoadOwnCoopSave())
                {
                    DaggerfallUI.MessageBox("NO CO-OP SAVE FOUND.");
                    return;
                }
                Instance.CmdBroadcastCoopLoad();
            }
            else
            {
                Instance.CmdRequestCoopLoadFromHost(GameManager.Instance.PlayerEntity.Name);
                DaggerfallUI.MessageBox("REQUEST SENT TO HOST.");
            }
        }

        // Client asks the host to run the save/load for everyone.
        [Command(requiresAuthority = false)]
        public void CmdRequestCoopSaveFromHost(string requesterName)
        {
            RpcNotifyHostRequest(requesterName, true);
        }

        [Command(requiresAuthority = false)]
        public void CmdRequestCoopLoadFromHost(string requesterName)
        {
            RpcNotifyHostRequest(requesterName, false);
        }

        [ClientRpc]
        private void RpcNotifyHostRequest(string requesterName, bool isSave)
        {
            if (!isServer)
                return;

            DaggerfallUI.MessageBox($"{requesterName} REQUESTS A {(isSave ? "SAVE" : "LOAD")}. PRESS CO-OP {(isSave ? "SAVE" : "LOAD")} TO DO IT FOR EVERYONE.");
        }

        #endregion

        #region Death vote

        // Downed timer runs out -> everyone votes on loading the last co-op save.
        // Needs more than half yes; a tie or timeout lets the death stand.
        // Players without a co-op save (or without a character) don't vote.
        public const float DeathVoteSeconds = 30f;

        const byte voteNo = 0;
        const byte voteYes = 1;
        const byte voteAbstain = 2;

        const byte outcomeCarryOn = 0;
        const byte outcomeReload = 1;
        const byte outcomeNoSave = 2;       // host has no co-op save, nobody asked
        const byte outcomeAverted = 3;      // dying player revived during the vote

        // Server
        bool deathVoteOpen;
        float deathVoteEnds;
        readonly HashSet<uint> deathVoteAsked = new HashSet<uint>();
        readonly HashSet<uint> deathVoteYes = new HashSet<uint>();
        readonly HashSet<uint> deathVoteNo = new HashSet<uint>();
        readonly HashSet<uint> deathVoteDying = new HashSet<uint>();

        // Every client: count of finished votes, and whether the last one reloaded the save.
        // A dying player's game watches these for its outcome.
        public int DeathVoteResults { get; private set; }
        public bool DeathVoteReloaded { get; private set; }

        DaggerfallMessageBox deathVotePrompt;

        void Update()
        {
            UpdatePartyRest();
            UpdateSharedRest();
            UpdatePartyWait();
            UpdateRules();
            if (isClient)
                CoopLights.Tick(this);

            if (isServer && deathVoteOpen && Time.unscaledTime >= deathVoteEnds)
                ServerCountDeathVote(true);
        }

        // (A save made by a since-lost character counts: loading brings them back)
        static bool HasCoopSave()
        {
            return HasOwnCoopSave();
        }

        // From the game of a player whose downed timer just ran out
        [Command(requiresAuthority = false)]
        public void CmdStartDeathVote(uint dyingNetId, string dyingName)
        {
            // Vote already running for someone else: one answer covers both
            if (deathVoteOpen)
            {
                deathVoteDying.Add(dyingNetId);
                return;
            }

            // No host save = no shared world to go back to (familiar hosts keep none)
            if (!HasCoopSave() && !CoopFamiliar.Active)
            {
                RpcDeathVoteResult(outcomeNoSave);
                return;
            }

            deathVoteAsked.Clear();
            deathVoteYes.Clear();
            deathVoteNo.Clear();
            deathVoteDying.Clear();

            foreach (NetworkConnectionToClient connection in NetworkServer.connections.Values)
            {
                if (connection != null && connection.identity != null)
                    deathVoteAsked.Add(connection.identity.netId);
            }

            deathVoteDying.Add(dyingNetId);
            deathVoteEnds = Time.unscaledTime + DeathVoteSeconds;
            deathVoteOpen = true;

            RpcDeathVote(dyingNetId, dyingName ?? "");
        }

        [Command(requiresAuthority = false)]
        public void CmdCastDeathVote(uint voterNetId, byte choice)
        {
            if (!deathVoteOpen || !deathVoteAsked.Contains(voterNetId))
                return;

            deathVoteYes.Remove(voterNetId);
            deathVoteNo.Remove(voterNetId);
            if (choice == voteAbstain)
                deathVoteAsked.Remove(voterNetId);
            else if (choice == voteYes)
                deathVoteYes.Add(voterNetId);
            else
                deathVoteNo.Add(voterNetId);

            ServerCountDeathVote(false);
        }

        void ServerCountDeathVote(bool timeUp)
        {
            if (!deathVoteOpen)
                return;

            int asked = deathVoteAsked.Count;
            if (asked > 0 && deathVoteYes.Count * 2 > asked)
                ServerEndDeathVote(outcomeReload);
            else if (timeUp || asked == 0 || deathVoteNo.Count * 2 >= asked)
                ServerEndDeathVote(outcomeCarryOn);
        }

        // Server: downed player revived. If theirs was the only death on the vote, cancel it.
        public void ServerDeathAverted(uint revivedNetId)
        {
            if (!isServer || !deathVoteOpen || !deathVoteDying.Remove(revivedNetId))
                return;

            if (deathVoteDying.Count == 0)
                ServerEndDeathVote(outcomeAverted);
        }

        void ServerEndDeathVote(byte outcome)
        {
            deathVoteOpen = false;

            if (outcome == outcomeReload)
            {
                // Reloaded world: clear downed state, forget known enemies and shops
                ServerClearEveryoneDowned();

                CoopEnemyServer.Reset();
                CoopShopSync.ServerClear();
                CoopChests.ServerClear();
                CoopLights.ServerReset();
                CoopDecor.ServerClear();
            }

            RpcDeathVoteResult(outcome);
        }

        [ClientRpc]
        private void RpcDeathVote(uint dyingNetId, string dyingName)
        {
            if (NetworkClient.localPlayer == null)
                return;

            uint me = NetworkClient.localPlayer.netId;
            bool mine = me == dyingNetId;

            if (!HasCoopSave())
            {
                CmdCastDeathVote(me, voteAbstain);
                if (!mine && !CoopSpawnRedirect.InPurgatory)
                    DaggerfallUI.AddHUDText(dyingName + " is dying. You have no co-op save to go back to.");
                return;
            }

            string text = mine
                ? "YOU ARE DYING. RELOAD LAST CO-OP SAVE?"
                : dyingName.ToUpper() + " IS DYING. RELOAD LAST CO-OP SAVE?";

            CloseDeathVotePrompt();

            var uiManager = DaggerfallUI.UIManager;
            DaggerfallMessageBox prompt = new DaggerfallMessageBox(uiManager, DaggerfallMessageBox.CommonMessageBoxButtons.YesNo, text, uiManager.TopWindow);
            prompt.OnButtonClick += (sender, button) =>
            {
                sender.CloseWindow();

                // Only answers to the open vote count
                if (deathVotePrompt != prompt)
                    return;
                deathVotePrompt = null;

                bool yes = button == DaggerfallMessageBox.MessageBoxButtons.Yes;
                if (NetworkClient.localPlayer != null)
                    CmdCastDeathVote(NetworkClient.localPlayer.netId, yes ? voteYes : voteNo);
                DaggerfallUI.AddHUDText(yes ? "You voted to reload." : "You voted to carry on.");
            };
            deathVotePrompt = prompt;
            prompt.Show();
        }

        // Remove the question once it no longer matters. If something is open over it, leave it there;
        // it just stops counting.
        void CloseDeathVotePrompt()
        {
            DaggerfallMessageBox prompt = deathVotePrompt;
            deathVotePrompt = null;
            if (prompt != null && DaggerfallUI.UIManager.TopWindow == prompt)
                prompt.CloseWindow();
        }

        [ClientRpc]
        private void RpcDeathVoteResult(byte outcome)
        {
            CloseDeathVotePrompt();

            if (outcome == outcomeReload)
            {
                if (CoopFamiliar.Active)
                {
                    DaggerfallUI.AddHUDText("The party goes back to the last co-op save.");
                    CoopFamiliar.ReturnToSpot();
                }
                else if (HasCoopSave())
                {
                    DaggerfallUI.AddHUDText("The party goes back to the last co-op save.");
                    LoadOwnCoopSave();
                }
                else if (!CoopSpawnRedirect.InPurgatory)
                {
                    DaggerfallUI.AddHUDText("The others have gone back to the last co-op save.");
                }
            }
            else if (outcome == outcomeCarryOn && !CoopSpawnRedirect.InPurgatory)
            {
                DaggerfallUI.AddHUDText("The party carries on.");
            }
            else if (outcome == outcomeNoSave && !CoopSpawnRedirect.InPurgatory)
            {
                // Otherwise a death with no vote looks like a broken vote
                DaggerfallUI.AddHUDText("A player is dying, and the host has no co-op save to go back to.");
            }

            DeathVoteReloaded = outcome == outcomeReload;
            DeathVoteResults++;
        }

        #endregion

        #region Enemy sync

        // Enemy sync transport: one opaque, chunked message channel each way.
        // Message meanings: CoopEnemyNet / CoopEnemyServer / CoopEnemySync.
        [Command(requiresAuthority = false)]
        public void CmdEnemyMsg(uint senderNetId, int msgId, int index, int count, byte kind, byte[] data)
        {
            CoopEnemyNet.ServerReceive(senderNetId, msgId, index, count, kind, data);
        }

        [ClientRpc]
        public void RpcEnemyMsg(uint targetNetId, int msgId, int index, int count, byte kind, byte[] data)
        {
            CoopEnemyNet.ClientReceive(targetNetId, msgId, index, count, kind, data);
        }

        #endregion

        #region Quest sync

        // Relay one chunk of a just-accepted quest to everyone (see CoopQuestSync)
        [Command(requiresAuthority = false)]
        public void CmdQuestOfferChunk(uint senderNetId, string senderName, int transferId, int index, int count, byte[] data)
        {
            RpcQuestOfferChunk(senderNetId, senderName, transferId, index, count, data);
        }

        [ClientRpc]
        private void RpcQuestOfferChunk(uint senderNetId, string senderName, int transferId, int index, int count, byte[] data)
        {
            CoopQuestSync.ReceiveChunk(senderNetId, senderName, transferId, index, count, data);
        }

        #endregion

        #region Doors

        // Doors keyed by position as well as number: DFU numbers doors by their slot in the dungeon block,
        // and blocks repeat across dungeons.
        private readonly SyncHashSet<ulong> unlockedDoors = new SyncHashSet<ulong>();

        private static uint PlaceHash(string place)
        {
            unchecked
            {
                uint hash = 2166136261;
                for (int i = 0; i < place.Length; i++)
                    hash = (hash ^ place[i]) * 16777619;
                return hash;
            }
        }

        private static ulong DoorKey(ulong loadID)
        {
            return ((ulong)PlaceHash(CoopEnemySync.ComputeAreaKey()) << 32) | (loadID & 0xFFFFFFFFUL);
        }

        // Called by the door when this player opens or closes it
        public void RequestToggleDoor(DaggerfallActionDoor door)
        {
            CmdRequestToggleDoor(DoorKey(door.LoadID));
        }

        private void OnDoorStateChanged(SyncIDictionary<ulong, bool>.Operation op, ulong key, bool isOpen)
        {
            ApplyDoorState(key, isOpen, false);
        }

        private void OnDoorUnlocked(SyncSet<ulong>.Operation op, ulong key)
        {
            DaggerfallActionDoor door = FindDoor(key);
            if (door != null)
                door.CurrentLockValue = 0;
        }

        // This player's copy of the door, if they're in its place
        private static DaggerfallActionDoor FindDoor(ulong key)
        {
            string place = CoopEnemySync.ComputeAreaKey();
            if (place.Length == 0 || (uint)(key >> 32) != PlaceHash(place))
                return null;

            uint id = (uint)key;
            return ActiveGameObjectDatabase.GetActiveActionDoors().FirstOrDefault(d => (uint)d.LoadID == id);
        }

        private void ApplyDoorState(ulong key, bool isOpen, bool instant)
        {
            DaggerfallActionDoor door = FindDoor(key);
            if (door == null)
                return;

            // Open for one = open for all; the opener handled the lock
            if (isOpen)
                door.SetOpen(true, instant, true);
            else
                door.SetOpen(false, instant);
        }

        // On entering a place: apply door states left by others
        private void ApplyAllDoors()
        {
            foreach (var kvp in doorStates)
                ApplyDoorState(kvp.Key, kvp.Value, true);

            foreach (ulong key in unlockedDoors)
            {
                DaggerfallActionDoor door = FindDoor(key);
                if (door != null)
                    door.CurrentLockValue = 0;
            }
        }

        private void OnEnteredPlace(PlayerEnterExit.TransitionEventArgs args)
        {
            StartCoroutine(ApplyDoorsOnceThere());
        }

        private IEnumerator ApplyDoorsOnceThere()
        {
            // Place isn't always the player's whereabouts yet at transition time
            float waited = 0f;
            while (waited < 30f && CoopEnemySync.ComputeAreaKey().Length == 0)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            yield return null;
            ApplyAllDoors();
        }

        [Command(requiresAuthority = false)]
        public void CmdRequestToggleDoor(ulong key)
        {
            bool currentlyOpen = doorStates.TryGetValue(key, out bool open) && open;
            doorStates[key] = !currentlyOpen;
            if (!currentlyOpen)
                unlockedDoors.Add(key);
        }

        #endregion


        [Command(requiresAuthority = false)]
        public void CmdSetPlayerMenuState(uint playerNetId, bool inMenu)
        {
            if (inMenu)
                playersInPausingMenu.Add(playerNetId);
            else
                playersInPausingMenu.Remove(playerNetId);

            RecalculatePause();
        }

        public void ServerRemovePlayerFromPauseSet(uint playerNetId)
        {
            playersInPausingMenu.Remove(playerNetId);
            RecalculatePause();
        }

        private void RecalculatePause()
        {
            // Proxies call in from OnStopServer during shutdown, when this object is already un-spawned
            // and there's nobody to send the RPC to.
            if (!NetworkServer.active || !isServer)
            {
                cachedWorldPaused = false;
                return;
            }

            bool shouldBePaused = playersInPausingMenu.Count > 0;
            RpcApplyPause(shouldBePaused);
        }

        [ClientRpc]
        private void RpcApplyPause(bool paused)
        {
            cachedWorldPaused = paused;
            GameManager.Instance.PauseGame(paused, false, false);
        }

        [Command(requiresAuthority = false)]
        public void CmdRequestDropLoot(string itemsJson, Vector3 position, int iconArchive, int iconRecord, string area)
        {
            ulong loadID = DaggerfallUnity.NextUID;
            RpcSpawnDroppedLoot(loadID, itemsJson, position, iconArchive, iconRecord, area);
        }

        // Each game has its own world copy; only players at the drop location can place it.
        // (Others get it later through container sync if they visit.)
        static bool IsHere(string area)
        {
            return string.IsNullOrEmpty(area) || CoopEnemySync.SameArea(area, CoopEnemySync.ComputeAreaKey());
        }

        // Permanent player death: body stays where it fell, holding everything carried.
        [Command(requiresAuthority = false)]
        public void CmdRequestDropCorpse(string itemsJson, Vector3 position, int corpseArchive, int corpseRecord, string playerName, string area)
        {
            ulong loadID = DaggerfallUnity.NextUID;
            RpcSpawnCorpse(loadID, itemsJson, position, corpseArchive, corpseRecord, playerName, area);
        }

        [ClientRpc]
        private void RpcSpawnCorpse(ulong loadID, string itemsJson, Vector3 position, int corpseArchive, int corpseRecord, string playerName, string area)
        {
            if (!IsHere(area))
                return;

            DaggerfallLoot loot = GameObjectHelper.CreateLootContainer(
                LootContainerTypes.CorpseMarker,
                InventoryContainerImages.Corpse2,
                position,
                GameObjectHelper.GetSpawnParentTransform(),
                corpseArchive,
                corpseRecord,
                loadID);

            // Normal corpse: anyone can loot; stays when empty
            loot.customDrop = true;
            loot.playerOwned = false;
            loot.entityName = playerName ?? "";
            loot.WorldContext = GameManager.Instance.PlayerEnterExit.WorldContext;
            CoopShopSync.PlayerCorpses.Add(loadID);

            ItemData_v1[] itemData = (ItemData_v1[])SaveLoadManager.Deserialize(typeof(ItemData_v1[]), itemsJson);
            loot.Items.DeserializeItems(itemData);
        }

        [ClientRpc]
        private void RpcSpawnDroppedLoot(ulong loadID, string itemsJson, Vector3 position, int iconArchive, int iconRecord, string area)
        {
            if (!IsHere(area))
                return;

            Transform parent = GameObjectHelper.GetSpawnParentTransform();

            DaggerfallLoot loot = GameObjectHelper.CreateLootContainer(
                LootContainerTypes.DroppedLoot,
                InventoryContainerImages.Chest,
                position,
                parent,
                iconArchive,
                iconRecord,
                loadID);

            loot.customDrop = true;
            loot.playerOwned = true;

            ItemData_v1[] itemData = (ItemData_v1[])SaveLoadManager.Deserialize(typeof(ItemData_v1[]), itemsJson);
            loot.Items.DeserializeItems(itemData);
            CoopArrows.Dress(loot);
        }

        [Command(requiresAuthority = false)]
        public void CmdRequestLootPickup(ulong loadID, ulong itemUID)
        {
            RpcRemoveLootItem(loadID, itemUID);
        }

        // Player took part of a stack from a dropped pile (their own copy already adjusted).
        public void RequestLootStackTake(ulong loadID, ulong itemUID, int count)
        {
            CmdRequestLootStackTake(loadID, itemUID, count, GetLocalNetId());
        }

        [Command(requiresAuthority = false)]
        private void CmdRequestLootStackTake(ulong loadID, ulong itemUID, int count, uint takerNetId)
        {
            RpcReduceLootStack(loadID, itemUID, count, takerNetId);
        }

        [ClientRpc]
        private void RpcReduceLootStack(ulong loadID, ulong itemUID, int count, uint takerNetId)
        {
            if (count < 1 || takerNetId == GetLocalNetId())
                return;

            DaggerfallLoot loot = ActiveGameObjectDatabase.GetActiveLoot()
                .FirstOrDefault(l => l.LoadID == loadID);
            if (loot == null)
                return;

            DaggerfallUnityItem item = loot.Items.GetItem(itemUID);
            if (item == null)
                return;

            if (count >= item.stackCount)
                loot.Items.RemoveItem(item);
            else
                item.stackCount -= count;
        }

        [ClientRpc]
        private void RpcRemoveLootItem(ulong loadID, ulong itemUID)
        {
            DaggerfallLoot loot = ActiveGameObjectDatabase.GetActiveLoot()
                .FirstOrDefault(l => l.LoadID == loadID);

            if (loot == null)
                return;

            DaggerfallUnityItem item = loot.Items.GetItem(itemUID);
            if (item != null)
                loot.Items.RemoveItem(item);

            if (loot.Items.Count == 0 && DaggerfallUI.Instance.InventoryWindow.LootTarget != loot)
            {
                GameObjectHelper.RemoveLootContainer(loot);
            }
        }
    }
}
