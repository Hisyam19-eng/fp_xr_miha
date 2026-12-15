using System.Collections;
using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using XRFixIt.Gameplay;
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
    /// Full voice-to-voice AI assistant for Miha using Sumopod (STT -> LLM -> TTS),
    /// grounded with live disassembly state from LaptopDisassemblyManager.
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
        [SerializeField] private Vector3 subtitleLocalOffset = new Vector3(0f, 8.5f, 0f);
        [SerializeField] private int maxHistoryTurns = 6;
        [SerializeField] private bool enableTts = true;

        [Header("Prompt")]
        [TextArea(3, 6)]
        [SerializeField] private string systemPersona =
            "Kamu adalah Miha, asisten robot melayang yang ramah dan ahli teknisi laptop Lenovo LOQ 15IRX9 di ruang kosan VR. " +
            "Jawablah dalam bahasa Indonesia yang ringkas, jelas, dan langsung membantu user memperbaiki atau membongkar laptop di meja. " +
            "Maksimal 2-3 kalimat per jawaban agar nyaman didengar lewat suara.";

        private readonly List<SumopodChatMessage> history = new List<SumopodChatMessage>();
        private SumopodConfigData config;
        private AudioClip recordingClip;
        private string activeMicDevice;
        private float recordStartTime;
        private bool wasPttPressed;
        private Coroutine activeTurnRoutine;

        public MihaAssistantState State { get; private set; } = MihaAssistantState.Idle;

        private void Awake()
        {
            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();

            EnsureAudioSource();
            EnsureSubtitleLabel();
        }

        private void Start()
        {
            StartCoroutine(InitializeRoutine());
        }

        private void Update()
        {
            if (lookAtUser)
            {
                UpdateLookAtUser();
            }

            HandlePushToTalkInput();
        }

        // ---------------------------------------------------------------- initialization & permissions

        private IEnumerator InitializeRoutine()
        {
            yield return SumopodConfigLoader.LoadAsync(loaded => config = loaded);

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
            {
                UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
            }
#endif

            if (config != null && config.HasValidApiKey)
            {
                SetSubtitle(BuildIdleHint());
            }
            else
            {
                SetSubtitle("Miha: Isi API key Sumopod di StreamingAssets/sumopod_config.json");
            }
        }

        // ---------------------------------------------------------------- public API

        /// <summary>Sends a text question directly to Miha (useful for UI buttons or desktop testing).</summary>
        public void AskQuestion(string question)
        {
            if (string.IsNullOrWhiteSpace(question) || State == MihaAssistantState.Thinking) return;
            if (activeTurnRoutine != null) StopCoroutine(activeTurnRoutine);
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
            if (State == MihaAssistantState.Thinking) return;

            if (config == null || !config.HasValidApiKey)
            {
                SetSubtitle("Miha: API key Sumopod belum diisi.");
                return;
            }

            if (Microphone.devices == null || Microphone.devices.Length == 0)
            {
                SetSubtitle("Miha: Mikrofon tidak ditemukan.");
                return;
            }

            if (voiceAudioSource != null && voiceAudioSource.isPlaying)
            {
                voiceAudioSource.Stop();
            }

            activeMicDevice = Microphone.devices[0];
            recordingClip = Microphone.Start(activeMicDevice, false, Mathf.Max(2, maxRecordSeconds), micSampleRate);
            recordStartTime = Time.unscaledTime;
            State = MihaAssistantState.Listening;
            SetSubtitle("Mendengarkan... (lepas tombol untuk kirim)");
        }

        private void FinishListeningAndProcess()
        {
            int samplePos = Microphone.GetPosition(activeMicDevice);
            Microphone.End(activeMicDevice);

            float duration = Time.unscaledTime - recordStartTime;
            if (recordingClip == null || duration < minRecordSeconds || samplePos <= 0)
            {
                State = MihaAssistantState.Idle;
                SetSubtitle(BuildIdleHint());
                return;
            }

            byte[] wavBytes = WavUtility.FromAudioClip(recordingClip, samplePos);
            if (activeTurnRoutine != null) StopCoroutine(activeTurnRoutine);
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
                SetSubtitle($"Miha (STT gagal): {sttError}");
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
                SetSubtitle($"Miha (LLM gagal): {llmError ?? "Respons kosong"}");
                activeTurnRoutine = null;
                yield break;
            }

            AppendHistory(userText, assistantReply);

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
                    voiceAudioSource.clip = ttsClip;
                    voiceAudioSource.Play();

                    while (voiceAudioSource != null && voiceAudioSource.isPlaying && State == MihaAssistantState.Speaking)
                    {
                        yield return null;
                    }
                }
                else
                {
                    if (!string.IsNullOrEmpty(ttsError))
                    {
                        Debug.LogWarning($"[MihaAssistant] TTS fallback ke teks saja: {ttsError}");
                    }
                    SetSubtitle(assistantReply);
                    yield return new WaitForSeconds(4f);
                }
            }
            else
            {
                SetSubtitle(assistantReply);
                yield return new WaitForSeconds(4f);
            }

            State = MihaAssistantState.Idle;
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

            string fullSystem = $"{systemPersona}\n\n[Misi Aktif]\n{missionContext}\n\n[Status Laptop Saat Ini]\n{laptopContext}";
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

            GameObject labelGo = new GameObject("Miha_Subtitle");
            labelGo.transform.SetParent(transform, false);
            labelGo.transform.localPosition = subtitleLocalOffset;

            float invScale = transform.localScale.x > 0.001f ? 1f / transform.localScale.x : 1f;
            labelGo.transform.localScale = Vector3.one * invScale;

            TextMeshPro tmp = labelGo.AddComponent<TextMeshPro>();
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.fontSize = 1.4f;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.color = Color.white;

            RectTransform rt = tmp.rectTransform;
            rt.sizeDelta = new Vector2(0.75f, 0.28f);

            subtitleLabel = tmp;
        }

        private void SetSubtitle(string text)
        {
            if (subtitleLabel != null)
            {
                subtitleLabel.text = text;
            }
        }

        private string BuildIdleHint()
        {
            return DesktopFallbackLocomotion.IsXRDisplayActive()
                ? "[Tahan Y] Tanya Miha"
                : $"[Tahan {desktopPushToTalkKey}] Tanya Miha";
        }
    }
}
