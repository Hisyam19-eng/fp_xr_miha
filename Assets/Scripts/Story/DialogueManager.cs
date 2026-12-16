using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using XRFixIt.AI;
using XRFixIt.Art;
using XRFixIt.Audio;
using XRFixIt.XR;

namespace XRFixIt.Story
{
    /// <summary>Single voiced dialogue entry with speaker label, subtitle text, and audio clip.</summary>
    [Serializable]
    public class DialogueLine
    {
        public string speakerName = "Miha";
        [TextArea(2, 4)]
        public string subtitleText;
        public AudioClip voiceClip;
        [Tooltip("Extra pause after the voice clip finishes (or fallback duration if no clip is assigned).")]
        public float postDelaySeconds = 0.4f;
        [Tooltip("Fallback duration used when voiceClip is null so subtitles remain readable.")]
        public float fallbackReadDuration = 3.5f;
    }

    /// <summary>
    /// Plays sequential voice-acted dialogue lines for Miha and Client NPCs,
    /// updates subtitle UI, and automatically ducks background music while speaking.
    /// </summary>
    [DisallowMultipleComponent]
    public class DialogueManager : MonoBehaviour
    {
        [Header("Audio")]
        [SerializeField] private AudioSource voiceAudioSource;
        [SerializeField] private BacksoundManager backsoundManager;
        [SerializeField] private ClientAnimationPresenter clientPresenter;
        [SerializeField] private MihaAssistantController mihaAssistant;

        [Header("Subtitle UI (Optional)")]
        [SerializeField] private GameObject subtitleRoot;
        [SerializeField] private TMP_Text speakerLabel;
        [SerializeField] private TMP_Text subtitleLabel;

        private const float DefaultSubtitleDistance = 0.90f;
        private const float DefaultSubtitleDownOffset = 0.20f;
        private const float DefaultSubtitleScale = 0.00110f;

        private readonly RaycastHit[] subtitleSurfaceHits = new RaycastHit[16];
        private Coroutine playbackCoroutine;
        private WorldTextPanel subtitlePanel;
        private XROrigin xrOrigin;
        private Camera playerCamera;
        private string prompt;
        private AudioSource activeVoiceSource;
        private float voiceVolume = 1f;
        private float smoothedSubtitleDistance = DefaultSubtitleDistance;

        /// <summary>True while a dialogue line or sequence is actively playing.</summary>
        public bool IsPlaying { get; private set; }

        /// <summary>Raised when a dialogue line starts.</summary>
        public event Action<DialogueLine> OnLineStarted;

        /// <summary>Raised when a sequence finishes playing.</summary>
        public event Action OnSequenceCompleted;

        private void Awake()
        {
            if (voiceAudioSource == null)
            {
                voiceAudioSource = GetComponent<AudioSource>();
                if (voiceAudioSource == null)
                {
                    voiceAudioSource = gameObject.AddComponent<AudioSource>();
                }
            }
            voiceAudioSource.playOnAwake = false;
            voiceAudioSource.loop = false;
            voiceAudioSource.spatialBlend = 0f;

            if (backsoundManager == null)
            {
                backsoundManager = FindAnyObjectByType<BacksoundManager>();
            }

            if (clientPresenter == null) clientPresenter = FindAnyObjectByType<ClientAnimationPresenter>();
            if (mihaAssistant == null) mihaAssistant = FindAnyObjectByType<MihaAssistantController>();

            if (subtitleLabel == null)
            {
                xrOrigin = FindAnyObjectByType<XROrigin>();
                playerCamera = xrOrigin != null ? xrOrigin.Camera : Camera.main;
                subtitlePanel = new WorldTextPanel(
                    transform,
                    "Story Subtitles",
                    625f,
                    speechBubble: false,
                    maxHeight: 205f,
                    renderOnTop: true,
                    sortingOrder: 85);
            }
            SetSubtitleVisible(false);
        }

        private void LateUpdate()
        {
            if (subtitlePanel == null) return;
            subtitlePanel.SetRendering(!PauseMenu.IsOpen);
            Camera camera = playerCamera != null ? playerCamera : Camera.main;
            if (camera == null) return;

            Transform view = camera.transform;
            Vector3 defaultOffset = view.forward * DefaultSubtitleDistance - view.up * DefaultSubtitleDownOffset;
            float baseDist = defaultOffset.magnitude;
            Vector3 rayDir = baseDist > 0.001f ? defaultOffset / baseDist : view.forward;

            Vector2 sizePx = subtitlePanel.CurrentSizeDelta;
            float worldW = Mathf.Max(0.25f, sizePx.x * DefaultSubtitleScale);
            float worldH = Mathf.Max(0.08f, sizePx.y * DefaultSubtitleScale);
            float targetDist = FindSafeSubtitleDistance(view, rayDir, baseDist, worldW, worldH);
            smoothedSubtitleDistance = Mathf.Lerp(smoothedSubtitleDistance, targetDist, Time.unscaledDeltaTime * 16f);

            float ratio = smoothedSubtitleDistance / Mathf.Max(0.01f, baseDist);
            Vector3 safePos = view.position + rayDir * smoothedSubtitleDistance;
            subtitlePanel.Place(safePos, camera, DefaultSubtitleScale * ratio);
        }

        private float FindSafeSubtitleDistance(Transform view, Vector3 direction, float defaultDistance, float worldWidth, float worldHeight)
        {
            float distance = defaultDistance;
            float halfW = worldWidth * 0.52f;
            float halfH = worldHeight * 0.52f;

            Vector3[] cornerOffsets =
            {
                Vector3.zero,
                view.right * halfW + view.up * halfH,
                -view.right * halfW + view.up * halfH,
                view.right * halfW - view.up * halfH,
                -view.right * halfW - view.up * halfH
            };

            for (int c = 0; c < cornerOffsets.Length; c++)
            {
                Vector3 targetPoint = view.position + direction * defaultDistance + cornerOffsets[c];
                Vector3 toCorner = targetPoint - view.position;
                float rayLen = toCorner.magnitude;
                if (rayLen < 0.001f) continue;

                int count = Physics.RaycastNonAlloc(
                    view.position,
                    toCorner / rayLen,
                    subtitleSurfaceHits,
                    rayLen,
                    Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore);

                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = subtitleSurfaceHits[i];
                    if (xrOrigin != null && hit.transform.IsChildOf(xrOrigin.transform)) continue;
                    float depth = Vector3.Dot(hit.point - view.position, direction);
                    distance = Mathf.Min(distance, Mathf.Max(0.42f, depth - 0.10f));
                }
            }

            return distance;
        }

        public void SetVoiceVolume(float volume)
        {
            voiceVolume = Mathf.Clamp01(volume);
            if (voiceAudioSource != null) voiceAudioSource.volume = voiceVolume;
            if (activeVoiceSource != null) activeVoiceSource.volume = voiceVolume;
            if (clientPresenter == null) clientPresenter = FindAnyObjectByType<ClientAnimationPresenter>();
            if (clientPresenter != null && clientPresenter.VoiceAudioSource != null)
            {
                clientPresenter.VoiceAudioSource.volume = voiceVolume;
            }
            if (mihaAssistant == null) mihaAssistant = FindAnyObjectByType<MihaAssistantController>();
            if (mihaAssistant != null)
            {
                mihaAssistant.SetVoiceVolume(voiceVolume);
            }
        }

        /// <summary>Resolves the 3D spatial AudioSource belonging to <paramref name="speakerName"/> (or 2D fallback).</summary>
        public AudioSource ResolveSpeakerSource(string speakerName)
        {
            if (!string.IsNullOrWhiteSpace(speakerName))
            {
                string lower = speakerName.Trim().ToLowerInvariant();
                if (lower.Contains("klien") || lower.Contains("client") || lower.Contains("customer"))
                {
                    if (clientPresenter == null) clientPresenter = FindAnyObjectByType<ClientAnimationPresenter>();
                    if (clientPresenter != null && clientPresenter.VoiceAudioSource != null)
                    {
                        return clientPresenter.VoiceAudioSource;
                    }
                }
                else if (lower.Contains("miha"))
                {
                    if (mihaAssistant == null) mihaAssistant = FindAnyObjectByType<MihaAssistantController>();
                    if (mihaAssistant != null && mihaAssistant.VoiceAudioSource != null)
                    {
                        return mihaAssistant.VoiceAudioSource;
                    }
                }
            }

            return voiceAudioSource;
        }

        public void SetPrompt(string text)
        {
            prompt = text;
            if (!IsPlaying) ShowPrompt();
        }

        /// <summary>Plays a single dialogue line and invokes an optional callback when finished.</summary>
        public void PlayLine(DialogueLine line, Action onCompleted = null)
        {
            if (line == null)
            {
                onCompleted?.Invoke();
                return;
            }

            PlaySequence(new[] { line }, onCompleted);
        }

        /// <summary>Plays a sequence of dialogue lines one after another.</summary>
        public void PlaySequence(IReadOnlyList<DialogueLine> lines, Action onCompleted = null)
        {
            StopDialogue();

            if (lines == null || lines.Count == 0)
            {
                onCompleted?.Invoke();
                OnSequenceCompleted?.Invoke();
                return;
            }

            playbackCoroutine = StartCoroutine(PlaySequenceRoutine(lines, onCompleted));
        }

        /// <summary>Stops any active dialogue playback and hides subtitles.</summary>
        public void StopDialogue()
        {
            if (playbackCoroutine != null)
            {
                StopCoroutine(playbackCoroutine);
                playbackCoroutine = null;
            }

            if (activeVoiceSource != null && activeVoiceSource.isPlaying)
            {
                activeVoiceSource.Stop();
            }
            if (voiceAudioSource != null && voiceAudioSource != activeVoiceSource && voiceAudioSource.isPlaying)
            {
                voiceAudioSource.Stop();
            }
            activeVoiceSource = null;

            IsPlaying = false;
            ShowPrompt();
            if (backsoundManager != null) backsoundManager.SetDucking(false);
        }

        private IEnumerator PlaySequenceRoutine(IReadOnlyList<DialogueLine> lines, Action onCompleted)
        {
            IsPlaying = true;
            if (backsoundManager != null) backsoundManager.SetDucking(true);

            for (int i = 0; i < lines.Count; i++)
            {
                DialogueLine line = lines[i];
                if (line == null) continue;

                ShowSubtitle(line);
                OnLineStarted?.Invoke(line);

                float waitDuration = Mathf.Max(0.5f, line.fallbackReadDuration);
                if (line.voiceClip != null)
                {
                    if (activeVoiceSource != null && activeVoiceSource.isPlaying)
                    {
                        activeVoiceSource.Stop();
                    }
                    AudioSource speakerSource = ResolveSpeakerSource(line.speakerName);
                    if (speakerSource != null)
                    {
                        activeVoiceSource = speakerSource;
                        speakerSource.volume = voiceVolume;
                        speakerSource.clip = line.voiceClip;
                        speakerSource.Play();
                        waitDuration = line.voiceClip.length;
                    }
                }

                yield return new WaitForSeconds(waitDuration + Mathf.Max(0f, line.postDelaySeconds));
            }

            activeVoiceSource = null;

            IsPlaying = false;
            ShowPrompt();
            if (backsoundManager != null) backsoundManager.SetDucking(false);
            playbackCoroutine = null;

            onCompleted?.Invoke();
            OnSequenceCompleted?.Invoke();
        }

        private void ShowSubtitle(DialogueLine line)
        {
            SetSubtitleVisible(true);
            ShowText(line.speakerName, line.subtitleText);
        }

        private void ShowPrompt()
        {
            SetSubtitleVisible(!string.IsNullOrWhiteSpace(prompt));
            ShowText(null, prompt);
        }

        private void ShowText(string speaker, string subtitle)
        {
            if (speakerLabel != null) speakerLabel.text = speaker;
            if (subtitleLabel != null) subtitleLabel.text = subtitle;
            subtitlePanel?.Show(string.IsNullOrWhiteSpace(speaker) ? subtitle : $"<b>{speaker}</b>\n{subtitle}");
        }

        private void SetSubtitleVisible(bool visible)
        {
            if (subtitleRoot != null) subtitleRoot.SetActive(visible);
            if (!visible) subtitlePanel?.Show(null);
        }
    }
}
