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

// Part of PlayerProxySync: player sounds, heard by others.
public partial class PlayerProxySync
{
    // ------------------------------------------------------------------
    // Player sound sync
    // ------------------------------------------------------------------

    [Header("Sound sync")]
    public bool syncSounds = true;

    [Tooltip("Log every sound that reaches the hook and whether it was sent (diagnostics; floods the log).")]
    public bool logSounds = false;

    [Tooltip("Extra sound indices to send when they come from DFU's shared UI audio source (hurt/death cries etc. - read them from the log).")]
    public int[] extraUiSoundIndices = new int[0];

    [Tooltip("Remote players' sounds: full volume inside this distance, fading out to silence at max.")]
    public float soundMinDistance = 3f;
    public float soundMaxDistance = 40f;

    private const int MaxSoundIndex = 458;
    private const float MinSoundInterval = 0.06f;
    private readonly float[] lastSoundSent = new float[MaxSoundIndex];
    private bool soundHooked = false;
    private AudioSource proxyAudio;

    // Local player only: DFU played a sound through a DaggerfallAudioSource.
    private void OnLocalSound(DaggerfallAudioSource source, int soundIndex, float volumeScale)
    {
        if (this == null || !isLocalPlayer || !syncSounds || soundIndex < 0 || soundIndex >= MaxSoundIndex)
            return;

        bool send = ShouldSyncSound(source, soundIndex);

        if (logSounds)
            Debug.Log($"[PlayerProxySync] sound {(SoundClips)soundIndex} ({soundIndex}) from '{(source != null ? source.name : "null")}' vol={volumeScale:0.00} -> {(send ? "SEND" : "skip")}");

        if (!send)
            return;

        if (Time.unscaledTime - lastSoundSent[soundIndex] < MinSoundInterval)
            return;
        lastSoundSent[soundIndex] = Time.unscaledTime;

        CmdPlaySound(soundIndex, volumeScale);
    }

    // Footsteps use a raw AudioSource, so PlayerFootsteps reports them itself
    private void OnLocalFootstep(int soundIndex, float volumeScale)
    {
        if (this == null || !isLocalPlayer || !syncSounds || soundIndex < 0 || soundIndex >= MaxSoundIndex)
            return;

        if (logSounds)
            Debug.Log($"[PlayerProxySync] footstep {(SoundClips)soundIndex} ({soundIndex}) vol={volumeScale:0.00} -> SEND");

        if (Time.unscaledTime - lastSoundSent[soundIndex] < MinSoundInterval)
            return;
        lastSoundSent[soundIndex] = Time.unscaledTime;

        CmdPlaySound(soundIndex, volumeScale);
    }

    private bool ShouldSyncSound(DaggerfallAudioSource source, int soundIndex)
    {
        if (source == null)
            return false;

        // DFU's shared UI source plays button clicks AND some gameplay sounds: whitelist only
        var ui = DaggerfallUI.Instance.DaggerfallAudioSource;
        if (ui != null && source == ui)
            return IsGameplayUiSound(soundIndex);

        // Anything on the player (footsteps, falls, doors...) or the first-person weapon (swings)
        var player = GameManager.Instance.PlayerObject;
        if (player != null && source.transform.IsChildOf(player.transform))
            return true;

        if (source.GetComponentInParent<FPSWeapon>() != null)
            return true;

        return false;
    }

    // Watch FPSWeapon.IsAttacking() for the moment an attack actually starts (swing or bow release).
    // Same signal WeaponManager uses, so draws, sheathing and idle sounds never trigger it.
    private bool wasWeaponAttacking;
    private bool wasBowHolding;

    private void UpdateWeaponAttackTrigger()
    {
        FPSWeapon screenWeapon = GameManager.Instance.WeaponManager != null ? GameManager.Instance.WeaponManager.ScreenWeapon : null;
        if (screenWeapon == null)
        {
            wasWeaponAttacking = false;
            return;
        }

        bool attacking = screenWeapon.IsAttacking();

        // Bow with DFU's drawback option: attack "starts" on the pull and the arrow flies on release.
        // Others see the first ranged frame held, then the rest.
        if (screenWeapon.WeaponType == WeaponTypes.Bow && DaggerfallUnity.Settings.BowDrawback)
        {
            bool holding = screenWeapon.WeaponState == WeaponStates.StrikeUp;
            if (holding != wasBowHolding && CoopSkins.HasRangedAttackAnimation(ShownSkin()))
            {
                if (holding)
                    LocalBowHeld(true);
                else if (screenWeapon.WeaponState == WeaponStates.StrikeDown)
                    LocalTriggerAction((byte)MobileStates.RangedAttack1); // released
                else
                    LocalBowHeld(false);                                  // lowered without shooting
            }
            wasBowHolding = holding;
            wasWeaponAttacking = attacking;
            return;
        }
        wasBowHolding = false;

        if (attacking && !wasWeaponAttacking)
        {
            SkinEntry entry = ShownSkin();
            bool ranged = screenWeapon.WeaponType == WeaponTypes.Bow;

            if (ranged)
            {
                if (CoopSkins.HasRangedAttackAnimation(entry))
                    LocalTriggerAction((byte)MobileStates.RangedAttack1);
            }
            else if (CoopSkins.HasPrimaryAttackAnimation(entry))
            {
                LocalTriggerAction((byte)MobileStates.PrimaryAttack);
            }
        }
        wasWeaponAttacking = attacking;
    }

    private bool IsGameplayUiSound(int soundIndex)
    {
        int hit1 = (int)SoundClips.Hit1;
        if (soundIndex >= hit1 && soundIndex < hit1 + 5)
            return true;

        for (int i = 0; i < extraUiSoundIndices.Length; i++)
        {
            if (extraUiSoundIndices[i] == soundIndex)
                return true;
        }

        return false;
    }

    [Command]
    private void CmdPlaySound(int soundIndex, float volumeScale)
    {
        if (soundIndex < 0 || soundIndex >= MaxSoundIndex)
            return;

        RpcPlaySound(soundIndex, Mathf.Clamp(volumeScale, 0f, 2f));
    }

    // Everyone except the player who made the sound
    [ClientRpc(includeOwner = false)]
    private void RpcPlaySound(int soundIndex, float volumeScale)
    {
        PlayProxySound(soundIndex, volumeScale);
    }

    // Play a DFU sound from this proxy's position.
    private void PlayProxySound(int soundIndex, float volumeScale)
    {
        DaggerfallUnity dfUnity = DaggerfallUnity.Instance;
        if (dfUnity == null || !dfUnity.IsReady)
            return;

        AudioClip clip = dfUnity.SoundReader.GetAudioClip(soundIndex);
        if (clip == null)
            return;

        if (proxyAudio == null)
        {
            proxyAudio = gameObject.AddComponent<AudioSource>();
            proxyAudio.playOnAwake = false;
            proxyAudio.loop = false;
            proxyAudio.spatialBlend = 1f;
            proxyAudio.dopplerLevel = 0f;
            proxyAudio.rolloffMode = AudioRolloffMode.Linear;
        }

        proxyAudio.minDistance = soundMinDistance;
        proxyAudio.maxDistance = soundMaxDistance;
        proxyAudio.volume = DaggerfallUnity.Settings.SoundVolume;
        proxyAudio.PlayOneShot(clip, volumeScale);
    }
}
