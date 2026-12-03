using UnityEngine;
using DaggerfallWorkshop.Game;
using CoopMod;

// Part of PlayerProxySync: vanity camera - look at yourself.
//
// A player never sees their own skin (proxy is inside the first-person camera; it only casts a shadow).
// The vanity key swings the camera a few steps in front, turned back to frame the whole figure, showing
// the skin as others see it - sprite, size, tints, crouch, rider. Camera follows the player and keeps its
// side, so turning in place shows every angle. Same key puts it away.
//
// The same camera also serves the look-around: HOLD the shoulder key (see PlayerProxySync.Shoulder) and it
// flips to the front and the mouse orbits it round the player, who does not turn (the game's mouse look is
// paused for the hold). Letting go brings the camera home, and the shoulder view back if it was out.
//
// Local view only; nothing networked. While out, DFU's camera scripts leave the camera alone (see
// PlayerMouseLook, HeadBobber, PlayerHeightChanger): anything that faces the camera - this skin, every
// other sprite - must find it where it really is.
public partial class PlayerProxySync
{
    [Header("Vanity camera")]
    [Tooltip("Swings the camera out in front of the player, looking back at them. Press again to put it away.")]
    public KeyCode vanityKey = KeyCode.Backslash;

    [Tooltip("How far from the player the vanity camera keeps, in metres.")]
    public float vanityDistance = 3.2f;

    // Local player is looking at themselves
    public static bool VanityOn { get; private set; }

    private Vector3 vanityDirection;    // player-to-camera, level; fixed when the camera comes out
    private Vector3 vanityCameraHome;   // camera's spot behind the eyes when it came out

    // Look-around (hold the shoulder key): the vanity camera, orbited with the mouse
    private bool orbiting;              // out: blending in, held, or blending back
    private bool orbitReleased;         // the key is up: blending back
    private bool orbitShoulderWas;      // the shoulder view was out when the hold began
    private float orbitYaw;             // camera round the player, degrees clockwise from their facing (0 = in front)
    private float orbitPitch;           // and above them
    private float orbitBlend;           // 0 = at the eyes, 1 = on the orbit
    private PlayerMouseLook pausedLook; // the player's turning, while it is paused
    private const float OrbitInSeconds = 0.35f;
    private const float OrbitOutSeconds = 0.25f;

    // Local player, after everything else moved this frame
    private void UpdateVanity()
    {
        GameObject cameraObject = GameManager.HasInstance ? GameManager.Instance.MainCameraObject : null;
        if (cameraObject == null)
            return;

        if (Input.GetKeyDown(vanityKey) && AtHud() && !GameManager.IsGamePaused)
        {
            if (VanityOn)
            {
                StopVanity();
            }
            else
            {
                if (ShoulderOn)
                    StopShoulder();
                StartVanity(cameraObject, false);
            }
        }

        if (!VanityOn)
            return;

        if (orbiting)
        {
            UpdateOrbit(cameraObject);
            return;
        }

        // Figure centre, wherever the body centre is (crouched, mounted...)
        float factor = CoopSkins.SizeFactor(skinSize);
        Vector3 feet = transform.position + Vector3.down * (bodyHeight * 0.5f);
        Vector3 middle = feet + Vector3.up * (0.9f * factor);

        // As far out as there's room
        float distance = vanityDistance;
        int mask = Physics.DefaultRaycastLayers;
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0)
            mask &= ~(1 << playerLayer);
        RaycastHit hit;
        if (Physics.Raycast(middle, vanityDirection, out hit, distance + 0.4f, mask, QueryTriggerInteraction.Ignore))
            distance = Mathf.Max(0.8f, hit.distance - 0.4f);

        Transform cam = cameraObject.transform;
        cam.position = middle + vanityDirection * distance + Vector3.up * 0.25f;
        cam.rotation = Quaternion.LookRotation(middle - cam.position, Vector3.up);
    }

    private void StartVanity(GameObject cameraObject, bool quiet)
    {
        VanityOn = true;
        vanityCameraHome = cameraObject.transform.localPosition;
        vanityDirection = transform.forward;
        vanityDirection.y = 0f;
        vanityDirection = vanityDirection.sqrMagnitude > 0.0001f ? vanityDirection.normalized : Vector3.forward;
        ApplySkin(skinKey);
        if (!quiet)
            DaggerfallUI.AddHUDText("Vanity camera. The same key puts it away.");
    }

    private void StopVanity()
    {
        if (!VanityOn)
            return;
        VanityOn = false;

        // A look-around ends with it; the player's turning is given back
        orbiting = false;
        orbitReleased = false;
        orbitBlend = 0f;
        ResumeLook();

        // Back behind the eyes, where the game last placed the camera. (Its scripts take over next frame.)
        GameObject cameraObject = GameManager.HasInstance ? GameManager.Instance.MainCameraObject : null;
        HeadBobber bobber = GameManager.HasInstance && GameManager.Instance.PlayerObject != null
            ? GameManager.Instance.PlayerObject.GetComponent<HeadBobber>() : null;
        if (cameraObject != null)
            cameraObject.transform.localPosition = bobber != null ? bobber.RestPos : vanityCameraHome;

        ApplySkin(skinKey);
    }

    // ------------------------------------------------------------------
    // Look-around: hold the shoulder key
    // ------------------------------------------------------------------

    // The shoulder key has been held long enough (see UpdateShoulder): the camera flips to the front
    private void BeginOrbit()
    {
        GameObject cameraObject = GameManager.HasInstance ? GameManager.Instance.MainCameraObject : null;
        if (cameraObject == null || orbiting || VanityOn)
            return;     // (the backslash vanity camera, if out, is already looking at them)

        // Whatever was showing comes back afterwards
        orbitShoulderWas = ShoulderOn;
        if (ShoulderOn)
        {
            StopShoulder();
            CoopShoulderView.ResetBlend();
        }

        StartVanity(cameraObject, true);
        orbiting = true;
        orbitReleased = false;
        orbitBlend = 0f;
        orbitYaw = 0f;
        orbitPitch = 10f;

        // The mouse moves the camera, not the player
        PlayerMouseLook look = GameManager.Instance.PlayerMouseLook;
        if (look != null && look.enabled)
        {
            look.enabled = false;
            pausedLook = look;
        }
    }

    // The key is up (or a window opened): the camera heads home
    private void EndOrbit()
    {
        if (orbiting)
            orbitReleased = true;
    }

    private void ResumeLook()
    {
        if (pausedLook != null)
            pausedLook.enabled = true;
        pausedLook = null;
    }

    private void UpdateOrbit(GameObject cameraObject)
    {
        orbitBlend = Mathf.MoveTowards(orbitBlend, orbitReleased ? 0f : 1f,
            Time.unscaledDeltaTime / (orbitReleased ? OrbitOutSeconds : OrbitInSeconds));
        if (orbitReleased && orbitBlend <= 0f)
        {
            // Home: the camera, the player's turning and whatever was showing before
            bool shoulder = orbitShoulderWas;
            orbitShoulderWas = false;
            StopVanity();
            if (shoulder)
                StartShoulder(true);
            return;
        }

        if (!orbitReleased)
            OrbitWithMouse();

        // Figure centre, wherever the body centre is (crouched, mounted...)
        float factor = CoopSkins.SizeFactor(skinSize);
        Vector3 feet = transform.position + Vector3.down * (bodyHeight * 0.5f);
        Vector3 middle = feet + Vector3.up * (0.9f * factor);

        float playerYaw = transform.eulerAngles.y;
        Vector3 way = Quaternion.Euler(-orbitPitch, playerYaw + orbitYaw, 0f) * Vector3.forward;

        // As far out as there's room
        float distance = vanityDistance;
        int mask = Physics.DefaultRaycastLayers;
        int playerLayer = LayerMask.NameToLayer("Player");
        if (playerLayer >= 0)
            mask &= ~(1 << playerLayer);
        RaycastHit hit;
        if (Physics.Raycast(middle, way, out hit, distance + 0.4f, mask, QueryTriggerInteraction.Ignore))
            distance = Mathf.Max(0.8f, hit.distance - 0.4f);

        Vector3 orbitPosition = middle + way * distance;
        Quaternion orbitRotation = Quaternion.LookRotation(middle - orbitPosition, Vector3.up);

        // From the player's eyes
        Transform cam = cameraObject.transform;
        Vector3 eyes = cam.parent != null ? cam.parent.TransformPoint(vanityCameraHome) : cam.position;
        PlayerMouseLook look = GameManager.Instance.PlayerMouseLook;
        Quaternion eyesRotation = Quaternion.Euler(look != null ? look.Pitch : 0f, playerYaw, 0f);

        float k = Mathf.SmoothStep(0f, 1f, orbitBlend);
        cam.position = Vector3.Lerp(eyes, orbitPosition, k);
        cam.rotation = Quaternion.Slerp(eyesRotation, orbitRotation, k);
    }

    // The mouse (or stick) moves the camera round the player, at the speed it would turn them
    private void OrbitWithMouse()
    {
        PlayerMouseLook look = GameManager.Instance.PlayerMouseLook;
        if (look == null || InputManager.Instance == null)
            return;

        float speedX, speedY;
        if (InputManager.Instance.UsingController)
        {
            float step = look.joystickSensitivityScale * 60f * Time.unscaledDeltaTime;
            speedX = look.sensitivity.x * step;
            speedY = look.sensitivity.y * step;
        }
        else
        {
            speedX = look.sensitivity.x * look.sensitivityScale;
            speedY = look.sensitivity.y * look.sensitivityScale;
        }

        float x = InputManager.Instance.LookX;
        float y = InputManager.Instance.LookY * (look.invertMouseY ? -1f : 1f);

        // Looking right swings the camera round clockwise; looking up lowers it
        orbitYaw = Mathf.Repeat(orbitYaw + x * speedX, 360f);
        orbitPitch = Mathf.Clamp(orbitPitch - y * speedY, -15f, 75f);
    }
}
