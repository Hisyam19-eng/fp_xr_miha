using System;
using System.Collections;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using XRFixIt.Story;

namespace XRFixIt.XR
{
    /// <summary>Phase of the top-down laptop camera inspect mode.</summary>
    public enum TopDownInspectState
    {
        Inactive,
        Entering,
        Inspecting,
        Exiting
    }

    /// <summary>
    /// Moves the player's camera POV directly above the laptop on the desk for easier disassembly,
    /// without lifting or moving the laptop itself.
    /// In VR (Pico 4), moves the XR Origin upright above the laptop so the user naturally looks down
    /// with full 6DoF head and hand tracking. On Desktop, smoothly positions the camera top-down above the laptop.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(910)] // after ChairSeatController (900), before HeadCollisionBlocker (1000)
    public class LaptopTopDownInspectController : MonoBehaviour
    {
        private static readonly List<UnityEngine.XR.InputDevice> XrControllers = new List<UnityEngine.XR.InputDevice>();

        [Header("References")]
        [SerializeField] private XROrigin xrOrigin;
        [SerializeField] private ChairSeatController chairSeat;
        [SerializeField] private DesktopFallbackLocomotion desktopFallback;
        [SerializeField] private HeadCollisionBlocker headCollisionBlocker;
        [SerializeField] private StorySequenceController story;
        [SerializeField] private Transform focusTarget;

        [Header("Top-Down Placement")]
        [Tooltip("Local offset from the laptop origin to the focal center on the laptop surface.")]
        [SerializeField] private Vector3 focusLocalOffset = new Vector3(0f, 0.015f, 0f);
        [Tooltip("Camera height above the laptop surface on Desktop (non-XR).")]
        [SerializeField] private float desktopInspectHeight = 0.35f;
        [Tooltip("Small horizontal offset back toward the user on Desktop so LookRotation stays well-defined.")]
        [SerializeField] private float desktopBackOffset = 0.015f;
        [Tooltip("Eye height above the laptop surface in VR (headset looks straight ahead to view laptop top-down).")]
        [SerializeField] private float vrInspectHeight = 0.34f;
        [Tooltip("Slight horizontal offset back toward the seat in VR.")]
        [SerializeField] private float vrBackOffset = 0.02f;
        [Tooltip("Tilt XR Origin forward in VR so the user views the laptop from above without looking down.")]
        [SerializeField] private bool tiltXrOriginForErgonomicView = true;
        [SerializeField] private float transitionDuration = 0.45f;

        [Header("VR Tether")]
        [SerializeField] private float vrLeanRadius = 0.35f;
        [SerializeField] private float vrLeanHeight = 0.25f;

        [Header("Input")]
        [SerializeField] private Key toggleKey = Key.E;
        [SerializeField] private UnityEngine.XR.InputDeviceCharacteristics xrToggleHand = UnityEngine.XR.InputDeviceCharacteristics.Right;
        [SerializeField] private float toggleCooldown = 0.35f;
        [Tooltip("Maximum distance from the laptop to enter inspect mode while standing (ignored when seated).")]
        [SerializeField] private float maxStandingTriggerDistance = 2.6f;

        private Coroutine transition;
        private float lastToggleTime = -10f;
        private bool wasXrTogglePressed;
        private bool activeSessionUsedXr;

        // Saved pre-inspect state for clean exit
        private Vector3 savedOriginPosition;
        private Quaternion savedOriginRotation;
        private Vector3 savedCamLocalPosition;
        private Quaternion savedCamLocalRotation;
        private Vector3 savedCamWorldPosition;
        private Quaternion savedCamWorldRotation;
        private float savedVrYaw;

        // Current top-down target pose
        private Vector3 activeInspectEyePosition;
        private Quaternion activeDesktopInspectRotation;
        private Vector3 activeInspectForward = Vector3.left;

        /// <summary>Current phase of top-down laptop inspection.</summary>
        public TopDownInspectState State { get; private set; } = TopDownInspectState.Inactive;

        /// <summary>True once the camera is positioned above the laptop.</summary>
        public bool IsInspecting => State == TopDownInspectState.Inspecting;

        /// <summary>True while entering, actively inspecting, or exiting top-down inspect mode.</summary>
        public bool IsActive => State != TopDownInspectState.Inactive;

        /// <summary>World-space focal point on the laptop surface.</summary>
        public Vector3 FocusWorldPosition => (focusTarget != null ? focusTarget : transform).TransformPoint(focusLocalOffset);

        /// <summary>Flat world forward direction aligned with facing the desk from the chair.</summary>
        public Vector3 InspectForward => activeInspectForward;

        /// <summary>Raised whenever inspect mode starts (true) or finishes exiting (false).</summary>
        public event Action<bool> OnInspectStateChanged;

        private void Awake()
        {
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            if (chairSeat == null) chairSeat = FindAnyObjectByType<ChairSeatController>();
            if (desktopFallback == null && xrOrigin != null) desktopFallback = xrOrigin.GetComponent<DesktopFallbackLocomotion>();
            if (headCollisionBlocker == null && xrOrigin != null) headCollisionBlocker = xrOrigin.GetComponent<HeadCollisionBlocker>();
            if (story == null) story = FindAnyObjectByType<StorySequenceController>();
            if (focusTarget == null) focusTarget = transform;
        }

        private void OnEnable()
        {
            Application.onBeforeRender += HoldHeadToInspect;
            if (chairSeat != null)
            {
                chairSeat.OnSeatStateChanging += HandleSeatStateChanging;
            }
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= HoldHeadToInspect;
            if (chairSeat != null)
            {
                chairSeat.OnSeatStateChanging -= HandleSeatStateChanging;
            }
            ReleaseImmediate(restoreDesktopPose: false);
        }

        private void Update()
        {
            if (PauseMenu.IsOpen) return;

            if (State == TopDownInspectState.Inspecting && story != null && !story.CanUseWorkbench)
            {
                ExitInspect();
                return;
            }

            bool xrPressed = CheckXrToggleRisingEdge();
            bool keyPressed = Keyboard.current != null && toggleKey != Key.None && Keyboard.current[toggleKey].wasPressedThisFrame;
            if (xrPressed || keyPressed)
            {
                ToggleInspect();
            }
        }

        private void LateUpdate()
        {
            if (State != TopDownInspectState.Inspecting || xrOrigin == null || xrOrigin.Camera == null)
            {
                return;
            }

            if (activeSessionUsedXr)
            {
                HoldHeadToInspect();
            }
            else
            {
                xrOrigin.Camera.transform.SetPositionAndRotation(activeInspectEyePosition, activeDesktopInspectRotation);
            }
        }

        // ---------------------------------------------------------------- public API

        /// <summary>Toggles top-down laptop inspect POV on or off.</summary>
        public void ToggleInspect()
        {
            if (PauseMenu.IsOpen || Time.unscaledTime - lastToggleTime < toggleCooldown)
            {
                return;
            }
            if (State == TopDownInspectState.Entering || State == TopDownInspectState.Exiting)
            {
                return;
            }

            if (State == TopDownInspectState.Inspecting)
            {
                lastToggleTime = Time.unscaledTime;
                ExitInspect();
                return;
            }

            if (!CanEnterInspect())
            {
                return;
            }

            lastToggleTime = Time.unscaledTime;
            EnterInspect();
        }

        /// <summary>Moves the camera POV directly above the laptop.</summary>
        public void EnterInspect()
        {
            if (State != TopDownInspectState.Inactive || !CanEnterInspect())
            {
                return;
            }

            ResolveReferences();
            if (xrOrigin == null || xrOrigin.Camera == null) return;

            activeSessionUsedXr = DesktopFallbackLocomotion.IsXRDisplayActive();
            Transform cam = xrOrigin.Camera.transform;

            savedOriginPosition = xrOrigin.transform.position;
            savedOriginRotation = xrOrigin.transform.rotation;
            savedCamLocalPosition = cam.localPosition;
            savedCamLocalRotation = cam.localRotation;
            savedCamWorldPosition = cam.position;
            savedCamWorldRotation = cam.rotation;
            savedVrYaw = YawOf(cam.forward);

            activeInspectForward = ResolveDeskForward();

            if (chairSeat != null)
            {
                chairSeat.SetCameraOverride(true);
                chairSeat.SetExternalLocomotionPause(true);
            }
            if (headCollisionBlocker != null)
            {
                headCollisionBlocker.SuppressBlocking = true;
            }

            StopTransition();
            if (activeSessionUsedXr)
            {
                activeInspectEyePosition = FocusWorldPosition + Vector3.up * vrInspectHeight - activeInspectForward * vrBackOffset;
                transition = StartCoroutine(EnterVrRoutine(activeInspectEyePosition, activeInspectForward));
            }
            else
            {
                if (desktopFallback != null)
                {
                    desktopFallback.SetExternalCameraControl(true);
                }
                activeInspectEyePosition = FocusWorldPosition + Vector3.up * desktopInspectHeight - activeInspectForward * desktopBackOffset;
                Vector3 lookDir = (FocusWorldPosition - activeInspectEyePosition).normalized;
                activeDesktopInspectRotation = Quaternion.LookRotation(lookDir, activeInspectForward);
                transition = StartCoroutine(EnterDesktopRoutine(activeInspectEyePosition, activeDesktopInspectRotation));
            }
        }

        /// <summary>Smoothly returns the camera POV to the chair or previous standing spot.</summary>
        public void ExitInspect()
        {
            if (State != TopDownInspectState.Inspecting && State != TopDownInspectState.Entering)
            {
                return;
            }

            ResolveReferences();
            if (xrOrigin == null || xrOrigin.Camera == null)
            {
                ReleaseImmediate(restoreDesktopPose: false);
                return;
            }

            StopTransition();
            if (activeSessionUsedXr)
            {
                ResolveVrReturnPose(out Vector3 returnPos, out float returnYaw);
                transition = StartCoroutine(ExitVrRoutine(returnPos, returnYaw));
            }
            else
            {
                transition = StartCoroutine(ExitDesktopRoutine());
            }
        }

        /// <summary>Returns the platform-appropriate button label ("A" in XR/Pico, keyboard key on Desktop).</summary>
        public string GetToggleHintLabel()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return "A";
#else
            return DesktopFallbackLocomotion.IsXRDisplayActive() ? "A" : toggleKey.ToString();
#endif
        }

        // ---------------------------------------------------------------- transition routines

        private IEnumerator EnterDesktopRoutine(Vector3 targetPos, Quaternion targetRot)
        {
            State = TopDownInspectState.Entering;
            Transform cam = xrOrigin.Camera.transform;
            Vector3 startPos = cam.position;
            Quaternion startRot = cam.rotation;

            float duration = Mathf.Max(0.05f, transitionDuration);
            for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                cam.SetPositionAndRotation(
                    Vector3.Lerp(startPos, targetPos, t),
                    Quaternion.Slerp(startRot, targetRot, t));
                yield return null;
            }

            cam.SetPositionAndRotation(targetPos, targetRot);
            State = TopDownInspectState.Inspecting;
            transition = null;
            OnInspectStateChanged?.Invoke(true);
        }

        private IEnumerator ExitDesktopRoutine()
        {
            State = TopDownInspectState.Exiting;
            Transform cam = xrOrigin.Camera.transform;
            Vector3 startPos = cam.position;
            Quaternion startRot = cam.rotation;

            float duration = Mathf.Max(0.05f, transitionDuration);
            for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                cam.SetPositionAndRotation(
                    Vector3.Lerp(startPos, savedCamWorldPosition, t),
                    Quaternion.Slerp(startRot, savedCamWorldRotation, t));
                yield return null;
            }

            ReleaseImmediate(restoreDesktopPose: true);
        }

        private IEnumerator EnterVrRoutine(Vector3 targetEyePos, Vector3 deskForward)
        {
            State = TopDownInspectState.Entering;
            Transform cam = xrOrigin.Camera.transform;
            Vector3 startPos = cam.position;
            Quaternion startOriginRot = xrOrigin.transform.rotation;
            float startYaw = YawOf(cam.forward);
            float targetYaw = YawOf(deskForward);

            Quaternion targetOriginRot = startOriginRot;
            if (tiltXrOriginForErgonomicView)
            {
                Vector3 lookDir = (FocusWorldPosition - targetEyePos).normalized;
                Quaternion desiredNeutralCamRot = Quaternion.LookRotation(lookDir, deskForward);
                Quaternion localYawRot = ComputeCurrentLocalYaw(xrOrigin.transform, cam);
                targetOriginRot = desiredNeutralCamRot * Quaternion.Inverse(localYawRot);
            }

            float duration = Mathf.Max(0.05f, transitionDuration);
            for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                Vector3 eyePos = Vector3.Lerp(startPos, targetEyePos, t);
                if (tiltXrOriginForErgonomicView)
                {
                    xrOrigin.transform.rotation = Quaternion.Slerp(startOriginRot, targetOriginRot, t);
                    xrOrigin.MoveCameraToWorldLocation(eyePos);
                }
                else
                {
                    ApplyVrPose(eyePos, Mathf.LerpAngle(startYaw, targetYaw, t));
                }
                yield return null;
            }

            if (tiltXrOriginForErgonomicView)
            {
                xrOrigin.transform.rotation = targetOriginRot;
                xrOrigin.MoveCameraToWorldLocation(targetEyePos);
            }
            else
            {
                ApplyVrPose(targetEyePos, targetYaw);
            }

            Physics.SyncTransforms();
            State = TopDownInspectState.Inspecting;
            transition = null;
            OnInspectStateChanged?.Invoke(true);
        }

        private IEnumerator ExitVrRoutine(Vector3 returnEyePos, float returnYaw)
        {
            State = TopDownInspectState.Exiting;
            Transform cam = xrOrigin.Camera.transform;
            Vector3 startPos = cam.position;
            Quaternion startOriginRot = xrOrigin.transform.rotation;
            float startYaw = YawOf(cam.forward);

            Quaternion localYawRot = ComputeCurrentLocalYaw(xrOrigin.transform, cam);
            Quaternion targetUprightOriginRot = Quaternion.Euler(0f, returnYaw, 0f) * Quaternion.Inverse(localYawRot);

            float duration = Mathf.Max(0.05f, transitionDuration);
            for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                Vector3 eyePos = Vector3.Lerp(startPos, returnEyePos, t);
                if (tiltXrOriginForErgonomicView)
                {
                    xrOrigin.transform.rotation = Quaternion.Slerp(startOriginRot, targetUprightOriginRot, t);
                    xrOrigin.MoveCameraToWorldLocation(eyePos);
                }
                else
                {
                    ApplyVrPose(eyePos, Mathf.LerpAngle(startYaw, returnYaw, t));
                }
                yield return null;
            }

            ApplyVrPose(returnEyePos, returnYaw);
            Physics.SyncTransforms();
            ReleaseImmediate(restoreDesktopPose: false);
        }

        private void ReleaseImmediate(bool restoreDesktopPose)
        {
            StopTransition();
            bool wasActive = State != TopDownInspectState.Inactive;
            State = TopDownInspectState.Inactive;

            if (restoreDesktopPose && xrOrigin != null)
            {
                xrOrigin.transform.SetPositionAndRotation(savedOriginPosition, savedOriginRotation);
                if (xrOrigin.Camera != null)
                {
                    xrOrigin.Camera.transform.localPosition = savedCamLocalPosition;
                    xrOrigin.Camera.transform.localRotation = savedCamLocalRotation;
                }
                Physics.SyncTransforms();
            }
            else if (wasActive && activeSessionUsedXr && xrOrigin != null && xrOrigin.Camera != null)
            {
                // Always guarantee XR Origin returns strictly upright when leaving tilted inspect.
                ResolveVrReturnPose(out Vector3 returnPos, out float returnYaw);
                ApplyVrPose(returnPos, returnYaw);
                Physics.SyncTransforms();
            }

            if (desktopFallback != null)
            {
                desktopFallback.SetExternalCameraControl(false);
            }
            if (chairSeat != null)
            {
                chairSeat.SetCameraOverride(false);
                chairSeat.SetExternalLocomotionPause(false);
            }
            if (headCollisionBlocker != null)
            {
                headCollisionBlocker.SuppressBlocking = false;
            }

            if (wasActive)
            {
                OnInspectStateChanged?.Invoke(false);
            }
        }

        // ---------------------------------------------------------------- helpers

        private bool CanEnterInspect()
        {
            if (story != null && !story.CanUseWorkbench)
            {
                return false;
            }
            if (chairSeat != null && chairSeat.IsTransitioning)
            {
                return false;
            }

            // Always allow when seated at the desk; when standing, require being reasonably close to the laptop.
            if (chairSeat != null && chairSeat.IsSeated)
            {
                return true;
            }

            ResolveReferences();
            if (xrOrigin == null || xrOrigin.Camera == null || maxStandingTriggerDistance <= 0f)
            {
                return true;
            }

            Vector3 camFlat = xrOrigin.Camera.transform.position;
            Vector3 laptopFlat = FocusWorldPosition;
            camFlat.y = 0f;
            laptopFlat.y = 0f;
            return (camFlat - laptopFlat).sqrMagnitude <= maxStandingTriggerDistance * maxStandingTriggerDistance;
        }

        private void HandleSeatStateChanging()
        {
            if (IsActive)
            {
                ReleaseImmediate(restoreDesktopPose: !activeSessionUsedXr);
            }
        }

        private void HoldHeadToInspect()
        {
            if (!activeSessionUsedXr || State != TopDownInspectState.Inspecting || xrOrigin == null || xrOrigin.Camera == null)
            {
                return;
            }

            Vector3 offset = xrOrigin.Camera.transform.position - activeInspectEyePosition;
            Vector3 flat = new Vector3(offset.x, 0f, offset.z);
            Vector3 correction = Vector3.zero;

            if (flat.sqrMagnitude > vrLeanRadius * vrLeanRadius)
            {
                correction -= flat - flat.normalized * vrLeanRadius;
            }
            correction.y = Mathf.Clamp(offset.y, -vrLeanHeight, vrLeanHeight) - offset.y;

            if (correction.sqrMagnitude > 1e-8f)
            {
                xrOrigin.transform.position += correction;
            }
        }

        private void ApplyVrPose(Vector3 cameraPosition, float yawDegrees)
        {
            xrOrigin.MatchOriginUpCameraForward(Vector3.up, Quaternion.Euler(0f, yawDegrees, 0f) * Vector3.forward);
            xrOrigin.MoveCameraToWorldLocation(cameraPosition);
        }

        private void ResolveVrReturnPose(out Vector3 returnPos, out float returnYaw)
        {
            if (chairSeat != null && chairSeat.IsSeated && chairSeat.SeatEyeAnchor != null)
            {
                returnPos = chairSeat.SeatEyeAnchor.position;
                returnYaw = YawOf(chairSeat.SeatEyeAnchor.forward);
                return;
            }

            returnPos = savedCamWorldPosition;
            returnYaw = savedVrYaw;
        }

        private Vector3 ResolveDeskForward()
        {
            if (chairSeat != null && chairSeat.SeatEyeAnchor != null)
            {
                Vector3 seatForward = Vector3.ProjectOnPlane(chairSeat.SeatEyeAnchor.forward, Vector3.up);
                if (seatForward.sqrMagnitude > 0.0001f)
                {
                    return seatForward.normalized;
                }
            }

            Vector3 laptopBack = Vector3.ProjectOnPlane(-transform.forward, Vector3.up);
            return laptopBack.sqrMagnitude > 0.0001f ? laptopBack.normalized : Vector3.forward;
        }

        private bool CheckXrToggleRisingEdge()
        {
            XrControllers.Clear();
            UnityEngine.XR.InputDevices.GetDevicesWithCharacteristics(
                UnityEngine.XR.InputDeviceCharacteristics.Controller | xrToggleHand,
                XrControllers);

            bool pressed = false;
            for (int i = 0; i < XrControllers.Count; i++)
            {
                if (XrControllers[i].TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out bool value) && value)
                {
                    pressed = true;
                    break;
                }
            }

            bool risingEdge = pressed && !wasXrTogglePressed;
            wasXrTogglePressed = pressed;
            return risingEdge;
        }

        private void ResolveReferences()
        {
            if (xrOrigin == null) xrOrigin = FindAnyObjectByType<XROrigin>();
            if (chairSeat == null) chairSeat = FindAnyObjectByType<ChairSeatController>();
            if (desktopFallback == null && xrOrigin != null) desktopFallback = xrOrigin.GetComponent<DesktopFallbackLocomotion>();
            if (headCollisionBlocker == null && xrOrigin != null) headCollisionBlocker = xrOrigin.GetComponent<HeadCollisionBlocker>();
            if (story == null) story = FindAnyObjectByType<StorySequenceController>();
        }

        private void StopTransition()
        {
            if (transition != null)
            {
                StopCoroutine(transition);
                transition = null;
            }
        }

        private static Quaternion ComputeCurrentLocalYaw(Transform origin, Transform cameraTransform)
        {
            Quaternion localCamRot = Quaternion.Inverse(origin.rotation) * cameraTransform.rotation;
            Vector3 localFwd = localCamRot * Vector3.forward;
            Vector3 localFlat = new Vector3(localFwd.x, 0f, localFwd.z);
            float localYawDeg = localFlat.sqrMagnitude > 1e-4f
                ? Mathf.Atan2(localFlat.x, localFlat.z) * Mathf.Rad2Deg
                : 0f;
            return Quaternion.Euler(0f, localYawDeg, 0f);
        }

        private static float YawOf(Vector3 forward)
        {
            Vector3 flat = Vector3.ProjectOnPlane(forward, Vector3.up);
            return flat.sqrMagnitude > 1e-4f ? Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg : 0f;
        }
    }
}
