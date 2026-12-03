using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallConnect.Arena2;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.Utility;
using UnityEngine.Rendering.PostProcessing;
using CoopMod;

// Part of PlayerProxySync: which part of the world a player is in.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Whereabouts: this player's area and, when a familiar asks, exact position
    // (see CoopFamiliar)
    // ------------------------------------------------------------------

    // CoopEnemySync.ComputeAreaKey() in this player's game. Empty while not in the world.
    [SyncVar] private string whereKey = "";

    public string WhereKey => whereKey ?? "";
    public string StatusName => statusName ?? "";
    public string StatusLocation => statusLocation ?? "";

    // Every player proxy in this game, own included. (A List, not IList: foreach over the interface boxes an
    // enumerator every time, and this is walked every frame by several systems.)
    public static List<PlayerProxySync> AllPlayers => remotePlayers;

    private string sentWhereKey = "";
    private float nextWhereCheck;

    // This player's outdoor frame: map pixel x, world height compensation, map pixel y. Positions are
    // relative to it; only logged so far (see LogIfSunk)
    [SyncVar] private Vector3 worldFrame;

    private Vector3 sentWorldFrame;

    private static Vector3 LocalWorldFrame()
    {
        GameManager game = GameManager.Instance;
        DFPosition pixel = game.PlayerGPS.CurrentMapPixel;
        return new Vector3(pixel.X, game.StreamingWorld.WorldCompensation.y, pixel.Y);
    }

    private void UpdateWhereabouts()
    {
        LogIfSunk();

        if (Time.unscaledTime < nextWhereCheck)
            return;
        nextWhereCheck = Time.unscaledTime + 0.5f;

        if (GameManager.HasInstance && GameManager.Instance.PlayerGPS != null && GameManager.Instance.StreamingWorld != null)
        {
            Vector3 frame = LocalWorldFrame();
            if ((frame - sentWorldFrame).sqrMagnitude > 0.01f)
            {
                sentWorldFrame = frame;
                CmdSetWorldFrame(frame);
            }
        }

        string key = CoopEnemySync.ComputeAreaKey();
        if (key == sentWhereKey)
            return;

        sentWhereKey = key;
        CmdSetWhereKey(key);
    }

    [Command]
    private void CmdSetWhereKey(string key)
    {
        whereKey = key ?? "";
    }

    [Command]
    private void CmdSetWorldFrame(Vector3 frame)
    {
        worldFrame = frame;
    }

    // Seen once: another player drawn under the ground outdoors, cause unknown. From the local player's
    // update, write down both games' numbers when it happens.
    private float nextSunkLook;

    private void LogIfSunk()
    {
        if (Time.unscaledTime < nextSunkLook)
            return;
        nextSunkLook = Time.unscaledTime + 2f;

        if (!GameManager.HasInstance || GameManager.IsGamePaused || CoopSpawnRedirect.InPurgatory
            || GameManager.Instance.PlayerEnterExit == null || GameManager.Instance.PlayerEnterExit.IsPlayerInside)
            return;
        string here = CoopEnemySync.ComputeAreaKey();

        foreach (PlayerProxySync other in remotePlayers)
        {
            if (other == null || other.isLocalPlayer || other.isDowned || other.isAwaitingRespawn || other.familiarKind != 0
                || !other.WhereKey.StartsWith("X:") || !CoopEnemySync.SameArea(other.WhereKey, here))
                continue;
            Vector3 spot = other.transform.position;
            if ((spot - transform.position).sqrMagnitude > 60f * 60f)
                continue;

            float feet = spot.y - other.bodyHeight * 0.5f;
            foreach (RaycastHit hit in Physics.RaycastAll(spot + Vector3.up * 30f, Vector3.down, 60f, CoopGroundGuard.SolidMask, QueryTriggerInteraction.Ignore))
            {
                if (!(hit.collider is TerrainCollider) || hit.point.y - feet < 0.6f)
                    continue;
                Vector3 mine = LocalWorldFrame();
                Debug.Log($"[CoopSunk] {other.StatusName} is {hit.point.y - feet:0.00} m under the ground here. Theirs: at {spot}, "
                    + $"area {other.WhereKey}, frame {other.worldFrame}, body {other.bodyHeight:0.00}, size {other.skinSize}, "
                    + $"sprite lift {(other.skinRoot != null ? other.skinRoot.localPosition.y : 0f):0.00}. "
                    + $"Mine: at {transform.position}, area {here}, frame {mine}, body {bodyHeight:0.00}.");
                nextSunkLook = Time.unscaledTime + 10f;
                break;
            }
        }
    }

    // Asker -> server, on the proxy of the player asked about
    [Command(requiresAuthority = false)]
    public void CmdAskWhereabouts(uint askerNetId)
    {
        if (connectionToClient != null)
            TargetAskWhereabouts(connectionToClient, askerNetId);
    }

    // Server -> that player's own game (only it knows which door they used)
    [TargetRpc]
    private void TargetAskWhereabouts(NetworkConnection target, uint askerNetId)
    {
        string key = CoopEnemySync.ComputeAreaKey();
        byte[] data = new byte[0];

        if (key != "")
        {
            try
            {
                // Exactly what a save game records about player position
                PlayerPositionData_v1 position = CoopFamiliar.DescribePosition();
                data = CoopQuestSync.Compress(SaveLoadManager.Serialize(typeof(PlayerPositionData_v1), position, false));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PlayerProxySync] Could not describe this player's position: " + e.Message);
                data = new byte[0];
            }
        }

        CmdAnswerWhereabouts(askerNetId, key, data);
    }

    [Command]
    private void CmdAnswerWhereabouts(uint askerNetId, string key, byte[] data)
    {
        RpcWhereabouts(askerNetId, key, data);
    }

    // Server -> everyone; only the asker's game acts on it
    [ClientRpc]
    private void RpcWhereabouts(uint askerNetId, string key, byte[] data)
    {
        if (NetworkClient.localPlayer == null || NetworkClient.localPlayer.netId != askerNetId)
            return;

        if (CoopFamiliar.Instance != null)
            CoopFamiliar.Instance.OnWhereabouts(this, key, data);
    }
}
