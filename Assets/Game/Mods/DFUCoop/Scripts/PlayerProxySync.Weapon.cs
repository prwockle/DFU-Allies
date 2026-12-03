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

// Part of PlayerProxySync: other players' held weapon display.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Held weapon: shown under the status box, and floated beside the player for a few seconds when they
    // draw something different from last time
    // ------------------------------------------------------------------

    // Active hand contents, packed by PackWeapon (0 = bare hands)
    [SyncVar] private int heldWeapon;

    private int sentHeldWeapon;
    private int lastBrandished;
    private float nextWeaponCheck;

    private const float BrandishSeconds = 5f;
    private const float BrandishSize = 0.5f;        // metres along the picture's long side
    private SpriteRenderer brandishRenderer;
    private float brandishStarted;
    private int brandishKey;

    private static readonly Dictionary<int, Texture2D> weaponImages = new Dictionary<int, Texture2D>();

    // Local player: report the active-hand weapon, and when a different one comes out
    private void UpdateHeldWeapon()
    {
        if (Time.unscaledTime < nextWeaponCheck)
            return;
        nextWeaponCheck = Time.unscaledTime + 0.2f;

        WeaponManager weapons = GameManager.Instance.WeaponManager;
        PlayerEntity me = GameManager.Instance.PlayerEntity;
        if (weapons == null || me == null)
            return;

        // Shield in the left hand: right is the only weapon hand
        DaggerfallUnityItem right = me.ItemEquipTable.GetItem(EquipSlots.RightHand);
        DaggerfallUnityItem left = me.ItemEquipTable.GetItem(EquipSlots.LeftHand);
        bool rightHand = weapons.UsingRightHand || (left != null && left.IsShield);
        int key = PackWeapon(rightHand ? right : left);

        if (key != sentHeldWeapon)
        {
            sentHeldWeapon = key;
            CmdSetHeldWeapon(key);
        }

        // Drawn and ready: unsheathed, equip/switch delay over, menus closed
        float countdown = rightHand ? weapons.EquipCountdownRightHand : weapons.EquipCountdownLeftHand;
        if (!weapons.Sheathed && countdown <= 0f && !isDowned && AtHud() && key != lastBrandished)
        {
            lastBrandished = key;
            if (key != 0)
                CmdBrandish(key);
        }
    }

    [Command]
    private void CmdSetHeldWeapon(int key)
    {
        heldWeapon = key;
    }

    [Command]
    private void CmdBrandish(int key)
    {
        RpcBrandish(key);
    }

    [ClientRpc]
    private void RpcBrandish(int key)
    {
        if (isLocalPlayer)
            return;

        Texture2D image = GetWeaponImage(key);
        if (image == null)
            return;

        if (brandishRenderer == null)
        {
            GameObject holder = new GameObject("Brandished weapon");
            holder.transform.SetParent(transform, false);
            brandishRenderer = holder.AddComponent<SpriteRenderer>();
        }

        if (key != brandishKey || brandishRenderer.sprite == null)
        {
            if (brandishRenderer.sprite != null)
                Destroy(brandishRenderer.sprite);

            float pixelsPerMetre = Mathf.Max(image.width, image.height) / BrandishSize;
            brandishRenderer.sprite = Sprite.Create(image, new Rect(0, 0, image.width, image.height),
                new Vector2(0.5f, 0.5f), pixelsPerMetre, 0, SpriteMeshType.FullRect);
            brandishKey = key;
        }

        brandishStarted = Time.unscaledTime;
        brandishRenderer.enabled = true;
    }

    // Float the weapon beside this player from the viewer's angle, facing the viewer, with fade in/out
    private void UpdateBrandish()
    {
        if (brandishRenderer == null || !brandishRenderer.enabled)
            return;

        float age = Time.unscaledTime - brandishStarted;
        Camera cam = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
        if (age > BrandishSeconds || isAwaitingRespawn || cam == null)
        {
            brandishRenderer.enabled = false;
            return;
        }

        float alpha = 0.75f * Mathf.Clamp01(age / 0.25f) * Mathf.Clamp01((BrandishSeconds - age) / 0.75f);
        brandishRenderer.color = new Color(1f, 1f, 1f, alpha);

        float factor = CoopSkins.SizeFactor(skinSize);
        Transform holder = brandishRenderer.transform;
        holder.position = transform.position
            + cam.transform.right * (0.6f * factor)
            + Vector3.up * (0.3f * factor + Mathf.Sin(age * 2.5f) * 0.03f);
        holder.rotation = cam.transform.rotation;
    }

    // Everything needed to rebuild an item's inventory picture in another game, in one int:
    // bits 0-11 texture archive, 12-20 record, 21-28 dye, 29 dyed at all, 30 always set
    private static int PackWeapon(DaggerfallUnityItem item)
    {
        if (item == null)
            return 0;

        int archive = item.InventoryTextureArchive;
        int record = item.InventoryTextureRecord;

        // As ItemHelper.GetItemImage does for inventory pictures
        if (item.IsOfTemplate(ItemGroups.Weapons, (int)Weapons.Katana))
            record += 1;
        if (archive == 0 && record == 0)
        {
            archive = item.ItemTemplate.worldTextureArchive;
            record = item.ItemTemplate.worldTextureRecord;
        }

        bool dyed = (item.ItemGroup == ItemGroups.Weapons || item.ItemGroup == ItemGroups.Armor) && !item.IsArtifact;
        int dye = dyed ? (int)item.dyeColor : 0;

        return (1 << 30) | ((dyed ? 1 : 0) << 29) | ((dye & 0xFF) << 21) | ((record & 0x1FF) << 12) | (archive & 0xFFF);
    }

    private static Texture2D GetWeaponImage(int key)
    {
        if (key == 0)
            return null;

        Texture2D image;
        if (weaponImages.TryGetValue(key, out image))
            return image;

        try
        {
            int archive = key & 0xFFF;
            int record = (key >> 12) & 0x1FF;
            DyeColors dye = (DyeColors)((key >> 21) & 0xFF);
            bool dyed = ((key >> 29) & 1) != 0;

            // Same steps as ItemHelper.GetItemImage, which needs an item this game doesn't have
            if (!DaggerfallWorkshop.Utility.AssetInjection.TextureReplacement.TryImportTexture(archive, record, 0, dye, DaggerfallWorkshop.Utility.AssetInjection.TextureMap.Albedo, out image))
            {
                ImageData data = ImageReader.GetImageData(TextureFile.IndexToFileName(archive), record, 0, true, false, false);
                if (data.type != ImageTypes.None)
                {
                    data.dfBitmap = ImageProcessing.ChangeMask(data.dfBitmap);
                    if (dyed)
                        data = DaggerfallUnity.Instance.ItemHelper.ChangeDye(data, dye, DyeTargets.WeaponsAndArmor);
                    else
                        ImageReader.UpdateTexture(ref data);
                    image = data.texture;
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("[PlayerProxySync] Could not load weapon picture " + key + ": " + e.Message);
            image = null;
        }

        weaponImages[key] = image;
        return image;
    }

    // Left under a player's status box: held item. Long weapons laid sideways to fit.
    private static void DrawWeaponTab(Rect box, float size, int key)
    {
        Texture2D image = GetWeaponImage(key);
        if (image == null)
            return;

        Rect back = new Rect(box.x, box.yMax, size * 0.68f, size * 0.3f);

        float pad = size * 0.03f;
        Rect inner = new Rect(back.x + pad, back.y + pad, back.width - pad * 2f, back.height - pad * 2f);
        if (image.height > image.width)
        {
            Matrix4x4 old = GUI.matrix;
            GUIUtility.RotateAroundPivot(-90f, inner.center);
            Rect turned = new Rect(inner.center.x - inner.height * 0.5f, inner.center.y - inner.width * 0.5f, inner.height, inner.width);
            GUI.DrawTexture(turned, image, ScaleMode.ScaleToFit);
            GUI.matrix = old;
        }
        else
        {
            GUI.DrawTexture(inner, image, ScaleMode.ScaleToFit);
        }
    }
}
