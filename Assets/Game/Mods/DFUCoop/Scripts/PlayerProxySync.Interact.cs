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

// Part of PlayerProxySync: activating another player.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Co-op interact (activating another player; the result depends on the activation mode)
    // ------------------------------------------------------------------

    // Well under the transport's 16KB message limit
    private const int PaperDollChunkSize = 8000;
    private const float InteractBodyRadius = 0.5f;
    private const float InteractBodyHalfHeight = 1f;

    private byte[][] paperDollChunks;
    private int paperDollChunksReceived;

    // Runs on the local player's own proxy
    private void UpdateInteract()
    {
        if (isDowned || !AtHud() || GameManager.IsGamePaused)
            return;
        if (!InputManager.Instance.ActionComplete(InputManager.Actions.ActivateCenterObject))
            return;

        PlayerProxySync target = FindAimedPlayer();
        if (target == null)
            return;

        // Familiars only decide whether to follow another player
        if (CoopFamiliar.Active)
        {
            if (CoopFamiliar.Instance != null)
                CoopFamiliar.Instance.Follow(target, false);
            return;
        }

        switch (GameManager.Instance.PlayerActivate.CurrentMode)
        {
            case PlayerActivateModes.Info:
                DaggerfallUI.AddHUDText(target.DescribeForLook());
                foreach (string line in target.DescribeCondition())
                    DaggerfallUI.AddHUDText(line);
                break;
            case PlayerActivateModes.Grab:
                TryHeal(target);
                break;
            case PlayerActivateModes.Steal:
                // Familiars wear and carry nothing
                if (target.familiarKind != 0)
                {
                    DaggerfallUI.AddHUDText("It has nothing to take.");
                    break;
                }

                // Size up: worn equipment and purse weight
                target.CmdRequestPaperDoll();
                DaggerfallUI.AddHUDText(target.DescribeGold());
                break;
            // Talk does nothing yet
        }
    }

    // What others can tell about this player at a glance. Sent by the owner, like status box data.
    private const byte ConditionDisease = 1;
    private const byte ConditionVampire = 2;
    private const byte ConditionLycanthrope = 4;

    [SyncVar] private bool interactFemale;
    [SyncVar] private byte interactCondition;
    [SyncVar] private int interactGold;

    private string lastInteractSig;

    private void UpdateInteractInfoSync(PlayerEntity pe)
    {
        bool female = pe.Gender == Genders.Female;

        byte condition = 0;
        var effects = GameManager.Instance.PlayerEffectManager;
        if (effects != null)
        {
            if (effects.DiseaseCount > 0) condition |= ConditionDisease;
            if (effects.HasVampirism()) condition |= ConditionVampire;
            if (effects.HasLycanthropy()) condition |= ConditionLycanthrope;
        }

        string sig = female + "|" + condition + "|" + pe.GoldPieces;
        if (sig == lastInteractSig)
            return;
        lastInteractSig = sig;

        CmdUpdateInteractInfo(female, condition, pe.GoldPieces);
    }

    [Command]
    private void CmdUpdateInteractInfo(bool female, byte condition, int gold)
    {
        interactFemale = female;
        interactCondition = condition;
        interactGold = gold;
    }

    private List<string> DescribeCondition()
    {
        var lines = new List<string>();
        const string pronoun = "They";

        if (interactCondition == 0)
        {
            lines.Add(pronoun + " look healthy.");
            return lines;
        }

        lines.Add(pronoun + " seem to have a disease.");
        if ((interactCondition & ConditionVampire) != 0)
            lines.Add("They look ... paler than usual.");
        if ((interactCondition & ConditionLycanthrope) != 0)
            lines.Add("They have a ... wild look in their eye.");
        if ((interactCondition & ConditionDisease) != 0)
            lines.Add("They look ... feverish and unwell.");
        return lines;
    }

    private string DescribeGold()
    {
        if (interactGold <= 0)
            return "Hanging from their hip, you see an empty pouch.";
        if (interactGold == 1)
            return "Hanging from their hip, you see a pouch with a single gold piece.";
        return "Hanging from their hip, you see a pouch of " + interactGold + " gold pieces.";
    }

    // Other player under the crosshair within activation range. Downed players go to DownedRevivePrompt.
    // Maths instead of a raycast, so it doesn't depend on proxy colliders.
    private static PlayerProxySync FindAimedPlayer()
    {
        Camera cam = GameManager.Instance.MainCamera;
        if (cam == null)
            return null;

        Vector3 origin = cam.transform.position;
        Vector3 direction = CoopAim.Forward(cam);

        PlayerProxySync best = null;
        float bestDistance = PlayerActivate.DefaultActivationDistance;

        for (int i = 0; i < remotePlayers.Count; i++)
        {
            PlayerProxySync p = remotePlayers[i];
            if (p == null || p.isLocalPlayer || p.isDowned || p.isAwaitingRespawn)
                continue;

            // Closest point on the view ray to the other player's body centre
            Vector3 center = p.transform.position;
            float along = Vector3.Dot(center - origin, direction);
            if (along < 0f || along > bestDistance)
                continue;

            Vector3 offset = origin + direction * along - center;
            if (Mathf.Abs(offset.y) > InteractBodyHalfHeight * CoopSkins.SizeFactor(p.skinSize) || new Vector2(offset.x, offset.z).magnitude > InteractBodyRadius)
                continue;

            best = p;
            bestDistance = along;
        }

        return best;
    }

    // Familiar: player it follows (0 = none), so that player can be told it's theirs
    [SyncVar] private uint familiarFollows;
    private uint sentFamiliarFollows;

    public void ReportFollowing(uint playerNetId)
    {
        if (!isLocalPlayer || playerNetId == sentFamiliarFollows)
            return;
        sentFamiliarFollows = playerNetId;
        CmdSetFamiliarFollows(playerNetId);
    }

    [Command]
    private void CmdSetFamiliarFollows(uint playerNetId)
    {
        familiarFollows = playerNetId;
    }

    // "Aadan the level 3 Wood Elf Rogue", for the join message
    private string DescribeForRoster()
    {
        string name = string.IsNullOrEmpty(statusName) ? "an unnamed adventurer" : statusName;
        string description = (statusRace + " " + statusClass).Trim();
        if (description.Length == 0)
            return name;
        return name + " the level " + Mathf.Max(1, statusLevel) + " " + description;
    }

    // Shown once in a session: connection target and who else is here.
    // Short delay so the other players' details have arrived.
    private System.Collections.IEnumerator AnnounceSession()
    {
        yield return new WaitForSecondsRealtime(2f);
        if (this == null || !isLocalPlayer || !NetworkClient.isConnected)
            yield break;

        string where = NetworkServer.active
            ? "You are hosting a server at " + CoopLobby.LocalAddress() + "."
            : "You have joined server " + NetworkManager.singleton.networkAddress + ".";

        List<string> others = new List<string>();
        for (int i = 0; i < remotePlayers.Count; i++)
        {
            PlayerProxySync p = remotePlayers[i];
            if (p != null && !p.isLocalPlayer)
                others.Add(p.DescribeForRoster());
        }

        string company;
        if (others.Count == 0)
            company = "Nobody else is here yet.";
        else
            company = "You are accompanied on your adventures by " + string.Join(", ", others.ToArray()) + ".";

        DaggerfallUI.MessageBox(where + " " + company, true);
    }

    private string DescribeForLook()
    {
        // Familiar = a creature, not "a Breton Imp named Imp"
        if (familiarKind != 0)
        {
            CoopFamiliar.Breed breed = CoopFamiliar.Get(familiarKind);
            string creature = breed != null ? breed.Name.ToLower() : "familiar";
            uint me = NetworkClient.localPlayer != null ? NetworkClient.localPlayer.netId : 0;
            if (me != 0 && familiarFollows == me)
                return "You see your " + creature + ".";
            return "You see " + ("aeiou".IndexOf(creature[0]) >= 0 ? "an" : "a") + " " + creature + ".";
        }

        string description = (statusRace + " " + statusClass).Trim();
        if (description.Length == 0)
            return string.IsNullOrEmpty(statusName) ? "You see another adventurer." : "You see " + statusName + ".";

        string article = "AEIOUaeiou".IndexOf(description[0]) >= 0 ? "an" : "a";
        if (string.IsNullOrEmpty(statusName))
            return "You see " + article + " " + description + ".";
        return "You see " + article + " " + description + " named " + statusName + ".";
    }

    // Viewer -> server, on the TARGET player's proxy
    [Command(requiresAuthority = false)]
    private void CmdRequestPaperDoll(NetworkConnectionToClient sender = null)
    {
        if (sender == null || sender.identity == null || connectionToClient == null || sender == connectionToClient)
            return;
        TargetRenderPaperDoll(connectionToClient, sender.identity.netId);
    }

    // Server -> target's own game (the only place their equipment exists)
    [TargetRpc]
    private void TargetRenderPaperDoll(NetworkConnection target, uint viewerNetId)
    {
        byte[] png = PlayerPaperDollWindow.RenderLocalPng();
        string background = PlayerPaperDollWindow.LocalBackgroundName() ?? "";

        int count = Mathf.Max(1, (png.Length + PaperDollChunkSize - 1) / PaperDollChunkSize);
        for (int i = 0; i < count; i++)
        {
            int start = i * PaperDollChunkSize;
            byte[] chunk = new byte[Mathf.Min(PaperDollChunkSize, png.Length - start)];
            Buffer.BlockCopy(png, start, chunk, 0, chunk.Length);
            CmdPaperDollChunk(viewerNetId, i, count, background, chunk);
        }
    }

    [Command]
    private void CmdPaperDollChunk(uint viewerNetId, int index, int count, string background, byte[] data)
    {
        NetworkIdentity viewer;
        if (!NetworkIdentity.spawned.TryGetValue(viewerNetId, out viewer) || viewer.connectionToClient == null)
            return;
        TargetPaperDollChunk(viewer.connectionToClient, index, count, background, data);
    }

    // Server -> viewer, on the viewer's copy of the target's proxy.
    [TargetRpc]
    private void TargetPaperDollChunk(NetworkConnection target, int index, int count, string background, byte[] data)
    {
        if (count < 1 || count > 64 || index < 0 || index >= count || data == null)
            return;

        if (index == 0 || paperDollChunks == null || paperDollChunks.Length != count)
        {
            paperDollChunks = new byte[count][];
            paperDollChunksReceived = 0;
        }

        if (paperDollChunks[index] == null)
            paperDollChunksReceived++;
        paperDollChunks[index] = data;

        if (paperDollChunksReceived < count)
            return;

        int total = 0;
        for (int i = 0; i < count; i++)
            total += paperDollChunks[i].Length;

        byte[] png = new byte[total];
        int offset = 0;
        for (int i = 0; i < count; i++)
        {
            Buffer.BlockCopy(paperDollChunks[i], 0, png, offset, paperDollChunks[i].Length);
            offset += paperDollChunks[i].Length;
        }
        paperDollChunks = null;

        // Player may have opened something else while the image was in transit
        if (!AtHud())
            return;

        DaggerfallUI.UIManager.PushWindow(new PlayerPaperDollWindow(DaggerfallUI.UIManager, statusName, background, png));
    }
}
