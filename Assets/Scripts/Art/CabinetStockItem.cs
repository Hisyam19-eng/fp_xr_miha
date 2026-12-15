using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRFixIt.Gameplay;

namespace XRFixIt.Art
{
    [RequireComponent(typeof(XRSimpleInteractable))]
    public sealed class CabinetStockItem : MonoBehaviour
    {
        public enum StockKind { Battery, Ram }
        [SerializeField] private StockKind kind;
        private XRSimpleInteractable interactable;
        private MissionManager mission;
        private void Awake()
        {
            interactable = GetComponent<XRSimpleInteractable>();
            mission = FindAnyObjectByType<MissionManager>();
            if (mission != null) mission.OnMissionStarted += HandleMissionStarted;
        }
        private void OnDestroy()
        {
            if (mission != null) mission.OnMissionStarted -= HandleMissionStarted;
        }
        private void HandleMissionStarted(RepairMissionDefinition _) => gameObject.SetActive(true);
        private void OnEnable() { if (interactable != null) interactable.selectEntered.AddListener(Selected); }
        private void OnDisable() { if (interactable != null) interactable.selectEntered.RemoveListener(Selected); }
        private void Selected(SelectEnterEventArgs args) => Supply();
        private void Update()
        {
            if (Mouse.current == null || !Mouse.current.leftButton.wasPressedThisFrame || Camera.main == null) return;
            var ray = Camera.main.ScreenPointToRay(Mouse.current.position.ReadValue());
            if (Physics.Raycast(ray, out var hit, 3f) && hit.collider.transform.IsChildOf(transform)) Supply();
        }
        private void Supply()
        {
            if (mission == null) return;
            bool accepted = kind == StockKind.Battery ? mission.NotifyNewBatterySupplied() : mission.NotifyNewRamSupplied();
            if (accepted) gameObject.SetActive(false);
        }
    }
}
