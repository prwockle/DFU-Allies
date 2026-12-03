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

// Part of PlayerProxySync: downed state, revive, healing other players.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Co-op death (downed state / revive)
    // ------------------------------------------------------------------

    public const float DownedSeconds = 60f;

    // Health given by a revive. Declared before isDowned so it arrives first when both change together.
    [SyncVar] private int reviveHealth = 1;

    [SyncVar(hook = nameof(OnDownedChanged))] private bool isDowned;
    public bool IsDowned => isDowned;
    public bool IsAwaitingRespawn => isAwaitingRespawn;

    // Hides this player's proxy for everyone between real death and the new character spawning
    [SyncVar(hook = nameof(OnAwaitingRespawnChanged))] private bool isAwaitingRespawn;

    [Command]
    private void CmdSetAwaitingRespawn(bool value)
    {
        isAwaitingRespawn = value;
    }

    private void OnAwaitingRespawnChanged(bool oldValue, bool newValue)
    {
        ApplySkin(skinKey);
    }

    // Fires when this player finishes StartGameBehaviour's start flow (incl. new character after death).
    // Clears the hidden state once back in the world.
    private void OnStartGameFinished(object sender, EventArgs e)
    {
        if (!isLocalPlayer)
            return;
        ResetLifeState();
    }

    // Any save loaded (co-op or not): player state is whatever the save says
    private void OnLocalGameLoaded(SaveData_v1 saveData)
    {
        if (!isLocalPlayer)
            return;
        ResetLifeState();
        CoopSpawnHelper.CancelDeparture();
    }

    // New or resumed life: clear anything left over from the last one.
    // (permittingRealDeath stays true after a real death, see DownedTimerRoutine - left alone, the next
    // fatal hit would kill outright.)
    private void ResetLifeState()
    {
        permittingRealDeath = false;
        reviveInvulnerable = false;
        if (downedTimerCoroutine != null)
        {
            StopCoroutine(downedTimerCoroutine);
            downedTimerCoroutine = null;
        }
        // Downed at save time: keep the save's health, not a revive's
        if (isDowned)
        {
            skipReviveRestore = true;
            CmdSetDowned(false);
        }
        if (isAwaitingRespawn)
            CmdSetAwaitingRespawn(false);
    }

    // No resting while downed: rest window closes immediately (sleep would heal them in place)
    private float nextRestRefusal;

    private void KeepDownedFromResting()
    {
        if (!isDowned)
            return;
        if (DaggerfallUI.UIManager.TopWindow is DaggerfallRestWindow)
        {
            DaggerfallUI.UIManager.PopWindow();
            if (Time.unscaledTime >= nextRestRefusal)
            {
                nextRestRefusal = Time.unscaledTime + 2f;
                DaggerfallUI.AddHUDText("You cannot rest while you are dying.");
            }
        }
        GameManager.Instance.PlayerEntity.IsResting = false;
    }

    public const float ReviveInvulnSeconds = 10f;

    private Coroutine downedTimerCoroutine;
    private bool permittingRealDeath;
    private bool reviveInvulnerable;

    // Local health hit 0: cancel the vanilla death cinematic and go down instead,
    // unless this death is deliberately allowed (real death after the timer).
    private void OnLocalPlayerDeath(DaggerfallEntity entity)
    {
        if (!isLocalPlayer)
            return;

        // Possessed body died = the creature's death, not the player's: the Ancestor drifts free
        // (CoopFamiliar.Possession handles it next update)
        if (CoopFamiliar.Possessing)
        {
            GameManager.Instance.PlayerDeath.ClearDeathAnimation();
            return;
        }

        // Familiars are never downed or revived: normal game death (they carry nothing), then a fresh start.
        if (CoopFamiliar.Active && !permittingRealDeath)
        {
            permittingRealDeath = true;
            if (isDowned)
                CmdSetDowned(false);
            CmdSetAwaitingRespawn(true);
            return;
        }

        // Lethal hit during post-revive grace: cancel the cinematic, set health to exactly 1
        // (not full - GodMode would heal to max as a side effect of blocking damage).
        if (reviveInvulnerable)
        {
            GameManager.Instance.PlayerDeath.ClearDeathAnimation();
            GameManager.Instance.PlayerEntity.SetHealth(1, true);
            return;
        }

        if (permittingRealDeath)
            return;

        // Hit again while downed (burning spell, poison, fall, unaware enemy). DFU restarted its death
        // sequence; stop it, or the player dies for real with the downed timer still running.
        if (isDowned)
        {
            GameManager.Instance.PlayerDeath.ClearDeathAnimation();
            return;
        }

        permittingRealDeath = false; // fresh downed cycle
        GameManager.Instance.PlayerDeath.ClearDeathAnimation();
        CmdSetDowned(true);
    }

    [Command]
    private void CmdSetDowned(bool value)
    {
        isDowned = value;
    }

    // Every client (incl. the downed player) on synced state change
    private void OnDownedChanged(bool oldValue, bool newValue)
    {
        if (!isLocalPlayer)
            return;

        if (newValue)
        {
            skipReviveRestore = false;
            downedSince = Time.time;
            downedTimerCoroutine = StartCoroutine(DownedTimerRoutine());
        }
        else
        {
            if (downedTimerCoroutine != null)
            {
                StopCoroutine(downedTimerCoroutine);
                downedTimerCoroutine = null;
            }

            // permittingRealDeath: this false-transition is our own post-timer cleanup (real death already
            // handled below), not a revive - skip health restore.
            if (skipReviveRestore)
            {
                // Up only because the co-op save is loading, which sets health itself
                skipReviveRestore = false;
            }
            else if (!permittingRealDeath)
            {
                // At least 1 HP; more if the reviver has medical training (see RequestRevive)
                PlayerEntity me = GameManager.Instance.PlayerEntity;
                me.SetHealth(Mathf.Clamp(reviveHealth, 1, Mathf.Max(1, me.MaxHealth)), true);
                StartCoroutine(ReviveInvulnerabilityRoutine());
            }
        }
    }

    private System.Collections.IEnumerator ReviveInvulnerabilityRoutine()
    {
        reviveInvulnerable = true;
        yield return new WaitForSeconds(ReviveInvulnSeconds);
        reviveInvulnerable = false;
    }

    private System.Collections.IEnumerator DownedTimerRoutine()
    {
        // Familiars wait longer, then return on their own (below). Others wait for help - unless nobody is
        // left standing. Without permadeath (CO-OP RULES) they wait indefinitely.
        bool waitForever = !CoopFamiliar.Active && CoopRules.Permadeath == CoopRules.PermadeathNo;
        float limit = CoopFamiliar.Active ? CoopFamiliar.RespawnSeconds : waitForever ? float.PositiveInfinity : DownedSeconds;
        float elapsed = 0f, nobodyStanding = 0f;
        while (elapsed < limit)
        {
            yield return null;
            elapsed += Time.deltaTime;
            nobodyStanding = !CoopFamiliar.Active && NobodyLeftStanding() ? nobodyStanding + Time.deltaTime : 0f;
            if (nobodyStanding >= NobodyStandingSeconds)
            {
                downedSince = Time.time - DownedSeconds;     // countdown ends with it
                break;
            }
        }

        if (!isDowned)
            yield break; // revived just before the timer ran out

        // Familiars always come back, next to the player they follow
        if (CoopFamiliar.Active && CoopFamiliar.Instance != null)
        {
            skipReviveRestore = true;
            CmdSetDowned(false);
            CoopFamiliar.Instance.Recover();
            yield break;
        }

        // RESPAWN (CO-OP RULES): no save reload, no new character - wake up outside
        if (CoopRules.Permadeath == CoopRules.PermadeathRespawn)
        {
            StartCoroutine(RespawnOutside());
            yield break;
        }

        // Before anything is lost, everyone votes: accept this death or load the last co-op save.
        // A revive during the vote stops this routine and cancels the vote.
        CoopWorldState world = CoopWorldState.Instance;
        if (world != null)
        {
            int resultsSeen = world.DeathVoteResults;
            world.CmdStartDeathVote(netId, GameManager.Instance.PlayerEntity.Name);

            float waited = 0f;
            while (world != null && world.DeathVoteResults == resultsSeen && waited < CoopWorldState.DeathVoteSeconds + 10f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            if (!isDowned)
                yield break;
            // Party reloaded: this game is loading its save, or (none) the server will mark this player revived
            if (world != null && world.DeathVoteResults != resultsSeen && world.DeathVoteReloaded)
                yield break;
        }

        // Without permadeath, only a downed party nobody could help gets here: respawn outside instead of dying
        if (CoopRules.Permadeath != CoopRules.PermadeathYes)
        {
            StartCoroutine(RespawnOutside());
            yield break;
        }

        // Point of no return
        permittingRealDeath = true;
        DropCorpseLoot();
        CmdSetAwaitingRespawn(true);

        // Stay down a moment longer: the body must reach this game and be vouched for to the host (container
        // sync) before this game's copy of the place is torn down - otherwise a solo death leaves nothing behind.
        yield return new WaitForSecondsRealtime(1.5f);

        // permittingRealDeath intentionally stays true so that when synced isDowned=false eventually arrives
        // (a network round-trip on non-host clients), OnDownedChanged still skips the revive-health restore.
        // Reset only at the start of the NEXT downed cycle.
        // (On the host it arrives during this call and stops this routine: nothing may wait between here
        // and the end.)
        CmdSetDowned(false);

        // Let the real death cinematic play: leads to character creation, which CoopSpawnRedirect sends to Purgatory.
        GameManager.Instance.PlayerEntity.SetHealth(0);
    }

    // RESPAWN: everything carried stays where they fell as a body pile; wake just outside the dungeon or
    // building (in place if outdoors), naked, 10% health and fatigue, no magicka. Runs separately: getting
    // this player up ends the downed routine that starts it.
    const float respawnHealth = 0.1f;

    private System.Collections.IEnumerator RespawnOutside()
    {
        PlayerEntity me = GameManager.Instance.PlayerEntity;

        // Unequip everything: all of it goes in the pile
        for (int slot = 0; slot < ItemEquipTable.EquipTableLength; slot++)
        {
            DaggerfallUnityItem worn = me.ItemEquipTable.UnequipItem((EquipSlots)slot);
            if (worn != null)
                me.UpdateEquippedArmorValues(worn, false);
        }
        DropCorpseLoot();

        // Let the body reach the others before leaving the place (see DownedTimerRoutine)
        yield return new WaitForSecondsRealtime(1.5f);

        skipReviveRestore = true;
        CmdSetDowned(false);

        PlayerEnterExit enterExit = GameManager.Instance.PlayerEnterExit;
        if (enterExit.IsPlayerInsideDungeon)
            enterExit.TransitionDungeonExterior(true);
        else if (enterExit.IsPlayerInsideBuilding)
            enterExit.TransitionExterior(true);

        float waited = 0f;
        do
        {
            yield return null;
            waited += Time.unscaledDeltaTime;
        }
        while (waited < 20f && (enterExit.IsRespawning || enterExit.IsPlayerInside && waited < 3f));

        me.SetHealth(Mathf.Max(1, Mathf.RoundToInt(me.MaxHealth * respawnHealth)), true);
        me.SetFatigue(Mathf.Max(1, Mathf.RoundToInt(me.MaxFatigue * respawnHealth)), true);
        me.SetMagicka(0, true);
        DaggerfallUI.AddHUDText("You come to outside, weak, and with nothing but your life.", 6f);
    }

    // Everyone who could help is down too: cut the wait short after a few seconds
    const float NobodyStandingSeconds = 5f;

    private static bool NobodyLeftStanding()
    {
        int down = 0;
        foreach (PlayerProxySync player in AllPlayers)
        {
            // (Players still in Purgatory can't help either: their place is "nowhere")
            if (player == null || player.familiarKind != 0 || player.isAwaitingRespawn || player.WhereKey.Length == 0)
                continue;
            if (!player.isDowned)
                return false;
            down++;
        }
        return down > 0;
    }

    // Leave the body where they fell, holding everything carried. A normal corpse from then on,
    // unrelated to this player's proxy.
    private void DropCorpseLoot()
    {
        if (CoopWorldState.Instance == null)
            return;

        PlayerEntity me = GameManager.Instance.PlayerEntity;
        var items = me.Items;

        if (me.GoldPieces > 0)
        {
            items.AddItem(ItemBuilder.CreateGoldPieces(me.GoldPieces));
            me.GoldPieces = 0;
        }

        string itemsJson = SaveLoadManager.Serialize(typeof(ItemData_v1[]), items.SerializeItems());
        Vector3 dropPosition = GameManager.Instance.PlayerMotor.FindGroundPosition();
        string area = CoopEnemySync.ComputeAreaKey();

        SkinEntry entry = CoopSkins.Get(skinKey);
        if (entry != null)
        {
            // Corpse of the worn skin. Archive and record packed in one int, see EnemyBasics.CorpseTexture.
            MobileEnemy enemy = CoopSkins.ToMobileEnemy(entry);
            int corpseTexture = (entry.Gender == MobileGender.Female && enemy.FemaleCorpseTexture != 0)
                ? enemy.FemaleCorpseTexture
                : enemy.CorpseTexture;

            CoopWorldState.Instance.CmdRequestDropCorpse(itemsJson, dropPosition, corpseTexture >> 16, corpseTexture & 0xffff, me.Name, area);
        }
        else
        {
            // No skin = no corpse sprite: plain pile of belongings
            int iconArchive = DaggerfallLootDataTables.randomTreasureArchive;
            int iconIndex = UnityEngine.Random.Range(0, DaggerfallLootDataTables.randomTreasureIconIndices.Length);
            int iconRecord = DaggerfallLootDataTables.randomTreasureIconIndices[iconIndex];

            CoopWorldState.Instance.CmdRequestDropLoot(itemsJson, dropPosition, iconArchive, iconRecord, area);
        }

        items.Clear();
    }

    // Called by DownedRevivePrompt on another player's client
    public void RequestRevive()
    {
        if (!isDowned)
            return;

        PlayerProxySync mine = CoopSkins.LocalProxy();
        if (mine != null && (mine.IsDowned || mine.IsAwaitingRespawn))
            return;

        // Anyone can revive to 1 HP; medical training revives with more
        PlayerEntity me = GameManager.Instance.PlayerEntity;
        CmdRequestRevive(1 + MedicalHealing(me));
        me.TallySkill(DaggerfallConnect.DFCareer.Skills.Medical, 1);
    }

    [Command(requiresAuthority = false)]
    private void CmdRequestRevive(int health, NetworkConnectionToClient sender = null)
    {
        // Too late once the body is left behind
        if (!isDowned || isAwaitingRespawn)
            return;

        // The reviver can't be down themselves
        PlayerProxySync reviver = sender != null && sender.identity != null ? sender.identity.GetComponent<PlayerProxySync>() : null;
        if (reviver != null && (reviver.isDowned || reviver.isAwaitingRespawn))
            return;
        reviveHealth = Mathf.Max(1, health);
        isDowned = false;

        // Revived: no vote needed
        if (CoopWorldState.Instance != null)
            CoopWorldState.Instance.ServerDeathAverted(netId);
    }

    // ------------------------------------------------------------------
    // Healing (Grab mode on another player) and what the Medical skill is worth
    // ------------------------------------------------------------------

    public const int HealthPerMedicalPoint = 5;

    // Players already treated today: character name -> day
    private static readonly Dictionary<string, int> healedOnDay = new Dictionary<string, int>();

    private static int MedicalHealing(PlayerEntity healer)
    {
        if (healer == null || CoopFamiliar.Active)    // familiars can't heal, whatever their skills
            return 0;
        return Mathf.Max(0, healer.Skills.GetLiveSkillValue(DaggerfallConnect.DFCareer.Skills.Medical)) * HealthPerMedicalPoint;
    }

    // Runs on the healer's own proxy
    private void TryHeal(PlayerProxySync target)
    {
        PlayerEntity me = GameManager.Instance.PlayerEntity;
        int healing = MedicalHealing(me);
        if (healing <= 0)
            return;     // no medical training: Grab does nothing to players

        string who = string.IsNullOrEmpty(target.statusName) ? "them" : target.statusName;

        int today = DaggerfallLoot.CreateStockedDate(DaggerfallUnity.Instance.WorldTime.Now);
        int lastDay;
        if (healedOnDay.TryGetValue(who, out lastDay) && lastDay == today)
        {
            DaggerfallUI.AddHUDText("You have already tended to " + who + " today.");
            return;
        }

        int missing = target.statusMaxHealth - target.statusHealth;
        if (missing <= 0)
        {
            DaggerfallUI.AddHUDText(who + " is not hurt.");
            return;
        }

        int amount = Mathf.Min(healing, missing);
        healedOnDay[who] = today;
        target.CmdRequestHeal(amount, me.Name ?? "");
        me.TallySkill(DaggerfallConnect.DFCareer.Skills.Medical, 1);
        DaggerfallUI.AddHUDText("You healed " + who + " for " + amount + " HP.");
    }

    // Healer -> server, on the TARGET player's proxy
    [Command(requiresAuthority = false)]
    private void CmdRequestHeal(int amount, string healerName)
    {
        if (isDowned || connectionToClient == null)
            return;
        TargetApplyHeal(connectionToClient, Mathf.Clamp(amount, 1, 500), healerName);
    }

    // Server -> healed player, whose own game holds their real health
    [TargetRpc]
    private void TargetApplyHeal(NetworkConnection target, int amount, string healerName)
    {
        PlayerEntity me = GameManager.Instance.PlayerEntity;
        if (me == null || me.CurrentHealth <= 0)
            return;

        int before = me.CurrentHealth;
        me.IncreaseHealth(amount);
        int healed = me.CurrentHealth - before;
        if (healed > 0)
        {
            string who = string.IsNullOrEmpty(healerName) ? "Another player" : healerName;
            DaggerfallUI.AddHUDText(who + " healed you for " + healed + " HP.");
        }
    }
}
