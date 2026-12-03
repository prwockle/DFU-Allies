using Mirror;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Recoverable arrows. A player's real (not conjured) arrow that hits nobody has a 50% chance to drop:
    // an arrow on the floor slightly short of the impact, pickable like any dropped item. In a session it's
    // shared (dropped the way players drop things - see CoopWorldState.CmdRequestDropLoot).
    //
    // Any arrows-only pile is drawn as an arrow on the ground instead of the treasure sprite - so arrows
    // dropped on purpose look the same.
    public static class CoopArrows
    {
        const float recoverChance = 0.5f;

        // Stock 3D arrow (the in-flight one)
        const uint arrowModel = 99800;

        [RuntimeInitializeOnLoadMethod]
        static void Install()
        {
            DaggerfallMissile.CoopOnArrowLanded = Landed;
        }

        static void Landed(Vector3 point, Vector3 direction)
        {
            if (Random.value > recoverChance || !GameManager.HasInstance)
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
            int iconArchive = DaggerfallLootDataTables.randomTreasureArchive;
            int iconRecord = DaggerfallLootDataTables.randomTreasureIconIndices[0];

            if (CoopWorldState.Instance != null && NetworkClient.isConnected)
            {
                ItemCollection items = new ItemCollection();
                items.AddItem(arrow);
                string itemsJson = SaveLoadManager.Serialize(typeof(ItemData_v1[]), items.SerializeItems());
                CoopWorldState.Instance.CmdRequestDropLoot(itemsJson, hit.point, iconArchive, iconRecord, CoopEnemySync.ComputeAreaKey());
            }
            else
            {
                DaggerfallLoot loot = GameObjectHelper.CreateLootContainer(
                    LootContainerTypes.DroppedLoot,
                    InventoryContainerImages.Chest,
                    hit.point,
                    GameObjectHelper.GetSpawnParentTransform(),
                    iconArchive,
                    iconRecord,
                    DaggerfallUnity.NextUID);
                loot.customDrop = true;
                loot.playerOwned = true;
                loot.Items.AddItem(arrow);
                Dress(loot);
            }
        }

        // Arrows-only pile: drawn as an arrow on the ground
        public static void Dress(DaggerfallLoot loot)
        {
            if (loot == null || loot.Items == null || loot.Items.Count == 0)
                return;
            for (int i = 0; i < loot.Items.Count; i++)
            {
                DaggerfallUnityItem item = loot.Items.GetItem(i);
                if (item == null || item.ItemGroup != ItemGroups.Weapons || item.TemplateIndex != (int)Weapons.Arrow)
                    return;
            }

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
            model.transform.rotation = Quaternion.Euler(10f, Random.Range(0f, 360f), 0f);
        }
    }
}
