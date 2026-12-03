// vis2k: GUILayout instead of spacey += ...; removed Update hotkeys to avoid
// confusion if someone accidentally presses one.
using System;
using UnityEngine;

namespace Mirror
{
    /// <summary>Shows NetworkManager controls in a GUI at runtime.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Network/NetworkManagerHUD")]
    [RequireComponent(typeof(NetworkManager))]
    [HelpURL("https://mirror-networking.gitbook.io/docs/components/network-manager-hud")]
    public class NetworkManagerHUD : MonoBehaviour
    {
        NetworkManager manager;

        [Obsolete("showGUI will be removed unless someone has a valid use case. Simply use or don't use the HUD component.")]
        public bool showGUI = true;

        public int offsetX;
        public int offsetY;

        void Awake()
        {
            manager = GetComponent<NetworkManager>();
        }

        // Co-op: lets the game decide when the HUD may be drawn (Mirror can't see the game's own code).
        // Left unset, the HUD is always drawn.
        public static Func<bool> ShouldShow;

        // Co-op: when this says so, the HUD fills the screen: a dark backdrop with the same controls,
        // larger and centred. Used for the menu shown when the game first starts.
        public static Func<bool> Fullscreen;

        // Co-op: drawn under the host/join buttons while not connected (games found on the local network)
        public static Action DrawExtra;

        void OnGUI()
        {
#pragma warning disable 618
            if (!showGUI) return;
#pragma warning restore 618

            if (ShouldShow != null && !ShouldShow()) return;

            if (Fullscreen != null && Fullscreen())
            {
                // In front of the game's own UI
                GUI.depth = -100;

                Color oldColor = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.88f);
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
                GUI.color = oldColor;

                // Everything is drawn as if the screen were 400 units tall, then scaled up to fit
                float scale = Mathf.Max(1f, Screen.height / 400f);
                Matrix4x4 oldMatrix = GUI.matrix;
                GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

                const float width = 260f;
                GUILayout.BeginArea(new Rect((Screen.width / scale - width) / 2f, 0, width, Screen.height / scale));
                GUILayout.FlexibleSpace();
                GUILayout.Label("CO-OP SESSION");
                GUILayout.Label("Host a game for others to join, or join one.");
                GUILayout.Space(8);
                DrawControls();
                GUILayout.Space(8);
                GUILayout.Label("Press Escape to close. This menu is also on the pause screen.");
                GUILayout.FlexibleSpace();
                GUILayout.EndArea();

                GUI.matrix = oldMatrix;
                return;
            }

            // Co-op: anchored to the bottom centre of the screen instead of the top left.
            // The flexible space pushes the controls down to the bottom of the area.
            GUILayout.BeginArea(new Rect((Screen.width - 215) / 2 + offsetX, offsetY, 215, Screen.height - 10));
            GUILayout.FlexibleSpace();
            DrawControls();
            GUILayout.EndArea();
        }

        void DrawControls()
        {
            if (!NetworkClient.isConnected && !NetworkServer.active)
            {
                StartButtons();
                if (!NetworkClient.active && DrawExtra != null)
                    DrawExtra();
            }
            else
            {
                StatusLabels();
            }

            // client ready
            if (NetworkClient.isConnected && !NetworkClient.ready)
            {
                if (GUILayout.Button("Client Ready"))
                {
                    NetworkClient.Ready();
                    if (NetworkClient.localPlayer == null)
                    {
                        NetworkClient.AddPlayer();
                    }
                }
            }

            StopButtons();
        }

        void StartButtons()
        {
            if (!NetworkClient.active)
            {
                // Server + Client
                if (Application.platform != RuntimePlatform.WebGLPlayer)
                {
                    if (GUILayout.Button("Host (Server + Client)"))
                    {
                        manager.StartHost();
                    }
                }

                // Client + IP
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Client"))
                {
                    manager.StartClient();
                }
                manager.networkAddress = GUILayout.TextField(manager.networkAddress);
                GUILayout.EndHorizontal();

                // Server Only
                if (Application.platform == RuntimePlatform.WebGLPlayer)
                {
                    // cant be a server in webgl build
                    GUILayout.Box("(  WebGL cannot be server  )");
                }
                else
                {
                    if (GUILayout.Button("Server Only")) manager.StartServer();
                }
            }
            else
            {
                // Connecting
                GUILayout.Label("Connecting to " + manager.networkAddress + "..");
                if (GUILayout.Button("Cancel Connection Attempt"))
                {
                    manager.StopClient();
                }
            }
        }

        void StatusLabels()
        {
            // server / client status message
            if (NetworkServer.active)
            {
                GUILayout.Label("Server: active. Transport: " + Transport.activeTransport);
            }
            if (NetworkClient.isConnected)
            {
                GUILayout.Label("Client: address=" + manager.networkAddress);
            }
        }

        void StopButtons()
        {
            // stop host if host mode
            if (NetworkServer.active && NetworkClient.isConnected)
            {
                if (GUILayout.Button("Stop Host"))
                {
                    manager.StopHost();
                }
            }
            // stop client if client-only
            else if (NetworkClient.isConnected)
            {
                if (GUILayout.Button("Stop Client"))
                {
                    manager.StopClient();
                }
            }
            // stop server if server-only
            else if (NetworkServer.active)
            {
                if (GUILayout.Button("Stop Server"))
                {
                    manager.StopServer();
                }
            }
        }
    }
}
