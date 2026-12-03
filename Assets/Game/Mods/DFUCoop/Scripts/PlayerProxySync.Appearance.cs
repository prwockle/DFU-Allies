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

// Part of PlayerProxySync: skin choice, size, colours and animation.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Skin (character appearance)
    // ------------------------------------------------------------------

    [SyncVar(hook = nameof(OnSkinKeyChanged))]
    private int skinKey = -1;

    public int SkinKey => skinKey;

    // ------------------------------------------------------------------
    // Familiars (see CoopFamiliar): which kind this player is, if any
    // ------------------------------------------------------------------

    [SyncVar(hook = nameof(OnFamiliarKindChanged))] private byte familiarKind;

    // Some creatures drawn bigger/wider than their body (see CoopFamiliar.Breed.SpriteScale)
    private void OnFamiliarKindChanged(byte oldValue, byte newValue)
    {
        ApplySkinSize();
    }

    public byte FamiliarKind => familiarKind;

    public void RequestFamiliarKind(byte kind)
    {
        if (isLocalPlayer)
            CmdSetFamiliarKind(kind);
    }

    [Command]
    private void CmdSetFamiliarKind(byte kind)
    {
        familiarKind = kind;
    }

    // Familiar attacks bypass DFU weapons, so nothing else tells other games to play them
    public void ShowAttack()
    {
        if (isLocalPlayer)
            LocalTriggerAction((byte)MobileStates.PrimaryAttack);
    }


    // ------------------------------------------------------------------
    // Proximity voice chat (CoopVoiceChat maps UniVoice peer IDs to proxies with this)
    // ------------------------------------------------------------------

    [SyncVar] private int voicePeerId = -1;
    public int VoicePeerId => voicePeerId;

    public void RequestSetVoicePeerId(int id)
    {
        if (!isLocalPlayer)
            return;
        CmdSetVoicePeerId(id);
    }

    [Command]
    private void CmdSetVoicePeerId(int id)
    {
        voicePeerId = id;
    }

    private DaggerfallMobileUnit skinUnit;
    private MeshRenderer capsuleRenderer;
    private MobileStates lastSkinState = (MobileStates)(-1);
    private FPSSpellCasting localSpellCasting;

    private const float ActionHoldSeconds = 0.5f;
    private const float RangedHoldSeconds = 1.2f;
    private MobileStates actionState;
    private float actionStateUntil = -1f;

    private void OnLocalSpellRelease()
    {
        if (!isLocalPlayer)
            return;

        SkinEntry entry = ShownSkin();
        MobileStates state = CoopSkins.HasSpellAnimation(entry) ? MobileStates.Spell : MobileStates.PrimaryAttack;
        LocalTriggerAction((byte)state);
    }

    // Local player's own action: the others get it by RPC, this copy (which casts the player's shadow) plays it here
    private void LocalTriggerAction(byte state)
    {
        ApplyAction(state);
        CmdTriggerAction(state);
    }

    [Command]
    private void CmdTriggerAction(byte state)
    {
        RpcTriggerAction(state);
    }

    [ClientRpc(includeOwner = false)]
    private void RpcTriggerAction(byte state)
    {
        ApplyAction(state);
    }

    private void ApplyAction(byte state)
    {
        bowHeldUntil = -1f; // releasing a held bow continues from the held frame
        actionState = (MobileStates)state;

        // Bow shot is longer than a swing; the unit returns to idle by itself
        bool ranged = actionState == MobileStates.RangedAttack1 || actionState == MobileStates.RangedAttack2;
        actionStateUntil = Time.unscaledTime + (ranged ? RangedHoldSeconds : ActionHoldSeconds);
    }

    // Bow drawn and held (see UpdateWeaponAttackTrigger). Timeout only covers a lost release message;
    // DFU lowers a held bow after a few seconds anyway.
    private const float BowHeldMaxSeconds = 30f;
    private float bowHeldUntil = -1f;

    private void LocalBowHeld(bool held)
    {
        bowHeldUntil = held ? Time.unscaledTime + BowHeldMaxSeconds : -1f;
        CmdSetBowHeld(held);
    }

    [Command]
    private void CmdSetBowHeld(bool held)
    {
        RpcSetBowHeld(held);
    }

    [ClientRpc(includeOwner = false)]
    private void RpcSetBowHeld(bool held)
    {
        bowHeldUntil = held ? Time.unscaledTime + BowHeldMaxSeconds : -1f;
    }

    // Local player: pick (or randomize) a skin and tell the server
    public void RequestSkin(int key)
    {
        if (!isLocalPlayer)
            return;
        CmdSetSkin(key);
    }

    [Command]
    private void CmdSetSkin(int key)
    {
        skinKey = CoopSkins.Get(key) != null ? key : CoopSkins.RandomKey();
    }

    // Mounted. With Daggerfall Enemy Expansion, stock human skins show as its horse riders
    // (see CoopSkins.RiderFor); other skins unchanged.
    [SyncVar(hook = nameof(OnMountedChanged))] private bool mounted;
    private bool sentMounted;

    private void OnMountedChanged(bool oldValue, bool newValue)
    {
        ApplySkin(skinKey);
    }

    [Command]
    private void CmdSetMounted(bool value)
    {
        mounted = value;
    }

    // Local player: announce mounting/dismounting
    private void UpdateMounted()
    {
        TransportManager transport = GameManager.Instance.TransportManager;
        bool now = transport != null && transport.TransportMode == TransportModes.Horse && !CoopFamiliar.Active;
        if (now == sentMounted)
            return;
        sentMounted = now;
        CmdSetMounted(now);
    }

    // Skin shown now: own, or its rider while mounted
    private SkinEntry ShownSkin()
    {
        SkinEntry entry = CoopSkins.Get(skinKey);
        if (mounted)
        {
            SkinEntry rider = CoopSkins.RiderFor(entry);
            if (rider != null)
                return rider;
        }
        return entry;
    }

    private void OnSkinKeyChanged(int oldValue, int newValue)
    {
        ApplySkin(newValue);
    }

    // Player size (see CoopSkins.SizeFactor)
    [SyncVar(hook = nameof(OnSkinSizeChanged))]
    private byte skinSize = CoopSkins.SizeMedium;

    public byte SkinSize => skinSize;

    public void RequestSkinSize(byte size)
    {
        if (!isLocalPlayer)
            return;
        CmdSetSkinSize(size);
    }

    [Command]
    private void CmdSetSkinSize(byte size)
    {
        skinSize = size;
    }

    private void OnSkinSizeChanged(byte oldValue, byte newValue)
    {
        ApplySkinSize();
    }

    // DaggerfallMobileUnit drives the skin's own transform (resizes per frame), so scale a parent instead.
    private Transform skinRoot;

    private void ApplySkinSize()
    {
        float factor = CoopSkins.SizeFactor(skinSize);

        // Size = real player height too: stance, eye level, clearance
        if (isLocalPlayer && realPlayerTransform != null)
        {
            PlayerHeightChanger heightChanger = realPlayerTransform.GetComponent<PlayerHeightChanger>();
            // (Possessed body keeps its own height regardless of skin size - see CoopFamiliar.Possession)
            if (heightChanger != null)
            {
                bool possessing = CoopFamiliar.BodyHeightScale > 0f;
                heightChanger.CoopSetHeightScale(possessing ? CoopFamiliar.BodyHeightScale : factor);

                // Eyes where the creature's are, if its breed says (the boar's are low)
                CoopFamiliar.Breed own = !possessing && familiarKind != 0 ? CoopFamiliar.Get(familiarKind) : null;
                heightChanger.CoopSetEyeLevel(own != null ? own.EyeLevel : 0f);
            }
        }

        if (skinRoot == null)
            return;

        // Proxy sits at body centre, which already moves with height; just scale the sprite around it
        CoopFamiliar.Breed breed = familiarKind != 0 ? CoopFamiliar.Get(familiarKind) : null;
        float look = factor * (breed != null ? breed.SpriteScale : 1f);
        skinRoot.localScale = new Vector3(look, look, look);
        if (skinUnit != null)
            skinUnit.CoopWidthScale = breed != null ? breed.SpriteWidth : 1f;
    }

    // Ground the sprite. Heights differ; centring on the body sinks tall creatures' feet and floats short
    // ones. Matches how DFU stands its creatures: sprite bottom at body bottom. Familiars fly; stay centred.
    private void UpdateSkinFooting()
    {
        if (skinUnit == null || skinRoot == null)
            return;

        // Don't move the sprite's own object: the game moves it every frame to keep feet still across frames
        // of different heights (moving it here too caused jitter). Lift the parent instead.
        float lift = 0f;
        CoopFamiliar.Breed breed = familiarKind != 0 ? CoopFamiliar.Get(familiarKind) : null;
        // (Possessed body: by whether that creature flies)
        bool possessedWalker = familiarKind == CoopFamiliar.KindPossessed && skinUnit.Enemy.Behaviour != MobileBehaviour.Flying
            && skinUnit.Enemy.Behaviour != MobileBehaviour.Spectral;
        if (familiarKind == 0 || (breed != null && breed.Walks) || possessedWalker)
        {
            float factor = Mathf.Max(0.01f, skinRoot.localScale.y);
            float spriteHeight = skinUnit.GetSize().y;
            if (spriteHeight > 0.1f)
                lift = spriteHeight * factor * 0.5f - bodyHeight * 0.5f + skinGroundOffset;
        }

        if (!Mathf.Approximately(skinRoot.localPosition.y, lift))
            skinRoot.localPosition = new Vector3(0f, lift, 0f);

        // What a possessed body is drawn at, to compare with what the creature was drawn at (see TakeBody)
        if (familiarKind == CoopFamiliar.KindPossessed && skinKey != possessedLoggedKey)
        {
            possessedLoggedKey = skinKey;
            possessedLogs = 0;
            possessedLoggedState = (MobileStates)(-1);
        }
        if (familiarKind == CoopFamiliar.KindPossessed && possessedLogs < 10 && skinUnit.EnemyState != possessedLoggedState)
        {
            possessedLoggedState = skinUnit.EnemyState;
            possessedLogs++;
            Vector3 drawn = skinUnit.transform.lossyScale;
            Debug.Log($"[PlayerProxySync] Possessed body of skin {skinKey} ({StatusName}) drawn {drawn.x:0.00} x {drawn.y:0.00} m in state {skinUnit.EnemyState}"
                + $" (idle record {skinUnit.GetSize().x:0.00} x {skinUnit.GetSize().y:0.00}, root scale {skinRoot.localScale.x:0.00}, width scale {skinUnit.CoopWidthScale:0.00}, skin size {skinSize}, body {bodyHeight:0.00} m).");
        }
    }

    private MobileStates possessedLoggedState = (MobileStates)(-1);
    private int possessedLogs;
    private int possessedLoggedKey = -2;

    [Tooltip("Raises (or, negative, lowers) every player's sprite from where its feet meet the ground, in metres.")]
    public float skinGroundOffset = 0f;

    // This character's last skin and size, re-applied on joining
    private void RestoreSavedAppearance()
    {
        int savedSkin = CoopSkins.LoadSavedSkin();
        if (savedSkin >= 0)
            CmdSetSkin(savedSkin);

        byte savedSize = CoopSkins.LoadSavedSize();
        if (savedSize != CoopSkins.SizeMedium)
            CmdSetSkinSize(savedSize);

        Color32[] savedTints = CoopSkinTint.LoadSaved();
        if (CoopSkinTint.Any(savedTints))
            RequestSkinTints(savedTints);

        // Real height must match from the start: nothing above runs the size hook for a medium player, and
        // the player object may still have an earlier character's height
        ApplySkinSize();
    }

    [Tooltip("Players cast the shadow of their own skin, though they never see the skin itself.")]
    public bool showOwnShadow = true;

    private void ApplySkin(int key)
    {
        // Own proxy is never seen (it's inside the first-person camera); at most it casts a shadow.
        // Check hasAuthority too: on a joining client the skinKey hook first runs while spawn data is read,
        // before isLocalPlayer is set.
        bool own = (isLocalPlayer || hasAuthority) && !SeesOwnBody;     // vanity camera or shoulder view: visible like anyone

        SkinEntry entry = CoopSkins.Get(key);
        if (mounted)
        {
            SkinEntry rider = CoopSkins.RiderFor(entry);
            if (rider != null)
                entry = rider;
        }
        MobileEnemy mobile = entry != null ? CoopSkins.ToMobileEnemy(entry) : new MobileEnemy();

        // Nothing to show when:
        //  - dead, waiting for a new character (the body belongs to the place - see DropCorpseLoot - not to
        //    this proxy, which is about to move elsewhere)
        //  - no skin
        //  - own proxy with shadows off, or a shadowless skin (ghosts)
        if (isAwaitingRespawn || entry == null || (own && (!showOwnShadow || mobile.NoShadow)))
        {
            if (capsuleRenderer != null)
                capsuleRenderer.enabled = entry == null && !own && !isAwaitingRespawn;
            if (skinUnit != null)
                skinUnit.gameObject.SetActive(false);
            return;
        }

        if (capsuleRenderer != null)
            capsuleRenderer.enabled = false;

        if (skinUnit == null)
        {
            GameObject root = new GameObject("SkinRoot");
            root.transform.SetParent(transform, false);
            skinRoot = root.transform;
            ApplySkinSize();

            GameObject go = new GameObject("Skin");
            go.transform.SetParent(skinRoot, false);
            go.transform.localPosition = Vector3.zero;
            skinUnit = go.AddComponent<DaggerfallMobileUnit>();
        }

        skinUnit.gameObject.SetActive(true);
        lastSkinState = (MobileStates)(-1);
        skinUnit.FreezeAnims = false;
        ApplySkinSize();
        skinUnit.SetEnemy(DaggerfallUnity.Instance, mobile, MobileReactions.Passive, 0);
        skinMaterialDirty = true; // SetEnemy gives the unit a fresh material

        // Own proxy: shadow maps only, always front-facing. (Sprite side depends on camera position, and the
        // camera is inside it.)
        // (Over the shoulder the camera is at the eyes when sprites are turned, so the back view is asked for)
        skinUnit.CoopFixedOrientation = own ? 0 : (ShoulderOn && (isLocalPlayer || hasAuthority) ? 4 : -1);
        MeshRenderer skinRenderer = skinUnit.GetComponent<MeshRenderer>();
        if (skinRenderer != null)
        {
            // Set both ways every time: renderer is reused across skin changes
            skinRenderer.enabled = true;
            skinRenderer.shadowCastingMode = own
                ? UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly
                : UnityEngine.Rendering.ShadowCastingMode.On;
        }
    }

    // A light the player carries sits right beside their own unseen sprite: its shadow covers the floor
    // ahead and flickers with every step. While such a light casts shadows, the own sprite casts none
    // (so none from other lights either - Unity can't leave one caster out of one light here).
    private Light[] carriedLights;
    private float nextCarriedLook;

    private void UpdateOwnShadow()
    {
        if (skinUnit == null)
            return;

        if (carriedLights == null || Time.unscaledTime >= nextCarriedLook)
        {
            nextCarriedLook = Time.unscaledTime + 0.5f;
            carriedLights = realPlayerTransform.GetComponentsInChildren<Light>(true);
        }

        bool hide = false;
        if (!SeesOwnBody)
        {
            hide = CastsCarriedShadow(localTorchLight);
            for (int i = 0; !hide && i < carriedLights.Length; i++)
                hide = CastsCarriedShadow(carriedLights[i]);
        }

        MeshRenderer skinRenderer = skinUnit.GetComponent<MeshRenderer>();
        if (skinRenderer != null)
            skinRenderer.forceRenderingOff = hide;
        if (crouchRenderer != null)
            crouchRenderer.forceRenderingOff = hide;
    }

    private static bool CastsCarriedShadow(Light light)
    {
        return light != null && light.isActiveAndEnabled && light.type == LightType.Point && light.shadows != LightShadows.None;
    }

    // Half standing height: proxy sits at body centre
    private const float ProxyHalfHeight = 0.9f;

    // Skin menu tints, one per colour field (see CoopSkinTint)
    [SyncVar(hook = nameof(OnSkinTintChanged))] private Color32 skinTintReds;
    [SyncVar(hook = nameof(OnSkinTintChanged))] private Color32 skinTintBlues;
    [SyncVar(hook = nameof(OnSkinTintChanged))] private Color32 skinTintGreens;
    [SyncVar(hook = nameof(OnSkinTintChanged))] private Color32 skinTintBlacks;

    public Color32[] SkinTints => new[] { skinTintReds, skinTintBlues, skinTintGreens, skinTintBlacks };

    public void RequestSkinTints(Color32[] tints)
    {
        if (!isLocalPlayer || tints == null || tints.Length < CoopSkinTint.FieldCount)
            return;
        CmdSetSkinTints(tints[CoopSkinTint.FieldReds], tints[CoopSkinTint.FieldBlues], tints[CoopSkinTint.FieldGreens], tints[CoopSkinTint.FieldBlacks]);
    }

    [Command]
    private void CmdSetSkinTints(Color32 reds, Color32 blues, Color32 greens, Color32 blacks)
    {
        skinTintReds = reds;
        skinTintBlues = blues;
        skinTintGreens = greens;
        skinTintBlacks = blacks;
    }

    private void OnSkinTintChanged(Color32 oldValue, Color32 newValue)
    {
        skinMaterialDirty = true;
    }

    // Material needs shader and tints (re)applied
    private bool skinMaterialDirty = true;
    private bool skinShaderActive;

    // Under an Invisibility effect the sprite is part see-through (this share of its pixels drops out)
    private const float InvisibleFade = 0.2f;
    [SyncVar] private bool invisible;
    private bool sentInvisible;
    private float lastSkinFade = -1f;

    [Command]
    private void CmdSetInvisible(bool value)
    {
        invisible = value;
    }

    // Local player, from the status sync
    private void UpdateInvisibleSync(PlayerEntity player)
    {
        bool now = player.IsInvisible;
        if (now == sentInvisible)
            return;
        sentInvisible = now;
        CmdSetInvisible(now);
    }

    // Keep the skin material current: tri-tone tints and the downed look -
    // greyscale flashing red (without the tint shader: red/dull grey).
    private void UpdateSkinTint()
    {
        MeshRenderer skinRenderer = skinUnit.GetComponent<MeshRenderer>();
        if (skinRenderer == null)
            return;

        if (skinMaterialDirty)
        {
            skinMaterialDirty = false;
            // .material makes a per-unit copy; the original is shared with real enemies of the same type
            skinShaderActive = CoopSkinTint.Apply(skinRenderer.material, SkinTints);
            lastSkinFlash = Color.clear;
            lastSkinDesaturate = -1f;
            lastSkinFade = -1f;
        }

        float fade = invisible ? InvisibleFade : 0f;
        if (skinShaderActive && fade != lastSkinFade)
        {
            lastSkinFade = fade;
            CoopSkinTint.SetFade(skinRenderer.material, fade);
        }

        Color flash = Color.white;
        float desaturate = 0f;
        if (isDowned)
        {
            bool red = Mathf.Repeat(Time.unscaledTime, 1f) < 0.5f;
            desaturate = 1f;
            if (red)
                flash = new Color(1f, 0.25f, 0.25f, 1f);
            else if (!skinShaderActive)
                flash = new Color(0.45f, 0.45f, 0.45f, 1f);
        }

        if (flash != lastSkinFlash)
        {
            lastSkinFlash = flash;
            skinRenderer.material.color = flash;
        }

        if (skinShaderActive && desaturate != lastSkinDesaturate)
        {
            lastSkinDesaturate = desaturate;
            CoopSkinTint.SetDesaturate(skinRenderer.material, desaturate);
        }
    }

    private Color lastSkinFlash = Color.clear;
    private float lastSkinDesaturate = -1f;

    // Pick billboard animation: downed, bow held, triggered action, or idle/move from movement
    private void UpdateSkinAnimState()
    {
        if (skinUnit == null || !skinUnit.IsSetup || !skinUnit.gameObject.activeSelf)
            return;

        // Walking is judged by speed over time and held for a moment: a frame without a step (a high frame rate,
        // a network position that has not arrived yet) must not drop the figure back to its standing pose
        Vector3 step = transform.position - lastSkinPos;
        step.y = 0f;
        lastSkinPos = transform.position;
        float stepSeconds = Mathf.Max(Time.unscaledDeltaTime, 0.0001f);
        if (step.magnitude < SkinTeleportStep && step.magnitude / stepSeconds > SkinWalkSpeed)
            skinMovingUntil = Time.unscaledTime + SkinWalkHold;
        bool moving = Time.unscaledTime < skinMovingUntil;

        // Downed: hold the first hurt frame. Drawn bow: play to the pulled-back frame and hold, so release
        // continues into the shot.
        bool hold = false;
        MobileStates wanted;
        if (isDowned)
        {
            wanted = MobileStates.Hurt;
            hold = true;
        }
        else if (bowHeldUntil > 0f && Time.unscaledTime < bowHeldUntil)
        {
            wanted = BowState();
            hold = lastSkinState == wanted
                && skinUnit.EnemyState == wanted
                && skinUnit.CoopAnimStep >= BowHoldStep();
        }
        else if (actionStateUntil > 0f && Time.unscaledTime < actionStateUntil)
            wanted = actionState == MobileStates.RangedAttack1 ? BowState() : actionState;
        else
            wanted = moving ? MobileStates.Move : MobileStates.Idle;

        // Frozen unit ignores state changes: thaw first
        skinUnit.FreezeAnims = false;
        UpdateSkinTint();
        UpdateSkinFooting();

        if (wanted != lastSkinState)
        {
            lastSkinState = wanted;
            try
            {
                skinUnit.ChangeEnemyState(wanted);

                // Unit is about to freeze on this frame; otherwise it would still show the previous state's
                if (hold)
                    skinUnit.CoopRefreshFrame();
            }
            catch (System.Exception e)
            {
                // Some skins lack frames for some states (seen with Spell).
                // Log once, fall back to Move/Idle instead of crashing.
                Debug.LogWarning($"[PlayerProxySync] ChangeEnemyState({wanted}) failed for skin {skinKey}: {e.Message}");
                lastSkinState = moving ? MobileStates.Move : MobileStates.Idle;
                actionStateUntil = -1f;
                try { skinUnit.ChangeEnemyState(lastSkinState); } catch { }
            }
        }

        skinUnit.FreezeAnims = hold;
    }

    // Bow shot. Some human sprites (rogue 489/490) have spellcasting in ranged set 1 and the bow in set 2,
    // as the game's Nightblades use them
    private MobileStates BowState()
    {
        return skinUnit != null && skinUnit.Enemy.HasRangedAttack2 ? MobileStates.RangedAttack2 : MobileStates.RangedAttack1;
    }

    private Vector3 lastSkinPos;
    private float skinMovingUntil;
    private const float SkinWalkSpeed = 0.3f;       // metres a second that count as walking
    private const float SkinWalkHold = 0.2f;        // seconds it stays walking after the last step
    private const float SkinTeleportStep = 4f;      // a bigger jump in one frame is a teleport, not a step

    // Frame a drawn bow holds on: the step before the release (marked -1 in the sequence) = fully drawn pose
    private int BowHoldStep()
    {
        int[] frames = skinUnit.Enemy.RangedAttackAnimFrames;
        int shootIndex = frames != null ? System.Array.IndexOf(frames, -1) : -1;
        return shootIndex > 1 ? shootIndex - 1 : 2;
    }
}
