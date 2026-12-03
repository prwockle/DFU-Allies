#if UNIVOICE_MIRROR_NETWORK
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Android;

using Adrenak.UniVoice;
using Adrenak.UniVoice.Networks;
using Adrenak.UniVoice.Outputs;
using Adrenak.UniVoice.Inputs;
using Adrenak.UniVoice.Filters;
using Adrenak.UniMic;
using Adrenak.UnityOpus;

using DaggerfallWorkshop.Game;

namespace CoopMod
{
    // Proximity voice chat. Based on UniVoice's Mirror sample (session/encode/decode setup from
    // GroupVoiceCallMirrorSample), plus:
    //  - 3D positioning: each peer's AudioSource follows their PlayerProxySync, matched via the
    //    voicePeerId each proxy broadcasts.
    //  - Indoor/outdoor lowpass per peer, driven by the LOCAL listener's environment.
    //  - Listen from connect, mic or not; the mic only controls sending.
    //  - Per-player volume and mute, keyed by character name.
    //  - Push-to-talk.
    public class CoopVoiceChat : MonoBehaviour
    {
        public static CoopVoiceChat Instance;

        [Header("Proximity")]
        public float minDistance = 2f;
        public float maxDistance = 30f;

        [Header("Environment lowpass")]
        public float outdoorCutoff = 22000f; // effectively off
        public float indoorCutoff = 3500f;   // muffled

        [Header("Environment reverb")]
        public AudioReverbPreset dungeonReverb = AudioReverbPreset.StoneCorridor;
        public AudioReverbPreset buildingReverb = AudioReverbPreset.Room;

        [Header("Walls")]
        [Tooltip("Voices are quieter and more muffled when there is a wall or floor between you and the speaker.")]
        public bool wallsBlockVoices = true;
        [Tooltip("How loud a voice is through a single thin wall (1 = no change).")]
        [Range(0f, 1f)] public float blockedVolume = 0.45f;
        [Tooltip("Beyond that, the voice halves in loudness for every this many metres of blocked space in between.")]
        public float blockedHalvingDistance = 5f;
        [Tooltip("Lowpass cutoff for a fully blocked voice.")]
        public float blockedCutoff = 1200f;

        [Header("Speaking indicator")]
        [Tooltip("Input sensitivity (0-100) until the player moves the slider in the voice settings window. Higher picks up quieter sound.")]
        [Range(0, 100)] public int micSensitivity = 70;
        public int speakingHoldMilliseconds = 400;

        const float joinRequestInterval = 2f;

        ClientSession<int> session;
        MirrorClient client;
        MirrorServer server;
        float nextJoinRequestTime;
        readonly Dictionary<int, AudioSource> peerAudio = new Dictionary<int, AudioSource>();
        readonly Dictionary<int, PeerVoice> peerVoices = new Dictionary<int, PeerVoice>();
        readonly Dictionary<int, PlayerProxySync> peerProxies = new Dictionary<int, PlayerProxySync>();
        readonly Dictionary<int, AudioLowPassFilter> peerLowpass = new Dictionary<int, AudioLowPassFilter>();
        readonly Dictionary<int, AudioReverbFilter> peerReverb = new Dictionary<int, AudioReverbFilter>();
        int localPeerId = -1;

        // Set by VoiceSettingsWindow. -1 / out of range = first available device.
        // Changeable while the mic is off; applies next time it's turned on.
        int selectedDeviceIndex = -1;
        const string devicePref = "CoopVoiceMicDevice";
        const string micOnPref = "CoopVoiceMicOn";

        public int SelectedDeviceIndex
        {
            get
            {
                // Saved choice, by name (indices change with the plugged-in devices)
                if (selectedDeviceIndex < 0)
                {
                    string saved = PlayerPrefs.GetString(devicePref, "");
                    if (saved.Length > 0)
                    {
                        Mic.Init();
                        for (int i = 0; i < Mic.AvailableDevices.Count; i++)
                        {
                            if (Mic.AvailableDevices[i].Name == saved)
                            {
                                selectedDeviceIndex = i;
                                break;
                            }
                        }
                    }
                }
                return selectedDeviceIndex;
            }
            set
            {
                selectedDeviceIndex = value;
                if (value >= 0 && value < Mic.AvailableDevices.Count)
                    PlayerPrefs.SetString(devicePref, Mic.AvailableDevices[value].Name);
            }
        }

        // Mic being recorded and sent, while on
        Mic.Device micDevice;
        bool micStarting;

        // Mic sound is going out
        public bool MicRecording => micDevice != null;

        void Awake()
        {
            Instance = this;
            if (PlayerPrefs.HasKey(sensitivityPref))
                micSensitivity = Mathf.Clamp(PlayerPrefs.GetInt(sensitivityPref), 0, 100);
            pushToTalk = PlayerPrefs.GetInt(pushToTalkPref, 0) == 1;
            pushToTalkKey = (KeyCode)PlayerPrefs.GetInt(pushToTalkKeyPref, (int)KeyCode.B);
        }

        // ------------------------------------------------------------------
        // Listening: join the session once connected. Never touches the mic here, so an idle instance
        // (e.g. a ParallelSync clone) never fights over it.
        // ------------------------------------------------------------------

        void StartListening()
        {
            client = new MirrorClient();
            session = new ClientSession<int>(client, new SilentInput(), new PeerVoice.Factory());

            session.Client.YourVoiceSettings.muteAll = false;
            session.Client.YourVoiceSettings.deafenAll = false;

            client.OnJoined += (id, peerIds) =>
            {
                Debug.Log($"[CoopVoiceChat] Joined voice session with local peer id {id}. Existing peers: {string.Join(",", peerIds)}");
                localPeerId = id;
                BroadcastLocalPeerId();
                // Anything submitted before an id existed was dropped: resend current state.
                mutedPeersSent.Clear();
                client.SubmitVoiceSettings();
            };

            client.OnLeft += () =>
            {
                Debug.Log("[CoopVoiceChat] Left voice session.");
                localPeerId = -1;
                peerAudio.Clear();
                peerVoices.Clear();
                peerProxies.Clear();
                peerLowpass.Clear();
                peerReverb.Clear();
                peerClearness.Clear();
                peerClearnessTarget.Clear();
            };

            client.OnPeerJoined += id =>
            {
                Debug.Log($"[CoopVoiceChat] Peer {id} joined voice session.");
                SetupPeerAudio(id);
            };

            client.OnPeerLeft += id =>
            {
                Debug.Log($"[CoopVoiceChat] Peer {id} left voice session.");
                peerAudio.Remove(id);
                peerVoices.Remove(id);
                peerProxies.Remove(id);
                peerLowpass.Remove(id);
                peerReverb.Remove(id);
                peerClearness.Remove(id);
                peerClearnessTarget.Remove(id);
            };

            Debug.Log("[CoopVoiceChat] Listening for voices.");

            // Mic left on last time (or still on from the last session): back on, bound to this session
            if (!requestedMicEnabled && PlayerPrefs.GetInt(micOnPref, 0) == 1)
                requestedMicEnabled = true;
            if (requestedMicEnabled && micDevice == null && !micStarting)
                StartCoroutine(StartMicRoutine());
        }

        // Connection gone (left, kicked, timed out, host closed): the session went with it, and an old one keeps
        // stale peers that block the new ones. Made again on the next connect.
        void ReleaseSession()
        {
            Debug.Log("[CoopVoiceChat] Connection ended: voice session released.");
            StopMic();

            try
            {
                foreach (IAudioOutput output in session.PeerOutputs.Values)
                    output.Dispose();
                session.PeerOutputs.Clear();
                session.Dispose();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[CoopVoiceChat] Releasing the voice session: " + e.Message);
            }

            session = null;
            client = null;
            localPeerId = -1;
            peerAudio.Clear();
            peerVoices.Clear();
            peerProxies.Clear();
            peerLowpass.Clear();
            peerReverb.Clear();
            peerClearness.Clear();
            peerClearnessTarget.Clear();
            mutedPeersSent.Clear();
        }

        void SetupPeerAudio(int id)
        {
            IAudioOutput output;
            if (!session.PeerOutputs.TryGetValue(id, out output))
            {
                Debug.LogWarning($"[CoopVoiceChat] SetupPeerAudio: no PeerOutputs entry for peer {id} yet.");
                return;
            }

            PeerVoice voice = output as PeerVoice;
            if (voice == null)
            {
                Debug.LogWarning($"[CoopVoiceChat] SetupPeerAudio: PeerOutputs entry for {id} is not a PeerVoice.");
                return;
            }

            Debug.Log($"[CoopVoiceChat] SetupPeerAudio: creating playback AudioSource for peer {id}.");

            // The stream speeds playback up (stock: up to +20%) to work off a backlog, e.g. after the sender
            // or this game stalled on a load. Squeaky: keep it to a few percent.
            StreamedAudioSource stream = voice.Output.Stream;
            stream.PitchMaxCorrection = 0.05f;
            stream.PitchProportionalGain = 0.5f;
            stream.PitchDeadZoneSec = 0.04f;

            AudioSource source = voice.Output.Stream.UnityAudioSource;
            source.spatialBlend = 1f;
            source.minDistance = minDistance;
            source.maxDistance = maxDistance;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.dopplerLevel = 0f;

            AudioLowPassFilter lowpass = source.gameObject.GetComponent<AudioLowPassFilter>();
            if (lowpass == null)
                lowpass = source.gameObject.AddComponent<AudioLowPassFilter>();
            lowpass.cutoffFrequency = outdoorCutoff;

            // After the lowpass so the echo is of the muffled voice
            AudioReverbFilter reverb = source.gameObject.GetComponent<AudioReverbFilter>();
            if (reverb == null)
                reverb = source.gameObject.AddComponent<AudioReverbFilter>();
            reverb.reverbPreset = AudioReverbPreset.Off;

            peerAudio[id] = source;
            peerVoices[id] = voice;
            peerLowpass[id] = lowpass;
            peerReverb[id] = reverb;
        }

        void Update()
        {
            UpdateServer();

            if (session != null && !Mirror.NetworkClient.isConnected)
                ReleaseSession();

            if (session == null)
            {
                if (Mirror.NetworkClient.isConnected)
                    StartListening();
                else
                    return;
            }

            UpdatePushToTalk();

            // Join is requested by us (session is created after connecting), retried until the server
            // replies with our peer id. Also covers the host relay not being up yet and reconnects.
            if (client.ID == -1 && Mirror.NetworkClient.isConnected && Time.unscaledTime >= nextJoinRequestTime)
            {
                nextJoinRequestTime = Time.unscaledTime + joinRequestInterval;
                client.RequestJoin();
            }

            // Attach not-yet-positioned peer audio to proxies; update environment filters for the rest.
            float targetCutoff = GameManager.HasInstance && GameManager.Instance.IsPlayerInside ? indoorCutoff : outdoorCutoff;

            // Reverb follows the LISTENER, like the lowpass: voices echo when the listener is in a dungeon
            AudioReverbPreset targetReverb = AudioReverbPreset.Off;
            if (GameManager.HasInstance)
            {
                if (GameManager.Instance.IsPlayerInsideDungeon)
                    targetReverb = dungeonReverb;
                else if (GameManager.Instance.IsPlayerInsideBuilding)
                    targetReverb = buildingReverb;
            }

            // Wall checks are a few raycasts per speaker: run a few times a second
            bool checkWalls = Time.unscaledTime >= nextWallCheck;
            if (checkWalls)
                nextWallCheck = Time.unscaledTime + wallCheckInterval;

            foreach (var kvp in peerAudio)
            {
                int id = kvp.Key;
                AudioSource source = kvp.Value;
                if (source == null)
                    continue;

                // Follow the speaker instead of parenting: a proxy can be hidden or replaced (rejoin, reload),
                // which would silence or destroy the voice
                PlayerProxySync proxy;
                if (!peerProxies.TryGetValue(id, out proxy) || proxy == null || proxy.VoicePeerId != id)
                {
                    proxy = FindProxyForVoicePeer(id);
                    peerProxies[id] = proxy;
                    if (proxy != null)
                        Debug.Log($"[CoopVoiceChat] Voice peer {id} is '{proxy.StatusName}' (proxy '{proxy.name}').");
                }
                if (proxy != null)
                    source.transform.position = proxy.transform.position;

                // Local volume and mute for that speaker
                PeerVoice voice;
                if (peerVoices.TryGetValue(id, out voice))
                    voice.Gain = proxy != null ? Loudness(proxy.StatusName) : 1f;

                // Walls and floors between speaker and listener muffle and quieten
                float clearness = UpdateOcclusion(id, source, checkWalls);
                source.volume = clearness;
                float cutoff = Mathf.Lerp(Mathf.Min(blockedCutoff, targetCutoff), targetCutoff, clearness);

                if (peerLowpass.TryGetValue(id, out AudioLowPassFilter lowpass) && lowpass != null)
                    lowpass.cutoffFrequency = Mathf.Lerp(lowpass.cutoffFrequency, cutoff, Time.deltaTime * 3f);

                if (peerReverb.TryGetValue(id, out AudioReverbFilter reverb) && reverb != null && reverb.reverbPreset != targetReverb)
                    reverb.reverbPreset = targetReverb;
            }

            if (checkWalls)
                SubmitMutes();
        }

        // ------------------------------------------------------------------
        // One decoder per speaker. Opus decoders are stateful; a shared one (as in UniVoice's output filters)
        // garbles every voice once two people talk.
        // ------------------------------------------------------------------

        class PeerVoice : IAudioOutput
        {
            public readonly StreamedAudioSourceOutput Output;
            public float Gain = 1f;

            Decoder decoder;
            int decoderFrequency;
            int decoderChannels;
            readonly float[] pcm = new float[48000];

            PeerVoice(StreamedAudioSourceOutput output)
            {
                Output = output;
            }

            public void Feed(AudioFrame frame)
            {
                if (frame.samples == null || frame.samples.Length == 0 || frame.channelCount <= 0)
                    return;

                if (decoder == null || decoderFrequency != frame.frequency || decoderChannels != frame.channelCount)
                {
                    if (decoder != null)
                        decoder.Dispose();
                    decoder = new Decoder((SamplingFrequency)frame.frequency, (NumChannels)frame.channelCount);
                    decoderFrequency = frame.frequency;
                    decoderChannels = frame.channelCount;
                }

                // Opus returns samples per channel
                int decoded = decoder.Decode(frame.samples, frame.samples.Length, pcm) * frame.channelCount;
                if (decoded <= 0 || decoded > pcm.Length)
                    return;

                float[] samples = new float[decoded];
                if (Mathf.Approximately(Gain, 1f))
                {
                    System.Array.Copy(pcm, samples, decoded);
                }
                else
                {
                    for (int i = 0; i < decoded; i++)
                        samples[i] = Mathf.Clamp(pcm[i] * Gain, -1f, 1f);
                }

                if (Output != null && Output.Stream != null)
                    Output.Stream.Feed(frame.frequency, frame.channelCount, samples);
            }

            public void Dispose()
            {
                if (decoder != null)
                {
                    decoder.Dispose();
                    decoder = null;
                }
                if (Output != null)
                    Output.Dispose();
            }

            public class Factory : IAudioOutputFactory
            {
                public IAudioOutput Create()
                {
                    return new PeerVoice(StreamedAudioSourceOutput.New());
                }
            }
        }

        // Session input while the mic is off: sends nothing
        class SilentInput : IAudioInput
        {
            public event System.Action<AudioFrame> OnFrameReady { add { } remove { } }
            public void Dispose() { }
        }

        // ------------------------------------------------------------------
        // Per-player volume and mute, keyed by character name so they persist
        // ------------------------------------------------------------------

        const string volumePref = "CoopVoiceVolumeV2/";
        const string mutedPref = "CoopVoiceMuted/";
        public const float MaxVolume = 3f;

        // Shown 100% plays at this gain (what the first versions called 200%)
        const float baseGain = 2f;

        // 0 to MaxVolume, 1 = the default 100%
        public float GetVolume(string player)
        {
            return Mathf.Clamp(PlayerPrefs.GetFloat(volumePref + player, 1f), 0f, MaxVolume);
        }

        public void SetVolume(string player, float volume)
        {
            PlayerPrefs.SetFloat(volumePref + player, Mathf.Clamp(volume, 0f, MaxVolume));
        }

        public bool IsMuted(string player)
        {
            return PlayerPrefs.GetInt(mutedPref + player, 0) == 1;
        }

        public void SetMuted(string player, bool muted)
        {
            PlayerPrefs.SetInt(mutedPref + player, muted ? 1 : 0);
            nextWallCheck = 0f;     // tell the host now
        }

        float Loudness(string player)
        {
            return IsMuted(player) ? 0f : GetVolume(player) * baseGain;
        }

        // Host stops sending muted players' voices
        readonly List<int> mutedPeersSent = new List<int>();
        readonly List<int> mutedPeersNow = new List<int>();

        void SubmitMutes()
        {
            if (client == null || client.ID == -1)
                return;

            mutedPeersNow.Clear();
            foreach (var kvp in peerProxies)
            {
                if (kvp.Value != null && IsMuted(kvp.Value.StatusName))
                    mutedPeersNow.Add(kvp.Key);
            }
            mutedPeersNow.Sort();

            bool same = mutedPeersNow.Count == mutedPeersSent.Count;
            for (int i = 0; same && i < mutedPeersNow.Count; i++)
                same = mutedPeersNow[i] == mutedPeersSent[i];
            if (same)
                return;

            mutedPeersSent.Clear();
            mutedPeersSent.AddRange(mutedPeersNow);
            client.YourVoiceSettings.mutedPeers = new List<int>(mutedPeersNow);
            client.SubmitVoiceSettings();
        }

        // ------------------------------------------------------------------
        // Push-to-talk
        // ------------------------------------------------------------------

        const string pushToTalkPref = "CoopVoicePushToTalk";
        const string pushToTalkKeyPref = "CoopVoicePushToTalkKey";

        bool pushToTalk;
        KeyCode pushToTalkKey;
        bool pushToTalkHeld;

        // On: send only while the key is held, regardless of loudness
        public bool PushToTalk
        {
            get { return pushToTalk; }
            set
            {
                pushToTalk = value;
                PlayerPrefs.SetInt(pushToTalkPref, value ? 1 : 0);
            }
        }

        public KeyCode PushToTalkKey
        {
            get { return pushToTalkKey; }
            set
            {
                pushToTalkKey = value;
                PlayerPrefs.SetInt(pushToTalkKeyPref, (int)value);
            }
        }

        void UpdatePushToTalk()
        {
            pushToTalkHeld = pushToTalk && pushToTalkKey != KeyCode.None && Input.GetKey(pushToTalkKey);
        }

        // ------------------------------------------------------------------
        // Walls between speaker and listener
        // ------------------------------------------------------------------

        const float wallCheckInterval = 0.15f;
        float nextWallCheck;

        // Per-speaker clarity: 1 = nothing in the way, towards 0 behind a lot
        readonly Dictionary<int, float> peerClearness = new Dictionary<int, float>();
        readonly Dictionary<int, float> peerClearnessTarget = new Dictionary<int, float>();
        static readonly RaycastHit[] wallHits = new RaycastHit[24];

        // Current clarity, easing towards the latest wall check
        float UpdateOcclusion(int id, AudioSource source, bool checkNow)
        {
            float target;
            if (!peerClearnessTarget.TryGetValue(id, out target))
                target = 1f;

            if (checkNow)
            {
                target = wallsBlockVoices ? MeasureClearness(source.transform.position) : 1f;
                peerClearnessTarget[id] = target;
            }

            float current;
            if (!peerClearness.TryGetValue(id, out current))
                current = target;

            current = Mathf.MoveTowards(current, target, Time.unscaledDeltaTime * 2.5f);
            peerClearness[id] = current;
            return current;
        }

        // Ray from listener's ears to speaker. Clear: 1. One wall: blockedVolume. Deeper blocked span between
        // first hit from each side (thick wall, several rooms, a floor) = quieter, halving every
        // blockedHalvingDistance metres.
        float MeasureClearness(Vector3 speaker)
        {
            if (!GameManager.HasInstance || GameManager.Instance.MainCamera == null)
                return 1f;

            Vector3 listener = GameManager.Instance.MainCamera.transform.position;
            Vector3 toSpeaker = speaker - listener;
            float distance = toSpeaker.magnitude;
            if (distance < 0.75f)
                return 1f;

            Vector3 direction = toSpeaker / distance;

            float nearSide;
            if (!FirstWall(listener, direction, distance, out nearSide))
                return 1f;

            float farSide;
            float blockedSpan = 0f;
            if (FirstWall(speaker, -direction, distance, out farSide))
                blockedSpan = Mathf.Max(0f, distance - nearSide - farSide);

            return blockedVolume * Mathf.Pow(0.5f, blockedSpan / Mathf.Max(0.5f, blockedHalvingDistance));
        }

        // Nearest world hit along a ray, ignoring players, creatures and triggers
        static bool FirstWall(Vector3 origin, Vector3 direction, float maxDistance, out float hitDistance)
        {
            hitDistance = 0f;

            int mask = Physics.DefaultRaycastLayers;
            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer >= 0)
                mask &= ~(1 << playerLayer);
            int automapLayer = LayerMask.NameToLayer("Automap");
            if (automapLayer >= 0)
                mask &= ~(1 << automapLayer);

            int count = Physics.RaycastNonAlloc(origin, direction, wallHits, maxDistance, mask, QueryTriggerInteraction.Ignore);
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                Collider collider = wallHits[i].collider;
                if (collider == null)
                    continue;

                // People and creatures don't block sound
                if (collider.GetComponentInParent<PlayerProxySync>() != null
                    || collider.GetComponentInParent<DaggerfallWorkshop.Game.Entity.DaggerfallEntityBehaviour>() != null)
                    continue;

                if (!found || wallHits[i].distance < hitDistance)
                {
                    found = true;
                    hitDistance = wallHits[i].distance;
                }
            }
            return found;
        }

        // ------------------------------------------------------------------
        // Talking detection. Also gates sending: below threshold goes out as silence, so breathing and
        // background noise stay local.
        // ------------------------------------------------------------------

        const string sensitivityPref = "CoopVoiceSensitivity";
        const float loudestThreshold = 0.2f;

        int lastLoudTick;
        bool heardLoud;
        float lastLoudness;

        // 0-100 from the voice settings window. Higher = picks up quieter sound; 100 sends everything.
        public int Sensitivity
        {
            get { return micSensitivity; }
            set
            {
                micSensitivity = Mathf.Clamp(value, 0, 100);
                PlayerPrefs.SetInt(sensitivityPref, micSensitivity);
            }
        }

        // Mic loudness (0-1) that counts as talking
        public float SpeakingThreshold
        {
            get
            {
                float level = 1f - micSensitivity / 100f;
                return loudestThreshold * level * level;
            }
        }

        // Latest mic loudness on the sensitivity slider's scale, reversed:
        // sending while this is >= 1 - Sensitivity / 100
        public float MicLevel
        {
            get { return MicRecording ? Mathf.Clamp01(Mathf.Sqrt(lastLoudness / loudestThreshold)) : 0f; }
        }

        // Mic on and voice going out
        public bool LocalSpeaking
        {
            get
            {
                if (!MicRecording)
                    return false;
                if (pushToTalk)
                    return pushToTalkHeld;
                return heardLoud && unchecked(System.Environment.TickCount - lastLoudTick) < speakingHoldMilliseconds;
            }
        }

        // Mic callback for every recorded chunk
        void OnMicFrame(int frequency, int channels, float[] samples)
        {
            if (samples == null || samples.Length == 0)
                return;

            // Every 4th sample is enough for loudness
            float sum = 0f;
            int counted = 0;
            for (int i = 0; i < samples.Length; i += 4)
            {
                sum += samples[i] * samples[i];
                counted++;
            }

            lastLoudness = Mathf.Sqrt(sum / counted);
            if (lastLoudness >= SpeakingThreshold)
            {
                lastLoudTick = System.Environment.TickCount;
                heardLoud = true;
            }
        }

        // First outgoing filter: replaces non-talking audio with silence
        class QuietGate : IAudioFilter
        {
            readonly CoopVoiceChat owner;
            byte[] silence;

            public QuietGate(CoopVoiceChat owner)
            {
                this.owner = owner;
            }

            public AudioFrame Run(AudioFrame input)
            {
                if (input.samples == null || owner.LocalSpeaking || (!owner.pushToTalk && owner.micSensitivity >= 100))
                    return input;

                if (silence == null || silence.Length != input.samples.Length)
                    silence = new byte[input.samples.Length];
                else
                    System.Array.Clear(silence, 0, silence.Length);

                input.samples = silence;
                return input;
            }
        }

        // Host relays all voices, so the relay must exist while hosting, mic or not. Network only, no mic.
        void UpdateServer()
        {
            bool hosting = Mirror.NetworkServer.active;
            if (hosting && server == null)
            {
                server = new MirrorServer();
                Debug.Log("[CoopVoiceChat] Voice relay started on host.");
            }
            else if (!hosting && server != null)
            {
                // Mirror drops handlers and transport hooks on server stop: start fresh next time
                try { ((System.IDisposable)server).Dispose(); }
                finally { server = null; }
            }
        }

        private static PlayerProxySync FindProxyForVoicePeer(int voicePeerId)
        {
            foreach (PlayerProxySync proxy in PlayerProxySync.AllPlayers)
            {
                if (proxy != null && !proxy.isLocalPlayer && proxy.VoicePeerId == voicePeerId)
                    return proxy;
            }
            return null;
        }

        private void BroadcastLocalPeerId()
        {
            PlayerProxySync local = CoopSkins.LocalProxy();
            if (local == null)
            {
                Debug.LogWarning("[CoopVoiceChat] BroadcastLocalPeerId: CoopSkins.LocalProxy() returned null, could not broadcast voice peer id.");
                return;
            }
            Debug.Log($"[CoopVoiceChat] Broadcasting local voice peer id {localPeerId} via proxy '{local.name}'.");
            local.RequestSetVoicePeerId(localPeerId);
        }

        // Other players in the voice session, for the settings window
        public List<PlayerProxySync> VoicePlayers()
        {
            List<PlayerProxySync> players = new List<PlayerProxySync>();
            foreach (PlayerProxySync proxy in PlayerProxySync.AllPlayers)
            {
                if (proxy != null && !proxy.isLocalPlayer && !string.IsNullOrEmpty(proxy.StatusName))
                    players.Add(proxy);
            }
            return players;
        }

        // ------------------------------------------------------------------
        // Mic: on = send this player's voice, off = send nothing. Hearing is unaffected either way.
        // ------------------------------------------------------------------

        bool requestedMicEnabled;

        // Requested state, immediate even while the mic is still starting, so the button doesn't show
        // a stale "OFF" right after a click.
        public bool MicEnabled
        {
            get { return requestedMicEnabled; }
        }

        public void SetMicEnabled(bool enabled)
        {
            requestedMicEnabled = enabled;
            PlayerPrefs.SetInt(micOnPref, enabled ? 1 : 0);

            if (enabled)
            {
                if (micDevice == null && !micStarting)
                    StartCoroutine(StartMicRoutine());
            }
            else
            {
                StopMic();
            }
        }

        IEnumerator StartMicRoutine()
        {
            micStarting = true;

            Mic.Init();

#if UNITY_ANDROID
            while (!Permission.HasUserAuthorizedPermission("android.permission.RECORD_AUDIO"))
            {
                Permission.RequestUserPermission("android.permission.RECORD_AUDIO");
                yield return new WaitForSeconds(1);
            }
#endif
            // Session comes with the connection; wait for it if the mic is turned on first
            while (session == null && requestedMicEnabled)
                yield return null;

            micStarting = false;
            if (requestedMicEnabled)
                StartMic();
        }

        void StartMic()
        {
            if (Mic.AvailableDevices.Count == 0)
            {
                Debug.LogWarning("[CoopVoiceChat] No microphone devices available - nothing will be sent.");
                return;
            }

            int deviceIndex = SelectedDeviceIndex;
            if (deviceIndex < 0 || deviceIndex >= Mic.AvailableDevices.Count)
                deviceIndex = 0;
            Mic.Device mic = Mic.AvailableDevices[deviceIndex];
            mic.StartRecording();
            mic.OnFrameCollected += OnMicFrame;

            // New encoder per device (sample rates differ)
            var encoder = new Encoder(
                (SamplingFrequency)mic.SamplingFrequency,
                (NumChannels)mic.ChannelCount,
                OpusApplication.VoIP
            );
            session.InputFilters.Clear();
            session.InputFilters.Add(new QuietGate(this));
            session.InputFilters.Add(new GaussianAudioBlur());
            session.InputFilters.Add(new OpusEncodeFilter(encoder));
            session.Input = new UniMicInput(mic);

            micDevice = mic;
            Debug.Log($"[CoopVoiceChat] Mic on: {mic.Name} ({mic.SamplingFrequency} Hz, {mic.ChannelCount} channel(s)).");
        }

        void StopMic()
        {
            if (micDevice == null)
                return;

            if (session != null)
                session.Input = new SilentInput();
            micDevice.OnFrameCollected -= OnMicFrame;
            micDevice.StopRecording();
            Debug.Log($"[CoopVoiceChat] Mic off: {micDevice.Name}.");
            micDevice = null;
            heardLoud = false;
            lastLoudness = 0f;
        }
    }
}
#endif
