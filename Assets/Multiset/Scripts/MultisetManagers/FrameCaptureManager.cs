using System;
using System.Collections;
using System.IO;
using RayNeo.API;                               // ShareCamera, XRCameraType, XRCameraHandler
using com.rayneo.xr.extensions;                 // XRImageUtils, XRImageFormat, XRRotateMode
using static com.rayneo.xr.extensions.XRCamera; // XRResolution (nested in XRCamera)
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// RayNeo X3 Pro RGB camera capture, built on the SharedCamera (ShareCamera) API.
///
/// Flow: request the Android CAMERA permission -> ShareCamera.OpenCamera (no display
/// RawImage; frames are read straight off the handler's texture) -> on a capture trigger,
/// blit the live texture into a readable Texture2D -> rotate/mirror it to undo the sensor
/// orientation -> encode.
///
/// A capture is triggered by <see cref="OnCaptureButtonClicked"/> / <see cref="Capture"/>.
/// This class does NOT listen to the touchpad — a per-scene gesture router owns the
/// gestures and calls in here, so a tap can never be handled twice.
///
/// Capture produces up to two independently-oriented frames:
///   - the VPS query JPEG, raised on <see cref="OnLocalizationFrame"/>. This is the one the
///     localization/object-tracking drivers consume, and the only one built by default.
///   - a display frame (<see cref="OnImageCaptured"/> / <see cref="LastCapture"/>), for a
///     custom preview UI. Nothing in this project subscribes to it, so it is skipped
///     entirely unless you attach a handler — the extra orientation pass is pure cost
///     otherwise. Orient it with <see cref="rotateMode"/> / <see cref="mirrorImage"/>,
///     independently of the VPS query frame.
///
/// API: https://rayneo-en.gitbook.io/rayneo-devdoc/x-series/unity-sdk/basic-capabilities-and-api/sharecamera
/// </summary>
public class FrameCaptureManager : MonoBehaviour
{
    [Header("UI References")]
    [Tooltip("Button (clicked via the ray controller) that triggers a capture.")]
    public Button captureButton;
    [Tooltip("Optional status label.")]
    public Text statusText;

    [Header("Camera Settings")]
    private XRCameraType cameraType = XRCameraType.RGB; // X3 Pro RGB camera
    public int captureWidth = 1920;
    public int captureHeight = 1080;
    public int frameRate = 30;
  
    [Header("Orientation Correction")]
    [Tooltip("Rotate the captured frame to correct for the X3 Pro sensor orientation.")]
    [SerializeField] private XRRotateMode rotateMode = XRRotateMode.kDegree270;
    [Tooltip("Mirror the captured frame horizontally after rotation.")]
    [SerializeField] private bool mirrorImage = true;

    [Header("Localization Frame (sent to VPS)")]
    // MUST stay serialized: this is the per-map query orientation. Dropping [SerializeField] makes
    // Unity discard the prefab's value and fall back to kDegree0, sending landscape frames against a
    // portrait-built map — every query then comes back poseFound:false.
    [Tooltip("Rotation applied to the frame sent to VPS — INDEPENDENT of the display/PNG orientation. " +
             "Default kDegree0 = native landscape, which is how maps are typically built. " +
             "Change this (not the display 'Rotate Mode') to match the map's orientation.")]
    [SerializeField] private XRRotateMode localizationRotate = XRRotateMode.kDegree0;
    [Tooltip("Mirror the localization frame horizontally. The raw sensor frame is mirrored, so " +
             "enable this to send an un-mirrored image (VPS matching fails on mirrored images).")]
    public bool localizationMirror = true;
    [Tooltip("JPEG quality (1-100) for the VPS query image.")]
    [Range(40, 100)]
    public int localizationJpegQuality = 80;
    [Tooltip("Also write the EXACT VPS query image to disk (query_*.jpg) for debugging orientation/mirroring.")]
    public bool saveLocalizationFrameToDisk = false;

    /// <summary>
    /// Raised after a successful capture with the orientation-corrected frame (the same
    /// image written to disk). This is the geometrically-correct, un-mirrored, upright
    /// view, so it is also what VPS localization should consume — sending the raw sensor
    /// frame instead would feed a mirrored image to the matcher and fail.
    /// Receiver owns nothing — copy if retaining past the next capture.
    /// </summary>
    public event Action<Texture2D> OnImageCaptured;

    /// <summary>
    /// Raised on capture with the JPEG bytes + dimensions of the frame intended for VPS
    /// localization, oriented per <see cref="localizationRotate"/> / <see cref="localizationMirror"/>
    /// — independent of the display/PNG orientation. Only computed when subscribed.
    /// </summary>
    public event Action<byte[], int, int> OnLocalizationFrame;

    /// <summary>The most recently captured (orientation-corrected) frame, or null. Owned/destroyed by this component.</summary>
    public Texture2D LastCapture { get; private set; }

    /// <summary>True once the camera stream is open and ready.</summary>
    public bool IsCameraOpen => m_CameraOpen;

    private XRCameraHandler m_CameraHandler;
    private bool m_CameraOpen;
    private bool m_Capturing; // guards against overlapping captures (button + touchpad tap)

    // Cached to avoid per-call GC allocation.
    private static readonly WaitForSeconds s_PermissionWait = new WaitForSeconds(1f);

    // ---------------------------------------------------------------------
    // Lifecycle
    // ---------------------------------------------------------------------

    private void Start()
    {
        // The X3 Pro panel renders at 60 Hz; targeting anything higher just wastes work and
        // causes uneven pacing. (MultisetSdkManager.Awake sets 90; this Start runs after it.)
        Application.targetFrameRate = 60;

        if (captureButton != null)
            captureButton.onClick.AddListener(OnCaptureButtonClicked);

        StartCoroutine(RequestCameraPermissionAndOpen());

        // Touchpad gestures are NOT handled here. A per-scene gesture router owns them and
        // calls OnCaptureButtonClicked() / Capture(): SceneTouchRouter in Localization and
        // ObjectTracking, NavigationTouchEvent in Navigation. Keeping this class out of the
        // touchpad is what stops a gesture from being handled twice.
    }

    private void OnDestroy()
    {
        if (captureButton != null)
            captureButton.onClick.RemoveListener(OnCaptureButtonClicked);

        CloseCamera();

        if (LastCapture != null)
        {
            Destroy(LastCapture);
            LastCapture = null;
        }
    }

    // ---------------------------------------------------------------------
    // Permission & camera open
    // ---------------------------------------------------------------------

    private IEnumerator RequestCameraPermissionAndOpen()
    {
        if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(
                UnityEngine.Android.Permission.Camera))
        {
            UnityEngine.Android.Permission.RequestUserPermission(
                UnityEngine.Android.Permission.Camera);

            // Wait for the permission dialog to resolve.
            yield return s_PermissionWait;
        }

        if (UnityEngine.Android.Permission.HasUserAuthorizedPermission(
                UnityEngine.Android.Permission.Camera))
        {
            OpenCamera();
        }
        else
        {
            SetStatus("Camera permission denied.");
        }
    }

    /// <summary>Opens the shared camera stream and binds the live preview.</summary>
    public void OpenCamera()
    {
        if (m_CameraOpen) return;

        // Open the camera FIRST. (Querying getSupportResolutions before opening can disrupt
        // the camera subsystem and leave the preview black, so we only enumerate afterward.)
        var resolution = new XRResolution(captureWidth, captureHeight);

        m_CameraHandler = ShareCamera.OpenCamera(
            cameraType,
            resolution,
            null, // no display RawImage — frames are read directly from m_CameraHandler.texture
            frameRate);

        if (m_CameraHandler != null)
        {
            m_CameraOpen = true;
            SetStatus("Camera open — tap Capture");
        }
        else
        {
            SetStatus("Failed to open camera.");
            Debug.LogError($"[RayNeoLocalization] OpenCamera returned null for {cameraType} {captureWidth}x{captureHeight}.");
        }

    }


    /// <summary>Closes the shared camera stream if open.</summary>
    public void CloseCamera()
    {
        if (m_CameraHandler != null)
        {
            ShareCamera.CloseCamera(m_CameraHandler);
            m_CameraHandler = null;
        }
        m_CameraOpen = false;
    }

    // ---------------------------------------------------------------------
    // Capture
    // ---------------------------------------------------------------------

    /// <summary>
    /// Capture trigger for the on-screen button and for gesture routers (SceneTouchRouter's
    /// single tap). Public so a router can drive it without a Button in the scene.
    /// </summary>
    public void OnCaptureButtonClicked() => BeginCapture();

    /// <summary>Public entry point so other systems (e.g. VPS localization) can request a frame.</summary>
    public void Capture() => BeginCapture();

    // Single guarded gate for every capture trigger (button, gesture router, external Capture()).
    // Ignores re-entry while a capture is still encoding, so taps can't stack coroutines.
    private void BeginCapture()
    {
        if (m_Capturing)
        {
            Debug.Log("[RayNeoLocalization] Capture already in progress; ignoring tap.");
            return;
        }
        if (!m_CameraOpen || m_CameraHandler == null || m_CameraHandler.texture == null)
        {
            SetStatus("Camera not ready.");
            return;
        }

        StartCoroutine(CapturePhoto());
    }

    private IEnumerator CapturePhoto()
    {
        m_Capturing = true;
        SetStatus("Capturing…");

        // Wait for the GPU to finish the current frame before reading pixels.
        yield return new WaitForEndOfFrame();

        Texture2D snapshot = null;
        Texture2D corrected = null;
        Texture2D locFrame = null;

        try
        {
            // Copy the live external texture into a readable Texture2D.
            snapshot = TextureToTexture2D(m_CameraHandler.texture);

            // VPS query frame: oriented independently of the display frame (default native
            // landscape, un-mirrored). Built only when a consumer is attached.
            if (OnLocalizationFrame != null)
            {
                locFrame = ApplyOrientation(snapshot, localizationRotate, localizationMirror);
                byte[] locJpg = locFrame.EncodeToJPG(localizationJpegQuality);
                int lw = locFrame.width, lh = locFrame.height;

                if (saveLocalizationFrameToDisk)
                {
                    string qName = $"query_{DateTime.Now:yyyyMMdd_HHmmss}.jpg";
                    File.WriteAllBytes(Path.Combine(Application.persistentDataPath, qName), locJpg);
                    Debug.Log($"[RayNeoLocalization] Query image saved: {qName} ({lw}x{lh})");
                }

                OnLocalizationFrame.Invoke(locJpg, lw, lh);
            }

            // The display frame costs an extra orientation pass, so it is only built when a
            // consumer subscribes. VPS needs only the JPEG above.
            if (OnImageCaptured != null)
            {
                corrected = ApplyOrientation(snapshot, rotateMode, mirrorImage);

                if (LastCapture != null && LastCapture != corrected)
                    Destroy(LastCapture);
                LastCapture = corrected;
                OnImageCaptured.Invoke(corrected);
            }

            SetStatus("Captured.");
        }
        catch (Exception ex)
        {
            SetStatus("Capture failed.");
            Debug.LogError($"[RayNeoLocalization] {ex}");
            if (corrected != null && corrected != LastCapture) Destroy(corrected);
        }
        finally
        {
            // locFrame is intermediate — it must be released even if the encode above threw.
            if (locFrame != null && locFrame != snapshot) Destroy(locFrame);
            if (snapshot != null) Destroy(snapshot);
            m_Capturing = false;
        }
    }

    /// <summary>
    /// Returns a new Texture2D that is <paramref name="src"/> rotated by <paramref name="rot"/>
    /// and optionally mirrored horizontally. Caller owns the result and must Destroy it.
    /// </summary>
    private Texture2D ApplyOrientation(Texture2D src, XRRotateMode rot, bool mirror)
    {
        bool swapDims = rot == XRRotateMode.kDegree90 || rot == XRRotateMode.kDegree270;
        Texture2D rotated = new Texture2D(
            swapDims ? src.height : src.width,
            swapDims ? src.width : src.height,
            TextureFormat.BGRA32, false);
        XRImageUtils.rotate(XRImageFormat.kImageMemoryRGBA, src, rotated, rot);

        if (!mirror)
            return rotated;

        Texture2D mirrored = new Texture2D(rotated.width, rotated.height, TextureFormat.BGRA32, false);
        XRImageUtils.mirror(XRImageFormat.kImageMemoryRGBA, rotated, mirrored);
        Destroy(rotated);
        return mirrored;
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    /// <summary>
    /// Copies any texture (including external/shared camera textures) into a
    /// CPU-readable Texture2D via a temporary RenderTexture blit.
    /// </summary>
    private Texture2D TextureToTexture2D(Texture2D source)
    {
        RenderTexture rt = RenderTexture.GetTemporary(
            source.width, source.height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(source, rt);

        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = rt;

        var copy = new Texture2D(source.width, source.height, TextureFormat.BGRA32, false);
        copy.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        copy.Apply();

        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);

        return copy;
    }

    private void SetStatus(string msg)
    {
        if (statusText != null)
            statusText.text = msg;
        Debug.Log($"[RayNeoLocalization] {msg}");
    }
}
