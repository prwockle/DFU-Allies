using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Serialization;

namespace CoopMod
{
    // FOLLOW THE LEADER: GLUED (CO-OP RULES). Other players stick to the host like a familiar to its player:
    // whenever the host is somewhere else (door, dungeon, travel), they're pulled to the host the way
    // Teleport To Ally works (see CoopTeleport). World only: in Purgatory everyone still picks their own
    // start (or goes with others from the bonfire).
    public static class CoopGlue
    {
        const float checkSeconds = 1f;
        const float patienceSeconds = 8f;      // wait after asking before asking again

        static float nextCheck;
        static float askedAt = -100f;

        // Every frame (from CoopMods.LateTick)
        public static void Tick()
        {
            if (Time.unscaledTime < nextCheck)
                return;
            nextCheck = Time.unscaledTime + checkSeconds;

            if (!CoopRules.InSession || CoopRules.Follow != CoopRules.FollowGlued || NetworkServer.active)
                return;
            if (CoopFamiliar.Active || CoopSpawnRedirect.InPurgatory || Time.unscaledTime < askedAt + patienceSeconds)
                return;
            if (!GameManager.HasInstance || GameManager.Instance.PlayerEnterExit.IsRespawning
                || (SaveLoadManager.HasInstance && SaveLoadManager.Instance.LoadInProgress))
                return;

            PlayerProxySync me = CoopSkins.LocalProxy();
            if (me == null || me.IsDowned || me.IsAwaitingRespawn)
                return;

            Transform found = PlayerProxySync.TransformOf(CoopRules.LeaderNetId);
            PlayerProxySync leader = found != null ? found.GetComponent<PlayerProxySync>() : null;
            if (leader == null || leader.isLocalPlayer || leader.IsAwaitingRespawn)
                return;

            // Empty place = between places or in Purgatory: wait for them to arrive
            string mine = CoopEnemySync.ComputeAreaKey();
            string theirs = leader.WhereKey;
            if (mine.Length == 0 || theirs.Length == 0 || CoopEnemySync.SameArea(mine, theirs))
                return;

            askedAt = Time.unscaledTime;
            me.AskPositionFor(leader);
        }
    }
}
