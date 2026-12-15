using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRFixIt.Story;

namespace XRFixIt.Art
{
    [RequireComponent(typeof(Animator))]
    public sealed class AnimatedArtDoor : MonoBehaviour
    {
        [SerializeField] private bool followsStory;
        private Animator animator;
        private XRSimpleInteractable interactable;
        private StorySequenceController story;
        private bool open;
        private void Awake()
        {
            animator = GetComponent<Animator>();
            interactable = GetComponent<XRSimpleInteractable>();
            story = FindAnyObjectByType<StorySequenceController>();
        }
        private void OnEnable()
        {
            if (interactable != null) interactable.selectEntered.AddListener(Selected);
            if (followsStory && story != null) story.OnPhaseChanged += PhaseChanged;
        }
        private void OnDisable()
        {
            if (interactable != null) interactable.selectEntered.RemoveListener(Selected);
            if (followsStory && story != null) story.OnPhaseChanged -= PhaseChanged;
        }
        private void Selected(SelectEnterEventArgs args) => Toggle();
        private void Update()
        {
            if (followsStory || Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame) return;
            var camera = Camera.main;
            if (camera == null) return;
            Ray ray = camera.ScreenPointToRay(Mouse.current.position.ReadValue());
            if (Physics.Raycast(ray, out var hit, 3f) && hit.collider.transform.IsChildOf(transform)) Toggle();
        }
        private void PhaseChanged(StoryPhase phase)
        {
            if (phase == StoryPhase.ClientComplaint) SetOpen(true);
            else if (phase == StoryPhase.WakeUp || phase == StoryPhase.WaitingForDoor) SetOpen(false);
        }
        private void Toggle() => SetOpen(!open);
        public void SetOpen(bool value)
        {
            if (open == value) return;
            open = value;
            animator.Play(open ? "Open" : "Close", 0, 0);
        }
    }
}
