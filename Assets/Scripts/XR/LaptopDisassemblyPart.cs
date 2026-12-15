using System;
using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace XRFixIt.XR
{
    /// <summary>Lifecycle state of an individual detachable laptop part or screw.</summary>
    public enum DisassemblyPartState
    {
        Installed,
        Removing,
        AttachedToTool,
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

        private MaterialPropertyBlock propertyBlock;
        private Transform homeParent;
        private Vector3 homeLocalPosition;
        private Quaternion homeLocalRotation;
        private Vector3 homeLocalScale;
        private bool homeCaptured;
        private Coroutine transition;

        /// <summary>Current install/remove phase.</summary>
        public DisassemblyPartState State { get; private set; } = DisassemblyPartState.Installed;

        /// <summary>True when the part is fully seated in the laptop.</summary>
        public bool IsInstalled => State == DisassemblyPartState.Installed;

        /// <summary>True when the part is resting in the removed-parts tray or desk.</summary>
        public bool IsRemoved => State == DisassemblyPartState.Removed;

        /// <summary>True while this screw is magnetically stuck to the screwdriver tip.</summary>
        public bool IsAttachedToTool => State == DisassemblyPartState.AttachedToTool;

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

        /// <summary>World-space center of this part's collider (or transform).</summary>
        public Vector3 WorldCenter => PartCollider != null ? PartCollider.bounds.center : transform.position;

        /// <summary>World-space position of this part's original installed seat on the laptop.</summary>
        public Vector3 HomeWorldPosition => homeCaptured && homeParent != null
            ? homeParent.TransformPoint(homeLocalPosition)
            : WorldCenter;

        /// <summary>Raised when the part finishes animating into the removed-parts tray.</summary>
        public event Action<LaptopDisassemblyPart> OnRemovedCompleted;

        /// <summary>Raised when the part finishes animating back into its installed slot.</summary>
        public event Action<LaptopDisassemblyPart> OnInstalledCompleted;

        /// <summary>Marks this part as replaced with a new component (e.g. from the cabinet).</summary>
        public void MarkReplacedWithNew(bool replaced = true)
        {
            HasNewReplacement = replaced;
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
            CaptureHomePose();
        }

        private void OnEnable()
        {
            if (interactable == null) return;
            interactable.hoverEntered.AddListener(OnHoverEntered);
            interactable.hoverExited.AddListener(OnHoverExited);
            interactable.selectEntered.AddListener(OnSelectEntered);
        }

        private void OnDisable()
        {
            SetEmission(Color.black);
            if (interactable == null) return;
            interactable.hoverEntered.RemoveListener(OnHoverEntered);
            interactable.hoverExited.RemoveListener(OnHoverExited);
            interactable.selectEntered.RemoveListener(OnSelectEntered);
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
                SetEmission(Color.black);
            }
        }

        /// <summary>Animates lifting this part out of the laptop and parking it on the side tray.</summary>
        public void AnimateRemove(Transform trayRoot, Vector3 trayLocalPos, Quaternion trayLocalRot)
        {
            if (State != DisassemblyPartState.Installed || trayRoot == null) return;

            CaptureHomePose();
            StopTransition();
            transition = StartCoroutine(RemoveRoutine(trayRoot, trayLocalPos, trayLocalRot));
        }

        /// <summary>Animates returning this part from the desk/tray or screwdriver tip back into its exact laptop seat.</summary>
        public void AnimateInstall()
        {
            if (State != DisassemblyPartState.Removed && State != DisassemblyPartState.AttachedToTool) return;

            StopTransition();
            transition = StartCoroutine(InstallRoutine());
        }

        /// <summary>Unscrews the part and attaches it magnetically to the screwdriver tip.</summary>
        public void AnimateAttachToTool(Transform toolTip)
        {
            if (State != DisassemblyPartState.Installed || toolTip == null) return;
            CaptureHomePose();
            StopTransition();
            transition = StartCoroutine(AttachToToolRoutine(toolTip));
        }

        /// <summary>Picks up a removed screw from the desk back onto the screwdriver tip.</summary>
        public void PickUpFromDeskToTool(Transform toolTip)
        {
            if (State != DisassemblyPartState.Removed || toolTip == null) return;
            StopTransition();
            SetEmission(Color.black);
            SetInteractiveEnabled(false);
            transform.SetParent(toolTip, true);
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;
            State = DisassemblyPartState.AttachedToTool;
        }

        /// <summary>Detaches a screw from the screwdriver tip and places it manually on the desk.</summary>
        public void PlaceOnDeskAt(Transform deskParent, Vector3 worldPos, Quaternion worldRot)
        {
            if (State != DisassemblyPartState.AttachedToTool || deskParent == null) return;
            StopTransition();
            transition = StartCoroutine(PlaceOnDeskRoutine(deskParent, worldPos, worldRot));
        }

        private IEnumerator RemoveRoutine(Transform trayRoot, Vector3 trayLocalPos, Quaternion trayLocalRot)
        {
            State = DisassemblyPartState.Removing;
            SetEmission(Color.black);

            Transform laptopRoot = trayRoot.parent != null ? trayRoot.parent : homeParent;
            Vector3 liftOffsetWorld = laptopRoot.up * liftDistance;

            Vector3 startPos = transform.position;
            Quaternion startRot = transform.rotation;
            Vector3 liftedPos = startPos + liftOffsetWorld;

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

            transform.SetParent(trayRoot, true);
            Vector3 trayStartLocalPos = transform.localPosition;
            Quaternion trayStartLocalRot = transform.localRotation;
            Vector3 trayStartLocalScale = transform.localScale;
            Vector3 trayTargetLocalScale = Vector3.one * trayScale;

            float movePhaseDuration = Mathf.Max(0.1f, animDuration * 0.55f);
            for (float elapsed = 0f; elapsed < movePhaseDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / movePhaseDuration));
                transform.localPosition = Vector3.Lerp(trayStartLocalPos, trayLocalPos, t);
                transform.localRotation = Quaternion.Slerp(trayStartLocalRot, trayLocalRot, t);
                transform.localScale = Vector3.Lerp(trayStartLocalScale, trayTargetLocalScale, t);
                yield return null;
            }

            transform.localPosition = trayLocalPos;
            transform.localRotation = trayLocalRot;
            transform.localScale = trayTargetLocalScale;
            State = DisassemblyPartState.Removed;
            transition = null;
            OnRemovedCompleted?.Invoke(this);
        }

        private IEnumerator InstallRoutine()
        {
            State = DisassemblyPartState.Installing;
            SetEmission(Color.black);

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
            SetEmission(Color.black);
            SetInteractiveEnabled(false);

            Vector3 startPos = transform.position;
            Quaternion startRot = transform.rotation;
            Vector3 liftedPos = startPos + transform.up * (liftDistance * 0.7f);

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
            Vector3 snapStartLocal = transform.localPosition;
            Quaternion snapStartRot = transform.localRotation;
            const float snapDuration = 0.12f;
            for (float elapsed = 0f; elapsed < snapDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / snapDuration));
                transform.localPosition = Vector3.Lerp(snapStartLocal, Vector3.zero, t);
                transform.localRotation = Quaternion.Slerp(snapStartRot, Quaternion.identity, t);
                yield return null;
            }

            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.identity;
            State = DisassemblyPartState.AttachedToTool;
            transition = null;
        }

        private IEnumerator PlaceOnDeskRoutine(Transform deskParent, Vector3 worldPos, Quaternion worldRot)
        {
            State = DisassemblyPartState.Removing;
            transform.SetParent(deskParent, true);

            Vector3 startPos = transform.position;
            Quaternion startRot = transform.rotation;
            Vector3 startScale = transform.localScale;
            Vector3 targetScale = Vector3.one * trayScale;

            const float dropDuration = 0.14f;
            for (float elapsed = 0f; elapsed < dropDuration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / dropDuration));
                transform.position = Vector3.Lerp(startPos, worldPos, t);
                transform.rotation = Quaternion.Slerp(startRot, worldRot, t);
                transform.localScale = Vector3.Lerp(startScale, targetScale, t);
                yield return null;
            }

            transform.position = worldPos;
            transform.rotation = worldRot;
            transform.localScale = targetScale;
            SetInteractiveEnabled(true);
            State = DisassemblyPartState.Removed;
            transition = null;
            OnRemovedCompleted?.Invoke(this);
        }

        private void CaptureHomePose()
        {
            if (homeCaptured) return;
            homeParent = transform.parent;
            homeLocalPosition = transform.localPosition;
            homeLocalRotation = transform.localRotation;
            homeLocalScale = transform.localScale;
            homeCaptured = true;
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
            if (IsAnimating || manager == null) return;
            bool actionable = State == DisassemblyPartState.Installed ? manager.CanRemove(this) : manager.CanInstall(this);
            SetEmission(actionable ? readyEmissionColor : lockedEmissionColor);
        }

        private void OnHoverExited(HoverExitEventArgs args)
        {
            if (interactable == null || !interactable.isHovered)
            {
                SetEmission(Color.black);
            }
        }

        private void OnSelectEntered(SelectEnterEventArgs args)
        {
            if (manager != null)
            {
                manager.TryInteract(this, args.interactorObject);
            }
        }

        private void SetEmission(Color emission)
        {
            if (partRenderers == null || propertyBlock == null) return;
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
