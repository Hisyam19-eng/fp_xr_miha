using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using XRFixIt.Audio;
using XRFixIt.Gameplay;
using XRFixIt.Story;
using XRFixIt.XR;

namespace XRFixIt.AI
{
    public enum MihaAssistantState
    {
        Idle,
        Listening,
        Thinking,
        Speaking
    }

    public enum MicActivationMode
    {
        PushToTalk,
        Toggle
    }

    /// <summary>
    /// Voice assistant (STT + LLM via OpenRouter) and local mission guide grounded in live game state.
    /// Supports both non-VR (keyboard) and VR (XR controller) open-mic interaction.
    /// Strictly answers questions related to completing the game (next steps, item locations, controls, progress).
    /// </summary>
    [DisallowMultipleComponent]
    public class MihaAssistantController : MonoBehaviour
    {
        private static readonly List<UnityEngine.XR.InputDevice> XrControllers = new List<UnityEngine.XR.InputDevice>();

        [Header("References")]
        [SerializeField] private LaptopDisassemblyManager disassemblyManager;
        [SerializeField] private LaptopTopDownInspectController inspectController;
        [SerializeField] private MissionManager missionManager;
        [SerializeField] private XROrigin xrOrigin;
        [SerializeField] private AudioSource voiceAudioSource;
        [SerializeField] private TMP_Text subtitleLabel;

        [Header("Input & Microphone")]
        [SerializeField] private MicActivationMode micActivationMode = MicActivationMode.PushToTalk;
        [SerializeField] private Key desktopPushToTalkKey = Key.V;
        [SerializeField] private UnityEngine.XR.InputDeviceCharacteristics xrPttHand = UnityEngine.XR.InputDeviceCharacteristics.Left;
        [SerializeField] private int micSampleRate = 16000;
        [SerializeField] private int maxRecordSeconds = 15;
        [SerializeField] private float minRecordSeconds = 0.25f;
        [SerializeField] private float minVoiceRmsThreshold = 0.0005f;
        [SerializeField] private float vrMicHapticAmplitude = 0.25f;
        [SerializeField] private float vrMicHapticDuration = 0.06f;

        [Header("Behavior & UI")]
        [SerializeField] private bool lookAtUser = true;
        [SerializeField] private float lookTurnSpeed = 4f;
        [SerializeField] private bool followUserCamera = true;
        [SerializeField] private float followForwardDistance = 0.88f;
        [SerializeField] private float followSideOffset = 0.24f;
        [SerializeField] private float followHeightOffset = -0.02f;
        [SerializeField] private float followSmoothTime = 0.42f;
        [SerializeField] private float followDeadzone = 0.22f;
        [SerializeField] private float laptopClearanceRadius = 0.28f;
        [SerializeField] private Vector3 subtitleOffsetMeters = new Vector3(0f, 0.145f, 0f);
        [SerializeField] private int maxHistoryTurns = 6;
        [SerializeField] private float minAnswerDisplaySeconds = 5f;
        [SerializeField] private float maxAnswerDisplaySeconds = 12f;
        [SerializeField] private int maxLlmTokens = 300;
        [SerializeField] private int maxReplyCharacters = 180;

        [Header("Prompt")]
        [TextArea(4, 8)]
        [SerializeField] private string systemPersona =
            "Kamu adalah Miha, asisten robot melayang yang ramah dan ahli teknisi laptop Lenovo LOQ 15IRX9 di dalam game servis laptop VR ini. " +
            "Jawablah dalam bahasa Indonesia yang SANGAT SINGKAT (maksimal 1-2 kalimat pendek, maksimal 25 kata), langsung ke inti tanpa basa-basi dan tanpa markdown/bullet list. " +
            "BATASAN KETAT: Kamu HANYA boleh menjawab pertanyaan yang berkaitan dengan penyelesaian game ini, seperti langkah selanjutnya, " +
            "posisi barang/alat/komponen di ruangan, urutan bongkar pasang laptop, status misi, atau cara kontrol game. " +
            "Jika pemain bertanya di luar topik game (misalnya pengetahuan umum, matematika, cuaca, coding, berita, atau obrolan bebas yang tidak terkait misi), " +
            "tolak dengan sopan dalam 1 kalimat singkat dan arahkan kembali ke misi perbaikan laptop yang sedang berjalan.";

        private readonly List<OpenRouterChatMessage> history = new List<OpenRouterChatMessage>();
        private OpenRouterConfigData config;
        private AudioClip recordingClip;
        private string activeMicDevice;
        private float recordStartTime;
        private float nextRecordingUiRefresh;
        private bool wasMicButtonPressed;
        private Coroutine activeTurnRoutine;
        private WorldTextPanel speechBubble;
        private RectTransform targetMarker;
        private LaptopDisassemblyPart guidanceTarget;
        private bool guideToHomePosition;
        private Vector3? customGuidanceWorldPos;
        private Vector3 homePosition;
        private Vector3 followAnchorPosition;
        private Vector3 followVelocity;
        private bool hasFollowAnchor;
        private readonly RaycastHit[] obstacleHits = new RaycastHit[12];
        private readonly Collider[] overlapColliders = new Collider[16];
        private readonly float[] micMeterBuffer = new float[256];
        private SphereCollider clearanceProbe;
        private float guidanceUntil;
        private bool guidancePending;
        private string subtitleText;
        private StorySequenceController story;
        private BacksoundManager backsoundManager;
        private AudioClip activeTtsClip;
        private bool isDuckingBgm;
        private float voiceVolume = 1f;
        private bool storyPaused;

        public MihaAssistantState State { get; private set; } = MihaAssistantState.Idle;

        /// <summary>3D spatial AudioSource positioned on Miha's floating body (shared by story dialogue and OpenRouter TTS).</summary>
        public AudioSource VoiceAudioSource
        {
            get
            {
                EnsureAudioSource();
                return voiceAudioSource;
            }
        }

        /// <summary>True when OpenRouter API key is loaded and ready for STT + LLM calls.</summary>
        public bool IsAiConfigured => config != null && config.CanMakeRequests;

        /// <summary>Raised when speech-to-text produces a non-empty user transcript.</summary>
        public event Action<string> OnTranscriptReceived;

        /// <summary>Raised when OpenRouter LLM returns an answer from Miha.</summary>
        public event Action<string> OnAnswerReceived;

        private void Awake()
        {
            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (inspectController == null) inspectController = FindAnyObjectByType<LaptopTopDownInspectController>();
            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            story = FindAnyObjectByType<StorySequenceController>();
            backsoundManager = FindAnyObjectByType<BacksoundManager>();

            EnsureAudioSource();
            EnsureSubtitleLabel();
            EnsureClearanceProbe();
            homePosition = transform.position;
            followAnchorPosition = homePosition;
            hasFollowAnchor = true;
        }

        private void OnDestroy()
        {
            StopActiveTtsPlayback();
            if (clearanceProbe != null)
            {
                Destroy(clearanceProbe.gameObject);
            }
        }

        private void OnEnable()
        {
            if (missionManager != null)
            {
                missionManager.OnMissionStarted += QueueGuidance;
                missionManager.OnMissionStepChanged += QueueGuidance;
            }
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved += QueueGuidance;
                disassemblyManager.OnPartInstalled += QueueGuidance;
                disassemblyManager.OnCarriedScrewChanged += QueueGuidance;
                disassemblyManager.OnHeldPartChanged += QueueGuidance;
            }
            if (story != null)
            {
                story.OnBoardMissionOffered += QueueGuidance;
            }
            CabinetDoorController.OnAnyDoorStateChanged += QueueCabinetDoorGuidance;
            SparePartItem.OnAnyItemStateChanged += QueueSparePartGuidance;
            guidancePending = true;
        }

        private void OnDisable()
        {
            if (missionManager != null)
            {
                missionManager.OnMissionStarted -= QueueGuidance;
                missionManager.OnMissionStepChanged -= QueueGuidance;
            }
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved -= QueueGuidance;
                disassemblyManager.OnPartInstalled -= QueueGuidance;
                disassemblyManager.OnCarriedScrewChanged -= QueueGuidance;
                disassemblyManager.OnHeldPartChanged -= QueueGuidance;
            }
            if (story != null)
            {
                story.OnBoardMissionOffered -= QueueGuidance;
            }
            CabinetDoorController.OnAnyDoorStateChanged -= QueueCabinetDoorGuidance;
            SparePartItem.OnAnyItemStateChanged -= QueueSparePartGuidance;
            StopAllCoroutines();
            CancelVoiceTurn();
        }

        private void CancelVoiceTurn()
        {
            if (activeTurnRoutine != null) StopCoroutine(activeTurnRoutine);
            activeTurnRoutine = null;
            if (!string.IsNullOrEmpty(activeMicDevice)) Microphone.End(activeMicDevice);
            activeMicDevice = null;
            if (recordingClip != null) Destroy(recordingClip);
            recordingClip = null;
            StopActiveTtsPlayback();
            State = MihaAssistantState.Idle;
        }

        private void StopActiveTtsPlayback()
        {
            if (voiceAudioSource != null && activeTtsClip != null && voiceAudioSource.clip == activeTtsClip)
            {
                if (voiceAudioSource.isPlaying) voiceAudioSource.Stop();
                voiceAudioSource.clip = null;
            }
            if (activeTtsClip != null)
            {
                Destroy(activeTtsClip);
                activeTtsClip = null;
            }
            if (isDuckingBgm)
            {
                isDuckingBgm = false;
                if (backsoundManager != null) backsoundManager.SetDucking(false);
            }
        }

        private void Start()
        {
            StartCoroutine(InitializeRoutine());
        }

        private void Update()
        {
            if (!CanUseAssistant)
            {
                if (!storyPaused)
                {
                    CancelVoiceTurn();
                    ClearGuidance();
                    SetSubtitle(null);
                    storyPaused = true;
                }
                // A button held across dialogue must be released before starting a new recording.
                wasMicButtonPressed = IsMicButtonPressed();
                if (lookAtUser) UpdateLookAtUser();
                return;
            }

            if (storyPaused)
            {
                storyPaused = false;
                guidancePending = true;
                SetSubtitle(BuildIdleHint());
            }

            if (guidancePending && State == MihaAssistantState.Idle)
            {
                guidancePending = false;
                if (missionManager != null && missionManager.Status != MissionStatus.NotStarted)
                    ShowMissionGuidance();
            }

            if (lookAtUser)
            {
                UpdateLookAtUser();
            }

            HandleMicInput();
            UpdateActiveRecordingStatus();
        }

        private void LateUpdate()
        {
            Camera camera = ResolveCamera();
            bool hasMarkerTarget = guidanceTarget != null || customGuidanceWorldPos.HasValue;
            if (hasMarkerTarget && ((guidanceTarget != null && guidanceTarget.IsAnimating) || Time.unscaledTime >= guidanceUntil))
            {
                ClearGuidance();
                if (State == MihaAssistantState.Idle) SetSubtitle(BuildIdleHint());
                hasMarkerTarget = false;
            }

            bool inspectingLaptop = inspectController != null && inspectController.IsActive;
            Vector3 destination = ComputeDynamicDestination(camera, inspectingLaptop);
            float smooth = inspectingLaptop ? 0.24f : followSmoothTime;
            Vector3 bob = Vector3.up * (Mathf.Sin(Time.time * 2.2f) * 0.012f);
            transform.position = Vector3.SmoothDamp(transform.position, destination + bob, ref followVelocity, smooth, 2.2f);

            UpdateSpeechBubblePlacement(camera, inspectingLaptop);

            if (hasMarkerTarget && targetMarker != null && camera != null)
            {
                Vector3 baseCenter = guidanceTarget != null
                    ? (guideToHomePosition ? guidanceTarget.HomeWorldPosition : guidanceTarget.WorldCenter)
                    : customGuidanceWorldPos.Value;
                Vector3 center = baseCenter + Vector3.up * 0.028f;
                Vector3 view = center - camera.transform.position;
                if (view.sqrMagnitude > 0.001f)
                {
                    Vector3 markerUp = inspectingLaptop ? inspectController.InspectForward : Vector3.up;
                    targetMarker.SetPositionAndRotation(center, Quaternion.LookRotation(view, markerUp));
                }
            }
        }

        private Vector3 ComputeDynamicDestination(Camera camera, bool inspectingLaptop)
        {
            // During top-down laptop inspect, park Miha cleanly to the right side of the desk so Miha never blocks the laptop, tray, or clips the back wall.
            if (inspectingLaptop)
            {
                Vector3 deskForward = inspectController.InspectForward;
                if (deskForward.sqrMagnitude < 0.001f) deskForward = Vector3.left;
                Vector3 deskRight = Vector3.Cross(Vector3.up, deskForward).normalized;
                Vector3 reference = inspectController.FocusWorldPosition + Vector3.up * 0.16f;
                Vector3 parked = inspectController.FocusWorldPosition
                    + deskRight * 0.25f
                    + deskForward * 0.02f
                    + Vector3.up * 0.15f;
                parked = ResolveRoomClearance(parked, reference);
                followAnchorPosition = parked;
                hasFollowAnchor = true;
                return parked;
            }

            if (!followUserCamera || camera == null)
            {
                return homePosition;
            }

            Vector3 camFlatForward = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up);
            if (camFlatForward.sqrMagnitude < 0.001f) camFlatForward = Vector3.left;
            camFlatForward.Normalize();
            Vector3 camFlatRight = Vector3.Cross(Vector3.up, camFlatForward).normalized;

            Vector3 desired = camera.transform.position
                + camFlatForward * followForwardDistance
                + camFlatRight * followSideOffset
                + Vector3.up * followHeightOffset;
            desired.y = Mathf.Clamp(desired.y, 0.96f, 2.05f);

            // Never hover directly above the laptop footprint so Miha never blocks disassembly work.
            if (disassemblyManager != null)
            {
                Vector3 laptopCenter = disassemblyManager.transform.position;
                Vector3 toDesiredFlat = desired - laptopCenter;
                toDesiredFlat.y = 0f;
                if (toDesiredFlat.magnitude < laptopClearanceRadius)
                {
                    Vector3 pushDir = toDesiredFlat.sqrMagnitude > 0.0004f ? toDesiredFlat.normalized : camFlatRight;
                    if (Vector3.Dot(pushDir, camFlatRight) < 0f) pushDir = camFlatRight;
                    desired.x = laptopCenter.x + pushDir.x * laptopClearanceRadius;
                    desired.z = laptopCenter.z + pushDir.z * laptopClearanceRadius;
                }
            }

            // Keep Miha strictly inside the room and outside every wall, corkboard, cabinet, and desk collider.
            desired = ResolveRoomClearance(desired, camera.transform.position);
            desired.y = Mathf.Clamp(desired.y, 0.96f, 2.05f);

            if (!hasFollowAnchor || (desired - followAnchorPosition).sqrMagnitude > followDeadzone * followDeadzone)
            {
                followAnchorPosition = desired;
                hasFollowAnchor = true;
            }

            return followAnchorPosition;
        }

        private void EnsureClearanceProbe()
        {
            if (clearanceProbe != null) return;
            GameObject probeGo = new GameObject("MihaClearanceProbe") { hideFlags = HideFlags.HideAndDontSave, layer = 2 };
            clearanceProbe = probeGo.AddComponent<SphereCollider>();
            clearanceProbe.isTrigger = true;
            clearanceProbe.radius = 0.22f;
        }

        private bool IsIgnoredClearanceCollider(Collider other)
        {
            if (other == null) return true;
            if (other.transform.IsChildOf(transform)) return true;
            if (xrOrigin != null && other.transform.IsChildOf(xrOrigin.transform)) return true;
            if (other.attachedRigidbody != null && !other.attachedRigidbody.isKinematic) return true;
            return false;
        }

        private Vector3 ResolveRoomClearance(Vector3 candidate, Vector3 referencePoint)
        {
            const float radius = 0.22f;
            Vector3 fromRef = candidate - referencePoint;
            float dist = fromRef.magnitude;
            if (dist > 0.08f)
            {
                Vector3 dir = fromRef / dist;
                int hitCount = Physics.SphereCastNonAlloc(referencePoint, radius, dir, obstacleHits,
                    dist, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                float safeDist = dist;
                for (int i = 0; i < hitCount; i++)
                {
                    RaycastHit hit = obstacleHits[i];
                    if (IsIgnoredClearanceCollider(hit.collider)) continue;
                    if (hit.distance > 0.02f)
                    {
                        safeDist = Mathf.Min(safeDist, Mathf.Max(0.28f, hit.distance - 0.08f));
                    }
                }
                candidate = referencePoint + dir * safeDist;
            }

            if (clearanceProbe == null) return candidate;

            for (int iter = 0; iter < 4; iter++)
            {
                int overlapCount = Physics.OverlapSphereNonAlloc(candidate, radius, overlapColliders,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                bool pushed = false;
                for (int i = 0; i < overlapCount; i++)
                {
                    Collider other = overlapColliders[i];
                    if (IsIgnoredClearanceCollider(other)) continue;

                    if (Physics.ComputePenetration(
                        clearanceProbe, candidate, Quaternion.identity,
                        other, other.transform.position, other.transform.rotation,
                        out Vector3 pushDir, out float pushDist))
                    {
                        candidate += pushDir * (pushDist + 0.02f);
                        pushed = true;
                    }
                }
                if (!pushed) break;
            }

            return candidate;
        }

        private void UpdateSpeechBubblePlacement(Camera camera, bool inspectingLaptop)
        {
            if (speechBubble == null) return;
            speechBubble.SetRendering(!PauseMenu.IsOpen);

            float distToCam = camera != null ? Vector3.Distance(camera.transform.position, transform.position) : 1f;
            if (inspectingLaptop)
            {
                Vector3 deskForward = inspectController.InspectForward;
                if (deskForward.sqrMagnitude < 0.001f) deskForward = Vector3.left;
                Vector3 deskRight = Vector3.Cross(Vector3.up, deskForward).normalized;
                Vector3 bubblePos = transform.position + deskForward * 0.11f + deskRight * 0.02f + Vector3.up * 0.05f;
                float scale = Mathf.Clamp(distToCam * 0.00056f, 0.00024f, 0.00042f);
                speechBubble.Place(bubblePos, camera, scale, deskForward);
                return;
            }

            Vector3 cameraRight = camera != null ? camera.transform.right : Vector3.right;
            Vector3 bubbleOffset = cameraRight * subtitleOffsetMeters.x + Vector3.up * subtitleOffsetMeters.y;
            if (camera != null) bubbleOffset += camera.transform.forward * subtitleOffsetMeters.z;
            Vector3 desiredBubblePos = transform.position + bubbleOffset;

            // Pull slightly toward the camera if a wall/corkboard/furniture sits right behind or intersects the bubble.
            if (camera != null)
            {
                Vector3 fromCam = desiredBubblePos - camera.transform.position;
                float rayDist = fromCam.magnitude;
                if (rayDist > 0.15f)
                {
                    Vector3 dir = fromCam / rayDist;
                    int hitCount = Physics.SphereCastNonAlloc(
                        camera.transform.position,
                        0.08f,
                        dir,
                        obstacleHits,
                        rayDist,
                        Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore);
                    float safeDist = rayDist;
                    for (int i = 0; i < hitCount; i++)
                    {
                        RaycastHit hit = obstacleHits[i];
                        if (IsIgnoredClearanceCollider(hit.collider)) continue;
                        if (hit.distance > 0.05f)
                        {
                            safeDist = Mathf.Min(safeDist, Mathf.Max(0.32f, hit.distance - 0.06f));
                        }
                    }
                    desiredBubblePos = camera.transform.position + dir * safeDist;
                    distToCam = safeDist;
                }
            }

            float normalScale = Mathf.Clamp(distToCam * 0.00058f, 0.00028f, 0.00060f);
            speechBubble.Place(desiredBubblePos, camera, normalScale);
        }

        // ---------------------------------------------------------------- initialization & permissions

        private IEnumerator InitializeRoutine()
        {
            yield return OpenRouterConfigLoader.LoadAsync(loaded => config = loaded);

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
            }
#endif

            if (CanUseAssistant && (string.IsNullOrEmpty(subtitleText) || State == MihaAssistantState.Idle))
            {
                SetSubtitle(BuildIdleHint());
            }
        }

        private bool CanUseAssistant =>
            !PauseMenu.IsOpen &&
            (story == null || (story.CanUseAssistant && !story.IsMissionChoiceModalOpen));

        public void SetVoiceVolume(float volume)
        {
            voiceVolume = Mathf.Clamp01(volume);
            if (voiceAudioSource != null) voiceAudioSource.volume = voiceVolume;
        }

        // ---------------------------------------------------------------- public API

        /// <summary>Sends a text question directly to Miha (useful for UI buttons or desktop testing).</summary>
        public void AskQuestion(string question)
        {
            if (!CanUseAssistant || string.IsNullOrWhiteSpace(question)) return;
            if (State == MihaAssistantState.Thinking || State == MihaAssistantState.Listening) return;

            if (State == MihaAssistantState.Speaking)
            {
                CancelVoiceTurn();
            }

            if (!IsAiConfigured)
            {
                ShowUnconfiguredMessage();
                return;
            }

            activeTurnRoutine = StartCoroutine(ProcessTextTurnRoutine(question.Trim()));
        }

        /// <summary>Toggles microphone recording on/off (usable from UI buttons or VR interactables).</summary>
        public void ToggleMicrophone()
        {
            if (!CanUseAssistant || State == MihaAssistantState.Thinking) return;

            if (State == MihaAssistantState.Listening)
            {
                FinishListeningAndProcess();
            }
            else
            {
                BeginListening();
            }
        }

        /// <summary>Starts microphone recording immediately.</summary>
        public void StartListening()
        {
            if (!CanUseAssistant || State == MihaAssistantState.Thinking || State == MihaAssistantState.Listening) return;
            BeginListening();
        }

        /// <summary>Stops microphone recording and sends audio to OpenRouter STT + LLM.</summary>
        public void StopListeningAndProcess()
        {
            if (State == MihaAssistantState.Listening)
            {
                FinishListeningAndProcess();
            }
        }

        // ---------------------------------------------------------------- open-mic input (non-VR & VR)

        private void HandleMicInput()
        {
            bool pressed = IsMicButtonPressed();
            bool risingEdge = pressed && !wasMicButtonPressed;
            bool fallingEdge = !pressed && wasMicButtonPressed;
            wasMicButtonPressed = pressed;

            if (micActivationMode == MicActivationMode.Toggle)
            {
                if (risingEdge)
                {
                    if (State == MihaAssistantState.Listening)
                    {
                        FinishListeningAndProcess();
                    }
                    else if (State == MihaAssistantState.Idle || State == MihaAssistantState.Speaking)
                    {
                        BeginListening();
                    }
                }
                return;
            }

            // Default: Push-to-Talk (hold V on desktop / hold Y on Left VR controller)
            if (risingEdge && (State == MihaAssistantState.Idle || State == MihaAssistantState.Speaking))
            {
                BeginListening();
            }
            else if (fallingEdge && State == MihaAssistantState.Listening)
            {
                FinishListeningAndProcess();
            }
        }

        private bool IsMicButtonPressed()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null && desktopPushToTalkKey != Key.None && kb[desktopPushToTalkKey].isPressed)
            {
                return true;
            }

            XrControllers.Clear();
            UnityEngine.XR.InputDevices.GetDevicesWithCharacteristics(
                UnityEngine.XR.InputDeviceCharacteristics.Controller | xrPttHand,
                XrControllers);

            for (int i = 0; i < XrControllers.Count; i++)
            {
                if (XrControllers[i].TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool pressed) && pressed)
                {
                    return true;
                }
            }

            return false;
        }

        private void SendXrMicHaptic(float amplitude, float duration)
        {
            if (!DesktopFallbackLocomotion.IsXRDisplayActive()) return;

            XrControllers.Clear();
            UnityEngine.XR.InputDevices.GetDevicesWithCharacteristics(
                UnityEngine.XR.InputDeviceCharacteristics.Controller | xrPttHand,
                XrControllers);

            for (int i = 0; i < XrControllers.Count; i++)
            {
                if (XrControllers[i].TryGetHapticCapabilities(out UnityEngine.XR.HapticCapabilities caps) && caps.supportsImpulse)
                {
                    XrControllers[i].SendHapticImpulse(0u, amplitude, duration);
                }
            }
        }

        private void BeginListening()
        {
            if (State == MihaAssistantState.Speaking)
            {
                CancelVoiceTurn();
            }
            if (State != MihaAssistantState.Idle) return;

            if (!IsAiConfigured)
            {
                ShowUnconfiguredMessage();
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
                SetSubtitle("Izinkan akses mikrofon dulu di headset, lalu coba lagi.");
                return;
            }
#endif
            if (Microphone.devices == null || Microphone.devices.Length == 0)
            {
                Debug.LogWarning("[MihaAssistant] Mikrofon tidak ditemukan. Menampilkan petunjuk misi lokal.");
                ShowMissionGuidance();
                return;
            }

            ClearGuidance();
            activeMicDevice = Microphone.devices[0];
            int recordLimit = Mathf.Max(2, maxRecordSeconds);
            recordingClip = Microphone.Start(activeMicDevice, false, recordLimit, micSampleRate);
            if (recordingClip == null)
            {
                activeMicDevice = null;
                Debug.LogWarning("[MihaAssistant] Gagal memulai rekaman mikrofon.");
                ShowMissionGuidance();
                return;
            }

            recordStartTime = Time.unscaledTime;
            nextRecordingUiRefresh = 0f;
            State = MihaAssistantState.Listening;
            SendXrMicHaptic(vrMicHapticAmplitude, vrMicHapticDuration);
            SetSubtitle(BuildRecordingPrompt(0f, 0f), immediate: true);
        }

        private void UpdateActiveRecordingStatus()
        {
            if (State != MihaAssistantState.Listening) return;

            float elapsed = Time.unscaledTime - recordStartTime;
            int limit = Mathf.Max(2, maxRecordSeconds);
            if (elapsed >= limit)
            {
                FinishListeningAndProcess();
                return;
            }

            if (Time.unscaledTime >= nextRecordingUiRefresh)
            {
                nextRecordingUiRefresh = Time.unscaledTime + 0.12f;
                float level = SampleLiveMicLevel();
                SetSubtitle(BuildRecordingPrompt(elapsed, level), immediate: true);
            }
        }

        private float SampleLiveMicLevel()
        {
            if (recordingClip == null || string.IsNullOrEmpty(activeMicDevice)) return 0f;
            int pos = Microphone.GetPosition(activeMicDevice);
            int start = pos - micMeterBuffer.Length;
            if (start < 0 || start + micMeterBuffer.Length > recordingClip.samples) return 0f;

            recordingClip.GetData(micMeterBuffer, start);
            float sumSq = 0f;
            for (int i = 0; i < micMeterBuffer.Length; i++)
            {
                sumSq += micMeterBuffer[i] * micMeterBuffer[i];
            }
            return Mathf.Sqrt(sumSq / micMeterBuffer.Length);
        }

        private string BuildRecordingPrompt(float elapsedSeconds, float rmsLevel)
        {
            int bars = Mathf.Clamp(Mathf.RoundToInt(rmsLevel * 30f), 0, 5);
            string meter = new string('|', bars) + new string('.', 5 - bars);
            string button = GetActiveMicButtonLabel();
            string actionHint = micActivationMode == MicActivationMode.Toggle
                ? $"Tekan [{button}] lagi untuk kirim"
                : $"Lepas [{button}] untuk kirim";
            return $"Merekam suara [{meter}] {elapsedSeconds:0.0}s\n{actionHint}";
        }

        private void FinishListeningAndProcess()
        {
            if (State != MihaAssistantState.Listening) return;

            string device = activeMicDevice;
            int samplePos = !string.IsNullOrEmpty(device) ? Microphone.GetPosition(device) : 0;
            float duration = Time.unscaledTime - recordStartTime;
            if (samplePos <= 0 && recordingClip != null && duration >= minRecordSeconds)
            {
                samplePos = Mathf.Clamp(Mathf.RoundToInt(duration * recordingClip.frequency), 1, recordingClip.samples);
            }

            if (!string.IsNullOrEmpty(device))
            {
                Microphone.End(device);
            }
            activeMicDevice = null;
            SendXrMicHaptic(vrMicHapticAmplitude * 0.6f, vrMicHapticDuration * 0.7f);

            AudioClip finishedClip = recordingClip;
            recordingClip = null;

            // Quick tap in Push-to-Talk mode shows local mission guidance.
            if (finishedClip == null || duration < minRecordSeconds || samplePos <= 0)
            {
                if (finishedClip != null) Destroy(finishedClip);
                State = MihaAssistantState.Idle;
                ShowMissionGuidance();
                return;
            }

            bool audible = HasAudibleSpeech(finishedClip, samplePos, minVoiceRmsThreshold);
            byte[] wavBytes = audible ? WavUtility.FromAudioClip(finishedClip, samplePos) : null;
            Destroy(finishedClip);

            if (!audible || wavBytes == null || wavBytes.Length == 0)
            {
                State = MihaAssistantState.Idle;
                activeTurnRoutine = StartCoroutine(ShowTemporaryMessageRoutine(
                    "Miha: Suara tidak terdeteksi. Pastikan mikrofon aktif lalu coba lagi.", 3.5f));
                return;
            }

            activeTurnRoutine = StartCoroutine(ProcessVoiceTurnRoutine(wavBytes));
        }

        private static bool HasAudibleSpeech(AudioClip clip, int sampleCount, float rmsThreshold)
        {
            if (clip == null || sampleCount <= 0) return false;
            int channels = Mathf.Max(1, clip.channels);
            int totalSamples = Mathf.Min(sampleCount, clip.samples) * channels;
            if (totalSamples <= 0) return false;

            float[] samples = new float[totalSamples];
            clip.GetData(samples, 0);

            double sumSq = 0.0;
            for (int i = 0; i < samples.Length; i++)
            {
                sumSq += samples[i] * samples[i];
            }
            float rms = Mathf.Sqrt((float)(sumSq / samples.Length));
            return rms >= rmsThreshold;
        }

        // ---------------------------------------------------------------- STT -> OpenRouter LLM -> Display pipeline

        private IEnumerator ProcessVoiceTurnRoutine(byte[] wavBytes)
        {
            State = MihaAssistantState.Thinking;
            SetSubtitle("Memahami suara...");

            string transcript = null;
            string sttError = null;
            yield return OpenRouterClient.TranscribeAsync(
                config,
                wavBytes,
                text => transcript = text,
                err => sttError = err);

            if (!string.IsNullOrEmpty(sttError))
            {
                Debug.LogWarning($"[MihaAssistant] {sttError}");
                yield return ShowTemporaryMessageRoutine($"Miha: Gagal memproses suara ({sttError}).", 4.5f);
                yield break;
            }

            if (string.IsNullOrWhiteSpace(transcript))
            {
                yield return ShowTemporaryMessageRoutine("Miha: Suara kurang jelas, coba ulangi.", 3.5f);
                yield break;
            }

            OnTranscriptReceived?.Invoke(transcript);
            yield return ProcessTextTurnRoutine(transcript);
        }

        private IEnumerator ProcessTextTurnRoutine(string userText)
        {
            State = MihaAssistantState.Thinking;
            SetSubtitle($"Kamu: \"{userText}\"\nMiha sedang berpikir...");

            List<OpenRouterChatMessage> requestMessages = BuildMessagesForTurn(userText);
            string assistantReply = null;
            string llmError = null;

            yield return OpenRouterClient.ChatCompletionAsync(
                config,
                requestMessages,
                reply => assistantReply = reply,
                err => llmError = err,
                maxTokens: Mathf.Clamp(maxLlmTokens, 64, 512));

            if (!string.IsNullOrEmpty(llmError) || string.IsNullOrWhiteSpace(assistantReply))
            {
                string errText = llmError ?? "Respons kosong dari OpenRouter";
                Debug.LogWarning($"[MihaAssistant] {errText}");
                yield return ShowTemporaryMessageRoutine($"Miha: Gagal menjawab ({errText}).", 4.5f);
                yield break;
            }

            assistantReply = SanitizeAndClampReply(assistantReply, maxReplyCharacters);
            AppendHistory(userText, assistantReply);
            OnAnswerReceived?.Invoke(assistantReply);

            AudioClip ttsClip = null;
            string ttsError = null;
            if (config != null && config.enableTts)
            {
                // Stay in Thinking state while synthesizing voice so text and audio appear together
                // without a 4-second silent gap or accidental Y-press cancellation.
                SetSubtitle($"Kamu: \"{userText}\"\nMiha sedang menyiapkan suara...");
                yield return OpenRouterClient.SynthesizeSpeechAsync(
                    config,
                    assistantReply,
                    clip => ttsClip = clip,
                    err => ttsError = err);
            }

            State = MihaAssistantState.Speaking;
            SetSubtitle($"Miha: {assistantReply}");

            float shownAt = Time.unscaledTime;
            float displaySeconds = Mathf.Clamp(
                assistantReply.Length * 0.065f,
                minAnswerDisplaySeconds,
                maxAnswerDisplaySeconds);

            bool playedTts = false;
            if (ttsClip != null)
            {
                StopActiveTtsPlayback();
                EnsureAudioSource();
                activeTtsClip = ttsClip;
                voiceAudioSource.gameObject.SetActive(true);
                voiceAudioSource.enabled = true;
                voiceAudioSource.mute = false;
                voiceAudioSource.volume = voiceVolume;
                voiceAudioSource.clip = ttsClip;

                if (backsoundManager == null) backsoundManager = FindAnyObjectByType<BacksoundManager>();
                if (backsoundManager != null)
                {
                    backsoundManager.SetDucking(true);
                    isDuckingBgm = true;
                }

                voiceAudioSource.Play();
                playedTts = true;
                Debug.Log($"[MihaAssistant] Memutar suara TTS Miha ({ttsClip.length:F2}s, {ttsClip.frequency}Hz, vol={voiceAudioSource.volume:F2}, playing={voiceAudioSource.isPlaying}).");

                float audioEndBudget = Time.unscaledTime + Mathf.Max(ttsClip.length + 1.5f, minAnswerDisplaySeconds);
                while (voiceAudioSource != null && activeTtsClip == ttsClip &&
                       (voiceAudioSource.isPlaying || PauseMenu.IsOpen) &&
                       Time.unscaledTime < audioEndBudget)
                {
                    yield return null;
                }

                yield return new WaitForSecondsRealtime(0.35f);
                float elapsedTotal = Time.unscaledTime - shownAt;
                if (elapsedTotal < minAnswerDisplaySeconds)
                {
                    yield return new WaitForSecondsRealtime(minAnswerDisplaySeconds - elapsedTotal);
                }
                StopActiveTtsPlayback();
            }
            else if (!string.IsNullOrEmpty(ttsError))
            {
                Debug.LogWarning($"[MihaAssistant] TTS OpenRouter gagal (fallback teks): {ttsError}");
            }

            if (!playedTts)
            {
                float remaining = displaySeconds - (Time.unscaledTime - shownAt);
                if (remaining > 0.05f)
                {
                    yield return new WaitForSecondsRealtime(remaining);
                }
            }

            State = MihaAssistantState.Idle;
            SetSubtitle(BuildIdleHint());
            activeTurnRoutine = null;
        }

        private IEnumerator ShowTemporaryMessageRoutine(string message, float seconds)
        {
            State = MihaAssistantState.Speaking;
            SetSubtitle(message);
            yield return new WaitForSecondsRealtime(seconds);
            State = MihaAssistantState.Idle;
            SetSubtitle(BuildIdleHint());
            activeTurnRoutine = null;
        }

        private void ShowUnconfiguredMessage()
        {
            ShowMissionGuidance();
            Debug.LogWarning(
                $"[MihaAssistant] OpenRouter API key belum diisi. " +
                $"Taruh API key Anda di Assets/StreamingAssets/{OpenRouterConfigLoader.ConfigFileName}.");
        }

        private List<OpenRouterChatMessage> BuildMessagesForTurn(string userText)
        {
            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();
            if (story == null) story = FindAnyObjectByType<StorySequenceController>();

            string storyContext = BuildStoryPhaseContext();
            string missionContext = missionManager != null
                ? missionManager.GetMissionSummaryForAssistant()
                : "Konteks misi tidak tersedia.";
            string laptopContext = disassemblyManager != null
                ? disassemblyManager.GetAssistantContextSummary()
                : "Konteks laptop tidak tersedia.";
            string cabinetContext = missionManager != null
                ? missionManager.GetCabinetContextForAssistant()
                : "Konteks lemari tidak tersedia.";
            string roomLayoutContext =
                "Meja kerja berada di depan kursi; laptop Lenovo LOQ 15IRX9 ada di tengah meja kerja. " +
                "Obeng dan wadah sekrup berada di atas meja kerja di samping laptop. " +
                "Papan Misi (papan memo gabus) menempel di dinding tepat di depan meja kerja; catatan order servis baru akan muncul di papan ini setelah misi selesai. " +
                "Lemari stok komponen berpintu dua berada di sebelah kiri meja kerja (Rak Atas = Pasta Termal CPU, Rak Tengah = Modul RAM baru, Rak Bawah = Baterai laptop baru). " +
                "Pintu masuk klien berada di sisi ruangan untuk menerima klien saat ada ketukan pintu. " +
                $"Kontrol saat ini ({(DesktopFallbackLocomotion.IsXRDisplayActive() ? "Mode VR" : "Mode Non-VR Desktop")}): " +
                (DesktopFallbackLocomotion.IsXRDisplayActive()
                    ? "Gunakan Grip untuk memegang obeng atau komponen, arahkan pointer obeng ke sekrup lalu klik Trigger untuk melepas/mengambil/memasang sekrup, X di controller kiri untuk duduk/berdiri di kursi, Y di controller kiri untuk bicara/petunjuk Miha."
                    : $"Klik kiri untuk interaksi/bongkar pasang, F untuk duduk/berdiri di kursi, K atau klik pintu untuk buka pintu, {desktopPushToTalkKey} untuk bicara ke Miha.");

            string fullSystem =
                $"{systemPersona}\n\n" +
                "[Aturan Jawaban]\n" +
                "1. Jawab HANYA berdasarkan konteks game di bawah (langkah misi berikutnya, lokasi barang/alat/komponen, urutan bongkar pasang, atau kontrol game).\n" +
                "2. Jika pertanyaan pemain TIDAK berkaitan dengan penyelesaian game ini, tolak dengan sopan dalam 1 kalimat singkat dan tawarkan bantuan untuk langkah misi saat ini.\n" +
                "3. PANJANG JAWABAN WAJIB SANGAT SINGKAT: maksimal 1-2 kalimat pendek (sekitar 15-25 kata, maksimal 160 karakter) agar muat nyaman di bubble VR.\n" +
                "4. Langsung ke inti tindakan berikutnya. JANGAN pakai bullet points, daftar bernomor, tanda bintang/markdown, atau kalimat basa-basi.\n" +
                "5. Jangan mengarang barang atau lokasi yang tidak ada di konteks.\n\n" +
                $"[Fase Cerita Saat Ini]\n{storyContext}\n\n" +
                $"[Misi Aktif]\n{missionContext}\n\n" +
                $"[Status Laptop Saat Ini]\n{laptopContext}\n\n" +
                $"[Status Lemari & Stok Komponen]\n{cabinetContext}\n\n" +
                $"[Posisi Barang & Kontrol Ruangan]\n{roomLayoutContext}";

            List<OpenRouterChatMessage> messages = new List<OpenRouterChatMessage>
            {
                new OpenRouterChatMessage("system", fullSystem)
            };

            for (int i = 0; i < history.Count; i++)
            {
                messages.Add(history[i]);
            }

            messages.Add(new OpenRouterChatMessage("user", userText));
            return messages;
        }

        private string BuildStoryPhaseContext()
        {
            if (story == null) return "Mode bebas memperbaiki laptop di meja kerja.";

            return story.CurrentPhase switch
            {
                StoryPhase.WakeUp => "Fase WakeUp: Baru bangun tidur, tunggu intro selesai.",
                StoryPhase.WaitingForDoor => "Fase WaitingForDoor: Ada klien mengetuk pintu. Pemain harus menuju dan membuka pintu untuk menerima keluhan laptop klien.",
                StoryPhase.ClientComplaint => "Fase ClientComplaint: Klien sedang menyampaikan keluhan laptopnya.",
                StoryPhase.WaitingAtDesk => "Fase WaitingAtDesk: Klien sudah memberi tugas. Pemain harus duduk di kursi depan meja kerja untuk mulai memperbaiki laptop.",
                StoryPhase.Working => "Fase Working: Pemain sedang mengerjakan perbaikan laptop di meja kerja.",
                StoryPhase.Completed => "Fase Completed: Misi perbaikan selesai. Pemain bebas istirahat atau mengambil catatan order misi baru yang tertempel di Papan Misi (papan memo gabus di dinding depan meja) untuk memanggil klien berikutnya.",
                _ => "Status cerita tidak diketahui."
            };
        }

        private void AppendHistory(string userText, string assistantReply)
        {
            history.Add(new OpenRouterChatMessage("user", userText));
            history.Add(new OpenRouterChatMessage("assistant", assistantReply));

            int maxMessages = Mathf.Max(2, maxHistoryTurns * 2);
            while (history.Count > maxMessages)
            {
                history.RemoveAt(0);
            }
        }

        private static string SanitizeAndClampReply(string reply, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(reply)) return string.Empty;

            string cleaned = reply
                .Replace("**", string.Empty)
                .Replace("__", string.Empty)
                .Replace("###", string.Empty)
                .Replace("##", string.Empty)
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim();

            while (cleaned.Contains("  "))
            {
                cleaned = cleaned.Replace("  ", " ");
            }

            if (maxChars <= 0 || cleaned.Length <= maxChars) return cleaned;

            string slice = cleaned.Substring(0, maxChars);
            int lastSentenceEnd = slice.LastIndexOfAny(new[] { '.', '!', '?' });
            if (lastSentenceEnd >= maxChars / 2)
            {
                return slice.Substring(0, lastSentenceEnd + 1).Trim();
            }

            int lastSpace = slice.LastIndexOf(' ');
            if (lastSpace > 20)
            {
                slice = slice.Substring(0, lastSpace);
            }
            return slice.TrimEnd(' ', ',', ';', ':') + "...";
        }

        // ---------------------------------------------------------------- visuals & audio helpers

        private void UpdateLookAtUser()
        {
            Camera cam = ResolveCamera();
            if (cam == null) return;

            Vector3 toCam = cam.transform.position - transform.position;
            bool inspecting = inspectController != null && inspectController.IsActive;
            if (!inspecting)
            {
                toCam.y = 0f;
            }
            if (toCam.sqrMagnitude < 0.001f) return;

            Vector3 up = inspecting ? inspectController.InspectForward : Vector3.up;
            Quaternion targetRot = Quaternion.LookRotation(toCam.normalized, up);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, Time.deltaTime * lookTurnSpeed);
        }

        private Camera ResolveCamera()
        {
            if (xrOrigin != null && xrOrigin.Camera != null) return xrOrigin.Camera;
            return Camera.main;
        }

        private void EnsureAudioSource()
        {
            if (voiceAudioSource == null) voiceAudioSource = GetComponentInChildren<AudioSource>(true);
            if (voiceAudioSource == null)
            {
                GameObject emitter = new GameObject("MihaVoiceEmitter");
                emitter.transform.SetParent(transform, false);
                emitter.transform.localPosition = new Vector3(0f, 0.045f, 0f);
                voiceAudioSource = emitter.AddComponent<AudioSource>();
            }
            voiceAudioSource.playOnAwake = false;
            voiceAudioSource.loop = false;
            voiceAudioSource.spatialBlend = 1f; // 3D spatial audio coming from Miha's floating body
            voiceAudioSource.rolloffMode = AudioRolloffMode.Logarithmic;
            voiceAudioSource.minDistance = 0.75f;
            voiceAudioSource.maxDistance = 8f;
            voiceAudioSource.dopplerLevel = 0f;
            voiceAudioSource.spread = 25f;
            voiceAudioSource.volume = voiceVolume;
        }

        private void EnsureSubtitleLabel()
        {
            if (subtitleLabel != null) return;
            speechBubble = new WorldTextPanel(
                transform,
                "Miha Speech Bubble",
                440f,
                speechBubble: true,
                maxHeight: 280f,
                renderOnTop: true,
                sortingOrder: 60);
        }

        private void SetSubtitle(string text, bool immediate = false)
        {
            subtitleText = text;
            speechBubble?.Show(text, immediate);
            if (subtitleLabel != null)
            {
                subtitleLabel.text = text;
            }
        }

        private string GetActiveMicButtonLabel()
        {
            string xrButton = xrPttHand == UnityEngine.XR.InputDeviceCharacteristics.Right ? "B" : "Y";
            return DesktopFallbackLocomotion.IsXRDisplayActive() ? xrButton : desktopPushToTalkKey.ToString();
        }

        private string BuildIdleHint()
        {
            if (missionManager != null && missionManager.Status == MissionStatus.Completed)
            {
                return missionManager.HasCompletedAllUniqueMissions
                    ? "Semua kasus sudah selesai! Ambil order baru di Papan Misi kalau mau lanjut lagi."
                    : "Misi selesai! Istirahat dulu atau ambil order baru di Papan Misi saat siap.";
            }

            string button = GetActiveMicButtonLabel();
            if (IsAiConfigured)
            {
                return micActivationMode == MicActivationMode.Toggle
                    ? $"[{button}] Tekan untuk tanya Miha"
                    : $"[{button}] Tahan untuk tanya Miha · Ketuk untuk petunjuk";
            }

            return $"[{button}] Petunjuk Miha (Isi API key OpenRouter untuk suara)";
        }

        public void ShowMissionGuidance()
        {
            if (!CanUseAssistant || State != MihaAssistantState.Idle) return;
            if (missionManager == null || missionManager.Status == MissionStatus.NotStarted)
            {
                SetSubtitle(BuildIdleHint());
                return;
            }

            if (missionManager.Status == MissionStatus.Completed)
            {
                MissionBoardController board = story != null ? story.MissionBoard : null;
                if (board != null && board.IsOfferVisible)
                {
                    guidanceTarget = null;
                    guideToHomePosition = false;
                    customGuidanceWorldPos = board.OfferWorldCenter;
                    guidanceUntil = Time.unscaledTime + 7f;
                    EnsureTargetMarker();
                    targetMarker.gameObject.SetActive(true);
                    SetSubtitle($"Ambil catatan \"{board.OfferedMission.title}\" di Papan Misi saat kamu siap lanjut.");
                    return;
                }

                ClearGuidance();
                SetSubtitle(BuildIdleHint());
                return;
            }

            // Priority 1: If a screw is currently held on the screwdriver tip, guide directly to its home hole on the laptop.
            if (disassemblyManager != null && disassemblyManager.CarriedScrew != null)
            {
                LaptopDisassemblyPart carriedScrew = disassemblyManager.CarriedScrew;
                guidanceTarget = carriedScrew;
                guideToHomePosition = true;
                customGuidanceWorldPos = null;
                guidanceUntil = Time.unscaledTime + 8f;

                EnsureTargetMarker();
                targetMarker.gameObject.SetActive(true);
                if (disassemblyManager.CanInstall(carriedScrew, out string blockedReason, checkTool: false))
                {
                    SetSubtitle($"Arahkan ke lubang {carriedScrew.DisplayName} (tanda cyan) lalu klik Trigger untuk memasang.");
                }
                else
                {
                    SetSubtitle($"{blockedReason} Arahkan ke wadah lalu klik Trigger untuk mengembalikan.");
                }
                return;
            }

            // Priority 2: If a removed non-screw component is held in hand and ready to install, guide to its seat on the laptop.
            if (disassemblyManager != null &&
                disassemblyManager.HeldManualPart != null &&
                disassemblyManager.CanInstall(disassemblyManager.HeldManualPart, out _, checkTool: false))
            {
                LaptopDisassemblyPart heldPart = disassemblyManager.HeldManualPart;
                guidanceTarget = heldPart;
                guideToHomePosition = true;
                customGuidanceWorldPos = null;
                guidanceUntil = Time.unscaledTime + 8f;

                EnsureTargetMarker();
                targetMarker.gameObject.SetActive(true);
                SetSubtitle($"Pasang {heldPart.DisplayName} ke posisi bertanda cyan di laptop.");
                return;
            }

            guidanceTarget = missionManager.GetGuidanceTarget(out bool installing);
            guideToHomePosition = false;
            customGuidanceWorldPos = null;
            guidanceUntil = Time.unscaledTime + 6f;

            if (guidanceTarget == null)
            {
                if (missionManager.TryGetCabinetOrPasteGuidance(out Vector3 customPos, out string customInstruction))
                {
                    customGuidanceWorldPos = customPos;
                    EnsureTargetMarker();
                    targetMarker.gameObject.SetActive(true);
                    SetSubtitle(customInstruction);
                    return;
                }

                ClearGuidance();
                SetSubtitle(missionManager.CurrentStepHint);
                return;
            }

            EnsureTargetMarker();
            targetMarker.gameObject.SetActive(true);
            if (guidanceTarget.IsScrew)
            {
                if (installing && guidanceTarget.IsRemoved)
                {
                    SetSubtitle($"Arahkan obeng ke {guidanceTarget.DisplayName} di wadah lalu klik Trigger untuk mengambil.");
                }
                else if (!installing)
                {
                    SetSubtitle($"Arahkan obeng ke {guidanceTarget.DisplayName} lalu klik Trigger untuk melepas.");
                }
                else
                {
                    SetSubtitle($"Pasang kembali {guidanceTarget.DisplayName}.");
                }
            }
            else
            {
                SetSubtitle($"{(installing ? "Pasang kembali" : "Lepas")} {guidanceTarget.DisplayName}.");
            }
        }

        private void EnsureTargetMarker()
        {
            if (targetMarker != null) return;
            var marker = new GameObject("Miha Target", typeof(RectTransform), typeof(Canvas));
            targetMarker = (RectTransform)marker.transform;
            targetMarker.SetParent(transform, false);
            marker.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            targetMarker.localScale = Vector3.one * 0.015f / Mathf.Max(0.001f, transform.lossyScale.x);
            var icon = new GameObject("Cyan Marker", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            icon.transform.SetParent(targetMarker, false);
            icon.rectTransform.sizeDelta = Vector2.one;
            icon.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            icon.color = new Color32(97, 238, 244, 255);
            icon.raycastTarget = false;
        }

        private void QueueGuidance(RepairMissionDefinition _) => guidancePending = true;
        private void QueueGuidance(string _) => guidancePending = true;
        private void QueueGuidance(LaptopDisassemblyPart _) => guidancePending = true;
        private void QueueCabinetDoorGuidance(CabinetDoorController _, bool __) => guidancePending = true;
        private void QueueSparePartGuidance(SparePartItem _) => guidancePending = true;

        private void ClearGuidance()
        {
            guidanceTarget = null;
            guideToHomePosition = false;
            customGuidanceWorldPos = null;
            if (targetMarker != null) targetMarker.gameObject.SetActive(false);
        }
    }
}
