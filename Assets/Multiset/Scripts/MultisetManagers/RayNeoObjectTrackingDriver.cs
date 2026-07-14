using MultiSet;
using UnityEngine;

/// <summary>
/// RayNeo X3 Pro device driver for the wearable SDK's <see cref="WearableObjectTrackingManager"/>.
///
/// It owns the RGB frame, the 6DoF SLAM head pose, and the FOV-derived intrinsics, assembles an <see cref="ObjectTrackingInput"/>,
/// and hands it to the SDK, which queries VPS, runs the pose math, and places + loads each
/// tracked object's mesh under Object Space.
/// </summary>
public class RayNeoObjectTrackingDriver : MonoBehaviour
{
    [Header("SDK")]
    [Tooltip("The device-agnostic object-tracking manager (from MultiSetWearableSDK.dll).")]
    public WearableObjectTrackingManager objectTrackingManager;

    [Header("Inputs")]
    [Tooltip("The FrameCaptureManager component that captures frames from ShareCamera.")]
    public FrameCaptureManager capture;

    [Header("Camera Intrinsics (FOV-derived)")]
    [Tooltip("Horizontal field of view of the RGB camera, in degrees, spanning the image WIDTH. " +
             "RayNeo exposes no intrinsics; fx = fy = (nativeHorizontalPx/2) / tan(hFov/2); principal point = image center.")]
    [Range(40f, 120f)]
    public float cameraHorizontalFovDeg = 82f;

    [Header("SLAM")]
    [Tooltip("Enable 6DoF SLAM head tracking on start (required for a world-locked object pose).")]
    public bool enableSlamOnStart = true;
    [Tooltip("Warn (but still track) when SLAM is not in TRACKING_SUCCESS at capture time. " +
             "SLAM state affects object placement, not whether VPS finds a pose.")]
    public bool warnIfSlamNotTracking = true;
    [Tooltip("Reject a capture taken before SLAM reaches FFVINS_TRACKING_SUCCESS. FFVINS is visual-" +
             "INERTIAL, so it only leaves INITIALIZING after you physically WALK a few steps — until " +
             "then the head pose is uninitialized drift and the object would be placed at a wrong, " +
             "inconsistent location even at high confidence. Leave ON for correct placement.")]
    public bool requireSlamTrackingSuccess = true;
    [Tooltip("Motion proxy for 'SLAM ready'. Algorithm.GetSlamStatus() is UNRELIABLE on the X3 Pro " +
             "(stays FFVINS_INITIALIZING even while tracking), so we also treat SLAM as ready once the " +
             "head pose has translated at least this many metres from the first observed pose.")]
    public float slamMotionThresholdMeters = 0.15f;

    private Pose m_LatestHeadPose = Pose.identity;
    private bool m_HasHeadPose;

    private Vector3 m_FirstHeadPos;
    private bool m_HasFirstHeadPos;
    private bool m_SlamMotionConfirmed;

    private void OnEnable()
    {
        // Auto-resolve refs so simply adding this component to the scene is enough (wiring optional).
        if (capture == null) capture = FindFirstObjectByType<FrameCaptureManager>();
        if (objectTrackingManager == null) objectTrackingManager = FindFirstObjectByType<WearableObjectTrackingManager>();

        RayNeo.HeadTrackedPoseDriver.OnPostUpdate += OnHeadPoseUpdate;
        if (capture != null)
            capture.OnLocalizationFrame += OnLocalizationFrame;
        else
            Debug.LogError("[RayNeoObjectTracking] No FrameCaptureManager in the scene — cannot receive frames.");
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
            Debug.LogError("[RayNeoObjectTracking] 'capture' (FrameCaptureManager) is not assigned.");
        if (objectTrackingManager == null)
            Debug.LogError("[RayNeoObjectTracking] 'objectTrackingManager' (WearableObjectTrackingManager) is not assigned.");

        if (enableSlamOnStart && !Application.isEditor)
        {
            RayNeo.API.Algorithm.EnableSlamHeadTracker();
            Debug.Log("[RayNeoObjectTracking] SLAM head tracker enabled.");
        }
    }

    private void OnHeadPoseUpdate(Pose pose)
    {
        m_LatestHeadPose = pose;
        m_HasHeadPose = true;

        if (!m_HasFirstHeadPos)
        {
            m_FirstHeadPos = pose.position;
            m_HasFirstHeadPos = true;
        }
        else if (!m_SlamMotionConfirmed &&
                 Vector3.Distance(pose.position, m_FirstHeadPos) >= slamMotionThresholdMeters)
        {
            m_SlamMotionConfirmed = true;
            Debug.Log("[RayNeoObjectTracking] SLAM motion threshold reached — treating tracking as initialized.");
        }
    }

    private void OnLocalizationFrame(byte[] jpeg, int width, int height)
    {
        if (objectTrackingManager == null)
            return;
        if (jpeg == null || jpeg.Length == 0 || width <= 0 || height <= 0)
        {
            Debug.LogWarning("[RayNeoObjectTracking] Invalid capture frame; ignoring.");
            return;
        }

        var slamStatus = RayNeo.API.Algorithm.GetSlamStatus();
        // GetSlamStatus() is unreliable on the X3 Pro; OR it with the motion proxy.
        bool tracking = m_HasHeadPose &&
                        (m_SlamMotionConfirmed || slamStatus == RayNeo.API.Algorithm.SlamState.FFVINS_TRACKING_SUCCESS);

        if (requireSlamTrackingSuccess && !tracking)
        {
            Debug.LogWarning($"[RayNeoObjectTracking] SLAM not ready (status={slamStatus}, motionConfirmed={m_SlamMotionConfirmed}, " +
                             "hasHeadPose=" + m_HasHeadPose + "). Walk a few steps to initialize tracking, then capture again. " +
                             "(Set requireSlamTrackingSuccess=false to track anyway.)");
            MultiSet.ToastManager.Instance?.ShowToast("Move around to start tracking, then capture");
            return;
        }

        if (warnIfSlamNotTracking && !tracking)
            Debug.LogWarning($"[RayNeoObjectTracking] SLAM not confirmed tracking (status={slamStatus}) — placement may be inaccurate.");

        int nativeHorizontalPx = Mathf.Max(width, height);
        float focal = (nativeHorizontalPx * 0.5f) / Mathf.Tan(0.5f * cameraHorizontalFovDeg * Mathf.Deg2Rad);

        Debug.Log($"[RayNeoObjectTracking] Live query — hFOV {cameraHorizontalFovDeg}° → fx=fy={focal:F2} " +
                  $"(nativeHorizontalPx={nativeHorizontalPx}), SLAM={slamStatus} hasHeadPose={m_HasHeadPose}");

        var input = new ObjectTrackingInput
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
            // objectCodes left unset → the SDK manager uses its configured objectCodes.
        };

        objectTrackingManager.RequestObjectTracking(input);
    }
}
