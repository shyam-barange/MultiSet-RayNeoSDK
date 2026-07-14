

using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using TMPro;
using UnityEngine.UI;

/**
 * Represents data object as list item in UI.
 * Can be used with multiple data objects.
 */
public class ListItemUI : MonoBehaviour
{
    [Tooltip("Title of list element in UI")]
    public TextMeshProUGUI title;

    [Tooltip("Button to start navigation")]
    public GameObject startNavigationButton;

    [Tooltip("Button to select item")]
    public Button itemSelectButton;

    [Tooltip("Data object for this list item")]
    public ListItemData dataObject;

    [Tooltip("Label to show distance to the object")]
    public TextMeshProUGUI distance;

    [Header("Touch focus highlight")]
    [Tooltip("Graphic tinted when this item is focused via touch gestures. Falls back to itemSelectButton's image when left empty.")]
    public Graphic highlightTarget;

    [Tooltip("Background colour when focused")]
    public Color highlightColor = new Color(0.2f, 0.6f, 1f, 1f);

    [Tooltip("Local scale multiplier applied while focused")]
    public float highlightScale = 1.08f;

    // Resolved once so we don't poke the Button graphic every frame.
    Graphic m_Highlight;
    Color m_OriginalColor;   // the row's authored colour, restored when un-focused
    bool m_HighlightResolved;

    // Set variables for this list item. Should be called during rendering of item list.
    public void SetListItemData(ListItemData data)
    {
        dataObject = data;
        title.text = data.listTitle;

        // start un-focused so a freshly rendered list has a clean baseline
        SetHighlighted(false);
    }

    /// <summary>
    /// Visually marks this item as the focused list element (touch-driven selection).
    /// Tints the highlight graphic and scales the item up. Driven by NavigationTouchEvent;
    /// there is no raycast/pointer selection on the X3 Pro.
    /// </summary>
    public void SetHighlighted(bool on)
    {
        if (!m_HighlightResolved)
        {
            // Prefer the explicit target, otherwise reuse the select button's own image.
            m_Highlight = highlightTarget != null ? highlightTarget
                        : (itemSelectButton != null ? itemSelectButton.image : null);
            // Capture the authored colour so un-focusing restores it (non-destructive).
            if (m_Highlight != null) m_OriginalColor = m_Highlight.color;
            m_HighlightResolved = true;
        }

        if (m_Highlight != null)
            m_Highlight.color = on ? highlightColor : m_OriginalColor;

        transform.localScale = on ? Vector3.one * highlightScale : Vector3.one;
    }

    void Update()
    {
        distance.text = GetDistance();
    }

    // click on go button
    public void Go()
    {
        if (dataObject is POI)
        {
            NavigationUIController.instance.ClickedStartNavigation((dataObject as POI));
        }
    }

    // get estimated distance for this object
    string GetDistance()
    {
        float distance = PathEstimationUtils.instance.EstimateDistanceToPosition(dataObject as POI);
        if (distance > 0)
        {
            return (int)distance + " m";
        }
        else if (distance == -2)
        {
            return "Unreachable";
        }
        else
        {
            // No path yet — the agent has not landed on the NavMesh (pre-localization).
            return "—";
        }
    }
}
