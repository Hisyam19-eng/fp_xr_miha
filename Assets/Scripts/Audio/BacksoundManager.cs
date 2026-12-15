using System.Collections;
using UnityEngine;

namespace XRFixIt.Audio
{
    /// <summary>
    /// Manages the two looping background music tracks (Wake-Up/Chill and Working/Repair)
    /// with smooth crossfading and automatic volume ducking during voice dialogue.
    /// </summary>
    [DisallowMultipleComponent]
    public class BacksoundManager : MonoBehaviour
    {
        [Header("BGM Clips")]
        [Tooltip("BGM 1: Santai / bangun tidur sebelum mulai memperbaiki laptop.")]
        [SerializeField] private AudioClip wakeUpBgm;

        [Tooltip("BGM 2: Fokus / saat sedang mengerjakan perbaikan laptop.")]
        [SerializeField] private AudioClip workingBgm;

        [Header("Volume & Transitions")]
        [Range(0f, 1f)]
        [SerializeField] private float bgmVolume = 0.35f;

        [Range(0.1f, 1f)]
        [SerializeField] private float duckMultiplier = 0.45f;

        [SerializeField] private float crossfadeDuration = 1.5f;
        [SerializeField] private float duckFadeDuration = 0.25f;
        [SerializeField] private bool playWakeUpOnStart = true;

        private AudioSource sourceA;
        private AudioSource sourceB;
        private AudioSource activeSource;
        private Coroutine transitionCoroutine;
        private Coroutine duckCoroutine;
        private float currentDuckScale = 1f;
        private float activeWeightA = 0f;
        private float activeWeightB = 0f;

        public float MusicVolume => bgmVolume;

        public void SetMusicVolume(float volume)
        {
            bgmVolume = Mathf.Clamp01(volume);
            ApplyVolumes();
        }

        private void Awake()
        {
            sourceA = CreateLoopingSource("BGM_Source_A");
            sourceB = CreateLoopingSource("BGM_Source_B");
            activeSource = sourceA;
        }

        private void Start()
        {
            if (playWakeUpOnStart && wakeUpBgm != null)
            {
                PlayWakeUpBgm(instant: true);
            }
        }

        /// <summary>Starts or crossfades to BGM 1 (Wake-Up / Chill).</summary>
        public void PlayWakeUpBgm(bool instant = false)
        {
            CrossfadeToClip(wakeUpBgm, instant ? 0f : crossfadeDuration);
        }

        /// <summary>Crossfades to BGM 2 (Working / Repair focus).</summary>
        public void TransitionToWorkingBgm(bool instant = false)
        {
            CrossfadeToClip(workingBgm, instant ? 0f : crossfadeDuration);
        }

        /// <summary>Crossfades back to BGM 1 (Wake-Up / Chill).</summary>
        public void TransitionToWakeUpBgm(bool instant = false)
        {
            CrossfadeToClip(wakeUpBgm, instant ? 0f : crossfadeDuration);
        }

        /// <summary>Fades out all background music.</summary>
        public void StopAllBgm(float fadeDuration = 1f)
        {
            CrossfadeToClip(null, fadeDuration);
        }

        /// <summary>Lowers BGM volume temporarily while voice dialogue is playing.</summary>
        public void SetDucking(bool ducked)
        {
            float targetScale = ducked ? duckMultiplier : 1f;
            if (Mathf.Approximately(currentDuckScale, targetScale)) return;

            if (duckCoroutine != null) StopCoroutine(duckCoroutine);
            duckCoroutine = StartCoroutine(AnimateDucking(targetScale));
        }

        private AudioSource CreateLoopingSource(string childName)
        {
            GameObject child = new GameObject(childName);
            child.transform.SetParent(transform, false);
            AudioSource source = child.AddComponent<AudioSource>();
            source.loop = true;
            source.playOnAwake = false;
            source.ignoreListenerPause = true;
            source.spatialBlend = 0f;
            source.volume = 0f;
            return source;
        }

        private void CrossfadeToClip(AudioClip targetClip, float duration)
        {
            if (activeSource != null && activeSource.clip == targetClip && activeSource.isPlaying)
            {
                return;
            }

            if (transitionCoroutine != null) StopCoroutine(transitionCoroutine);
            transitionCoroutine = StartCoroutine(AnimateCrossfade(targetClip, duration));
        }

        private IEnumerator AnimateCrossfade(AudioClip targetClip, float duration)
        {
            AudioSource outgoing = activeSource;
            AudioSource incoming = outgoing == sourceA ? sourceB : sourceA;

            if (targetClip != null)
            {
                incoming.clip = targetClip;
                incoming.volume = 0f;
                incoming.Play();
            }

            bool incomingIsA = incoming == sourceA;
            float startWeightIncoming = incomingIsA ? activeWeightA : activeWeightB;
            float startWeightOutgoing = incomingIsA ? activeWeightB : activeWeightA;

            if (duration <= 0.01f)
            {
                SetWeights(incomingIsA, targetClip != null ? 1f : 0f, 0f);
                if (outgoing != null && outgoing.isPlaying) outgoing.Stop();
                activeSource = incoming;
                yield break;
            }

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float nextIncoming = targetClip != null ? Mathf.Lerp(startWeightIncoming, 1f, t) : 0f;
                float nextOutgoing = Mathf.Lerp(startWeightOutgoing, 0f, t);
                SetWeights(incomingIsA, nextIncoming, nextOutgoing);
                yield return null;
            }

            SetWeights(incomingIsA, targetClip != null ? 1f : 0f, 0f);
            if (outgoing != null && outgoing.isPlaying) outgoing.Stop();
            activeSource = incoming;
        }

        private IEnumerator AnimateDucking(float targetScale)
        {
            float startScale = currentDuckScale;
            float elapsed = 0f;

            while (elapsed < duckFadeDuration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / Mathf.Max(0.01f, duckFadeDuration));
                currentDuckScale = Mathf.Lerp(startScale, targetScale, t);
                ApplyVolumes();
                yield return null;
            }

            currentDuckScale = targetScale;
            ApplyVolumes();
        }

        private void SetWeights(bool incomingIsA, float incomingWeight, float outgoingWeight)
        {
            if (incomingIsA)
            {
                activeWeightA = incomingWeight;
                activeWeightB = outgoingWeight;
            }
            else
            {
                activeWeightB = incomingWeight;
                activeWeightA = outgoingWeight;
            }
            ApplyVolumes();
        }

        private void ApplyVolumes()
        {
            float master = bgmVolume * currentDuckScale;
            if (sourceA != null) sourceA.volume = activeWeightA * master;
            if (sourceB != null) sourceB.volume = activeWeightB * master;
        }
    }
}
