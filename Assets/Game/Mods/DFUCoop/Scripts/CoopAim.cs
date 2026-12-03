using UnityEngine;

namespace CoopMod
{
    // Where the game aims, over the shoulder.
    //
    // The game aims everything the player does - strikes, arrows, spells, activating a door or a person - from
    // the camera at the eyes, straight ahead. Over the shoulder the picture is taken from beside and behind the
    // head, so what is under the middle of the picture is NOT what is straight ahead of the eyes, and a press on
    // something that looks dead centre can miss it. As in other third-person games the middle of the picture is
    // the aim instead: the line through it is followed until it meets something, and the game's aim runs from the
    // eyes to that spot. The camera itself is not moved (the game still sees it at the eyes), only the direction
    // the game is told to aim along, which every place that reads the camera's forward asks for here.
    public static class CoopAim
    {
        const float range = 60f;
        const float widest = 35f;       // degrees the aim may turn from where the eyes face (a wall right beside the shoulder)

        static int mask = -1;

        // Over the shoulder, not looking around: the middle of the picture is the aim
        public static bool Active
        {
            get { return PlayerProxySync.ShoulderOn && !PlayerProxySync.VanityOn && CoopShoulderView.Blend > 0.01f; }
        }

        // The way the game should aim from this camera (it is at the eyes whenever the game asks)
        public static Vector3 Forward(Camera camera)
        {
            return camera != null ? Forward(camera.transform) : Vector3.forward;
        }

        public static Vector3 Forward(Transform t)
        {
            if (t == null)
                return Vector3.forward;

            if (!Active)
                return t.forward;

            Vector3 eyes = t.position;
            Vector3 pivot = eyes + t.rotation * CoopShoulderView.AimPivotOffset;

            // What the middle of the picture meets (the line starts level with the eyes: nothing between the camera
            // and the head, such as the player's own body, counts)
            Vector3 target = pivot + t.forward * range;
            RaycastHit hit;
            if (Physics.Raycast(pivot, t.forward, out hit, range, Mask(), QueryTriggerInteraction.Ignore))
                target = hit.point;

            Vector3 way = target - eyes;
            if (way.sqrMagnitude < 0.04f)
                return t.forward;
            way.Normalize();

            // Not too far from where the eyes face
            float angle = Vector3.Angle(t.forward, way);
            if (angle > widest)
                way = Vector3.Slerp(t.forward, way, widest / angle).normalized;
            return way;
        }

        // Everything but the player's own body
        static int Mask()
        {
            if (mask == -1)
            {
                mask = Physics.DefaultRaycastLayers;
                int layer = LayerMask.NameToLayer("Player");
                if (layer >= 0)
                    mask &= ~(1 << layer);
            }
            return mask;
        }
    }
}
