// Over The Shoulder View - the player's own body.
//
// Daggerfall has no model or sprite for the player, so the body is one of the game's human enemy sprite sets
// (the same ones the guild enemies wear), picked by the character's gender and the look chosen in the mod
// settings - or, on Automatic, by the character's primary and major skills. It stands where the player stands,
// seen from behind, and plays walking, swinging and casting as the player does them.
//
// Which view of it is seen: the game picks which of a sprite's eight views to show by where the camera is
// compared with where the sprite faces. The camera at the eyes is exactly inside the body, so the sprite is
// set a hair off the camera (invisible at this distance), on the side away from where the picture is really
// taken: behind the player in the shoulder pose (the back view), anywhere round them in the look-around.

using System;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Utility;

namespace OverTheShoulder
{
    public class ShoulderBody
    {
        // The eight human looks: sprite sets for a man and a woman, and the enemy class whose animation
        // timing they use. (Other mods reshuffle which class wears what, so the sprites are named outright.)
        class Look
        {
            public string Name;
            public int Male, Female;
            public MobileTypes Owner;

            public Look(string name, int male, int female, MobileTypes owner)
            {
                Name = name;
                Male = male;
                Female = female;
                Owner = owner;
            }
        }

        public static readonly string[] LookNames =
        {
            "Acrobat", "Barbarian", "Battlemage", "Fighter (Heavy)", "Fighter (Light)", "Knight", "Rogue", "Spellcaster"
        };

        static readonly Look[] looks =
        {
            new Look("Acrobat", 484, 483, MobileTypes.Acrobat),                 // green hood
            new Look("Barbarian", 482, 481, MobileTypes.Archer),                // helmet and little else
            new Look("Battlemage", 476, 475, MobileTypes.Spellsword),           // hood, staff or sword, armoured legs
            new Look("Fighter (Heavy)", 488, 487, MobileTypes.Knight),          // plate and mail
            new Look("Fighter (Light)", 480, 479, MobileTypes.Assassin),        // helmet, tunic and cape
            new Look("Knight", 478, 477, MobileTypes.Sorcerer),                 // dark plate, horned or winged helmet
            new Look("Rogue", 490, 489, MobileTypes.Battlemage),                // hood and jerkin
            new Look("Spellcaster", 486, 485, MobileTypes.Mage),                // robe and staff
        };

        const int Acrobat = 0, Barbarian = 1, Battlemage = 2, FighterHeavy = 3, FighterLight = 4, Knight = 5, Rogue = 6, Spellcaster = 7;

        const float aheadOfCamera = 0.06f;      // metres: enough for the game to see the camera as behind
        const float actionSeconds = 0.5f;
        const float rangedSeconds = 1.2f;
        const float standingHeight = 1.78f;

        GameObject root;
        DaggerfallMobileUnit unit;
        int builtLook = -1;
        bool builtFemale;
        bool buildFailed;
        Transform builtFor;

        MobileStates lastState = (MobileStates)(-1);
        MobileStates action;
        float actionUntil = -1f;
        bool wasAttacking, wasCasting;
        Vector3 lastPosition;
        float movingUntil;
        float tallest = standingHeight;

        // Every frame, after the player has moved. look: 0 = Automatic, 1... = the looks in LookNames order.
        public void Tick(bool show, int lookSetting)
        {
            GameManager game = GameManager.Instance;
            Transform player = game.PlayerObject != null ? game.PlayerObject.transform : null;
            PlayerEntity entity = game.PlayerEntity;
            CharacterController controller = game.PlayerController;

            if (!show || player == null || entity == null || controller == null || Riding(game))
            {
                Hide();
                return;
            }

            int wanted = lookSetting > 0 && lookSetting <= looks.Length ? lookSetting - 1 : AutomaticLook(entity);
            bool female = entity.Gender == Genders.Female;
            bool changed = wanted != builtLook || female != builtFemale || builtFor != player;
            if (changed || ((unit == null || root == null) && !buildFailed))
                Build(player, wanted, female);

            if (unit == null || !unit.IsSetup)
                return;

            root.SetActive(true);
            Place(controller);
            Animate(player, game);
        }

        public void Hide()
        {
            if (root != null && root.activeSelf)
                root.SetActive(false);
            wasAttacking = wasCasting = false;
            lastState = (MobileStates)(-1);
        }

        public void Destroy()
        {
            if (root != null)
                UnityEngine.Object.Destroy(root);
            root = null;
            unit = null;
            builtLook = -1;
        }

        static bool Riding(GameManager game)
        {
            TransportManager transport = game.TransportManager;
            return transport != null && (transport.TransportMode == TransportModes.Horse || transport.TransportMode == TransportModes.Cart);
        }

        // ---- choosing ----

        // By skills, not class names: a custom class counts for what it is good at. Primary skills count double.
        static int AutomaticLook(PlayerEntity entity)
        {
            int[] score = new int[looks.Length];
            DFCareer career = entity.Career;
            if (career == null)
                return FighterLight;

            Vote(score, career.PrimarySkill1, 2);
            Vote(score, career.PrimarySkill2, 2);
            Vote(score, career.PrimarySkill3, 2);
            Vote(score, career.MajorSkill1, 1);
            Vote(score, career.MajorSkill2, 1);
            Vote(score, career.MajorSkill3, 1);

            int best = FighterLight;
            for (int i = 0; i < score.Length; i++)
            {
                if (score[i] > score[best])
                    best = i;
            }
            return best;
        }

        static void Vote(int[] score, DFCareer.Skills skill, int weight)
        {
            switch (skill)
            {
                case DFCareer.Skills.Destruction:
                    score[Battlemage] += weight;
                    score[Spellcaster] += weight / 2;
                    break;
                case DFCareer.Skills.Restoration:
                case DFCareer.Skills.Illusion:
                case DFCareer.Skills.Alteration:
                case DFCareer.Skills.Thaumaturgy:
                case DFCareer.Skills.Mysticism:
                    score[Spellcaster] += weight;
                    break;
                case DFCareer.Skills.Stealth:
                case DFCareer.Skills.Lockpicking:
                case DFCareer.Skills.Pickpocket:
                case DFCareer.Skills.Backstabbing:
                case DFCareer.Skills.Streetwise:
                    score[Rogue] += weight;
                    break;
                case DFCareer.Skills.Climbing:
                case DFCareer.Skills.Jumping:
                case DFCareer.Skills.Running:
                case DFCareer.Skills.Swimming:
                    score[Acrobat] += weight;
                    break;
                case DFCareer.Skills.Dodging:
                    score[Acrobat] += weight / 2;
                    score[FighterLight] += weight / 2;
                    break;
                case DFCareer.Skills.Archery:
                case DFCareer.Skills.ShortBlade:
                case DFCareer.Skills.CriticalStrike:
                    score[FighterLight] += weight;
                    break;
                case DFCareer.Skills.LongBlade:
                    score[Knight] += weight;
                    score[FighterHeavy] += weight / 2;
                    break;
                case DFCareer.Skills.BluntWeapon:
                    score[FighterHeavy] += weight;
                    break;
                case DFCareer.Skills.Axe:
                case DFCareer.Skills.HandToHand:
                    score[Barbarian] += weight;
                    break;
            }
        }

        // ---- building ----

        void Build(Transform player, int lookIndex, bool female)
        {
            Destroy();
            buildFailed = false;

            Look look = looks[lookIndex];
            MobileEnemy mobile;
            if (!GameObjectHelper.EnemyDict.TryGetValue((int)look.Owner, out mobile))
            {
                Debug.LogWarning("[Over The Shoulder] No sprite set to draw the body with.");
                buildFailed = true;
                builtLook = lookIndex;
                builtFemale = female;
                builtFor = player;
                return;
            }

            mobile.Gender = female ? MobileGender.Female : MobileGender.Male;
            mobile.MaleTexture = look.Male;
            mobile.FemaleTexture = look.Female;
            mobile.Reactions = MobileReactions.Passive;

            // The unit resizes and moves itself every frame, so what is lifted and scaled is its parent
            root = new GameObject("Over The Shoulder Body");
            root.transform.SetParent(player, false);

            GameObject sprite = new GameObject("Body");
            sprite.transform.SetParent(root.transform, false);
            unit = sprite.AddComponent<DaggerfallMobileUnit>();
            unit.SetEnemy(DaggerfallUnity.Instance, mobile, MobileReactions.Passive, 0);

            builtLook = lookIndex;
            builtFemale = female;
            builtFor = player;
            lastState = (MobileStates)(-1);
            lastPosition = player.position;
        }

        // Feet on the ground, a hair off the camera, squashed when crouching
        void Place(CharacterController controller)
        {
            float height = controller.height;
            if (height > tallest)
                tallest = height;
            float squash = Mathf.Clamp(height / tallest, 0.5f, 1f);

            float spriteHeight = unit.GetSize().y;
            if (spriteHeight < 0.1f)
                return;

            float lift = spriteHeight * squash * 0.5f - height * 0.5f + controller.center.y;
            // A hair away from the camera, on the side it is not: the game reads the camera as being where the
            // shoulder or look-around view is, and shows that view of the sprite
            float round = ShoulderCamera.ViewYaw * Mathf.Deg2Rad;
            root.transform.localPosition = new Vector3(controller.center.x - Mathf.Sin(round) * aheadOfCamera, lift, controller.center.z - Mathf.Cos(round) * aheadOfCamera);
            root.transform.localScale = new Vector3(1f, squash, 1f);
        }

        // ---- animating ----

        void Animate(Transform player, GameManager game)
        {
            // Walking is judged by speed over time and held for a moment: a frame without a step (a high frame
            // rate) must not drop the figure back to its standing pose
            Vector3 moved = player.position - lastPosition;
            moved.y = 0f;
            lastPosition = player.position;
            float stepSeconds = Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
            if (moved.magnitude < 4f && moved.magnitude / stepSeconds > 0.3f)
                movingUntil = Time.unscaledTime + 0.2f;
            bool moving = Time.unscaledTime < movingUntil;

            WeaponManager weapons = game.WeaponManager;
            FPSWeapon weapon = weapons != null ? weapons.ScreenWeapon : null;
            bool attacking = weapon != null && weapons != null && !weapons.Sheathed && weapon.IsAttacking();
            if (attacking && !wasAttacking)
            {
                if (weapon.WeaponType == WeaponTypes.Bow)
                    Trigger(unit.Enemy.HasRangedAttack2 ? MobileStates.RangedAttack2 : MobileStates.RangedAttack1, rangedSeconds);
                else
                    Trigger(MobileStates.PrimaryAttack, actionSeconds);
            }
            wasAttacking = attacking;

            FPSSpellCasting spells = game.PlayerSpellCasting;
            bool casting = spells != null && spells.IsPlayingAnim;
            if (casting && !wasCasting)
            {
                int[] frames = unit.Enemy.SpellAnimFrames;
                Trigger(frames != null && frames.Length > 0 ? MobileStates.Spell : MobileStates.PrimaryAttack, actionSeconds);
            }
            wasCasting = casting;

            // The unit goes back to idle by itself after a swing, so outside an action it is checked, not remembered
            bool inAction = Time.unscaledTime < actionUntil;
            MobileStates wanted = inAction ? action : (moving ? MobileStates.Move : MobileStates.Idle);
            if (inAction ? wanted != lastState : unit.EnemyState != wanted)
            {
                lastState = wanted;
                unit.FreezeAnims = false;
                try
                {
                    unit.ChangeEnemyState(wanted);
                }
                catch (Exception e)
                {
                    // Some sprite sets lack frames for some states
                    Debug.LogWarning("[Over The Shoulder] " + wanted + " failed for this body: " + e.Message);
                    actionUntil = -1f;
                    lastState = moving ? MobileStates.Move : MobileStates.Idle;
                    try { unit.ChangeEnemyState(lastState); } catch (Exception) { }
                }
            }
        }

        void Trigger(MobileStates state, float seconds)
        {
            action = state;
            actionUntil = Time.unscaledTime + seconds;
            lastState = (MobileStates)(-1);
        }
    }
}
