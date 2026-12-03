using UnityEngine;
using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // Over-the-shoulder view (see PlayerProxySync.Shoulder).
    //
    // The game keeps running with the camera at the player's eyes - every swing, spell, activation and enemy
    // check is aimed from there - and only the picture is taken from behind and beside the head: just before the
    // main camera renders, it is moved to the shoulder spot, and right after it is put back. (Nothing that
    // runs in Update or LateUpdate ever sees it moved.) Walls pull the camera in.
    //
    // Runs first in every frame so a camera left on the shoulder (a frame that didn't finish rendering) is
    // always brought home before anything else looks at it.
    [DefaultExecutionOrder(-32000)]
    public class CoopShoulderView : MonoBehaviour
    {
        // Camera spot from the eyes, along the camera's own right, up and back, in metres at full size
        const float side = 0.85f;
        const float up = -0.15f;        // shoulder height: a little below the eyes
        const float back = 1.0f;
        const float wallRadius = 0.2f;      // the camera is a ball this big, so it doesn't poke through corners
        const float closest = 0.35f;        // never nearer the head than this (scaled by the blend)
        const float easeOutSpeed = 6f;      // metres a second, coming back out after a wall
        const float blendSeconds = 0.3f;

        static CoopShoulderView instance;

        // The player's choice, and how far the camera has travelled there (0 = at the eyes, 1 = on the shoulder)
        public static bool Wanted;
        public static float Blend { get; private set; }

        // Back to the eyes at once (the look-around takes over the camera)
        public static void ResetBlend()
        {
            Blend = 0f;
        }

        // Where the picture was last taken from, as sideways and up from the eyes (in the eyes' own axes; how far
        // back it is does not matter here): the middle of the picture is the line through this point along the way
        // the eyes face. CoopAim aims strikes, shots, spells and activation at what that line meets.
        public static Vector3 AimPivotOffset { get; private set; }

        // Body size: 1 = a human. Offsets shrink with small creatures.
        public static float BodyScale = 1f;

        // The picture was taken from the shoulder this frame (and from where)
        public static bool Drawn { get; private set; }
        static Vector3 drawPosition;

        Transform movedCamera;
        Vector3 eyeLocal;
        float distance = -1f;

        public static void EnsureExists()
        {
            if (instance != null)
                return;

            GameObject go = new GameObject("CoopShoulderView");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<CoopShoulderView>();
        }

        void Awake()
        {
            Camera.onPreCull += BeforeRender;
            Camera.onPostRender += AfterRender;
        }

        void OnDestroy()
        {
            Camera.onPreCull -= BeforeRender;
            Camera.onPostRender -= AfterRender;
            PutBack();
            if (instance == this)
                instance = null;
        }

        void Update()
        {
            PutBack();
            Drawn = false;
            Blend = Mathf.MoveTowards(Blend, Wanted ? 1f : 0f, Time.unscaledDeltaTime / blendSeconds);
            if (Blend <= 0f)
            {
                distance = -1f;
                AimPivotOffset = Vector3.zero;
            }
        }

        static Camera MainCamera
        {
            get { return GameManager.HasInstance ? GameManager.Instance.MainCamera : null; }
        }

        void BeforeRender(Camera camera)
        {
            if (Blend <= 0f || camera == null || camera != MainCamera)
                return;

            Transform t = camera.transform;
            movedCamera = t;
            eyeLocal = t.localPosition;

            float k = Mathf.SmoothStep(0f, 1f, Blend);
            Vector3 eye = t.position;
            Vector3 want = eye + (t.right * side + t.up * up - t.forward * back) * (BodyScale * k);
            Vector3 way = want - eye;
            float length = way.magnitude;
            if (length < 0.001f)
                return;
            way /= length;

            // Walls: from the head toward the spot, stopping short of whatever is in the way (not the body itself)
            float allowed = length;
            RaycastHit hit;
            if (Physics.SphereCast(eye, wallRadius, way, out hit, length, WallMask(), QueryTriggerInteraction.Ignore))
                allowed = Mathf.Max(Mathf.Min(closest * BodyScale * k, length), hit.distance - 0.05f);

            // In at once when something is in the way, back out smoothly
            if (distance < 0f || allowed < distance)
                distance = allowed;
            else
                distance = Mathf.MoveTowards(distance, allowed, easeOutSpeed * Time.unscaledDeltaTime);

            drawPosition = eye + way * distance;
            Vector3 fromEyes = Quaternion.Inverse(t.rotation) * (drawPosition - eye);
            AimPivotOffset = new Vector3(fromEyes.x, fromEyes.y, 0f);
            t.position = drawPosition;
            Drawn = true;
        }

        static int wallMask = -1;

        // Everything but the player's own body (and the ancestor's no-clip layer)
        static int WallMask()
        {
            if (wallMask == -1)
            {
                int mask = Physics.DefaultRaycastLayers;
                string[] ignored = { "Player", "NoclipLayer" };
                foreach (string layerName in ignored)
                {
                    int layer = LayerMask.NameToLayer(layerName);
                    if (layer >= 0)
                        mask &= ~(1 << layer);
                }
                wallMask = mask;
            }
            return wallMask;
        }

        void AfterRender(Camera camera)
        {
            if (movedCamera != null && camera != null && camera.transform == movedCamera)
                PutBack();
        }

        void PutBack()
        {
            if (movedCamera == null)
                return;
            movedCamera.localPosition = eyeLocal;
            movedCamera = null;
        }

        // Where a world point lands in the picture as it was taken (viewport fractions, z = distance ahead), for
        // things drawn over the game from the eyes' camera: markers, flares, the aim point
        public static Vector3 Viewport(Camera camera, Vector3 world)
        {
            if (!Drawn || camera == null)
                return camera != null ? camera.WorldToViewportPoint(world) : Vector3.zero;

            Transform t = camera.transform;
            Vector3 eye = t.position;
            t.position = drawPosition;
            Vector3 point = camera.WorldToViewportPoint(world);
            t.position = eye;
            return point;
        }
    }
}
