using System.Collections;
using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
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

    /// <summary>
    /// Voice assistant and local mission guide grounded in live laptop state.
    /// </summary>
    [DisallowMultipleComponent]
    public class MihaAssistantController : MonoBehaviour
    {
        private static readonly List<UnityEngine.XR.InputDevice> XrControllers = new List<UnityEngine.XR.InputDevice>();

        [Header("References")]
        [SerializeField] private LaptopDisassemblyManager disassemblyManager;
        [SerializeField] private MissionManager missionManager;
        [SerializeField] private XROrigin xrOrigin;
        [SerializeField] private AudioSource voiceAudioSource;
        [SerializeField] private TMP_Text subtitleLabel;

        [Header("Input")]
        [SerializeField] private Key desktopPushToTalkKey = Key.V;
        [SerializeField] private UnityEngine.XR.InputDeviceCharacteristics xrPttHand = UnityEngine.XR.InputDeviceCharacteristics.Left;
        [SerializeField] private int micSampleRate = 16000;
        [SerializeField] private int maxRecordSeconds = 15;
        [SerializeField] private float minRecordSeconds = 0.25f;

        [Header("Behavior & UI")]
        [SerializeField] private bool lookAtUser = true;
        [SerializeField] private float lookTurnSpeed = 4f;
        [SerializeField] private Vector3 subtitleOffsetMeters = new Vector3(0.045f, 0.145f, 0f);
        [SerializeField] private int maxHistoryTurns = 6;
        [SerializeField] private bool enableTts = true;
        [Tooltip("Optional HTTPS gateway base URL, including /v1 when required. Never include credentials.")]
        [SerializeField] private string deepSeekBackendUrl;

        [Header("Prompt")]
        [TextArea(3, 6)]
        [SerializeField] private string systemPersona =
            "Kamu adalah Miha, asisten robot melayang yang ramah dan ahli teknisi laptop Lenovo LOQ 15IRX9 di ruang kosan VR. " +
            "Jawablah dalam bahasa Indonesia yang ringkas, jelas, dan langsung membantu user memperbaiki atau membongkar laptop di meja. " +
            "Maksimal 2-3 kalimat per jawaban agar nyaman didengar lewat suara.";

        private readonly List<SumopodChatMessage> history = new List<SumopodChatMessage>();
        private SumopodConfigData config;
        private AudioClip recordingClip;
        private AudioClip generatedVoiceClip;
        private string activeMicDevice;
        private float recordStartTime;
        private bool wasPttPressed;
        private Coroutine activeTurnRoutine;
        private WorldTextPanel speechBubble;
        private RectTransform targetMarker;
        private LaptopDisassemblyPart guidanceTarget;
        private Vector3 homePosition;
        private float guidanceUntil;
        private bool guidancePending;
        private string subtitleText;
        private StorySequenceController story;
        private bool storyPaused;

        public MihaAssistantState State { get; private set; } = MihaAssistantState.Idle;

        private void Awake()
        {
            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            story = FindFirstObjectByType<StorySequenceController>();

            EnsureAudioSource();
            EnsureSubtitleLabel();
            homePosition = transform.position;
        }

        private void OnEnable()
        {
            if (missionManager != null) missionManager.OnMissionStepChanged += QueueGuidance;
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved += QueueGuidance;
                disassemblyManager.OnPartInstalled += QueueGuidance;
            }
            guidancePending = true;
        }

        private void OnDisable()
        {
            if (missionManager != null) missionManager.OnMissionStepChanged -= QueueGuidance;
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved -= QueueGuidance;
                disassemblyManager.OnPartInstalled -= QueueGuidance;
            }
            StopAllCoroutines();
            CancelVoiceTurn();
        }

        private void CancelVoiceTurn()
        {
            if (activeTurnRoutine != null) StopCoroutine(activeTurnRoutine);
            activeTurnRoutine = null;
            if (activeMicDevice != null) Microphone.End(activeMicDevice);
            activeMicDevice = null;
            if (recordingClip != null) Destroy(recordingClip);
            recordingClip = null;
            ClearVoiceClip();
            State = MihaAssistantState.Idle;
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
                wasPttPressed = IsPushToTalkPressed();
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

            HandlePushToTalkInput();
        }

        private void LateUpdate()
        {
            Camera camera = ResolveCamera();
            if (guidanceTarget != null && (guidanceTarget.IsAnimating || Time.unscaledTime >= guidanceUntil))
            {
                ClearGuidance();
                if (State == MihaAssistantState.Idle) SetSubtitle(BuildIdleHint());
            }

            Vector3 cameraRight = camera != null ? camera.transform.right : Vector3.right;
            Vector3 lateral = Vector3.ProjectOnPlane(cameraRight, Vector3.up).normalized;
            if (guidanceTarget != null && Vector3.Dot(homePosition - guidanceTarget.WorldCenter, lateral) < 0f)
                lateral = -lateral;

            Vector3 destination = guidanceTarget != null
                ? guidanceTarget.WorldCenter + lateral * 0.20f + Vector3.up * 0.18f
                : homePosition;
            transform.position = Vector3.MoveTowards(transform.position, destination, 0.70f * Time.deltaTime);
            Vector3 bubbleOffset = cameraRight * subtitleOffsetMeters.x + Vector3.up * subtitleOffsetMeters.y;
            if (camera != null) bubbleOffset += camera.transform.forward * subtitleOffsetMeters.z;
            speechBubble?.Place(transform.position + bubbleOffset, camera, 0.00066f);

            if (guidanceTarget != null && camera != null)
            {
                Vector3 center = guidanceTarget.WorldCenter + Vector3.up * 0.028f;
                Vector3 view = center - camera.transform.position;
                if (view.sqrMagnitude > 0.001f)
                    targetMarker.SetPositionAndRotation(center, Quaternion.LookRotation(view, Vector3.up));
            }
        }

        // ---------------------------------------------------------------- initialization & permissions

        private IEnumerator InitializeRoutine()
        {
            yield return SumopodConfigLoader.LoadAsync(loaded => config = loaded, deepSeekBackendUrl);

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
            }
#endif

            if (CanUseAssistant && string.IsNullOrEmpty(subtitleText)) SetSubtitle(BuildIdleHint());
        }

        private bool CanUseAssistant => !PauseMenu.IsOpen && (story == null || story.CanUseWorkbench);

        public void SetVoiceVolume(float volume)
        {
            if (voiceAudioSource != null) voiceAudioSource.volume = Mathf.Clamp01(volume);
        }

        // ---------------------------------------------------------------- public API

        /// <summary>Sends a text question directly to Miha (useful for UI buttons or desktop testing).</summary>
        public void AskQuestion(string question)
        {
            if (!CanUseAssistant || string.IsNullOrWhiteSpace(question) || State != MihaAssistantState.Idle) return;
            if (config == null || !config.CanMakeRequests)
            {
                ShowMissionGuidance();
                return;
            }
            activeTurnRoutine = StartCoroutine(ProcessTextTurnRoutine(question.Trim()));
        }

        // ---------------------------------------------------------------- push-to-talk input

        private void HandlePushToTalkInput()
        {
            bool pttPressed = IsPushToTalkPressed();

            if (pttPressed && !wasPttPressed)
            {
                BeginListening();
            }
            else if (!pttPressed && wasPttPressed && State == MihaAssistantState.Listening)
            {
                FinishListeningAndProcess();
            }

            wasPttPressed = pttPressed;
        }

        private bool IsPushToTalkPressed()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null && kb[desktopPushToTalkKey].isPressed)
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

        private void BeginListening()
        {
            if (State != MihaAssistantState.Idle) return;

            if (config == null || !config.CanMakeRequests)
            {
                ShowMissionGuidance();
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
                ShowMissionGuidance();
                return;
            }
#endif
            if (Microphone.devices == null || Microphone.devices.Length == 0)
            {
                Debug.LogWarning("[MihaAssistant] Mikrofon tidak ditemukan. Memakai petunjuk misi.");
                RequestSpokenGuidance();
                return;
            }

            ClearGuidance();
            activeMicDevice = Microphone.devices[0];
            recordingClip = Microphone.Start(activeMicDevice, false, Mathf.Max(2, maxRecordSeconds), micSampleRate);
            if (recordingClip == null)
            {
                activeMicDevice = null;
                RequestSpokenGuidance();
                return;
            }
            recordStartTime = Time.unscaledTime;
            State = MihaAssistantState.Listening;
            SetSubtitle("Mendengarkan... (lepas tombol untuk kirim)");
        }

        private void FinishListeningAndProcess()
        {
            int samplePos = Microphone.GetPosition(activeMicDevice);
            if (samplePos <= 0 && recordingClip != null && Time.unscaledTime - recordStartTime >= recordingClip.length)
                samplePos = recordingClip.samples;
            Microphone.End(activeMicDevice);
            activeMicDevice = null;

            float duration = Time.unscaledTime - recordStartTime;
            byte[] wavBytes = recordingClip != null && duration >= minRecordSeconds && samplePos > 0
                ? WavUtility.FromAudioClip(recordingClip, samplePos)
                : null;
            if (recordingClip != null) Destroy(recordingClip);
            recordingClip = null;
            if (wavBytes == null)
            {
                State = MihaAssistantState.Idle;
                RequestSpokenGuidance();
                return;
            }

            activeTurnRoutine = StartCoroutine(ProcessVoiceTurnRoutine(wavBytes));
        }

        // ---------------------------------------------------------------- STT -> LLM -> TTS pipeline

        private IEnumerator ProcessVoiceTurnRoutine(byte[] wavBytes)
        {
            State = MihaAssistantState.Thinking;
            SetSubtitle("Memahami suara...");

            string transcript = null;
            string sttError = null;
            yield return SumopodClient.TranscribeAsync(
                config,
                wavBytes,
                text => transcript = text,
                err => sttError = err);

            if (!string.IsNullOrEmpty(sttError))
            {
                State = MihaAssistantState.Idle;
                Debug.LogWarning($"[MihaAssistant] {sttError}");
                ShowMissionGuidance();
                activeTurnRoutine = null;
                yield break;
            }

            if (string.IsNullOrWhiteSpace(transcript))
            {
                State = MihaAssistantState.Idle;
                SetSubtitle("Miha: Suara kurang jelas, coba ulangi.");
                activeTurnRoutine = null;
                yield break;
            }

            yield return ProcessTextTurnRoutine(transcript);
        }

        private IEnumerator ProcessTextTurnRoutine(string userText)
        {
            State = MihaAssistantState.Thinking;
            SetSubtitle($"Kamu: \"{userText}\"\nMiha sedang berpikir...");

            List<SumopodChatMessage> requestMessages = BuildMessagesForTurn(userText);
            string assistantReply = null;
            string llmError = null;

            yield return SumopodClient.ChatCompletionAsync(
                config,
                requestMessages,
                reply => assistantReply = reply,
                err => llmError = err);

            if (!string.IsNullOrEmpty(llmError) || string.IsNullOrWhiteSpace(assistantReply))
            {
                State = MihaAssistantState.Idle;
                Debug.LogWarning($"[MihaAssistant] {llmError ?? "Respons kosong"}");
                ShowMissionGuidance();
                activeTurnRoutine = null;
                yield break;
            }

            AppendHistory(userText, assistantReply);
            State = MihaAssistantState.Speaking;
            SetSubtitle(assistantReply);

            if (enableTts)
            {
                AudioClip ttsClip = null;
                string ttsError = null;
                yield return SumopodClient.TextToSpeechAsync(
                    config,
                    assistantReply,
                    clip => ttsClip = clip,
                    err => ttsError = err);

                if (ttsClip != null && voiceAudioSource != null)
                {
                    State = MihaAssistantState.Speaking;
                    SetSubtitle(assistantReply);
                    generatedVoiceClip = ttsClip;
                    voiceAudioSource.clip = ttsClip;
                    voiceAudioSource.Play();

                    while (voiceAudioSource != null && voiceAudioSource.isPlaying && State == MihaAssistantState.Speaking)
                    {
                        yield return null;
                    }
                    ClearVoiceClip();
                }
                else
                {
                    if (ttsClip != null) Destroy(ttsClip);
                    if (!string.IsNullOrEmpty(ttsError))
                    {
                        Debug.LogWarning($"[MihaAssistant] TTS fallback ke teks saja: {ttsError}");
                    }
                    SetSubtitle(assistantReply);
                    yield return new WaitForSecondsRealtime(4f);
                }
            }
            else
            {
                SetSubtitle(assistantReply);
                yield return new WaitForSecondsRealtime(4f);
            }

            State = MihaAssistantState.Idle;
            SetSubtitle(BuildIdleHint());
            activeTurnRoutine = null;
        }

        private List<SumopodChatMessage> BuildMessagesForTurn(string userText)
        {
            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();

            string missionContext = missionManager != null
                ? missionManager.GetMissionSummaryForAssistant()
                : "Konteks misi tidak tersedia.";
            string laptopContext = disassemblyManager != null
                ? disassemblyManager.GetAssistantContextSummary()
                : "Konteks laptop tidak tersedia.";

            string fullSystem = $"{systemPersona}\nUtamakan langkah misi dan urutan komponen di bawah. " +
                "Jawab dalam 1–2 kalimat pendek dan sarankan satu tindakan saja. Jika lokasi belum diketahui, katakan demikian. " +
                $"\n\n[Misi Aktif]\n{missionContext}\n\n[Status Laptop Saat Ini]\n{laptopContext}";
            List<SumopodChatMessage> messages = new List<SumopodChatMessage>
            {
                new SumopodChatMessage("system", fullSystem)
            };

            for (int i = 0; i < history.Count; i++)
            {
                messages.Add(history[i]);
            }

            messages.Add(new SumopodChatMessage("user", userText));
            return messages;
        }

        private void AppendHistory(string userText, string assistantReply)
        {
            history.Add(new SumopodChatMessage("user", userText));
            history.Add(new SumopodChatMessage("assistant", assistantReply));

            int maxMessages = Mathf.Max(2, maxHistoryTurns * 2);
            while (history.Count > maxMessages)
            {
                history.RemoveAt(0);
            }
        }

        // ---------------------------------------------------------------- visuals & audio helpers

        private void UpdateLookAtUser()
        {
            Camera cam = ResolveCamera();
            if (cam == null) return;

            Vector3 toCam = cam.transform.position - transform.position;
            toCam.y = 0f;
            if (toCam.sqrMagnitude < 0.001f) return;

            Quaternion targetRot = Quaternion.LookRotation(toCam.normalized, Vector3.up);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, Time.deltaTime * lookTurnSpeed);
        }

        private Camera ResolveCamera()
        {
            if (xrOrigin != null && xrOrigin.Camera != null) return xrOrigin.Camera;
            return Camera.main;
        }

        private void EnsureAudioSource()
        {
            if (voiceAudioSource == null) voiceAudioSource = GetComponent<AudioSource>();
            if (voiceAudioSource == null) voiceAudioSource = gameObject.AddComponent<AudioSource>();
            voiceAudioSource.playOnAwake = false;
            voiceAudioSource.spatialBlend = 1f; // 3D spatial audio coming from Miha
            voiceAudioSource.minDistance = 0.6f;
            voiceAudioSource.maxDistance = 8f;
        }

        private void EnsureSubtitleLabel()
        {
            if (subtitleLabel != null) return;
            speechBubble = new WorldTextPanel(transform, "Miha Speech Bubble", 390f, true);
        }

        private void SetSubtitle(string text)
        {
            subtitleText = text;
            speechBubble?.Show(text);
            if (subtitleLabel != null)
            {
                subtitleLabel.text = text;
            }
        }

        private string BuildIdleHint()
        {
            bool voiceAvailable = config != null && config.CanMakeRequests;
            string xrButton = xrPttHand == UnityEngine.XR.InputDeviceCharacteristics.Right ? "B" : "Y";
            string button = DesktopFallbackLocomotion.IsXRDisplayActive() ? xrButton : desktopPushToTalkKey.ToString();
            return voiceAvailable ? $"[{button}] Petunjuk · Tahan untuk bicara" : $"[{button}] Petunjuk Miha";
        }

        private void RequestSpokenGuidance()
        {
            ShowMissionGuidance();
            if (config != null && config.CanMakeRequests && enableTts &&
                missionManager != null && missionManager.Status == MissionStatus.InProgress)
            {
                activeTurnRoutine = StartCoroutine(SpeakCurrentGuidance(subtitleText));
            }
        }

        private IEnumerator SpeakCurrentGuidance(string text)
        {
            State = MihaAssistantState.Thinking;
            if (guidanceTarget != null) guidanceUntil = float.PositiveInfinity;
            AudioClip clip = null;
            yield return SumopodClient.TextToSpeechAsync(config, text, result => clip = result,
                error => Debug.LogWarning($"[MihaAssistant] {error}"));

            // A part may have moved while speech was being prepared.
            if (clip != null && !guidancePending && voiceAudioSource != null)
            {
                State = MihaAssistantState.Speaking;
                generatedVoiceClip = clip;
                if (guidanceTarget != null) guidanceUntil = Time.unscaledTime + clip.length + 1.5f;
                voiceAudioSource.clip = clip;
                voiceAudioSource.Play();
                yield return new WaitWhile(() => voiceAudioSource != null && voiceAudioSource.isPlaying);
                ClearVoiceClip();
            }
            else if (clip != null)
            {
                Destroy(clip);
            }

            if (guidanceTarget != null && float.IsPositiveInfinity(guidanceUntil))
                guidanceUntil = Time.unscaledTime + 4f;
            State = MihaAssistantState.Idle;
            activeTurnRoutine = null;
        }

        public void ShowMissionGuidance()
        {
            if (!CanUseAssistant || State != MihaAssistantState.Idle) return;
            if (missionManager == null || missionManager.Status == MissionStatus.NotStarted)
            {
                SetSubtitle(BuildIdleHint());
                return;
            }

            guidanceTarget = missionManager.GetGuidanceTarget(out bool installing);
            guidanceUntil = Time.unscaledTime + 6f;
            if (guidanceTarget == null)
            {
                ClearGuidance();
                SetSubtitle(missionManager.CurrentStepHint);
                return;
            }

            if (targetMarker == null)
            {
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
            targetMarker.gameObject.SetActive(true);
            SetSubtitle($"{(installing ? "Pasang kembali" : "Lepas")} {guidanceTarget.DisplayName}.");
        }

        private void QueueGuidance(string _) => guidancePending = true;
        private void QueueGuidance(LaptopDisassemblyPart _) => guidancePending = true;

        private void ClearGuidance()
        {
            guidanceTarget = null;
            if (targetMarker != null) targetMarker.gameObject.SetActive(false);
        }

        private void ClearVoiceClip()
        {
            if (generatedVoiceClip == null) return;
            if (voiceAudioSource != null && voiceAudioSource.clip == generatedVoiceClip)
            {
                voiceAudioSource.Stop();
                voiceAudioSource.clip = null;
            }
            Destroy(generatedVoiceClip);
            generatedVoiceClip = null;
        }
    }
}
