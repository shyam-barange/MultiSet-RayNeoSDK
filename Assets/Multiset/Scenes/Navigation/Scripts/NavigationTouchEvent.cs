using System.Collections;
using System.Collections.Generic;
using RayNeo;
using UnityEngine;
using UnityEngine.UI;
using MultiSet; // ToastManager

/// <summary>
/// Touch-gesture driver for the Navigation scene on the RayNeo X3 Pro.
///
/// The Canvas is parented under the head camera (ARCamera), so raycast / gaze / pointer
/// selection of UI elements is unreliable. Instead, ALL navigation UI is driven by the
/// glasses' temple touchpad gestures exposed through <see cref="SimpleTouchForLite"/>.
///
/// On the X3 Pro, DOUBLE TAP (back to Entry, via DoubleTabBackSceneCtrl) and LONG PRESS
/// (system toolbar) are reserved by the OS/app — we must not build on them. That leaves the
/// single tap and the swipes as the gestures we own.
///
/// Gesture map:
///   - Single tap  : panel CLOSED -> capture + localize; panel OPEN -> SELECT focused item.
///                   This class owns the single tap. FrameCaptureManager never subscribes to
///                   the touchpad itself, so a tap can't also self-capture.
///   - Swipe up    : panel closed -> open destination list. In list -> focus next (down).
///   - Swipe down  : In list -> focus previous (up).
///   - Swipe left  : Back -> close the list / stop navigation.
///   - Swipe right : unmapped.
///   - Double tap / long press : left to the OS (back / toolbar). Never subscribed.
///
/// The whole model is one rule: single tap = localize, EXCEPT when the destination panel is
/// open, where it selects the focused row.
///
/// State drives interpretation (<see cref="NavigationUIState"/>). This component owns no UI
/// itself; it routes gestures into the existing <see cref="NavigationUIController"/> /
/// <see cref="NavigationController"/> public API and only adds a touch-focus highlight layer
/// on top (there is no EventSystem selection on this device).
///
/// Place this on an ALWAYS-ACTIVE GameObject (e.g. a root input object), NOT under the
/// navigationRoot that is hidden until first localization — that way a premature swipe can
/// still surface a "localize first" hint. All controller access is null-guarded because those
/// controllers only come alive once the navigationRoot is activated on first localization.
/// </summary>
public class NavigationTouchEvent : MonoBehaviour
{
    public enum NavigationUIState
    {
        Idle,                 // localized, no panel, not navigating
        Localizing,           // a localize triggered from Idle is in flight
        DestinationSelection, // POI list open, focus ring active
        Navigating            // actively routing to a destination
    }

    [Header("Controllers (optional — fall back to singletons)")]
    [Tooltip("Navigation UI controller. Defaults to NavigationUIController.instance at runtime.")]
    [SerializeField] private NavigationUIController navUI;

    [Tooltip("POI select list. Defaults to navUI.poiList at runtime.")]
    [SerializeField] private SelectList selectList;

    [Tooltip("Map localization manager. Used to reflect localize progress and gate the list.")]
    [SerializeField] private WearableLocalizationManager localizationManager;

    [Tooltip("Frame capture manager. A single tap (panel closed) calls Capture() on this. " +
             "It does not subscribe to the touchpad itself — this class owns the tap.")]
    [SerializeField] private FrameCaptureManager frameCaptureManager;

    [Header("Destination list scrolling")]
    [Tooltip("ScrollRect of the destination list, so the focused POI is kept on screen.")]
    [SerializeField] private ScrollRect destinationScrollRect;

    [Tooltip("How fast the list smooth-scrolls toward the focused item (normalized units/sec).")]
    [SerializeField] private float scrollSpeed = 8f;

    [Header("Focus highlight")]
    [Tooltip("Close button of the destination panel — becomes the top focusable row, selected " +
             "with a single tap. Optional; swipe-left also closes the panel.")]
    [SerializeField] private Button closeButton;

    [Tooltip("Tint applied to a focused button.")]
    [SerializeField] private Color buttonHighlightColor = new Color(0.2f, 0.6f, 1f, 1f);

    [Tooltip("Scale multiplier applied to a focused button.")]
    [SerializeField] private float buttonHighlightScale = 1.08f;

    [Header("Feedback")]
    [Tooltip("Show ToastManager messages for hints (needs a ToastManager in the scene).")]
    [SerializeField] private bool showToasts = true;

    // ---- runtime state -------------------------------------------------------
    private NavigationUIState m_State = NavigationUIState.Idle;
    private bool m_HasLocalizedOnce;

    // Focus ring is only built for DestinationSelection: [Close, POI0, POI1, ...].
    private readonly List<IFocusable> m_Focusables = new();
    private int m_FocusIndex;
    private int m_PoiCount; // number of POI items (excludes the Close entry)

    private Coroutine m_ScrollRoutine;

    // Resolved controller accessors (prefer inspector ref, fall back to singleton).
    private NavigationUIController NavUI => navUI != null ? navUI : NavigationUIController.instance;
    private SelectList List => selectList != null ? selectList
                              : (NavUI != null ? NavUI.poiList : null);
    private NavigationController NavController => NavigationController.instance;

    // =========================================================================
    // Lifecycle
    // =========================================================================

    private void Start()
    {
        SubscribeTouch();
        SubscribeLocalization();

        // Start clean.
        SetState(NavigationUIState.Idle);
    }

    private void OnDestroy()
    {
        UnsubscribeTouch();
        UnsubscribeLocalization();
    }

    private void Update()
    {
        // Detect navigation ending outside our control (arrival auto-stops, external stop).
        if (m_State == NavigationUIState.Navigating &&
            (NavController == null || !NavController.IsCurrentlyNavigating()))
        {
            SetState(NavigationUIState.Idle);
        }
    }

    // =========================================================================
    // Subscriptions
    // =========================================================================

    private void SubscribeTouch()
    {
        var t = SimpleTouchForLite.Instance; // lazily creates the singleton
        t.OnSimpleTap.AddListener(HandleSingleTap);
        t.OnSwipeUp.AddListener(HandleSwipeUp);
        t.OnSwipeDown.AddListener(HandleSwipeDown);
        t.OnSwipeLeft.AddListener(HandleSwipeLeft);
        // Swipe right is left unmapped, so the gesture stays free.
        // NOTE: long press (system toolbar) is OS-reserved — never subscribed. Double tap is
        // handled by the scene's DoubleTabBackSceneCtrl (back to Entry), not here.
        // FrameCaptureManager doesn't touch the touchpad, so the single tap is ours alone.
    }

    private void UnsubscribeTouch()
    {
        // Guard so teardown doesn't resurrect the singleton during scene unload.
        if (!SimpleTouchForLite.SingletonExist) return;
        var t = SimpleTouchForLite.Instance;
        t.OnSimpleTap.RemoveListener(HandleSingleTap);
        t.OnSwipeUp.RemoveListener(HandleSwipeUp);
        t.OnSwipeDown.RemoveListener(HandleSwipeDown);
        t.OnSwipeLeft.RemoveListener(HandleSwipeLeft);
    }

    private void SubscribeLocalization()
    {
        if (localizationManager == null) return;
        localizationManager.LocalizationInit.AddListener(OnLocalizationInit);
        localizationManager.LocalizationSuccess.AddListener(OnLocalizationSuccess);
        localizationManager.LocalizationFailure.AddListener(OnLocalizationFailure);
    }

    private void UnsubscribeLocalization()
    {
        if (localizationManager == null) return;
        localizationManager.LocalizationInit.RemoveListener(OnLocalizationInit);
        localizationManager.LocalizationSuccess.RemoveListener(OnLocalizationSuccess);
        localizationManager.LocalizationFailure.RemoveListener(OnLocalizationFailure);
    }

    // =========================================================================
    // Localization feedback
    // =========================================================================

    // Single tap fired a capture (owned by FrameCaptureManager). We only reflect progress.
    private void OnLocalizationInit()
    {
        // Only surface a blocking "Localizing" state when triggered from Idle; re-localizing
        // mid-flow (panel open / navigating) refines silently without disrupting the UI.
        if (m_State == NavigationUIState.Idle)
        {
            SetState(NavigationUIState.Localizing);
            Toast("Localizing…");
        }
    }

    private void OnLocalizationSuccess()
    {
        m_HasLocalizedOnce = true;
        if (m_State == NavigationUIState.Localizing)
            SetState(NavigationUIState.Idle);
    }

    private void OnLocalizationFailure()
    {
        if (m_State == NavigationUIState.Localizing)
            SetState(NavigationUIState.Idle);
    }

    // =========================================================================
    // Gesture handlers (interpretation depends on current state)
    // =========================================================================

    private void HandleSwipeUp(Vector2 _)
    {
        switch (m_State)
        {
            case NavigationUIState.Idle:
            case NavigationUIState.Navigating:
                OpenDestinationList(); // navigating -> switch destination
                break;
            case NavigationUIState.DestinationSelection:
                MoveFocus(+1); // highlight moves DOWN the list
                break;
            // Localizing: ignore — a capture is in flight.
        }
    }

    private void HandleSwipeDown(Vector2 _)
    {
        if (m_State == NavigationUIState.DestinationSelection)
            MoveFocus(-1); // highlight moves UP the list
    }

    private void HandleSwipeLeft(Vector2 _)
    {
        switch (m_State)
        {
            case NavigationUIState.DestinationSelection:
                CloseDestinationList(); // back / close shortcut
                break;
            case NavigationUIState.Navigating:
                StopNavigationAction(); // back / stop shortcut
                break;
        }
    }

    private void HandleSingleTap()
    {
        switch (m_State)
        {
            case NavigationUIState.DestinationSelection:
                // Panel open: a tap CONFIRMS the focused row (start nav, or close if Close focused).
                ActivateFocused();
                break;
            case NavigationUIState.Idle:
            case NavigationUIState.Navigating:
                // Panel closed: a tap (re-)localizes. We own the tap, so trigger capture ourselves.
                TriggerLocalize();
                break;
            // Localizing: ignore — a capture is already in flight.
        }
    }

    private void TriggerLocalize()
    {
        if (frameCaptureManager != null)
            frameCaptureManager.Capture(); // public alias for the guarded BeginCapture()
        // OnLocalizationInit (from MapLocalizationManager) will flip us to the Localizing state.
    }

    // =========================================================================
    // Actions
    // =========================================================================

    private void OpenDestinationList()
    {
        if (!m_HasLocalizedOnce)
        {
            Toast("Localize first — single-tap the touchpad");
            return;
        }

        var ui = NavUI;
        if (ui == null) return;
        if (m_State == NavigationUIState.DestinationSelection) return;

        // ToggleDestinationSelectUI opens the panel and renders the POIs synchronously.
        if (ui.DestinationSelectUI != null && !ui.DestinationSelectUI.activeSelf)
            ui.ToggleDestinationSelectUI();

        SetState(NavigationUIState.DestinationSelection);
    }

    private void CloseDestinationList()
    {
        var ui = NavUI;
        if (ui != null && ui.DestinationSelectUI != null && ui.DestinationSelectUI.activeSelf)
            ui.ToggleDestinationSelectUI(); // closes + resets search

        ResyncStateAfterAction();
    }

    private void ActivateFocused()
    {
        if (m_Focusables.Count == 0) return;
        m_Focusables[m_FocusIndex].Activate();
        // POI activation closes the panel and starts navigation (via ListItemUI.Go);
        // Close activation just closes the panel. Re-derive state from the controllers.
        ResyncStateAfterAction();
    }

    private void StopNavigationAction()
    {
        var ui = NavUI;
        if (ui != null)
            ui.ClickedStopButton(); // hides nav UI + NavigationController.StopNavigation()
        SetState(NavigationUIState.Idle);
    }

    // Re-derive the UI state from the live controllers after an action whose outcome
    // depends on existing logic (start nav, close panel, etc.).
    private void ResyncStateAfterAction()
    {
        var ui = NavUI;
        bool panelOpen = ui != null && ui.DestinationSelectUI != null &&
                         ui.DestinationSelectUI.activeSelf;

        if (panelOpen)
            SetState(NavigationUIState.DestinationSelection);
        else if (NavController != null && NavController.IsCurrentlyNavigating())
            SetState(NavigationUIState.Navigating);
        else
            SetState(NavigationUIState.Idle);
    }

    // =========================================================================
    // State machine
    // =========================================================================

    private void SetState(NavigationUIState next)
    {
        // --- leave current ---
        if (m_State == NavigationUIState.DestinationSelection)
            ClearFocusables();

        m_State = next;

        // --- enter next ---
        // Only the destination panel has a focus ring; Idle/Navigating/Localizing are gesture-direct.
        if (next == NavigationUIState.DestinationSelection)
            BuildDestinationFocusables();
    }

    // =========================================================================
    // Focus ring (destination list)
    // =========================================================================

    private void BuildDestinationFocusables()
    {
        ClearFocusables();

        var list = List;

        // Close button is the first focusable (logically "above" the POIs).
        if (closeButton != null)
        {
            m_Focusables.Add(new ButtonFocusable(closeButton, CloseDestinationList,
                                                 buttonHighlightColor, buttonHighlightScale));
        }

        // POI items were spawned synchronously by RenderPOIs under SpawnPoint, in display order.
        m_PoiCount = 0;
        if (list != null && list.SpawnPoint != null)
        {
            var items = list.SpawnPoint.GetComponentsInChildren<ListItemUI>(false);
            for (int i = 0; i < items.Length; i++)
            {
                m_Focusables.Add(new PoiFocusable(items[i], i));
                m_PoiCount++;
            }
        }

        if (m_Focusables.Count == 0)
        {
            Toast("No destinations available");
            return;
        }

        // Default focus to the first POI when present, otherwise the Close button.
        m_FocusIndex = (closeButton != null && m_PoiCount > 0) ? 1 : 0;
        m_Focusables[m_FocusIndex].SetFocused(true);
        EnsureFocusedVisible();
    }

    private void ClearFocusables()
    {
        for (int i = 0; i < m_Focusables.Count; i++)
            m_Focusables[i].SetFocused(false);
        m_Focusables.Clear();
        m_PoiCount = 0;

        if (m_ScrollRoutine != null)
        {
            StopCoroutine(m_ScrollRoutine);
            m_ScrollRoutine = null;
        }
    }

    private void MoveFocus(int dir)
    {
        if (m_State != NavigationUIState.DestinationSelection || m_Focusables.Count == 0)
            return;

        int next = Mathf.Clamp(m_FocusIndex + dir, 0, m_Focusables.Count - 1);
        if (next == m_FocusIndex) return; // already at an end — nothing to do

        m_Focusables[m_FocusIndex].SetFocused(false);
        m_FocusIndex = next;
        m_Focusables[m_FocusIndex].SetFocused(true);
        EnsureFocusedVisible();
    }

    // =========================================================================
    // Smooth scroll-to-focused
    // =========================================================================

    private void EnsureFocusedVisible()
    {
        if (destinationScrollRect == null || m_Focusables.Count == 0) return;

        // POI -> scroll to its index; Close (or anything else) -> snap to top.
        int targetIndex = (m_Focusables[m_FocusIndex] is PoiFocusable poi) ? poi.ListIndex : -1;

        if (m_ScrollRoutine != null) StopCoroutine(m_ScrollRoutine);
        m_ScrollRoutine = StartCoroutine(SmoothScrollToIndex(targetIndex));
    }

    private IEnumerator SmoothScrollToIndex(int index)
    {
        Canvas.ForceUpdateCanvases();
        float target = ComputeTargetNormalizedY(index);

        while (Mathf.Abs(destinationScrollRect.verticalNormalizedPosition - target) > 0.001f)
        {
            destinationScrollRect.verticalNormalizedPosition = Mathf.MoveTowards(
                destinationScrollRect.verticalNormalizedPosition, target,
                scrollSpeed * Time.deltaTime);
            yield return null;
        }

        destinationScrollRect.verticalNormalizedPosition = target;
        m_ScrollRoutine = null;
    }

    // verticalNormalizedPosition: 1 = top of list, 0 = bottom.
    private float ComputeTargetNormalizedY(int index)
    {
        var list = List;
        if (list == null || list.heightOfPrefab <= 0) return 1f;

        float itemHeight = list.heightOfPrefab;
        float contentHeight = m_PoiCount * itemHeight;

        RectTransform viewport = destinationScrollRect.viewport != null
            ? destinationScrollRect.viewport
            : (RectTransform)destinationScrollRect.transform;
        float viewportHeight = viewport.rect.height;

        float scrollable = contentHeight - viewportHeight;
        if (scrollable <= 0f || index < 0) return 1f; // everything fits, or Close -> top

        // Pixels currently scrolled down from the top.
        float currentTop = (1f - destinationScrollRect.verticalNormalizedPosition) * scrollable;
        float currentBottom = currentTop + viewportHeight;

        float itemTop = index * itemHeight;
        float itemBottom = itemTop + itemHeight;

        float desiredTop = currentTop;
        if (itemTop < currentTop) desiredTop = itemTop;                      // reveal above
        else if (itemBottom > currentBottom) desiredTop = itemBottom - viewportHeight; // reveal below

        desiredTop = Mathf.Clamp(desiredTop, 0f, scrollable);
        return 1f - desiredTop / scrollable;
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private void Toast(string message)
    {
        if (showToasts)
            ToastManager.Instance?.ShowToast(message);
    }

    // =========================================================================
    // Focusable abstraction — modular so new screens can add their own elements.
    // =========================================================================

    /// <summary>A UI element that can receive touch focus and be activated by a single tap.</summary>
    private interface IFocusable
    {
        void SetFocused(bool on);
        void Activate();
    }

    /// <summary>Wraps a <see cref="Button"/>: tint + scale on focus, invokes an action on activate.</summary>
    private sealed class ButtonFocusable : IFocusable
    {
        private readonly Button m_Button;
        private readonly System.Action m_OnActivate;
        private readonly Color m_NormalColor;
        private readonly Color m_FocusColor;
        private readonly Vector3 m_BaseScale;
        private readonly float m_FocusScale;

        public ButtonFocusable(Button button, System.Action onActivate, Color focusColor, float focusScale)
        {
            m_Button = button;
            m_OnActivate = onActivate;
            m_FocusColor = focusColor;
            m_FocusScale = focusScale;
            m_NormalColor = (button != null && button.image != null) ? button.image.color : Color.white;
            m_BaseScale = button != null ? button.transform.localScale : Vector3.one;
        }

        public void SetFocused(bool on)
        {
            if (m_Button == null) return;
            if (m_Button.image != null)
                m_Button.image.color = on ? m_FocusColor : m_NormalColor;
            m_Button.transform.localScale = on ? m_BaseScale * m_FocusScale : m_BaseScale;
        }

        public void Activate() => m_OnActivate?.Invoke();
    }

    /// <summary>Wraps a spawned <see cref="ListItemUI"/> POI row.</summary>
    private sealed class PoiFocusable : IFocusable
    {
        private readonly ListItemUI m_Item;

        /// <summary>Display index within the rendered list, used for scroll-to-visible.</summary>
        public int ListIndex { get; }

        public PoiFocusable(ListItemUI item, int listIndex)
        {
            m_Item = item;
            ListIndex = listIndex;
        }

        public void SetFocused(bool on)
        {
            if (m_Item != null) m_Item.SetHighlighted(on);
        }

        public void Activate()
        {
            // Drives the existing flow: SetPOIForNavigation + close panel + show nav UI.
            if (m_Item != null) m_Item.Go();
        }
    }
}
