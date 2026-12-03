using System;
using System.Collections.Generic;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.Serialization;

namespace CoopMod
{
    // Part of CoopFamiliar: Ancestor possession.
    //
    // Ancestor targets any fighting creature (rat, archer, giant...) with the activate click (hands play a
    // spell gesture while a valid target is in reach). Possessing removes the creature for every player and
    // the Ancestor becomes it: level, health, armour, attributes, skills, height, speed, spells.
    // Creatures fight as in the wild; human enemies use what they carried: right-hand weapon, bow (+arrows)
    // in the left, nothing else - no pack, no sheet.
    //
    // Hold activate to leave: creature returns in place with its remaining health, Ancestor floats beside
    // it. Body killed: normal creature death and loot, Ancestor floats free. 30 s cooldown before the next
    // possession (constant swapping is heavy on the engine).
    // Quest-placed creatures and ones that can't walk and fight are excluded.
    //
    // Same-team creatures (DFU teams, as in enemy infighting) ignore a possessed body until it attacks them.
    public partial class CoopFamiliar
    {
        public const byte KindPossessed = 9;

        const float possessReach = 3.5f;
        const float leaveHoldSeconds = 2f;
        const int arrowsIfNone = 20;
        const float possessCooldown = 30f;      // cooldown from leaving (or body death) to next possession

        float possessReadyAt;
        float nextCooldownNotice;

        // Held body: what to restore to the world on leave or death
        class Body
        {
            public string Name;
            public MobileTypes Type;
            public MobileGender Gender;
            public MobileEnemy Mobile;
            public ItemData_v1[] Items;
            public MobileTeams Team;
        }

        // Ancestor self, to restore
        class Self
        {
            public Breed Breed;
            public DFCareer Career;
            public int[] Stats;
            public short[] Skills;
        }

        Body body;
        Self self;
        float leaveHeldSince = -1f;
        bool attackHeldAtStart;
        float nextAllianceCheck;
        readonly List<EnemyMotor> befriended = new List<EnemyMotor>();
        readonly HashSet<EnemyMotor> provoked = new HashSet<EnemyMotor>();

        // Body native to the dungeon it was taken in that can open doors holds the dungeon's keys: locked
        // doors open (see PlayerActivate.CoopHasKeys). Animals don't.
        [RuntimeInitializeOnLoadMethod]
        static void HookDoors()
        {
            PlayerActivate.CoopHasKeys = door => Possessing && Instance.body.Mobile.CanOpenDoors
                && GameManager.HasInstance && GameManager.Instance.PlayerEnterExit.IsPlayerInsideDungeon;
        }

        // Currently possessing
        public static bool Possessing
        {
            get { return Active && Instance != null && Instance.body != null; }
        }

        // No hands for weapons (all familiars, except in a human body)
        public static bool HandsTied
        {
            get { return Active && !Current.Hands; }
        }

        // Possessed height as a fraction of a person's (0 = no override)
        public static float BodyHeightScale { get; private set; }

        // Shown while a possessable target is in reach: spell gesture hands
        public static bool ShowsHands { get; private set; }

        // Every frame, from Update. true = this player just became something else.
        //
        // Possession uses the activate click (left click), leaving attack free while in a body: click a target
        // to possess; hold in a body to leave.
        bool UpdatePossession(Breed breed)
        {
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            bool free = AtHud() && !GameManager.IsGamePaused;
            InputManager input = InputManager.Instance;

            if (body == null)
            {
                bool ghost = breed.Spirit;
                DaggerfallEnemy target = ghost && free ? FindTarget() : null;
                bool ready = target != null && Time.unscaledTime >= possessReadyAt;

                // Target ready: loop the casting gesture
                ShowsHands = ready;
                if (ready && GameManager.Instance.PlayerSpellCasting != null && !GameManager.Instance.PlayerSpellCasting.IsPlayingAnim)
                    GameManager.Instance.PlayerSpellCasting.CoopPlayGesture(ElementTypes.Magic);

                if (ghost && free && input.ActionStarted(InputManager.Actions.ActivateCenterObject))
                {
                    if (target != null && Time.unscaledTime < possessReadyAt)
                        CooldownNotice();
                    else if (target != null)
                        return TryPossess(target);
                }
                return false;
            }
            ShowsHands = false;

            // Body died: it falls, Ancestor drifts out
            if (me.CurrentHealth <= 0)
            {
                BodyDied();
                return true;
            }

            // Hold activate to leave. (The possessing click doesn't count.)
            if (input.HasAction(InputManager.Actions.ActivateCenterObject) && free)
            {
                if (leaveHeldSince < 0f && !attackHeldAtStart)
                    leaveHeldSince = Time.unscaledTime;
                else if (leaveHeldSince >= 0f && Time.unscaledTime - leaveHeldSince >= leaveHoldSeconds)
                {
                    leaveHeldSince = -1f;
                    LeaveBody();
                    return true;
                }
            }
            else
            {
                leaveHeldSince = -1f;
                attackHeldAtStart = false;
            }

            if (Time.unscaledTime >= nextAllianceCheck)
            {
                nextAllianceCheck = Time.unscaledTime + 1f;
                KeepAlliances();
            }
            return false;
        }

        void CooldownNotice()
        {
            if (Time.unscaledTime < nextCooldownNotice)
                return;
            nextCooldownNotice = Time.unscaledTime + 2f;
            int left = Mathf.CeilToInt(possessReadyAt - Time.unscaledTime);
            DaggerfallUI.AddHUDText("You must gather yourself before taking another body (" + left + "s).");
        }

        // ---- taking a body ----

        // Living, possessable enemy under the crosshair, in reach
        static DaggerfallEnemy FindTarget()
        {
            Camera cam = GameManager.Instance.MainCamera;
            if (cam == null)
                return null;

            DaggerfallEnemy target = null;
            float nearest = float.MaxValue;
            foreach (RaycastHit hit in Physics.RaycastAll(cam.transform.position, CoopAim.Forward(cam), possessReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                DaggerfallEnemy enemy = hit.transform.GetComponentInParent<DaggerfallEnemy>();
                if (enemy != null && hit.distance < nearest)
                {
                    target = enemy;
                    nearest = hit.distance;
                }
            }
            if (target == null || target.MobileUnit == null)
                return null;

            DaggerfallEntityBehaviour behaviour = target.GetComponent<DaggerfallEntityBehaviour>();
            EnemyEntity entity = behaviour != null ? behaviour.Entity as EnemyEntity : null;
            if (entity == null || entity.CurrentHealth <= 0)
                return null;
            if (target.GetComponent<QuestResourceBehaviour>() != null || !CanBeTaken(target.MobileUnit.Enemy))
                return null;
            return target;
        }

        bool TryPossess(DaggerfallEnemy target)
        {
            DaggerfallEntityBehaviour behaviour = target.GetComponent<DaggerfallEntityBehaviour>();
            EnemyEntity entity = behaviour != null ? behaviour.Entity as EnemyEntity : null;
            if (entity == null)
                return false;
            string name = TextManager.Instance.GetLocalizedEnemyName(target.MobileUnit.Enemy.ID);
            TakeBody(target, behaviour, entity, name);
            return true;
        }

        // Walks (or flies) and fights
        static bool CanBeTaken(MobileEnemy mobile)
        {
            if (mobile.Behaviour == MobileBehaviour.Aquatic)
                return false;
            bool strikes = mobile.PrimaryAttackAnimFrames != null && mobile.PrimaryAttackAnimFrames.Length > 0;
            return strikes || mobile.HasRangedAttack1 || mobile.CastsMagic;
        }

        void TakeBody(DaggerfallEnemy enemy, DaggerfallEntityBehaviour behaviour, EnemyEntity entity, string name)
        {
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            MobileEnemy mobile = enemy.MobileUnit.Enemy;
            bool human = behaviour.EntityType == EntityTypes.EnemyClass;
            bool flies = mobile.Behaviour == MobileBehaviour.Flying || mobile.Behaviour == MobileBehaviour.Spectral;
            CharacterController theirs = enemy.GetComponent<CharacterController>();
            float height = theirs != null ? theirs.height : PlayerHeightChanger.controllerStandingHeight;
            Vector3 middle = theirs != null ? enemy.transform.position + theirs.center : enemy.transform.position;
            Vector3 drawn = enemy.MobileUnit != null ? enemy.MobileUnit.transform.lossyScale : Vector3.zero;

            // Creature snapshot, to restore later
            body = new Body
            {
                Name = name,
                Type = (MobileTypes)mobile.ID,
                Gender = mobile.Gender,
                Mobile = mobile,
                Items = entity.Items.SerializeItems(),
                Team = entity.Team,
            };

            // Player snapshot, to restore later
            self = new Self
            {
                Breed = Current,
                Career = me.Career,
                Stats = new int[DaggerfallStats.Count],
                Skills = new short[DaggerfallSkills.Count],
            };
            for (int i = 0; i < DaggerfallStats.Count; i++)
                self.Stats[i] = me.Stats.GetPermanentStatValue(i);
            for (int i = 0; i < DaggerfallSkills.Count; i++)
                self.Skills[i] = me.Skills.GetPermanentSkillValue(i);

            // Become it: its career (no forbidden gear, so it can carry anything), attributes, skills
            DFCareer career = (DFCareer)typeof(object).GetMethod("MemberwiseClone",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(entity.Career ?? me.Career, null);
            career.ForbiddenArmors = 0;
            career.ForbiddenShields = 0;
            career.ForbiddenMaterials = 0;
            career.ForbiddenProficiencies = 0;
            me.Career = career;
            for (int i = 0; i < DaggerfallStats.Count; i++)
                me.Stats.SetPermanentStatValue(i, entity.Stats.GetLiveStatValue(i));
            for (int i = 0; i < DaggerfallSkills.Count; i++)
                me.Skills.SetPermanentSkillValue(i, entity.Skills.GetLiveSkillValue(i));

            // Its spells, plus the spellbook to cast them
            ClearSpellsAndItems(me);
            EffectBundleSettings[] spells = entity.GetSpells();
            foreach (EffectBundleSettings spell in spells)
                me.AddSpell(spell);
            if (spells.Length > 0)
                me.Items.AddItem(ItemBuilder.CreateItem(ItemGroups.MiscItems, (int)MiscItems.Spellbook));

            // Human weapons: in hand as it held them, bow in the other
            if (human)
                ArmLikeIt(me, entity);

            Breed taken = new Breed
            {
                Kind = KindPossessed,
                Name = name,
                Creature = (MobileTypes)mobile.ID,
                Attacks = !human,
                Hands = human,
                Spells = spells.Length > 0 ? new byte[0] : null,
                Walks = !flies,
                Size = CoopSkins.SizeMedium,
                Tints = CoopSkinTint.NoTints(),
                Traits = new string[0],
                LevelOverride = entity.Level,
                HealthOverride = entity.MaxHealth,
                MagickaOverride = entity.MaxMagicka,
                MinDamageOverride = mobile.MinDamage,
                MaxDamageOverride = mobile.MaxDamage,
                MinMetalOverride = (int)entity.MinMetalToHit,
                ArmorOverride = (sbyte[])entity.ArmorValues.Clone(),
                FlySpeed = flies ? (entity.Stats.LiveSpeed + PlayerSpeedChanger.dfWalkBase) * MeshReader.GlobalScale : 0f,
                SkinKeyOverride = SkinKeyFor(mobile, human),
            };

            // Leave spirit form, enter the body
            int health = entity.CurrentHealth, magicka = entity.CurrentMagicka;
            Current = taken;
            SetSpirit(false);
            Shape(false);
            me.CurrentHealth = Mathf.Clamp(health, 1, me.MaxHealth);
            me.CurrentMagicka = Mathf.Clamp(magicka, 0, me.MaxMagicka);

            BodyHeightScale = height / PlayerHeightChanger.controllerStandingHeight;
            SetHeight(BodyHeightScale);
            LevitateMotor levitate = Levitation();
            if (levitate != null)
            {
                levitate.IsLevitating = flies;
                if (flies)
                    levitate.LevitateMoveSpeed = taken.FlySpeed;
            }

            // Its spot, facing the player's direction
            CoopSpawnRedirect.MovePlayerTo(middle, GameManager.Instance.PlayerObject.transform.rotation);

            // Remove it for everyone
            CoopEnemy shared = enemy.GetComponent<CoopEnemy>();
            if (shared != null && CoopEnemySync.Instance != null)
                CoopEnemySync.Instance.Possessed(shared);
            enemy.gameObject.SetActive(false);
            Destroy(enemy.gameObject);

            // Spell cast sound on entering
            EntityEffectManager effects = GameManager.Instance.PlayerEffectManager;
            if (effects != null)
                effects.PlayCastSound(GameManager.Instance.PlayerEntityBehaviour, effects.GetCastSoundID(ElementTypes.Magic));
            ShowsHands = false;

            leaveHeldSince = -1f;
            attackHeldAtStart = true;
            befriended.Clear();
            provoked.Clear();
            nextAllianceCheck = 0f;
            WearSkin(taken);

            // The creature's idle cry just after the cast sound, and a line on screen
            StartCoroutine(BodyCry(mobile.BarkSound));
            DaggerfallUI.SetMidScreenText("You have possessed " + WithArticle(name) + ".", 2.5f);
            if (!leaveHintShown)
            {
                leaveHintShown = true;
                DaggerfallUI.AddHUDText("Hold the activate click to leave the body.", 5f);
            }
            Debug.Log("[CoopFamiliar] Possessed a " + name + " (level " + entity.Level + ", " + entity.CurrentHealth + "/" + entity.MaxHealth + "). Its sprite was drawn "
                + drawn.x.ToString("0.00") + " x " + drawn.y.ToString("0.00") + " m, body " + height.ToString("0.00") + " m tall.");
        }

        // How other games draw it: humans by look and sex, creatures by kind
        static int SkinKeyFor(MobileEnemy mobile, bool human)
        {
            if (!human)
                return mobile.ID * 4;
            int sex = mobile.Gender == MobileGender.Female ? 2 : 1;
            int key = mobile.ID * 4 + sex;
            return CoopSkins.Get(key) != null ? key : mobile.ID * 4;
        }

        // Its right-hand weapon (or natural attack), and left-hand bow with arrows - copies, returned with the body
        static void ArmLikeIt(PlayerEntity me, EnemyEntity entity)
        {
            DaggerfallUnityItem melee = null, bow = null, arrows = null;
            DaggerfallUnityItem right = entity.ItemEquipTable.GetItem(EquipSlots.RightHand);
            DaggerfallUnityItem left = entity.ItemEquipTable.GetItem(EquipSlots.LeftHand);
            foreach (DaggerfallUnityItem held in new[] { right, left })
            {
                if (held == null || held.ItemGroup != ItemGroups.Weapons)
                    continue;
                if (IsBow(held))
                    bow = bow ?? held;
                else
                    melee = melee ?? held;
            }
            for (int i = 0; i < entity.Items.Count; i++)
            {
                DaggerfallUnityItem item = entity.Items.GetItem(i);
                if (item == null || item.ItemGroup != ItemGroups.Weapons)
                    continue;
                if (item.TemplateIndex == (int)Weapons.Arrow)
                    arrows = arrows ?? item;
                else if (IsBow(item))
                    bow = bow ?? item;
            }

            if (melee != null)
            {
                DaggerfallUnityItem copy = new DaggerfallUnityItem(melee);
                me.Items.AddItem(copy);
                me.ItemEquipTable.EquipItem(copy, true, false);
            }
            if (bow != null)
            {
                DaggerfallUnityItem copy = new DaggerfallUnityItem(bow);
                me.Items.AddItem(copy);
                me.ItemEquipTable.EquipItem(copy, true, false);

                DaggerfallUnityItem quiver;
                if (arrows != null)
                    quiver = new DaggerfallUnityItem(arrows);
                else
                {
                    quiver = ItemBuilder.CreateWeapon(Weapons.Arrow, WeaponMaterialTypes.Iron);
                    quiver.stackCount = arrowsIfNone;
                }
                me.Items.AddItem(quiver);
            }
        }

        static bool IsBow(DaggerfallUnityItem item)
        {
            return item.TemplateIndex == (int)Weapons.Short_Bow || item.TemplateIndex == (int)Weapons.Long_Bow;
        }

        // Leave hint: once per run of the game
        static bool leaveHintShown;

        // Played on the player's own audio source, so the others hear it too (see PlayerProxySync.Sound)
        System.Collections.IEnumerator BodyCry(int sound)
        {
            if (sound <= 0)
                yield break;
            yield return new WaitForSecondsRealtime(0.35f);
            if (!Possessing || !GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
                yield break;
            DaggerfallAudioSource source = GameManager.Instance.PlayerObject.GetComponent<DaggerfallAudioSource>();
            if (source != null)
                source.PlayOneShot(sound, 0f, 1f);
        }

        static string WithArticle(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "a creature";
            return ("AEIOUaeiou".IndexOf(name[0]) >= 0 ? "an " : "a ") + name;
        }

        // ---- letting go ----

        // Voluntary: creature stands where the player stands, with remaining health
        void LeaveBody()
        {
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            Body left = body;
            int health = Mathf.Max(1, me.CurrentHealth);
            Vector3 middle = GameManager.Instance.PlayerObject.transform.position;

            RestoreSelf();
            PutBack(left, middle, health);

            DaggerfallUI.AddHUDText("You let the " + left.Name + " go, and drift free.");
        }

        // Body killed: falls where it stood with its belongings; Ancestor drifts out.
        //
        // Dies as if killed in the wild: creature restored in place, then the game's own death takes it -
        // same corpse, same loot, other mods' kill hooks, everyone sees it fall.
        void BodyDied()
        {
            Body died = body;
            Vector3 middle = GameManager.Instance.PlayerObject.transform.position;
            GameManager.Instance.PlayerDeath.ClearDeathAnimation();

            RestoreSelf();

            GameObject go = PutBack(died, middle, 1);
            if (go != null)
                StartCoroutine(Kill(go));

            DaggerfallUI.AddHUDText("The " + died.Name + " dies, and you drift free of it.");
        }

        // After other games know about it (see CoopEnemySync), so they see it die too
        System.Collections.IEnumerator Kill(GameObject go)
        {
            float waited = 0f;
            while (go != null && waited < 2f && CoopEnemySync.Instance != null && go.GetComponent<CoopEnemy>() == null)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }
            if (go == null)
                yield break;

            DaggerfallEntityBehaviour behaviour = go.GetComponent<DaggerfallEntityBehaviour>();
            if (behaviour != null && behaviour.Entity != null)
                behaviour.Entity.CurrentHealth = 0;
        }

        // Creature restored where the player stands: its health, its belongings
        static GameObject PutBack(Body left, Vector3 middle, int health)
        {
            try
            {
                GameObject go = GameObjectHelper.CreateEnemy(left.Name, left.Type, middle, left.Gender,
                    GameObjectHelper.GetBestParent(), MobileReactions.Hostile);
                DaggerfallEnemy enemy = go.GetComponent<DaggerfallEnemy>();
                if (enemy != null)
                    enemy.LoadID = DaggerfallUnity.NextUID;
                DaggerfallEntityBehaviour behaviour = go.GetComponent<DaggerfallEntityBehaviour>();
                EnemyEntity entity = behaviour != null ? behaviour.Entity as EnemyEntity : null;
                if (entity != null)
                {
                    entity.CurrentHealth = Mathf.Clamp(health, 1, entity.MaxHealth);
                    entity.ItemEquipTable.Clear();
                    entity.Items.DeserializeItems(left.Items);
                }
                go.SetActive(true);
                return go;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopFamiliar] Could not put the " + left.Name + " back: " + e);
                return null;
            }
        }

        // Back to Ancestor: own self, weightless, empty-handed, full health
        void RestoreSelf()
        {
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            Self was = self;
            ForgetBody();
            if (was == null)
                return;
            possessReadyAt = Time.unscaledTime + possessCooldown;

            ClearSpellsAndItems(me);
            me.Career = was.Career;
            for (int i = 0; i < was.Stats.Length; i++)
                me.Stats.SetPermanentStatValue(i, was.Stats[i]);
            for (int i = 0; i < was.Skills.Length; i++)
                me.Skills.SetPermanentSkillValue(i, was.Skills[i]);

            Current = was.Breed;
            Shape(false);
            me.CurrentHealth = me.MaxHealth;
            me.CurrentMagicka = me.MaxMagicka;
            SetHeight(CoopSkins.SizeFactor(was.Breed.Size));
            if (was.Breed.Spirit)
                SetSpirit(true);
            WearSkin(was.Breed);
        }

        // Drop any body state (also when no longer a familiar at all)
        void ForgetBody()
        {
            body = null;
            self = null;
            BodyHeightScale = 0f;
            leaveHeldSince = -1f;

            // Same-team creatures go back to treating this player normally
            foreach (EnemyMotor motor in befriended)
            {
                if (motor != null && !motor.IsHostile)
                    motor.IsHostile = true;
            }
            befriended.Clear();
            provoked.Clear();
        }

        static void ClearSpellsAndItems(PlayerEntity me)
        {
            for (int i = me.GetSpells().Length - 1; i >= 0; i--)
                me.DeleteSpell(i);
            me.ItemEquipTable.Clear();
            me.Items.Clear();
        }

        static void SetHeight(float scale)
        {
            PlayerHeightChanger heightChanger = GameManager.Instance.PlayerObject.GetComponent<PlayerHeightChanger>();
            if (heightChanger != null)
                heightChanger.CoopSetHeightScale(scale);
        }

        // ---- its own side ----

        // Teammate creatures (those this game runs) ignore it; one it attacked stays hostile
        void KeepAlliances()
        {
            for (int i = befriended.Count - 1; i >= 0; i--)
            {
                EnemyMotor motor = befriended[i];
                if (motor == null)
                    befriended.RemoveAt(i);
                else if (motor.IsHostile)
                {
                    // Hurt by this player (the game re-hostiles anything struck)
                    provoked.Add(motor);
                    befriended.RemoveAt(i);
                }
            }

            // The game's own list of live enemies, not a search of the whole scene
            foreach (EnemyMotor motor in DaggerfallWorkshop.ActiveGameObjectDatabase.GetActiveEnemyMotors())
            {
                if (motor == null || motor.CoopPuppet || !motor.IsHostile || provoked.Contains(motor) || befriended.Contains(motor))
                    continue;
                DaggerfallEntityBehaviour behaviour = motor.GetComponent<DaggerfallEntityBehaviour>();
                if (behaviour == null || behaviour.Entity == null || behaviour.Entity.Team != body.Team)
                    continue;
                if (motor.GetComponent<QuestResourceBehaviour>() != null)
                    continue;
                motor.IsHostile = false;
                befriended.Add(motor);
            }
        }
    }
}
