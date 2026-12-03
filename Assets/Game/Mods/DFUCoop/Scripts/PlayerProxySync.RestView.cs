using System.Collections.Generic;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.UserInterface;
using CoopMod;

// Part of PlayerProxySync: party rest screen (see CoopWorldState.SharedRest).
//
// Dark screen; rest type and hours passed; below, every player's face over health, fatigue and magicka
// bars filling over time. Same picture on every screen. Requester also gets a wake button.
public partial class PlayerProxySync
{
    // Nothing left to heal. Party rest continues until true for everyone.
    [SyncVar] private bool fullyRested;
    private bool sentFullyRested;

    public bool FullyRested => fullyRested;

    // Familiars don't rest and downed players don't recover: party rest doesn't wait for them
    public bool CountsForRest => familiarKind == 0 && !isDowned && !isAwaitingRespawn;

    public int StatusHealth => statusHealth;
    public int StatusFatigue => statusFatigue;
    public int StatusMagicka => statusMagicka;

    // Send this player's numbers now, not at the next interval
    public void StatusSoon()
    {
        nextStatusSend = 0f;
    }

    // Same test the rest window uses to end a rest until healed
    private static bool IsFullyRested(PlayerEntity player)
    {
        return player.CurrentHealth >= player.MaxHealth
            && player.CurrentFatigue >= player.MaxFatigue
            && (player.CurrentMagicka >= player.MaxMagicka || (player.Career != null && player.Career.NoRegenSpellPoints));
    }

    // Local player, with the rest of their status
    private void UpdateRestedSync(PlayerEntity player)
    {
        bool rested = IsFullyRested(player);
        if (rested == sentFullyRested)
            return;
        sentFullyRested = rested;
        CmdSetFullyRested(rested);
    }

    [Command]
    private void CmdSetFullyRested(bool value)
    {
        fullyRested = value;
    }

    // Player's first name in capitals, for text lines
    public static string RestNameOf(uint playerNetId)
    {
        Transform found = TransformOf(playerNetId);
        return RestName(found != null ? found.GetComponent<PlayerProxySync>() : null);
    }

    private static string RestName(PlayerProxySync player)
    {
        string name = player != null ? (player.statusName ?? "").Trim() : "";
        if (name.Length == 0)
            return "A PLAYER";
        int space = name.IndexOf(' ');
        return (space > 0 ? name.Substring(0, space) : name).ToUpper();
    }

    // ------------------------------------------------------------------
    // Drawing
    // ------------------------------------------------------------------

    private static readonly List<PlayerProxySync> restScratch = new List<PlayerProxySync>();
    private static Rect restWakeButton;     // screen pixels from top left; empty = none

    // Displayed meter values: ease towards the real numbers
    private float restShownHealth = -1f;
    private float restShownFatigue;
    private float restShownMagicka;
    private int restShownFrame;

    // Mouse over the wake button?
    public static bool RestWakeButtonHit()
    {
        Vector2 mouse = Input.mousePosition;
        mouse.y = Screen.height - mouse.y;
        return restWakeButton.width > 0f && restWakeButton.Contains(mouse);
    }

    // From the resting player's rest window, last thing it draws
    public void DrawRestViewOverWindow(CoopWorldState world)
    {
        if (isLocalPlayer && Event.current != null && Event.current.type == EventType.Repaint)
            DrawRestView(world);
    }

    // From the local player's OnGUI, replacing everything else it draws
    private void DrawRestView(CoopWorldState world)
    {
        restWakeButton = new Rect();

        DaggerfallFont font = DaggerfallUI.DefaultFont;
        if (font == null)
            return;

        float w = Screen.width;
        float h = Screen.height;
        FillRect(new Rect(0, 0, w, h), Color.black);

        // Same order on every screen
        PlayerProxySync sleeper = null;
        restScratch.Clear();
        for (int i = 0; i < remotePlayers.Count; i++)
        {
            PlayerProxySync p = remotePlayers[i];
            if (p == null)
                continue;
            if (p.netId == world.SharedRestPlayer)
                sleeper = p;
            if (p.familiarKind == 0)
                restScratch.Add(p);
        }
        restScratch.Sort((a, b) => a.netId.CompareTo(b.netId));

        string who = RestName(sleeper);
        string title, note;
        switch (world.SharedRestMode)
        {
            case CoopWorldState.RestModeParty:
                title = "PARTY REST";
                note = "UNTIL EVERYONE IS HEALED";
                break;
            case CoopWorldState.RestModePlayer:
                title = "PLAYER REST";
                note = "UNTIL " + who + " IS HEALED";
                break;
            case CoopWorldState.RestModeLoiter:
                title = "LOITERING";
                note = who + " PASSES THE TIME";
                break;
            default:
                title = "RESTING";
                note = who + " RESTS A WHILE";
                break;
        }

        int hours = world.SharedRestHours;
        int length = world.SharedRestLength;
        string count = length > 0 ? hours + " OF " + length + " HOURS"
            : hours == 1 ? "1 HOUR" : hours + " HOURS";

        RestText(font, title, w * 0.5f, h * 0.09f, h * 0.075f, w * 0.9f, new Color(1f, 0.92f, 0.6f, 1f));
        RestText(font, note, w * 0.5f, h * 0.19f, h * 0.03f, w * 0.9f, new Color(0.75f, 0.75f, 0.75f, 1f));
        RestText(font, count, w * 0.5f, h * 0.27f, h * 0.06f, w * 0.9f, Color.white);

        // Side by side across the middle
        int n = Mathf.Max(1, restScratch.Count);
        float size = Mathf.Min(h * 0.26f, w * 0.92f / (n * 1.2f));
        float gap = size * 0.2f;
        float x = (w - (n * size + (n - 1) * gap)) * 0.5f;
        float y = h * 0.42f;
        for (int i = 0; i < restScratch.Count; i++)
        {
            restScratch[i].DrawRestColumn(font, x, y, size);
            x += size + gap;
        }

        if (world.SharedRestIsMine)
        {
            float bw = h * 0.34f;
            float bh = h * 0.065f;
            restWakeButton = new Rect((w - bw) * 0.5f, h * 0.87f, bw, bh);
            FillRect(restWakeButton, RestWakeButtonHit() ? new Color(0.44f, 0.38f, 0.28f, 1f) : new Color(0.30f, 0.26f, 0.20f, 1f));
            RestText(font, "WAKE UP", w * 0.5f, restWakeButton.y + bh * 0.27f, bh * 0.46f, bw * 0.9f, Color.white);

            // Pressed look, like CoopButton (the click itself is taken on release, see CoopWorldState.SharedRest)
            if (Input.GetMouseButton(0) && RestWakeButtonHit())
                CoopUi.DrawInverted(restWakeButton);
        }
        else
        {
            RestText(font, who + " CAN END THE REST", w * 0.5f, h * 0.9f, h * 0.025f, w * 0.9f, new Color(0.55f, 0.55f, 0.55f, 1f));
        }
    }

    // One player: face, name, three meters, and a word when done
    private void DrawRestColumn(DaggerfallFont font, float x, float y, float size)
    {
        int health, maxHealth, fatigue, maxFatigue, magicka, maxMagicka;
        bool rested;

        // Own numbers read locally; others' as last sent
        PlayerEntity mine = isLocalPlayer && GameManager.HasInstance ? GameManager.Instance.PlayerEntity : null;
        if (mine != null)
        {
            health = mine.CurrentHealth;
            maxHealth = mine.MaxHealth;
            fatigue = mine.CurrentFatigue;
            maxFatigue = mine.MaxFatigue;
            magicka = mine.CurrentMagicka;
            maxMagicka = mine.MaxMagicka;
            rested = IsFullyRested(mine);
        }
        else
        {
            health = statusHealth;
            maxHealth = statusMaxHealth;
            fatigue = statusFatigue;
            maxFatigue = statusMaxFatigue;
            magicka = statusMagicka;
            maxMagicka = statusMaxMagicka;
            rested = fullyRested;
        }

        float healthNow = RestRatio(health, maxHealth);
        float fatigueNow = RestRatio(fatigue, maxFatigue);
        float magickaNow = RestRatio(magicka, maxMagicka);
        if (restShownHealth < 0f || Time.frameCount - restShownFrame > 5)
        {
            // First sight this rest: no easing
            restShownHealth = healthNow;
            restShownFatigue = fatigueNow;
            restShownMagicka = magickaNow;
        }
        else
        {
            float step = Time.unscaledDeltaTime * 0.35f;
            restShownHealth = Mathf.MoveTowards(restShownHealth, healthNow, step);
            restShownFatigue = Mathf.MoveTowards(restShownFatigue, fatigueNow, step);
            restShownMagicka = Mathf.MoveTowards(restShownMagicka, magickaNow, step);
        }
        restShownFrame = Time.frameCount;

        bool down = isDowned || isAwaitingRespawn;
        float centre = x + size * 0.5f;

        float faceSize = size * 0.5f;
        Texture2D face = GetFaceTexture();
        if (face != null)
        {
            Color old = GUI.color;
            if (down)
                GUI.color = new Color(0.4f, 0.4f, 0.4f, 1f);
            GUI.DrawTexture(new Rect(centre - faceSize * 0.5f, y, faceSize, faceSize), face, ScaleMode.ScaleToFit);
            GUI.color = old;
        }

        RestText(font, RestName(this), centre, y + size * 0.56f, size * 0.1f, size * 1.15f, Color.white);

        float barHeight = size * 0.075f;
        DrawRestBar(new Rect(x, y + size * 0.74f, size, barHeight), restShownHealth, new Color(0.85f, 0.15f, 0.15f));
        DrawRestBar(new Rect(x, y + size * 0.86f, size, barHeight), restShownFatigue, new Color(0.2f, 0.75f, 0.25f));
        DrawRestBar(new Rect(x, y + size * 0.98f, size, barHeight), restShownMagicka, new Color(0.25f, 0.4f, 0.95f));

        if (down)
            RestText(font, "DOWN", centre, y + size * 1.11f, size * 0.085f, size * 1.15f, new Color(1f, 0.35f, 0.35f, 1f));
        else if (rested)
            RestText(font, "RESTED", centre, y + size * 1.11f, size * 0.085f, size * 1.15f, new Color(0.6f, 1f, 0.6f, 1f));
    }

    private static float RestRatio(int current, int max)
    {
        return max > 0 ? Mathf.Clamp01(current / (float)max) : 0f;
    }

    private static void DrawRestBar(Rect r, float ratio, Color colour)
    {
        FillRect(r, new Color(0.17f, 0.17f, 0.17f, 1f));
        if (ratio > 0f)
            FillRect(new Rect(r.x, r.y, r.width * ratio, r.height), colour);
    }

    // Line of DFU lettering, centred at a point, given height, squeezed to fit its space
    private static void RestText(DaggerfallFont font, string text, float centreX, float y, float height, float room, Color colour)
    {
        if (string.IsNullOrEmpty(text))
            return;

        Vector2 scale = Vector2.one * (height / font.GlyphHeight);
        float width = font.CalculateTextWidth(text, scale) * scale.x;
        if (width > room && width > 0f)
        {
            scale *= room / width;
            width = font.CalculateTextWidth(text, scale) * scale.x;
        }

        font.DrawText(text, new Vector2(centreX - width * 0.5f, y), scale, colour);
    }
}
