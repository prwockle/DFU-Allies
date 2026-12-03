using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Questing;
using CoopMod;

// Part of PlayerProxySync: over-the-shoulder view, in the style of Resident Evil 4.
//
// The camera sits behind and to the right of the player's head, looking where they look (CoopShoulderView
// does the moving; the game itself never knows). The player's own body is drawn, as other players see it,
// from behind. The first-person hands and weapon are not drawn: the weapon in use floats in the bottom right
// corner of the view as an icon instead, and a ring marks where the player's strikes and shots will land: the
// middle of the picture, which is the aim (see CoopAim; the game still aims from the eyes, toward what the middle
// of the picture meets).
//
// The same key HELD (shoulderHoldSeconds) is the look-around instead: the camera flips to the front and the
// mouse orbits it round the player, who does not turn (see PlayerProxySync.Vanity). A tap acts when the key
// comes up, so a hold is never also a switch.
//
// Needs a session, like the vanity camera: the body is the player's proxy.
public partial class PlayerProxySync
{
    [Header("Over-the-shoulder view")]
    [Tooltip("Tap: swings the camera behind the player's right shoulder, tap again to go back to the eyes. Hold: look around (see PlayerProxySync.Vanity).")]
    public KeyCode shoulderKey = KeyCode.RightBracket;

    [Tooltip("How long the shoulder key must be held, in seconds, to look around instead of switching the view.")]
    public float shoulderHoldSeconds = 0.3f;

    // Local player sees themselves from behind the shoulder
    public static bool ShoulderOn { get; private set; }

    // Own body drawn: vanity camera or shoulder view
    public static bool SeesOwnBody { get { return VanityOn || ShoulderOn; } }

    private bool crosshairWas;

    private bool shoulderPressed;       // the key is down and not yet known to be a tap or a hold
    private bool shoulderHeld;          // it was a hold (or a window opened): not a tap
    private float shoulderPressedAt;

    // Local player, every frame after everything else moved
    private void UpdateShoulder()
    {
        bool playing = AtHud() && !GameManager.IsGamePaused;

        if (Input.GetKeyDown(shoulderKey) && playing)
        {
            shoulderPressed = true;
            shoulderHeld = false;
            shoulderPressedAt = Time.unscaledTime;
        }

        if (shoulderPressed)
        {
            if (!Input.GetKey(shoulderKey))
            {
                // Let go: a quick tap is the switch, a hold just ends (the camera heads home)
                if (!shoulderHeld && playing)
                {
                    if (ShoulderOn)
                        StopShoulder();
                    else
                        StartShoulder(false);
                }
                EndOrbit();
                shoulderPressed = false;
                shoulderHeld = false;
            }
            else if (!playing)
            {
                // A window opened or the game paused while the key was down
                EndOrbit();
                shoulderPressed = false;
                shoulderHeld = false;
            }
            else if (!shoulderHeld && Time.unscaledTime - shoulderPressedAt >= shoulderHoldSeconds)
            {
                shoulderHeld = true;
                BeginOrbit();
            }
        }

        if (!ShoulderOn)
            return;

        // Offsets follow the body: a boar's shoulder is nearer the ground
        float scale = CoopFamiliar.BodyHeightScale > 0f ? CoopFamiliar.BodyHeightScale : CoopSkins.SizeFactor(skinSize);
        CoopShoulderView.BodyScale = Mathf.Clamp(scale, 0.35f, 2f);

        // The game's own crosshair marks the middle of the screen, which is not where strikes land
        SetCrosshair(false);
    }

    private void StartShoulder(bool quiet)
    {
        if (ShoulderOn)
            return;
        if (VanityOn)
            StopVanity();

        ShoulderOn = true;
        CoopShoulderView.EnsureExists();
        CoopShoulderView.Wanted = true;

        DaggerfallUnity settings = DaggerfallUnity.Instance;
        crosshairWas = settings != null && DaggerfallUnity.Settings.Crosshair;
        ApplySkin(skinKey);
        if (!quiet)
            DaggerfallUI.AddHUDText("Over the shoulder. Tap the same key to put it away, hold it to look at yourself.");
    }

    private void StopShoulder()
    {
        if (!ShoulderOn)
            return;

        ShoulderOn = false;
        CoopShoulderView.Wanted = false;
        SetCrosshair(crosshairWas);
        ApplySkin(skinKey);
    }

    private static void SetCrosshair(bool shown)
    {
        if (DaggerfallUI.HasInstance && DaggerfallUI.Instance.DaggerfallHUD != null && DaggerfallUI.Instance.DaggerfallHUD.ShowCrosshair != shown)
            DaggerfallUI.Instance.DaggerfallHUD.ShowCrosshair = shown;
    }

    // ---- drawing (from OnGUI, repaint only) ----

    private const float ReticleRange = 60f;
    private static Texture2D reticleTexture, discTexture;

    private void DrawShoulderHud()
    {
        Camera cam = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
        if (cam == null)
            return;

        GUI.depth = -950;
        Rect view = CoopAllyGlow.GameView(cam);
        Color before = GUI.color;

        DrawAimPoint(cam, view);
        DrawWeaponIcon(view);

        GUI.color = before;
    }

    // Where a strike or shot from the eyes lands, seen from the shoulder
    private void DrawAimPoint(Camera cam, Rect view)
    {
        // (The camera is back at the eyes while this draws: that is where strikes start)
        Vector3 from = cam.transform.position;
        Vector3 way = CoopAim.Forward(cam);

        int mask = Physics.DefaultRaycastLayers;
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0)
            mask &= ~(1 << playerLayer);

        Vector3 target = from + way * ReticleRange;
        bool inReach = false;
        RaycastHit hit;
        if (Physics.Raycast(from, way, out hit, ReticleRange, mask, QueryTriggerInteraction.Ignore))
        {
            target = hit.point;
            inReach = InActivationReach(hit);
        }

        Vector3 spot = CoopShoulderView.Viewport(cam, target);
        if (spot.z <= 0f)
            return;

        if (reticleTexture == null)
            reticleTexture = MakeReticle();

        // Gold and a little bigger when pressing Activate now would do something: over the shoulder the picture
        // is a metre behind the eyes, so how near things are is hard to judge by eye
        float size = Mathf.Max(8f, view.height * 0.02f) * (inReach ? 1.3f : 1f);
        float x = view.x + spot.x * view.width;
        float y = view.y + (1f - spot.y) * view.height;
        GUI.color = inReach ? new Color(1f, 0.82f, 0.25f, 1f) : new Color(1f, 1f, 1f, 0.9f);
        GUI.DrawTexture(new Rect(x - size * 0.5f, y - size * 0.5f, size, size), reticleTexture);
    }

    // What the game would act on if Activate were pressed with the eye ray where it is, and whether it is near
    // enough (the game's own reach for each kind of thing, measured as it measures it: from the eyes). Doors, containers, people, levers and quest things; plain walls and floors no.
    private static bool InActivationReach(RaycastHit hit)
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

        CoopMentorNpc mentor = t.GetComponent<CoopMentorNpc>();
        if (mentor != null)
            return d <= mentor.activateDistance;

        if (t.GetComponent<QuestResourceBehaviour>() != null || t.GetComponent<DaggerfallAction>() != null)
            return d <= PlayerActivate.DefaultActivationDistance;

        DaggerfallStaticDoors doors = t.GetComponent<DaggerfallStaticDoors>();
        StaticDoor door;
        if (doors != null && doors.HasHit(hit.point, out door))
            return d <= PlayerActivate.DoorActivationDistance;

        return false;
    }

    // The weapon in use, bottom right of the picture; dim while it is sheathed
    private void DrawWeaponIcon(Rect view)
    {
        Texture2D icon = GetWeaponImage(sentHeldWeapon);
        if (icon == null)
            return;

        if (discTexture == null)
            discTexture = MakeDisc();

        float size = view.height * 0.16f;
        float margin = view.height * 0.035f;
        Rect box = new Rect(view.xMax - size - margin, view.yMax - size - margin, size, size);

        WeaponManager weapons = GameManager.Instance.WeaponManager;
        bool sheathed = weapons != null && weapons.Sheathed;
        float strength = sheathed ? 0.45f : 1f;

        GUI.color = new Color(0f, 0f, 0f, 0.45f * strength);
        GUI.DrawTexture(box, discTexture);

        float inset = size * 0.14f;
        GUI.color = new Color(1f, 1f, 1f, strength);
        GUI.DrawTexture(new Rect(box.x + inset, box.y + inset, size - inset * 2f, size - inset * 2f), icon, ScaleMode.ScaleToFit);
    }

    // Ring with a dot in the middle, white (GUI.color tints it)
    private static Texture2D MakeReticle()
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
    private static Texture2D MakeDisc()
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
