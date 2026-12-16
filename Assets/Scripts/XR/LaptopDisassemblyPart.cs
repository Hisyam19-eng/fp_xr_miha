using System;
using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace XRFixIt.XR
{
    /// <summary>Lifecycle state of an individual detachable laptop part or screw.</summary>
    public enum DisassemblyPartState
    {
        Installed,
        Removing,
        AttachedToTool,
        HeldByHand,
        Removed,
        Installing
    }

    /// <summary>
    /// Represents a single screw, connector, cover, or hardware module on the laptop
    /// that can be removed to the side tray and reinstalled back into place.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRSimpleInteractable))]
    public class LaptopDisassemblyPart : MonoBehaviour
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        [Header("Identity & Rules")]
        [SerializeField] private string displayName;
        [SerializeField] private bool requiresScrewdriver;
        [SerializeField] private bool isScrew;
        [SerializeField] private LaptopDisassemblyPart[] removePrerequisites;

        [Header("Animation & Tray")]
        [SerializeField] private float liftDistance = 0.045f;
        [SerializeField] private float animDuration = 0.42f;
        [SerializeField] private float trayScale = 1f;

        [Header("Wiring")]
        [SerializeField] private LaptopDisassemblyManager manager;
        [SerializeField] private XRSimpleInteractable interactable;
        [SerializeField] private Renderer[] partRenderers;

        [Header("Hover Colors")]
        [SerializeField] private Color readyEmissionColor = new Color(0.12f, 0.52f, 0.65f, 1f);
        [SerializeField] private Color lockedEmissionColor = new Color(0.55f, 0.18f, 0.08f, 1f);
        [SerializeField] private float screwHighlightIntensity = 2.8f;
        [SerializeField] private float partHighlightIntensity = 1.4f;
        [SerializeField] private float maxInteractDistance = 0.90f;

        private MaterialPropertyBlock propertyBlock;
        private readonly System.Collections.Generic.List<Material> runtimeMaterials = new System.Collections.Generic.List<Material>();
        private MaxInteractionDistanceFilter distanceFilter;
        private Transform homeParent;
        private Vector3 homeLocalPosition;
        private Quaternion homeLocalRotation;
        private Vector3 homeLocalScale;
        private Quaternion homeWorldRotation;
        private Vector3 homeWorldScale = Vector3.one;
        private Vector3 homeWorldCenter;
        private bool homeCaptured;
        private Coroutine transition;
        private Transform holdingAttach;
        private Quaternion holdRotationOffset = Quaternion.identity;
        private bool isInteractorHovered;
        private bool isToolHovered;
        private bool toolHoverActionable;
        private bool emissionPrepared;

        /// <summary>Current install/remove phase.</summary>
        public DisassemblyPartState State { get; private set; } = DisassemblyPartState.Installed;

        /// <summary>True when the part is fully seated in the laptop.</summary>
        public bool IsInstalled => State == DisassemblyPartState.Installed;

        /// <summary>True when the part is resting in the removed-parts tray or desk.</summary>
        public bool IsRemoved => State == DisassemblyPartState.Removed;

        /// <summary>True while this screw is magnetically stuck to the screwdriver tip.</summary>
        public bool IsAttachedToTool => State == DisassemblyPartState.AttachedToTool;

        /// <summary>True while the player is manually holding this component in their hand/controller.</summary>
        public bool IsHeldByHand => State == DisassemblyPartState.HeldByHand;

        /// <summary>True while animating between laptop, tool, and desk/tray.</summary>
        public bool IsAnimating => State == DisassemblyPartState.Removing || State == DisassemblyPartState.Installing;

        /// <summary>Human-readable part name for status prompts.</summary>
        public string DisplayName => string.IsNullOrEmpty(displayName) ? name : displayName;

        /// <summary>Whether removing/installing this part requires holding the VR screwdriver.</summary>
        public bool RequiresScrewdriver => requiresScrewdriver;

        /// <summary>Whether this part spins like a threaded screw while animating.</summary>
        public bool IsScrew => isScrew;

        /// <summary>Parts that must already be removed before this part can be removed.</summary>
        public LaptopDisassemblyPart[] RemovePrerequisites => removePrerequisites;

        /// <summary>Uniform scale factor applied when parked in the removed-parts tray.</summary>
        public float TrayScale => trayScale;

        /// <summary>Collider belonging to this part.</summary>
        public Collider PartCollider { get; private set; }

        /// <summary>Index slot assigned inside the removed-parts tray (-1 when installed).</summary>
        public int TraySlotIndex { get; set; } = -1;

        /// <summary>True once this part has been swapped/supplied with a fresh replacement component.</summary>
        public bool HasNewReplacement { get; private set; }

        /// <summary>World-space center of this part's visible geometry (falls back to collider/transform).</summary>
        public Vector3 WorldCenter => ComputeVisualBounds(out Bounds b) ? b.center : (PartCollider != null ? PartCollider.bounds.center : transform.position);

        /// <summary>World-space position of this part's original installed visual center on the laptop.</summary>
        public Vector3 HomeWorldPosition => homeCaptured && homeParent != null
            ? homeWorldCenter
            : WorldCenter;

        /// <summary>Original flat world rotation of this part when seated on the laptop.</summary>
        public Quaternion HomeWorldRotation => homeCaptured ? homeWorldRotation : transform.rotation;

        /// <summary>Raised when the part finishes animating into the removed-parts tray.</summary>
        public event Action<LaptopDisassemblyPart> OnRemovedCompleted;

        /// <summary>Raised when the part finishes animating back into its installed slot.</summary>
        public event Action<LaptopDisassemblyPart> OnInstalledCompleted;

        /// <summary>Marks this part as replaced with a new component (e.g. from the cabinet).</summary>
        public void MarkReplacedWithNew(bool replaced = true)
        {
            HasNewReplacement = replaced;
        }

        /// <summary>Immediately restores this part to its installed home pose for a fresh mission.</summary>
        public void ResetToHomeImmediate()
        {
            CaptureHomePose();
            StopTransition();
            holdingAttach = null;
            TraySlotIndex = -1;
            HasNewReplacement = false;
            ClearAllHighlights();

            if (homeParent != null)
            {
                transform.SetParent(homeParent, false);
            }
            transform.localPosition = homeLocalPosition;
            transform.localRotation = homeLocalRotation;
            transform.localScale = homeLocalScale;
            State = DisassemblyPartState.Installed;
        }

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
            if (interactable == null) interactable = GetComponent<XRSimpleInteractable>();
            if (manager == null) manager = GetComponentInParent<LaptopDisassemblyManager>();
            PartCollider = GetComponent<Collider>();
            if (partRenderers == null || partRenderers.Length == 0)
            {
                partRenderers = GetComponentsInChildren<Renderer>(true);
            }
            PrepareEmissionMaterials();
            CaptureHomePose();
            if (interactable != null && maxInteractDistance > 0f)
            {
                distanceFilter = MaxInteractionDistanceFilter.AttachTo(interactable, maxInteractDistance, PartCollider);
            }
        }

        private void OnDestroy()
        {
            MaxInteractionDistanceFilter.DetachFrom(interactable, distanceFilter);
            distanceFilter = null;
            for (int i = 0; i < runtimeMaterials.Count; i++)
            {
                if (runtimeMaterials[i] != null)
                {
                    Destroy(runtimeMaterials[i]);
                }
            }
            runtimeMaterials.Clear();
        }

        private void OnEnable()
        {
            if (interactable == null) return;
            interactable.hoverEntered.AddListener(OnHoverEntered);
            interactable.hoverExited.AddListener(OnHoverExited);
            interactable.selectEntered.AddListener(OnSelectEntered);
            interactable.selectExited.AddListener(OnSelectExited);
        }

        private void OnDisable()
        {
            StopTransition();
            holdingAttach = null;
            ClearAllHighlights();
            if (interactable == null) return;
            interactable.hoverEntered.RemoveListener(OnHoverEntered);
            interactable.hoverExited.RemoveListener(OnHoverExited);
            interactable.selectEntered.RemoveListener(OnSelectEntered);
            interactable.selectExited.RemoveListener(OnSelectExited);
        }

        private void LateUpdate()
        {
            if (State != DisassemblyPartState.HeldByHand || holdingAttach == null) return;

            Quaternion targetRot = holdingAttach.rotation * holdRotationOffset;
            Quaternion nextRot = Quaternion.Slerp(transform.rotation, targetRot, Time.deltaTime * 18f);
            transform.rotation = nextRot;

            Vector3 desiredCenter = holdingAttach.position + holdingAttach.forward * 0.04f;
            Vector3 centerOffset = WorldCenter - transform.position;
            Vector3 targetPivot = desiredCenter - centerOffset;
            Vector3 nextPos = Vector3.Lerp(transform.position, targetPivot, Time.deltaTime * 20f);

            HeldSurfaceCollisionGuard.ResolveHeldObjectPosition(
                transform,
                PartCollider,
                nextPos,
                nextRot,
                out Vector3 clampedPos,
                skinMargin: 0.003f);
            transform.position = clampedPos;
        }

        /// <summary>Updates collider availability (active only while laptop inspection is active).</summary>
        public void SetInteractiveEnabled(bool enabledState)
        {
            if (PartCollider != null)
            {
                PartCollider.enabled = enabledState;
            }
            if (!enabledState)
            {
                ClearAllHighlights();
            }
            else
            {
                RefreshHighlight();
            }
        }

        /// <summary>
        /// Sets or clears hover glow driven by the screwdriver aim pointer/radius.
        /// Never lights up while the part/screw is held, attached to the tool, or animating.
        /// </summary>
        public void SetToolHoverHighlight(bool hovered, bool actionable = true)
        {
            if (isToolHovered == hovered && (!hovered || toolHoverActionable == actionable))
            {
                return;
            }
            isToolHovered = hovered;
            toolHoverActionable = actionable;
            RefreshHighlight();
        }

        /// <summary>Animates lifting this part out of the laptop and placing it flat on the desk at realistic 1:1 scale.</summary>
        public void AnimateRemove(Transform trayRoot, Vector3 deskWorldCenter, float deskSurfaceY)
        {
            if (State != DisassemblyPartState.Installed || trayRoot == null) return;

            CaptureHomePose();
            StopTransition();
            transition = StartCoroutine(RemoveFlatToDeskRoutine(trayRoot, deskWorldCenter, deskSurfaceY));
        }

        /// <summary>Starts manually holding this non-screw component in the player's hand at realistic 1:1 scale.</summary>
        public void BeginManualHold(IXRInteractor interactor)
        {
            if (interactor == null || (State != DisassemblyPartState.Installed && State != DisassemblyPartState.Removed))
            {
                return;
            }

            CaptureHomePose();
            StopTransition();
            ClearAllHighlights();

            Transform attach = interactor.GetAttachTransform(interactable);
            if (attach == null) return;

            holdingAttach = attach;
            transform.SetParent(null, true);
            transform.localScale = homeWorldScale;
            holdRotationOffset = Quaternion.Inverse(attach.rotation) * homeWorldRotation;
            if (HeldSurfaceCollisionGuard.ResolveHeldObjectPosition(
                transform,
                PartCollider,
                transform.position,
                transform.rotation,
                out Vector3 safePos,
                skinMargin: 0.003f))
            {
                transform.position = safePos;
            }
            State = DisassemblyPartState.HeldByHand;
        }

        /// <summary>Ends manual holding and settles the component flat on the desk at realistic 1:1 scale.</summary>
        public void ReleaseManualHoldToDesk(Transform deskParent, Vector3 targetVisualWorldPos, float deskSurfaceY)
        {
            if (State != DisassemblyPartState.HeldByHand || deskParent == null) return;
            holdingAttach = null;
            StopTransition();
            transition = StartCoroutine(PlaceFlatOnDeskRoutine(deskParent, targetVisualWorldPos, deskSurfaceY, notifyRemoved: true));
        }

        /// <summary>Animates returning this part from the desk/tray, hand, or screwdriver tip back into its exact laptop seat.</summary>
        public void AnimateInstall()
        {
            if (State != DisassemblyPartState.Removed &&
                State != DisassemblyPartState.AttachedToTool &&
                State != DisassemblyPartState.HeldByHand)
            {
                return;
            }

            holdingAttach = null;
            StopTransition();
            transition = StartCoroutine(InstallRoutine());
        }

        /// <summary>Unscrews the part and attaches its visible center magnetically to the screwdriver tip at 1:1 scale.</summary>
        public void AnimateAttachToTool(Transform toolTip)
        {
            if (State != DisassemblyPartState.Installed || toolTip == null) return;
            CaptureHomePose();
            StopTransition();
            transition = StartCoroutine(AttachToToolRoutine(toolTip));
        }

        /// <summary>Picks up a removed screw from the tray/desk back onto the screwdriver tip at 1:1 scale.</summary>
        public void PickUpFromDeskToTool(Transform toolTip)
        {
            if (State != DisassemblyPartState.Removed || toolTip == null) return;
            CaptureHomePose();
            StopTransition();
            ClearAllHighlights();
            SetInteractiveEnabled(false);

            State = DisassemblyPartState.AttachedToTool;
            transition = StartCoroutine(PickUpToToolRoutine(toolTip));
        }

        private IEnumerator PickUpToToolRoutine(Transform toolTip)
        {
            transform.SetParent(toolTip, true);
            Vector3 realisticScale = ComputeRealisticLocalScale(toolTip);
            Vector3 startLocalPos = transform.localPosition;
            Quaternion startLocalRot = transform.localRotation;
            Vector3 startLocalScale = transform.localScale;

            Vector3 currentCenterLocal = transform.InverseTransformPoint(WorldCenter);
            Vector3 targetLocalPos = -Vector3.Scale(currentCenterLocal, realisticScale);

            const float pickupDuration = 0.10f;
            for (float elapsed = 0f; elapsed < pickupDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / pickupDuration));
                transform.localPosition = Vector3.Lerp(startLocalPos, targetLocalPos, t);
                transform.localRotation = Quaternion.Slerp(startLocalRot, Quaternion.identity, t);
                transform.localScale = Vector3.Lerp(startLocalScale, realisticScale, t);
                yield return null;
            }

            transform.localRotation = Quaternion.identity;
            transform.localScale = realisticScale;
            AlignVisualCenterTo(toolTip.position);
            transition = null;
        }

        /// <summary>Detaches a screw from the screwdriver tip and seats it flat on the tray/desk at realistic 1:1 scale.</summary>
        public void PlaceOnDeskAt(Transform deskParent, Vector3 targetVisualWorldPos, float surfaceY)
        {
            if (State != DisassemblyPartState.AttachedToTool || deskParent == null) return;
            StopTransition();
            transition = StartCoroutine(PlaceFlatOnDeskRoutine(deskParent, targetVisualWorldPos, surfaceY, notifyRemoved: true));
        }

        private IEnumerator RemoveFlatToDeskRoutine(Transform deskParent, Vector3 deskWorldCenter, float deskSurfaceY)
        {
            State = DisassemblyPartState.Removing;
            ClearAllHighlights();

            Vector3 startPos = transform.position;
            Quaternion startRot = transform.rotation;
            Vector3 liftedPos = startPos + Vector3.up * liftDistance;

            float liftPhaseDuration = Mathf.Max(0.08f, animDuration * 0.45f);
            for (float elapsed = 0f; elapsed < liftPhaseDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / liftPhaseDuration));
                transform.position = Vector3.Lerp(startPos, liftedPos, t);
                if (isScrew)
                {
                    transform.rotation = startRot * Quaternion.AngleAxis(-540f * t, Vector3.up);
                }
                yield return null;
            }

            yield return PlaceFlatOnDeskRoutine(deskParent, deskWorldCenter, deskSurfaceY, notifyRemoved: true);
        }

        private IEnumerator InstallRoutine()
        {
            State = DisassemblyPartState.Installing;
            ClearAllHighlights();

            transform.SetParent(homeParent, true);
            Vector3 startLocalPos = transform.localPosition;
            Quaternion startLocalRot = transform.localRotation;
            Vector3 startLocalScale = transform.localScale;
            Vector3 approachLocalPos = homeLocalPosition + Vector3.up * (liftDistance * 0.6f);

            float moveDuration = Mathf.Max(0.1f, animDuration * 0.55f);
            for (float elapsed = 0f; elapsed < moveDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / moveDuration));
                transform.localPosition = Vector3.Lerp(startLocalPos, approachLocalPos, t);
                transform.localRotation = Quaternion.Slerp(startLocalRot, homeLocalRotation, t);
                transform.localScale = Vector3.Lerp(startLocalScale, homeLocalScale, t);
                yield return null;
            }

            float seatDuration = Mathf.Max(0.08f, animDuration * 0.45f);
            for (float elapsed = 0f; elapsed < seatDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / seatDuration));
                transform.localPosition = Vector3.Lerp(approachLocalPos, homeLocalPosition, t);
                transform.localRotation = isScrew
                    ? homeLocalRotation * Quaternion.AngleAxis(540f * (1f - t), Vector3.up)
                    : homeLocalRotation;
                yield return null;
            }

            transform.localPosition = homeLocalPosition;
            transform.localRotation = homeLocalRotation;
            transform.localScale = homeLocalScale;
            SetInteractiveEnabled(true);
            State = DisassemblyPartState.Installed;
            transition = null;
            OnInstalledCompleted?.Invoke(this);
        }

        private IEnumerator AttachToToolRoutine(Transform toolTip)
        {
            State = DisassemblyPartState.Removing;
            ClearAllHighlights();
            SetInteractiveEnabled(false);

            Vector3 startPos = transform.position;
            Quaternion startRot = transform.rotation;
            Vector3 liftedPos = startPos + Vector3.up * (liftDistance * 0.65f);

            float spinDuration = Mathf.Max(0.10f, animDuration * 0.45f);
            for (float elapsed = 0f; elapsed < spinDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / spinDuration));
                transform.position = Vector3.Lerp(startPos, liftedPos, t);
                if (isScrew)
                {
                    transform.rotation = startRot * Quaternion.AngleAxis(-540f * t, Vector3.up);
                }
                yield return null;
            }

            transform.SetParent(toolTip, true);
            Vector3 realisticScale = ComputeRealisticLocalScale(toolTip);
            Vector3 snapStartLocalPos = transform.localPosition;
            Quaternion snapStartLocalRot = transform.localRotation;
            Vector3 snapStartScale = transform.localScale;

            // Compute exact local target so the screw's visible center sits dead-center on toolTip.
            Vector3 currentCenterLocal = transform.InverseTransformPoint(WorldCenter);
            Vector3 targetLocalPos = -Vector3.Scale(currentCenterLocal, realisticScale);

            const float snapDuration = 0.12f;
            for (float elapsed = 0f; elapsed < snapDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / snapDuration));
                transform.localPosition = Vector3.Lerp(snapStartLocalPos, targetLocalPos, t);
                transform.localRotation = Quaternion.Slerp(snapStartLocalRot, Quaternion.identity, t);
                transform.localScale = Vector3.Lerp(snapStartScale, realisticScale, t);
                yield return null;
            }

            transform.localRotation = Quaternion.identity;
            transform.localScale = realisticScale;
            AlignVisualCenterTo(toolTip.position);
            State = DisassemblyPartState.AttachedToTool;
            transition = null;
        }

        private IEnumerator PlaceFlatOnDeskRoutine(Transform deskParent, Vector3 targetVisualWorldPos, float surfaceY, bool notifyRemoved)
        {
            State = DisassemblyPartState.Removing;
            transform.SetParent(deskParent, true);

            Vector3 startPos = transform.position;
            Quaternion startRot = transform.rotation;
            Vector3 startScale = transform.localScale;
            Vector3 targetLocalScale = ComputeRealisticLocalScale(deskParent);

            // Compute exact flat seated pivot position so the part's visible bottom sits flush on surfaceY (never sunken!).
            transform.rotation = homeWorldRotation;
            transform.localScale = targetLocalScale;
            Vector3 targetPivotPos = ComputeFlushWorldPivot(targetVisualWorldPos, surfaceY);

            // Restore start pose before smoothly interpolating.
            transform.position = startPos;
            transform.rotation = startRot;
            transform.localScale = startScale;

            const float dropDuration = 0.16f;
            for (float elapsed = 0f; elapsed < dropDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / dropDuration));
                transform.position = Vector3.Lerp(startPos, targetPivotPos, t);
                transform.rotation = Quaternion.Slerp(startRot, homeWorldRotation, t);
                transform.localScale = Vector3.Lerp(startScale, targetLocalScale, t);
                yield return null;
            }

            transform.position = targetPivotPos;
            transform.rotation = homeWorldRotation;
            transform.localScale = targetLocalScale;
            SetInteractiveEnabled(true);
            State = DisassemblyPartState.Removed;
            transition = null;
            if (notifyRemoved)
            {
                OnRemovedCompleted?.Invoke(this);
            }
        }

        private void CaptureHomePose()
        {
            if (homeCaptured) return;
            homeParent = transform.parent;
            homeLocalPosition = transform.localPosition;
            homeLocalRotation = transform.localRotation;
            homeLocalScale = transform.localScale;
            homeWorldRotation = transform.rotation;
            homeWorldScale = transform.lossyScale;
            homeWorldCenter = WorldCenter;
            homeCaptured = true;
        }

        private Vector3 ComputeRealisticLocalScale(Transform newParent)
        {
            Vector3 parentScale = newParent != null ? newParent.lossyScale : Vector3.one;
            return new Vector3(
                homeWorldScale.x / Mathf.Max(0.0001f, Mathf.Abs(parentScale.x)),
                homeWorldScale.y / Mathf.Max(0.0001f, Mathf.Abs(parentScale.y)),
                homeWorldScale.z / Mathf.Max(0.0001f, Mathf.Abs(parentScale.z)));
        }

        private void AlignVisualCenterTo(Vector3 desiredWorldCenter)
        {
            Vector3 offset = WorldCenter - transform.position;
            transform.position = desiredWorldCenter - offset;
        }

        private Vector3 ComputeFlushWorldPivot(Vector3 desiredVisualWorldCenter, float surfaceY)
        {
            if (ComputeVisualBounds(out Bounds b))
            {
                Vector3 centerOffset = b.center - transform.position;
                float bottomBelowPivot = transform.position.y - b.min.y;
                return new Vector3(
                    desiredVisualWorldCenter.x - centerOffset.x,
                    surfaceY + bottomBelowPivot + 0.0015f,
                    desiredVisualWorldCenter.z - centerOffset.z);
            }

            return new Vector3(desiredVisualWorldCenter.x, surfaceY + 0.004f, desiredVisualWorldCenter.z);
        }

        private bool ComputeVisualBounds(out Bounds combined)
        {
            combined = default;
            bool hasBounds = false;
            if (partRenderers != null)
            {
                for (int i = 0; i < partRenderers.Length; i++)
                {
                    Renderer r = partRenderers[i];
                    if (r == null) continue;
                    if (!hasBounds)
                    {
                        combined = r.bounds;
                        hasBounds = true;
                    }
                    else
                    {
                        combined.Encapsulate(r.bounds);
                    }
                }
            }
            if (!hasBounds && PartCollider != null)
            {
                combined = PartCollider.bounds;
                hasBounds = true;
            }
            return hasBounds;
        }

        private void StopTransition()
        {
            if (transition != null)
            {
                StopCoroutine(transition);
                transition = null;
            }
        }

        private void OnHoverEntered(HoverEnterEventArgs args)
        {
            isInteractorHovered = true;
            RefreshHighlight();
        }

        private void OnHoverExited(HoverExitEventArgs args)
        {
            if (interactable == null || !interactable.isHovered)
            {
                isInteractorHovered = false;
                RefreshHighlight();
            }
        }

        private void OnSelectEntered(SelectEnterEventArgs args)
        {
            if (manager == null) return;
            if (!isScrew)
            {
                manager.TryBeginHoldPart(this, args.interactorObject);
            }
            else
            {
                manager.TryInteract(this, args.interactorObject);
            }
        }

        private void OnSelectExited(SelectExitEventArgs args)
        {
            if (manager != null && State == DisassemblyPartState.HeldByHand)
            {
                manager.TryReleaseHeldPart(this);
            }
        }

        private void ClearAllHighlights()
        {
            isInteractorHovered = false;
            isToolHovered = false;
            SetEmission(Color.black);
        }

        private void RefreshHighlight()
        {
            if (IsAnimating || IsAttachedToTool || IsHeldByHand || (PartCollider != null && !PartCollider.enabled))
            {
                SetEmission(Color.black);
                return;
            }

            float intensity = isScrew ? screwHighlightIntensity : partHighlightIntensity;

            if (isToolHovered)
            {
                Color baseColor = toolHoverActionable ? readyEmissionColor : lockedEmissionColor;
                SetEmission(baseColor * intensity);
                return;
            }

            if (isInteractorHovered && manager != null)
            {
                bool actionable = State == DisassemblyPartState.Installed
                    ? manager.CanRemove(this)
                    : manager.CanInstall(this);
                Color baseColor = actionable ? readyEmissionColor : lockedEmissionColor;
                SetEmission(baseColor * intensity);
                return;
            }

            SetEmission(Color.black);
        }

        /// <summary>
        /// Clones FBX/shared materials into runtime instances with the URP _EMISSION keyword enabled
        /// so MaterialPropertyBlock _EmissionColor changes produce a clear glow without mutating shared assets.
        /// </summary>
        private void PrepareEmissionMaterials()
        {
            if (emissionPrepared || partRenderers == null) return;
            emissionPrepared = true;

            for (int i = 0; i < partRenderers.Length; i++)
            {
                Renderer r = partRenderers[i];
                if (r == null) continue;

                Material[] shared = r.sharedMaterials;
                if (shared == null || shared.Length == 0) continue;

                bool needsClone = false;
                for (int m = 0; m < shared.Length; m++)
                {
                    if (shared[m] != null && !shared[m].IsKeywordEnabled("_EMISSION"))
                    {
                        needsClone = true;
                        break;
                    }
                }

                if (!needsClone) continue;

                Material[] instances = new Material[shared.Length];
                for (int m = 0; m < shared.Length; m++)
                {
                    Material src = shared[m];
                    if (src == null) continue;

                    Material clone = new Material(src) { hideFlags = HideFlags.HideAndDontSave };
                    clone.EnableKeyword("_EMISSION");
                    if (clone.HasProperty(EmissionColorId))
                    {
                        clone.SetColor(EmissionColorId, Color.black);
                    }
                    clone.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                    instances[m] = clone;
                    runtimeMaterials.Add(clone);
                }

                r.sharedMaterials = instances;
            }
        }

        private void SetEmission(Color emission)
        {
            if (partRenderers == null || propertyBlock == null) return;
            PrepareEmissionMaterials();
            for (int i = 0; i < partRenderers.Length; i++)
            {
                Renderer r = partRenderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(propertyBlock);
                propertyBlock.SetColor(EmissionColorId, emission);
                r.SetPropertyBlock(propertyBlock);
            }
        }
    }
}
