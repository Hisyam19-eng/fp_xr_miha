using System;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using XRFixIt.Story;
using XRFixIt.XR;

namespace XRFixIt.Gameplay
{
    /// <summary>Condition of the CPU thermal paste under the cooling heatsink.</summary>
    public enum ThermalPasteState
    {
        OldPaste,
        Cleaned,
        FreshPasteApplied
    }

    /// <summary>
    /// Tracks the CPU thermal paste state for the ReplaceThermalPaste mission and toggles
    /// optional old/new paste visuals once the heatsink has been removed.
    /// </summary>
    [DisallowMultipleComponent]
    public class ThermalPasteZone : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private LaptopDisassemblyManager disassemblyManager;
        [SerializeField] private string heatsinkPartName = "Modul Cooling & Heatsink";
        [SerializeField] private GameObject oldPasteVisual;
        [SerializeField] private GameObject freshPasteVisual;
        [SerializeField] private Collider pasteInteractionCollider;
        [SerializeField] private XRSimpleInteractable pasteInteractable;

        [Header("Rules")]
        [SerializeField] private bool requireCleaningBeforeApply = true;
        [SerializeField] private float desktopInteractDistance = 3.5f;

        private XROrigin xrOrigin;
        private StorySequenceController story;

        /// <summary>Current thermal paste state on the CPU.</summary>
        public ThermalPasteState State { get; private set; } = ThermalPasteState.OldPaste;

        /// <summary>World-space position of the CPU thermal paste spot (for Miha guidance and syringe snap).</summary>
        public Vector3 InteractionWorldPosition
        {
            get
            {
                if (pasteInteractionCollider != null) return pasteInteractionCollider.bounds.center;
                if (oldPasteVisual != null) return oldPasteVisual.transform.position;
                return transform.position;
            }
        }

        /// <summary>Raised whenever the thermal paste state changes.</summary>
        public event Action<ThermalPasteState> OnPasteStateChanged;

        private bool CanInteract => !PauseMenu.IsOpen && (story == null || story.CanUseWorkbench);

        private void Awake()
        {
            if (disassemblyManager == null)
            {
                disassemblyManager = GetComponentInParent<LaptopDisassemblyManager>();
            }
            xrOrigin = FindAnyObjectByType<XROrigin>();
            story = FindAnyObjectByType<StorySequenceController>();
            RefreshVisuals();
        }

        private void OnEnable()
        {
            if (pasteInteractable != null)
            {
                pasteInteractable.selectEntered.AddListener(OnPasteZoneSelected);
            }
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved += HandlePartStateChanged;
                disassemblyManager.OnPartInstalled += HandlePartStateChanged;
            }
            RefreshInteractionCollider();
        }

        private void OnDisable()
        {
            if (pasteInteractable != null)
            {
                pasteInteractable.selectEntered.RemoveListener(OnPasteZoneSelected);
            }
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved -= HandlePartStateChanged;
                disassemblyManager.OnPartInstalled -= HandlePartStateChanged;
            }
        }

        private void Update()
        {
            if (!CanInteract) return;
            if (DesktopFallbackLocomotion.IsXRDisplayActive()) return;
            if (SparePartItem.ActiveDesktopHeldItem != null) return;
            if (State != ThermalPasteState.OldPaste || !IsCpuExposed()) return;

            Mouse mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return;
            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return;

            Camera cam = xrOrigin != null && xrOrigin.Camera != null ? xrOrigin.Camera : Camera.main;
            if (cam == null) return;

            Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            if (!Physics.Raycast(ray, out RaycastHit hit, desktopInteractDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Collide))
            {
                return;
            }

            if (IsPasteZoneHit(hit.collider))
            {
                if (CleanOldPaste())
                {
                    disassemblyManager?.ShowFeedback("Pasta termal lama dibersihkan! Ambil Pasta Termal dari lemari.");
                }
            }
        }

        /// <summary>True when the heatsink is removed so the CPU die is exposed.</summary>
        public bool IsCpuExposed()
        {
            if (disassemblyManager == null) return true;
            LaptopDisassemblyPart heatsink = disassemblyManager.FindPartByName(heatsinkPartName);
            return heatsink == null || heatsink.IsRemoved;
        }

        /// <summary>Cleans old dried thermal paste if the CPU is exposed.</summary>
        public bool CleanOldPaste()
        {
            if (!IsCpuExposed() || State != ThermalPasteState.OldPaste) return false;
            SetState(ThermalPasteState.Cleaned);
            return true;
        }

        /// <summary>Applies fresh thermal paste to the CPU if exposed and ready.</summary>
        public bool ApplyFreshPaste()
        {
            if (!IsCpuExposed()) return false;
            if (requireCleaningBeforeApply && State == ThermalPasteState.OldPaste) return false;
            if (State == ThermalPasteState.FreshPasteApplied) return false;

            SetState(ThermalPasteState.FreshPasteApplied);
            return true;
        }

        /// <summary>Resets the CPU back to old thermal paste for a new mission.</summary>
        public void ResetPasteState()
        {
            SetState(ThermalPasteState.OldPaste);
        }

        private void OnPasteZoneSelected(SelectEnterEventArgs _)
        {
            if (!CanInteract) return;
            if (CleanOldPaste())
            {
                disassemblyManager?.ShowFeedback("Pasta termal lama dibersihkan! Ambil Pasta Termal dari lemari.");
            }
        }

        private void HandlePartStateChanged(LaptopDisassemblyPart _)
        {
            RefreshInteractionCollider();
        }

        private bool IsPasteZoneHit(Collider hitCol)
        {
            if (hitCol == null) return false;
            if (pasteInteractionCollider != null && hitCol == pasteInteractionCollider) return true;
            if (oldPasteVisual != null && hitCol.transform.IsChildOf(oldPasteVisual.transform)) return true;
            return false;
        }

        private void SetState(ThermalPasteState newState)
        {
            if (State == newState) return;
            State = newState;
            RefreshVisuals();
            OnPasteStateChanged?.Invoke(State);
        }

        private void RefreshVisuals()
        {
            if (oldPasteVisual != null)
            {
                oldPasteVisual.SetActive(State == ThermalPasteState.OldPaste);
            }
            if (freshPasteVisual != null)
            {
                freshPasteVisual.SetActive(State == ThermalPasteState.FreshPasteApplied);
            }
            RefreshInteractionCollider();
        }

        private void RefreshInteractionCollider()
        {
            if (pasteInteractionCollider != null)
            {
                // Only enable when the heatsink is removed so it never blocks unscrewing/removing the heatsink.
                pasteInteractionCollider.enabled = IsCpuExposed() && State != ThermalPasteState.FreshPasteApplied;
            }
        }
    }
}
