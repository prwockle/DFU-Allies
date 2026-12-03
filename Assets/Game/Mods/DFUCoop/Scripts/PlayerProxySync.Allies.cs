using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using CoopMod;

// Part of PlayerProxySync: finding and mending friends.
//   - Wall tap: activate key on a dungeon wall knocks. Anyone within 45 m hears it at that spot and sees
//     a glow there (CoopAllyGlow) - voices carry badly through stone.
//   - Heal Other (CoopSpells): healing is sent to the target, whose own game applies it.
public partial class PlayerProxySync
{
    // Knock reach: normal activation distance
    const float tapReach = PlayerActivate.DefaultActivationDistance;
    float nextTap;

    // ------------------------------------------------------------------
    // Wall tap
    // ------------------------------------------------------------------

    // Local player, every frame
    private void UpdateWallTap()
    {
        if (Time.unscaledTime < nextTap || !AtHud() || GameManager.IsGamePaused)
            return;
        if (!InputManager.Instance.ActionStarted(InputManager.Actions.ActivateCenterObject))
            return;

        GameManager game = GameManager.Instance;
        if (game.PlayerEnterExit == null || !game.PlayerEnterExit.IsPlayerInsideDungeon || game.PlayerEnterExit.Dungeon == null)
            return;

        Camera cam = game.MainCamera;
        if (cam == null)
            return;
        int mask = Physics.DefaultRaycastLayers;
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0)
            mask &= ~(1 << playerLayer);
        RaycastHit hit;
        if (!Physics.Raycast(cam.transform.position, CoopAim.Forward(cam), out hit, tapReach, mask, QueryTriggerInteraction.Ignore))
            return;
        if (!IsBareWall(hit, game.PlayerEnterExit.Dungeon.transform))
            return;

        nextTap = Time.unscaledTime + 0.5f;
        CoopAllyGlow.PlayKnock(hit.point, 0.6f);
        CmdWallTap(hit.point, CoopEnemySync.ComputeAreaKey());
    }

    // ------------------------------------------------------------------
    // Whistle (.) and proximity text chat (,)
    // ------------------------------------------------------------------

    const KeyCode whistleKey = KeyCode.Period;
    const KeyCode chatKey = KeyCode.Comma;
    const float whistleRange = 91f;     // a football field (100 yards)
    const float chatRange = 30f;        // as far as a voice carries
    const int chatMaxLength = 90;
    float nextWhistle;

    // Local player, every frame
    private void UpdateWhistleAndChat()
    {
        if (!AtHud() || GameManager.IsGamePaused)
            return;

        if (Input.GetKeyDown(whistleKey) && Time.unscaledTime >= nextWhistle)
        {
            nextWhistle = Time.unscaledTime + 2f;
            DaggerfallUI.AddHUDText("You whistle.", 1.5f);
            string area = CoopEnemySync.ComputeAreaKey();
            CmdWhistle(HearingSpot(area), area);
        }

        // On release: the press itself would otherwise be typed into the box that opens
        if (Input.GetKeyUp(chatKey))
            OpenChatBox();
    }

    private void OpenChatBox()
    {
        DaggerfallInputMessageBox box = new DaggerfallInputMessageBox(DaggerfallUI.UIManager, null);
        box.SetTextBoxLabel("Say to those nearby:");
        box.TextPanelDistanceX = 9;
        box.TextPanelDistanceY = 8;
        box.TextBox.Text = "";
        box.TextBox.MaxCharacters = chatMaxLength;
        box.TextBox.WidthOverride = 286;
        box.OnGotUserInput += (sender, text) =>
        {
            sender.CloseWindow();
            Say(text);
        };
        box.Show();
    }

    private void Say(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0)
            return;
        if (text.Length > chatMaxLength)
            text = text.Substring(0, chatMaxLength);

        DaggerfallUI.AddHUDText("You: " + text, 8f);
        string area = CoopEnemySync.ComputeAreaKey();
        CmdSay(text, area, HearingSpot(area));
    }

    [Command]
    private void CmdSay(string text, string area, Vector3 position)
    {
        if (string.IsNullOrEmpty(text))
            return;
        if (text.Length > chatMaxLength)
            text = text.Substring(0, chatMaxLength);
        RpcSay(text, area, position);
    }

    // Heard by those in the same place within a voice's reach
    [ClientRpc]
    private void RpcSay(string text, string area, Vector3 position)
    {
        if (isLocalPlayer || !GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
            return;
        string mine = CoopEnemySync.ComputeAreaKey();
        if (!CoopEnemySync.SameArea(area, mine))
            return;
        if (Vector3.Distance(HearingSpot(mine), position) > chatRange)
            return;

        DaggerfallUI.AddHUDText((string.IsNullOrEmpty(statusName) ? "A companion" : statusName) + ": " + text, 8f);
    }

    [Command]
    private void CmdWhistle(Vector3 position, string area)
    {
        RpcWhistle(position, area);
    }

    // No sound yet: a message saying which way it came from
    [ClientRpc]
    private void RpcWhistle(Vector3 position, string area)
    {
        if (isLocalPlayer || !GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
            return;
        string mine = CoopEnemySync.ComputeAreaKey();
        if (!CoopEnemySync.SameArea(area, mine))
            return;

        Vector3 here = HearingSpot(mine);
        if (Vector3.Distance(here, position) > whistleRange)
            return;

        DaggerfallUI.AddHUDText("You hear a whistle coming from the " + CompassWord(here, position) + ".", 5f);
    }

    // ------------------------------------------------------------------
    // Arrests: the others are told, or a player taken to court just vanishes
    // ------------------------------------------------------------------

    [RuntimeInitializeOnLoadMethod]
    static void WatchTheCourt()
    {
        DaggerfallCourtWindow.OnCourtScreen += () =>
        {
            PlayerProxySync me = CoopSkins.LocalProxy();
            if (me != null)
                me.CmdArrested();
        };
    }

    [Command]
    private void CmdArrested()
    {
        RpcArrested();
    }

    [ClientRpc]
    private void RpcArrested()
    {
        if (!isLocalPlayer)
            DaggerfallUI.AddHUDText((string.IsNullOrEmpty(statusName) ? "A companion" : statusName) + " was arrested by the city watch and taken to court.", 8f);
    }

    // Where this game's player is, for judging who hears whom. Outdoors in the world's own coordinates: every game
    // keeps its own local origin, which moves a whole map square at a time, so players a square apart (819 m) can
    // be a few metres apart in local numbers. Inside a place, local positions: every copy of it is laid out alike.
    static Vector3 HearingSpot(string area)
    {
        GameManager game = GameManager.Instance;
        if (CoopEnemySync.IsExteriorKey(area) && game.PlayerGPS != null)
            return new Vector3(game.PlayerGPS.WorldX * MeshReader.GlobalScale, 0f, game.PlayerGPS.WorldZ * MeshReader.GlobalScale);
        return game.PlayerObject.transform.position;
    }

    // Eight winds, +Z north
    static string CompassWord(Vector3 from, Vector3 to)
    {
        Vector3 away = to - from;
        float angle = Mathf.Atan2(away.x, away.z) * Mathf.Rad2Deg;
        if (angle < 0f)
            angle += 360f;
        string[] words = { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
        return words[Mathf.RoundToInt(angle / 45f) % 8];
    }

    // Bare stone only: not a door, chest, lever, person or wall picture
    static bool IsBareWall(RaycastHit hit, Transform dungeon)
    {
        Transform t = hit.collider.transform;
        // (All dungeon geometry carries DaggerfallMesh, so check what's on it, not whether anything is)
        if (!t.IsChildOf(dungeon) || Mathf.Abs(hit.normal.y) > 0.5f)
            return false;
        return t.GetComponentInParent<DaggerfallActionDoor>() == null
            && t.GetComponentInParent<DaggerfallAction>() == null
            && t.GetComponentInParent<DaggerfallLoot>() == null
            && t.GetComponentInParent<DaggerfallEntityBehaviour>() == null
            && t.GetComponentInParent<StaticNPC>() == null
            && t.GetComponentInParent<Billboard>() == null;
    }

    [Command]
    private void CmdWallTap(Vector3 position, string area)
    {
        RpcWallTap(position, area);
    }

    [ClientRpc]
    private void RpcWallTap(Vector3 position, string area)
    {
        if (isLocalPlayer)
            return;     // knocker already heard it locally
        CoopAllyGlow.HearTap(position, area);
    }

    // ------------------------------------------------------------------
    // Teleport To Ally (CoopTeleport): ask a companion's game where they stand, then go there
    // ------------------------------------------------------------------

    public void AskPositionFor(PlayerProxySync target)
    {
        if (isLocalPlayer && target != null)
            CmdAskPositionFor(target.netId);
    }

    [Command]
    private void CmdAskPositionFor(uint targetNetId)
    {
        NetworkIdentity identity;
        if (NetworkIdentity.spawned.TryGetValue(targetNetId, out identity) && identity != null)
        {
            PlayerProxySync target = identity.GetComponent<PlayerProxySync>();
            if (target != null)
                target.RpcTellPositionTo(netId);
        }
    }

    // On the companion's proxy: their game answers
    [ClientRpc]
    private void RpcTellPositionTo(uint askerNetId)
    {
        if (isLocalPlayer)
            CmdPositionReply(askerNetId, CoopTeleport.DescribeHere());
    }

    [Command]
    private void CmdPositionReply(uint askerNetId, string where)
    {
        NetworkIdentity identity;
        if (NetworkIdentity.spawned.TryGetValue(askerNetId, out identity) && identity != null)
        {
            PlayerProxySync asker = identity.GetComponent<PlayerProxySync>();
            if (asker != null)
                asker.RpcPositionForTeleport(where, statusName);
        }
    }

    // On the asker's proxy: their game does the trip
    [ClientRpc]
    private void RpcPositionForTeleport(string where, string name)
    {
        if (isLocalPlayer)
            CoopTeleport.GoTo(where, name);
    }

    // ------------------------------------------------------------------
    // Teleport Ally (CoopTeleport): ask a companion to come to where this player stands
    // ------------------------------------------------------------------

    public void SummonAlly(PlayerProxySync target)
    {
        if (!isLocalPlayer || target == null)
            return;

        string where = CoopTeleport.DescribeHere();
        if (string.IsNullOrEmpty(where))
        {
            DaggerfallUI.AddHUDText("The spell cannot find you a place to call them to.");
            return;
        }
        CmdSummonAlly(target.netId, where, statusName);
        DaggerfallUI.AddHUDText("You call " + (string.IsNullOrEmpty(target.StatusName) ? "your companion" : target.StatusName) + " to your side.");
    }

    [Command]
    private void CmdSummonAlly(uint targetNetId, string where, string callerName)
    {
        NetworkIdentity identity;
        if (!NetworkIdentity.spawned.TryGetValue(targetNetId, out identity) || identity == null)
            return;
        PlayerProxySync target = identity.GetComponent<PlayerProxySync>();
        if (target != null)
            target.RpcSummoned(where, callerName);
    }

    // On the called player's proxy: their game asks, then goes
    [ClientRpc]
    private void RpcSummoned(string where, string callerName)
    {
        if (!isLocalPlayer || !GameManager.HasInstance || CoopSpawnRedirect.InPurgatory || CoopFamiliar.Active)
            return;

        string who = string.IsNullOrEmpty(callerName) ? "A COMPANION" : callerName.ToUpper();
        var uiManager = DaggerfallUI.UIManager;
        DaggerfallMessageBox prompt = new DaggerfallMessageBox(uiManager, DaggerfallMessageBox.CommonMessageBoxButtons.YesNo,
            who + " CALLS YOU TO THEIR SIDE. GO?", uiManager.TopWindow);
        prompt.OnButtonClick += (sender, button) =>
        {
            sender.CloseWindow();
            if (button == DaggerfallMessageBox.MessageBoxButtons.Yes)
                CoopTeleport.GoTo(where, callerName);
        };
        prompt.Show();
    }

    // ------------------------------------------------------------------
    // A word to the others: an enemy talked down (see CoopRules.OnPacified)
    // ------------------------------------------------------------------

    public void TellPacified(string enemyName)
    {
        if (isLocalPlayer)
            CmdTellPacified(enemyName, CoopEnemySync.ComputeAreaKey());
    }

    [Command]
    private void CmdTellPacified(string enemyName, string area)
    {
        RpcTellPacified(enemyName, area);
    }

    [ClientRpc]
    private void RpcTellPacified(string enemyName, string area)
    {
        if (isLocalPlayer || !CoopEnemySync.SameArea(area, CoopEnemySync.ComputeAreaKey()))
            return;
        DaggerfallUI.AddHUDText((string.IsNullOrEmpty(statusName) ? "A companion" : statusName)
            + " talked the " + enemyName + " down. It means none of you harm.", 5f);
    }

    // ------------------------------------------------------------------
    // Heal Other
    // ------------------------------------------------------------------

    // Other player most directly in front and within reach, if any
    public static PlayerProxySync AllyInReach(float reach)
    {
        Camera cam = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
        if (cam == null)
            return null;

        // Facing is judged on the level (a friend close in front sits well below the eyes: a 3D angle to them
        // is steep, and the old test turned down everyone within a metre or two)
        Vector3 forward = CoopAim.Forward(cam);
        forward.y = 0f;
        if (forward.sqrMagnitude < 0.01f)
            forward = cam.transform.up;
        forward.Normalize();

        PlayerProxySync best = null;
        float bestAngle = 55f;
        foreach (PlayerProxySync player in remotePlayers)
        {
            if (player == null || player.isLocalPlayer)
                continue;
            Vector3 toThem = player.transform.position - cam.transform.position;
            if (toThem.magnitude > reach + 0.5f)
                continue;

            Vector3 level = toThem;
            level.y = 0f;
            float angle = level.magnitude < 0.4f ? 0f : Vector3.Angle(forward, level);
            if (angle < bestAngle)
            {
                bestAngle = angle;
                best = player;
            }
        }
        return best;
    }

    // Local player: heal someone else
    public void SendHeal(PlayerProxySync target, int amount)
    {
        if (isLocalPlayer && target != null && amount > 0)
            CmdHealOther(target.netId, amount);
    }

    [Command]
    private void CmdHealOther(uint targetNetId, int amount)
    {
        NetworkIdentity identity;
        if (!NetworkIdentity.spawned.TryGetValue(targetNetId, out identity) || identity == null)
            return;
        PlayerProxySync target = identity.GetComponent<PlayerProxySync>();
        if (target != null)
            target.RpcHealed(amount, statusName);
    }

    // On the healed player's proxy; their game applies it
    [ClientRpc]
    private void RpcHealed(int amount, string healer)
    {
        if (!isLocalPlayer || !GameManager.HasInstance)
            return;
        PlayerEntity player = GameManager.Instance.PlayerEntity;
        if (player == null || player.CurrentHealth <= 0 || isDowned)
            return;
        int before = player.CurrentHealth;
        player.IncreaseHealth(amount);
        Debug.Log($"[CoopSpells] Healed by {healer}: {before} -> {player.CurrentHealth} of {player.MaxHealth}.");
        StatusSoon();
        DaggerfallUI.AddHUDText((string.IsNullOrEmpty(healer) ? "A companion" : healer) + " heals you.");
    }
}
