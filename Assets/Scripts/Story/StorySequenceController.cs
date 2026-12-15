using System;
using System.Collections;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRFixIt.Audio;
using XRFixIt.Gameplay;
using XRFixIt.XR;

namespace XRFixIt.Story
{
    /// <summary>High-level story phases matching STORYBOARD.md (Opsi B).</summary>
    public enum StoryPhase
    {
        WakeUp,
        WaitingForDoor,
        ClientComplaint,
        WaitingAtDesk,
        Working,
        Completed
    }

    /// <summary>
    /// Orchestrates the XR FixIt story flow:
    /// WakeUp (Miha + BGM 1) -> Door Knock -> Client Greeting & Mission Complaint ->
    /// Player Seated at Desk (Miha ready line + Crossfade to BGM 2) -> Mission Completed.
    /// </summary>
    [DisallowMultipleComponent]
    public class StorySequenceController : MonoBehaviour
    {
        [Header("Core References")]
        [SerializeField] private MissionManager missionManager;
        [SerializeField] private ChairSeatController chairSeatController;
        [SerializeField] private DialogueManager dialogueManager;
        [SerializeField] private BacksoundManager backsoundManager;
        [SerializeField] private XRSimpleInteractable doorInteractable;

        [Header("Door Knock SFX")]
        [SerializeField] private AudioSource doorKnockSource;
        [SerializeField] private AudioClip doorKnockClip;
        [SerializeField] private float doorKnockInterval = 3.5f;
        [SerializeField] private float doorReminderDelay = 12f;
        [Tooltip("Auto-advance to Client arrival after this many seconds if no door trigger is wired yet (0 = wait forever until NotifyDoorOpened).")]
        [SerializeField] private float doorAutoOpenTimeout = 8f;

        [Header("Testing / Flow Options")]
        [SerializeField] private bool playStoryOnStart = true;
        [SerializeField] private bool requireDoorInteraction = true;
        [Tooltip("Desktop shortcut key to simulate opening the door when testing without a door trigger.")]
        [SerializeField] private Key debugOpenDoorKey = Key.K;

        [Header("Act 1 & 3 — Miha Voice Lines")]
        [SerializeField] private DialogueLine mihaWakeUpLine = new DialogueLine
        {
            speakerName = "Miha",
            subtitleText = "Halo selamat siang.. gimana tidurmu hari ini? Nyenyak?? Ayo bangun, masih ada kerjaan dan laptop klien yang harus dikerjain..",
            fallbackReadDuration = 6.5f
        };

        [SerializeField] private DialogueLine mihaDoorReminderLine = new DialogueLine
        {
            speakerName = "Miha",
            subtitleText = "Eh, kayaknya ada yang ngetok pintu tuh. Coba dicek dulu, mungkin kliennya udah datang.",
            fallbackReadDuration = 4.5f
        };

        [SerializeField] private DialogueLine mihaReadyToStartLine = new DialogueLine
        {
            speakerName = "Miha",
            subtitleText = "Sudah siap.. kita mulai!",
            fallbackReadDuration = 2.5f
        };

        [SerializeField] private DialogueLine mihaMissionDoneLine = new DialogueLine
        {
            speakerName = "Miha",
            subtitleText = "Mantap! Laptopnya udah beres dan aman. Kerja bagus!",
            fallbackReadDuration = 3.5f
        };

        [Header("Act 2 & 4 — Client NPC Voice Lines")]
        [SerializeField] private DialogueLine clientGreetingLine = new DialogueLine
        {
            speakerName = "Klien",
            subtitleText = "Permisi, Kak! Maaf mengganggu istirahatnya, saya mau minta tolong servis laptop nih.",
            fallbackReadDuration = 4.5f
        };

        [SerializeField] private DialogueLine clientBatteryComplaintLine = new DialogueLine
        {
            speakerName = "Klien",
            subtitleText = "Jadi gini, laptop saya baterainya udah drop parah. Baru dicabut dari charger sebentar aja langsung mati. Tolong diganti baterainya ya, Kak.",
            fallbackReadDuration = 6.5f
        };

        [SerializeField] private DialogueLine clientRamComplaintLine = new DialogueLine
        {
            speakerName = "Klien",
            subtitleText = "Jadi gini, laptop saya belakangan lemot banget buat buka banyak aplikasi sekaligus. Tolong ditambahin RAM-nya ya, Kak, biar nggak nge-lag lagi.",
            fallbackReadDuration = 6.5f
        };

        [SerializeField] private DialogueLine clientPasteComplaintLine = new DialogueLine
        {
            speakerName = "Klien",
            subtitleText = "Jadi gini, laptop saya gampang banget panas, kipasnya sampai kenceng banget terus tiba-tiba nge-lag. Kayaknya perlu di-repasta deh CPU-nya, tolong dicek ya, Kak.",
            fallbackReadDuration = 7.0f
        };

        [SerializeField] private DialogueLine clientThanksLine = new DialogueLine
        {
            speakerName = "Klien",
            subtitleText = "Wah, makasih banyak ya, Kak! Laptopnya sekarang udah normal lagi. Sangat membantu!",
            fallbackReadDuration = 4.5f
        };

        private Coroutine doorKnockCoroutine;
        private bool doorOpened;
        private bool deskReadyTriggered;
        private Camera playerCamera;
        private AudioClip previewDoorKnock;

        /// <summary>Current story phase.</summary>
        public StoryPhase CurrentPhase { get; private set; } = StoryPhase.WakeUp;

        public bool CanUseWorkbench =>
            !isActiveAndEnabled ||
            ((CurrentPhase == StoryPhase.Working || CurrentPhase == StoryPhase.Completed) &&
             (dialogueManager == null || !dialogueManager.IsPlaying));

        /// <summary>Raised whenever the story transitions to a new phase.</summary>
        public event Action<StoryPhase> OnPhaseChanged;

        private void Awake()
        {
            if (missionManager == null) missionManager = FindFirstObjectByType<MissionManager>();
            if (chairSeatController == null) chairSeatController = FindFirstObjectByType<ChairSeatController>();
            if (dialogueManager == null) dialogueManager = FindFirstObjectByType<DialogueManager>();
            if (backsoundManager == null) backsoundManager = FindFirstObjectByType<BacksoundManager>();
            playerCamera = FindFirstObjectByType<XROrigin>()?.Camera;

            if (doorKnockSource == null)
            {
                doorKnockSource = gameObject.AddComponent<AudioSource>();
                doorKnockSource.playOnAwake = false;
                doorKnockSource.loop = false;
                doorKnockSource.spatialBlend = 0f;
            }
        }

        private void OnEnable()
        {
            if (missionManager != null)
            {
                missionManager.OnMissionCompleted += HandleMissionCompleted;
            }
            if (doorInteractable != null) doorInteractable.selectEntered.AddListener(OnDoorSelected);
        }

        private void OnDisable()
        {
            if (missionManager != null)
            {
                missionManager.OnMissionCompleted -= HandleMissionCompleted;
            }
            if (doorInteractable != null) doorInteractable.selectEntered.RemoveListener(OnDoorSelected);
            StopDoorKnocking();
        }

        private void OnDestroy()
        {
            if (previewDoorKnock != null) Destroy(previewDoorKnock);
        }

        private void Start()
        {
            if (playStoryOnStart)
            {
                BeginStory();
            }
        }

        private void Update()
        {
            if (PauseMenu.IsOpen) return;

            if (CurrentPhase == StoryPhase.WaitingForDoor && !doorOpened && IsDesktopDoorSelected())
            {
                NotifyDoorOpened();
            }

            if (CurrentPhase == StoryPhase.WaitingAtDesk && !deskReadyTriggered &&
                chairSeatController != null && chairSeatController.State == SeatState.Seated)
            {
                NotifyPlayerAtDesk();
            }
        }

        /// <summary>Starts the story sequence from Act 1 (WakeUp).</summary>
        public void BeginStory()
        {
            StopDoorKnocking();
            doorOpened = false;
            deskReadyTriggered = false;
            dialogueManager?.SetPrompt(null);
            SetPhase(StoryPhase.WakeUp);

            if (backsoundManager != null) backsoundManager.PlayWakeUpBgm(instant: true);

            if (dialogueManager != null)
            {
                dialogueManager.PlayLine(mihaWakeUpLine, EnterDoorWaitPhase);
            }
            else
            {
                EnterDoorWaitPhase();
            }
        }

        /// <summary>Called by the door interactable/trigger when the player opens or answers the door.</summary>
        public void NotifyDoorOpened()
        {
            if (PauseMenu.IsOpen || doorOpened || CurrentPhase != StoryPhase.WaitingForDoor) return;
            doorOpened = true;
            StopDoorKnocking();
            dialogueManager?.SetPrompt(null);
            StartClientComplaintPhase();
        }

        private void OnDoorSelected(SelectEnterEventArgs _) => NotifyDoorOpened();

        private bool IsDesktopDoorSelected()
        {
            if (DesktopFallbackLocomotion.IsXRDisplayActive()) return false;
            if (debugOpenDoorKey != Key.None && Keyboard.current != null &&
                Keyboard.current[debugOpenDoorKey].wasPressedThisFrame)
                return true;

            if (doorInteractable == null || Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame)
                return false;
            Camera camera = playerCamera != null ? playerCamera : Camera.main;
            if (camera == null) return false;

            Ray ray = camera.ScreenPointToRay(Mouse.current.position.ReadValue());
            return Physics.Raycast(ray, out RaycastHit hit, 4f) &&
                   hit.collider.GetComponentInParent<XRSimpleInteractable>() == doorInteractable;
        }

        private void StopDoorKnocking()
        {
            if (doorKnockCoroutine != null)
            {
                StopCoroutine(doorKnockCoroutine);
                doorKnockCoroutine = null;
            }
            if (doorKnockSource != null && doorKnockSource.isPlaying)
            {
                doorKnockSource.Stop();
            }
        }

        /// <summary>Called when the player sits at the repair desk (automatically via ChairSeatController or manually via trigger).</summary>
        public void NotifyPlayerAtDesk()
        {
            if (PauseMenu.IsOpen || deskReadyTriggered || CurrentPhase != StoryPhase.WaitingAtDesk) return;
            deskReadyTriggered = true;

            dialogueManager?.SetPrompt(null);
            SetPhase(StoryPhase.Working);
            if (dialogueManager != null)
            {
                dialogueManager.PlayLine(mihaReadyToStartLine, () =>
                {
                    if (backsoundManager != null) backsoundManager.TransitionToWorkingBgm();
                });
            }
            else if (backsoundManager != null)
            {
                backsoundManager.TransitionToWorkingBgm();
            }
        }

        private void EnterDoorWaitPhase()
        {
            if (!requireDoorInteraction)
            {
                StartClientComplaintPhase();
                return;
            }

            SetPhase(StoryPhase.WaitingForDoor);
            string doorPrompt = "Ada yang mengetuk. Pilih pintu untuk merespons.";
            if (!DesktopFallbackLocomotion.IsXRDisplayActive() && debugOpenDoorKey != Key.None)
                doorPrompt = $"Ada yang mengetuk. Klik pintu atau tekan {debugOpenDoorKey} untuk merespons.";
            dialogueManager?.SetPrompt(doorPrompt);
            doorKnockCoroutine = StartCoroutine(DoorKnockRoutine());
        }

        private IEnumerator DoorKnockRoutine()
        {
            float elapsed = 0f;
            bool reminderPlayed = false;

            while (!doorOpened && CurrentPhase == StoryPhase.WaitingForDoor)
            {
                if (doorKnockSource != null)
                {
                    AudioClip clip = doorKnockClip != null ? doorKnockClip : GetPreviewDoorKnock();
                    doorKnockSource.PlayOneShot(clip);
                }

                float waitStep = Mathf.Max(1.5f, doorKnockInterval);
                yield return new WaitForSeconds(waitStep);
                elapsed += waitStep;

                if (doorInteractable == null && doorAutoOpenTimeout > 0f && elapsed >= doorAutoOpenTimeout)
                {
                    NotifyDoorOpened();
                    yield break;
                }

                if (!reminderPlayed && elapsed >= doorReminderDelay && dialogueManager != null && !dialogueManager.IsPlaying)
                {
                    reminderPlayed = true;
                    dialogueManager.PlayLine(mihaDoorReminderLine);
                }
            }
        }

        private AudioClip GetPreviewDoorKnock()
        {
            if (previewDoorKnock != null) return previewDoorKnock;

            // Three short taps keep the door cue usable before the recorded effect arrives.
            const int sampleRate = 16000;
            const int spacing = 3520;
            const int tapLength = 1920;
            var samples = new float[2 * spacing + tapLength];
            for (int tap = 0; tap < 3; tap++)
            {
                for (int i = 0; i < tapLength; i++)
                {
                    float time = i / (float)sampleRate;
                    float envelope = Mathf.Min(time * 650f, 1f) * Mathf.Exp(-time * 50f);
                    float tone = Mathf.Sin(2f * Mathf.PI * 154f * time)
                               + 0.45f * Mathf.Sin(2f * Mathf.PI * 289f * time);
                    samples[tap * spacing + i] = 0.38f * envelope * tone;
                }
            }

            previewDoorKnock = AudioClip.Create("Preview Door Knock", samples.Length, 1, sampleRate, false);
            previewDoorKnock.SetData(samples, 0);
            return previewDoorKnock;
        }

        private void StartClientComplaintPhase()
        {
            SetPhase(StoryPhase.ClientComplaint);

            RepairMissionType assignedType = RepairMissionType.ReplaceBattery;
            if (missionManager != null)
            {
                RepairMissionDefinition mission = missionManager.Status == MissionStatus.NotStarted
                    ? missionManager.StartRandomMission()
                    : missionManager.ActiveMission;

                if (mission != null) assignedType = mission.missionType;
            }

            List<DialogueLine> lines = new List<DialogueLine>(2)
            {
                clientGreetingLine,
                GetComplaintLineForMission(assignedType)
            };

            if (dialogueManager != null)
            {
                dialogueManager.PlaySequence(lines, EnterWaitingAtDeskPhase);
            }
            else
            {
                EnterWaitingAtDeskPhase();
            }
        }

        private void EnterWaitingAtDeskPhase()
        {
            SetPhase(StoryPhase.WaitingAtDesk);
            dialogueManager?.SetPrompt(DesktopFallbackLocomotion.IsXRDisplayActive()
                ? "Tekan X pada controller kiri untuk duduk di meja."
                : "Klik kursi atau tekan F untuk duduk di meja.");

            if (chairSeatController != null && chairSeatController.State == SeatState.Seated)
            {
                NotifyPlayerAtDesk();
            }
        }

        private void HandleMissionCompleted(RepairMissionDefinition completedMission)
        {
            if (CurrentPhase != StoryPhase.Working) return;
            SetPhase(StoryPhase.Completed);

            if (backsoundManager != null) backsoundManager.TransitionToWakeUpBgm();

            if (dialogueManager != null)
            {
                dialogueManager.PlaySequence(new[] { mihaMissionDoneLine, clientThanksLine });
            }
        }

        private DialogueLine GetComplaintLineForMission(RepairMissionType missionType)
        {
            switch (missionType)
            {
                case RepairMissionType.ReplaceBattery:
                    return clientBatteryComplaintLine;
                case RepairMissionType.AddRam:
                    return clientRamComplaintLine;
                case RepairMissionType.ReplaceThermalPaste:
                    return clientPasteComplaintLine;
                default:
                    return clientBatteryComplaintLine;
            }
        }

        private void SetPhase(StoryPhase nextPhase)
        {
            CurrentPhase = nextPhase;
            OnPhaseChanged?.Invoke(nextPhase);
        }
    }
}
