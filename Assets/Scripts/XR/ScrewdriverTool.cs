using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace XRFixIt.XR
{
    /// <summary>
    /// Controls a VR-grabbable screwdriver: hover highlighting, controller haptics,
    /// trigger-driven bit spinning while held, and automatic desk return if dropped.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRGrabInteractable))]
    [RequireComponent(typeof(Rigidbody))]
    public class ScrewdriverTool : MonoBehaviour
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly List<UnityEngine.XR.InputDevice> LeftControllers = new List<UnityEngine.XR.InputDevice>();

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

        [Header("Desk Return Safety")]
        [SerializeField] private float minWorldY = 0.25f;
        [SerializeField] private float maxDistanceFromHome = 2.5f;

        private MaterialPropertyBlock propertyBlock;
        private IXRInteractor holdingInteractor;
        private Vector3 homePosition;
        private Quaternion homeRotation;
        private bool hasHomePose;
        private bool activatedByGrabTrigger;
        private float nextSpinHapticTime;

        /// <summary>True while a VR controller or hand is holding the screwdriver.</summary>
        public bool IsHeld => grabInteractable != null && grabInteractable.isSelected;

        /// <summary>True while the player holds Activate (trigger) while holding the screwdriver.</summary>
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

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
            if (grabInteractable == null) grabInteractable = GetComponent<XRGrabInteractable>();
            if (toolRigidbody == null) toolRigidbody = GetComponent<Rigidbody>();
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
            SetHoverHighlight(false);

            if (grabInteractable == null) return;
            grabInteractable.hoverEntered.RemoveListener(OnHoverEntered);
            grabInteractable.hoverExited.RemoveListener(OnHoverExited);
            grabInteractable.selectEntered.RemoveListener(OnSelectEntered);
            grabInteractable.selectExited.RemoveListener(OnSelectExited);
            grabInteractable.activated.RemoveListener(OnActivated);
            grabInteractable.deactivated.RemoveListener(OnDeactivated);
        }

        private void Update()
        {
            if (IsHeld)
            {
                bool leftTriggerPressed = IsLeftControllerTriggerPressed();
                bool desktopSpinPressed = Keyboard.current != null && desktopSpinKey != Key.None && Keyboard.current[desktopSpinKey].isPressed;
                IsSpinning = leftTriggerPressed || activatedByGrabTrigger || desktopSpinPressed;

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
            SetHoverHighlight(false);
            SendHaptic(args.interactorObject);
        }

        private void OnSelectExited(SelectExitEventArgs args)
        {
            if (holdingInteractor == args.interactorObject) holdingInteractor = null;
            IsSpinning = false;
            activatedByGrabTrigger = false;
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
            }
        }

        private void OnDeactivated(DeactivateEventArgs args)
        {
            activatedByGrabTrigger = false;
        }

        private void EnsurePhysicalGravity()
        {
            if (toolRigidbody == null || IsHeld) return;
            if (toolRigidbody.isKinematic) toolRigidbody.isKinematic = false;
            if (!toolRigidbody.useGravity) toolRigidbody.useGravity = true;
        }

        private static bool IsLeftControllerTriggerPressed()
        {
            LeftControllers.Clear();
            InputDevices.GetDevicesWithCharacteristics(
                InputDeviceCharacteristics.Controller | InputDeviceCharacteristics.Left,
                LeftControllers);

            for (int i = 0; i < LeftControllers.Count; i++)
            {
                UnityEngine.XR.InputDevice dev = LeftControllers[i];
                if (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool triggerBtn) && triggerBtn)
                {
                    return true;
                }
                if (dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float triggerVal) && triggerVal > 0.35f)
                {
                    return true;
                }
            }
            return false;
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
