using System;
using System.Collections.Generic;
using UnityEngine;
using XRFixIt.XR;

namespace XRFixIt.Gameplay
{
    /// <summary>
    /// Manages the active laptop repair mission (Replace Battery, Add RAM, or Replace Thermal Paste),
    /// supports random mission selection for NPC requests, and broadcasts mission progress events.
    /// </summary>
    [DisallowMultipleComponent]
    public class MissionManager : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private LaptopDisassemblyManager disassemblyManager;
        [SerializeField] private ThermalPasteZone thermalPasteZone;

        [Header("Part Names")]
        [SerializeField] private string batteryPartName = "Baterai";
        [SerializeField] private string ramPartName = "Modul RAM";
        [SerializeField] private string heatsinkPartName = "Modul Cooling & Heatsink";

        [Header("Configuration")]
        [SerializeField] private bool autoStartRandomOnStart = true;
        [Tooltip("Jarak minimum misi lain sebelum kasus yang sama boleh muncul lagi setelah semua kasus selesai.")]
        [SerializeField, Min(1)] private int minRepeatSpacing = 1;
        [SerializeField] private List<RepairMissionDefinition> missionCatalog = new List<RepairMissionDefinition>();

        private readonly HashSet<RepairMissionType> completedMissionTypes = new HashSet<RepairMissionType>();
        private readonly HashSet<RepairMissionType> remainingInReplayCycle = new HashSet<RepairMissionType>();
        private readonly List<RepairMissionType> recentMissionHistory = new List<RepairMissionType>();
        private RepairMissionType? lastPlayedMission;

        /// <summary>Current lifecycle status of the mission.</summary>
        public MissionStatus Status { get; private set; } = MissionStatus.NotStarted;

        /// <summary>Definition of the currently active or last completed mission.</summary>
        public RepairMissionDefinition ActiveMission { get; private set; }

        /// <summary>Current step hint shown in the HUD and shared with Miha.</summary>
        public string CurrentStepHint { get; private set; } = "Menunggu misi perbaikan laptop.";

        /// <summary>Total number of distinct mission types available in the catalog.</summary>
        public int TotalUniqueMissions
        {
            get
            {
                EnsureDefaultCatalog();
                return CollectUniqueCatalogTypes().Count;
            }
        }

        /// <summary>Number of distinct mission cases completed at least once in this session.</summary>
        public int CompletedUniqueMissionsCount => completedMissionTypes.Count;

        /// <summary>Total number of missions completed in this session (including replays).</summary>
        public int TotalCompletedMissionsCount { get; private set; }

        /// <summary>True once every unique mission case in the catalog has been completed at least once.</summary>
        public bool HasCompletedAllUniqueMissions
        {
            get
            {
                int total = TotalUniqueMissions;
                return total > 0 && completedMissionTypes.Count >= total;
            }
        }

        /// <summary>Ordered history of recently completed missions (oldest to newest).</summary>
        public IReadOnlyList<RepairMissionType> RecentMissionHistory => recentMissionHistory;

        /// <summary>Returns true if the given mission type has already been completed at least once.</summary>
        public bool HasCompletedMissionType(RepairMissionType missionType) => completedMissionTypes.Contains(missionType);

        /// <summary>Raised when a mission begins.</summary>
        public event Action<RepairMissionDefinition> OnMissionStarted;

        /// <summary>Raised when the current objective hint updates.</summary>
        public event Action<string> OnMissionStepChanged;

        /// <summary>Raised when the active mission is completed.</summary>
        public event Action<RepairMissionDefinition> OnMissionCompleted;

        private void Awake()
        {
            if (disassemblyManager == null) disassemblyManager = GetComponent<LaptopDisassemblyManager>();
            if (thermalPasteZone == null) thermalPasteZone = GetComponentInChildren<ThermalPasteZone>(true);
            EnsureDefaultCatalog();
        }

        private void OnEnable()
        {
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved += HandlePartStateChanged;
                disassemblyManager.OnPartInstalled += HandlePartStateChanged;
            }
            if (thermalPasteZone != null)
            {
                thermalPasteZone.OnPasteStateChanged += HandlePasteStateChanged;
            }
        }

        private void OnDisable()
        {
            if (disassemblyManager != null)
            {
                disassemblyManager.OnPartRemoved -= HandlePartStateChanged;
                disassemblyManager.OnPartInstalled -= HandlePartStateChanged;
            }
            if (thermalPasteZone != null)
            {
                thermalPasteZone.OnPasteStateChanged -= HandlePasteStateChanged;
            }
        }

        private void Start()
        {
            if (autoStartRandomOnStart && Status == MissionStatus.NotStarted)
            {
                StartRandomMission();
            }
        }

        /// <summary>
        /// Picks the next repair mission at random:
        /// 1. Prioritizes cases that have not been completed yet.
        /// 2. Once all cases are completed, replays from a balanced cycle while avoiding close/consecutive repeats.
        /// </summary>
        public RepairMissionDefinition StartRandomMission()
        {
            EnsureDefaultCatalog();
            if (missionCatalog.Count == 0) return null;

            RepairMissionType nextType = PickNextRandomMissionType();
            return StartMission(nextType);
        }

        /// <summary>
        /// Selects the next mission type using uncompleted-first randomization, and once all unique cases
        /// are completed, chooses randomly from a fresh cycle while preventing back-to-back / closely spaced repeats.
        /// </summary>
        public RepairMissionType PickNextRandomMissionType()
        {
            EnsureDefaultCatalog();
            List<RepairMissionType> allTypes = CollectUniqueCatalogTypes();
            if (allTypes.Count == 0) return RepairMissionType.ReplaceBattery;
            if (allTypes.Count == 1) return allTypes[0];

            // Phase 1: Randomize exclusively among mission cases that have not been completed yet.
            List<RepairMissionType> uncompleted = new List<RepairMissionType>(allTypes.Count);
            for (int i = 0; i < allTypes.Count; i++)
            {
                if (!completedMissionTypes.Contains(allTypes[i]))
                {
                    uncompleted.Add(allTypes[i]);
                }
            }

            if (uncompleted.Count > 0)
            {
                List<RepairMissionType> filteredUncompleted = FilterOutRecent(uncompleted, 1);
                List<RepairMissionType> pool = filteredUncompleted.Count > 0 ? filteredUncompleted : uncompleted;
                return pool[UnityEngine.Random.Range(0, pool.Count)];
            }

            // Phase 2: All cases have been completed at least once.
            // Refill the replay cycle bag when exhausted, then pick randomly while enforcing non-close spacing.
            if (remainingInReplayCycle.Count == 0)
            {
                for (int i = 0; i < allTypes.Count; i++)
                {
                    remainingInReplayCycle.Add(allTypes[i]);
                }
            }

            List<RepairMissionType> cycleCandidates = new List<RepairMissionType>(remainingInReplayCycle.Count);
            for (int i = 0; i < allTypes.Count; i++)
            {
                if (remainingInReplayCycle.Contains(allTypes[i]))
                {
                    cycleCandidates.Add(allTypes[i]);
                }
            }

            // Determine cooldown window so the same case never appears back-to-back (or too close when 4+ cases exist).
            int desiredSpacing = allTypes.Count >= 4
                ? Mathf.Max(minRepeatSpacing, allTypes.Count - 2)
                : minRepeatSpacing;
            int maxCooldown = Mathf.Clamp(desiredSpacing, 1, allTypes.Count - 1);

            for (int cooldown = maxCooldown; cooldown >= 1; cooldown--)
            {
                List<RepairMissionType> spaced = FilterOutRecent(cycleCandidates, cooldown);
                if (spaced.Count > 0)
                {
                    return spaced[UnityEngine.Random.Range(0, spaced.Count)];
                }
            }

            // Fallback across all types if current cycle candidates were all inside the cooldown window.
            for (int cooldown = maxCooldown; cooldown >= 1; cooldown--)
            {
                List<RepairMissionType> spaced = FilterOutRecent(allTypes, cooldown);
                if (spaced.Count > 0)
                {
                    return spaced[UnityEngine.Random.Range(0, spaced.Count)];
                }
            }

            return cycleCandidates.Count > 0
                ? cycleCandidates[UnityEngine.Random.Range(0, cycleCandidates.Count)]
                : allTypes[UnityEngine.Random.Range(0, allTypes.Count)];
        }

        private List<RepairMissionType> CollectUniqueCatalogTypes()
        {
            List<RepairMissionType> unique = new List<RepairMissionType>(missionCatalog.Count);
            for (int i = 0; i < missionCatalog.Count; i++)
            {
                if (missionCatalog[i] == null) continue;
                RepairMissionType t = missionCatalog[i].missionType;
                if (!unique.Contains(t))
                {
                    unique.Add(t);
                }
            }
            return unique;
        }

        private List<RepairMissionType> FilterOutRecent(List<RepairMissionType> candidates, int cooldownCount)
        {
            List<RepairMissionType> result = new List<RepairMissionType>(candidates.Count);
            if (cooldownCount <= 0)
            {
                result.AddRange(candidates);
                return result;
            }

            HashSet<RepairMissionType> blocked = new HashSet<RepairMissionType>();
            if (lastPlayedMission.HasValue)
            {
                blocked.Add(lastPlayedMission.Value);
            }

            int startIdx = Mathf.Max(0, recentMissionHistory.Count - cooldownCount);
            for (int i = recentMissionHistory.Count - 1; i >= startIdx && blocked.Count < cooldownCount; i--)
            {
                blocked.Add(recentMissionHistory[i]);
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                if (!blocked.Contains(candidates[i]))
                {
                    result.Add(candidates[i]);
                }
            }

            return result;
        }

        /// <summary>Returns the mission definition for <paramref name="missionType"/> (initializing defaults if needed).</summary>
        public RepairMissionDefinition GetMissionDefinition(RepairMissionType missionType)
        {
            EnsureDefaultCatalog();
            return FindDefinition(missionType);
        }

        /// <summary>Starts the specified repair mission type.</summary>
        public RepairMissionDefinition StartMission(RepairMissionType missionType)
        {
            EnsureDefaultCatalog();

            RepairMissionDefinition def = FindDefinition(missionType);
            if (def == null)
            {
                Debug.LogWarning($"[MissionManager] Definisi misi {missionType} tidak ditemukan.");
                return null;
            }

            ActiveMission = def;
            lastPlayedMission = missionType;
            Status = MissionStatus.InProgress;
            CurrentStepHint = string.IsNullOrWhiteSpace(def.initialHint) ? def.description : def.initialHint;

            ResetMissionTargets();
            OnMissionStarted?.Invoke(ActiveMission);
            OnMissionStepChanged?.Invoke(CurrentStepHint);
            EvaluateMissionProgress();
            return ActiveMission;
        }

        /// <summary>Called when the user supplies a new battery from the cabinet.</summary>
        public bool NotifyNewBatterySupplied()
        {
            if (Status != MissionStatus.InProgress || ActiveMission?.missionType != RepairMissionType.ReplaceBattery)
            {
                return false;
            }

            LaptopDisassemblyPart battery = disassemblyManager != null ? disassemblyManager.FindPartByName(batteryPartName) : null;
            if (battery == null || !battery.IsRemoved) return false;

            battery.MarkReplacedWithNew(true);
            EvaluateMissionProgress();
            return true;
        }

        /// <summary>Called when the user supplies a new RAM module from the cabinet.</summary>
        public bool NotifyNewRamSupplied()
        {
            if (Status != MissionStatus.InProgress || ActiveMission?.missionType != RepairMissionType.AddRam)
            {
                return false;
            }

            LaptopDisassemblyPart ram = disassemblyManager != null ? disassemblyManager.FindPartByName(ramPartName) : null;
            if (ram == null || !ram.IsRemoved) return false;

            ram.MarkReplacedWithNew(true);
            EvaluateMissionProgress();
            return true;
        }

        /// <summary>
        /// True when the active mission requires taking a replacement part or thermal paste from the
        /// cabinet before reinstalling <paramref name="part"/>.
        /// </summary>
        public bool RequiresCabinetActionBeforeReinstall(LaptopDisassemblyPart part, out string reason)
        {
            reason = null;
            if (Status != MissionStatus.InProgress || ActiveMission == null || part == null)
            {
                return false;
            }

            switch (ActiveMission.missionType)
            {
                case RepairMissionType.ReplaceBattery:
                    if (!part.HasNewReplacement && IsPartMatch(part, batteryPartName))
                    {
                        reason = "Ambil Baterai baru dari lemari terlebih dahulu!";
                        return true;
                    }
                    break;

                case RepairMissionType.AddRam:
                    if (!part.HasNewReplacement && IsPartMatch(part, ramPartName))
                    {
                        reason = "Ambil Modul RAM baru dari lemari terlebih dahulu!";
                        return true;
                    }
                    break;

                case RepairMissionType.ReplaceThermalPaste:
                    if (IsPartMatch(part, heatsinkPartName) &&
                        thermalPasteZone != null &&
                        thermalPasteZone.State != ThermalPasteState.FreshPasteApplied)
                    {
                        reason = thermalPasteZone.State == ThermalPasteState.OldPaste
                            ? "Bersihkan pasta termal lama pada CPU dulu!"
                            : "Ambil Pasta Termal dari lemari dan oleskan ke CPU dulu!";
                        return true;
                    }
                    break;
            }

            return false;
        }

        private static bool IsPartMatch(LaptopDisassemblyPart part, string expectedName)
        {
            return string.Equals(part.DisplayName, expectedName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(part.name, expectedName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Evaluates the active mission's progress and completes it when all rules pass.</summary>
        public void EvaluateMissionProgress()
        {
            if (Status != MissionStatus.InProgress || ActiveMission == null || disassemblyManager == null) return;

            bool allReassembled = disassemblyManager.AreAllPartsInstalled();
            switch (ActiveMission.missionType)
            {
                case RepairMissionType.ReplaceBattery:
                    EvaluateReplacementMission(batteryPartName, "Baterai", allReassembled);
                    break;
                case RepairMissionType.AddRam:
                    EvaluateReplacementMission(ramPartName, "Modul RAM", allReassembled);
                    break;
                case RepairMissionType.ReplaceThermalPaste:
                    EvaluateThermalPasteMission(allReassembled);
                    break;
            }
        }

        /// <summary>Updates the current step hint while a mission is in progress.</summary>
        public void SetStepHint(string hint)
        {
            if (string.IsNullOrWhiteSpace(hint) || hint == CurrentStepHint) return;
            CurrentStepHint = hint;
            OnMissionStepChanged?.Invoke(CurrentStepHint);
        }

        /// <summary>Marks the active mission as completed and notifies listeners.</summary>
        public void CompleteActiveMission()
        {
            if (Status != MissionStatus.InProgress || ActiveMission == null) return;

            Status = MissionStatus.Completed;
            completedMissionTypes.Add(ActiveMission.missionType);
            remainingInReplayCycle.Remove(ActiveMission.missionType);
            recentMissionHistory.Add(ActiveMission.missionType);
            if (recentMissionHistory.Count > 32)
            {
                recentMissionHistory.RemoveAt(0);
            }
            TotalCompletedMissionsCount++;

            CurrentStepHint = $"Misi selesai: {ActiveMission.title}";
            OnMissionStepChanged?.Invoke(CurrentStepHint);
            OnMissionCompleted?.Invoke(ActiveMission);
        }

        /// <summary>Resets mission state back to NotStarted.</summary>
        public void ResetMission()
        {
            ActiveMission = null;
            Status = MissionStatus.NotStarted;
            CurrentStepHint = "Menunggu misi perbaikan laptop.";
            OnMissionStepChanged?.Invoke(CurrentStepHint);
        }

        /// <summary>Formatted single-line summary suitable for the disassembly HUD.</summary>
        public string GetMissionSummaryForHud()
        {
            if (ActiveMission == null || Status == MissionStatus.NotStarted)
            {
                return "Misi: Belum dimulai";
            }

            string statusTag = Status == MissionStatus.Completed ? " [SELESAI]" : string.Empty;
            return $"Misi: {ActiveMission.title}{statusTag}";
        }

        /// <summary>Detailed summary passed into Miha's LLM system prompt.</summary>
        public string GetMissionSummaryForAssistant()
        {
            string progressInfo = $"Progres sesi: {CompletedUniqueMissionsCount}/{TotalUniqueMissions} kasus unik selesai, total {TotalCompletedMissionsCount} misi selesai.";
            if (ActiveMission == null || Status == MissionStatus.NotStarted)
            {
                return $"Belum ada misi aktif. {progressInfo}";
            }

            string completionHint = Status == MissionStatus.Completed
                ? " User sudah menyelesaikan misi ini. Catatan order misi berikutnya sudah tertempel di Papan Misi (papan gabus di dinding depan meja); user bisa istirahat dulu atau mengambil catatan di Papan Misi kapan saja saat siap."
                : string.Empty;

            return $"Misi aktif: {ActiveMission.title} ({ActiveMission.missionType}), " +
                   $"Status: {Status}, Deskripsi: {ActiveMission.description}, " +
                   $"Langkah saat ini: {CurrentStepHint}. {progressInfo}{completionHint}";
        }

        /// <summary>Live summary of the interactive cabinet, shelves, held spare part, and CPU paste state for Miha.</summary>
        public string GetCabinetContextForAssistant()
        {
            string doorStatus = CabinetDoorController.IsAnyDoorOpen ? "terbuka" : "tertutup";
            SparePartItem held = SparePartItem.GetCurrentlyHeldItem();
            string heldText = held != null ? held.DisplayName : "tidak ada";
            string pasteText = thermalPasteZone != null
                ? thermalPasteZone.State switch
                {
                    ThermalPasteState.OldPaste => "pasta lama belum dibersihkan (klik/pilih area CPU setelah heatsink dilepas)",
                    ThermalPasteState.Cleaned => "CPU sudah bersih, siap diolesi pasta termal baru dari lemari",
                    ThermalPasteState.FreshPasteApplied => "pasta termal baru sudah dioleskan",
                    _ => "tidak diketahui"
                }
                : "tidak tersedia";

            return "Lokasi lemari: Lemari kayu berpintu dua berlabel 'STOK KOMPONEN' / 'LEMARI SPARE PART' berada di sebelah kiri meja kerja. " +
                   "Susunan rak: Rak Atas = Pasta Termal CPU (suntikan), Rak Tengah = Modul RAM baru, Rak Bawah = Baterai laptop baru. " +
                   "Cara pakai: klik/grab pintu lemari untuk membuka, ambil komponen dari rak (klik di Desktop atau grab di VR), lalu dekatkan/klik ke laptop di meja untuk memasang. " +
                   $"Status pintu lemari saat ini: {doorStatus}. " +
                   $"Komponen cadangan yang sedang dipegang user: {heldText}. " +
                   $"Status pasta termal CPU: {pasteText}.";
        }

        /// <summary>
        /// Resolves a world-space guidance target and step instruction when the active mission
        /// currently waits for a cabinet door, spare part pickup, or CPU thermal paste action.
        /// </summary>
        public bool TryGetCabinetOrPasteGuidance(out Vector3 targetWorldPos, out string instruction)
        {
            targetWorldPos = Vector3.zero;
            instruction = null;

            if (Status != MissionStatus.InProgress || ActiveMission == null || disassemblyManager == null)
            {
                return false;
            }

            switch (ActiveMission.missionType)
            {
                case RepairMissionType.ReplaceBattery:
                    return TryResolveReplacementCabinetGuidance(
                        batteryPartName, SparePartType.Battery, "Baterai baru", "rak bawah",
                        out targetWorldPos, out instruction);

                case RepairMissionType.AddRam:
                    return TryResolveReplacementCabinetGuidance(
                        ramPartName, SparePartType.Ram, "Modul RAM baru", "rak tengah",
                        out targetWorldPos, out instruction);

                case RepairMissionType.ReplaceThermalPaste:
                    return TryResolveThermalPasteGuidance(out targetWorldPos, out instruction);
            }

            return false;
        }

        private bool TryResolveReplacementCabinetGuidance(
            string partName,
            SparePartType spareType,
            string partLabel,
            string shelfLabel,
            out Vector3 targetWorldPos,
            out string instruction)
        {
            targetWorldPos = Vector3.zero;
            instruction = null;

            LaptopDisassemblyPart laptopPart = disassemblyManager.FindPartByName(partName);
            if (laptopPart == null || !laptopPart.IsRemoved || laptopPart.HasNewReplacement)
            {
                return false;
            }

            SparePartItem held = SparePartItem.GetCurrentlyHeldItem();
            if (held != null && held.PartType == spareType)
            {
                targetWorldPos = disassemblyManager.transform.position + Vector3.up * 0.04f;
                instruction = $"Bawa dan pasang {partLabel} ke laptop di meja.";
                return true;
            }

            if (!CabinetDoorController.IsAnyDoorOpen && CabinetDoorController.ActiveDoors.Count > 0)
            {
                CabinetDoorController door = CabinetDoorController.ActiveDoors[0];
                if (door != null)
                {
                    targetWorldPos = door.WorldCenter;
                    instruction = $"Buka lemari stok komponen, lalu ambil {partLabel} di {shelfLabel}.";
                    return true;
                }
            }

            SparePartItem available = SparePartItem.FindAvailableByType(spareType);
            if (available != null)
            {
                targetWorldPos = available.WorldCenter;
                instruction = $"Ambil {partLabel} dari {shelfLabel} lemari, lalu pasang ke laptop.";
                return true;
            }

            return false;
        }

        private bool TryResolveThermalPasteGuidance(out Vector3 targetWorldPos, out string instruction)
        {
            targetWorldPos = Vector3.zero;
            instruction = null;

            LaptopDisassemblyPart heatsink = disassemblyManager.FindPartByName(heatsinkPartName);
            if (heatsink == null || !heatsink.IsRemoved || thermalPasteZone == null ||
                thermalPasteZone.State == ThermalPasteState.FreshPasteApplied)
            {
                return false;
            }

            if (thermalPasteZone.State == ThermalPasteState.OldPaste)
            {
                targetWorldPos = thermalPasteZone.InteractionWorldPosition;
                instruction = "Bersihkan pasta termal lama pada area CPU (klik atau pilih area CPU).";
                return true;
            }

            SparePartItem held = SparePartItem.GetCurrentlyHeldItem();
            if (held != null && held.PartType == SparePartType.ThermalPaste)
            {
                targetWorldPos = thermalPasteZone.InteractionWorldPosition;
                instruction = "Oleskan Pasta Termal baru ke area CPU pada laptop.";
                return true;
            }

            if (!CabinetDoorController.IsAnyDoorOpen && CabinetDoorController.ActiveDoors.Count > 0)
            {
                CabinetDoorController door = CabinetDoorController.ActiveDoors[0];
                if (door != null)
                {
                    targetWorldPos = door.WorldCenter;
                    instruction = "Buka lemari stok komponen, lalu ambil Pasta Termal CPU di rak atas.";
                    return true;
                }
            }

            SparePartItem available = SparePartItem.FindAvailableByType(SparePartType.ThermalPaste);
            if (available != null)
            {
                targetWorldPos = available.WorldCenter;
                instruction = "Ambil Pasta Termal CPU dari rak atas lemari, lalu oleskan ke CPU.";
                return true;
            }

            return false;
        }

        public LaptopDisassemblyPart GetGuidanceTarget(out bool installing)
        {
            installing = false;
            if (Status != MissionStatus.InProgress || disassemblyManager == null || ActiveMission == null)
                return null;

            bool thermalMission = ActiveMission.missionType == RepairMissionType.ReplaceThermalPaste;
            string partName = ActiveMission.missionType switch
            {
                RepairMissionType.ReplaceBattery => batteryPartName,
                RepairMissionType.AddRam => ramPartName,
                _ => heatsinkPartName
            };
            LaptopDisassemblyPart target = disassemblyManager.FindPartByName(partName);
            if (target == null || target.IsAnimating) return null;

            installing = thermalMission
                ? thermalPasteZone != null && thermalPasteZone.State == ThermalPasteState.FreshPasteApplied
                : target.HasNewReplacement;

            if (installing)
            {
                foreach (LaptopDisassemblyPart part in disassemblyManager.Parts)
                    if (disassemblyManager.CanInstall(part, out _, checkTool: false))
                        return part;
                return null;
            }

            // Follow the existing removal rules to the first installed prerequisite.
            for (int remaining = disassemblyManager.Parts.Count; target.IsInstalled && remaining > 0; remaining--)
            {
                LaptopDisassemblyPart prerequisite = Array.Find(
                    target.RemovePrerequisites ?? Array.Empty<LaptopDisassemblyPart>(),
                    part => part != null && !part.IsRemoved);
                if (prerequisite == null) return target;
                target = prerequisite;
            }
            return null;
        }

        private void HandlePartStateChanged(LaptopDisassemblyPart _)
        {
            EvaluateMissionProgress();
        }

        private void HandlePasteStateChanged(ThermalPasteState _)
        {
            EvaluateMissionProgress();
        }

        private void ResetMissionTargets()
        {
            if (disassemblyManager != null)
            {
                disassemblyManager.FindPartByName(batteryPartName)?.MarkReplacedWithNew(false);
                disassemblyManager.FindPartByName(ramPartName)?.MarkReplacedWithNew(false);
            }
            if (thermalPasteZone != null)
            {
                thermalPasteZone.ResetPasteState();
            }
        }

        private void EvaluateReplacementMission(string targetPartName, string label, bool allReassembled)
        {
            LaptopDisassemblyPart target = disassemblyManager.FindPartByName(targetPartName);
            if (target == null) return;

            if (!target.HasNewReplacement)
            {
                SetStepHint(target.IsRemoved
                    ? $"Ambil {label} baru dari lemari lalu pasang ke laptop."
                    : $"Buka Casing Bawah dan lepas {label} terlebih dahulu.");
                return;
            }

            if (!allReassembled)
            {
                SetStepHint($"Pasang kembali {label}, penutup, sekrup, dan Casing Bawah.");
                return;
            }

            CompleteActiveMission();
        }

        private void EvaluateThermalPasteMission(bool allReassembled)
        {
            LaptopDisassemblyPart heatsink = disassemblyManager.FindPartByName(heatsinkPartName);
            ThermalPasteState pasteState = thermalPasteZone != null ? thermalPasteZone.State : ThermalPasteState.OldPaste;

            if (pasteState != ThermalPasteState.FreshPasteApplied)
            {
                if (heatsink == null || !heatsink.IsRemoved)
                {
                    SetStepHint($"Buka Casing Bawah dan lepas {heatsinkPartName}.");
                }
                else if (pasteState == ThermalPasteState.OldPaste)
                {
                    SetStepHint("Bersihkan pasta termal lama pada area CPU.");
                }
                else
                {
                    SetStepHint("Ambil Pasta Termal dari lemari dan oleskan ke CPU.");
                }
                return;
            }

            if (!allReassembled)
            {
                SetStepHint($"Pasang kembali {heatsinkPartName}, sekrup, dan Casing Bawah.");
                return;
            }

            CompleteActiveMission();
        }

        private RepairMissionDefinition FindDefinition(RepairMissionType missionType)
        {
            for (int i = 0; i < missionCatalog.Count; i++)
            {
                if (missionCatalog[i] != null && missionCatalog[i].missionType == missionType)
                {
                    return missionCatalog[i];
                }
            }
            return null;
        }

        private void EnsureDefaultCatalog()
        {
            if (missionCatalog != null && missionCatalog.Count > 0) return;

            missionCatalog = new List<RepairMissionDefinition>
            {
                new RepairMissionDefinition
                {
                    missionType = RepairMissionType.ReplaceBattery,
                    title = "Ganti Baterai Laptop",
                    description = "Buka casing bawah, lepas baterai lama, pasang baterai baru dari lemari, lalu pasang kembali casing.",
                    initialHint = "Lepas sekrup dan Casing Bawah terlebih dahulu."
                },
                new RepairMissionDefinition
                {
                    missionType = RepairMissionType.AddRam,
                    title = "Tambah RAM Laptop",
                    description = "Buka casing bawah dan penutup RAM, pasang modul RAM baru dari lemari, lalu tutup kembali casing.",
                    initialHint = "Lepas sekrup dan Casing Bawah terlebih dahulu."
                },
                new RepairMissionDefinition
                {
                    missionType = RepairMissionType.ReplaceThermalPaste,
                    title = "Ganti Pasta Termal CPU",
                    description = "Buka casing bawah dan modul cooling heatsink, ganti pasta termal CPU dari lemari, lalu rakit kembali.",
                    initialHint = "Lepas sekrup dan Casing Bawah terlebih dahulu."
                }
            };
        }
    }
}
