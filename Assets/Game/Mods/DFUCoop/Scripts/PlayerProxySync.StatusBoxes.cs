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

// Part of PlayerProxySync: other players' portraits and bars at the top of the screen.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Player status boxes (top-center of the HUD, one per OTHER player)
    // ------------------------------------------------------------------

    [Header("Status boxes")]
    public bool showStatusBoxes = true;
    public float statusBoxSize = 50f;
    [Tooltip("With the Retro-Frame mod running: how far down the status boxes move (in 1080p pixels) and how much larger they are drawn.")]
    public float retroFrameBoxScale = 2f;
    private static bool retroFrameOn;
    private static float nextRetroFrameCheck;

    [Tooltip("Hold to free the mouse cursor (world keeps running, you stand still) so you can hover a status box.")]
    public KeyCode peekKey = KeyCode.LeftAlt;

    [SyncVar] private string statusName = "";
    [SyncVar] private int statusLevel;
    [SyncVar] private int statusHealth;
    [SyncVar] private int statusMaxHealth;
    [SyncVar] private int statusFatigue;
    [SyncVar] private int statusMaxFatigue;
    [SyncVar] private int statusMagicka;
    [SyncVar] private int statusMaxMagicka;
    [SyncVar] private string statusLocation = "";
    [SyncVar] private string statusFaceFile = "";
    [SyncVar] private int statusFaceIndex;
    [SyncVar] private string statusRace = "";
    [SyncVar] private string statusClass = "";

    private Texture2D faceTex;
    private string faceTexFile;
    private int faceTexIndex = -1;

    private static readonly List<PlayerProxySync> remotePlayers = new List<PlayerProxySync>();
    private static readonly List<PlayerProxySync> othersScratch = new List<PlayerProxySync>();

    private float nextStatusSend;
    private float nextStatusResend;
    private string lastStatusSig;
    private bool peekSession = false;
    private GUIStyle statusLabelStyle;
    private GUIStyle statusTipStyle;

    // --- sending (local player) ---

    private void UpdateStatusSync()
    {
        if (Time.unscaledTime < nextStatusSend)
            return;
        nextStatusSend = Time.unscaledTime + 0.25f;

        var pe = GameManager.Instance.PlayerEntity;
        if (pe == null)
            return;
        UpdateRestedSync(pe);
        UpdateInvisibleSync(pe);
        UpdateLeadershipSync(pe);

        UpdateInteractInfoSync(pe);

        string location = GetLocationText();
        string faceFile = "";
        if (pe.RaceTemplate != null)
            faceFile = (pe.Gender.ToString() == "Male") ? pe.RaceTemplate.PaperDollHeadsMale : pe.RaceTemplate.PaperDollHeadsFemale;
        string sig = faceFile + "|" + pe.FaceIndex + "|" + pe.Name + "|" + pe.Level + "|" + pe.CurrentHealth + "|" + pe.MaxHealth + "|" + pe.CurrentFatigue + "|"
            + pe.MaxFatigue + "|" + pe.CurrentMagicka + "|" + pe.MaxMagicka + "|" + location;
        string raceName = (pe.RaceTemplate != null) ? (pe.RaceTemplate.Name ?? "") : "";
        string className = (pe.Career != null) ? (pe.Career.Name ?? "") : "";
        sig += "|" + raceName + "|" + className;
        // Unchanged numbers are still sent every few seconds: a message that went missing (loading, a hitch)
        // would otherwise leave the others looking at old health until it changed again
        if (sig == lastStatusSig && Time.unscaledTime < nextStatusResend)
            return;
        lastStatusSig = sig;
        nextStatusResend = Time.unscaledTime + 3f;

        CmdUpdateStatus(pe.Name, pe.Level, pe.CurrentHealth, pe.MaxHealth, pe.CurrentFatigue, pe.MaxFatigue,
            pe.CurrentMagicka, pe.MaxMagicka, location, faceFile, pe.FaceIndex, raceName, className);
    }

    private static string GetLocationText()
    {
        var gps = GameManager.Instance.PlayerGPS;
        if (gps == null)
            return "";

        if (gps.HasCurrentLocation)
            return gps.CurrentLocation.Name + ", " + gps.CurrentRegionName;

        return gps.CurrentRegionName;
    }

    [Command]
    private void CmdUpdateStatus(string charName, int level, int health, int maxHealth, int fatigue, int maxFatigue,
        int magicka, int maxMagicka, string location, string faceFile, int faceIndex, string raceName, string className)
    {
        statusName = charName;
        statusLevel = level;
        statusHealth = health;
        statusMaxHealth = maxHealth;
        statusFatigue = fatigue;
        statusMaxFatigue = maxFatigue;
        statusMagicka = magicka;
        statusMaxMagicka = maxMagicka;
        statusLocation = location;
        statusFaceFile = faceFile;
        statusFaceIndex = faceIndex;
        statusRace = raceName;
        statusClass = className;
    }

    // --- peek: hold a key to free the cursor without pausing the world ---

    private void UpdatePeek()
    {
        bool held = Input.GetKey(peekKey);

        if (!peekSession)
        {
            if (held && showStatusBoxes && !realtimeSession && !restSession && !localPausingWindowOpen
                && AtHud() && !GameManager.IsGamePaused && CountOtherPlayers() > 0)
            {
                peekSession = true;
                realtimeSession = true;
                GameManager.Instance.PauseGame(true); // pause flags on = cursor free, input blocked
                ApplyRealtimeState();                 // ...but the clock keeps running
            }
            return;
        }

        if (held && AtHud())
            return;

        peekSession = false;
        if (AtHud())
        {
            realtimeSession = false;
            if (GameManager.IsGamePaused)
            {
                if (WorldPausedByOthers)
                    Time.timeScale = 0f;
                else
                    GameManager.Instance.PauseGame(false);
            }
        }
        // else: a window opened during peek; normal window handling takes over
    }

    private static int CountOtherPlayers()
    {
        int n = 0;
        for (int i = 0; i < remotePlayers.Count; i++)
        {
            if (remotePlayers[i] != null && !remotePlayers[i].isLocalPlayer)
                n++;
        }
        return n;
    }

    // --- drawing (local player's copy draws everyone else) ---

    void OnGUI()
    {
        if (!isLocalPlayer || Event.current.type != EventType.Repaint)
            return;

        // Party resting: rest view only (see RestView)
        if (CoopWorldState.Instance != null && CoopWorldState.Instance.SharedRestShowing)
        {
            // The resting player's rest window covers itself (see DrawRestViewOverWindow)
            if (!(DaggerfallUI.UIManager.TopWindow is DaggerfallWorkshop.Game.UserInterfaceWindows.DaggerfallRestWindow))
            {
                GUI.depth = -1000;
                DrawRestView(CoopWorldState.Instance);
            }
            return;
        }

        if (isDowned)
            DrawDownedOverlay();

        if (AtHud())
        {
            DrawMenuLabels();
            if (ShoulderOn)
                DrawShoulderHud();
        }

        if (!showStatusBoxes)
        {
            PopupText.CoopTopOffset = 0f;
            return;
        }

        othersScratch.Clear();
        for (int i = 0; i < remotePlayers.Count; i++)
        {
            PlayerProxySync p = remotePlayers[i];
            if (p != null && !p.isLocalPlayer)
                othersScratch.Add(p);
        }
        if (othersScratch.Count == 0)
        {
            PopupText.CoopTopOffset = 0f;
            return;
        }
        if (!AtHud())
            return;

        othersScratch.Sort((a, b) => a.netId.CompareTo(b.netId));

        GUI.depth = -1000;

        float scale = Mathf.Max(1f, Screen.height / 1080f);
        // Larger boxes next to Retro-Frame's large portrait
        if (Time.unscaledTime >= nextRetroFrameCheck)
        {
            nextRetroFrameCheck = Time.unscaledTime + 3f;
            retroFrameOn = CoopMods.IsRunning("Retro-Frame");
        }
        float size = statusBoxSize * scale * (retroFrameOn ? retroFrameBoxScale : 1f);
        float gap = 6f * scale;
        float total = othersScratch.Count * size + (othersScratch.Count - 1) * gap;
        float x = (Screen.width - total) * 0.5f;
        float y = 4f * scale;

        // The game's message rows (chat, whistles, notices) start under the boxes and their weapon tabs, not
        // across the faces
        PushMessagesBelow(y + size * 1.3f + 4f * scale);

        if (statusLabelStyle == null)
        {
            statusLabelStyle = new GUIStyle(GUI.skin.label);
            statusLabelStyle.alignment = TextAnchor.MiddleCenter;
            statusLabelStyle.fontStyle = FontStyle.Bold;
            statusLabelStyle.normal.textColor = Color.white;

            statusTipStyle = new GUIStyle(GUI.skin.label);
            statusTipStyle.alignment = TextAnchor.UpperLeft;
            statusTipStyle.normal.textColor = Color.white;
            statusTipStyle.wordWrap = false;
        }

        // Without Retro-Frame (which brings its own portrait): this player's own portrait, top left - in the
        // empty side margin of a retro-mode picture if there is one, so it keeps off the game's message lines
        if (!retroFrameOn)
        {
            float ownX = 4f * scale;
            Rect view = DaggerfallUI.Instance.CustomScreenRect != null ? DaggerfallUI.Instance.CustomScreenRect.Value : new Rect(0f, 0f, 0f, 0f);
            if (view.x > size + 8f * scale)
                ownX = (view.x - size) * 0.5f;
            DrawStatusBox(new Rect(ownX, y, size, size), this, size);
        }

        Vector2 mouse = Event.current.mousePosition;
        PlayerProxySync hovered = null;
        Rect hoveredRect = new Rect();

        for (int i = 0; i < othersScratch.Count; i++)
        {
            Rect box = new Rect(x, y, size, size);
            DrawStatusBox(box, othersScratch[i], size);
            if (box.Contains(mouse))
            {
                hovered = othersScratch[i];
                hoveredRect = box;
            }
            x += size + gap;
        }

        if (hovered != null && Cursor.visible)
            DrawStatusTooltip(hoveredRect, hovered, scale);
    }

    // Start the HUD's message rows at this screen height (see PopupText.CoopTopOffset, in the HUD's own units)
    private static void PushMessagesBelow(float screenY)
    {
        DaggerfallHUD hud = DaggerfallUI.HasInstance ? DaggerfallUI.Instance.DaggerfallHUD : null;
        if (hud == null || hud.NativePanel == null || hud.NativePanel.LocalScale.y <= 0f)
            return;
        PopupText.CoopTopOffset = Mathf.Max(0f, (screenY - hud.NativePanel.Rectangle.y) / hud.NativePanel.LocalScale.y - 4f);
    }

    // Downed player's view: world desaturates under a warning
    private bool downedGreyscaleOn;
    private float downedSince;

    private void DrawDownedOverlay()
    {
        GUI.depth = -900;
        FillRect(new Rect(0, 0, Screen.width, Screen.height), new Color(0.3f, 0.3f, 0.3f, 0.4f));

        // Familiars aren't dying, just out of the fight for a while
        string[] lines = downedLines;
        bool waitingForever = !CoopFamiliar.Active && CoopRules.Permadeath == CoopRules.PermadeathNo;
        if (waitingForever)
            lines = waitingLines;
        if (CoopFamiliar.Active)
        {
            int left = Mathf.Max(0, Mathf.CeilToInt(CoopFamiliar.RespawnSeconds - (Time.time - downedSince)));
            familiarLines[2] = left.ToString();
            lines = familiarLines;
        }

        float height = Screen.height * 0.065f;
        float y = Screen.height * 0.2f;
        foreach (string line in lines)
        {
            DrawDaggerfallText(line, y, height, new Color(0.85f, 0.05f, 0.05f, 1f));
            y += height * 1.35f;
        }

        // Time left for a revive
        if (!CoopFamiliar.Active && !waitingForever)
        {
            int left = Mathf.CeilToInt(DownedSeconds - (Time.time - downedSince));
            if (left > 0)
                DrawDaggerfallText(left.ToString(), y + height * 0.4f, height * 1.6f, new Color(0.95f, 0.85f, 0.85f, 1f));
        }
    }

    private static readonly string[] downedLines = { "YOU ARE", "APPROACHING", "YOUR DEATH" };
    private static readonly string[] waitingLines = { "YOU ARE", "DOWN", "WAIT FOR HELP" };
    private static readonly string[] familiarLines = { "YOU WILL", "RETURN IN", "" };

    // One centred line in Daggerfall's font with drop shadow, shrunk to fit the screen
    public static void DrawDaggerfallText(string text, float y, float height, Color colour, float centreX = -1f)
    {
        DaggerfallFont font = DaggerfallUI.DefaultFont;
        if (font == null || string.IsNullOrEmpty(text))
            return;

        // Font measures at scale 1 regardless of the scale given
        Vector2 scale = Vector2.one * (height / font.GlyphHeight);
        float width = font.CalculateTextWidth(text, scale) * scale.x;
        float room = Screen.width * 0.9f;
        if (width > room)
        {
            scale *= room / width;
            width = font.CalculateTextWidth(text, scale) * scale.x;
        }

        float shadow = Mathf.Max(1f, scale.y * 0.5f);
        float middle = centreX >= 0f ? centreX : Screen.width * 0.5f;
        font.DrawText(text, new Vector2(middle - width * 0.5f, y), scale, colour, Color.black, new Vector2(shadow, shadow));
    }

    // True greyscale via DFU's post-processing volume. With post-processing off this does nothing; the
    // grey wash in DrawDownedOverlay is the fallback.
    private void SetDownedGreyscale(bool on)
    {
        if (on == downedGreyscaleOn)
            return;
        downedGreyscaleOn = on;

        try
        {
            PostProcessVolume volume = GameManager.Instance.PostProcessVolume;
            if (volume == null || volume.profile == null)
                return;

            ColorGrading grading;
            if (!volume.profile.TryGetSettings(out grading))
            {
                if (!on)
                    return;
                grading = volume.profile.AddSettings<ColorGrading>();
                grading.gradingMode.Override(GradingMode.LowDefinitionRange);
            }

            grading.enabled.Override(on);
            grading.saturation.Override(on ? -100f : 0f);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[PlayerProxySync] Could not change screen saturation: " + e.Message);
        }
    }

    // Remote player's head from DFU's paperdoll head CIF (reload only on change)
    private Texture2D GetFaceTexture()
    {
        // Familiar portrait = the creature
        if (familiarKind != 0)
            return CoopFamiliar.Portrait(familiarKind);

        if (string.IsNullOrEmpty(statusFaceFile))
            return null;

        if (faceTexFile != statusFaceFile || faceTexIndex != statusFaceIndex)
        {
            faceTexFile = statusFaceFile;
            faceTexIndex = statusFaceIndex;
            try
            {
                var data = ImageReader.GetImageData(statusFaceFile, statusFaceIndex, 0, true, true);
                faceTex = data.texture;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[PlayerProxySync] Could not load face " + statusFaceFile + " #" + statusFaceIndex + ": " + e.Message);
                faceTex = null;
            }
        }

        return faceTex;
    }

    private static void FillRect(Rect r, Color c)
    {
        Color old = GUI.color;
        GUI.color = c;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = old;
    }

    // Grey face, shown from death until the new character arrives
    private Texture2D greyFaceTex;
    private Texture2D greyFaceSource;

    private Texture2D GetGreyFaceTexture(Texture2D face)
    {
        if (face == null)
            return null;
        if (greyFaceSource == face)
            return greyFaceTex;

        greyFaceSource = face;
        greyFaceTex = null;
        try
        {
            Color32[] pixels = face.GetPixels32();
            for (int i = 0; i < pixels.Length; i++)
            {
                byte grey = (byte)(pixels[i].r * 0.3f + pixels[i].g * 0.59f + pixels[i].b * 0.11f);
                pixels[i] = new Color32(grey, grey, grey, pixels[i].a);
            }

            greyFaceTex = new Texture2D(face.width, face.height, TextureFormat.ARGB32, false);
            greyFaceTex.filterMode = face.filterMode;
            greyFaceTex.SetPixels32(pixels);
            greyFaceTex.Apply(false);
        }
        catch (System.Exception e)
        {
            // Unreadable texture; DrawStatusBox darkens the normal face instead
            Debug.LogWarning("[PlayerProxySync] Could not make a grey face: " + e.Message);
        }

        return greyFaceTex;
    }

    private void DrawStatusBox(Rect box, PlayerProxySync p, float size)
    {
        // Face (placeholder: coloured square with initial until the real face texture loads)
        float faceSize = size * 0.52f;
        Rect face = new Rect(box.x + (size - faceSize) * 0.5f, box.y + size * 0.06f, faceSize, faceSize);
        string name = p.statusName ?? "";
        int hash = name.GetHashCode();
        Color faceColor = Color.HSVToRGB(((hash & 0xFF) / 255f), 0.45f, 0.6f);
        Texture2D faceTexture = p.GetFaceTexture();
        if (faceTexture != null)
        {
            // No backing: face drawn straight over the game view
            Texture2D greyFace = p.isAwaitingRespawn ? p.GetGreyFaceTexture(faceTexture) : null;
            Color oldColor = GUI.color;
            if (p.isAwaitingRespawn && greyFace == null)
                GUI.color = new Color(0.35f, 0.35f, 0.35f, 1f);
            else if (p.isDowned)
            {
                // Downed: face pulses between its colours and faded red
                float pulse = Mathf.PingPong(Time.unscaledTime * 2f, 1f);
                GUI.color = Color.Lerp(Color.white, new Color(1f, 0.12f, 0.12f, 0.45f), pulse);
            }
            GUI.DrawTexture(face, greyFace != null ? greyFace : faceTexture, ScaleMode.ScaleToFit);
            GUI.color = oldColor;
        }
        else
        {
            FillRect(face, faceColor);
            statusLabelStyle.fontSize = Mathf.RoundToInt(faceSize * 0.7f);
            GUI.Label(face, name.Length > 0 ? name.Substring(0, 1).ToUpper() : "?", statusLabelStyle);
        }

        // Health / stamina / magicka
        float bx = box.x + size * 0.08f;
        float bw = size * 0.84f;
        float bh = size * 0.08f;
        DrawBar(new Rect(bx, box.y + size * 0.66f, bw, bh), p.statusHealth, p.statusMaxHealth, new Color(0.85f, 0.15f, 0.15f));
        DrawBar(new Rect(bx, box.y + size * 0.77f, bw, bh), p.statusFatigue, p.statusMaxFatigue, new Color(0.2f, 0.75f, 0.25f));
        DrawBar(new Rect(bx, box.y + size * 0.88f, bw, bh), p.statusMagicka, p.statusMaxMagicka, new Color(0.25f, 0.4f, 0.95f));

        // Under the box: held weapon, and a mic while talking
        if (p.heldWeapon != 0)
            DrawWeaponTab(box, size, p.heldWeapon);
        if (p.isSpeaking)
            DrawSpeakingTab(box, size);
    }

    private static void DrawBar(Rect r, int current, int max, Color color)
    {
        FillRect(r, new Color(0.15f, 0.15f, 0.15f, 0.9f));
        float ratio = max > 0 ? Mathf.Clamp01(current / (float)max) : 0f;
        if (ratio > 0f)
            FillRect(new Rect(r.x, r.y, r.width * ratio, r.height), color);
    }

    private void DrawStatusTooltip(Rect box, PlayerProxySync p, float scale)
    {
        DaggerfallFont font = DaggerfallUI.DefaultFont;
        if (font == null)
            return;

        // Small, in the game's own lettering
        string[] lines = { p.statusName ?? "", "Level " + p.statusLevel, p.statusLocation ?? "" };
        Color[] colours = { new Color(1f, 0.92f, 0.6f, 1f), Color.white, new Color(0.8f, 0.8f, 0.8f, 1f) };
        float lineHeight = 11f * scale;
        Vector2 fontScale = Vector2.one * (lineHeight / font.GlyphHeight);
        float widest = 0f;
        foreach (string line in lines)
            widest = Mathf.Max(widest, font.CalculateTextWidth(line, fontScale) * fontScale.x);

        float pad = 5f * scale;
        float step = lineHeight * 1.3f;
        float w = widest + pad * 2f;
        float h = step * lines.Length - (step - lineHeight) + pad * 2f;
        float x = Mathf.Clamp(box.center.x - w * 0.5f, 2f, Screen.width - w - 2f);
        Rect tip = new Rect(x, box.yMax + box.height * 0.3f + 4f * scale, w, h);    // below the tabs under the box

        FillRect(tip, new Color(0f, 0f, 0f, 0.85f));
        float shadow = Mathf.Max(1f, fontScale.y * 0.5f);
        for (int i = 0; i < lines.Length; i++)
            font.DrawText(lines[i], new Vector2(tip.x + pad, tip.y + pad + i * step), fontScale, colours[i], Color.black, new Vector2(shadow, shadow));
    }
}
