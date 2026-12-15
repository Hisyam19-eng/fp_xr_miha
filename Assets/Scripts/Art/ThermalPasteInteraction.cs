using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRFixIt.Gameplay;

namespace XRFixIt.Art
{
    [RequireComponent(typeof(XRSimpleInteractable))]
    public sealed class ThermalPasteInteraction : MonoBehaviour
    {
        [SerializeField] private bool applyPaste;
        private XRSimpleInteractable interactable;
        private ThermalPasteZone zone;
        private void Awake()
        {
            interactable = GetComponent<XRSimpleInteractable>();
            zone = FindAnyObjectByType<ThermalPasteZone>();
        }
        private void OnEnable() { if (interactable != null) interactable.selectEntered.AddListener(Selected); }
        private void OnDisable() { if (interactable != null) interactable.selectEntered.RemoveListener(Selected); }
        private void Selected(SelectEnterEventArgs args) => Use();
        private void Update()
        {
            if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame || Camera.main == null) return;
            var ray = Camera.main.ScreenPointToRay(Mouse.current.position.ReadValue());
            if (Physics.Raycast(ray, out var hit, 3f) && hit.collider.transform.IsChildOf(transform)) Use();
        }
        private void Use()
        {
            if (zone == null) return;
            if (applyPaste) zone.ApplyFreshPaste();
            else zone.CleanOldPaste();
        }
    }
}
