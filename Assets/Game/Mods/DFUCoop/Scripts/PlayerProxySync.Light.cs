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

// Part of PlayerProxySync: carried light and Light spell candle.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Torch sync
    // ------------------------------------------------------------------

    [Command]
    private void CmdUpdateTorchState(bool enabled, float range, float intensity, Color32 colour, bool candle)
    {
        torchEnabled = enabled;
        torchRange = range;
        torchIntensity = intensity;
        torchColour = colour;
        candleLit = candle;
    }

    private bool sentTorchOn;
    private float sentTorchRange, sentTorchIntensity, nextTorchSend, nextCandleLook;
    private Color32 sentTorchColour;
    private bool sentCandle, seenCandle;

    private void OnTorchStateChanged(bool oldVal, bool newVal)
    {
        UpdateHeldLight();
    }

    // Another player's torch/candle/lantern: a light on their proxy, on while theirs is. (Own proxy stays
    // dark - they have the real one.) The light object is disabled in the prefab, so toggle the object,
    // not just the component.
    private void UpdateHeldLight()
    {
        bool theirs = !isLocalPlayer && !hasAuthority && !isAwaitingRespawn;
        UpdateCandleCopy(theirs && candleLit);
        UpdateHeldFlatCopy(theirs && torchEnabled && familiarKind == 0 && !isDowned);

        if (proxyTorchLight == null)
            return;

        bool on = torchEnabled && theirs;
        if (proxyTorchLight.gameObject.activeSelf != on)
            proxyTorchLight.gameObject.SetActive(on);
        if (!on)
            return;

        // Sprites are flat cards facing the viewer: a light inside the card's plane only catches it edge-on
        // (dark above the waist). Held at chest height, slightly in front of the card towards this camera,
        // it lights the whole figure.
        Camera viewer = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
        if (viewer != null)
        {
            Vector3 toViewer = viewer.transform.position - transform.position;
            toViewer.y = 0f;
            Vector3 front = toViewer.sqrMagnitude > 0.01f ? toViewer.normalized : transform.forward;
            proxyTorchLight.transform.position = transform.position + Vector3.up * torchLightRaise + front * torchLightForward;
        }
        proxyTorchLight.enabled = true;
        proxyTorchLight.color = new Color32(torchColour.r, torchColour.g, torchColour.b, 255);
        if (torchRange > 0f)
            proxyTorchLight.range = torchRange;
        if (torchIntensity > 0f)
            proxyTorchLight.intensity = torchIntensity;
    }

    // ------------------------------------------------------------------
    // Held light, visible to others: the item's own dropped-item picture (torch, lantern, candle) at their
    // side, hand height, while it burns
    // ------------------------------------------------------------------

    // Archive << 16 | record of the lit light source picture; 0 = nothing in hand
    [SyncVar] private int heldFlat;
    private int sentHeldFlat = -1;
    private GameObject heldFlatCopy;
    private int shownHeldFlat;

    const float heldFlatSide = 0.38f;       // to their right
    const float heldFlatRaise = 0.35f;      // above body centre: hand held out at chest height
    const float heldFlatForward = 0.15f;

    // Local player, with the rest of the torch state
    private void UpdateHeldFlatSync(bool lightOn)
    {
        int flat = 0;
        DaggerfallUnityItem item = lightOn ? GameManager.Instance.PlayerEntity.LightSource : null;
        if (item != null && item.WorldTextureArchive > 0)
            flat = (item.WorldTextureArchive << 16) | (item.WorldTextureRecord & 0xffff);
        if (flat == sentHeldFlat)
            return;
        sentHeldFlat = flat;
        CmdSetHeldFlat(flat);
    }

    [Command]
    private void CmdSetHeldFlat(int flat)
    {
        heldFlat = flat;
    }

    private void UpdateHeldFlatCopy(bool show)
    {
        int flat = show ? heldFlat : 0;
        if (flat != shownHeldFlat)
        {
            if (heldFlatCopy != null)
                Destroy(heldFlatCopy);
            heldFlatCopy = null;
            shownHeldFlat = flat;
            if (flat != 0)
            {
                try
                {
                    heldFlatCopy = GameObjectHelper.CreateDaggerfallBillboardGameObject(flat >> 16, flat & 0xffff, transform);
                    heldFlatCopy.name = "HeldLight";
                    foreach (Collider collider in heldFlatCopy.GetComponentsInChildren<Collider>())
                        Destroy(collider);
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[PlayerProxySync] No picture for a held light (" + (flat >> 16) + "_" + (flat & 0xffff) + "): " + e.Message);
                    heldFlatCopy = null;
                }
            }
        }

        if (heldFlatCopy != null)
            heldFlatCopy.transform.position = transform.position + transform.right * heldFlatSide
                + transform.forward * heldFlatForward + Vector3.up * heldFlatRaise;
    }

    // Another player's torch light position: above body centre, in front of their sprite
    const float torchLightRaise = 0.35f;
    const float torchLightForward = 0.6f;

    // Light spell candle, same as the one DFU floats in front of its caster
    private void UpdateCandleCopy(bool lit)
    {
        if (!lit)
        {
            if (candleCopy != null)
                Destroy(candleCopy);
            candleCopy = null;
            return;
        }

        if (candleCopy != null)
            return;

        GameObject prefab = Resources.Load<GameObject>("MagicCandle");
        if (prefab == null)
            return;
        Vector3 position = transform.position + transform.forward * 1.4f + Vector3.up * 0.45f;
        candleCopy = Instantiate(prefab, position, Quaternion.identity, transform);
    }

    private void OnTorchRangeChanged(float oldVal, float newVal)
    {
        if (proxyTorchLight != null)
            proxyTorchLight.range = newVal;
    }

    private void OnTorchIntensityChanged(float oldVal, float newVal)
    {
        if (proxyTorchLight != null)
            proxyTorchLight.intensity = newVal;
    }
}
