using MultiSet;
using UnityEngine;

/// <summary>
/// RayNeo X3 Pro device driver for the wearable SDK's <see cref="WearableLocalizationManager"/>.
///
/// It owns everything the glasses expose and the (glasses-agnostic) SDK does not — the RGB frame (via
/// <see cref="FrameCaptureManager"/>), the 6DoF SLAM head pose (RayNeo.HeadTrackedPoseDriver),
/// and the FOV-derived camera intrinsics. On each captured frame it assembles a
/// <see cref="LocalizationInput"/> and hands it to the SDK, which performs the VPS query, the
/// pose math, and places Map Space.
///
/// To port to a different headset, replace this one file with that device's frame/pose source —
/// the SDK never changes.
/// </summary>
public class RayNeoLocalizationDriver : MonoBehaviour
{
    [Header("SDK")]
    [Tooltip("The device-agnostic localization manager (from MultiSetWearableSDK.dll).")]
    public WearableLocalizationManager localizationManager;

    [Header("Inputs")]
    [Tooltip("The FrameCaptureManager component that captures frames from ShareCamera.")]
    public FrameCaptureManager capture;

    [Header("Camera Intrinsics (FOV-derived)")]
    [Tooltip("Horizontal field of view of the RGB camera, in degrees, spanning the image WIDTH. " +
             "RayNeo exposes no intrinsics, so this is the main accuracy lever — tune if localization fails. " +
             "fx = fy = (nativeHorizontalPx/2) / tan(hFov/2); principal point = image center.")]
    [Range(40f, 120f)]
    public float cameraHorizontalFovDeg = 82f;

    [Header("SLAM")]
    [Tooltip("Enable 6DoF SLAM head tracking on start (required for a world-locked map origin).")]
    public bool enableSlamOnStart = true;
    [Tooltip("Warn (but still localize) when SLAM is not in TRACKING_SUCCESS at capture time. " +
             "SLAM state affects map-origin placement, not whether VPS finds a pose.")]
    public bool warnIfSlamNotTracking = true;
    [Tooltip("Reject a capture taken before SLAM reaches FFVINS_TRACKING_SUCCESS. FFVINS is visual-" +
             "INERTIAL, so it only leaves INITIALIZING after you physically WALK a few steps — until " +
             "then the head pose is uninitialized drift and the map origin would be placed at a wrong, " +
             "inconsistent location even when VPS returns high confidence. Leave ON for correct " +
             "world-locking; turn OFF only for debugging the request/response path.")]
    public bool requireSlamTrackingSuccess = true;
    [Tooltip("Motion proxy for 'SLAM ready'. Algorithm.GetSlamStatus() is UNRELIABLE on the X3 Pro " +
             "(stays FFVINS_INITIALIZING even while tracking), so we also treat SLAM as ready once the " +
             "head pose has translated at least this many metres from the first observed pose. " +
             "Tracking initializes after a short walk.")]
    public float slamMotionThresholdMeters = 0.15f;

    // Head pose cached every frame from SLAM; snapshotted at capture time as the query pose.
    private Pose m_LatestHeadPose = Pose.identity;
    private bool m_HasHeadPose;

    // Motion proxy for SLAM readiness (GetSlamStatus() can't be trusted — see tooltip).
    private Vector3 m_FirstHeadPos;
    private bool m_HasFirstHeadPos;
    private bool m_SlamMotionConfirmed;

    private void OnEnable()
    {
        // Auto-resolve refs so simply adding this component to the scene is enough (wiring optional).
        if (capture == null) capture = FindFirstObjectByType<FrameCaptureManager>();
        if (localizationManager == null) localizationManager = FindFirstObjectByType<WearableLocalizationManager>();

        RayNeo.HeadTrackedPoseDriver.OnPostUpdate += OnHeadPoseUpdate;
        if (capture != null)
            capture.OnLocalizationFrame += OnLocalizationFrame;
        else
            Debug.LogError("[RayNeoLocalization] No FrameCaptureManager in the scene — cannot receive frames.");
    }

    private void OnDisable()
    {
        RayNeo.HeadTrackedPoseDriver.OnPostUpdate -= OnHeadPoseUpdate;
        if (capture != null)
            capture.OnLocalizationFrame -= OnLocalizationFrame;
    }

    private void Start()
    {
        if (capture == null)
            Debug.LogError("[RayNeoLocalization] 'capture' (FrameCaptureManager) is not assigned.");
        if (localizationManager == null)
            Debug.LogError("[RayNeoLocalization] 'localizationManager' (WearableLocalizationManager) is not assigned.");

        // Skip the native SLAM call in the Editor — it's device-only and not needed for the
        // editor simulation flow (which the SDK sources from Camera.main).
        if (enableSlamOnStart && !Application.isEditor)
        {
            RayNeo.API.Algorithm.EnableSlamHeadTracker();
            Debug.Log("[RayNeoLocalization] SLAM head tracker enabled.");
        }
    }

    private void OnHeadPoseUpdate(Pose pose)
    {
        m_LatestHeadPose = pose;
        m_HasHeadPose = true;

        // Latch "SLAM moved enough to be initialized" once the head translates past the threshold.
        if (!m_HasFirstHeadPos)
        {
            m_FirstHeadPos = pose.position;
            m_HasFirstHeadPos = true;
        }
        else if (!m_SlamMotionConfirmed &&
                 Vector3.Distance(pose.position, m_FirstHeadPos) >= slamMotionThresholdMeters)
        {
            m_SlamMotionConfirmed = true;
            Debug.Log("[RayNeoLocalization] SLAM motion threshold reached — treating tracking as initialized.");
        }
    }

    // Fired by FrameCaptureManager after capture, with the JPEG bytes of the VPS-oriented frame.
    private void OnLocalizationFrame(byte[] jpeg, int width, int height)
    {
        if (localizationManager == null)
            return;
        if (jpeg == null || jpeg.Length == 0 || width <= 0 || height <= 0)
        {
            Debug.LogWarning("[RayNeoLocalization] Invalid capture frame; ignoring.");
            return;
        }

        var slam = RayNeo.API.Algorithm.GetSlamStatus();
        // GetSlamStatus() is unreliable on the X3 Pro (stuck at INITIALIZING even while tracking), so
        // OR it with the motion proxy. A pose taken before SLAM initializes is uninitialized drift, so
        // the map origin would be world-locked to a wrong, inconsistent location even at high VPS
        // confidence — that's also why the placed gizmo appears to "vanish" (it lands far/off-view).
        bool tracking = m_HasHeadPose &&
                        (m_SlamMotionConfirmed || slam == RayNeo.API.Algorithm.SlamState.FFVINS_TRACKING_SUCCESS);

        if (requireSlamTrackingSuccess && !tracking)
        {
            Debug.LogWarning($"[RayNeoLocalization] SLAM not ready (status={slam}, motionConfirmed={m_SlamMotionConfirmed}, " +
                             "hasHeadPose=" + m_HasHeadPose + "). Walk a few steps to initialize tracking, then capture again. " +
                             "(Set requireSlamTrackingSuccess=false to localize anyway.)");
            MultiSet.ToastManager.Instance?.ShowToast("Move around to start tracking, then capture");
            return;
        }

        if (warnIfSlamNotTracking && !tracking)
            Debug.LogWarning("[RayNeoLocalization] SLAM not confirmed tracking — placement may be inaccurate.");

        // Focal length in pixels is invariant under image rotation (square pixels), so derive it
        // from the sensor's native horizontal pixel count (the longer axis), not the sent width.
        // Principal point = image center. Matches the original MapLocalizationManager math.
        int nativeHorizontalPx = Mathf.Max(width, height);
        float focal = (nativeHorizontalPx * 0.5f) / Mathf.Tan(0.5f * cameraHorizontalFovDeg * Mathf.Deg2Rad);

        Debug.Log($"[RayNeoLocalization] Live query — hFOV {cameraHorizontalFovDeg}° → fx=fy={focal:F2} " +
                  $"(nativeHorizontalPx={nativeHorizontalPx}), SLAM={slam} hasHeadPose={m_HasHeadPose}");

        var input = new LocalizationInput
        {
            frameJpeg = jpeg,
            width = width,
            height = height,
            intrinsics = new QueryIntrinsics
            {
                fx = focal,
                fy = focal,
                cx = width * 0.5f,
                cy = height * 0.5f,
                width = width,
                height = height
            },
            // The pose math needs the pose of the camera that took the photo; the only runtime
            // pose the X3 Pro exposes is the head/eye pose, so that is what we send.
            cameraPose = new Pose(m_LatestHeadPose.position, m_LatestHeadPose.rotation)
            // mapCode left unset → the SDK manager uses its configured mapCode.
        };

        localizationManager.RequestLocalization(input);
    }
}
