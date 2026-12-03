// Over The Shoulder View - what is drawn over the picture.
//
//  - A ring with a dot where a strike or shot will land. Everything the player does is still aimed from the
//    eyes, so with the camera beside them it lands a little off the middle of the screen, and the game's own
//    crosshair (which marks the middle) is put away. The ring goes gold and a little bigger when pressing
//    Activate there would do something and is near enough: the picture is a metre behind the eyes, but the game
//    measures reach from the eyes, so how near things are is hard to judge by eye.
//  - The weapon in use, bottom right, in place of the first-person weapon: the same picture as in the
//    inventory, dimmed while it is sheathed. Bare hands have no picture, so nothing is drawn for them.

using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.UserInterface;

namespace OverTheShoulder
{
    public static class ShoulderHud
    {
        const float reticleRange = 60f;

        static Texture2D reticle, disc;
        static readonly Dictionary<ulong, Texture2D> pictures = new Dictionary<ulong, Texture2D>();

        public static bool ShowAimPoint = true;
        public static bool ShowWeaponIcon = true;

        // From OnGUI, repaint only. The aim ring is for the shoulder pose: from the look-around it means nothing.
        public static void Draw(bool aimPoint)
        {
            Camera cam = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
            if (cam == null)
                return;

            GUI.depth = -950;
            Rect view = GameView(cam);
            Color before = GUI.color;

            if (ShowAimPoint && aimPoint)
                DrawAimPoint(cam, view);
            if (ShowWeaponIcon)
                DrawWeaponIcon(view);

            GUI.color = before;
        }

        // The part of the screen the game picture covers (retro mode draws it inside a screen rectangle)
        static Rect GameView(Camera cam)
        {
            Rect view = new Rect(cam.rect.x * Screen.width, (1f - cam.rect.yMax) * Screen.height, cam.rect.width * Screen.width, cam.rect.height * Screen.height);
            if (DaggerfallUI.Instance.CustomScreenRect != null)
                view = DaggerfallUI.Instance.CustomScreenRect.Value;
            return view;
        }

        // Where a strike or shot from the eyes lands, seen from the shoulder
        static void DrawAimPoint(Camera cam, Rect view)
        {
            // (The camera is back at the eyes while this draws: that is where strikes start)
            Vector3 from = cam.transform.position;
            Vector3 way = cam.transform.forward;

            int mask = Physics.DefaultRaycastLayers;
            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer >= 0)
                mask &= ~(1 << playerLayer);

            Vector3 target = from + way * reticleRange;
            bool inReach = false;
            RaycastHit hit;
            if (Physics.Raycast(from, way, out hit, reticleRange, mask, QueryTriggerInteraction.Ignore))
            {
                target = hit.point;
                inReach = InActivationReach(hit);
            }

            Vector3 spot = ShoulderCamera.Viewport(cam, target);
            if (spot.z <= 0f)
                return;

            if (reticle == null)
                reticle = MakeReticle();

            // Gold and a little bigger when pressing Activate now would do something: the picture is a metre behind
            // the eyes, but the game measures reach from the eyes, so how near things are is hard to judge by eye
            float size = Mathf.Max(8f, view.height * 0.02f) * (inReach ? 1.3f : 1f);
            float x = view.x + spot.x * view.width;
            float y = view.y + (1f - spot.y) * view.height;
            GUI.color = inReach ? new Color(1f, 0.82f, 0.25f, 1f) : new Color(1f, 1f, 1f, 0.9f);
            GUI.DrawTexture(new Rect(x - size * 0.5f, y - size * 0.5f, size, size), reticle);
        }

        // What the game would act on if Activate were pressed with the eye ray where it is, and whether it is near
        // enough (the game's own reach for each kind of thing, measured from the eyes). Doors, containers, people,
        // levers and quest things; plain walls and floors no.
        static bool InActivationReach(RaycastHit hit)
        {
            Transform t = hit.transform;
            if (t == null)
                return false;
            float d = hit.distance;

            if (t.GetComponent<DaggerfallActionDoor>() != null)
                return d <= PlayerActivate.DoorActivationDistance;

            DaggerfallLoot loot = t.GetComponent<DaggerfallLoot>();
            if (loot != null)
                return d <= (loot.ContainerType == LootContainerTypes.CorpseMarker ? PlayerActivate.CorpseActivationDistance : PlayerActivate.TreasureActivationDistance);

            if (t.GetComponent<StaticNPC>() != null)
                return d <= PlayerActivate.StaticNPCActivationDistance;
            if (t.GetComponent<MobilePersonNPC>() != null)
                return d <= PlayerActivate.MobileNPCActivationDistance;

            if (t.GetComponent<QuestResourceBehaviour>() != null || t.GetComponent<DaggerfallAction>() != null)
                return d <= PlayerActivate.DefaultActivationDistance;

            DaggerfallStaticDoors doors = t.GetComponent<DaggerfallStaticDoors>();
            StaticDoor door;
            if (doors != null && doors.HasHit(hit.point, out door))
                return d <= PlayerActivate.DoorActivationDistance;

            return false;
        }

        // The weapon in use, bottom right of the picture
        static void DrawWeaponIcon(Rect view)
        {
            Texture2D icon = PictureOf(HeldItem());
            if (icon == null)
                return;

            if (disc == null)
                disc = MakeDisc();

            float size = view.height * 0.16f;
            float margin = view.height * 0.035f;
            Rect box = new Rect(view.xMax - size - margin, view.yMax - size - margin, size, size);

            WeaponManager weapons = GameManager.Instance.WeaponManager;
            float strength = weapons != null && weapons.Sheathed ? 0.45f : 1f;

            GUI.color = new Color(0f, 0f, 0f, 0.45f * strength);
            GUI.DrawTexture(box, disc);

            float inset = size * 0.14f;
            GUI.color = new Color(1f, 1f, 1f, strength);
            GUI.DrawTexture(new Rect(box.x + inset, box.y + inset, size - inset * 2f, size - inset * 2f), icon, ScaleMode.ScaleToFit);
        }

        // What is in the hand the player strikes with (a shield on the left leaves the right as the weapon hand)
        static DaggerfallUnityItem HeldItem()
        {
            WeaponManager weapons = GameManager.Instance.WeaponManager;
            PlayerEntity me = GameManager.Instance.PlayerEntity;
            if (weapons == null || me == null)
                return null;

            DaggerfallUnityItem right = me.ItemEquipTable.GetItem(EquipSlots.RightHand);
            DaggerfallUnityItem left = me.ItemEquipTable.GetItem(EquipSlots.LeftHand);
            bool useRight = weapons.UsingRightHand || (left != null && left.IsShield);
            return useRight ? right : left;
        }

        static Texture2D PictureOf(DaggerfallUnityItem item)
        {
            if (item == null)
                return null;

            Texture2D picture;
            if (pictures.TryGetValue(item.UID, out picture))
                return picture;

            try
            {
                picture = DaggerfallWorkshop.DaggerfallUnity.Instance.ItemHelper.GetInventoryImage(item).texture;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[Over The Shoulder] Could not load the weapon picture: " + e.Message);
                picture = null;
            }

            pictures[item.UID] = picture;
            return picture;
        }

        // Ring with a dot in the middle, white (GUI.color tints it)
        static Texture2D MakeReticle()
        {
            const int n = 16;
            Texture2D texture = new Texture2D(n, n, TextureFormat.ARGB32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            Color32[] pixels = new Color32[n * n];
            float centre = (n - 1) * 0.5f;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), new Vector2(centre, centre));
                    float ring = Mathf.Clamp01(1.2f - Mathf.Abs(d - 6.2f));
                    float dot = Mathf.Clamp01(1.5f - d);
                    pixels[y * n + x] = new Color32(255, 255, 255, (byte)(Mathf.Max(ring * 0.85f, dot) * 255f));
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        // Soft round plate behind the weapon icon
        static Texture2D MakeDisc()
        {
            const int n = 64;
            Texture2D texture = new Texture2D(n, n, TextureFormat.ARGB32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            Color32[] pixels = new Color32[n * n];
            float centre = (n - 1) * 0.5f;
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x, y), new Vector2(centre, centre));
                    float alpha = Mathf.Clamp01((n * 0.5f - d) / 2f);
                    pixels[y * n + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }
    }
}
