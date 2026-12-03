using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallConnect.Arena2;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.Utility;
using UnityEngine.Rendering.PostProcessing;
using CoopMod;

public partial class PlayerProxySync : NetworkBehaviour
{
    private Transform realPlayerTransform;

    public Light proxyTorchLight;

    [SyncVar(hook = nameof(OnTorchStateChanged))]
    private bool torchEnabled;

    [SyncVar(hook = nameof(OnTorchRangeChanged))]
    private float torchRange;

    [SyncVar(hook = nameof(OnTorchIntensityChanged))]
    private float torchIntensity;

    // Light colour as in their own game (e.g. torch yellow), and whether a Light spell candle floats
    // in front of them
    [SyncVar] private Color32 torchColour = new Color32(255, 255, 255, 255);
    [SyncVar] private bool candleLit;
    private GameObject candleCopy;

    private EnablePlayerTorch localTorchScript;
    private Light localTorchLight;

    // ------------------------------------------------------------------
    // Pause bookkeeping
    // ------------------------------------------------------------------

    // THIS player has a world-freezing window open (reported to the server).
    private bool localPausingWindowOpen = false;

    [Header("Realtime menus")]
    [Tooltip("When on, the windows listed below no longer pause the world for anyone. Turn off to get the old behaviour back.")]
    public bool realtimeMenus = true;

    // Matched by runtime type NAME so a wrong guess can't break compilation.
    // Names appear in "Top window:" in [PlayerProxySync] log lines - extend as more windows get tested.
    private static readonly HashSet<string> RealtimeWindowNames = new HashSet<string>
    {
        "DaggerfallCharacterSheetWindow",
        "DaggerfallInventoryWindow",
        "DaggerfallQuestJournalWindow",
        "DaggerfallNotebookWindow",
        "DaggerfallSpellBookWindow",
        "TimeAdvancePromptWindow",
        "DaggerfallTravelMapWindow",
        "DaggerfallTalkWindow",
        "DaggerfallQuestPopupWindow",
        "DaggerfallMessageBox",
        "DaggerfallCourtWindow",
        "PlayerPaperDollWindow",
        "FamiliarFollowWindow",
        "FamiliarMenuWindow",
        "CoopParleyWindow",             // creature talking before a fight (see CoopParley)

        // Esc menu and everything under it: world keeps running while one player is in settings
        "DaggerfallPauseOptionsWindow",
        "DaggerfallUnitySaveGameWindow",
        "DaggerfallControlsWindow",
        "DaggerfallJoystickControlsWindow",
        "DaggerfallUnityMouseControlsWindow",
        "CoopConnectWindow",
        "CoopRulesWindow",
        "CoopModsWindow",
        "VoiceSettingsWindow",
        "VoicePlayersWindow",
        "SkinSelectWindow",

        // Shops and services: shelves, shopkeepers, guilds, banks, taverns
        "DaggerfallTradeWindow",
        "DaggerfallMerchantServicePopupWindow",
        "DaggerfallMerchantRepairPopupWindow",
        "DaggerfallGuildServicePopupWindow",
        "DaggerfallGuildServiceTraining",
        "DaggerfallGuildServiceCureDisease",
        "DaggerfallGuildServiceDonation",
        "DaggerfallWitchesCovenPopupWindow",
        "DaggerfallQuestOfferWindow",
        "DaggerfallBankingWindow",
        "DaggerfallBankPurchasePopUp",
        "DaggerfallTavernWindow",
        "DaggerfallItemMakerWindow",
        "DaggerfallSpellMakerWindow",
        "DaggerfallPotionMakerWindow",
        "DaggerfallBookReaderWindow",
        "DaggerfallInputMessageBox",
        "DaggerfallListPickerWindow",

        // From other mods
        "ChestChoiceWindow",            // Locked Loot Containers: chest choice
        "GrabModeChoiceWindow",         // Kleptomania: inspecting before taking
    };

    // True from a realtime window opening at the HUD until back at the HUD.
    // Anything stacked on top (message boxes etc.) counts as part of the session.
    //
    // IMPORTANT: DFU's PlayerMouseLook hides/locks the cursor whenever GameManager.IsGamePaused is false
    // (enableMouseLook = !IsGamePaused). So realtime keeps DFU's pause flags ON - cursor visible, input
    // blocked, hotkeys off - and only sets Time.timeScale back to 1 so the local world runs.
    private bool realtimeSession = false;

    // Rest window open. Only the countdown (CurrentRestMode != Selection) freezes others.
    private bool restSession = false;

    // ------------------------------------------------------------------
    // Diagnostics / escape hatch
    // ------------------------------------------------------------------

    [Header("Diagnostics")]
    [Tooltip("Emergency exit: pops all windows, clears menu state and unpauses. Hold Left Shift to force it even if another player's menu is (supposedly) pausing the world.")]
    public KeyCode unstickKey = KeyCode.F7;

    private struct DiagState
    {
        public int windowCount;
        public Type topType;
        public bool gamePaused;
        public bool worldPaused;
        public bool inputPaused;
        public bool localPausing;
        public bool realtime;
        public bool cursorVisible;
        public float timeScale;
        public CursorLockMode lockMode;

        public bool Same(DiagState o)
        {
            return windowCount == o.windowCount && topType == o.topType && gamePaused == o.gamePaused
                && worldPaused == o.worldPaused && inputPaused == o.inputPaused && localPausing == o.localPausing
                && realtime == o.realtime && cursorVisible == o.cursorVisible && lockMode == o.lockMode
                && timeScale == o.timeScale;
        }
    }

    private DiagState lastDiag;
    private bool haveLastDiag = false;
    private float stuckTimer = 0f;
    private bool stuckWarned = false;
    private bool subscribed = false;

    // ------------------------------------------------------------------
    // Lifecycle
    // ------------------------------------------------------------------

    public override void OnStartLocalPlayer()
    {
        base.OnStartLocalPlayer();

        GameObject realPlayer = GameObject.FindGameObjectWithTag("Player");
        if (realPlayer != null)
        {
            realPlayerTransform = realPlayer.transform;

            localTorchScript = realPlayer.GetComponent<EnablePlayerTorch>();
            if (localTorchScript != null && localTorchScript.PlayerTorch != null)
            {
                localTorchLight = localTorchScript.PlayerTorch.GetComponent<Light>();
            }

            localSpellCasting = realPlayer.GetComponentInChildren<FPSSpellCasting>();
            if (localSpellCasting != null)
                localSpellCasting.OnReleaseFrame += OnLocalSpellRelease;

            var pe = GameManager.Instance.PlayerEntity;
            if (pe != null)
                pe.OnDeath += OnLocalPlayerDeath;

            StartGameBehaviour.OnStartGame += OnStartGameFinished;
            SaveLoadManager.OnLoad += OnLocalGameLoaded;
        }
        else
        {
            Debug.LogError("PlayerProxySync: Could not find real DFU player GameObject tagged 'Player'.");
        }

        DaggerfallUI.Instance.UserInterfaceManager.OnWindowChange += HandleWindowChange;

        // Continuing from a co-op save picked on the title screen (see CoopLoadWindow)
        StartCoroutine(ResumeWhenReady());
        subscribed = true;

        DaggerfallAudioSource.OnPlayOneShotRaised += OnLocalSound;
        PlayerFootsteps.OnFootstep += OnLocalFootstep;
        soundHooked = true;

        RestoreSavedAppearance();
        StartCoroutine(AnnounceSession());
    }

    public override void OnStartClient()
    {
        base.OnStartClient();
        if (!remotePlayers.Contains(this))
            remotePlayers.Add(this);

        // Placeholder shape (if the prefab still has one) is on this object itself. Don't search children:
        // that can find the skin's renderer when the skin was built first, and hide the skin.
        capsuleRenderer = GetComponent<MeshRenderer>();

        // Show the skin for other players; hide everything on our own proxy (it's inside the first-person camera)
        ApplySkin(skinKey);
    }

    public override void OnStopClient()
    {
        base.OnStopClient();

        if (isLocalPlayer)
        {
            StopVanity();
            StopShoulder();
            CoopHandsHider.Apply(false);
            DaggerfallWorkshop.Game.UserInterface.PopupText.CoopTopOffset = 0f;
        }
        remotePlayers.Remove(this);
    }

    public override void OnStartServer()
    {
        base.OnStartServer();
        if (skinKey < 0)
            skinKey = CoopSkins.RandomKey();
    }

    public override void OnStopServer()
    {
        base.OnStopServer();
        CoopWorldState.Instance?.ServerRemovePlayerFromPauseSet(netId);
    }

    void OnDestroy()
    {
        remotePlayers.Remove(this);

        if (localSpellCasting != null)
            localSpellCasting.OnReleaseFrame -= OnLocalSpellRelease;

        if (isLocalPlayer && GameManager.HasInstance && GameManager.Instance.PlayerEntity != null)
            GameManager.Instance.PlayerEntity.OnDeath -= OnLocalPlayerDeath;

        if (isLocalPlayer)
            StartGameBehaviour.OnStartGame -= OnStartGameFinished;
            SaveLoadManager.OnLoad -= OnLocalGameLoaded;

        if (soundHooked)
        {
            soundHooked = false;
            DaggerfallAudioSource.OnPlayOneShotRaised -= OnLocalSound;
            PlayerFootsteps.OnFootstep -= OnLocalFootstep;
        }

        // DaggerfallUI outlives this proxy. Without this the handler fires on a destroyed object after a
        // disconnect and can throw mid window-change event.
        if (!subscribed)
            return;
        subscribed = false;

        // Scene closing: UI may be gone already, and touching it here would build a new one mid teardown
        if (!DaggerfallUI.HasInstance)
            return;
        try
        {
            DaggerfallUI.Instance.UserInterfaceManager.OnWindowChange -= HandleWindowChange;
        }
        catch (Exception)
        {
            // Shutting down - nothing to clean up.
        }
    }

    void Update()
    {
        // Runs for every proxy, local or remote, so remote skins animate.
        UpdateSkinAnimState();
        UpdateCrouchSprite();

        if (!isLocalPlayer)
            UpdateBody();

        UpdateHeldLight();

        if (!isLocalPlayer || realPlayerTransform == null)
            return;

        transform.position = realPlayerTransform.position;
        transform.rotation = realPlayerTransform.rotation;
        UpdateMounted();
        KeepDownedFromResting();

        if (localTorchScript != null && localTorchLight != null)
        {
            // Only on change (plus a periodic resend for late joiners)
            bool lightOn = localTorchScript.PlayerTorch.activeSelf && !CoopFamiliar.Lightless;
            Color32 colour = localTorchLight.color;
            if (Time.unscaledTime >= nextCandleLook)
            {
                nextCandleLook = Time.unscaledTime + 0.5f;
                seenCandle = realPlayerTransform.GetComponentInChildren<DaggerfallWorkshop.Game.MagicAndEffects.MagicCandleBehaviour>() != null;
            }
            if (lightOn != sentTorchOn || Mathf.Abs(localTorchLight.range - sentTorchRange) > 0.05f
                || Mathf.Abs(localTorchLight.intensity - sentTorchIntensity) > 0.02f || Time.unscaledTime >= nextTorchSend
                || colour.r != sentTorchColour.r || colour.g != sentTorchColour.g || colour.b != sentTorchColour.b
                || seenCandle != sentCandle)
            {
                nextTorchSend = Time.unscaledTime + 5f;
                sentTorchOn = lightOn;
                sentTorchRange = localTorchLight.range;
                sentTorchIntensity = localTorchLight.intensity;
                sentTorchColour = colour;
                sentCandle = seenCandle;
                CmdUpdateTorchState(lightOn, localTorchLight.range, localTorchLight.intensity, colour, seenCandle);
            }
            UpdateHeldFlatSync(lightOn);
        }

        if (Input.GetKeyDown(unstickKey))
            Unstick(Input.GetKey(KeyCode.LeftShift));

        UpdateWeaponAttackTrigger();

        if (isDowned)
        {
            GameManager.Instance.PlayerMotor.CancelMovement = true;
            GameManager.Instance.WeaponManager.Sheathed = true;
        }

        // Enemies ignore downed players and go for whoever is standing (see CoopEnemyServer.Arbitrate).
        // Spirit familiars are never downed and keep this on themselves.
        if (isDowned != downedUntargeted)
        {
            downedUntargeted = isDowned;
            GameManager.Instance.PlayerEntity.NoTargetMode = isDowned;
        }
        SetDownedGreyscale(isDowned);

        // Re-assert realtime pause/clock state every frame. Other systems (incl. host pause RPCs) can flip it.
        UpdatePeek();
        ApplyRealtimeState();

        // Rest window: selection screen is realtime for everyone; only the countdown freezes the world.
        if (restSession && !realtimeSession)
            SetLocalPausing(RestCountdownActive());

        // DFU's window pop unpauses even while another player is freezing the world. Re-assert the freeze.
        if (!realtimeSession && WorldPausedByOthers && !GameManager.IsGamePaused)
            GameManager.Instance.PauseGame(true, false, false);

        // Input can stay blocked after a window closes if the host's unpause RPC ran first (it doesn't touch input).
        if (!realtimeSession && AtHud() && !GameManager.IsGamePaused && InputManager.Instance.IsPaused)
            InputManager.Instance.IsPaused = false;

        if (CoopWorldState.Instance != null)
        {
            bool frozenByOther = WorldPausedByOthers;
            GameManager.Instance.AllowMenusWhilePausedByOthers = frozenByOther;

            if (frozenByOther && !realtimeSession)
                DaggerfallUI.SetMidScreenText("A PLAYER HAS PAUSED THE GAME", 1f);
        }

        UpdateStuckWatchdog();
        UpdateStatusSync();
        UpdatePresence();
        UpdateHeldWeapon();
        UpdateBodyHeight();
        UpdateWhereabouts();
        UpdateInteract();
        UpdateWallTap();
        UpdateWhistleAndChat();
        CoopGroundGuard.Tick();
        LogState("state change", false);
    }

    // ------------------------------------------------------------------
    // Window handling
    // ------------------------------------------------------------------

    private bool WorldPausedByOthers
    {
        get
        {
            return CoopWorldState.Instance != null
                && CoopWorldState.Instance.CachedWorldPaused
                && !localPausingWindowOpen;
        }
    }

    private void HandleWindowChange(object sender, EventArgs e)
    {
        if (this == null || !isLocalPlayer)
            return;

        // Real death -> character creation -> back to Purgatory. DFU pauses locally throughout;
        // don't freeze everyone else for it.
        if (permittingRealDeath)
        {
            if (localPausingWindowOpen)
                SetLocalPausing(false);
            return;
        }

        var uiManager = DaggerfallUI.Instance.UserInterfaceManager;
        var top = uiManager.TopWindow;
        bool atHud = top == null || top is DaggerfallHUD;

        // --- realtime session start / end ---
        if (atHud)
        {
            EndRealtimeSession();
        }
        else if (realtimeSession && top is DaggerfallTravelPopUp)
        {
            EndRealtimeSession(); // travel confirmation / countdown freezes everyone again
        }
        else
        {
            TryStartRealtimeSession(top);
        }

        if (realtimeSession)
        {
            // Realtime: tell the server nothing, keep the local world running
            // (unless another player's freezing window is pausing the world).
            ApplyRealtimeState();
            LogState("window change (realtime session)", true);
            return;
        }

        // --- rest window: selection freezes nobody, only the countdown does ---
        if (atHud)
            restSession = false;
        else if (top is DaggerfallRestWindow)
            restSession = true;

        bool nowInPausingMenu;
        if (restSession)
        {
            nowInPausingMenu = RestCountdownActive();
        }
        else
        {
            nowInPausingMenu = GameManager.IsGamePaused
                && uiManager.WindowCount > 0
                && !(top is DaggerfallAutomapWindow)
                && !(top is DaggerfallExteriorAutomapWindow)
                && !(top is DaggerfallTravelMapWindow);
        }

        LogState($"window change (nowInPausingMenu: {nowInPausingMenu}, was: {localPausingWindowOpen})", true);
        SetLocalPausing(nowInPausingMenu);

        // Back to a realtime window (e.g. cancelling the travel popup back to the map)
        if (!atHud && TryStartRealtimeSession(top))
        {
            ApplyRealtimeState();
            LogState("window change (realtime session resumed)", true);
        }
    }

    // Match the window class or any base class: mods subclass stock windows (e.g. Convenient Quest Log's
    // journal) and those should behave like the originals
    private static bool IsRealtimeWindow(object window)
    {
        for (Type type = window.GetType(); type != null; type = type.BaseType)
        {
            if (RealtimeWindowNames.Contains(type.Name))
                return true;
        }
        return false;
    }

    private bool TryStartRealtimeSession(object top)
    {
        if (realtimeSession || !realtimeMenus || restSession || localPausingWindowOpen)
            return false;

        if (!IsRealtimeWindow(top))
            return false;

        realtimeSession = true;
        return true;
    }

    // After the network has moved this proxy for the frame
    void LateUpdate()
    {
        UpdateBrandish();

        // Imps and spirits carry no light. DFU re-enables the torch every frame it thinks one is needed,
        // so turn it off here, after that and before drawing.
        if (isLocalPlayer && CoopFamiliar.Lightless && localTorchScript != null && localTorchScript.PlayerTorch != null
            && localTorchScript.PlayerTorch.activeSelf)
            localTorchScript.PlayerTorch.SetActive(false);

        if (isLocalPlayer)
        {
            UpdateVanity();
            UpdateShoulder();
            CoopHandsHider.Apply(SeesOwnBody);
            UpdateDownedView();
            if (realPlayerTransform != null)
                UpdateOwnShadow();
        }
    }

    private static bool AtHud()
    {
        var top = DaggerfallUI.Instance.UserInterfaceManager.TopWindow;
        return top == null || top is DaggerfallHUD;
    }

    private static bool RestCountdownActive()
    {
        var pe = GameManager.Instance.PlayerEntity;
        return pe != null && pe.CurrentRestMode != DaggerfallRestWindow.RestModes.Selection;
    }

    private void SetLocalPausing(bool value)
    {
        if (value == localPausingWindowOpen)
            return;

        localPausingWindowOpen = value;
        if (CoopWorldState.Instance != null)
            CoopWorldState.Instance.CmdSetPlayerMenuState(netId, value);
        else
            Debug.LogError("[PlayerProxySync] CoopWorldState.Instance was null when trying to send menu state!");
    }

    // Realtime window open: DFU pause flags stay on (cursor visible, input blocked, hotkeys off, like any
    // menu), but the clock keeps running unless someone else is really freezing it.
    private void ApplyRealtimeState()
    {
        if (!realtimeSession)
            return;

        // Host unpause RPC (or anything else) can clear the pause flags while our window is open, hiding the
        // cursor and re-enabling input. Restore them.
        if (!GameManager.IsGamePaused)
        {
            Time.timeScale = 1f; // so PauseGame saves a sane value to restore
            GameManager.Instance.PauseGame(true);
        }

        Time.timeScale = WorldPausedByOthers ? 0f : 1f;
    }

    private void EndRealtimeSession()
    {
        if (!realtimeSession)
            return;

        realtimeSession = false;

        // Still paused: don't leave the clock running. (At the HUD the window's normal unpause path restores it.)
        if (GameManager.IsGamePaused)
            Time.timeScale = 0f;
    }

    // ------------------------------------------------------------------
    // Diagnostics
    // ------------------------------------------------------------------

    private DiagState CaptureState()
    {
        var ui = DaggerfallUI.Instance.UserInterfaceManager;
        var top = ui.TopWindow;

        return new DiagState
        {
            windowCount = ui.WindowCount,
            topType = top != null ? top.GetType() : null,
            gamePaused = GameManager.IsGamePaused,
            worldPaused = CoopWorldState.Instance != null && CoopWorldState.Instance.CachedWorldPaused,
            inputPaused = InputManager.Instance.IsPaused,
            localPausing = localPausingWindowOpen,
            realtime = realtimeSession,
            cursorVisible = Cursor.visible,
            timeScale = Time.timeScale,
            lockMode = Cursor.lockState
        };
    }

    private static string Describe(DiagState s)
    {
        return $"Top window: {(s.topType != null ? s.topType.Name : "null")}, WindowCount: {s.windowCount}, "
            + $"IsGamePaused: {s.gamePaused}, TimeScale: {s.timeScale}, CachedWorldPaused: {s.worldPaused}, InputPaused: {s.inputPaused}, "
            + $"localPausingWindowOpen: {s.localPausing}, realtimeSession: {s.realtime}, "
            + $"Cursor: {s.lockMode}/visible={s.cursorVisible}";
    }

    private void LogState(string reason, bool always)
    {
        DiagState now = CaptureState();
        if (!always && haveLastDiag && now.Same(lastDiag))
            return;

        lastDiag = now;
        haveLastDiag = true;
        Debug.Log($"[PlayerProxySync] {reason} | {Describe(now)}");
    }

    // Warn (once per episode) when at the HUD but still paused / input-blocked with no co-op pause to
    // explain it - the "mouse vanished, hotkeys dead" state.
    private void UpdateStuckWatchdog()
    {
        var ui = DaggerfallUI.Instance.UserInterfaceManager;
        var top = ui.TopWindow;
        bool atHud = top == null || top is DaggerfallHUD;

        bool otherPlayerPaused = CoopWorldState.Instance != null && CoopWorldState.Instance.CachedWorldPaused;

        bool suspicious = atHud
            && (GameManager.IsGamePaused || InputManager.Instance.IsPaused)
            && !otherPlayerPaused
            && !localPausingWindowOpen;

        if (!suspicious)
        {
            stuckTimer = 0f;
            stuckWarned = false;
            return;
        }

        stuckTimer += Time.unscaledDeltaTime;
        if (!stuckWarned && stuckTimer > 2f)
        {
            stuckWarned = true;
            Debug.LogWarning($"[PlayerProxySync] STUCK CANDIDATE: on the HUD for 2s+ but paused/input-blocked with no co-op pause active. {Describe(CaptureState())} (auto-recovering)");
            Unstick(false);
        }
    }

    // Emergency recovery: pop every window to the HUD, clear our menu state (tell the server), unpause
    // and unblock input - unless another player's menu is really pausing the world (Left Shift overrides).
    private void Unstick(bool force)
    {
        Debug.LogWarning($"[PlayerProxySync] UNSTICK (force={force}) before: {Describe(CaptureState())}");

        var ui = DaggerfallUI.Instance.UserInterfaceManager;
        int guard = 32;
        while (guard-- > 0 && ui.TopWindow != null && !(ui.TopWindow is DaggerfallHUD))
            ui.PopWindow();

        realtimeSession = false;
        restSession = false;
        peekSession = false;
        SetLocalPausing(false);

        bool otherPlayerPaused = CoopWorldState.Instance != null && CoopWorldState.Instance.CachedWorldPaused;
        if (force || !otherPlayerPaused)
        {
            if (GameManager.IsGamePaused)
                GameManager.Instance.PauseGame(false);
            InputManager.Instance.IsPaused = false;
            Time.timeScale = 1f;
        }

        LogState("after unstick", true);
    }

    // ------------------------------------------------------------------
    // Co-op spawn (bonfire prompt broadcast)
    // ------------------------------------------------------------------

    // Local: this player activated the bonfire
    public void RequestSpawnCheck()
    {
        if (!isLocalPlayer)
            return;
        CmdRequestSpawnCheck();
    }

    [Command]
    private void CmdRequestSpawnCheck()
    {
        RpcShowSpawnPrompt();
    }

    [ClientRpc]
    private void RpcShowSpawnPrompt()
    {
        // Only the owning player sees their prompt
        if (!isLocalPlayer)
            return;

        // Double activation would stack two prompts and start the player twice
        if (!CoopSpawnRedirect.InPurgatory || CoopSpawnHelper.Departing || DaggerfallUI.UIManager.TopWindow is SpawnChoicePromptWindow
            || DaggerfallUI.UIManager.TopWindow is FamiliarFollowWindow)
            return;

        // Familiars pick who to go with, not where
        if (CoopFamiliar.Active)
            DaggerfallUI.UIManager.PushWindow(new FamiliarFollowWindow(DaggerfallUI.UIManager));
        else
            DaggerfallUI.UIManager.PushWindow(new SpawnChoicePromptWindow(DaggerfallUI.UIManager));
    }
}
