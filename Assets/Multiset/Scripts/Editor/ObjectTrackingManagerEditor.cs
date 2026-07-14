#if UNITY_EDITOR
using MultiSet;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Adds an in-Editor "Run Simulation Tracking" button to WearableObjectTrackingManager so the object
/// tracking flow can be tested in Play Mode against a downloaded SimulationDataManager dataset,
/// without the device camera. (Auto-run on auth is controlled by autoRunSimulationInEditor.)
/// </summary>
[CustomEditor(typeof(WearableObjectTrackingManager))]
public class ObjectTrackingManagerEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var mgr = (WearableObjectTrackingManager)target;

        EditorGUILayout.Space(10);
        EditorGUILayout.LabelField("Editor Simulation Test", EditorStyles.boldLabel);

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox(
                "Enter Play Mode to run a simulation tracking query. First download a dataset via the " +
                "SimulationDataManager inspector and select it, and set at least one Object Code.",
                MessageType.Info);
            return;
        }

        GUI.backgroundColor = new Color(0.2f, 0.8f, 0.4f);
        if (GUILayout.Button("Run Simulation Tracking", GUILayout.Height(34)))
        {
            mgr.RunSimulationTracking();
        }
        GUI.backgroundColor = Color.white;

        EditorGUILayout.HelpBox(
            "Runs an object-tracking query against the selected SimulationDataManager dataset using its bundled image + intrinsics.",
            MessageType.None);
    }
}
#endif
