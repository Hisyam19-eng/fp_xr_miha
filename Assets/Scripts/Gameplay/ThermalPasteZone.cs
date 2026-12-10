using System;
using UnityEngine;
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

        [Header("Rules")]
        [SerializeField] private bool requireCleaningBeforeApply = true;

        /// <summary>Current thermal paste state on the CPU.</summary>
        public ThermalPasteState State { get; private set; } = ThermalPasteState.OldPaste;

        /// <summary>Raised whenever the thermal paste state changes.</summary>
        public event Action<ThermalPasteState> OnPasteStateChanged;

        private void Awake()
        {
            if (disassemblyManager == null)
            {
                disassemblyManager = GetComponentInParent<LaptopDisassemblyManager>();
            }
            RefreshVisuals();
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
        }
    }
}
