#if UNITY_EDITOR
using MultiSet;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Editor helper for the SDK extraction: adds the RayNeo device drivers to the open scene's
/// Wearable manager GameObjects (the part the reference migrator can't do, since one old manager
/// became a DLL manager + an app driver). Run it with the Localization or ObjectTracking scene
/// open, then save. Idempotent — re-running won't add duplicates.
///
/// The drivers also auto-resolve their `capture` / manager references at runtime, so this is a
/// convenience; manually adding the component works too.
/// </summary>
public static class MultiSetDriverInstaller
{
    [MenuItem("MultiSet/Add RayNeo Device Drivers (open scene)")]
    public static void AddDrivers()
    {
        int added = 0;
        var capture = Object.FindFirstObjectByType<FrameCaptureManager>();

        var locMgr = Object.FindFirstObjectByType<WearableLocalizationManager>();
        if (locMgr != null)
        {
            var d = locMgr.GetComponent<RayNeoLocalizationDriver>();
            if (d == null) { d = locMgr.gameObject.AddComponent<RayNeoLocalizationDriver>(); added++; }
            if (d.localizationManager == null) d.localizationManager = locMgr;
            if (d.capture == null) d.capture = capture;
            EditorUtility.SetDirty(d);
            Debug.Log($"[MultiSetDrivers] RayNeoLocalizationDriver ready on '{locMgr.gameObject.name}' " +
                      $"(capture={(d.capture != null ? "set" : "MISSING")}).");
        }

        var objMgr = Object.FindFirstObjectByType<WearableObjectTrackingManager>();
        if (objMgr != null)
        {
            var d = objMgr.GetComponent<RayNeoObjectTrackingDriver>();
            if (d == null) { d = objMgr.gameObject.AddComponent<RayNeoObjectTrackingDriver>(); added++; }
            if (d.objectTrackingManager == null) d.objectTrackingManager = objMgr;
            if (d.capture == null) d.capture = capture;
            EditorUtility.SetDirty(d);
            Debug.Log($"[MultiSetDrivers] RayNeoObjectTrackingDriver ready on '{objMgr.gameObject.name}' " +
                      $"(capture={(d.capture != null ? "set" : "MISSING")}).");
        }

        if (locMgr == null && objMgr == null)
        {
            Debug.LogWarning("[MultiSetDrivers] No WearableLocalizationManager / WearableObjectTrackingManager " +
                             "in the open scene. Open the Localization or ObjectTracking scene first.");
            return;
        }

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        Debug.Log($"[MultiSetDrivers] Done — {added} driver(s) added. Save the scene (Cmd/Ctrl+S).");
    }
}
#endif
