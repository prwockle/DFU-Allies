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

// Part of PlayerProxySync: players as solid bodies.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Solid players: can be bumped into, stood on, and hit by arrows and spells
    // (which stop there harmlessly)
    // ------------------------------------------------------------------

    [Tooltip("Other players block movement, melee swings, arrows and spells instead of being walked and shot through.")]
    public bool solidPlayers = true;

    // Player height in their own game: changes with crouch, mount or size
    [SyncVar] private float bodyHeight = 1.8f;

    private float sentBodyHeight;
    private float nextBodyHeightSend;

    private GameObject bodyRoot;
    private CapsuleCollider bodyCapsule;
    private BoxCollider bodyHead;
    private Vector3 lastBodyPosition;

    // Transform of the player with this netId, if present
    public static Transform TransformOf(uint playerNetId)
    {
        NetworkIdentity identity;
        if (NetworkIdentity.spawned.TryGetValue(playerNetId, out identity) && identity != null)
            return identity.transform;
        return null;
    }

    // Local player: keep others' copy of this player's height current
    private void UpdateBodyHeight()
    {
        CharacterController me = GameManager.Instance.PlayerController;
        if (me == null || Mathf.Abs(me.height - sentBodyHeight) < 0.03f || Time.unscaledTime < nextBodyHeightSend)
            return;

        nextBodyHeightSend = Time.unscaledTime + 0.1f;
        sentBodyHeight = me.height;
        CmdSetBodyHeight(me.height);
    }

    [Command]
    private void CmdSetBodyHeight(float height)
    {
        bodyHeight = Mathf.Clamp(height, 0.3f, 6f);
    }

    // Every other player's proxy: a body of their size where they stand
    private void UpdateBody()
    {
        CharacterController me = GameManager.HasInstance ? GameManager.Instance.PlayerController : null;
        // Familiars neither block nor are blocked
        if (!solidPlayers || me == null || isDowned || isAwaitingRespawn || familiarKind != 0 || CoopFamiliar.Active)
        {
            if (bodyRoot != null && bodyRoot.activeSelf)
                bodyRoot.SetActive(false);
            return;
        }

        if (bodyRoot == null)
        {
            // Capsule to slide around, flat top to stand on. Starts disabled: players arriving inside each other
            // (load, spawn point) pass through until they separate.
            bodyRoot = new GameObject("Body");
            bodyRoot.transform.SetParent(transform, false);
            bodyCapsule = bodyRoot.AddComponent<CapsuleCollider>();
            bodyHead = bodyRoot.AddComponent<BoxCollider>();
            bodyRoot.SetActive(false);
            lastBodyPosition = transform.position;
        }

        float radius = me.radius;
        float height = Mathf.Max(bodyHeight, radius * 2f);
        if (!Mathf.Approximately(bodyCapsule.height, height) || !Mathf.Approximately(bodyCapsule.radius, radius))
        {
            bodyCapsule.radius = radius;
            bodyCapsule.height = height;
            bodyHead.size = new Vector3(radius * 1.4f, 0.1f, radius * 1.4f);
            bodyHead.center = new Vector3(0f, height * 0.5f - 0.05f, 0f);
        }

        Vector3 moved = transform.position - lastBodyPosition;
        lastBodyPosition = transform.position;

        Vector3 apart = me.transform.position - transform.position;
        float horizontal = new Vector2(apart.x, apart.z).magnitude;
        float reach = radius + me.radius;
        float theirTop = transform.position.y + height * 0.5f;
        float theirFeet = theirTop - height;
        float myFeet = me.transform.position.y - me.height * 0.5f;
        float myTop = myFeet + me.height;
        float overlap = Mathf.Min(myTop, theirTop) - Mathf.Max(myFeet, theirFeet);

        if (!bodyRoot.activeSelf)
        {
            if (overlap <= 0f || horizontal > reach + 0.05f)
                bodyRoot.SetActive(true);
            return;
        }

        // Standing on this player's head: move with them and rise when they stand up
        if (horizontal < reach * 0.75f && myFeet > theirTop - 0.45f && myFeet < theirTop + 0.12f)
        {
            Vector3 carry = new Vector3(moved.x, 0f, moved.z);
            if (myFeet < theirTop)
                carry.y = theirTop - myFeet + 0.01f;
            if (carry.sqrMagnitude > 0f && carry.sqrMagnitude < 4f)
                me.Move(carry);
            return;
        }

        // Deep overlap (teleport, connection hiccup): let them separate without a shove
        if (overlap > 0.45f && horizontal < reach * 0.5f)
            bodyRoot.SetActive(false);
    }
}
