using System;
using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using XRFixIt.Gameplay;
using XRFixIt.Story;

namespace XRFixIt.XR
{
    /// <summary>
    /// Coordinates laptop disassembly and reassembly directly on the desk: enforces prerequisite
    /// dependencies, manages the side tray layout, supports physical VR screwdriver touch +
    /// XR/desktop clicks, and updates the disassembly HUD.
    /// </summary>
    [DisallowMultipleComponent]
    public class LaptopDisassemblyManager : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private MissionManager missionManager;
        [SerializeField] private LaptopTopDownInspectController inspectController;
        [SerializeField] private ScrewdriverTool screwdriver;
        [SerializeField] private Transform removedPartsTray;
        [SerializeField] private ScrewTrayDish screwTrayDish;
        [SerializeField] private TMP_Text statusLabel;
        [SerializeField] private LaptopDisassemblyPart[] parts;

        [Header("Screwdriver Aim & Detection")]
        [SerializeField] private float screwTouchRadius = 0.032f;
        [SerializeField] private float screwAimMaxDistance = 0.65f;
        [SerializeField] private float screwAimRayRadius = 0.018f;
        [SerializeField] private float holeAimRayRadius = 0.032f;
        [SerializeField] private float holeSeatRadius = 0.055f;
        [SerializeField] private float screwTouchCooldown = 0.25f;

        [Header("Tray Grid Layout")]
        [SerializeField] private int trayColumns = 3;
        [SerializeField] private float traySpacingX = 0.095f;
        [SerializeField] private float traySpacingZ = 0.085f;
        [SerializeField] private float hapticAmplitude = 0.30f;
        [SerializeField] private float hapticDuration = 0.06f;

        private readonly List<LaptopDisassemblyPart> traySlots = new List<LaptopDisassemblyPart>();
        private float lastScrewTouchTime = -10f;
        private float screwAttachTime = -10f;
        private bool desktopClickStartedOnPart;
        private float desktopDragDistance;
        private string lastFeedbackMessage = "Arahkan obeng ke sekrup lalu klik Trigger";
        private bool showInteractionFeedback;
        private WorldTextPanel missionPanel;
        private Camera playerCamera;
        private Vector3 missionPanelOffset;
        private bool missionPanelPlaced;
        private StorySequenceController story;
        private bool workbenchAvailable;
        private LaptopDisassemblyPart hoveredToolScrew;
        private LaptopDisassemblyPart activeHeldManualPart;
        private bool wasAimingAtHole;

        private LineRenderer holeIndicatorRing;
        private Material holeIndicatorMaterial;
        private GameObject holeIndicatorDot;
        private Material holeDotMaterial;

        /// <summary>Read-only list of all tracked disassembly parts on this laptop.</summary>
        public IReadOnlyList<LaptopDisassemblyPart> Parts => parts;

        /// <summary>Screw currently held on the screwdriver tip, if any.</summary>
        public LaptopDisassemblyPart CarriedScrew => screwdriver != null ? screwdriver.AttachedScrew : null;

        /// <summary>Non-screw component currently held manually in the player's hand, if any.</summary>
        public LaptopDisassemblyPart HeldManualPart => activeHeldManualPart;

        /// <summary>Raised after a part finishes moving to the removed-parts tray.</summary>
        public event Action<LaptopDisassemblyPart> OnPartRemoved;

        /// <summary>Raised after a part finishes reinstalling onto the laptop.</summary>
        public event Action<LaptopDisassemblyPart> OnPartInstalled;

        /// <summary>Raised when a screw is picked up onto the screwdriver tip, installed, or returned to the tray.</summary>
        public event Action<LaptopDisassemblyPart> OnCarriedScrewChanged;

        /// <summary>Raised when a non-screw component is grabbed or released manually.</summary>
        public event Action<LaptopDisassemblyPart> OnHeldPartChanged;

        private void Awake()
        {
            story = FindFirstObjectByType<StorySequenceController>();
            if (missionManager == null) missionManager = GetComponent<MissionManager>();
            if (inspectController == null) inspectController = GetComponent<LaptopTopDownInspectController>();
            if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
            if (parts == null || parts.Length == 0)
            {
                parts = GetComponentsInChildren<LaptopDisassemblyPart>(true);
            }
        }

        private void Start()
        {
            EnsureScrewTrayDish();
            if (statusLabel != null)
            {
                playerCamera = FindAnyObjectByType<XROrigin>()?.Camera;
                missionPanel = new WorldTextPanel(transform, "Mission HUD", 480f, false, 225f);
                statusLabel.enabled = false;
            }
            workbenchAvailable = CanUseWorkbench;
            SetPartsInteractive(workbenchAvailable);
            RefreshHud();
        }

        private void OnEnable()
        {
            SubscribePartEvents(true);
            SubscribeMissionEvents(true);
            if (inspectController != null) inspectController.OnInspectStateChanged += HandleInspectStateChanged;
        }

        private void OnDisable()
        {
            ClearScrewdriverFeedbackVisuals();
            SubscribePartEvents(false);
            SubscribeMissionEvents(false);
            if (inspectController != null) inspectController.OnInspectStateChanged -= HandleInspectStateChanged;
        }

        private void OnDestroy()
        {
            if (holeIndicatorRing != null) Destroy(holeIndicatorRing.gameObject);
            if (holeIndicatorDot != null) Destroy(holeIndicatorDot);
            if (holeIndicatorMaterial != null) Destroy(holeIndicatorMaterial);
            if (holeDotMaterial != null) Destroy(holeDotMaterial);
        }

        private void Update()
        {
            if (workbenchAvailable != CanUseWorkbench)
            {
                workbenchAvailable = CanUseWorkbench;
                SetPartsInteractive(workbenchAvailable);
                desktopClickStartedOnPart = false;
                if (!workbenchAvailable)
                {
                    ClearScrewdriverFeedbackVisuals();
                }
                RefreshHud();
            }
            if (!workbenchAvailable) return;

            UpdateScrewdriverTargetingAndAction();

            if (!DesktopFallbackLocomotion.IsXRDisplayActive())
            {
                HandleDesktopPartClick();
            }
        }

        private bool CanUseWorkbench => !PauseMenu.IsOpen && (story == null || story.CanUseWorkbench);

        private void LateUpdate()
        {
            if (missionPanel == null || !workbenchAvailable) return;
            Camera camera = playerCamera != null ? playerCamera : Camera.main;

            Vector3 deskForward = inspectController != null && inspectController.InspectForward.sqrMagnitude > 0.001f
                ? inspectController.InspectForward
                : Vector3.ProjectOnPlane(-transform.forward, Vector3.up).normalized;
            if (deskForward.sqrMagnitude < 0.001f) deskForward = Vector3.left;
            Vector3 deskLeft = Vector3.Cross(deskForward, Vector3.up).normalized;

            if (inspectController != null && inspectController.IsInspecting)
            {
                Vector3 topDownHudPos = inspectController.FocusWorldPosition
                    + deskForward * 0.20f
                    + deskLeft * 0.05f
                    + Vector3.up * 0.02f;
                missionPanel.Place(topDownHudPos, camera, 0.00028f, deskForward);
                return;
            }

            // Place in the open upper-left space behind the desk, well clear of the laptop, tray, and tools.
            Vector3 wallHudPos = transform.position
                + deskForward * 0.24f
                + deskLeft * 0.56f
                + Vector3.up * 0.36f;
            missionPanel.Place(wallHudPos, camera, 0.00048f);
        }

        // ---------------------------------------------------------------- public validation & actions

        /// <summary>True when <paramref name="part"/> has no blocking upper parts and meets VR screwdriver rules.</summary>
        public bool CanRemove(LaptopDisassemblyPart part, out string reason)
        {
            reason = null;
            if (part == null || !part.IsInstalled) return false;

            LaptopDisassemblyPart[] prereqs = part.RemovePrerequisites;
            if (prereqs != null)
            {
                for (int i = 0; i < prereqs.Length; i++)
                {
                    LaptopDisassemblyPart req = prereqs[i];
                    if (req != null && !req.IsRemoved)
                    {
                        reason = $"Lepas {req.DisplayName} dulu";
                        return false;
                    }
                }
            }

            if (part.RequiresScrewdriver && DesktopFallbackLocomotion.IsXRDisplayActive())
            {
                if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
                if (screwdriver == null || !screwdriver.IsHeld)
                {
                    reason = "Pegang obeng dulu untuk melepas sekrup";
                    return false;
                }
            }

            return true;
        }

        /// <summary>Convenience overload when caller only needs the boolean check.</summary>
        public bool CanRemove(LaptopDisassemblyPart part) => CanRemove(part, out _);

        /// <summary>True when all underlayers beneath <paramref name="part"/> are installed and nothing covers it.</summary>
        public bool CanInstall(LaptopDisassemblyPart part, out string reason, bool checkTool = true)
        {
            reason = null;
            if (part == null || (!part.IsRemoved && !part.IsAttachedToTool && !part.IsHeldByHand)) return false;

            // Upper parts listed as remove prerequisites must stay removed while seating this inner part.
            LaptopDisassemblyPart[] prereqs = part.RemovePrerequisites;
            if (prereqs != null)
            {
                for (int i = 0; i < prereqs.Length; i++)
                {
                    LaptopDisassemblyPart req = prereqs[i];
                    if (req != null && !req.IsRemoved)
                    {
                        reason = $"Lepas {req.DisplayName} dulu";
                        return false;
                    }
                }
            }

            // Inner parts that depended on this part must be installed before this part goes back over them.
            if (parts != null)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    LaptopDisassemblyPart candidate = parts[i];
                    if (candidate == null || candidate == part || candidate.IsInstalled) continue;
                    LaptopDisassemblyPart[] candidateReqs = candidate.RemovePrerequisites;
                    if (candidateReqs == null) continue;

                    for (int j = 0; j < candidateReqs.Length; j++)
                    {
                        if (candidateReqs[j] == part)
                        {
                            reason = $"Pasang {candidate.DisplayName} dulu";
                            return false;
                        }
                    }
                }
            }

            if (missionManager != null && missionManager.RequiresCabinetActionBeforeReinstall(part, out reason))
            {
                return false;
            }

            if (checkTool && part.RequiresScrewdriver && DesktopFallbackLocomotion.IsXRDisplayActive())
            {
                if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
                if (screwdriver == null || !screwdriver.IsHeld)
                {
                    reason = "Pegang obeng dulu untuk mengencangkan sekrup";
                    return false;
                }
            }

            return true;
        }

        /// <summary>Convenience overload when caller only needs the boolean check.</summary>
        public bool CanInstall(LaptopDisassemblyPart part) => CanInstall(part, out _);

        /// <summary>Finds a part by DisplayName or GameObject name (case-insensitive).</summary>
        public LaptopDisassemblyPart FindPartByName(string partName)
        {
            if (parts == null || string.IsNullOrWhiteSpace(partName)) return null;
            for (int i = 0; i < parts.Length; i++)
            {
                LaptopDisassemblyPart p = parts[i];
                if (p == null) continue;
                if (string.Equals(p.DisplayName, partName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.name, partName, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
            return null;
        }

        /// <summary>True when every tracked part on the laptop is back in the Installed state.</summary>
        public bool AreAllPartsInstalled()
        {
            if (parts == null) return false;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] != null && !parts[i].IsInstalled)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Resets all laptop parts, trays, and tool screw attachments cleanly for a new mission.</summary>
        public void ResetAllPartsToInstalled()
        {
            if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
            if (screwdriver != null)
            {
                screwdriver.AttachedScrew = null;
            }

            ClearScrewdriverFeedbackVisuals();
            activeHeldManualPart = null;
            desktopClickStartedOnPart = false;
            traySlots.Clear();
            if (screwTrayDish != null)
            {
                screwTrayDish.ClearAllSlots();
            }

            if (parts != null)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    if (parts[i] != null)
                    {
                        parts[i].ResetToHomeImmediate();
                    }
                }
            }

            lastFeedbackMessage = "Arahkan obeng ke sekrup lalu klik Trigger";
            showInteractionFeedback = false;
            SetPartsInteractive(CanUseWorkbench);
            OnCarriedScrewChanged?.Invoke(null);
            OnHeldPartChanged?.Invoke(null);
            RefreshHud();
        }

        /// <summary>Builds a concise summary of the current laptop state for the AI assistant prompt.</summary>
        public string GetAssistantContextSummary()
        {
            if (parts == null || parts.Length == 0)
            {
                return "Status komponen laptop belum tersedia.";
            }

            List<string> removed = new List<string>();
            List<string> nextRemovable = new List<string>();
            List<string> installedBlocked = new List<string>();

            for (int i = 0; i < parts.Length; i++)
            {
                LaptopDisassemblyPart p = parts[i];
                if (p == null) continue;

                if (p.IsRemoved)
                {
                    removed.Add(p.DisplayName);
                }
                else if (p.IsInstalled)
                {
                    if (CanRemove(p)) nextRemovable.Add(p.DisplayName);
                    else installedBlocked.Add(p.DisplayName);
                }
            }

            if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
            bool holdingScrewdriver = screwdriver != null && screwdriver.IsHeld;

            return $"Total komponen: {parts.Length}. " +
                   $"Sudah dilepas ({removed.Count}): {(removed.Count > 0 ? string.Join(", ", removed) : "belum ada")}. " +
                   $"Bisa dilepas sekarang ({nextRemovable.Count}): {(nextRemovable.Count > 0 ? string.Join(", ", nextRemovable) : "tidak ada")}. " +
                   $"Masih terkunci ({installedBlocked.Count}): {(installedBlocked.Count > 0 ? string.Join(", ", installedBlocked) : "tidak ada")}. " +
                   $"Obeng dipegang user: {(holdingScrewdriver ? "ya" : "tidak")}. " +
                   $"Pesan terakhir: {lastFeedbackMessage}.";
        }

        /// <summary>Starts manually holding a non-screw component in VR so the player can carry and set it on the desk.</summary>
        public bool TryBeginHoldPart(LaptopDisassemblyPart part, IXRInteractor interactor)
        {
            if (!CanUseWorkbench || part == null || part.IsAnimating || part.IsScrew || interactor == null)
            {
                return false;
            }

            if (part.IsInstalled)
            {
                if (!CanRemove(part, out string reason))
                {
                    SetFeedback(reason);
                    return false;
                }

                part.BeginManualHold(interactor);
                activeHeldManualPart = part;
                OnHeldPartChanged?.Invoke(part);
                SendHaptic(interactor);
                SetFeedback($"Memegang {part.DisplayName} — lepaskan di meja untuk menaruh");
                return true;
            }

            if (part.IsRemoved)
            {
                ReleaseTraySlot(part);
                part.BeginManualHold(interactor);
                activeHeldManualPart = part;
                OnHeldPartChanged?.Invoke(part);
                SendHaptic(interactor);
                SetFeedback($"Memegang {part.DisplayName} — dekatkan ke laptop untuk memasang");
                return true;
            }

            return false;
        }

        /// <summary>Releases a manually held component: snaps into laptop if near its seat, or settles flat on the desk.</summary>
        public void TryReleaseHeldPart(LaptopDisassemblyPart part)
        {
            if (part == null || !part.IsHeldByHand) return;

            if (activeHeldManualPart == part)
            {
                activeHeldManualPart = null;
                OnHeldPartChanged?.Invoke(null);
            }

            const float reinstallSnapRadius = 0.10f;
            bool nearHomeSeat = (part.WorldCenter - part.HomeWorldPosition).sqrMagnitude <= reinstallSnapRadius * reinstallSnapRadius;
            if (nearHomeSeat && CanInstall(part, out _))
            {
                ReleaseTraySlot(part);
                part.AnimateInstall();
                SetFeedback($"Dipasang: {part.DisplayName}");
                return;
            }

            Vector3 dropCenter = ResolveSafeDeskDropCenter(part.WorldCenter, part);
            Transform deskParent = removedPartsTray != null ? removedPartsTray : transform;
            part.ReleaseManualHoldToDesk(deskParent, dropCenter, transform.position.y);
            SetFeedback($"Ditaruh di meja: {part.DisplayName}");
        }

        /// <summary>Attempts to remove or reinstall <paramref name="part"/> and updates HUD/haptics.</summary>
        public bool TryInteract(LaptopDisassemblyPart part, IXRInteractor interactor = null)
        {
            if (!CanUseWorkbench || part == null || part.IsAnimating)
            {
                return false;
            }

            if (part.IsInstalled)
            {
                if (!CanRemove(part, out string reason))
                {
                    SetFeedback(reason);
                    return false;
                }

                if (part.IsScrew)
                {
                    EnsureScrewTrayDish();
                    if (screwTrayDish != null)
                    {
                        Vector3 slotWorld = screwTrayDish.AllocateSlotWorldPosition(part);
                        part.AnimateRemove(screwTrayDish.transform, slotWorld, screwTrayDish.FloorWorldY);
                    }
                    else
                    {
                        int slot = AllocateTraySlot(part);
                        ComputeTraySlotLocalPose(slot, out Vector3 localPos, out _);
                        Transform parent = removedPartsTray != null ? removedPartsTray : transform;
                        part.AnimateRemove(parent, parent.TransformPoint(localPos), transform.position.y);
                    }

                    if (screwdriver != null && screwdriver.IsHeld)
                    {
                        screwdriver.TriggerSpinBurst(0.38f);
                        screwdriver.SendHapticPulse(hapticAmplitude, hapticDuration);
                    }
                    SendHaptic(interactor);
                    SetFeedback($"Dilepas & masuk wadah: {part.DisplayName}");
                    return true;
                }

                int partSlot = AllocateTraySlot(part);
                ComputeTraySlotLocalPose(partSlot, out Vector3 partLocalPos, out _);
                Transform trayParent = removedPartsTray != null ? removedPartsTray : transform;
                part.AnimateRemove(trayParent, trayParent.TransformPoint(partLocalPos), transform.position.y);
                SendHaptic(interactor);
                SetFeedback($"Dilepas: {part.DisplayName}");
                return true;
            }

            if (part.IsRemoved)
            {
                if (!CanInstall(part, out string reason))
                {
                    SetFeedback(reason);
                    return false;
                }

                if (ShouldUseMagneticScrewCarry(part))
                {
                    if (screwdriver.HasAttachedScrew)
                    {
                        SetFeedback("Obeng sudah membawa sekrup — pasang ke lubang yang menyala dulu");
                        return false;
                    }

                    ReleaseTraySlot(part);
                    if (screwTrayDish != null) screwTrayDish.ReleaseSlot(part);
                    SetHoveredToolScrew(null, false);
                    part.PickUpFromDeskToTool(screwdriver.TipTransform);
                    screwdriver.AttachedScrew = part;
                    screwAttachTime = Time.unscaledTime;
                    wasAimingAtHole = false;
                    SendHaptic(interactor);
                    screwdriver.SendHapticPulse(hapticAmplitude, hapticDuration);
                    SetFeedback($"Sekrup diambil ({part.DisplayName}) — arahkan ke lubang menyala lalu klik Trigger");
                    OnCarriedScrewChanged?.Invoke(part);
                    return true;
                }

                ReleaseTraySlot(part);
                if (screwTrayDish != null) screwTrayDish.ReleaseSlot(part);
                part.AnimateInstall();
                SendHaptic(interactor);
                SetFeedback($"Dipasang: {part.DisplayName}");
                return true;
            }

            return false;
        }

        // ---------------------------------------------------------------- input & screwdriver aim/trigger

        private bool ShouldUseMagneticScrewCarry(LaptopDisassemblyPart part)
        {
            if (part == null || !part.IsScrew) return false;
            if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
            return screwdriver != null && screwdriver.IsHeld && screwdriver.TipTransform != null;
        }

        private void UpdateScrewdriverTargetingAndAction()
        {
            if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
            if (screwdriver == null || !screwdriver.IsHeld || screwdriver.TipTransform == null || parts == null)
            {
                ClearScrewdriverFeedbackVisuals();
                return;
            }

            Vector3 tipPos = screwdriver.TipTransform.position;
            Vector3 tipDir = screwdriver.TipTransform.forward;
            bool triggerClicked = screwdriver.ConsumeTriggerClick();

            // 1) Carrying a screw on the screwdriver tip: highlight target hole and wait for Trigger click to install.
            if (screwdriver.HasAttachedScrew)
            {
                SetHoveredToolScrew(null, false);
                HandleCarriedScrewOnTip(tipPos, tipDir, triggerClicked);
                return;
            }

            HideHoleIndicator();
            wasAimingAtHole = false;
            if (screwTrayDish != null) screwTrayDish.SetDropHighlight(false);

            // 2) Aiming with empty screwdriver tip: highlight hovered screw before clicking Trigger.
            LaptopDisassemblyPart targetedScrew = FindTargetedScrew(tipPos, tipDir, out bool actionable);
            SetHoveredToolScrew(targetedScrew, actionable);

            if (targetedScrew != null)
            {
                ScrewdriverAimState aimState = actionable ? ScrewdriverAimState.Actionable : ScrewdriverAimState.Locked;
                screwdriver.UpdateAimPointer(true, targetedScrew.WorldCenter, aimState, showReticle: true);
            }
            else
            {
                Vector3 fallbackEnd = ComputeIdlePointerEnd(tipPos, tipDir, out bool hitSurface);
                screwdriver.UpdateAimPointer(true, fallbackEnd, ScrewdriverAimState.Idle, showReticle: hitSurface);
            }

            // 3) Only act when the player explicitly clicks Trigger on the holding hand.
            if (!triggerClicked) return;
            if (Time.unscaledTime - lastScrewTouchTime < screwTouchCooldown) return;

            if (targetedScrew != null)
            {
                if (TryInteract(targetedScrew))
                {
                    SetHoveredToolScrew(null, false);
                    lastScrewTouchTime = Time.unscaledTime;
                }
                else
                {
                    screwdriver.SendHapticPulse(0.14f, 0.04f);
                }
            }
        }

        private LaptopDisassemblyPart FindTargetedScrew(Vector3 tipPos, Vector3 tipDir, out bool actionable)
        {
            actionable = false;
            LaptopDisassemblyPart bestProximity = null;
            bool bestProximityActionable = false;
            float bestProxDistSq = screwTouchRadius * screwTouchRadius;

            LaptopDisassemblyPart bestRay = null;
            bool bestRayActionable = false;
            float bestRayPerp = float.MaxValue;
            float bestRayAlong = float.MaxValue;

            for (int i = 0; i < parts.Length; i++)
            {
                LaptopDisassemblyPart part = parts[i];
                if (part == null || !part.IsScrew || part.IsAnimating || part.IsAttachedToTool) continue;

                bool canAct = part.IsInstalled
                    ? CanRemove(part)
                    : CanInstall(part, out _, checkTool: false);

                // Skip installed screws that are still hidden/blocked under an upper part (e.g. Casing Bawah)
                // so the pointer never locks onto an occluded internal screw through the casing.
                if (part.IsInstalled && !canAct) continue;

                Vector3 center = part.WorldCenter;
                Vector3 toScrew = center - tipPos;
                float distSq = toScrew.sqrMagnitude;

                if (distSq <= bestProxDistSq)
                {
                    bestProxDistSq = distSq;
                    bestProximity = part;
                    bestProximityActionable = canAct;
                }

                float along = Vector3.Dot(toScrew, tipDir);
                if (along < -0.01f || along > screwAimMaxDistance) continue;

                float clampedAlong = Mathf.Max(0f, along);
                float perpDist = (toScrew - tipDir * clampedAlong).magnitude;
                float t = Mathf.Clamp01(clampedAlong / Mathf.Max(0.01f, screwAimMaxDistance));
                float allowedRadius = Mathf.Lerp(0.014f, screwAimRayRadius, t);

                if (perpDist <= allowedRadius)
                {
                    bool closerPerp = perpDist < bestRayPerp - 0.002f;
                    bool tieCloserAlong = Mathf.Abs(perpDist - bestRayPerp) <= 0.002f && clampedAlong < bestRayAlong;
                    if (bestRay == null || closerPerp || tieCloserAlong)
                    {
                        bestRay = part;
                        bestRayActionable = canAct;
                        bestRayPerp = perpDist;
                        bestRayAlong = clampedAlong;
                    }
                }
            }

            if (bestProximity != null)
            {
                actionable = bestProximityActionable;
                return bestProximity;
            }

            if (bestRay != null)
            {
                actionable = bestRayActionable;
                return bestRay;
            }

            return null;
        }

        private void HandleCarriedScrewOnTip(Vector3 tipPos, Vector3 tipDir, bool triggerClicked)
        {
            LaptopDisassemblyPart carried = screwdriver.AttachedScrew;
            if (carried == null) return;

            bool canInstallNow = CanInstall(carried, out string blockedReason);
            Vector3 holePos = carried.HomeWorldPosition;

            bool nearHole = (holePos - tipPos).sqrMagnitude <= holeSeatRadius * holeSeatRadius;
            bool rayAtHole = IsRayPointingNear(tipPos, tipDir, holePos, screwAimMaxDistance, holeAimRayRadius);
            bool aimedAtHole = canInstallNow && (nearHole || rayAtHole);

            if (canInstallNow)
            {
                UpdateHoleIndicator(holePos, aimedAtHole);
            }
            else
            {
                HideHoleIndicator();
            }

            if (aimedAtHole && !wasAimingAtHole)
            {
                screwdriver.SendHapticPulse(0.09f, 0.025f);
            }
            wasAimingAtHole = aimedAtHole;

            Vector3 trayHitPoint = Vector3.zero;
            bool aimedAtTray = !aimedAtHole && IsAimingAtScrewTray(tipPos, tipDir, out trayHitPoint);
            if (screwTrayDish != null)
            {
                screwTrayDish.SetDropHighlight(aimedAtTray);
            }

            if (aimedAtHole)
            {
                screwdriver.UpdateAimPointer(true, holePos, ScrewdriverAimState.Actionable, showReticle: true);
            }
            else if (aimedAtTray)
            {
                screwdriver.UpdateAimPointer(true, trayHitPoint, ScrewdriverAimState.Idle, showReticle: true);
            }
            else
            {
                Vector3 fallbackEnd = ComputeIdlePointerEnd(tipPos, tipDir, out bool hitSurface);
                screwdriver.UpdateAimPointer(true, fallbackEnd, ScrewdriverAimState.Idle, showReticle: hitSurface);
            }

            if (!triggerClicked) return;
            if (carried.IsAnimating || Time.unscaledTime - screwAttachTime < 0.15f) return;

            // Install into its home hole when aimed/near and Trigger is clicked.
            if (aimedAtHole)
            {
                screwdriver.AttachedScrew = null;
                wasAimingAtHole = false;
                HideHoleIndicator();
                if (screwTrayDish != null) screwTrayDish.SetDropHighlight(false);
                carried.AnimateInstall();
                screwdriver.TriggerSpinBurst(0.38f);
                screwdriver.SendHapticPulse(hapticAmplitude, hapticDuration);
                SetFeedback($"Dipasang: {carried.DisplayName}");
                lastScrewTouchTime = Time.unscaledTime;
                OnCarriedScrewChanged?.Invoke(null);
                return;
            }

            // Allow returning the carried screw back into the tray if the player aims at the tray and clicks Trigger.
            if (aimedAtTray && screwTrayDish != null)
            {
                Vector3 slotWorld = screwTrayDish.AllocateSlotWorldPosition(carried);
                screwdriver.AttachedScrew = null;
                wasAimingAtHole = false;
                HideHoleIndicator();
                screwTrayDish.SetDropHighlight(false);
                carried.PlaceOnDeskAt(screwTrayDish.transform, slotWorld, screwTrayDish.FloorWorldY);
                screwdriver.SendHapticPulse(hapticAmplitude * 0.7f, hapticDuration);
                SetFeedback($"Dikembalikan ke wadah: {carried.DisplayName}");
                lastScrewTouchTime = Time.unscaledTime;
                OnCarriedScrewChanged?.Invoke(null);
                return;
            }

            screwdriver.SendHapticPulse(0.12f, 0.03f);
            SetFeedback(canInstallNow
                ? $"Arahkan ke lubang {carried.DisplayName} yang menyala lalu klik Trigger"
                : (string.IsNullOrEmpty(blockedReason) ? "Belum bisa memasang sekrup ini" : blockedReason));
        }

        private void SetHoveredToolScrew(LaptopDisassemblyPart nextScrew, bool actionable)
        {
            if (hoveredToolScrew != nextScrew)
            {
                if (hoveredToolScrew != null)
                {
                    hoveredToolScrew.SetToolHoverHighlight(false);
                }

                hoveredToolScrew = nextScrew;
                if (hoveredToolScrew != null && screwdriver != null)
                {
                    screwdriver.SendHapticPulse(0.07f, 0.025f);
                }
            }

            if (hoveredToolScrew != null)
            {
                hoveredToolScrew.SetToolHoverHighlight(true, actionable);
            }
        }

        private void ClearScrewdriverFeedbackVisuals()
        {
            SetHoveredToolScrew(null, false);
            HideHoleIndicator();
            wasAimingAtHole = false;
            if (screwTrayDish != null) screwTrayDish.SetDropHighlight(false);
            if (screwdriver != null) screwdriver.SetAimPointerVisible(false);
        }

        private bool IsRayPointingNear(Vector3 origin, Vector3 dir, Vector3 target, float maxDist, float radius)
        {
            Vector3 toTarget = target - origin;
            float along = Vector3.Dot(toTarget, dir);
            if (along < -0.01f || along > maxDist) return false;
            float perpDist = (toTarget - dir * Mathf.Max(0f, along)).magnitude;
            return perpDist <= radius;
        }

        private bool IsAimingAtScrewTray(Vector3 tipPos, Vector3 tipDir, out Vector3 hitPoint)
        {
            hitPoint = Vector3.zero;
            if (screwTrayDish == null) return false;

            if (screwTrayDish.IsPointOverTray(tipPos, horizontalPadding: 0.035f, maxHeightAbove: 0.08f))
            {
                hitPoint = new Vector3(tipPos.x, screwTrayDish.FloorWorldY, tipPos.z);
                return true;
            }

            // Intersect aim ray with the tray's floor plane.
            Vector3 trayFloorPoint = new Vector3(screwTrayDish.transform.position.x, screwTrayDish.FloorWorldY, screwTrayDish.transform.position.z);
            Plane trayPlane = new Plane(screwTrayDish.transform.up, trayFloorPoint);
            Ray ray = new Ray(tipPos, tipDir);
            if (trayPlane.Raycast(ray, out float enter) && enter > 0f && enter <= screwAimMaxDistance)
            {
                Vector3 candidate = ray.GetPoint(enter);
                if (screwTrayDish.IsPointOverTray(candidate, horizontalPadding: 0.02f, maxHeightAbove: 0.05f))
                {
                    hitPoint = candidate;
                    return true;
                }
            }

            return false;
        }

        private Vector3 ComputeIdlePointerEnd(Vector3 tipPos, Vector3 tipDir, out bool hitSurface)
        {
            if (Physics.Raycast(tipPos, tipDir, out RaycastHit hit, screwAimMaxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                hitSurface = true;
                return hit.point;
            }

            hitSurface = false;
            return tipPos + tipDir * Mathf.Min(0.24f, screwAimMaxDistance);
        }

        private void UpdateHoleIndicator(Vector3 holeWorldPos, bool readyToSnap)
        {
            EnsureHoleIndicatorVisuals();
            if (holeIndicatorRing == null) return;

            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 6.5f);
            float radius = readyToSnap ? 0.0135f : Mathf.Lerp(0.0105f, 0.014f, pulse);
            Vector3 center = holeWorldPos + Vector3.up * 0.0045f;

            const int segments = 24;
            holeIndicatorRing.enabled = true;
            holeIndicatorRing.positionCount = segments;
            Color ringColor = readyToSnap
                ? new Color(0.22f, 1.0f, 0.58f, 1.0f)
                : new Color(0.25f, 0.92f, 1.0f, Mathf.Lerp(0.60f, 0.95f, pulse));
            holeIndicatorRing.startColor = ringColor;
            holeIndicatorRing.endColor = ringColor;
            holeIndicatorRing.startWidth = readyToSnap ? 0.0032f : 0.0022f;
            holeIndicatorRing.endWidth = holeIndicatorRing.startWidth;

            for (int i = 0; i < segments; i++)
            {
                float angle = (i / (float)segments) * Mathf.PI * 2f;
                Vector3 offset = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                holeIndicatorRing.SetPosition(i, center + offset);
            }

            if (holeIndicatorDot != null)
            {
                holeIndicatorDot.SetActive(true);
                holeIndicatorDot.transform.position = center;
                float dotSize = readyToSnap ? 0.0075f : Mathf.Lerp(0.0045f, 0.0062f, pulse);
                holeIndicatorDot.transform.localScale = new Vector3(dotSize, 0.0018f, dotSize);
                if (holeDotMaterial != null)
                {
                    holeDotMaterial.color = ringColor;
                }
            }
        }

        private void HideHoleIndicator()
        {
            if (holeIndicatorRing != null) holeIndicatorRing.enabled = false;
            if (holeIndicatorDot != null) holeIndicatorDot.SetActive(false);
        }

        private void EnsureHoleIndicatorVisuals()
        {
            if (holeIndicatorRing != null) return;

            Shader lineShader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            Shader dotShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");

            GameObject ringGo = new GameObject("ScrewHoleTargetRing") { hideFlags = HideFlags.HideAndDontSave };
            holeIndicatorRing = ringGo.AddComponent<LineRenderer>();
            holeIndicatorRing.useWorldSpace = true;
            holeIndicatorRing.loop = true;
            holeIndicatorRing.numCornerVertices = 2;
            holeIndicatorRing.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            holeIndicatorRing.receiveShadows = false;
            if (lineShader != null)
            {
                holeIndicatorMaterial = new Material(lineShader) { hideFlags = HideFlags.HideAndDontSave };
                holeIndicatorMaterial.color = Color.white;
                holeIndicatorRing.sharedMaterial = holeIndicatorMaterial;
            }
            holeIndicatorRing.enabled = false;

            holeIndicatorDot = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            holeIndicatorDot.name = "ScrewHoleTargetDot";
            holeIndicatorDot.hideFlags = HideFlags.HideAndDontSave;
            Collider col = holeIndicatorDot.GetComponent<Collider>();
            if (col != null) Destroy(col);
            Renderer r = holeIndicatorDot.GetComponent<Renderer>();
            if (r != null)
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                if (dotShader != null)
                {
                    holeDotMaterial = new Material(dotShader) { hideFlags = HideFlags.HideAndDontSave };
                    holeDotMaterial.color = new Color(0.25f, 0.92f, 1.0f, 1.0f);
                    r.sharedMaterial = holeDotMaterial;
                }
            }
            holeIndicatorDot.SetActive(false);
        }

        private void EnsureScrewTrayDish()
        {
            if (screwTrayDish != null) return;
            screwTrayDish = GetComponentInChildren<ScrewTrayDish>(true);
            if (screwTrayDish != null) return;

            GameObject dishGo = new GameObject("Wadah_Sekrup");
            dishGo.transform.SetParent(transform, false);
            // Place on the upper-left side of the laptop, flush with the desk surface.
            dishGo.transform.localPosition = new Vector3(0.29f, 0f, -0.05f);
            dishGo.transform.localRotation = Quaternion.identity;
            // The dish belongs to the desk, not to the laptop carried by the customer.
            dishGo.transform.SetParent(null, true);
            screwTrayDish = dishGo.AddComponent<ScrewTrayDish>();
            screwTrayDish.BuildVisualsIfNeeded();
        }

        private Vector3 ResolveSafeDeskDropCenter(Vector3 currentWorldCenter, LaptopDisassemblyPart part)
        {
            Vector3 local = transform.InverseTransformPoint(currentWorldCenter);
            bool overLaptop = Mathf.Abs(local.x) < 0.22f && Mathf.Abs(local.z) < 0.16f;
            if (overLaptop)
            {
                // Nudge onto the open left desk beside the laptop so dropped components never stack onto the open motherboard.
                int slot = AllocateTraySlot(part);
                ComputeTraySlotLocalPose(slot, out Vector3 slotLocal, out _);
                Transform tray = removedPartsTray != null ? removedPartsTray : transform;
                return tray.TransformPoint(slotLocal);
            }

            // Clamp within reasonable desk reach around the laptop so parts never drop off the edge of the table.
            local.x = Mathf.Clamp(local.x, -0.55f, 0.72f);
            local.z = Mathf.Clamp(local.z, -0.22f, 0.22f);
            local.y = 0f;
            return transform.TransformPoint(local);
        }

        private void HandleDesktopPartClick()
        {
            if (SparePartItem.ActiveDesktopHeldItem != null) return;

            Mouse mouse = Mouse.current;
            if (mouse == null) return;

            if (mouse.leftButton.wasPressedThisFrame)
            {
                desktopClickStartedOnPart = !IsPointerBlockedByUi() && TryRaycastPart(mouse.position.ReadValue(), out _);
                desktopDragDistance = 0f;
            }
            else if (mouse.leftButton.isPressed && desktopClickStartedOnPart)
            {
                desktopDragDistance += mouse.delta.ReadValue().magnitude;
            }
            else if (mouse.leftButton.wasReleasedThisFrame)
            {
                bool wasClick = desktopClickStartedOnPart && desktopDragDistance < 6f;
                desktopClickStartedOnPart = false;
                if (wasClick && TryRaycastPart(mouse.position.ReadValue(), out LaptopDisassemblyPart hitPart))
                {
                    TryInteract(hitPart);
                }
            }
        }

        private bool TryRaycastPart(Vector2 screenPos, out LaptopDisassemblyPart part)
        {
            part = null;
            Camera cam = Camera.main;
            if (cam == null) return false;

            Ray ray = cam.ScreenPointToRay(screenPos);
            if (!Physics.Raycast(ray, out RaycastHit hit, 10f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            part = hit.collider.GetComponentInParent<LaptopDisassemblyPart>();
            return part != null && hit.transform.IsChildOf(transform);
        }

        // ---------------------------------------------------------------- tray & helpers

        private int AllocateTraySlot(LaptopDisassemblyPart part)
        {
            if (part.TraySlotIndex >= 0) return part.TraySlotIndex;

            for (int i = 0; i < traySlots.Count; i++)
            {
                if (traySlots[i] == null)
                {
                    traySlots[i] = part;
                    part.TraySlotIndex = i;
                    return i;
                }
            }

            int index = traySlots.Count;
            traySlots.Add(part);
            part.TraySlotIndex = index;
            return index;
        }

        private void ReleaseTraySlot(LaptopDisassemblyPart part)
        {
            int idx = part.TraySlotIndex;
            if (idx >= 0 && idx < traySlots.Count && traySlots[idx] == part)
            {
                traySlots[idx] = null;
            }
            part.TraySlotIndex = -1;
        }

        private void ComputeTraySlotLocalPose(int slotIndex, out Vector3 localPos, out Quaternion localRot)
        {
            int cols = Mathf.Max(1, trayColumns);
            int col = slotIndex % cols;
            int row = slotIndex / cols;
            localPos = new Vector3(col * traySpacingX, 0.01f, 0.14f - row * traySpacingZ);
            localRot = Quaternion.identity;
        }

        private void SetPartsInteractive(bool interactive)
        {
            if (parts == null) return;
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] != null)
                {
                    parts[i].SetInteractiveEnabled(interactive);
                }
            }
        }

        /// <summary>Displays a feedback message on the disassembly status HUD.</summary>
        public void ShowFeedback(string message) => SetFeedback(message);

        private void SetFeedback(string message)
        {
            lastFeedbackMessage = message;
            showInteractionFeedback = true;
            RefreshHud();
        }

        private void RefreshHud()
        {
            if (missionPanel == null) return;
            if (!CanUseWorkbench)
            {
                missionPanel.Show(null);
                return;
            }

            int removedCount = 0;
            int total = parts != null ? parts.Length : 0;
            for (int i = 0; i < total; i++)
            {
                if (parts[i] != null && (parts[i].IsRemoved || parts[i].State == DisassemblyPartState.Removing))
                {
                    removedCount++;
                }
            }

            string missionHeader = missionManager != null ? missionManager.GetMissionSummaryForHud() : "Inspeksi laptop";
            string hint = missionManager != null && !string.IsNullOrWhiteSpace(missionManager.CurrentStepHint)
                ? missionManager.CurrentStepHint
                : lastFeedbackMessage;

            string feedback = showInteractionFeedback && hint != lastFeedbackMessage
                ? $"\n<color=#69DDE5>{lastFeedbackMessage}</color>"
                : "";
            string inspectHint = "";
            if (inspectController != null)
            {
                string keyLabel = inspectController.GetToggleHintLabel();
                inspectHint = inspectController.IsInspecting
                    ? $"  |  [{keyLabel}] Keluar Inspect"
                    : $"  |  [{keyLabel}] Inspect Atas";
            }
            missionPanel.Show($"<b>{missionHeader}</b>\n{hint}{feedback}\n<size=75%>Komponen dilepas: {removedCount}/{total}{inspectHint}</size>");
        }

        private static bool IsPointerBlockedByUi()
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }

        private void SendHaptic(IXRInteractor interactor)
        {
            if (interactor is XRBaseInputInteractor inputInteractor)
            {
                inputInteractor.SendHapticImpulse(hapticAmplitude, hapticDuration);
            }
        }

        private void SubscribePartEvents(bool subscribe)
        {
            if (parts == null) return;
            for (int i = 0; i < parts.Length; i++)
            {
                LaptopDisassemblyPart p = parts[i];
                if (p == null) continue;
                p.OnRemovedCompleted -= HandlePartRemovedCompleted;
                p.OnInstalledCompleted -= HandlePartInstalledCompleted;
                if (subscribe)
                {
                    p.OnRemovedCompleted += HandlePartRemovedCompleted;
                    p.OnInstalledCompleted += HandlePartInstalledCompleted;
                }
            }
        }

        private void HandlePartRemovedCompleted(LaptopDisassemblyPart part)
        {
            OnPartRemoved?.Invoke(part);
        }

        private void HandlePartInstalledCompleted(LaptopDisassemblyPart part)
        {
            OnPartInstalled?.Invoke(part);
        }

        private void SubscribeMissionEvents(bool subscribe)
        {
            if (missionManager == null) return;
            missionManager.OnMissionStarted -= HandleMissionUpdated;
            missionManager.OnMissionStepChanged -= HandleMissionStepUpdated;
            missionManager.OnMissionCompleted -= HandleMissionUpdated;
            if (subscribe)
            {
                missionManager.OnMissionStarted += HandleMissionUpdated;
                missionManager.OnMissionStepChanged += HandleMissionStepUpdated;
                missionManager.OnMissionCompleted += HandleMissionUpdated;
            }
        }

        private void HandleMissionUpdated(RepairMissionDefinition _)
        {
            showInteractionFeedback = false;
            RefreshHud();
        }
        private void HandleMissionStepUpdated(string _) => RefreshHud();
        private void HandleInspectStateChanged(bool _) => RefreshHud();
    }
}
