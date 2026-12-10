using System;

namespace XRFixIt.Gameplay
{
    /// <summary>Supported laptop repair mission types.</summary>
    public enum RepairMissionType
    {
        ReplaceBattery,
        AddRam,
        ReplaceThermalPaste
    }

    /// <summary>Lifecycle status of the active repair mission.</summary>
    public enum MissionStatus
    {
        NotStarted,
        InProgress,
        Completed
    }

    /// <summary>Metadata and default guidance for a laptop repair mission.</summary>
    [Serializable]
    public class RepairMissionDefinition
    {
        public RepairMissionType missionType;
        public string title;
        public string description;
        public string initialHint;
    }
}
