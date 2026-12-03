// Over The Shoulder View - the camera.
//
// Two poses, and the game never knows about either of them for gameplay:
//
//  - Over the shoulder: the game keeps running with the camera at the player's eyes - every swing, spell,
//    activation and enemy check is aimed from there - and only the picture is taken from behind and beside
//    the head: just before the main camera renders it is moved to the shoulder spot, and right after it is
//    put back. Nothing that runs in Update or LateUpdate ever sees it moved. Walls pull the camera in.
//
//  - Look around (hold the key): the camera swings round to the front and orbits the player with the mouse.
//    Every sprite in the world turns itself to face the camera during Update, so for this pose the camera's
//    ROTATION is real from frame to frame (set in LateUpdate, so the next frame's sprites already face it, and
//    the sky, which reads it too); only its position is still placed just before it renders. The player's own
//    turning is paused by the mod while this lasts (see OverTheShoulderMod).

using UnityEngine;
using DaggerfallWorkshop.Game;

namespace OverTheShoulder
{
    public class ShoulderCamera : MonoBehaviour
    {
        // Camera spot from the eyes, along the camera's own right, up and back, in metres (set from the mod
        // settings). Side is negative for the left shoulder.
        public static float Side = 0.85f;
        public static float Up = -0.15f;
        public static float Back = 1.0f;

        const float wallRadius = 0.2f;      // the camera is a ball this big, so it doesn't poke through corners
        const float closest = 0.35f;        // never nearer the head than this
        const float easeOutSpeed = 6f;      // metres a second, coming back out after a wall
        const float blendSeconds = 0.3f;
        const float lookInSeconds = 0.35f;
        const float lookOutSeconds = 0.25f;

        static ShoulderCamera instance;

        // The player's choice, and how far the camera has travelled there (0 = at the eyes, 1 = on the shoulder)
        public static bool Wanted;
        public static float Blend { get; private set; }

        // Look around: held key. OrbitYaw is where the camera is round the player, in degrees clockwise from
        // the way they face (0 = in front of them, 180 = behind); OrbitPitch is how far above them.
        public static bool LookAround;
        public static float LookBlend { get; private set; }
        public static float OrbitYaw;
        public static float OrbitPitch = 10f;
        public static float OrbitDistance = 3f;

        // Anything of this mod is on screen
        public static bool Showing
        {
            get { return Wanted || Blend > 0f || LookAround || LookBlend > 0f; }
        }

        // Where the camera is round the body right now (for choosing which view of the sprite to show): behind
        // in the shoulder pose, swinging round to OrbitYaw as the look-around blends in
        public static float ViewYaw
        {
            get { return Mathf.LerpAngle(180f, OrbitYaw, Mathf.SmoothStep(0f, 1f, LookBlend)); }
        }

        // The picture was taken from the shoulder or orbit this frame
        public static bool Drawn { get; private set; }
        static Vector3 drawPosition;

        Transform movedCamera;
        Vector3 eyeLocal;
        float distance = -1f;
        float orbitDistance = -1f;

        public static void EnsureExists()
        {
            if (instance != null)
                return;

            GameObject go = new GameObject("Over The Shoulder Camera");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<ShoulderCamera>();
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
            // A camera left on the shoulder (a frame that didn't finish rendering) goes home first
            PutBack();
            Drawn = false;
            Blend = Mathf.MoveTowards(Blend, Wanted ? 1f : 0f, Time.unscaledDeltaTime / blendSeconds);
            LookBlend = Mathf.MoveTowards(LookBlend, LookAround ? 1f : 0f, Time.unscaledDeltaTime / (LookAround ? lookInSeconds : lookOutSeconds));
            if (Blend <= 0f)
                distance = -1f;
            if (LookBlend <= 0f)
                orbitDistance = -1f;
        }

        // The look-around's rotation is real (see the top): set after everything has updated, so the next
        // frame's sprites and the sky already face the camera
        void LateUpdate()
        {
            if (LookBlend <= 0f)
                return;
            Camera cam = MainCamera;
            Vector3 focus;
            float yaw;
            if (cam == null || !Focus(out focus, out yaw))
                return;

            Quaternion orbit = Quaternion.LookRotation(-OrbitDirection(yaw), Vector3.up);
            cam.transform.rotation = Quaternion.Slerp(EyeRotation(yaw), orbit, Mathf.SmoothStep(0f, 1f, LookBlend));
        }

        static Camera MainCamera
        {
            get { return GameManager.HasInstance ? GameManager.Instance.MainCamera : null; }
        }

        // The middle of the player's body, and which way they face
        static bool Focus(out Vector3 focus, out float yaw)
        {
            focus = Vector3.zero;
            yaw = 0f;
            if (!GameManager.HasInstance || GameManager.Instance.PlayerObject == null)
                return false;

            Transform player = GameManager.Instance.PlayerObject.transform;
            CharacterController controller = GameManager.Instance.PlayerController;
            focus = (controller != null ? player.TransformPoint(controller.center) : player.position) + Vector3.up * 0.15f;
            yaw = player.eulerAngles.y;
            return true;
        }

        // From the player to the orbiting camera
        static Vector3 OrbitDirection(float playerYaw)
        {
            return Quaternion.Euler(-OrbitPitch, playerYaw + OrbitYaw, 0f) * Vector3.forward;
        }

        // Where the player's own eyes look (the camera's rotation if nothing else had turned it)
        static Quaternion EyeRotation(float playerYaw)
        {
            PlayerMouseLook look = GameManager.Instance.PlayerMouseLook;
            return Quaternion.Euler(look != null ? look.Pitch : 0f, playerYaw, 0f);
        }

        void BeforeRender(Camera camera)
        {
            if ((Blend <= 0f && LookBlend <= 0f) || camera == null || camera != MainCamera)
                return;

            Transform t = camera.transform;
            movedCamera = t;
            eyeLocal = t.localPosition;

            Vector3 eye = t.position;
            Vector3 focus;
            float playerYaw;
            bool haveFocus = Focus(out focus, out playerYaw);

            // The shoulder's offsets follow the player's eyes, not a camera the look-around has turned
            Quaternion axes = LookBlend > 0f && haveFocus ? EyeRotation(playerYaw) : t.rotation;

            Vector3 position = eye;
            if (Blend > 0f)
                position = ShoulderPosition(eye, axes);

            if (LookBlend > 0f && haveFocus)
                position = Vector3.Lerp(position, OrbitPosition(focus, playerYaw), Mathf.SmoothStep(0f, 1f, LookBlend));

            drawPosition = position;
            t.position = position;
            Drawn = true;
        }

        Vector3 ShoulderPosition(Vector3 eye, Quaternion axes)
        {
            float k = Mathf.SmoothStep(0f, 1f, Blend);
            Vector3 want = eye + (axes * Vector3.right * Side + axes * Vector3.up * Up - axes * Vector3.forward * Back) * k;
            Vector3 way = want - eye;
            float length = way.magnitude;
            if (length < 0.001f)
                return eye;
            way /= length;

            // Walls: from the head toward the spot, stopping short of whatever is in the way
            float allowed = length;
            RaycastHit hit;
            if (Physics.SphereCast(eye, wallRadius, way, out hit, length, WallMask(), QueryTriggerInteraction.Ignore))
                allowed = Mathf.Max(Mathf.Min(closest * k, length), hit.distance - 0.05f);

            // In at once when something is in the way, back out smoothly
            if (distance < 0f || allowed < distance)
                distance = allowed;
            else
                distance = Mathf.MoveTowards(distance, allowed, easeOutSpeed * Time.unscaledDeltaTime);

            return eye + way * distance;
        }

        Vector3 OrbitPosition(Vector3 focus, float playerYaw)
        {
            Vector3 way = OrbitDirection(playerYaw);

            float allowed = OrbitDistance;
            RaycastHit hit;
            if (Physics.SphereCast(focus, wallRadius, way, out hit, OrbitDistance, WallMask(), QueryTriggerInteraction.Ignore))
                allowed = Mathf.Max(0.6f, hit.distance - 0.05f);

            if (orbitDistance < 0f || allowed < orbitDistance)
                orbitDistance = allowed;
            else
                orbitDistance = Mathf.MoveTowards(orbitDistance, allowed, easeOutSpeed * Time.unscaledDeltaTime);

            return focus + way * orbitDistance;
        }

        static int wallMask = -1;

        // Everything but the player's own body
        static int WallMask()
        {
            if (wallMask == -1)
            {
                int mask = Physics.DefaultRaycastLayers;
                int layer = LayerMask.NameToLayer("Player");
                if (layer >= 0)
                    mask &= ~(1 << layer);
                wallMask = mask;
            }
            return wallMask;
        }

        void AfterRender(Camera camera)
        {
            if (movedCamera != null && camera != null && camera.transform == movedCamera)
                PutBack();
        }

        // (Only the position goes home: the look-around's rotation is the game's to take back when it ends)
        void PutBack()
        {
            if (movedCamera == null)
                return;
            movedCamera.localPosition = eyeLocal;
            movedCamera = null;
        }

        // Where a world point lands in the picture as it was taken (viewport fractions, z = distance ahead),
        // for things drawn over the game from the eyes' camera, like the aim point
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
