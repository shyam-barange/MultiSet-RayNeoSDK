#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MultiSet;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// One-time migration helper for the MultiSetWearableSDK extraction.
///
/// When the MonoBehaviours / ScriptableObject that used to live as loose .cs files were moved into
/// MultiSetWearableSDK.dll, every scene / prefab / .asset reference to them broke: Unity keys a
/// script reference by the SOURCE .cs GUID (with fileID 11500000), whereas a type inside a DLL is
/// referenced by the DLL's GUID plus a type-derived fileID. This tool rewrites those references.
///
/// It does NOT guess the DLL fileID — it asks Unity for the exact (guid, fileID) of each moved
/// type via MonoScript + AssetDatabase.TryGetGUIDAndLocalFileIdentifier, so the result is always
/// correct for this project / Unity version. Run it ONCE from the menu after the DLL is in place
/// and the old .cs files are gone, then commit the rewritten scenes/prefabs/assets. Safe to re-run
/// (already-migrated references simply won't match the old GUIDs again).
///
/// NOTE on the manager split: the old MapLocalizationManager / ObjectTrackingManager each became a
/// DLL manager (WearableLocalizationManager / WearableObjectTrackingManager) PLUS a device driver
/// (RayNeoLocalizationDriver / RayNeoObjectTrackingDriver). This tool repoints the existing manager
/// component to the DLL manager (overlapping serialized fields carry over by name); you must still
/// add the matching RayNeo*Driver component to that GameObject and wire its 'capture' +
/// manager cross-reference by hand.
/// </summary>
public static class MultiSetReferenceMigrator
{
    // old .cs.meta GUID  ->  the type that source now lives as, inside the DLL.
    // (Captured from the pre-move .cs.meta files.)
    private static readonly (string oldGuid, Type type)[] Map =
    {
        ("95eca86ee94144fca99e282cc225e819", typeof(MultisetSdkManager)),
        ("8007a210b7acc4b68b37141145b6096a", typeof(ToastManager)),
        ("5fc49b80d73d7462f96227ba52484a3c", typeof(MultiSetConfig)),
        ("5d341a13f09964f3ab3603e7fa6e2e3d", typeof(MapMeshHandler)),
        ("5c4a9dd977d714acb9c00b7685c89789", typeof(ObjectMeshHandler)),
        ("44aaeccf11eb9463dbe8e1a6b4e904fc", typeof(ShaderProgressAnimator)),
        ("0fbddd29780bb48708b08e6bd7d82475", typeof(ObjectMeshDownloader)),
        ("070f6179c94d741ab92e4c0c454bb33c", typeof(MapMeshDownloader)),
        ("d7d6a318d484e4603b72ae74a86776e1", typeof(SimulationDataManager)),
        ("edf3c38b5fd1b4c03bc8541272d06fc5", typeof(SimulatorModeController)),
        // Manager split: old loose-script manager -> DLL data-in manager.
        ("67d14946321a04b51a3cb775ce4a31b9", typeof(WearableLocalizationManager)),
        ("d10941e5929814a5ea3fa947177ae408", typeof(WearableObjectTrackingManager)),
    };

    [MenuItem("MultiSet/Migrate DLL Script References")]
    public static void Migrate()
    {
        // 0) CRITICAL: unload all open scenes first. If a target scene is loaded, Unity holds its
        // object graph in memory and re-serializes it over our on-disk edits on the next refresh —
        // which silently reverts the migration (loose .asset files survive, loaded scenes don't).
        // Switching to a fresh empty scene drops every project scene from memory so the disk edits
        // stick. (Exit Prefab Mode too, so no prefab asset is held open.)
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            Debug.Log("[MultiSetMigrator] Cancelled (unsaved scene changes were not resolved).");
            return;
        }
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // 1) Resolve each type's real (guid, fileID) as Unity computes it for the DLL.
        var replacements = new List<(string from, string to, string label)>();
        foreach (var (oldGuid, type) in Map)
        {
            if (!TryGetScriptIdentifier(type, out string newGuid, out long newFileId))
            {
                Debug.LogError($"[MultiSetMigrator] Could not resolve MonoScript for {type.FullName}. " +
                               "Is MultiSetWearableSDK.dll imported? Aborting.");
                return;
            }

            // Loose .cs references always use fileID 11500000.
            string from = $"fileID: 11500000, guid: {oldGuid}, type: 3";
            string to = $"fileID: {newFileId}, guid: {newGuid}, type: 3";
            replacements.Add((from, to, type.Name));
            Debug.Log($"[MultiSetMigrator] {type.Name}: {oldGuid} (11500000)  ->  {newGuid} ({newFileId})");
        }

        // 2) Rewrite every YAML asset under Assets/ that contains an old reference.
        string assetsRoot = Application.dataPath; // <project>/Assets
        string[] files = Directory.GetFiles(assetsRoot, "*.*", SearchOption.AllDirectories);
        int filesChanged = 0, totalRefs = 0;

        foreach (string path in files)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".unity" && ext != ".prefab" && ext != ".asset")
                continue;

            string text = File.ReadAllText(path);
            int fileRefs = 0;
            foreach (var (from, to, _) in replacements)
            {
                if (text.IndexOf(from, StringComparison.Ordinal) < 0)
                    continue;
                int occurrences = CountOccurrences(text, from);
                text = text.Replace(from, to);
                fileRefs += occurrences;
            }

            if (fileRefs > 0)
            {
                File.WriteAllText(path, text, new UTF8Encoding(false));
                filesChanged++;
                totalRefs += fileRefs;
                Debug.Log($"[MultiSetMigrator] {fileRefs} reference(s) rewritten in {ToRelative(path)}");
            }
        }

        AssetDatabase.Refresh();

        // 3) Verify: no old reference should remain on disk. Re-scan and report any survivors
        // (e.g. a scene/prefab that was still open in memory and got re-serialized over).
        int leftover = 0;
        foreach (string path in files)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".unity" && ext != ".prefab" && ext != ".asset")
                continue;
            string text = File.ReadAllText(path);
            foreach (var (oldGuid, _) in Map)
            {
                string stale = $"fileID: 11500000, guid: {oldGuid}, type: 3";
                int n = CountOccurrences(text, stale);
                if (n > 0)
                {
                    leftover += n;
                    Debug.LogWarning($"[MultiSetMigrator] {n} OLD reference(s) still in {ToRelative(path)} " +
                                     "(was it open/loaded? close it and re-run).");
                }
            }
        }

        if (leftover == 0)
            Debug.Log($"[MultiSetMigrator] DONE — {totalRefs} reference(s) across {filesChanged} file(s); " +
                      "0 stale references remain. Open each scene and confirm there are no 'missing script' " +
                      "warnings, then add the RayNeoLocalizationDriver / RayNeoObjectTrackingDriver components " +
                      "to the manager GameObjects and wire their 'capture' + manager fields.");
        else
            Debug.LogError($"[MultiSetMigrator] {totalRefs} rewritten but {leftover} stale reference(s) REMAIN " +
                           "(see warnings above). Make sure no scene/prefab is open, then run again.");
    }

    // Ask Unity for the exact persistent (guid, fileID) of the MonoScript backing a DLL type.
    private static bool TryGetScriptIdentifier(Type type, out string guid, out long fileId)
    {
        guid = null;
        fileId = 0;
        MonoScript script = null;

        try
        {
            if (typeof(ScriptableObject).IsAssignableFrom(type))
            {
                var so = ScriptableObject.CreateInstance(type);
                script = MonoScript.FromScriptableObject(so);
                UnityEngine.Object.DestroyImmediate(so);
            }
            else if (typeof(MonoBehaviour).IsAssignableFrom(type))
            {
                var go = new GameObject("~migrator_probe");
                go.hideFlags = HideFlags.HideAndDontSave;
                var mb = go.AddComponent(type) as MonoBehaviour;
                script = MonoScript.FromMonoBehaviour(mb);
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
        catch (Exception e)
        {
            Debug.LogError($"[MultiSetMigrator] Probe failed for {type.FullName}: {e.Message}");
            return false;
        }

        if (script == null)
            return false;

        return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out guid, out fileId);
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += needle.Length;
        }
        return count;
    }

    private static string ToRelative(string absolute)
    {
        string dataPath = Application.dataPath;
        return absolute.StartsWith(dataPath, StringComparison.Ordinal)
            ? "Assets" + absolute.Substring(dataPath.Length)
            : absolute;
    }
}
#endif
