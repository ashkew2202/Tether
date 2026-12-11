using System;
using System.Collections.Generic;
using UnityEngine;

namespace Tether.Flow
{
    /// <summary>Task parameters (identical in both immersion conditions). Written into meta.json as task_config.</summary>
    [Serializable]
    public class TaskConfigData
    {
        public int manipulationObjects = 12;
        public float manipulationCapS = 180;
        public int navigationMarkers = 8;
        public float navigationCapS = 120;
        public int collabPieces = 6;
        public float collabCapS = 90;
        public int practiceBalls = 1;
        public int practiceMarkers = 1;
        public float breakMinS = 60;
        public int refreshHz = 90;

        /// <summary>Same keys as the monitor's mock TASK_CONFIG (the verifier reads navigation_markers).</summary>
        public Dictionary<string, object> ToMeta() => new()
        {
            ["manipulation_objects"] = manipulationObjects, ["manipulation_cap_s"] = manipulationCapS,
            ["navigation_markers"] = navigationMarkers, ["navigation_cap_s"] = navigationCapS,
            ["collab_pieces"] = collabPieces, ["collab_cap_s"] = collabCapS,
            ["practice_balls"] = practiceBalls, ["practice_markers"] = practiceMarkers,
            ["break_min_s"] = breakMinS, ["refresh_hz"] = refreshHz,
        };
    }

    [CreateAssetMenu(menuName = "Tether/Task Config", fileName = "TaskConfig")]
    public class TaskConfig : ScriptableObject
    {
        public TaskConfigData data = new();
    }
}
