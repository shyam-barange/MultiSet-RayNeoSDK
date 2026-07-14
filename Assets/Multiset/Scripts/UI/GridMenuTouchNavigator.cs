using System.Collections.Generic;
using RayNeo;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Drives a head-locked, vertically-stacked button menu (the Entry scene's list of
/// Localization / Navigation / ObjectTracking / Exit buttons) with the RayNeo X3 Pro temple
/// touchpad instead of a LaserBeam / EventSystem raycast.
///
/// The Canvas is parented under the head camera, so gaze / pointer selection of UI is
/// unreliable. This component layers a touch-driven focus highlight on top of the existing
/// buttons and routes gestures from <see cref="SimpleTouchForLite"/>:
///
///   - Swipe up    : focus the previous button (index - 1)
///   - Swipe down  : focus the next button     (index + 1)
///   - Single tap  : invoke the focused button's onClick.
///
/// The buttons are treated as one vertical list; focus clamps at the top / bottom (no wrap).
/// Double tap (OS exit) and long press (system toolbar) are reserved by the OS/app on the
/// X3 Pro, so we never subscribe to them. Left / right swipes are intentionally ignored.
///
/// Buttons are auto-discovered as the child <see cref="Button"/>s of <see cref="buttonContainer"/>
/// in sibling (visual) order — i.e. top-to-bottom for a vertical layout.
///
/// Place this on an always-active object in the scene (the container itself is fine).
/// </summary>
public class GridMenuTouchNavigator : MonoBehaviour
{
    [Header("Buttons")]
    [Tooltip("Parent of the menu buttons (the vertical layout object). Its child Buttons are " +
             "collected top-to-bottom in sibling order. Defaults to this GameObject if left empty.")]
    [SerializeField] private Transform buttonContainer;

    [Tooltip("Include inactive child buttons when collecting. Usually leave off.")]
    [SerializeField] private bool includeInactiveButtons;

    [Header("Focus highlight")]
    [Tooltip("Tint applied to the focused button's image.")]
    [SerializeField] private Color highlightColor = new(0.2f, 0.6f, 1f, 1f);

    [Tooltip("Local scale multiplier applied to the focused button.")]
    [SerializeField] private float highlightScale = 1.08f;

    [Tooltip("Which button is focused when the menu first appears.")]
    [SerializeField] private int initialFocusIndex = 0;

    // ---- runtime state -------------------------------------------------------
    private readonly List<ButtonFocus> m_Buttons = new();
    private int m_FocusIndex = -1;
    private bool m_Subscribed;

    // =========================================================================
    // Lifecycle
    // =========================================================================

    private void Start()
    {
        CollectButtons();
        SubscribeTouch();

        // Set the opening focus.
        if (m_Buttons.Count > 0)
            SetFocus(Mathf.Clamp(initialFocusIndex, 0, m_Buttons.Count - 1));
    }

    private void OnDestroy()
    {
        UnsubscribeTouch();
        // Restore every button to its authored look so we never leave a tint/scale behind.
        for (int i = 0; i < m_Buttons.Count; i++)
            m_Buttons[i].SetFocused(false);
    }

    // =========================================================================
    // Button collection
    // =========================================================================

    private void CollectButtons()
    {
        m_Buttons.Clear();

        Transform root = buttonContainer != null ? buttonContainer : transform;

        // GetComponentsInChildren walks depth-first in hierarchy order, which for a flat
        // vertical layout matches the visual (top-to-bottom) order of the buttons.
        var found = root.GetComponentsInChildren<Button>(includeInactiveButtons);
        for (int i = 0; i < found.Length; i++)
            m_Buttons.Add(new ButtonFocus(found[i], highlightColor, highlightScale));

        if (m_Buttons.Count == 0)
            Debug.LogWarning("[GridMenuTouchNavigator] No buttons found under " +
                             (root != null ? root.name : "null") + ".", this);
    }

    // =========================================================================
    // Touch subscription
    // =========================================================================

    private void SubscribeTouch()
    {
        if (m_Subscribed) return;
        var t = SimpleTouchForLite.Instance; // lazily creates the singleton
        t.OnSimpleTap.AddListener(HandleSingleTap);
        t.OnSwipeUp.AddListener(HandleSwipeUp);
        t.OnSwipeDown.AddListener(HandleSwipeDown);
        // Left / right swipes are ignored (vertical menu). Double tap (exit) and long press
        // (toolbar) are OS/app-reserved — never subscribed.
        m_Subscribed = true;
    }

    private void UnsubscribeTouch()
    {
        if (!m_Subscribed) return;
        m_Subscribed = false;
        // Guard so teardown doesn't resurrect the singleton during scene unload.
        if (!SimpleTouchForLite.SingletonExist) return;
        var t = SimpleTouchForLite.Instance;
        t.OnSimpleTap.RemoveListener(HandleSingleTap);
        t.OnSwipeUp.RemoveListener(HandleSwipeUp);
        t.OnSwipeDown.RemoveListener(HandleSwipeDown);
    }

    // =========================================================================
    // Gesture handlers
    // =========================================================================

    private void HandleSwipeDown(Vector2 _) => MoveFocus(+1); // next (down the list)
    private void HandleSwipeUp(Vector2 _) => MoveFocus(-1);   // previous (up the list)

    private void HandleSingleTap()
    {
        if (m_FocusIndex < 0 || m_FocusIndex >= m_Buttons.Count) return;
        m_Buttons[m_FocusIndex].Click();
    }

    // =========================================================================
    // Focus
    // =========================================================================

    // Move focus by a signed step (-1 up, +1 down), clamped to the list bounds.
    private void MoveFocus(int step)
    {
        if (m_Buttons.Count == 0) return;

        int next = Mathf.Clamp(m_FocusIndex + step, 0, m_Buttons.Count - 1);
        if (next == m_FocusIndex) return; // already at the top / bottom
        SetFocus(next);
    }

    private void SetFocus(int index)
    {
        if (index < 0 || index >= m_Buttons.Count) return;

        if (m_FocusIndex >= 0 && m_FocusIndex < m_Buttons.Count)
            m_Buttons[m_FocusIndex].SetFocused(false);

        m_FocusIndex = index;
        m_Buttons[m_FocusIndex].SetFocused(true);
    }

    /// <summary>
    /// Re-scan the container for buttons (call after adding/removing menu items at runtime).
    /// Keeps focus on the same index where possible.
    /// </summary>
    public void Refresh()
    {
        int keep = m_FocusIndex;
        CollectButtons();
        m_FocusIndex = -1;
        if (m_Buttons.Count > 0)
            SetFocus(Mathf.Clamp(keep < 0 ? initialFocusIndex : keep, 0, m_Buttons.Count - 1));
    }

    // =========================================================================
    // Per-button focus wrapper (tint + scale, non-destructive restore)
    // =========================================================================

    private sealed class ButtonFocus
    {
        private readonly Button m_Button;
        private readonly Color m_FocusColor;
        private readonly float m_FocusScale;
        private readonly Color m_NormalColor;
        private readonly Vector3 m_BaseScale;
        private readonly bool m_HasImage;

        public ButtonFocus(Button button, Color focusColor, float focusScale)
        {
            m_Button = button;
            m_FocusColor = focusColor;
            m_FocusScale = focusScale;
            m_HasImage = button != null && button.image != null;
            m_NormalColor = m_HasImage ? button.image.color : Color.white;
            m_BaseScale = button != null ? button.transform.localScale : Vector3.one;
        }

        public void SetFocused(bool on)
        {
            if (m_Button == null) return;
            if (m_HasImage)
                m_Button.image.color = on ? m_FocusColor : m_NormalColor;
            m_Button.transform.localScale = on ? m_BaseScale * m_FocusScale : m_BaseScale;
        }

        public void Click()
        {
            // Honour interactability, just like a real pointer click would.
            if (m_Button != null && m_Button.interactable)
                m_Button.onClick.Invoke();
        }
    }
}
