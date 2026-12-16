using System;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using XRFixIt.Gameplay;
using XRFixIt.Story;

namespace XRFixIt.XR
{
    /// <summary>Category of replacement component stored inside the interactive cabinet.</summary>
    public enum SparePartType
    {
        Battery,
        Ram,
        ThermalPaste,
        Other
    }

    /// <summary>
    /// Interactive spare part stored in the cabinet (Battery, RAM, Thermal Paste Syringe, etc.).
    /// Can be grabbed in VR (XRGrabInteractable) or picked up on Desktop (left-click), carried to
    /// the laptop to snap/apply for the active mission, or returned to its shelf spot.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRGrabInteractable))]
    [RequireComponent(typeof(Rigidbody))]
    public class SparePartItem : MonoBehaviour
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly List<SparePartItem> RegisteredItems = new List<SparePartItem>();

        /// <summary>All currently active spare part items in the scene.</summary>
        public static IReadOnlyList<SparePartItem> ActiveItems => RegisteredItems;

        /// <summary>Currently carried spare part in non-VR Desktop mode (if any).</summary>
        public static SparePartItem ActiveDesktopHeldItem { get; private set; }

        /// <summary>Returns any spare part currently held in VR or Desktop mode, or null.</summary>
        public static SparePartItem GetCurrentlyHeldItem()
        {
            if (ActiveDesktopHeldItem != null && !ActiveDesktopHeldItem.isConsumed)
            {
                return ActiveDesktopHeldItem;
            }
            for (int i = 0; i < RegisteredItems.Count; i++)
            {
                SparePartItem item = RegisteredItems[i];
                if (item != null && !item.isConsumed && item.IsHeld)
                {
                    return item;
                }
            }
            return null;
        }

        /// <summary>Finds an available (unconsumed) spare part of the requested type on the cabinet shelves.</summary>
        public static SparePartItem FindAvailableByType(SparePartType type)
        {
            for (int i = 0; i < RegisteredItems.Count; i++)
            {
                SparePartItem item = RegisteredItems[i];
                if (item != null && !item.isConsumed && item.partType == type)
                {
                    return item;
                }
            }
            return null;
        }

        /// <summary>Raised whenever any spare part is picked up, returned, or applied (used by Miha guidance).</summary>
        public static event Action<SparePartItem> OnAnyItemStateChanged;

        [Header("Identity")]
        [SerializeField] private SparePartType partType = SparePartType.Other;
        [SerializeField] private string displayName = "Komponen Cadangan";
        [SerializeField] private bool consumeOnInstall = true;

        [Header("References (Auto-resolved if empty)")]
        [SerializeField] private MissionManager missionManager;
        [SerializeField] private LaptopDisassemblyManager disassemblyManager;
        [SerializeField] private ThermalPasteZone thermalPasteZone;
        [SerializeField] private XRGrabInteractable grabInteractable;
        [SerializeField] private Rigidbody itemRigidbody;
        [SerializeField] private Renderer[] itemRenderers;

        [Header("Snap & Interaction")]
        [SerializeField] private float laptopApplyRadius = 0.28f;
        [SerializeField] private float maxGrabDistance = 1.05f;
        [SerializeField] private float desktopInteractDistance = 1.8f;
        [SerializeField] private Vector3 desktopHoldOffset = new Vector3(0.22f, -0.18f, 0.45f);
        [SerializeField] private Vector3 inspectHoldOffset = new Vector3(0.10f, -0.08f, 0.22f);
        [SerializeField] private Color hoverEmissionColor = new Color(0.15f, 0.58f, 0.42f, 1f);
        [SerializeField] private float hapticAmplitude = 0.28f;
        [SerializeField] private float hapticDuration = 0.06f;

        [Header("Shelf Return Safety")]
        [SerializeField] private float minWorldY = 0.05f;
        [SerializeField] private float maxDistanceFromShelf = 4.5f;

        private Transform shelfParent;
        private Vector3 shelfLocalPosition;
        private Quaternion shelfLocalRotation;
        private Vector3 shelfLocalScale;
        private Vector3 shelfWorldPosition;
        private bool shelfPoseCaptured;
        private bool isDesktopHeld;
        private bool isConsumed;
        private bool desktopClickStartedOnItem;
        private float desktopDragDistance;
        private float lastAttemptFeedbackTime = -10f;
        private MaterialPropertyBlock propertyBlock;
        private Collider[] itemColliders;
        private Collider primaryCollider;
        private SurfaceClampingGrabTransformer surfaceClampTransformer;
        private MaxInteractionDistanceFilter distanceFilter;
        private XROrigin xrOrigin;
        private StorySequenceController story;
        private LaptopTopDownInspectController inspectController;

        /// <summary>Type of spare part represented by this item.</summary>
        public SparePartType PartType => partType;

        /// <summary>Human-readable label for HUD feedback.</summary>
        public string DisplayName => string.IsNullOrEmpty(displayName) ? name : displayName;

        /// <summary>True when held by either a VR interactor or Desktop carry mode.</summary>
        public bool IsHeld => (grabInteractable != null && grabInteractable.isSelected) || isDesktopHeld;

        /// <summary>True after this spare part has been installed/consumed into the laptop.</summary>
        public bool IsConsumed => isConsumed;

        /// <summary>World-space center of this spare part (for Miha guidance marker).</summary>
        public Vector3 WorldCenter
        {
            get
            {
                if (itemColliders != null && itemColliders.Length > 0 && itemColliders[0] != null)
                {
                    return itemColliders[0].bounds.center;
                }
                return transform.position;
            }
        }

        /// <summary>Raised when this spare part is successfully applied/installed onto the laptop.</summary>
        public event Action<SparePartItem> OnAppliedToLaptop;

        private bool CanInteract => !PauseMenu.IsOpen && (story == null || story.CanUseWorkbench);

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
            if (grabInteractable == null) grabInteractable = GetComponent<XRGrabInteractable>();
            if (itemRigidbody == null) itemRigidbody = GetComponent<Rigidbody>();
            if (itemRenderers == null || itemRenderers.Length == 0)
            {
                itemRenderers = GetComponentsInChildren<Renderer>(true);
            }
            itemColliders = GetComponentsInChildren<Collider>(true);
            primaryCollider = (itemColliders != null && itemColliders.Length > 0) ? itemColliders[0] : GetComponent<Collider>();

            ResolveSceneReferences();
            CaptureShelfPose();
        }

        private void Start()
        {
            ResolveSceneReferences();
            CaptureShelfPose();
            ParkOnShelfKinematic();
            ConfigureAntiClippingPhysics();
        }

        private void OnDestroy()
        {
            if (grabInteractable != null && surfaceClampTransformer != null)
            {
                grabInteractable.RemoveSingleGrabTransformer(surfaceClampTransformer);
                grabInteractable.RemoveMultipleGrabTransformer(surfaceClampTransformer);
                surfaceClampTransformer = null;
            }
            MaxInteractionDistanceFilter.DetachFrom(grabInteractable, distanceFilter);
            distanceFilter = null;
        }

        private void OnEnable()
        {
            if (!RegisteredItems.Contains(this)) RegisteredItems.Add(this);
            if (grabInteractable != null)
            {
                grabInteractable.hoverEntered.AddListener(OnHoverEntered);
                grabInteractable.hoverExited.AddListener(OnHoverExited);
                grabInteractable.selectEntered.AddListener(OnSelectEntered);
                grabInteractable.selectExited.AddListener(OnSelectExited);
            }

            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();
            if (missionManager != null)
            {
                missionManager.OnMissionStarted += HandleMissionStarted;
            }
        }

        private void OnDisable()
        {
            RegisteredItems.Remove(this);
            SetHighlight(false);
            if (isDesktopHeld && ActiveDesktopHeldItem == this)
            {
                ActiveDesktopHeldItem = null;
                isDesktopHeld = false;
            }

            if (grabInteractable != null)
            {
                grabInteractable.hoverEntered.RemoveListener(OnHoverEntered);
                grabInteractable.hoverExited.RemoveListener(OnHoverExited);
                grabInteractable.selectEntered.RemoveListener(OnSelectEntered);
                grabInteractable.selectExited.RemoveListener(OnSelectExited);
            }

            if (missionManager != null)
            {
                missionManager.OnMissionStarted -= HandleMissionStarted;
            }
        }

        private void Update()
        {
            if (isConsumed) return;

            if (PauseMenu.IsOpen)
            {
                desktopClickStartedOnItem = false;
                return;
            }

            if (isDesktopHeld)
            {
                UpdateDesktopHeldPose();
                if (CanInteract)
                {
                    HandleDesktopHeldActions();
                }
                return;
            }

            if (grabInteractable != null && grabInteractable.isSelected)
            {
                if (CanInteract)
                {
                    CheckProximityApplyToLaptop();
                }
                return;
            }

            if (CanInteract && !DesktopFallbackLocomotion.IsXRDisplayActive())
            {
                HandleDesktopPickupClick();
            }

            if (shelfPoseCaptured && !IsHeld)
            {
                bool fellTooLow = transform.position.y < minWorldY;
                bool driftedTooFar = (transform.position - shelfWorldPosition).sqrMagnitude > maxDistanceFromShelf * maxDistanceFromShelf;
                if (fellTooLow || driftedTooFar)
                {
                    ReturnToShelf();
                }
            }
        }

        /// <summary>Restores this spare part back onto its original shelf position inside the cabinet.</summary>
        public void ReturnToShelf()
        {
            if (!shelfPoseCaptured) return;

            bool wasHeld = isDesktopHeld;
            ReleaseDesktopHold();
            isConsumed = false;
            SetVisualsAndCollidersActive(true);

            transform.SetParent(shelfParent, false);
            transform.localPosition = shelfLocalPosition;
            transform.localRotation = shelfLocalRotation;
            transform.localScale = shelfLocalScale;
            ParkOnShelfKinematic();

            if (wasHeld) OnAnyItemStateChanged?.Invoke(this);
        }

        /// <summary>Attempts to apply/install this spare part to the laptop if the laptop is ready.</summary>
        public bool TryApplyToLaptop(IXRInteractor interactor = null)
        {
            ResolveSceneReferences();
            if (!CanInteract || disassemblyManager == null || isConsumed) return false;

            switch (partType)
            {
                case SparePartType.Battery:
                    return TryApplyReplacementPart("Baterai", () => missionManager != null && missionManager.NotifyNewBatterySupplied(), interactor);

                case SparePartType.Ram:
                    return TryApplyReplacementPart("Modul RAM", () => missionManager != null && missionManager.NotifyNewRamSupplied(), interactor);

                case SparePartType.ThermalPaste:
                    return TryApplyThermalPaste(interactor);

                default:
                    return false;
            }
        }

        private bool TryApplyReplacementPart(string targetPartName, Func<bool> notifyMission, IXRInteractor interactor)
        {
            LaptopDisassemblyPart laptopPart = disassemblyManager.FindPartByName(targetPartName);
            if (laptopPart == null) return false;

            if (!laptopPart.IsRemoved)
            {
                ShowThrottledFeedback($"Lepas {targetPartName} lama dari laptop terlebih dahulu.");
                return false;
            }

            bool missionAccepted = notifyMission != null && notifyMission();
            if (!missionAccepted)
            {
                if (missionManager != null && missionManager.Status == MissionStatus.InProgress)
                {
                    ShowThrottledFeedback($"Misi aktif bukan mengganti {targetPartName}.");
                    return false;
                }
                laptopPart.MarkReplacedWithNew(true);
            }

            if (disassemblyManager.CanInstall(laptopPart, out _))
            {
                disassemblyManager.TryInteract(laptopPart, interactor);
            }

            disassemblyManager.ShowFeedback($"{DisplayName} dipasang ke laptop!");
            SendHaptic(interactor);
            OnAppliedToLaptop?.Invoke(this);

            if (consumeOnInstall)
            {
                ConsumeItem();
            }
            else
            {
                ReturnToShelf();
            }
            OnAnyItemStateChanged?.Invoke(this);
            return true;
        }

        private bool TryApplyThermalPaste(IXRInteractor interactor)
        {
            if (thermalPasteZone == null) return false;

            if (!thermalPasteZone.IsCpuExposed())
            {
                ShowThrottledFeedback("Lepas Modul Cooling & Heatsink terlebih dahulu.");
                return false;
            }

            if (thermalPasteZone.State == ThermalPasteState.OldPaste)
            {
                ShowThrottledFeedback("Bersihkan pasta termal lama pada area CPU dulu (klik area CPU).");
                return false;
            }

            if (thermalPasteZone.State == ThermalPasteState.FreshPasteApplied)
            {
                ShowThrottledFeedback("Pasta termal baru sudah dioleskan. Pasang kembali Heatsink.");
                return false;
            }

            if (!thermalPasteZone.ApplyFreshPaste())
            {
                return false;
            }

            disassemblyManager.ShowFeedback("Pasta termal baru berhasil dioleskan ke CPU!");
            SendHaptic(interactor);
            OnAppliedToLaptop?.Invoke(this);
            ReturnToShelf();
            OnAnyItemStateChanged?.Invoke(this);
            return true;
        }

        private void CheckProximityApplyToLaptop()
        {
            Vector3 targetPos = GetLaptopTargetPosition();
            if ((transform.position - targetPos).sqrMagnitude <= laptopApplyRadius * laptopApplyRadius)
            {
                IXRInteractor interactor = grabInteractable != null && grabInteractable.interactorsSelecting.Count > 0
                    ? grabInteractable.interactorsSelecting[0]
                    : null;
                TryApplyToLaptop(interactor);
            }
        }

        private Vector3 GetLaptopTargetPosition()
        {
            ResolveSceneReferences();
            if (disassemblyManager != null)
            {
                if (partType == SparePartType.ThermalPaste && thermalPasteZone != null)
                {
                    return thermalPasteZone.InteractionWorldPosition;
                }
                return disassemblyManager.transform.position;
            }
            return Vector3.zero;
        }

        private void HandleDesktopPickupClick()
        {
            if (ActiveDesktopHeldItem != null) return;

            Mouse mouse = Mouse.current;
            if (mouse == null) return;

            if (mouse.leftButton.wasPressedThisFrame)
            {
                desktopClickStartedOnItem = !IsPointerOverUi() && IsRayHittingThisItem(mouse.position.ReadValue());
                desktopDragDistance = 0f;
            }
            else if (mouse.leftButton.isPressed && desktopClickStartedOnItem)
            {
                desktopDragDistance += mouse.delta.ReadValue().magnitude;
            }
            else if (mouse.leftButton.wasReleasedThisFrame)
            {
                bool wasClick = desktopClickStartedOnItem && desktopDragDistance < 6f;
                desktopClickStartedOnItem = false;
                if (wasClick && IsRayHittingThisItem(mouse.position.ReadValue()))
                {
                    BeginDesktopHold();
                }
            }
        }

        private void BeginDesktopHold()
        {
            isDesktopHeld = true;
            ActiveDesktopHeldItem = this;
            transform.SetParent(null, true);
            if (itemRigidbody != null)
            {
                itemRigidbody.isKinematic = true;
                itemRigidbody.useGravity = false;
            }
            SetCollidersEnabled(false);
            disassemblyManager?.ShowFeedback($"Membawa {DisplayName}. Klik laptop untuk memasang atau tekan R untuk mengembalikan.");
            OnAnyItemStateChanged?.Invoke(this);
        }

        private void ReleaseDesktopHold()
        {
            if (!isDesktopHeld) return;
            isDesktopHeld = false;
            if (ActiveDesktopHeldItem == this)
            {
                ActiveDesktopHeldItem = null;
            }
            SetCollidersEnabled(true);
        }

        private void UpdateDesktopHeldPose()
        {
            Camera cam = ResolveCamera();
            if (cam == null) return;

            bool inspecting = inspectController != null && inspectController.IsInspecting;
            Vector3 offset = inspecting ? inspectHoldOffset : desktopHoldOffset;
            Transform camT = cam.transform;
            Vector3 desiredPos = camT.TransformPoint(offset);
            Quaternion desiredRot = camT.rotation * Quaternion.Euler(10f, -25f, 0f);
            Quaternion nextRot = Quaternion.Slerp(transform.rotation, desiredRot, Time.deltaTime * 16f);
            transform.rotation = nextRot;

            Vector3 nextPos = Vector3.Lerp(transform.position, desiredPos, Time.deltaTime * 16f);
            HeldSurfaceCollisionGuard.ResolveHeldObjectPosition(
                transform,
                primaryCollider,
                nextPos,
                nextRot,
                out Vector3 clampedPos,
                skinMargin: 0.003f);
            transform.position = clampedPos;
        }

        private void HandleDesktopHeldActions()
        {
            Keyboard kb = Keyboard.current;
            if (kb != null && kb.rKey.wasPressedThisFrame)
            {
                ReturnToShelf();
                disassemblyManager?.ShowFeedback($"{DisplayName} dikembalikan ke lemari.");
                return;
            }

            Mouse mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame || IsPointerOverUi()) return;

            Camera cam = ResolveCamera();
            if (cam == null) return;

            Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            if (!Physics.Raycast(ray, out RaycastHit hit, desktopInteractDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide))
            {
                return;
            }

            if (disassemblyManager != null && (hit.transform == disassemblyManager.transform || hit.transform.IsChildOf(disassemblyManager.transform)))
            {
                TryApplyToLaptop();
                return;
            }

            if (shelfParent != null && (hit.transform == shelfParent || hit.transform.IsChildOf(shelfParent)))
            {
                ReturnToShelf();
                disassemblyManager?.ShowFeedback($"{DisplayName} dikembalikan ke lemari.");
            }
        }

        private void ConsumeItem()
        {
            ReleaseDesktopHold();
            isConsumed = true;
            SetVisualsAndCollidersActive(false);
            transform.SetParent(shelfParent, false);
            transform.localPosition = shelfLocalPosition;
            transform.localRotation = shelfLocalRotation;
            ParkOnShelfKinematic();
        }

        private void HandleMissionStarted(RepairMissionDefinition _)
        {
            ReturnToShelf();
        }

        private void CaptureShelfPose()
        {
            if (shelfPoseCaptured) return;
            shelfParent = transform.parent;
            shelfLocalPosition = transform.localPosition;
            shelfLocalRotation = transform.localRotation;
            shelfLocalScale = transform.localScale;
            shelfWorldPosition = transform.position;
            shelfPoseCaptured = true;
        }

        private void ParkOnShelfKinematic()
        {
            if (itemRigidbody == null) return;
            if (!itemRigidbody.isKinematic)
            {
                itemRigidbody.linearVelocity = Vector3.zero;
                itemRigidbody.angularVelocity = Vector3.zero;
            }
            itemRigidbody.useGravity = false;
            itemRigidbody.isKinematic = true;
        }

        private void ResolveSceneReferences()
        {
            if (missionManager == null) missionManager = FindAnyObjectByType<MissionManager>();
            if (disassemblyManager == null) disassemblyManager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (thermalPasteZone == null) thermalPasteZone = FindAnyObjectByType<ThermalPasteZone>();
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            if (story == null) story = FindAnyObjectByType<StorySequenceController>();
            if (inspectController == null) inspectController = FindAnyObjectByType<LaptopTopDownInspectController>();
        }

        private Camera ResolveCamera()
        {
            if (xrOrigin != null && xrOrigin.Camera != null) return xrOrigin.Camera;
            return Camera.main;
        }

        private bool IsRayHittingThisItem(Vector2 screenPos)
        {
            Camera cam = ResolveCamera();
            if (cam == null) return false;

            Ray ray = cam.ScreenPointToRay(screenPos);
            if (!Physics.Raycast(ray, out RaycastHit hit, desktopInteractDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            return hit.transform == transform || hit.transform.IsChildOf(transform);
        }

        private static bool IsPointerOverUi()
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }

        private void ShowThrottledFeedback(string msg)
        {
            if (Time.unscaledTime - lastAttemptFeedbackTime < 1.2f) return;
            lastAttemptFeedbackTime = Time.unscaledTime;
            disassemblyManager?.ShowFeedback(msg);
        }

        private void OnHoverEntered(HoverEnterEventArgs args)
        {
            if (CanInteract && !IsHeld) SetHighlight(true);
        }

        private void OnHoverExited(HoverExitEventArgs args)
        {
            if (grabInteractable == null || !grabInteractable.isHovered)
            {
                SetHighlight(false);
            }
        }

        private void OnSelectEntered(SelectEnterEventArgs args)
        {
            SetHighlight(false);
            SendHaptic(args.interactorObject);
            disassemblyManager?.ShowFeedback($"Mengambil {DisplayName}. Dekatkan ke laptop untuk memasang.");
            OnAnyItemStateChanged?.Invoke(this);
        }

        private void OnSelectExited(SelectExitEventArgs args)
        {
            if (isConsumed) return;

            Vector3 targetPos = GetLaptopTargetPosition();
            if (CanInteract && (transform.position - targetPos).sqrMagnitude <= (laptopApplyRadius * 1.25f) * (laptopApplyRadius * 1.25f))
            {
                if (TryApplyToLaptop(args.interactorObject))
                {
                    return;
                }
            }

            if (shelfPoseCaptured && (transform.position - shelfWorldPosition).sqrMagnitude <= 0.35f * 0.35f)
            {
                ReturnToShelf();
                OnAnyItemStateChanged?.Invoke(this);
                return;
            }

            if (itemRigidbody != null)
            {
                HeldSurfaceCollisionGuard.DepenetrateRigidbodyIfNeeded(itemRigidbody, primaryCollider, 0.0025f);
                itemRigidbody.isKinematic = false;
                itemRigidbody.useGravity = true;
            }
            OnAnyItemStateChanged?.Invoke(this);
        }

        private void ConfigureAntiClippingPhysics()
        {
            if (itemRigidbody != null)
            {
                itemRigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                itemRigidbody.interpolation = RigidbodyInterpolation.Interpolate;
                itemRigidbody.solverIterations = Mathf.Max(itemRigidbody.solverIterations, 12);
                itemRigidbody.solverVelocityIterations = Mathf.Max(itemRigidbody.solverVelocityIterations, 4);
            }

            if (grabInteractable != null)
            {
                grabInteractable.limitLinearVelocity = true;
                grabInteractable.maxLinearVelocityDelta = 9f;
                grabInteractable.limitAngularVelocity = true;
                grabInteractable.maxAngularVelocityDelta = 18f;

                if (surfaceClampTransformer == null)
                {
                    surfaceClampTransformer = SurfaceClampingGrabTransformer.AttachTo(grabInteractable, primaryCollider, 0.0025f);
                }
                if (distanceFilter == null && maxGrabDistance > 0f)
                {
                    distanceFilter = MaxInteractionDistanceFilter.AttachTo(grabInteractable, maxGrabDistance, primaryCollider);
                }
            }
        }

        private void SendHaptic(IXRInteractor interactor)
        {
            if (interactor is XRBaseInputInteractor inputInteractor)
            {
                inputInteractor.SendHapticImpulse(hapticAmplitude, hapticDuration);
            }
        }

        private void SetVisualsAndCollidersActive(bool active)
        {
            if (itemRenderers != null)
            {
                for (int i = 0; i < itemRenderers.Length; i++)
                {
                    if (itemRenderers[i] != null) itemRenderers[i].enabled = active;
                }
            }
            SetCollidersEnabled(active);
        }

        private void SetCollidersEnabled(bool enabledState)
        {
            if (itemColliders == null) return;
            for (int i = 0; i < itemColliders.Length; i++)
            {
                if (itemColliders[i] != null) itemColliders[i].enabled = enabledState;
            }
        }

        private void SetHighlight(bool highlighted)
        {
            if (itemRenderers == null || propertyBlock == null) return;

            Color emission = highlighted ? hoverEmissionColor : Color.black;
            for (int i = 0; i < itemRenderers.Length; i++)
            {
                Renderer r = itemRenderers[i];
                if (r == null) continue;

                r.GetPropertyBlock(propertyBlock);
                propertyBlock.SetColor(EmissionColorId, emission);
                r.SetPropertyBlock(propertyBlock);
            }
        }
    }
}
