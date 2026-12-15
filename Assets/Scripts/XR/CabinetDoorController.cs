using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace XRFixIt.XR
{
    /// <summary>
    /// Controls a hinged cabinet door for both VR (XRSimpleInteractable select/hover/haptics)
    /// and Desktop (left-click raycast) with smooth hinge swing animation.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRSimpleInteractable))]
    public class CabinetDoorController : MonoBehaviour
    {
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        [Header("Hinge Settings")]
        [SerializeField] private Vector3 hingeAxis = Vector3.up;
        [SerializeField] private float closedAngle = 0f;
        [SerializeField] private float openAngle = 100f;
        [SerializeField] private float swingDuration = 0.45f;

        [Header("Interaction")]
        [SerializeField] private XRSimpleInteractable interactable;
        [SerializeField] private Renderer[] highlightRenderers;
        [SerializeField] private Color hoverEmissionColor = new Color(0.14f, 0.45f, 0.62f, 1f);
        [SerializeField] private float desktopInteractDistance = 3.5f;
        [SerializeField] private float hapticAmplitude = 0.22f;
        [SerializeField] private float hapticDuration = 0.05f;

        [Header("Audio (Optional)")]
        [SerializeField] private AudioSource audioSource;
        [SerializeField] private AudioClip openClip;
        [SerializeField] private AudioClip closeClip;

        private Quaternion baseLocalRotation;
        private float currentAngle;
        private Coroutine swingRoutine;
        private MaterialPropertyBlock propertyBlock;
        private bool desktopClickStartedOnDoor;
        private float desktopDragDistance;

        /// <summary>True when the door is open or swinging open.</summary>
        public bool IsOpen { get; private set; }

        /// <summary>Raised whenever the door toggles open or closed.</summary>
        public event Action<CabinetDoorController, bool> OnDoorStateChanged;

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
            baseLocalRotation = transform.localRotation;
            currentAngle = closedAngle;

            if (interactable == null)
            {
                interactable = GetComponent<XRSimpleInteractable>();
            }

            if (highlightRenderers == null || highlightRenderers.Length == 0)
            {
                highlightRenderers = GetComponentsInChildren<Renderer>(true);
            }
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
            SetHighlight(false);
            if (interactable == null) return;
            interactable.hoverEntered.RemoveListener(OnHoverEntered);
            interactable.hoverExited.RemoveListener(OnHoverExited);
            interactable.selectEntered.RemoveListener(OnSelectEntered);
        }

        private void Update()
        {
            if (!DesktopFallbackLocomotion.IsXRDisplayActive())
            {
                HandleDesktopClick();
            }
        }

        /// <summary>Toggles the door between open and closed.</summary>
        public void ToggleDoor(IXRInteractor interactor = null)
        {
            SetOpen(!IsOpen, interactor);
        }

        /// <summary>Smoothly opens or closes the door.</summary>
        public void SetOpen(bool open, IXRInteractor interactor = null)
        {
            if (IsOpen == open && swingRoutine == null) return;

            IsOpen = open;
            float targetAngle = IsOpen ? openAngle : closedAngle;

            if (swingRoutine != null)
            {
                StopCoroutine(swingRoutine);
            }
            swingRoutine = StartCoroutine(SwingToAngle(targetAngle));

            SendHaptic(interactor);
            PlayDoorSound(IsOpen);
            OnDoorStateChanged?.Invoke(this, IsOpen);
        }

        private IEnumerator SwingToAngle(float targetAngle)
        {
            float startAngle = currentAngle;
            float duration = Mathf.Max(0.05f, swingDuration);
            Vector3 axis = hingeAxis.sqrMagnitude > 0.0001f ? hingeAxis.normalized : Vector3.up;

            for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                currentAngle = Mathf.Lerp(startAngle, targetAngle, t);
                transform.localRotation = baseLocalRotation * Quaternion.AngleAxis(currentAngle, axis);
                yield return null;
            }

            currentAngle = targetAngle;
            transform.localRotation = baseLocalRotation * Quaternion.AngleAxis(currentAngle, axis);
            swingRoutine = null;
        }

        private void HandleDesktopClick()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null) return;

            if (mouse.leftButton.wasPressedThisFrame)
            {
                desktopClickStartedOnDoor = !IsPointerOverUi() && IsRayHittingThisDoor(mouse.position.ReadValue());
                desktopDragDistance = 0f;
            }
            else if (mouse.leftButton.isPressed && desktopClickStartedOnDoor)
            {
                desktopDragDistance += mouse.delta.ReadValue().magnitude;
            }
            else if (mouse.leftButton.wasReleasedThisFrame)
            {
                bool wasClick = desktopClickStartedOnDoor && desktopDragDistance < 6f;
                desktopClickStartedOnDoor = false;
                if (wasClick && IsRayHittingThisDoor(mouse.position.ReadValue()))
                {
                    ToggleDoor();
                }
            }
        }

        private bool IsRayHittingThisDoor(Vector2 screenPos)
        {
            Camera cam = Camera.main;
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

        private void OnHoverEntered(HoverEnterEventArgs args) => SetHighlight(true);

        private void OnHoverExited(HoverExitEventArgs args)
        {
            if (interactable == null || !interactable.isHovered)
            {
                SetHighlight(false);
            }
        }

        private void OnSelectEntered(SelectEnterEventArgs args)
        {
            ToggleDoor(args.interactorObject);
        }

        private void SendHaptic(IXRInteractor interactor)
        {
            if (interactor is XRBaseInputInteractor inputInteractor)
            {
                inputInteractor.SendHapticImpulse(hapticAmplitude, hapticDuration);
            }
        }

        private void PlayDoorSound(bool opening)
        {
            if (audioSource == null) return;
            AudioClip clip = opening ? openClip : closeClip;
            if (clip != null)
            {
                audioSource.PlayOneShot(clip);
            }
        }

        private void SetHighlight(bool highlighted)
        {
            if (highlightRenderers == null || propertyBlock == null) return;

            Color emission = highlighted ? hoverEmissionColor : Color.black;
            for (int i = 0; i < highlightRenderers.Length; i++)
            {
                Renderer r = highlightRenderers[i];
                if (r == null) continue;
                // Skip World-Space TMP/Canvas text renderers so labels stay crisp.
                if (r.GetComponent<TMPro.TMP_Text>() != null) continue;

                r.GetPropertyBlock(propertyBlock);
                propertyBlock.SetColor(EmissionColorId, emission);
                r.SetPropertyBlock(propertyBlock);
            }
        }
    }
}
