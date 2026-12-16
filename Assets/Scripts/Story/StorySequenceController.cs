using System;
using System.Collections;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Casters;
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
        [Tooltip("Desktop shortcut key to take the next mission after completing one.")]
        [SerializeField] private Key debugNextMissionKey = Key.N;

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

        [Header("VR Door Interaction")]
        [SerializeField] private float vrDoorRayDistance = 5f;
        [SerializeField] private float vrDoorTouchDistance = 0.35f;
        [SerializeField] private Color doorHoverEmissionColor = new Color(0.14f, 0.45f, 0.62f, 1f);
        [SerializeField] private float doorHapticAmplitude = 0.3f;
        [SerializeField] private float doorHapticDuration = 0.08f;

        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly List<UnityEngine.XR.InputDevice> XrControllerDevices = new List<UnityEngine.XR.InputDevice>();

        private Coroutine doorKnockCoroutine;
        private bool doorOpened;
        private bool deskReadyTriggered;
        private bool awaitingNextMissionChoice;
        private RepairMissionType? pendingBoardMissionType;
        private XROrigin xrOrigin;
        private Camera playerCamera;
        private LaptopDisassemblyManager disassemblyManager;
        private LaptopTopDownInspectController inspectController;
        private MissionBoardController missionBoard;
        private AudioClip previewDoorKnock;
        private Collider doorCollider;
        private Renderer[] doorHighlightRenderers;
        private MaterialPropertyBlock doorHighlightBlock;
        private NearFarInteractor[] nearFarInteractors;
        private bool wasLeftTriggerPressed;
        private bool wasRightTriggerPressed;
        private bool wasLeftGripPressed;
        private bool wasRightGripPressed;

        /// <summary>Current story phase.</summary>
        public StoryPhase CurrentPhase { get; private set; } = StoryPhase.WakeUp;

        /// <summary>True when the laptop on the desk and cabinet spare parts can be actively repaired.</summary>
        public bool CanUseWorkbench =>
            !isActiveAndEnabled ||
            (CurrentPhase == StoryPhase.Working &&
             (dialogueManager == null || !dialogueManager.IsPlaying));

        /// <summary>True when Miha assistant is available to talk or guide the player.</summary>
        public bool CanUseAssistant =>
            !isActiveAndEnabled ||
            ((CurrentPhase == StoryPhase.WaitingForDoor ||
              CurrentPhase == StoryPhase.WaitingAtDesk ||
              CurrentPhase == StoryPhase.Working ||
              CurrentPhase == StoryPhase.Completed) &&
             (dialogueManager == null || !dialogueManager.IsPlaying));

        /// <summary>True after a mission and its completion dialogue finish so the player can take the next mission from the board.</summary>
        public bool CanTakeNextMission =>
            CurrentPhase == StoryPhase.Completed &&
            awaitingNextMissionChoice &&
            (dialogueManager == null || !dialogueManager.IsPlaying);

        /// <summary>Always false now that post-mission choices are handled diegetically on the corkboard instead of a blocking modal.</summary>
        public bool IsMissionChoiceModalOpen => false;

        /// <summary>Active corkboard mission board controller.</summary>
        public MissionBoardController MissionBoard => missionBoard;

        /// <summary>Raised whenever the story transitions to a new phase.</summary>
        public event Action<StoryPhase> OnPhaseChanged;

        /// <summary>Raised when a new randomized mission note is pinned to the corkboard.</summary>
        public event Action<RepairMissionDefinition> OnBoardMissionOffered;

        private void Awake()
        {
            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();
            if (chairSeatController == null) chairSeatController = FindAnyObjectByType<ChairSeatController>();
            if (dialogueManager == null) dialogueManager = FindAnyObjectByType<DialogueManager>();
            if (backsoundManager == null) backsoundManager = FindAnyObjectByType<BacksoundManager>();
            disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            inspectController = FindAnyObjectByType<LaptopTopDownInspectController>();
            missionBoard = GetComponent<MissionBoardController>() ?? FindAnyObjectByType<MissionBoardController>();
            if (missionBoard == null)
            {
                missionBoard = gameObject.AddComponent<MissionBoardController>();
            }
            GetComponent<MissionCompletionPanel>()?.HideAll();
            xrOrigin = FindAnyObjectByType<XROrigin>();
            playerCamera = xrOrigin != null ? xrOrigin.Camera : Camera.main;
            doorHighlightBlock = new MaterialPropertyBlock();

            if (doorInteractable != null)
            {
                doorCollider = doorInteractable.GetComponentInChildren<Collider>();
                ResolveDoorHighlightRenderers();
            }

            if (doorKnockSource == null)
            {
                if (doorInteractable != null)
                {
                    GameObject knockEmitter = new GameObject("DoorKnockAudioEmitter");
                    Vector3 doorPos = doorCollider != null ? doorCollider.bounds.center : doorInteractable.transform.position;
                    knockEmitter.transform.SetPositionAndRotation(doorPos, doorInteractable.transform.rotation);
                    knockEmitter.transform.SetParent(doorInteractable.transform, true);
                    doorKnockSource = knockEmitter.AddComponent<AudioSource>();
                    doorKnockSource.spatialBlend = 1f;
                    doorKnockSource.rolloffMode = AudioRolloffMode.Logarithmic;
                    doorKnockSource.minDistance = 0.6f;
                    doorKnockSource.maxDistance = 10f;
                    doorKnockSource.dopplerLevel = 0f;
                    doorKnockSource.spread = 20f;
                }
                else
                {
                    doorKnockSource = gameObject.AddComponent<AudioSource>();
                    doorKnockSource.spatialBlend = 0f;
                }
                doorKnockSource.playOnAwake = false;
                doorKnockSource.loop = false;
            }
        }

        private void OnEnable()
        {
            if (missionManager != null)
            {
                missionManager.OnMissionCompleted += HandleMissionCompleted;
            }
            if (doorInteractable != null)
            {
                doorInteractable.selectEntered.AddListener(OnDoorSelected);
                doorInteractable.activated.AddListener(OnDoorActivated);
                doorInteractable.hoverEntered.AddListener(OnDoorHoverEntered);
                doorInteractable.hoverExited.AddListener(OnDoorHoverExited);
            }
        }

        private void OnDisable()
        {
            if (missionManager != null)
            {
                missionManager.OnMissionCompleted -= HandleMissionCompleted;
            }
            if (doorInteractable != null)
            {
                doorInteractable.selectEntered.RemoveListener(OnDoorSelected);
                doorInteractable.activated.RemoveListener(OnDoorActivated);
                doorInteractable.hoverEntered.RemoveListener(OnDoorHoverEntered);
                doorInteractable.hoverExited.RemoveListener(OnDoorHoverExited);
            }
            SetDoorHighlight(false);
            StopDoorKnocking();
            missionBoard?.HideOffer();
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

            bool leftTriggerRising = PollXrControllerButton(InputDeviceCharacteristics.Left, true, ref wasLeftTriggerPressed);
            bool rightTriggerRising = PollXrControllerButton(InputDeviceCharacteristics.Right, true, ref wasRightTriggerPressed);
            bool leftGripRising = PollXrControllerButton(InputDeviceCharacteristics.Left, false, ref wasLeftGripPressed);
            bool rightGripRising = PollXrControllerButton(InputDeviceCharacteristics.Right, false, ref wasRightGripPressed);

            if (CurrentPhase == StoryPhase.WaitingForDoor && !doorOpened)
            {
                if (IsDesktopDoorSelected() ||
                    TryCheckXrControllerDoorOpen(leftTriggerRising, rightTriggerRising, leftGripRising, rightGripRising))
                {
                    NotifyDoorOpened();
                }
            }

            if (CurrentPhase == StoryPhase.WaitingAtDesk && !deskReadyTriggered &&
                chairSeatController != null && chairSeatController.State == SeatState.Seated)
            {
                NotifyPlayerAtDesk();
            }

            if (CanTakeNextMission && !DesktopFallbackLocomotion.IsXRDisplayActive() &&
                debugNextMissionKey != Key.None && Keyboard.current != null &&
                Keyboard.current[debugNextMissionKey].wasPressedThisFrame)
            {
                RequestNextMission();
            }
        }

        /// <summary>Starts the story sequence from Act 1 (WakeUp).</summary>
        public void BeginStory()
        {
            StopDoorKnocking();
            doorOpened = false;
            deskReadyTriggered = false;
            awaitingNextMissionChoice = false;
            pendingBoardMissionType = null;
            missionBoard?.HideOffer();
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

        /// <summary>
        /// Starts a new client arrival and repair mission after the previous mission has been completed
        /// and the player takes the order note from the corkboard.
        /// </summary>
        public bool RequestNextMission()
        {
            if (PauseMenu.IsOpen || !CanTakeNextMission) return false;

            awaitingNextMissionChoice = false;
            missionBoard?.HideOffer();

            if (inspectController == null) inspectController = FindAnyObjectByType<LaptopTopDownInspectController>();
            if (inspectController != null && inspectController.IsActive)
            {
                inspectController.ExitInspect();
            }

            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            disassemblyManager?.ResetAllPartsToInstalled();
            missionManager?.ResetMission();

            StopDoorKnocking();
            doorOpened = false;
            deskReadyTriggered = false;
            dialogueManager?.SetPrompt(null);

            EnterDoorWaitPhase();
            return true;
        }

        /// <summary>Called by the door interactable/trigger when the player opens or answers the door.</summary>
        public void NotifyDoorOpened()
        {
            if (PauseMenu.IsOpen || doorOpened || CurrentPhase != StoryPhase.WaitingForDoor) return;
            doorOpened = true;
            SetDoorHighlight(false);
            StopDoorKnocking();
            dialogueManager?.SetPrompt(null);
            StartClientComplaintPhase();
        }

        private void OnDoorSelected(SelectEnterEventArgs args)
        {
            if (CurrentPhase != StoryPhase.WaitingForDoor || doorOpened || PauseMenu.IsOpen) return;
            SendDoorHaptic(args.interactorObject, doorHapticAmplitude, doorHapticDuration);
            NotifyDoorOpened();
        }

        private void OnDoorActivated(ActivateEventArgs args)
        {
            if (CurrentPhase != StoryPhase.WaitingForDoor || doorOpened || PauseMenu.IsOpen) return;
            SendDoorHaptic(args.interactorObject, doorHapticAmplitude, doorHapticDuration);
            NotifyDoorOpened();
        }

        private void OnDoorHoverEntered(HoverEnterEventArgs args)
        {
            if (CurrentPhase != StoryPhase.WaitingForDoor || doorOpened || PauseMenu.IsOpen) return;
            SetDoorHighlight(true);
            SendDoorHaptic(args.interactorObject, doorHapticAmplitude * 0.4f, 0.03f);
        }

        private void OnDoorHoverExited(HoverExitEventArgs _)
        {
            if (doorInteractable == null || !doorInteractable.isHovered)
            {
                SetDoorHighlight(false);
            }
        }

        private bool TryCheckXrControllerDoorOpen(
            bool leftTriggerRising,
            bool rightTriggerRising,
            bool leftGripRising,
            bool rightGripRising)
        {
            if (doorInteractable == null) return false;
            EnsureNearFarInteractors();

            // 1. Check any interactor actively hovering the door (supports Trigger/Activate/UI Press and Grip/Select).
            IReadOnlyList<IXRHoverInteractor> hovering = doorInteractable.interactorsHovering;
            for (int i = 0; i < hovering.Count; i++)
            {
                IXRHoverInteractor hoverInteractor = hovering[i];
                if (hoverInteractor == null) continue;

                bool pressed = false;
                if (hoverInteractor is NearFarInteractor nf)
                {
                    pressed = IsInteractorActionPressed(nf, leftTriggerRising, rightTriggerRising, leftGripRising, rightGripRising);
                }
                else if (hoverInteractor is XRBaseInputInteractor inputInteractor)
                {
                    pressed = inputInteractor.activateInput.ReadWasPerformedThisFrame() ||
                              inputInteractor.selectInput.ReadWasPerformedThisFrame() ||
                              IsHandActionRising(inputInteractor.handedness, leftTriggerRising, rightTriggerRising, leftGripRising, rightGripRising);
                }

                if (pressed)
                {
                    SendDoorHaptic(hoverInteractor, doorHapticAmplitude, doorHapticDuration);
                    return true;
                }
            }

            // 2. Fallback: direct controller raycast / near touch against the door collider when Trigger or Grip is pressed.
            if (nearFarInteractors == null) return false;
            for (int i = 0; i < nearFarInteractors.Length; i++)
            {
                NearFarInteractor nf = nearFarInteractors[i];
                if (nf == null || !nf.isActiveAndEnabled) continue;

                if (!IsInteractorActionPressed(nf, leftTriggerRising, rightTriggerRising, leftGripRising, rightGripRising))
                {
                    continue;
                }

                if (IsInteractorPointingAtOrTouchingDoor(nf))
                {
                    SendDoorHaptic(nf, doorHapticAmplitude, doorHapticDuration);
                    return true;
                }
            }

            return false;
        }

        private static bool IsInteractorActionPressed(
            NearFarInteractor nf,
            bool leftTriggerRising,
            bool rightTriggerRising,
            bool leftGripRising,
            bool rightGripRising)
        {
            if (nf.activateInput.ReadWasPerformedThisFrame() ||
                nf.uiPressInput.ReadWasPerformedThisFrame() ||
                nf.selectInput.ReadWasPerformedThisFrame())
            {
                return true;
            }

            return IsHandActionRising(nf.handedness, leftTriggerRising, rightTriggerRising, leftGripRising, rightGripRising);
        }

        private static bool IsHandActionRising(
            InteractorHandedness handedness,
            bool leftTriggerRising,
            bool rightTriggerRising,
            bool leftGripRising,
            bool rightGripRising)
        {
            if (handedness == InteractorHandedness.Left) return leftTriggerRising || leftGripRising;
            if (handedness == InteractorHandedness.Right) return rightTriggerRising || rightGripRising;
            return leftTriggerRising || rightTriggerRising || leftGripRising || rightGripRising;
        }

        private bool IsInteractorPointingAtOrTouchingDoor(NearFarInteractor nf)
        {
            if (doorInteractable == null) return false;
            if (doorCollider == null) doorCollider = doorInteractable.GetComponentInChildren<Collider>();
            if (doorCollider == null) return false;

            Transform originTransform = nf.transform;
            CurveInteractionCaster farCaster = nf.GetComponent<CurveInteractionCaster>();
            if (farCaster != null && farCaster.castOrigin != null)
            {
                originTransform = farCaster.castOrigin;
            }

            // Near touch / reach check (e.g. standing right in front of the door handle)
            Vector3 closest = doorCollider.ClosestPoint(originTransform.position);
            if ((closest - originTransform.position).sqrMagnitude <= vrDoorTouchDistance * vrDoorTouchDistance)
            {
                return true;
            }

            // Far raycast check from the controller pointer toward the door
            Ray ray = new Ray(originTransform.position, originTransform.forward);
            if (Physics.Raycast(ray, out RaycastHit hit, vrDoorRayDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == doorCollider ||
                    hit.collider.GetComponentInParent<XRSimpleInteractable>() == doorInteractable)
                {
                    return true;
                }
            }

            return false;
        }

        private void EnsureNearFarInteractors()
        {
            if (nearFarInteractors != null && nearFarInteractors.Length > 0) return;
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            if (xrOrigin != null)
            {
                nearFarInteractors = xrOrigin.GetComponentsInChildren<NearFarInteractor>(true);
            }
            else
            {
                nearFarInteractors = FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include);
            }
        }

        private static bool PollXrControllerButton(
            InputDeviceCharacteristics handMask,
            bool isTrigger,
            ref bool wasPressed)
        {
            XrControllerDevices.Clear();
            InputDevices.GetDevicesWithCharacteristics(InputDeviceCharacteristics.Controller | handMask, XrControllerDevices);

            bool pressed = false;
            for (int i = 0; i < XrControllerDevices.Count; i++)
            {
                UnityEngine.XR.InputDevice dev = XrControllerDevices[i];
                if (isTrigger)
                {
                    if ((dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool btn) && btn) ||
                        (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float val) && val > 0.5f))
                    {
                        pressed = true;
                        break;
                    }
                }
                else
                {
                    if ((dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.gripButton, out bool btn) && btn) ||
                        (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float val) && val > 0.5f))
                    {
                        pressed = true;
                        break;
                    }
                }
            }

            bool risingEdge = pressed && !wasPressed;
            wasPressed = pressed;
            return risingEdge;
        }

        private void ResolveDoorHighlightRenderers()
        {
            if (doorInteractable == null) return;
            Renderer[] ownRenderers = doorInteractable.GetComponentsInChildren<Renderer>(true);
            if (ownRenderers.Length > 0)
            {
                doorHighlightRenderers = ownRenderers;
                return;
            }

            Vector3 doorCenter = doorCollider != null ? doorCollider.bounds.center : doorInteractable.transform.position;
            Renderer[] allRenderers = FindObjectsByType<Renderer>(FindObjectsInactive.Exclude);
            var matched = new List<Renderer>(4);
            for (int i = 0; i < allRenderers.Length; i++)
            {
                Renderer r = allRenderers[i];
                if (r == null) continue;
                string lower = r.name.ToLowerInvariant();
                if (!lower.Contains("daun_pintu") && !lower.Contains("gagang_pintu")) continue;
                if ((r.bounds.center - doorCenter).sqrMagnitude <= 1.0f)
                {
                    matched.Add(r);
                }
            }
            doorHighlightRenderers = matched.ToArray();
        }

        private void SetDoorHighlight(bool highlighted)
        {
            if (doorHighlightRenderers == null || doorHighlightRenderers.Length == 0 || doorHighlightBlock == null) return;
            Color emission = highlighted ? doorHoverEmissionColor : Color.black;
            for (int i = 0; i < doorHighlightRenderers.Length; i++)
            {
                Renderer r = doorHighlightRenderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(doorHighlightBlock);
                doorHighlightBlock.SetColor(EmissionColorId, emission);
                r.SetPropertyBlock(doorHighlightBlock);
            }
        }

        private static void SendDoorHaptic(IXRInteractor interactor, float amplitude, float duration)
        {
            if (interactor is XRBaseInputInteractor inputInteractor)
            {
                inputInteractor.SendHapticImpulse(amplitude, duration);
            }
        }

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
            if (doorInteractable != null && doorInteractable.isHovered)
            {
                SetDoorHighlight(true);
            }
            string doorPrompt = "Ada yang mengetuk. Arahkan controller ke pintu lalu tekan Trigger/Grip untuk membuka.";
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
                RepairMissionDefinition mission;
                if (missionManager.Status == MissionStatus.InProgress)
                {
                    mission = missionManager.ActiveMission;
                }
                else if (pendingBoardMissionType.HasValue)
                {
                    mission = missionManager.StartMission(pendingBoardMissionType.Value);
                    pendingBoardMissionType = null;
                }
                else
                {
                    mission = missionManager.StartRandomMission();
                }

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

            if (inspectController == null) inspectController = FindAnyObjectByType<LaptopTopDownInspectController>();
            if (inspectController != null && inspectController.IsActive)
            {
                inspectController.ExitInspect();
            }

            awaitingNextMissionChoice = false;
            pendingBoardMissionType = null;
            missionBoard?.HideOffer();
            SetPhase(StoryPhase.Completed);

            if (backsoundManager != null) backsoundManager.TransitionToWakeUpBgm();

            if (dialogueManager != null)
            {
                dialogueManager.PlaySequence(
                    new[] { mihaMissionDoneLine, clientThanksLine },
                    () => EnterNextMissionChoiceState(completedMission));
            }
            else
            {
                EnterNextMissionChoiceState(completedMission);
            }
        }

        private void EnterNextMissionChoiceState(RepairMissionDefinition completedMission)
        {
            if (CurrentPhase != StoryPhase.Completed) return;
            awaitingNextMissionChoice = true;
            dialogueManager?.SetPrompt(null);

            if (missionBoard == null)
            {
                missionBoard = GetComponent<MissionBoardController>() ?? FindAnyObjectByType<MissionBoardController>();
                if (missionBoard == null)
                {
                    missionBoard = gameObject.AddComponent<MissionBoardController>();
                }
            }

            if (missionManager != null)
            {
                RepairMissionType nextType = missionManager.PickNextRandomMissionType();
                pendingBoardMissionType = nextType;
                RepairMissionDefinition nextDef = missionManager.GetMissionDefinition(nextType);
                missionBoard.ShowMissionOffer(nextDef, missionManager, () => RequestNextMission());
                OnBoardMissionOffered?.Invoke(nextDef);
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
