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
        [SerializeField] private TMP_Text statusLabel;
        [SerializeField] private LaptopDisassemblyPart[] parts;

        [Header("Physical Screwdriver Detection")]
        [SerializeField] private float screwTouchRadius = 0.032f;
        [SerializeField] private float screwTouchCooldown = 0.6f;

        [Header("Tray Grid Layout")]
        [SerializeField] private int trayColumns = 3;
        [SerializeField] private float traySpacingX = 0.095f;
        [SerializeField] private float traySpacingZ = 0.085f;
        [SerializeField] private float hapticAmplitude = 0.30f;
        [SerializeField] private float hapticDuration = 0.06f;

        private readonly List<LaptopDisassemblyPart> traySlots = new List<LaptopDisassemblyPart>();
        private float lastScrewTouchTime = -10f;
        private float screwAttachTime = -10f;
        private bool attachedScrewPickedFromDesk;
        private bool desktopClickStartedOnPart;
        private float desktopDragDistance;
        private string lastFeedbackMessage = "Klik komponen atau pakai obeng pada sekrup";
        private bool showInteractionFeedback;
        private WorldTextPanel missionPanel;
        private Camera playerCamera;
        private Vector3 missionPanelOffset;
        private bool missionPanelPlaced;
        private StorySequenceController story;
        private bool workbenchAvailable;

        /// <summary>Read-only list of all tracked disassembly parts on this laptop.</summary>
        public IReadOnlyList<LaptopDisassemblyPart> Parts => parts;

        /// <summary>Raised after a part finishes moving to the removed-parts tray.</summary>
        public event Action<LaptopDisassemblyPart> OnPartRemoved;

        /// <summary>Raised after a part finishes reinstalling onto the laptop.</summary>
        public event Action<LaptopDisassemblyPart> OnPartInstalled;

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
            SubscribePartEvents(false);
            SubscribeMissionEvents(false);
            if (inspectController != null) inspectController.OnInspectStateChanged -= HandleInspectStateChanged;
        }

        private void Update()
        {
            if (workbenchAvailable != CanUseWorkbench)
            {
                workbenchAvailable = CanUseWorkbench;
                SetPartsInteractive(workbenchAvailable);
                desktopClickStartedOnPart = false;
                RefreshHud();
            }
            if (!workbenchAvailable) return;

            CheckPhysicalScrewdriverTouch();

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
                    + deskForward * 0.25f
                    + deskLeft * 0.10f
                    + Vector3.up * 0.02f;
                missionPanel.Place(topDownHudPos, camera, 0.00036f, deskForward);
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
            if (part == null || (!part.IsRemoved && !part.IsAttachedToTool)) return false;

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

                // In VR while holding the screwdriver, unscrewed screws stick magnetically to the screwdriver tip
                // so the player places them manually onto the desk instead of flying away automatically.
                if (ShouldUseMagneticScrewCarry(part))
                {
                    if (screwdriver.HasAttachedScrew)
                    {
                        SetFeedback("Taruh sekrup yang menempel di obeng ke meja dulu");
                        return false;
                    }

                    part.AnimateAttachToTool(screwdriver.TipTransform);
                    screwdriver.AttachedScrew = part;
                    attachedScrewPickedFromDesk = false;
                    screwAttachTime = Time.unscaledTime;
                    SendHaptic(interactor);
                    screwdriver.SendHapticPulse(hapticAmplitude, hapticDuration);
                    SetFeedback($"Sekrup menempel di obeng ({part.DisplayName}) — taruh di meja");
                    return true;
                }

                int slot = AllocateTraySlot(part);
                ComputeTraySlotLocalPose(slot, out Vector3 localPos, out Quaternion localRot);
                part.AnimateRemove(removedPartsTray, localPos, localRot);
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
                        SetFeedback("Obeng sudah membawa sekrup — pasang atau taruh dulu");
                        return false;
                    }

                    ReleaseTraySlot(part);
                    part.PickUpFromDeskToTool(screwdriver.TipTransform);
                    screwdriver.AttachedScrew = part;
                    attachedScrewPickedFromDesk = true;
                    screwAttachTime = Time.unscaledTime;
                    SendHaptic(interactor);
                    screwdriver.SendHapticPulse(hapticAmplitude, hapticDuration);
                    SetFeedback($"Sekrup diambil ({part.DisplayName}) — arahkan ke lubang sekrup");
                    return true;
                }

                ReleaseTraySlot(part);
                part.AnimateInstall();
                SendHaptic(interactor);
                SetFeedback($"Dipasang: {part.DisplayName}");
                return true;
            }

            return false;
        }

        // ---------------------------------------------------------------- input & screwdriver proximity

        private bool ShouldUseMagneticScrewCarry(LaptopDisassemblyPart part)
        {
            if (part == null || !part.IsScrew) return false;
            if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
            return screwdriver != null && screwdriver.IsHeld && screwdriver.TipTransform != null;
        }

        private void CheckPhysicalScrewdriverTouch()
        {
            if (screwdriver == null) screwdriver = FindAnyObjectByType<ScrewdriverTool>();
            if (screwdriver == null || !screwdriver.IsHeld || screwdriver.TipTransform == null) return;
            if (parts == null) return;

            Vector3 tipPos = screwdriver.TipTransform.position;

            // 1) If a screw is currently stuck to the screwdriver tip, let the user place it on the desk or reinstall it.
            if (screwdriver.HasAttachedScrew)
            {
                HandleCarriedScrewOnTip(tipPos);
                return;
            }

            if (Time.unscaledTime - lastScrewTouchTime < screwTouchCooldown) return;

            float bestDistSq = screwTouchRadius * screwTouchRadius;
            LaptopDisassemblyPart closestScrew = null;

            for (int i = 0; i < parts.Length; i++)
            {
                LaptopDisassemblyPart part = parts[i];
                if (part == null || !part.IsScrew || part.IsAnimating || part.IsAttachedToTool) continue;
                bool actionable = part.IsInstalled ? CanRemove(part) : CanInstall(part);
                if (!actionable) continue;

                float distSq = (part.WorldCenter - tipPos).sqrMagnitude;
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    closestScrew = part;
                }
            }

            if (closestScrew != null && TryInteract(closestScrew))
            {
                lastScrewTouchTime = Time.unscaledTime;
            }
        }

        private void HandleCarriedScrewOnTip(Vector3 tipPos)
        {
            LaptopDisassemblyPart carried = screwdriver.AttachedScrew;
            if (carried == null) return;
            if (carried.IsAnimating || Time.unscaledTime - screwAttachTime < 0.35f) return;

            // Reinstall when approaching the screw's home hole on the laptop.
            if (attachedScrewPickedFromDesk && CanInstall(carried))
            {
                const float seatRadius = 0.048f;
                if ((carried.HomeWorldPosition - tipPos).sqrMagnitude <= seatRadius * seatRadius)
                {
                    screwdriver.AttachedScrew = null;
                    attachedScrewPickedFromDesk = false;
                    carried.AnimateInstall();
                    screwdriver.SendHapticPulse(hapticAmplitude, hapticDuration);
                    SetFeedback($"Dipasang: {carried.DisplayName}");
                    lastScrewTouchTime = Time.unscaledTime;
                    return;
                }
            }

            // Place manually onto the desk outside the laptop footprint (or near the side tray).
            float deskSurfaceY = transform.position.y;
            Vector3 localTip = transform.InverseTransformPoint(tipPos);
            bool outsideLaptop = Mathf.Abs(localTip.x) > 0.20f || Mathf.Abs(localTip.z) > 0.16f;
            bool nearDeskSurface = tipPos.y <= deskSurfaceY + 0.065f && tipPos.y >= deskSurfaceY - 0.10f;
            bool nearTray = removedPartsTray != null && (tipPos - removedPartsTray.position).sqrMagnitude <= 0.18f * 0.18f;

            if ((outsideLaptop && nearDeskSurface) || (outsideLaptop && screwdriver.IsSpinning) || (nearTray && nearDeskSurface))
            {
                Vector3 dropPos = new Vector3(tipPos.x, deskSurfaceY + 0.004f, tipPos.z);
                Transform deskParent = removedPartsTray != null ? removedPartsTray : transform;
                screwdriver.AttachedScrew = null;
                attachedScrewPickedFromDesk = false;
                carried.PlaceOnDeskAt(deskParent, dropPos, transform.rotation);
                screwdriver.SendHapticPulse(hapticAmplitude * 0.8f, hapticDuration);
                SetFeedback($"Ditaruh di meja: {carried.DisplayName}");
                lastScrewTouchTime = Time.unscaledTime;
            }
        }

        private void HandleDesktopPartClick()
        {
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
