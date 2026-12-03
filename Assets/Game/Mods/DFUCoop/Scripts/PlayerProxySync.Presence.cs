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

// Part of PlayerProxySync: death vote, plus "in menu" and talking indicators over players.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Death vote (see CoopWorldState): load the last co-op save instead of losing a character
    // ------------------------------------------------------------------

    private bool skipReviveRestore;
    private bool downedUntargeted;

    // Server: player back up because the whole world is reloading
    public void ServerClearDowned()
    {
        if (!isServer || !isDowned)
            return;

        // Only for a player without their own co-op save: stays in this world, barely alive
        reviveHealth = 1;
        isDowned = false;
    }

    // Local player: party voted to reload and this game is about to. Pending downed timer / revive
    // plans no longer matter.
    public void PrepareForDeathReload()
    {
        if (!isLocalPlayer)
            return;

        if (downedTimerCoroutine != null)
        {
            StopCoroutine(downedTimerCoroutine);
            downedTimerCoroutine = null;
        }

        if (isDowned)
            skipReviveRestore = true;
    }

    // ------------------------------------------------------------------
    // "In menu" label and talking indicator
    // ------------------------------------------------------------------

    [SyncVar] private bool inMenu;
    [SyncVar] private bool isSpeaking;

    private bool sentInMenu;
    private bool sentSpeaking;
    private float nextPresenceSend;

    private const float MenuLabelMaxDistance = 40f;
    private GUIStyle menuLabelStyle;

    // Tell others when this player opens/closes a window or starts/stops talking
    private void UpdatePresence()
    {
        bool menu = !AtHud();
        bool speaking = CoopVoiceChat.Instance != null && CoopVoiceChat.Instance.LocalSpeaking;
        if ((menu == sentInMenu && speaking == sentSpeaking) || Time.unscaledTime < nextPresenceSend)
            return;

        nextPresenceSend = Time.unscaledTime + 0.1f;
        sentInMenu = menu;
        sentSpeaking = speaking;
        CmdSetPresence(menu, speaking);
    }

    [Command]
    private void CmdSetPresence(bool menu, bool speaking)
    {
        inMenu = menu;
        isSpeaking = speaking;
    }

    // "IN MENU" over the heads of players with a window open
    private void DrawMenuLabels()
    {
        Camera cam = GameManager.Instance.MainCamera;
        if (cam == null)
            return;

        if (menuLabelStyle == null)
        {
            menuLabelStyle = new GUIStyle(GUI.skin.label);
            menuLabelStyle.alignment = TextAnchor.LowerCenter;
            menuLabelStyle.fontStyle = FontStyle.Bold;
            menuLabelStyle.wordWrap = false;
            menuLabelStyle.normal.textColor = Color.white;
        }

        int sightMask = Physics.DefaultRaycastLayers;
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0)
            sightMask &= ~(1 << playerLayer);

        GUI.depth = -1000;
        float scale = Mathf.Max(1f, Screen.height / 1080f);
        Vector3 eye = cam.transform.position;
        Rect view = new Rect(cam.rect.x * Screen.width, (1f - cam.rect.yMax) * Screen.height, cam.rect.width * Screen.width, cam.rect.height * Screen.height);
        // Retro mode draws the game in part of the screen (e.g. between Retro-Frame's side panels)
        if (DaggerfallUI.Instance.CustomScreenRect != null)
            view = DaggerfallUI.Instance.CustomScreenRect.Value;
        Color oldColor = GUI.color;

        for (int i = 0; i < remotePlayers.Count; i++)
        {
            PlayerProxySync p = remotePlayers[i];
            if (p == null || p.isLocalPlayer || !p.inMenu || p.isAwaitingRespawn)
                continue;

            Vector3 above = p.transform.position + Vector3.up * (ProxyHalfHeight * CoopSkins.SizeFactor(p.skinSize) + 0.3f);
            float distance = Vector3.Distance(eye, above);
            if (distance > MenuLabelMaxDistance)
                continue;

            // Game may render below screen resolution: position by viewport fractions
            Vector3 spot = CoopShoulderView.Viewport(cam, above);
            if (spot.z <= 0f || spot.x < 0f || spot.x > 1f || spot.y < 0f || spot.y > 1f)
                continue;

            // Not through walls
            RaycastHit hit;
            if (Physics.Linecast(eye, above, out hit, sightMask, QueryTriggerInteraction.Ignore)
                && hit.collider.GetComponentInParent<PlayerProxySync>() == null)
                continue;

            float sx = view.x + spot.x * view.width;
            float sy = view.y + (1f - spot.y) * view.height;

            // Daggerfall font, smaller with distance
            float labelHeight = Mathf.Lerp(20f, 10f, distance / MenuLabelMaxDistance) * scale;
            DrawDaggerfallText("IN MENU", sy - labelHeight * 1.2f, labelHeight, new Color(1f, 0.92f, 0.6f, 1f), sx);
        }

        GUI.color = oldColor;
    }

    // Small microphone icon, drawn by hand (game fonts have no such glyph)
    private static readonly string[] micShape =
    {
        "...####...",
        "..######..",
        "..######..",
        "..######..",
        "..######..",
        "..######..",
        "#.######.#",
        "#.######.#",
        "#..####..#",
        ".#......#.",
        "..######..",
        "....##....",
        "....##....",
        "..######..",
    };
    private static Texture2D micIcon;

    private static Texture2D GetMicIcon()
    {
        if (micIcon != null)
            return micIcon;

        int height = micShape.Length;
        int width = micShape[0].Length;
        Color32[] pixels = new Color32[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                // Texture rows run bottom to top
                bool solid = micShape[y][x] == '#';
                pixels[(height - 1 - y) * width + x] = new Color32(255, 255, 255, (byte)(solid ? 255 : 0));
            }
        }

        micIcon = new Texture2D(width, height, TextureFormat.ARGB32, false);
        micIcon.filterMode = FilterMode.Point;
        micIcon.wrapMode = TextureWrapMode.Clamp;
        micIcon.SetPixels32(pixels);
        micIcon.Apply(false);
        return micIcon;
    }

    // Mic icon under a player's status box while they talk
    private static void DrawSpeakingTab(Rect box, float size)
    {
        // Right side, next to the weapon tab
        float tab = size * 0.3f;
        Rect back = new Rect(box.xMax - tab, box.yMax, tab, tab);

        Texture2D mic = GetMicIcon();
        float micHeight = tab * 0.8f;
        float micWidth = micHeight * mic.width / mic.height;

        Color old = GUI.color;
        GUI.color = new Color(0.6f, 1f, 0.6f, 1f);
        GUI.DrawTexture(new Rect(back.center.x - micWidth * 0.5f, back.center.y - micHeight * 0.5f, micWidth, micHeight), mic, ScaleMode.StretchToFill);
        GUI.color = old;
    }
}
