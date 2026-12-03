using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using CoopMod;

// Part of PlayerProxySync: crouch look for skins that have crouch art.
//
// Stock creature sprites have no crouch frames (crouched players looked sunk into the floor). A skin can
// ship five crouch stills - front, front quarter, side, back quarter, back (see CoopSkins.CrouchFor).
// While its player crouches, others see the right view for their angle (flipped for the far side) instead
// of the normal sprite. Skins without the art are unchanged.
public partial class PlayerProxySync
{
    private GameObject crouchObject;
    private MeshFilter crouchFilter;
    private MeshRenderer crouchRenderer;
    private bool crouchHidSkin;
    private Color32[] crouchTints;

    private static bool SameTints(Color32[] a, Color32[] b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a)
                return false;
        }
        return true;
    }

    private static Mesh crouchQuad, crouchQuadMirrored;

    private void UpdateCrouchSprite()
    {
        CoopSkins.CrouchSet set = null;
        float factor = CoopSkins.SizeFactor(skinSize);

        // Riders, familiars and downed players have other looks. Own proxy isn't visible (unless vanity camera)
        // but still casts the shadow, which should crouch too.
        bool own = (isLocalPlayer || hasAuthority) && !SeesOwnBody;
        if (skinUnit != null && skinUnit.IsSetup && skinUnit.gameObject.activeSelf
            && familiarKind == 0 && !mounted && !isDowned && !isAwaitingRespawn
            && bodyHeight < 1.35f * factor)     // halfway between standing (1.8) and crouching (0.9)
            set = CoopSkins.CrouchFor(CoopSkins.Get(skinKey));

        Camera cam = GameManager.HasInstance ? GameManager.Instance.MainCamera : null;
        MeshRenderer skinRenderer = skinUnit != null ? skinUnit.GetComponent<MeshRenderer>() : null;

        if (set == null || cam == null)
        {
            if (crouchObject != null && crouchObject.activeSelf)
                crouchObject.SetActive(false);
            if (crouchHidSkin)
            {
                crouchHidSkin = false;
                if (skinRenderer != null)
                    skinRenderer.enabled = true;
            }
            return;
        }

        if (crouchObject == null)
        {
            MakeCrouchQuads();
            crouchObject = new GameObject("CrouchSprite");
            crouchObject.transform.SetParent(transform, false);
            crouchFilter = crouchObject.AddComponent<MeshFilter>();
            crouchRenderer = crouchObject.AddComponent<MeshRenderer>();
            crouchRenderer.sharedMaterial = MaterialReader.CreateBillboardMaterial();
        }
        if (!crouchObject.activeSelf)
            crouchObject.SetActive(true);

        // Viewing angle: 0 = front, 180 = behind, positive = their right side
        Vector3 toCamera = cam.transform.position - transform.position;
        toCamera.y = 0f;
        Vector3 facing = transform.forward;
        facing.y = 0f;
        float angle = Vector3.SignedAngle(facing, toCamera, Vector3.up);
        float turned = Mathf.Abs(angle);
        int view = turned < 22.5f ? 0 : turned < 67.5f ? 1 : turned < 112.5f ? 2 : turned < 157.5f ? 3 : 4;

        // Pictures face the viewer's left (the figure's left side); flip for the right side
        bool shoulder = ShoulderOn && (isLocalPlayer || hasAuthority);
        if (own)
            view = 0;       // shadow uses the front view, as with the standing sprite
        else if (shoulder)
            view = 4;       // over the shoulder: the camera is at the eyes when this turns, but the picture is from behind
        Texture2D picture = set.Views[view];
        bool mirror = !own && !shoulder && angle > 0f && view != 0 && view != 4;

        // Same canvas and scale as the standing frames, so drawn at the same height
        float height = skinUnit.GetSize().y * factor;
        float width = height * picture.width / picture.height;

        // Feet on the floor, facing the camera
        Vector3 look = cam.transform.forward;
        look.y = 0f;
        if (look.sqrMagnitude < 0.0001f)
            look = -toCamera;
        Transform t = crouchObject.transform;
        t.position = transform.position + Vector3.up * (-bodyHeight * 0.5f + height * 0.5f + skinGroundOffset);
        t.rotation = Quaternion.LookRotation(look.normalized, Vector3.up);
        t.localScale = new Vector3(width, height, 1f);

        crouchFilter.sharedMesh = mirror ? crouchQuadMirrored : crouchQuad;
        crouchRenderer.shadowCastingMode = own
            ? UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly
            : UnityEngine.Rendering.ShadowCastingMode.On;

        // Skin tints applied the same way (see CoopSkinTint)
        Color32[] tints = SkinTints;
        if (crouchTints == null || !SameTints(tints, crouchTints))
        {
            crouchTints = tints;
            CoopSkinTint.Apply(crouchRenderer.sharedMaterial, tints);
        }
        if (crouchRenderer.sharedMaterial.mainTexture != picture)
            crouchRenderer.sharedMaterial.mainTexture = picture;

        if (skinRenderer != null && skinRenderer.enabled)
        {
            skinRenderer.enabled = false;
            crouchHidSkin = true;
        }
    }

    // A flat quad for the picture, and its mirrored twin
    private static void MakeCrouchQuads()
    {
        if (crouchQuad != null)
            return;

        Vector3[] corners =
        {
            new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
            new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f),
        };
        int[] triangles = { 0, 2, 1, 2, 3, 1 };
        Vector3[] normals = { Vector3.back, Vector3.back, Vector3.back, Vector3.back };

        crouchQuad = new Mesh();
        crouchQuad.name = "CoopCrouchQuad";
        crouchQuad.vertices = corners;
        crouchQuad.triangles = triangles;
        crouchQuad.normals = normals;
        crouchQuad.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };

        crouchQuadMirrored = new Mesh();
        crouchQuadMirrored.name = "CoopCrouchQuadMirrored";
        crouchQuadMirrored.vertices = corners;
        crouchQuadMirrored.triangles = triangles;
        crouchQuadMirrored.normals = normals;
        crouchQuadMirrored.uv = new[] { new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
    }
}
