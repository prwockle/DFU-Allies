using UnityEngine;
using DaggerfallWorkshop.Game;
using CoopMod;

// Part of PlayerProxySync: downed player's floor-level view.
//
// Downed: camera sinks near the ground and tilts to one side, as if lying where they fell; looking around
// still works. Revived: back up to eye level. Local view only. DFU camera scripts run in Update; this runs
// in LateUpdate and sets the camera outright each frame (nothing accumulates while a menu is open).
public partial class PlayerProxySync
{
    // Eye height while down, tilt angle, and transition time down/up
    const float downedEyeHeight = 0.3f;
    const float downedRoll = 28f;
    const float downedViewSeconds = 0.6f;

    private float downedViewBlend;      // 0 = standing view, 1 = on the floor

    // Local player, after everything else moved this frame
    private void UpdateDownedView()
    {
        bool down = isDowned && !CoopFamiliar.Active && !SeesOwnBody;
        float step = Time.unscaledDeltaTime / downedViewSeconds;
        float was = downedViewBlend;
        downedViewBlend = Mathf.Clamp01(downedViewBlend + (down ? step : -step));
        if (downedViewBlend <= 0f && was <= 0f)
            return;

        GameManager game = GameManager.HasInstance ? GameManager.Instance : null;
        if (game == null || game.MainCameraObject == null || game.PlayerController == null)
            return;
        Transform cam = game.MainCameraObject.transform;
        HeadBobber bobber = game.PlayerObject != null ? game.PlayerObject.GetComponent<HeadBobber>() : null;
        PlayerMouseLook look = game.PlayerMouseLook;

        // Ease in and out
        float t = Mathf.SmoothStep(0f, 1f, downedViewBlend);
        float standingY = bobber != null ? bobber.RestPos.y : cam.localPosition.y;
        float floorY = -game.PlayerController.height * 0.5f + downedEyeHeight;
        Vector3 position = cam.localPosition;
        position.y = Mathf.Lerp(standingY, floorY, t);
        if (bobber != null)
        {
            position.x = bobber.RestPos.x;
            position.z = bobber.RestPos.z;
        }
        cam.localPosition = position;

        float pitch = look != null ? look.Pitch : cam.localEulerAngles.x;
        cam.localRotation = Quaternion.Euler(pitch, 0f, downedRoll * t);
    }
}
