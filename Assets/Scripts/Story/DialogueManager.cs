using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using XRFixIt.Audio;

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

        [Header("Subtitle UI (Optional)")]
        [SerializeField] private GameObject subtitleRoot;
        [SerializeField] private TMP_Text speakerLabel;
        [SerializeField] private TMP_Text subtitleLabel;

        private Coroutine playbackCoroutine;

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
                backsoundManager = FindFirstObjectByType<BacksoundManager>();
            }

            SetSubtitleVisible(false);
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

            if (voiceAudioSource != null && voiceAudioSource.isPlaying)
            {
                voiceAudioSource.Stop();
            }

            IsPlaying = false;
            SetSubtitleVisible(false);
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
                    voiceAudioSource.clip = line.voiceClip;
                    voiceAudioSource.Play();
                    waitDuration = line.voiceClip.length;
                }

                yield return new WaitForSeconds(waitDuration + Mathf.Max(0f, line.postDelaySeconds));
            }

            IsPlaying = false;
            SetSubtitleVisible(false);
            if (backsoundManager != null) backsoundManager.SetDucking(false);
            playbackCoroutine = null;

            onCompleted?.Invoke();
            OnSequenceCompleted?.Invoke();
        }

        private void ShowSubtitle(DialogueLine line)
        {
            SetSubtitleVisible(true);
            if (speakerLabel != null) speakerLabel.text = line.speakerName;
            if (subtitleLabel != null) subtitleLabel.text = line.subtitleText;
        }

        private void SetSubtitleVisible(bool visible)
        {
            if (subtitleRoot != null) subtitleRoot.SetActive(visible);
        }
    }
}
