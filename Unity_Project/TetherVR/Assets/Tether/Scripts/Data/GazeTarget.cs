using UnityEngine;

namespace Tether.Data
{
    /// <summary>Marks an object the head-gaze ray can name in gaze.csv.</summary>
    public class GazeTarget : MonoBehaviour
    {
        public string objectId = "obj";
        [Tooltip("object | basket | marker | agent | ui | environment")]
        public string category = "object";
    }
}
