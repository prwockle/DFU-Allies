using System.Collections.Generic;
using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Utility;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;

namespace CoopMod
{
    // Mod-made talkable NPC - Prenni'dine, who greets players in Purgatory and explains how things work.
    //
    // Behaves like DFU's static townsfolk: fixed position and facing. He never speaks first: the player aims
    // at him and presses Activate (see talkGrace for what does not count). Drawn from five views (front, front quarter, side, back quarter, back; far side = near side
    // flipped) so he can be walked around. PNGs in Resources/NpcSprites as
    // <sprite name>_<pose>_<view>.png.bytes (views f, fr, r, rb, b), at human enemy pixel size and scale.
    // Two poses: idle (standing) and talking (dancing about).
    //
    // Dialogue shown like a book page: a description line, quoted words, maybe an action line (open,
    // pages, close). Boxes sit at the bottom of the screen so he stays in view.
    //
    // Usage: put on an empty object (or use the Prennidine prefab). Position = feet, forward (blue arrow)
    // = facing. Sprite, shadow and collider are created at runtime.
    //
    // Also appears once in the world: right after each player's start, a few steps ahead, with a line about
    // where they landed (see CoopSpawnHelper.MeetMentor and AppearBeforePlayer). Gone once he's spoken,
    // or the player walks off or uses a door.
    //
    // Local only: nothing about him is networked.
    public class CoopMentorNpc : MonoBehaviour
    {
        [Tooltip("What he is called.")]
        public string npcName = "Prenni'dine";

        [Tooltip("The first part of his pictures' file names in Resources/NpcSprites.")]
        public string spriteName = "pren";

        [Tooltip("His pose while nobody is talking to him: the middle of those file names.")]
        public string idlePose = "stand";

        [Tooltip("His pose while someone is talking to him.")]
        public string talkPose = "dance";

        [Tooltip("Told before his words, in the first box: what the player sees.")]
        [TextArea(2, 6)]
        public string opening = "Standing before you is a harlequin person in strange, ornate dress. They bow to you as you approach them, then gesture flamboyantly as they address you,";

        [Tooltip("What he says when spoken to, one box after another; each is put in quotes. Long lines are broken to fit, and a new line starts a new line.")]
        [TextArea(2, 6)]
        public string[] pages =
        {
            "Aha! There you are. I am Prenni'dine. I keep this room, such as it is.",
            "It lies a little outside the world of Tamriel. You may wait here until the rest of your party has found their way here.",
            "When you are all ready, the fire will see you on your way together.",
        };

        [Tooltip("Told after his words, in the last box: what he does next. May be left empty.")]
        [TextArea(2, 6)]
        public string closing = "";

        [Tooltip("His voice: the first part of the file names in Resources/NpcVoice. Page 1 plays <voice>_1, page 2 <voice>_2, and so on; a page with no file is silent.")]
        public string voice = "intro";

        // Characters per line in DFU message boxes
        const int lineLength = 46;

        [Tooltip("How close a player must be to speak to him, in metres.")]
        public float activateDistance = 3.2f;

        // A press with the dot this close beside him still counts, in metres
        const float nearMiss = 0.3f;

        [Tooltip("Shown and spoken to only while the player is in the room before the game. (The room stays where it is after they leave, and the world's own places can pass through it.)")]
        public bool onlyInPurgatory = true;

        [Tooltip("Gone for good once he has had his say - or once the player has walked off or gone through a door.")]
        public bool vanishAfterSpeaking = false;

        // In the world: how far the player can go before he vanishes
        const float leftBehind = 60f;

        // He never starts talking by himself, and not on a stray press either: the world must have been in plain
        // view this long (a press that closed a message, the clicks that start a game), then the player must aim
        // at him and press Activate
        const float talkGrace = 1.5f;

        // Human enemies' draw scale relative to their pictures
        const float pictureScale = (1f - 70f / 256f) * MeshReader.GlobalScale;

        static readonly string[] views = { "f", "fr", "r", "rb", "b" };
        static Mesh quad, quadMirrored;

        Texture2D[] idlePictures, talkPictures;
        GameObject sprite;
        MeshFilter spriteFilter;
        MeshRenderer spriteRenderer;
        CapsuleCollider body;
        float tallest;
        bool ready;
        bool speaking;
        float inViewSince = -1f;   // when the world last came into plain view (no menu, message or pause)

        void Start()
        {
            talkPictures = LoadPose(talkPose);
            idlePictures = LoadPose(idlePose);

            // Each pose substitutes for the other; neither = nothing to show
            if (talkPictures == null)
                talkPictures = idlePictures;
            if (idlePictures == null)
                idlePictures = talkPictures;
            if (talkPictures == null)
            {
                Debug.LogWarning("[CoopMentorNpc] No pictures found for '" + spriteName + "' in Resources/NpcSprites.");
                enabled = false;
                return;
            }

            MakeQuads();
            sprite = new GameObject(npcName + " (picture)");
            sprite.transform.SetParent(transform, false);
            spriteFilter = sprite.AddComponent<MeshFilter>();
            spriteRenderer = sprite.AddComponent<MeshRenderer>();
            spriteRenderer.sharedMaterial = MaterialReader.CreateBillboardMaterial();

            // Collider: something to bump into, and something for the game to stand on the floor
            body = gameObject.GetComponent<CapsuleCollider>();
            if (body == null)
                body = gameObject.AddComponent<CapsuleCollider>();
            body.height = tallest;
            body.radius = 0.3f;
            body.center = new Vector3(0f, tallest * 0.5f, 0f);

            ready = true;
        }

        // false = not in Purgatory, no send-offs
        public static bool Enabled = true;

        bool Present
        {
            get { return Enabled && (!onlyInPurgatory || CoopSpawnRedirect.InPurgatory); }
        }

        void LateUpdate()
        {
            if (!ready)
                return;

            bool present = Present;
            if (sprite.activeSelf != present)
                sprite.SetActive(present);
            if (body.enabled != present)
                body.enabled = present;
            if (!present || !GameManager.HasInstance)
                return;

            Camera cam = GameManager.Instance.MainCamera;
            if (cam == null)
                return;

            // Viewing angle: 0 = front, 180 = behind, positive = his right side
            Vector3 toCamera = cam.transform.position - transform.position;
            toCamera.y = 0f;
            Vector3 facing = transform.forward;
            facing.y = 0f;
            float angle = Vector3.SignedAngle(facing, toCamera, Vector3.up);
            float turned = Mathf.Abs(angle);
            int view = turned < 22.5f ? 0 : turned < 67.5f ? 1 : turned < 112.5f ? 2 : turned < 157.5f ? 3 : 4;

            // Pictures face the viewer's left (his left side); flip for his right side
            Texture2D picture = (speaking ? talkPictures : idlePictures)[view];
            bool mirror = angle > 0f && view != 0 && view != 4;

            float height = picture.height * pictureScale;
            float width = picture.width * pictureScale;

            // Feet on the floor, facing the camera. (Respects any scaling on his object.)
            Vector3 look = cam.transform.forward;
            look.y = 0f;
            if (look.sqrMagnitude < 0.0001f)
                look = -toCamera;
            Transform t = sprite.transform;
            t.position = transform.position + Vector3.up * (height * 0.5f);
            t.rotation = Quaternion.LookRotation(look.normalized, Vector3.up);
            Vector3 parent = transform.lossyScale;
            t.localScale = new Vector3(
                width / Mathf.Max(0.0001f, Mathf.Abs(parent.x)),
                height / Mathf.Max(0.0001f, Mathf.Abs(parent.y)),
                1f);

            spriteFilter.sharedMesh = mirror ? quadMirrored : quad;
            if (spriteRenderer.sharedMaterial.mainTexture != picture)
                spriteRenderer.sharedMaterial.mainTexture = picture;
        }

        void Update()
        {
            if (!ready || speaking || !Present || !GameManager.HasInstance)
                return;

            // In-game only, not through a menu: and how long it has been so
            IUserInterfaceWindow top = DaggerfallUI.UIManager.TopWindow;
            if (GameManager.IsGamePaused || (top != null && !(top is DaggerfallHUD)))
            {
                inViewSince = -1f;
                return;
            }
            if (inViewSince < 0f)
                inViewSince = Time.unscaledTime;

            if (vanishAfterSpeaking && GameManager.Instance.PlayerObject != null
                && Vector3.Distance(GameManager.Instance.PlayerObject.transform.position, transform.position) > leftBehind)
            {
                Vanish();
                return;
            }

            Camera cam = GameManager.Instance.MainCamera;
            if (cam == null || Time.unscaledTime - inViewSince < talkGrace)
                return;

            // A fresh press of Activate...
            if (!InputManager.Instance.ActionStarted(InputManager.Actions.ActivateCenterObject))
                return;

            // ...with the crosshair on him, close enough (not merely somewhere near: the bonfire is next to him)
            int mask = Physics.DefaultRaycastLayers;
            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer >= 0)
                mask &= ~(1 << playerLayer);
            // (Aimed through the middle of the picture over the shoulder, see CoopAim. A near miss still counts: he is
            // thin, and the ring is not easy to hold on him.)
            float reach = activateDistance;
            RaycastHit hit;
            if (!Physics.Raycast(cam.transform.position, CoopAim.Forward(cam), out hit, reach, mask, QueryTriggerInteraction.Ignore)
                || hit.collider != body)
            {
                if (!Physics.SphereCast(cam.transform.position, nearMiss, CoopAim.Forward(cam), out hit, reach, mask, QueryTriggerInteraction.Ignore)
                    || hit.collider != body)
                    return;
            }

            // "Info" mode names the target; any other mode = wants to talk
            PlayerActivate activate = GameManager.Instance.PlayerActivate;
            if (activate != null && activate.CurrentMode == PlayerActivateModes.Info)
            {
                DaggerfallUI.AddHUDText("You see " + npcName + ".");
                return;
            }

            Speak(0);
        }

        // Text boxes one after another, each closed with a click
        void Speak(int page)
        {
            // A click on a box ends that page's voice; the next page's follows
            StopVoice();

            if (pages == null || page >= pages.Length)
            {
                speaking = false;
                if (vanishAfterSpeaking)
                    Vanish(true);
                return;
            }

            speaking = true;
            PlayVoice(page);
            List<string> lines = new List<string>();
            if (page == 0 && !string.IsNullOrEmpty(opening))
            {
                Wrap(opening, lines);
                lines.Add("");
            }
            Wrap("\"" + (pages[page] ?? "").Trim() + "\"", lines);
            if (page == pages.Length - 1 && !string.IsNullOrEmpty(closing))
            {
                lines.Add("");
                Wrap(closing, lines);
            }

            // Same as DaggerfallUI.MessageBox, but low on the screen so he stays in view
            DaggerfallMessageBox box = new DaggerfallMessageBox(DaggerfallUI.UIManager, DaggerfallUI.UIManager.TopWindow);
            box.SetText(lines.ToArray());
            box.ClickAnywhereToClose = true;
            SitAtBottom(box);
            box.OnClose += () => Speak(page + 1);
            box.Show();
        }

        AudioSource voiceSource;

        // This page's recording, if there is one. Plain (not 3D) sound at the game's sound volume, so it is heard the
        // same wherever he stands, and still plays while the game is held still behind the box.
        void PlayVoice(int page)
        {
            if (string.IsNullOrEmpty(voice))
                return;

            AudioClip clip = Resources.Load<AudioClip>("NpcVoice/" + voice + "_" + (page + 1));
            if (clip == null)
                return;

            if (voiceSource == null)
            {
                voiceSource = gameObject.AddComponent<AudioSource>();
                voiceSource.playOnAwake = false;
                voiceSource.spatialBlend = 0f;
                voiceSource.ignoreListenerPause = true;
            }
            voiceSource.volume = DaggerfallUnity.Settings.SoundVolume;
            voiceSource.clip = clip;
            voiceSource.Play();
        }

        void StopVoice()
        {
            if (voiceSource != null && voiceSource.isPlaying)
                voiceSource.Stop();
        }

        // Gap between the box and the bottom of the screen, in menu units (screen is 320 x 200)
        const int boxBottomGap = 4;

        // The box is one parchment panel on the window's native panel, centred by default: dock it to the bottom
        static void SitAtBottom(DaggerfallMessageBox box)
        {
            foreach (BaseScreenComponent part in box.NativePanel.Components)
            {
                Panel parchment = part as Panel;
                if (parchment == null)
                    continue;

                parchment.VerticalAlignment = VerticalAlignment.Bottom;
                box.NativePanel.BottomMargin = boxBottomGap;
                return;
            }
        }

        // Wrap text to the box: at its own line breaks, and between words where a line would overflow
        static void Wrap(string text, List<string> lines)
        {
            foreach (string paragraph in text.Replace("\r", "").Split('\n'))
            {
                string line = "";
                foreach (string word in paragraph.Split(' '))
                {
                    if (word.Length == 0)
                        continue;
                    if (line.Length > 0 && line.Length + 1 + word.Length > lineLength)
                    {
                        lines.Add(line);
                        line = "";
                    }
                    line = line.Length > 0 ? line + " " + word : word;
                }
                lines.Add(line);
            }
        }

        // Five views of a pose, or null. Missing views borrow a neighbour.
        Texture2D[] LoadPose(string pose)
        {
            if (string.IsNullOrEmpty(pose))
                return null;

            Texture2D[] pictures = new Texture2D[5];
            for (int i = 0; i < views.Length; i++)
            {
                TextAsset file = Resources.Load<TextAsset>("NpcSprites/" + spriteName + "_" + pose + "_" + views[i] + ".png");
                if (file == null)
                    continue;

                Texture2D picture = new Texture2D(2, 2, TextureFormat.ARGB32, false);
                if (!picture.LoadImage(file.bytes))
                    continue;
                picture.filterMode = FilterMode.Point;
                picture.wrapMode = TextureWrapMode.Clamp;
                pictures[i] = picture;
                tallest = Mathf.Max(tallest, picture.height * pictureScale);
            }

            if (pictures[0] == null)
                return null;
            if (pictures[4] == null)
                pictures[4] = pictures[0];
            if (pictures[2] == null)
                pictures[2] = pictures[1] ?? pictures[3] ?? pictures[0];
            if (pictures[1] == null)
                pictures[1] = pictures[2];
            if (pictures[3] == null)
                pictures[3] = pictures[4];
            return pictures;
        }

        // ------------------------------------------------------------------
        // Out in the world
        // ------------------------------------------------------------------

        // Place him in front of the local player, facing them, ready to talk and leave. Null if there's no room.
        public static CoopMentorNpc AppearBeforePlayer(string voice, string opening, string closing, params string[] pages)
        {
            if (!Enabled)
                return null;
            GameManager game = GameManager.HasInstance ? GameManager.Instance : null;
            if (game == null || game.PlayerObject == null || game.MainCamera == null)
                return null;

            Transform player = game.PlayerObject.transform;
            Vector3 eye = game.MainCamera.transform.position;
            Vector3 ahead = player.forward;
            ahead.y = 0f;
            ahead = ahead.sqrMagnitude > 0.0001f ? ahead.normalized : Vector3.forward;

            int mask = Physics.DefaultRaycastLayers;
            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer >= 0)
                mask &= ~(1 << playerLayer);

            // A couple of steps ahead if possible; otherwise anywhere around them
            float[] turns = { 0f, 35f, -35f, 70f, -70f, 110f, -110f, 180f };
            foreach (float turn in turns)
            {
                Vector3 way = Quaternion.Euler(0f, turn, 0f) * ahead;
                float distance = 2.6f;
                RaycastHit hit;
                if (Physics.Raycast(eye, way, out hit, distance + 0.6f, mask, QueryTriggerInteraction.Ignore))
                    distance = hit.distance - 0.6f;
                if (distance < 1.4f)
                    continue;

                if (!Physics.Raycast(eye + way * distance, Vector3.down, out hit, 6f, mask, QueryTriggerInteraction.Ignore))
                    continue;

                GameObject go = new GameObject("Prenni'dine");
                go.transform.position = hit.point;
                Vector3 toPlayer = player.position - hit.point;
                toPlayer.y = 0f;
                go.transform.rotation = Quaternion.LookRotation(toPlayer.sqrMagnitude > 0.0001f ? toPlayer.normalized : -way, Vector3.up);

                CoopMentorNpc npc = go.AddComponent<CoopMentorNpc>();
                npc.onlyInPurgatory = false;
                npc.vanishAfterSpeaking = true;
                npc.pages = pages;
                npc.opening = opening;
                npc.closing = closing;
                npc.voice = voice;
                return npc;
            }
            return null;
        }

        void OnEnable()
        {
            FloatingOrigin.OnPositionUpdate += OnWorldMoved;
            PlayerEnterExit.OnTransitionInterior += OnPlayerWentThroughDoor;
            PlayerEnterExit.OnTransitionExterior += OnPlayerWentThroughDoor;
            PlayerEnterExit.OnTransitionDungeonInterior += OnPlayerWentThroughDoor;
            PlayerEnterExit.OnTransitionDungeonExterior += OnPlayerWentThroughDoor;
        }

        void OnDisable()
        {
            FloatingOrigin.OnPositionUpdate -= OnWorldMoved;
            PlayerEnterExit.OnTransitionInterior -= OnPlayerWentThroughDoor;
            PlayerEnterExit.OnTransitionExterior -= OnPlayerWentThroughDoor;
            PlayerEnterExit.OnTransitionDungeonInterior -= OnPlayerWentThroughDoor;
            PlayerEnterExit.OnTransitionDungeonExterior -= OnPlayerWentThroughDoor;
        }

        // Outdoors the game periodically shifts the whole world back towards the origin; move him with it
        // (Purgatory isn't shifted, so neither is he there)
        void OnWorldMoved(Vector3 offset)
        {
            if (!onlyInPurgatory)
                transform.position += offset;
        }

        void OnPlayerWentThroughDoor(PlayerEnterExit.TransitionEventArgs args)
        {
            if (vanishAfterSpeaking)
                Vanish();
        }

        // The game's own magic cast sound (spell sound ID 349)
        const uint magicCastSoundId = 349;

        // withSound: leaving in front of the player, with a spell's flourish. (Walked off or through a door: unseen.)
        void Vanish(bool withSound = false)
        {
            if (this == null || gameObject == null)
                return;

            if (withSound && DaggerfallUI.HasInstance && DaggerfallUnity.HasInstance)
            {
                try
                {
                    int index = DaggerfallUnity.Instance.SoundReader.GetSoundIndex(magicCastSoundId);
                    DaggerfallUI.Instance.DaggerfallAudioSource.PlayClipAtPoint(index, transform.position + Vector3.up * (tallest * 0.5f));
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning("[CoopMentorNpc] Could not play his vanishing sound: " + e.Message);
                }
            }

            Destroy(gameObject);
        }

        // A flat quad for the picture, and its mirrored twin
        static void MakeQuads()
        {
            if (quad != null)
                return;

            Vector3[] corners =
            {
                new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f),
            };
            int[] triangles = { 0, 2, 1, 2, 3, 1 };
            Vector3[] normals = { Vector3.back, Vector3.back, Vector3.back, Vector3.back };

            quad = new Mesh();
            quad.name = "CoopNpcQuad";
            quad.vertices = corners;
            quad.triangles = triangles;
            quad.normals = normals;
            quad.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };

            quadMirrored = new Mesh();
            quadMirrored.name = "CoopNpcQuadMirrored";
            quadMirrored.vertices = corners;
            quadMirrored.triangles = triangles;
            quadMirrored.normals = normals;
            quadMirrored.uv = new[] { new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) };
        }

        // Editor gizmo (nothing visible until play): outline, and a facing line from his chest
        void OnDrawGizmos()
        {
            const float height = 2.1f, width = 0.9f;
            Gizmos.color = new Color(1f, 0.85f, 0.2f, 1f);
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.DrawWireCube(new Vector3(0f, height * 0.5f, 0f), new Vector3(width, height, 0.05f));
            Gizmos.DrawLine(new Vector3(0f, height * 0.6f, 0f), new Vector3(0f, height * 0.6f, 0.9f));
            Gizmos.DrawWireSphere(new Vector3(0f, height * 0.6f, 0.9f), 0.06f);
        }
    }
}
