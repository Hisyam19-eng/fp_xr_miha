using System;
using System.Collections;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using XRFixIt.Story;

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
        private static readonly List<CabinetDoorController> RegisteredDoors = new List<CabinetDoorController>();

        /// <summary>All currently active cabinet doors in the scene.</summary>
        public static IReadOnlyList<CabinetDoorController> ActiveDoors => RegisteredDoors;

        /// <summary>True when at least one cabinet door is currently open.</summary>
        public static bool IsAnyDoorOpen
        {
            get
            {
                for (int i = 0; i < RegisteredDoors.Count; i++)
                {
                    if (RegisteredDoors[i] != null && RegisteredDoors[i].IsOpen) return true;
                }
                return false;
            }
        }

        /// <summary>Raised whenever any cabinet door opens or closes (used by Miha guidance).</summary>
        public static event Action<CabinetDoorController, bool> OnAnyDoorStateChanged;

        [Header("Hinge Settings")]
        [SerializeField] private Vector3 hingeAxis = Vector3.up;
        [SerializeField] private float closedAngle = 0f;
        [SerializeField] private float openAngle = 100f;
        [SerializeField] private float swingDuration = 0.45f;

        [Header("Interaction")]
        [SerializeField] private XRSimpleInteractable interactable;
        [SerializeField] private Renderer[] highlightRenderers;
        [SerializeField] private Color hoverEmissionColor = new Color(0.14f, 0.45f, 0.62f, 1f);
        [SerializeField] private float maxInteractDistance = 1.25f;
        [SerializeField] private float desktopInteractDistance = 1.8f;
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
        private Collider doorCollider;
        private MaxInteractionDistanceFilter distanceFilter;
        private XROrigin xrOrigin;
        private StorySequenceController story;

        /// <summary>True when the door is open or swinging open.</summary>
        public bool IsOpen { get; private set; }

        /// <summary>World-space center of this door's collider (for guidance markers).</summary>
        public Vector3 WorldCenter => doorCollider != null ? doorCollider.bounds.center : transform.position;

        /// <summary>Raised whenever this door toggles open or closed.</summary>
        public event Action<CabinetDoorController, bool> OnDoorStateChanged;

        private bool CanInteract => !PauseMenu.IsOpen && (story == null || story.CanUseWorkbench);

        private void Awake()
        {
            propertyBlock = new MaterialPropertyBlock();
            baseLocalRotation = transform.localRotation;
            currentAngle = closedAngle;
            doorCollider = GetComponent<Collider>();
            xrOrigin = FindAnyObjectByType<XROrigin>();
            story = FindAnyObjectByType<StorySequenceController>();

            if (interactable == null)
            {
                interactable = GetComponent<XRSimpleInteractable>();
            }

            if (highlightRenderers == null || highlightRenderers.Length == 0)
            {
                highlightRenderers = GetComponentsInChildren<Renderer>(true);
            }

            if (interactable != null && maxInteractDistance > 0f)
            {
                distanceFilter = MaxInteractionDistanceFilter.AttachTo(interactable, maxInteractDistance, doorCollider);
            }
        }

        private void OnDestroy()
        {
            MaxInteractionDistanceFilter.DetachFrom(interactable, distanceFilter);
            distanceFilter = null;
        }

        private void OnEnable()
        {
            if (!RegisteredDoors.Contains(this)) RegisteredDoors.Add(this);
            if (interactable == null) return;
            interactable.hoverEntered.AddListener(OnHoverEntered);
            interactable.hoverExited.AddListener(OnHoverExited);
            interactable.selectEntered.AddListener(OnSelectEntered);
        }

        private void OnDisable()
        {
            RegisteredDoors.Remove(this);
            SetHighlight(false);
            if (interactable == null) return;
            interactable.hoverEntered.RemoveListener(OnHoverEntered);
            interactable.hoverExited.RemoveListener(OnHoverExited);
            interactable.selectEntered.RemoveListener(OnSelectEntered);
        }

        private void Update()
        {
            if (!CanInteract)
            {
                desktopClickStartedOnDoor = false;
                return;
            }

            if (!DesktopFallbackLocomotion.IsXRDisplayActive())
            {
                HandleDesktopClick();
            }
        }

        /// <summary>Toggles the door between open and closed.</summary>
        public void ToggleDoor(IXRInteractor interactor = null)
        {
            if (!CanInteract) return;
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
            OnAnyDoorStateChanged?.Invoke(this, IsOpen);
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
            Camera cam = ResolveCamera();
            if (cam == null) return false;

            Ray ray = cam.ScreenPointToRay(screenPos);
            if (!Physics.Raycast(ray, out RaycastHit hit, desktopInteractDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            return hit.transform == transform || hit.transform.IsChildOf(transform);
        }

        private Camera ResolveCamera()
        {
            if (xrOrigin != null && xrOrigin.Camera != null) return xrOrigin.Camera;
            return Camera.main;
        }

        private static bool IsPointerOverUi()
        {
            return EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        }

        private void OnHoverEntered(HoverEnterEventArgs args)
        {
            if (CanInteract) SetHighlight(true);
        }

        private void OnHoverExited(HoverExitEventArgs args)
        {
            if (interactable == null || !interactable.isHovered)
            {
                SetHighlight(false);
            }
        }

        private void OnSelectEntered(SelectEnterEventArgs args)
        {
            if (!CanInteract) return;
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
                if (r.GetComponent<TMPro.TMP_Text>() != null) continue;

                r.GetPropertyBlock(propertyBlock);
                propertyBlock.SetColor(EmissionColorId, emission);
                r.SetPropertyBlock(propertyBlock);
            }
        }
    }
}
