#if UNITY_EDITOR
using MultiSet;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Adds an in-Editor "Run Simulation Localization" button to WearableLocalizationManager so the
/// VPS flow can be tested in Play Mode against a downloaded SimulationDataManager dataset, without
/// the device camera. (Auto-run on auth is controlled by the manager's autoRunSimulationInEditor.)
/// </summary>
[CustomEditor(typeof(WearableLocalizationManager))]
public class MapLocalizationManagerEditor : Editor
{
    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();

        var mgr = (WearableLocalizationManager)target;

        EditorGUILayout.Space(10);
        EditorGUILayout.LabelField("Editor Simulation Test", EditorStyles.boldLabel);

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox(
                "Enter Play Mode to run a simulation localization. First download a dataset via the " +
                "SimulationDataManager inspector and select it.",
                MessageType.Info);
            return;
        }

        GUI.backgroundColor = new Color(0.2f, 0.8f, 0.4f);
        if (GUILayout.Button("Run Simulation Localization", GUILayout.Height(34)))
        {
            mgr.RunSimulationLocalization();
        }
        GUI.backgroundColor = Color.white;

        EditorGUILayout.HelpBox(
            "Localizes against the selected SimulationDataManager dataset using its bundled image + intrinsics.",
            MessageType.None);
    }
}
#endif
