using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Mirror;
using Mirror.Discovery;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Serialization;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Game.Utility;

namespace CoopMod
{
    // Session entry:
    //  - caps a session at MaxPlayers
    //  - LAN discovery, so players can click a game instead of typing an address
    //  - shows the host/join menu (CoopConnectWindow) the first time a player is in the world without a
    //    session; afterwards it's on the pause screen
    // Mirror's NetworkManagerHUD is never drawn: CoopConnectWindow replaces it.
    public class CoopLobby : MonoBehaviour
    {
        public const int MaxPlayers = 8;

        // Must match in every copy of the game for discovery to work
        const long DiscoveryHandshake = 0x44465543_6F6F7031;   // "DFUCoop1"
        const float FoundServerLifetime = 8f;

        public static CoopLobby Instance { get; private set; }

        class FoundServer
        {
            public string Address;
            public float LastSeen;
        }

        readonly Dictionary<long, FoundServer> found = new Dictionary<long, FoundServer>();
        readonly List<long> scratchIds = new List<long>();

        NetworkDiscovery discovery;
        bool advertising;
        bool searching;
        bool managerConfigured;

        bool shownFirstMenu;
        bool wasInSession;
        float showFirstMenuAt = -1f;

        public static void EnsureExists()
        {
            if (Instance != null)
                return;

            GameObject go = new GameObject("CoopLobby");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CoopLobby>();
        }

        void Awake()
        {
            NetworkManagerHUD.ShouldShow = () => false;

            StartGameBehaviour.OnStartGame += OnGameStarted;
            SaveLoadManager.OnLoad += OnGameLoaded;
            CoopConnectionLost.Hook();
        }

        void OnDestroy()
        {
            NetworkManagerHUD.ShouldShow = null;

            StartGameBehaviour.OnStartGame -= OnGameStarted;
            SaveLoadManager.OnLoad -= OnGameLoaded;
            CoopConnectionLost.Unhook();

            if (Instance == this)
                Instance = null;
        }

        // ------------------------------------------------------------------
        // When the menu shows
        // ------------------------------------------------------------------

        static bool InSession
        {
            get { return NetworkClient.active || NetworkServer.active; }
        }

        static bool TopWindowIs<T>() where T : class
        {
            return DaggerfallUI.Instance != null && DaggerfallUI.UIManager.TopWindow is T;
        }

        // Search the LAN while the host/join menu is open
        static bool MenuVisible()
        {
            return TopWindowIs<CoopConnectWindow>();
        }

        void OnGameStarted(object sender, System.EventArgs e)
        {
            QueueFirstMenu();
        }

        void OnGameLoaded(SaveData_v1 saveData)
        {
            QueueFirstMenu();
        }

        // Chosen on the title screen (NETWORK SETTINGS): a session can't start until there's a world to play in,
        // so it starts once the player is in one
        public static bool PendingHost { get; private set; }
        public static string PendingAddress { get; private set; }

        public static bool HasPending
        {
            get { return PendingHost || !string.IsNullOrEmpty(PendingAddress); }
        }

        public static void SetPendingHost()
        {
            PendingHost = true;
            PendingAddress = null;
        }

        public static void SetPendingJoin(string address)
        {
            PendingHost = false;
            PendingAddress = address;
        }

        public static void ClearPending()
        {
            PendingHost = false;
            PendingAddress = null;
        }

        // Once per run: first time the player is in the world and not in a session; every time with a title screen choice waiting
        void QueueFirstMenu()
        {
            if ((!shownFirstMenu || HasPending) && !InSession)
                showFirstMenuAt = Time.unscaledTime + 1f;
        }

        void StartPending()
        {
            NetworkManager manager = NetworkManager.singleton;
            bool host = PendingHost;
            string address = PendingAddress;
            ClearPending();
            if (manager == null)
                return;

            if (host)
            {
                Debug.Log("[CoopLobby] Hosting, as chosen on the title screen.");
                manager.StartHost();
            }
            else
            {
                Debug.Log("[CoopLobby] Joining " + address + ", as chosen on the title screen.");
                manager.networkAddress = address;
                manager.StartClient();
            }
        }

        void Update()
        {
            ConfigureManager();
            UpdateDiscovery();

            // A session that has ended (EXIT to the title menu, the host quit, a lost connection): the next game
            // started or loaded asks again. Without a session the player has no co-op body at all - no vanity
            // camera, no chat, nobody to play with.
            bool inSession = InSession;
            if (wasInSession && !inSession)
                shownFirstMenu = false;
            wasInSession = inSession;

            CoopConnectionLost.Tick();

            if (showFirstMenuAt > 0f && Time.unscaledTime >= showFirstMenuAt)
            {
                if (InSession || (shownFirstMenu && !HasPending))
                {
                    showFirstMenuAt = -1f;
                }
                else if (DaggerfallUI.Instance != null && DaggerfallUI.UIManager.TopWindow is DaggerfallHUD)
                {
                    // Wait for anything else opened at game start (a message, the start prompt) to close
                    showFirstMenuAt = -1f;
                    shownFirstMenu = true;
                    if (HasPending)
                        StartPending();
                    else
                        DaggerfallUI.UIManager.PushWindow(new CoopConnectWindow(DaggerfallUI.UIManager));
                }
            }
        }

        // ------------------------------------------------------------------
        // Session size and local network discovery
        // ------------------------------------------------------------------

        void ConfigureManager()
        {
            if (managerConfigured || NetworkManager.singleton == null)
                return;
            managerConfigured = true;

            // Includes the host's own player
            NetworkManager.singleton.maxConnections = MaxPlayers;

            try
            {
                discovery = NetworkManager.singleton.gameObject.GetComponent<NetworkDiscovery>();
                if (discovery == null)
                    discovery = NetworkManager.singleton.gameObject.AddComponent<NetworkDiscovery>();

                discovery.secretHandshake = DiscoveryHandshake;
                if (discovery.OnServerFound == null)
                    discovery.OnServerFound = new ServerFoundUnityEvent();
                discovery.OnServerFound.AddListener(OnServerFound);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[CoopLobby] Network discovery is not available: " + e.Message);
                discovery = null;
            }
        }

        // Host answers searches; a player on the menu outside a session searches.
        // Never both: they share the discovery component's sockets.
        void UpdateDiscovery()
        {
            if (discovery == null)
                return;

            try
            {
                bool wantSearch = !InSession && MenuVisible();
                bool wantAdvertise = NetworkServer.active;

                if (searching && !wantSearch)
                {
                    discovery.StopDiscovery();
                    searching = false;
                    found.Clear();
                }
                if (advertising && !wantAdvertise)
                {
                    discovery.StopDiscovery();
                    advertising = false;
                }

                if (wantAdvertise && !advertising)
                {
                    discovery.AdvertiseServer();
                    advertising = true;
                }
                else if (wantSearch && !searching)
                {
                    found.Clear();
                    discovery.StartDiscovery();
                    searching = true;
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[CoopLobby] Network discovery stopped: " + e.Message);
                discovery = null;
            }

            // Drop games that stopped answering
            scratchIds.Clear();
            foreach (KeyValuePair<long, FoundServer> entry in found)
            {
                if (Time.unscaledTime > entry.Value.LastSeen + FoundServerLifetime)
                    scratchIds.Add(entry.Key);
            }
            foreach (long id in scratchIds)
                found.Remove(id);
        }

        void OnServerFound(ServerResponse response)
        {
            if (response.EndPoint == null)
                return;

            FoundServer server;
            if (!found.TryGetValue(response.serverId, out server))
            {
                server = new FoundServer();
                found.Add(response.serverId, server);
            }
            server.Address = response.EndPoint.Address.ToString();
            server.LastSeen = Time.unscaledTime;
        }

        // LAN games found, by address (for CoopConnectWindow)
        public bool CanSearch
        {
            get { return discovery != null; }
        }

        public List<string> FoundAddresses()
        {
            List<string> addresses = new List<string>();
            foreach (FoundServer server in found.Values)
            {
                if (!addresses.Contains(server.Address))
                    addresses.Add(server.Address);
            }
            addresses.Sort();
            return addresses;
        }

        // This machine's LAN address, shown to the host for others to type
        public static string LocalAddress()
        {
            try
            {
                foreach (IPAddress address in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                {
                    if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                        return address.ToString();
                }
            }
            catch (System.Exception)
            {
            }
            return "this computer";
        }
    }

}
