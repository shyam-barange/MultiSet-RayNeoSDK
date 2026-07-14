using RayNeo;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// The single owner of the RayNeo X3 Pro temple touchpad in the feature scenes
/// (Localization, ObjectTracking).
///
///   - Single tap : capture a frame + run the VPS query
///                  (<see cref="FrameCaptureManager.OnCaptureButtonClicked"/>)
///   - Double tap : return to <see cref="backSceneName"/> (the Entry menu)
///
/// The Canvas in these scenes is parented under the head camera, so it travels with the
/// user's gaze and a LaserBeam / EventSystem raycast can't reliably hit its buttons. The
/// touchpad replaces UI selection entirely: the tap *is* the capture trigger, so no
/// on-screen button needs to be hit.
///
/// This component must be the ONLY touchpad subscriber in the scene. Long press (system
/// toolbar) is OS-reserved and never subscribed. Double tap is not OS-reserved — the
/// reference sample binds it to a scene change (DoubleTabBackSceneCtrl), which this class
/// subsumes, so do not also leave a DoubleTabBackSceneCtrl in the scene or the double tap
/// will be handled twice.
///
/// SimpleTouchForLite dispatches single / double / triple taps exclusively (it holds the
/// tap for MulitTapSpacing ≈ 0.4 s to see whether a second tap arrives), so a double tap
/// never also fires the single-tap capture.
/// </summary>
public class SceneTouchRouter : MonoBehaviour
{
    [Header("Single tap — capture + localize")]
    [Tooltip("Capture manager driven by a single tap. Left empty, it is found in the scene at " +
             "Start — which is the normal case, since it lives inside the MapLocalizationManager / " +
             "ObjectTrackingManager prefab rather than on a scene object.")]
    [SerializeField] private FrameCaptureManager frameCaptureManager;

    [Tooltip("Turn off to make the single tap inert (e.g. a scene where a tap has no meaning).")]
    [SerializeField] private bool captureOnSingleTap = true;

    [Header("Double tap — back to the menu")]
    [Tooltip("Scene loaded on double tap. Must be in Build Settings.")]
    [SerializeField] private string backSceneName = "Entry";

    [Tooltip("Turn off to make the double tap inert (e.g. in the Entry scene itself).")]
    [SerializeField] private bool backOnDoubleTap = true;

    // Swallows further gestures once a scene load is in flight — a second double tap during
    // the load would otherwise queue a redundant LoadScene.
    private bool m_Loading;
    private bool m_Subscribed;

    // =========================================================================
    // Lifecycle
    // =========================================================================

    private void Start()
    {
        if (frameCaptureManager == null)
            frameCaptureManager = FindFirstObjectByType<FrameCaptureManager>();

        if (captureOnSingleTap && frameCaptureManager == null)
            Debug.LogWarning("[SceneTouchRouter] No FrameCaptureManager in the scene — " +
                             "single tap will not capture.", this);

        Subscribe();
    }

    private void OnDestroy() => Unsubscribe();

    private void Subscribe()
    {
        if (m_Subscribed) return;
        var touch = SimpleTouchForLite.Instance; // lazily creates the singleton
        touch.OnSimpleTap.AddListener(HandleSingleTap);
        touch.OnDoubleTap.AddListener(HandleDoubleTap);
        m_Subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!m_Subscribed) return;
        m_Subscribed = false;

        // Guard so teardown during scene unload doesn't resurrect the singleton.
        if (!SimpleTouchForLite.SingletonExist) return;
        var touch = SimpleTouchForLite.Instance;
        touch.OnSimpleTap.RemoveListener(HandleSingleTap);
        touch.OnDoubleTap.RemoveListener(HandleDoubleTap);
    }

    // =========================================================================
    // Gesture handlers
    // =========================================================================

    private void HandleSingleTap()
    {
        if (m_Loading || !captureOnSingleTap || frameCaptureManager == null) return;

        // Re-entrant taps are safe: BeginCapture ignores them while a capture is encoding.
        frameCaptureManager.OnCaptureButtonClicked();
    }

    private void HandleDoubleTap()
    {
        if (m_Loading || !backOnDoubleTap) return;

        if (string.IsNullOrEmpty(backSceneName))
        {
            Debug.LogWarning("[SceneTouchRouter] backSceneName is empty — double tap ignored.", this);
            return;
        }

        m_Loading = true;
        Debug.Log($"[SceneTouchRouter] Double tap — loading '{backSceneName}'.");
        SceneManager.LoadScene(backSceneName);
    }
}
