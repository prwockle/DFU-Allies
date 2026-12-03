using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Formulas;
using DaggerfallWorkshop.Game.MagicAndEffects;

namespace CoopMod
{
    // Difficulty dials (CO-OP RULES in the pause menu). More players = easier fights, and gold is plentiful;
    // these restore challenge without bullet-sponge enemies (no health changes):
    //   - Damage dealt: all player damage to enemies, weapon and spell
    //   - Damage taken: all player health loss - blows, spells, falls, traps
    //   - Gold found: loot and corpse gold, quest rewards, pickpocketing, shop sell prices (bank gold and
    //     re-picked own gold untouched)
    // Party rules:
    //   - Follow the leader (host): NO = everyone answers travel/rest prompts; YES = others auto-accept the
    //     host's prompts; GLUED = YES, plus others get pulled after the host anywhere, like a familiar
    //   - Permadeath: YES = unrevived downed player dies (original behaviour); NO = downed waits indefinitely;
    //     RESPAWN = drop everything where they fell and wake outside, weakened (see PlayerProxySync.Downed)
    // In a session the host's choice applies to every game. Alone, the player chooses. Saved for next time.
    public partial class CoopWorldState
    {
        [SyncVar] float rulesDamageDealt = 1f;
        [SyncVar] float rulesDamageTaken = 1f;
        [SyncVar] float rulesGold = 1f;
        [SyncVar] byte rulesFollow = CoopRules.FollowNo;
        [SyncVar] byte rulesPermadeath = CoopRules.PermadeathYes;
        [SyncVar] uint leaderNetId;     // host's own player
        bool rulesLoaded;

        public float DamageDealtScale => rulesDamageDealt;
        public float DamageTakenScale => rulesDamageTaken;
        public float GoldScale => rulesGold;
        public byte FollowRule => rulesFollow;
        public byte PermadeathRule => rulesPermadeath;
        public uint LeaderNetId => leaderNetId;

        // Host's game: load saved choice once; record the host's player
        void UpdateRules()
        {
            if (!isServer)
                return;
            if (leaderNetId == 0 && NetworkServer.localConnection != null && NetworkServer.localConnection.identity != null)
                leaderNetId = NetworkServer.localConnection.identity.netId;

            if (rulesLoaded)
                return;
            rulesLoaded = true;
            rulesDamageDealt = CoopRules.SavedDealt;
            rulesDamageTaken = CoopRules.SavedTaken;
            rulesGold = CoopRules.SavedGold;
            rulesFollow = CoopRules.SavedFollow;
            rulesPermadeath = CoopRules.SavedPermadeath;
        }

        // Host's game only
        public void HostSetRules(float dealt, float taken, float gold, byte follow, byte permadeath)
        {
            if (!isServer)
                return;
            rulesDamageDealt = CoopRules.Clamp(dealt);
            rulesDamageTaken = CoopRules.Clamp(taken);
            rulesGold = CoopRules.Clamp(gold);
            rulesFollow = follow;
            rulesPermadeath = permadeath;
            CoopRules.Save(rulesDamageDealt, rulesDamageTaken, rulesGold, rulesFollow, rulesPermadeath);
        }
    }

    public static class CoopRules
    {
        public const float Min = 0.25f;
        public const float Max = 4f;
        public const float Step = 0.25f;

        const string PrefDealt = "CoopRules_DamageDealt";
        const string PrefTaken = "CoopRules_DamageTaken";
        const string PrefGold = "CoopRules_GoldFound";
        const string PrefFollow = "CoopRules_FollowTheLeader";
        const string PrefPermadeath = "CoopRules_Permadeath";

        public const byte FollowNo = 0, FollowYes = 1, FollowGlued = 2;
        public const byte PermadeathYes = 0, PermadeathNo = 1, PermadeathRespawn = 2;
        public static readonly string[] FollowNames = { "NO", "YES", "GLUED" };
        public static readonly string[] PermadeathNames = { "YES", "NO", "RESPAWN" };

        static bool loaded;
        static float savedDealt = 1f, savedTaken = 1f, savedGold = 1f;
        static byte savedFollow = FollowNo, savedPermadeath = PermadeathYes;

        [RuntimeInitializeOnLoadMethod]
        static void Install()
        {
            FormulaHelper.CoopScaleAttackDamage = ScaleAttackDamage;
            DaggerfallEntity.CoopScaleHealthLoss = ScaleHealthLoss;
            DaggerfallEntityBehaviour.CoopScaleSpellDamage = ScaleSpellDamage;
            FormulaHelper.CoopScaleGold = amount => Scale(amount, Gold);
            EnemySenses.CoopOnPacified = OnPacified;
        }

        // ---- the values in force ----

        public static bool InSession
        {
            get { return CoopWorldState.Instance != null && NetworkClient.isConnected; }
        }

        public static float Dealt
        {
            get { return InSession ? CoopWorldState.Instance.DamageDealtScale : SavedDealt; }
        }

        public static float Taken
        {
            get { return InSession ? CoopWorldState.Instance.DamageTakenScale : SavedTaken; }
        }

        public static float Gold
        {
            get { return InSession ? CoopWorldState.Instance.GoldScale : SavedGold; }
        }

        public static byte Follow
        {
            get { return InSession ? CoopWorldState.Instance.FollowRule : SavedFollow; }
        }

        public static byte Permadeath
        {
            get { return InSession ? CoopWorldState.Instance.PermadeathRule : SavedPermadeath; }
        }

        // Host's player, followed by the others (0 = no session, or not known yet)
        public static uint LeaderNetId
        {
            get { return InSession ? CoopWorldState.Instance.LeaderNetId : 0; }
        }

        // ---- this computer's own choice (the host's in a session, the player's alone) ----

        public static float SavedDealt { get { Load(); return savedDealt; } }
        public static float SavedTaken { get { Load(); return savedTaken; } }
        public static float SavedGold { get { Load(); return savedGold; } }
        public static byte SavedFollow { get { Load(); return savedFollow; } }
        public static byte SavedPermadeath { get { Load(); return savedPermadeath; } }

        static void Load()
        {
            if (loaded)
                return;
            loaded = true;
            savedDealt = Clamp(PlayerPrefs.GetFloat(PrefDealt, 1f));
            savedTaken = Clamp(PlayerPrefs.GetFloat(PrefTaken, 1f));
            savedGold = Clamp(PlayerPrefs.GetFloat(PrefGold, 1f));
            savedFollow = (byte)Mathf.Clamp(PlayerPrefs.GetInt(PrefFollow, FollowNo), 0, FollowNames.Length - 1);
            savedPermadeath = (byte)Mathf.Clamp(PlayerPrefs.GetInt(PrefPermadeath, PermadeathYes), 0, PermadeathNames.Length - 1);
        }

        public static void Save(float dealt, float taken, float gold, byte follow, byte permadeath)
        {
            loaded = true;
            savedDealt = Clamp(dealt);
            savedTaken = Clamp(taken);
            savedGold = Clamp(gold);
            savedFollow = follow;
            savedPermadeath = permadeath;
            PlayerPrefs.SetFloat(PrefDealt, savedDealt);
            PlayerPrefs.SetFloat(PrefTaken, savedTaken);
            PlayerPrefs.SetFloat(PrefGold, savedGold);
            PlayerPrefs.SetInt(PrefFollow, savedFollow);
            PlayerPrefs.SetInt(PrefPermadeath, savedPermadeath);
            PlayerPrefs.Save();
        }

        public static float Clamp(float value)
        {
            return Mathf.Clamp(value, Min, Max);
        }

        static int Scale(int amount, float scale)
        {
            if (amount <= 0 || Mathf.Approximately(scale, 1f))
                return amount;
            return Mathf.Max(1, Mathf.RoundToInt(amount * scale));
        }

        // ---- damage ----

        // Weapon blow (or arrow). Player's blows are computed in their own game; blows on the player go
        // through ScaleHealthLoss, so nothing is scaled twice.
        static int ScaleAttackDamage(DaggerfallEntity attacker, DaggerfallEntity target, int damage)
        {
            if (attacker is PlayerEntity && !(target is PlayerEntity))
                return Scale(damage, Dealt);
            return damage;
        }

        // Every player health loss, any cause
        static int ScaleHealthLoss(DaggerfallEntity entity, int amount)
        {
            return entity is PlayerEntity ? Scale(amount, Taken) : amount;
        }

        // Player spell hurting someone else
        static int ScaleSpellDamage(IEntityEffect effect, DaggerfallEntityBehaviour target, int amount)
        {
            if (effect == null || target == null || effect.Caster == null)
                return amount;
            if (effect.Caster.EntityType == EntityTypes.Player && target.EntityType != EntityTypes.Player)
                return Scale(amount, Dealt);
            return amount;
        }

        // ---- a word about an enemy talked down ----

        // Player calmed an enemy with a language. Enemies only fight the player whose game runs them, and the
        // calm already reached that game (see CoopEnemy). This just tells the others so nobody breaks the truce.
        static void OnPacified(string enemyName)
        {
            if (!InSession)
                return;
            PlayerProxySync me = CoopSkins.LocalProxy();
            if (me != null)
                me.TellPacified(enemyName);
        }
    }
}
