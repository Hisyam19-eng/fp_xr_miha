using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace XRFixIt.XR
{
    /// <summary>Visual state of the screwdriver's aim pointer ray.</summary>
    public enum ScrewdriverAimState
    {
        Idle,
        Actionable,
        Locked
    }

    /// <summary>
    /// Controls a VR-grabbable screwdriver: hover highlighting, controller haptics,
    /// holding-hand trigger click & bit spinning, aim pointer beam, and automatic desk return if dropped.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRGrabInteractable))]
    [RequireComponent(typeof(Rigidbody))]
    public class ScrewdriverTool : MonoBehaviour
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly List<UnityEngine.XR.InputDevice> HandControllers = new List<UnityEngine.XR.InputDevice>();

        [Header("References")]
        [SerializeField] private XRGrabInteractable grabInteractable;
        [SerializeField] private Rigidbody toolRigidbody;
        [SerializeField] private Transform attachTransform;
        [SerializeField] private Transform tipTransform;
        [SerializeField] private Transform spinPivot;
        [SerializeField] private Renderer[] toolRenderers;

        [Header("Feedback & Behaviour")]
        [SerializeField] private Color hoverEmissionColor = new Color(0.18f, 0.45f, 0.70f, 1f);
        [SerializeField] private float hapticAmplitude = 0.25f;
        [SerializeField] private float hapticDuration = 0.05f;
        [SerializeField] private float spinDegreesPerSecond = 780f;
        [SerializeField] private Key desktopSpinKey = Key.Q;
        [SerializeField] private float maxGrabDistance = 0.85f;

        [Header("Aim Pointer")]
        [SerializeField] private float pointerLineWidth = 0.0022f;
        [SerializeField] private float pointerReticleDiameter = 0.006f;
        [SerializeField] private Color pointerIdleColor = new Color(0.75f, 0.90f, 1.0f, 0.35f);
        [SerializeField] private Color pointerActionableColor = new Color(0.22f, 0.95f, 1.0f, 0.92f);
        [SerializeField] private Color pointerLockedColor = new Color(1.0f, 0.36f, 0.20f, 0.85f);

        [Header("Desk Return Safety")]
        [SerializeField] private float minWorldY = 0.25f;
        [SerializeField] private float maxDistanceFromHome = 2.5f;

        private MaterialPropertyBlock propertyBlock;
        private IXRInteractor holdingInteractor;
        private Vector3 homePosition;
        private Quaternion homeRotation;
        private bool hasHomePose;
        private bool activatedByGrabTrigger;
        private bool wasTriggerPressed;
        private bool pendingTriggerClick;
        private float lastTriggerClickTime = -10f;
        private float spinBurstUntil;
        private float nextSpinHapticTime;

        private LineRenderer aimLine;
        private Material aimLineMaterial;
        private GameObject aimReticle;
        private Material aimReticleMaterial;
        private Collider primaryCollider;
        private SurfaceClampingGrabTransformer surfaceClampTransformer;
        private MaxInteractionDistanceFilter distanceFilter;

        /// <summary>True while a VR controller or hand is holding the screwdriver.</summary>
        public bool IsHeld => grabInteractable != null && grabInteractable.isSelected;

        /// <summary>True while the screwdriver bit is actively spinning (trigger held or spin burst).</summary>
        public bool IsSpinning { get; private set; }

        /// <summary>Screw currently magnetically attached to the tip of this screwdriver, if any.</summary>
        public LaptopDisassemblyPart AttachedScrew { get; set; }

        /// <summary>True when a screw is currently stuck to the screwdriver tip.</summary>
        public bool HasAttachedScrew => AttachedScrew != null;

        /// <summary>World-space transform at the very tip of the screwdriver bit (+Z points forward).</summary>
        public Transform TipTransform => tipTransform;

        /// <summary>Ergonomic grip point aligned to the screwdriver shaft.</summary>
        public Transform AttachTransform => attachTransform;

        /// <summary>Sends a haptic pulse to the controller currently holding the screwdriver.</summary>
        public void SendHapticPulse(float amplitude, float duration)
        {
            if (holdingInteractor is XRBaseInputInteractor inputInteractor)
            {
                inputInteractor.SendHapticImpulse(amplitude, duration);
            }
        }

        /// <summary>
        /// Returns true once when the holding hand clicks Trigger (rising edge), then clears the latch.
        /// Ensures 1 trigger click performs 1 deliberate screw action.
        /// </summary>
        public bool ConsumeTriggerClick()
        {
            if (!pendingTriggerClick) return false;
            pendingTriggerClick = false;
            return true;
        }

        /// <summary>Spins the screwdriver bit and sends light haptic pulses for <paramref name="duration"/> seconds.</summary>
        public void TriggerSpinBurst(float duration = 0.35f)
        {
            spinBurstUntil = Mathf.Max(spinBurstUntil, Time.unscaledTime + Mathf.Max(0.05f, duration));
        }

        /// <summary>Updates the visual aim laser and reticle projecting from the screwdriver tip.</summary>
        public void UpdateAimPointer(bool visible, Vector3 endPoint, ScrewdriverAimState state, bool showReticle = false)
        {
            if (!visible || !IsHeld || tipTransform == null)
            {
                SetAimPointerVisible(false);
                return;
            }

            EnsureAimPointerVisuals();
            if (aimLine == null) return;

            Color c = state switch
            {
                ScrewdriverAimState.Actionable => pointerActionableColor,
                ScrewdriverAimState.Locked => pointerLockedColor,
                _ => pointerIdleColor
            };

            aimLine.enabled = true;
            aimLine.SetPosition(0, tipTransform.position);
            aimLine.SetPosition(1, endPoint);
            aimLine.startColor = new Color(c.r, c.g, c.b, c.a * 0.65f);
            aimLine.endColor = c;

            if (aimReticle != null)
            {
                aimReticle.SetActive(showReticle);
                if (showReticle)
                {
                    aimReticle.transform.position = endPoint;
                    float scale = state == ScrewdriverAimState.Actionable
                        ? pointerReticleDiameter * 1.25f
                        : pointerReticleDiameter;
                    aimReticle.transform.localScale = Vector3.one * scale;
                    if (aimReticleMaterial != null)
                    {
                        aimReticleMaterial.color = c;
                    }
                }
            }
        }

        /// <summary>Hides the aim laser and reticle immediately.</summary>
        public void SetAimPointerVisible(bool visible)
        {
            if (aimLine != null) aimLine.enabled = visible;
            if (aimReticle != null && !visible) aimReticle.SetActive(false);
        }

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
            if (grabInteractable == null) grabInteractable = GetComponent<XRGrabInteractable>();
            if (toolRigidbody == null) toolRigidbody = GetComponent<Rigidbody>();
            primaryCollider = GetComponent<Collider>();
            if (primaryCollider == null) primaryCollider = GetComponentInChildren<Collider>(true);
            if (toolRenderers == null || toolRenderers.Length == 0)
            {
                toolRenderers = GetComponentsInChildren<Renderer>(true);
            }
        }

        private void Start()
        {
            homePosition = transform.position;
            homeRotation = transform.rotation;
            hasHomePose = true;
            ConfigureAntiClippingPhysics();
            CreateSpinIndicator();
            EnsurePhysicalGravity();
        }

        private void OnEnable()
        {
            if (grabInteractable == null) return;
            grabInteractable.hoverEntered.AddListener(OnHoverEntered);
            grabInteractable.hoverExited.AddListener(OnHoverExited);
            grabInteractable.selectEntered.AddListener(OnSelectEntered);
            grabInteractable.selectExited.AddListener(OnSelectExited);
            grabInteractable.activated.AddListener(OnActivated);
            grabInteractable.deactivated.AddListener(OnDeactivated);
        }

        private void OnDisable()
        {
            IsSpinning = false;
            activatedByGrabTrigger = false;
            wasTriggerPressed = false;
            pendingTriggerClick = false;
            spinBurstUntil = 0f;
            SetAimPointerVisible(false);
            SetHoverHighlight(false);

            if (grabInteractable == null) return;
            grabInteractable.hoverEntered.RemoveListener(OnHoverEntered);
            grabInteractable.hoverExited.RemoveListener(OnHoverExited);
            grabInteractable.selectEntered.RemoveListener(OnSelectEntered);
            grabInteractable.selectExited.RemoveListener(OnSelectExited);
            grabInteractable.activated.RemoveListener(OnActivated);
            grabInteractable.deactivated.RemoveListener(OnDeactivated);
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
            if (aimLine != null) Destroy(aimLine.gameObject);
            if (aimReticle != null) Destroy(aimReticle);
            if (aimLineMaterial != null) Destroy(aimLineMaterial);
            if (aimReticleMaterial != null) Destroy(aimReticleMaterial);
        }

        private void Update()
        {
            if (IsHeld)
            {
                bool holdingTriggerPressed = IsHoldingHandTriggerPressed();
                bool desktopSpinPressed = Keyboard.current != null && desktopSpinKey != Key.None && Keyboard.current[desktopSpinKey].isPressed;
                bool triggerPressedNow = activatedByGrabTrigger || holdingTriggerPressed || desktopSpinPressed;

                if (triggerPressedNow && !wasTriggerPressed)
                {
                    RegisterTriggerClick();
                }
                wasTriggerPressed = triggerPressedNow;

                bool burstActive = Time.unscaledTime < spinBurstUntil;
                IsSpinning = triggerPressedNow || burstActive;

                if (IsSpinning && spinPivot != null)
                {
                    float deltaAngle = spinDegreesPerSecond * Time.deltaTime;
                    spinPivot.Rotate(Vector3.forward, deltaAngle, Space.Self);
                    if (tipTransform != null && HasAttachedScrew)
                    {
                        tipTransform.Rotate(Vector3.forward, deltaAngle, Space.Self);
                    }
                    if (Time.unscaledTime >= nextSpinHapticTime)
                    {
                        SendHapticPulse(0.08f, 0.03f);
                        nextSpinHapticTime = Time.unscaledTime + 0.07f;
                    }
                }
                return;
            }

            IsSpinning = false;
            wasTriggerPressed = false;
            pendingTriggerClick = false;
            spinBurstUntil = 0f;
            SetAimPointerVisible(false);
            HeldSurfaceCollisionGuard.DepenetrateRigidbodyIfNeeded(toolRigidbody, primaryCollider, 0.002f);
            EnsurePhysicalGravity();

            if (hasHomePose)
            {
                bool fellBelowDesk = transform.position.y < minWorldY;
                bool driftedTooFar = (transform.position - homePosition).sqrMagnitude > maxDistanceFromHome * maxDistanceFromHome;
                if (fellBelowDesk || driftedTooFar)
                {
                    ReturnToHome();
                }
            }
        }

        /// <summary>Returns the screwdriver cleanly to its starting spot on the desk.</summary>
        public void ReturnToHome()
        {
            if (!hasHomePose) return;

            IsSpinning = false;
            if (toolRigidbody != null)
            {
                toolRigidbody.linearVelocity = Vector3.zero;
                toolRigidbody.angularVelocity = Vector3.zero;
                toolRigidbody.position = homePosition;
                toolRigidbody.rotation = homeRotation;
            }
            transform.SetPositionAndRotation(homePosition, homeRotation);
        }

        private void OnHoverEntered(HoverEnterEventArgs args)
        {
            if (!IsHeld)
            {
                SetHoverHighlight(true);
            }
        }

        private void OnHoverExited(HoverExitEventArgs args)
        {
            if (grabInteractable == null || !grabInteractable.isHovered)
            {
                SetHoverHighlight(false);
            }
        }

        private void OnSelectEntered(SelectEnterEventArgs args)
        {
            holdingInteractor = args.interactorObject;
            wasTriggerPressed = IsHoldingHandTriggerPressed();
            pendingTriggerClick = false;
            SetHoverHighlight(false);
            SendHaptic(args.interactorObject);
        }

        private void OnSelectExited(SelectExitEventArgs args)
        {
            if (holdingInteractor == args.interactorObject) holdingInteractor = null;
            IsSpinning = false;
            activatedByGrabTrigger = false;
            wasTriggerPressed = false;
            pendingTriggerClick = false;
            spinBurstUntil = 0f;
            SetAimPointerVisible(false);
            HeldSurfaceCollisionGuard.DepenetrateRigidbodyIfNeeded(toolRigidbody, primaryCollider, 0.002f);
            EnsurePhysicalGravity();
            if (toolRigidbody != null && Mathf.Abs(Vector3.Dot(transform.forward, Vector3.up)) > 0.65f)
            {
                // Tip over if released vertically so the screwdriver settles flat on the desk instead of balancing on its tip.
                toolRigidbody.angularVelocity += transform.right * 2.2f;
            }
            SendHaptic(args.interactorObject);
        }

        private void OnActivated(ActivateEventArgs args)
        {
            if (IsHeld)
            {
                activatedByGrabTrigger = true;
                RegisterTriggerClick();
            }
        }

        private void OnDeactivated(DeactivateEventArgs args)
        {
            activatedByGrabTrigger = false;
        }

        private void RegisterTriggerClick()
        {
            // Small debounce so XR activated event + InputDevice trigger poll on the same press never double-fire.
            if (Time.unscaledTime - lastTriggerClickTime < 0.08f) return;
            lastTriggerClickTime = Time.unscaledTime;
            pendingTriggerClick = true;
        }

        private void EnsurePhysicalGravity()
        {
            if (toolRigidbody == null || IsHeld) return;
            if (toolRigidbody.isKinematic) toolRigidbody.isKinematic = false;
            if (!toolRigidbody.useGravity) toolRigidbody.useGravity = true;
        }

        private void ConfigureAntiClippingPhysics()
        {
            if (toolRigidbody != null)
            {
                toolRigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                toolRigidbody.interpolation = RigidbodyInterpolation.Interpolate;
                toolRigidbody.solverIterations = Mathf.Max(toolRigidbody.solverIterations, 12);
                toolRigidbody.solverVelocityIterations = Mathf.Max(toolRigidbody.solverVelocityIterations, 4);
            }

            if (grabInteractable != null)
            {
                grabInteractable.limitLinearVelocity = true;
                grabInteractable.maxLinearVelocityDelta = 9f;
                grabInteractable.limitAngularVelocity = true;
                grabInteractable.maxAngularVelocityDelta = 18f;

                if (surfaceClampTransformer == null)
                {
                    surfaceClampTransformer = SurfaceClampingGrabTransformer.AttachTo(grabInteractable, primaryCollider, 0.002f);
                }
                if (distanceFilter == null && maxGrabDistance > 0f)
                {
                    distanceFilter = MaxInteractionDistanceFilter.AttachTo(grabInteractable, maxGrabDistance, primaryCollider);
                }
            }
        }

        private bool IsHoldingHandTriggerPressed()
        {
            if (holdingInteractor == null) return false;

            InputDeviceCharacteristics handFilter = InputDeviceCharacteristics.None;
            if (holdingInteractor.handedness == InteractorHandedness.Left)
            {
                handFilter = InputDeviceCharacteristics.Left;
            }
            else if (holdingInteractor.handedness == InteractorHandedness.Right)
            {
                handFilter = InputDeviceCharacteristics.Right;
            }
            else
            {
                return false;
            }

            HandControllers.Clear();
            InputDevices.GetDevicesWithCharacteristics(
                InputDeviceCharacteristics.Controller | handFilter,
                HandControllers);

            for (int i = 0; i < HandControllers.Count; i++)
            {
                UnityEngine.XR.InputDevice dev = HandControllers[i];
                if (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool triggerBtn) && triggerBtn)
                {
                    return true;
                }
                if (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float triggerVal) && triggerVal > 0.55f)
                {
                    return true;
                }
            }
            return false;
        }

        private void EnsureAimPointerVisuals()
        {
            if (aimLine != null) return;

            Shader lineShader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            Shader reticleShader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");

            GameObject lineGo = new GameObject("ScrewdriverAimLine") { hideFlags = HideFlags.HideAndDontSave };
            aimLine = lineGo.AddComponent<LineRenderer>();
            aimLine.useWorldSpace = true;
            aimLine.positionCount = 2;
            aimLine.startWidth = pointerLineWidth;
            aimLine.endWidth = pointerLineWidth * 0.7f;
            aimLine.numCapVertices = 4;
            aimLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            aimLine.receiveShadows = false;
            if (lineShader != null)
            {
                aimLineMaterial = new Material(lineShader) { hideFlags = HideFlags.HideAndDontSave };
                aimLineMaterial.color = Color.white;
                aimLine.sharedMaterial = aimLineMaterial;
            }
            aimLine.enabled = false;

            aimReticle = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            aimReticle.name = "ScrewdriverAimReticle";
            aimReticle.hideFlags = HideFlags.HideAndDontSave;
            Collider col = aimReticle.GetComponent<Collider>();
            if (col != null) Destroy(col);
            Renderer reticleRenderer = aimReticle.GetComponent<Renderer>();
            if (reticleRenderer != null)
            {
                reticleRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                reticleRenderer.receiveShadows = false;
                if (reticleShader != null)
                {
                    aimReticleMaterial = new Material(reticleShader) { hideFlags = HideFlags.HideAndDontSave };
                    aimReticleMaterial.color = pointerActionableColor;
                    reticleRenderer.sharedMaterial = aimReticleMaterial;
                }
            }
            aimReticle.SetActive(false);
        }

        /// <summary>Adds subtle metallic fins on the chuck so rotational spin is unmistakably visible.</summary>
        private void CreateSpinIndicator()
        {
            if (spinPivot == null) return;
            if (spinPivot.Find("SpinIndicatorCollar") != null) return;

            GameObject collar = new GameObject("SpinIndicatorCollar");
            collar.transform.SetParent(spinPivot, false);
            collar.transform.localPosition = new Vector3(0f, 0f, 0.032f);

            Material accentMat = null;
            Shader litShader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (litShader != null)
            {
                accentMat = new Material(litShader) { hideFlags = HideFlags.HideAndDontSave };
                accentMat.color = new Color(0.32f, 0.85f, 0.92f, 1f);
            }

            for (int i = 0; i < 3; i++)
            {
                GameObject stripe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                stripe.name = $"SpinStripe_{i}";
                Destroy(stripe.GetComponent<Collider>());
                stripe.transform.SetParent(collar.transform, false);
                float angle = i * 120f;
                Quaternion rot = Quaternion.Euler(0f, 0f, angle);
                stripe.transform.localPosition = rot * new Vector3(0f, 0.0085f, 0f);
                stripe.transform.localRotation = rot;
                stripe.transform.localScale = new Vector3(0.0032f, 0.0030f, 0.024f);
                if (accentMat != null)
                {
                    stripe.GetComponent<Renderer>().sharedMaterial = accentMat;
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

        private void SetHoverHighlight(bool highlighted)
        {
            if (toolRenderers == null || propertyBlock == null) return;

            Color emission = highlighted ? hoverEmissionColor : Color.black;
            for (int i = 0; i < toolRenderers.Length; i++)
            {
                Renderer r = toolRenderers[i];
                if (r == null) continue;

                r.GetPropertyBlock(propertyBlock);
                propertyBlock.SetColor(EmissionColorId, emission);
                r.SetPropertyBlock(propertyBlock);
            }
        }
    }
}
