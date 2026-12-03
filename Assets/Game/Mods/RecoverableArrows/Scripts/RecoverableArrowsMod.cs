// Recoverable Arrows
// Arrows that hit nobody can be picked up again.
//
// A real arrow of the player's (not a conjured one) that hits nothing has a chance - 50% by default - to
// drop: an arrow on the floor slightly short of where it struck, picked up like any dropped item. Any pile
// of arrows and nothing else on the ground that the player has dropped is drawn as an arrow lying there
// instead of the treasure sprite, so arrows dropped on purpose look the same.
//
// Daggerfall has no event for an arrow landing, so this mod watches the player's arrows in flight (a few
// times a second) and sees each one end. It needs two private fields of the game's missile class, found by
// name; if they are not there the mod logs it and does nothing.
//
// Daggerfall: Iliac Bay Allies, the co-op build, has this built in. This mod notices it and stays out of
// its way.

using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.Utility.ModSupport;
using DaggerfallWorkshop.Game.Utility.ModSupport.ModSettings;
using DaggerfallWorkshop.Utility;

namespace RecoverableArrows
{
    public class RecoverableArrowsMod : MonoBehaviour
    {
        // Stock 3D arrow (the one in flight)
        const uint arrowModel = 99800;
        const float pollSeconds = 0.1f;
        const float pileSeconds = 1.5f;

        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static Mod mod;
        static float chance = 0.5f;

        static FieldInfo impactField, targetsField, positionField, directionField;

        // Missiles already dealt with, by instance
        readonly HashSet<int> finished = new HashSet<int>();
        readonly HashSet<int> present = new HashSet<int>();
        float nextPoll, nextPiles;
        bool broken;

        [Invoke(StateManager.StateTypes.Game, 0)]
        public static void Init(InitParams initParams)
        {
            mod = initParams.Mod;

            mod.LoadSettingsCallback = LoadSettings;
            mod.LoadSettings();

            if (AlliesBuildPresent())
            {
                Debug.Log("[Recoverable Arrows] This game has its own recoverable arrows (Daggerfall: Iliac Bay Allies). Staying out of its way.");
            }
            else
            {
                GameObject go = new GameObject(mod.Title);
                DontDestroyOnLoad(go);
                go.AddComponent<RecoverableArrowsMod>();
            }

            mod.IsReady = true;
        }

        static void LoadSettings(ModSettings settings, ModSettingsChange change)
        {
            chance = Mathf.Clamp(settings.GetValue<int>("Arrows", "Chance"), 0, 100) / 100f;
        }

        static bool AlliesBuildPresent()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetType("PlayerProxySync", false) != null)
                    return true;
            }
            return false;
        }

        void Awake()
        {
            impactField = typeof(DaggerfallMissile).GetField("impactDetected", any);
            targetsField = typeof(DaggerfallMissile).GetField("targetEntities", any);
            positionField = typeof(DaggerfallMissile).GetField("colliderPosition", any);
            directionField = typeof(DaggerfallMissile).GetField("direction", any);

            if (impactField == null || targetsField == null)
            {
                broken = true;
                Debug.LogWarning("[Recoverable Arrows] This version of the game's missile class is not the one the mod knows: no arrows will be recovered.");
            }
        }

        void Update()
        {
            if (broken || !GameManager.HasInstance || GameManager.Instance.PlayerEntityBehaviour == null || GameManager.IsGamePaused)
                return;

            if (Time.unscaledTime >= nextPoll)
            {
                nextPoll = Time.unscaledTime + pollSeconds;
                WatchArrows();
            }

            if (Time.unscaledTime >= nextPiles)
            {
                nextPiles = Time.unscaledTime + pileSeconds;
                DressPiles();
            }
        }

        // ---- watching arrows ----

        void WatchArrows()
        {
            DaggerfallEntityBehaviour player = GameManager.Instance.PlayerEntityBehaviour;
            present.Clear();

            foreach (DaggerfallMissile missile in UnityEngine.Object.FindObjectsOfType<DaggerfallMissile>())
            {
                if (!missile.IsArrow || missile.IsArrowSummoned || missile.Caster != player)
                    continue;

                int id = missile.GetInstanceID();
                present.Add(id);
                if (finished.Contains(id) || !(bool)impactField.GetValue(missile))
                    continue;

                // It has struck. Hit nobody?
                finished.Add(id);
                System.Collections.ICollection targets = targetsField.GetValue(missile) as System.Collections.ICollection;
                if (targets != null && targets.Count > 0)
                    continue;

                Vector3 point = positionField != null ? (Vector3)positionField.GetValue(missile) : missile.transform.position;
                Vector3 way = directionField != null ? (Vector3)directionField.GetValue(missile) : missile.transform.forward;
                Landed(point, way);
            }

            // Forget missiles that are gone
            finished.IntersectWith(present);
        }

        void Landed(Vector3 point, Vector3 direction)
        {
            if (UnityEngine.Random.value > chance)
                return;

            // Slightly short of the impact, on whatever is below
            Vector3 flat = direction;
            flat.y = 0f;
            flat = flat.sqrMagnitude > 0.0001f ? flat.normalized : Vector3.forward;
            int mask = Physics.DefaultRaycastLayers;
            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer >= 0)
                mask &= ~(1 << playerLayer);
            RaycastHit hit;
            if (!Physics.Raycast(point - flat * 0.4f + Vector3.up * 0.5f, Vector3.down, out hit, 30f, mask, QueryTriggerInteraction.Ignore))
                return;     // into the void: gone

            DaggerfallUnityItem arrow = ItemBuilder.CreateWeapon(Weapons.Arrow, WeaponMaterialTypes.Iron);
            arrow.stackCount = 1;

            DaggerfallLoot loot = GameObjectHelper.CreateLootContainer(
                LootContainerTypes.DroppedLoot,
                InventoryContainerImages.Chest,
                hit.point,
                GameObjectHelper.GetSpawnParentTransform(),
                DaggerfallLootDataTables.randomTreasureArchive,
                DaggerfallLootDataTables.randomTreasureIconIndices[0],
                DaggerfallUnity.NextUID);
            loot.customDrop = true;
            loot.playerOwned = true;
            loot.Items.AddItem(arrow);
            Dress(loot);
        }

        // ---- arrows on the ground ----

        // Piles the player dropped, with nothing but arrows in them
        void DressPiles()
        {
            foreach (DaggerfallLoot loot in UnityEngine.Object.FindObjectsOfType<DaggerfallLoot>())
            {
                if (loot == null || !loot.customDrop || loot.GetComponent<DressedPile>() != null)
                    continue;
                Dress(loot);
            }
        }

        // Arrows-only pile: drawn as an arrow on the ground
        static void Dress(DaggerfallLoot loot)
        {
            if (loot == null || loot.Items == null || loot.Items.Count == 0)
                return;
            for (int i = 0; i < loot.Items.Count; i++)
            {
                DaggerfallUnityItem item = loot.Items.GetItem(i);
                if (item == null || item.ItemGroup != ItemGroups.Weapons || item.TemplateIndex != (int)Weapons.Arrow)
                    return;
            }

            loot.gameObject.AddComponent<DressedPile>();

            // Pile sprite sits half its height above the ground
            Vector3 ground = loot.transform.position;
            Billboard billboard = loot.GetComponent<Billboard>();
            if (billboard != null)
                ground.y -= billboard.Summary.Size.y * 0.5f;
            MeshRenderer picture = loot.GetComponent<MeshRenderer>();
            if (picture != null)
                picture.enabled = false;

            GameObject model = GameObjectHelper.CreateDaggerfallMeshGameObject(arrowModel, loot.transform, ignoreCollider: true);
            if (model == null)
            {
                if (picture != null)
                    picture.enabled = true;
                return;
            }
            model.name = "Arrow on the ground";
            model.transform.position = ground + Vector3.up * 0.04f;
            // Lying where it fell, tip slightly in the dirt
            model.transform.rotation = Quaternion.Euler(10f, UnityEngine.Random.Range(0f, 360f), 0f);
        }
    }

    // Marks a pile that has been looked at and drawn as an arrow (or couldn't be)
    public class DressedPile : MonoBehaviour
    {
    }
}
