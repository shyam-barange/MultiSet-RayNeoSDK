using System.Collections;
using MultiSet;
using Unity.AI.Navigation;
using UnityEngine;

/// <summary>
/// Bridges RayNeo VPS localization to the navigation system.
///
/// Intended flow (authored in the Editor):
///   1. Download the scanned-space map mesh as a child of <c>Map Space</c>.
///   2. Add a <see cref="NavMeshSurface"/> on (or under) <c>Map Space</c> and BAKE it, so the
///      NavMesh data is stored relative to that geometry. Place all POIs on the baked surface.
///   3. Build the app.
///
/// At runtime <see cref="MapLocalizationManager"/> applies the localized pose to the
/// <c>Map Space</c> transform, which carries the map mesh, the POIs, and the NavMesh surface with
/// it. One catch: a baked <see cref="NavMeshSurface"/> registers its data with the navigation
/// system at a FIXED world transform when it is enabled — it does not automatically follow a
/// transform that moves afterwards. So after each localization we re-register the (already baked)
/// data at Map Space's new pose via <c>RemoveData()</c> + <c>AddData()</c>. No runtime re-bake is
/// needed (and would fail anyway if the map mesh is an EditorOnly object stripped from the build).
///
/// The navigation gameplay root (NavigationController, ShowPath, PathEstimationUtils, the agent,
/// the navigation UI) is kept inactive until the first successful localization, so nothing tries
/// to path-find before the map is placed.
/// </summary>
public class RayNeoNavigationBootstrap : MonoBehaviour
{
    [Header("References")]
    [Tooltip("The map localizer that repositions Map Space on a successful VPS query.")]
    public WearableLocalizationManager localizer;

    [Tooltip("NavMeshSurface on (or under) Map Space holding the pre-baked NavMesh data.")]
    public NavMeshSurface navMeshSurface;

    [Tooltip("Root of the navigation gameplay (controllers, agent, UI). Hidden until the first " +
             "successful localization, then activated. Leave empty to skip gating.")]
    public GameObject navigationRoot;

    [Header("Behaviour")]
    [Tooltip("Re-align the NavMesh to Map Space after EVERY successful localization (recommended), " +
             "not just the first — keeps paths correct as re-localization refines the pose.")]
    public bool realignOnEveryLocalization = true;

    private bool m_Initialized;

    private void Awake()
    {
        if (navigationRoot != null)
            navigationRoot.SetActive(false);
    }

    private void OnEnable()
    {
        if (localizer != null)
            localizer.OnLocalizationWithResponse += OnLocalized;
    }

    private void OnDisable()
    {
        if (localizer != null)
            localizer.OnLocalizationWithResponse -= OnLocalized;
    }

    private void OnLocalized(LocalizationSuccessResponse _)
    {
        if (navMeshSurface != null && (realignOnEveryLocalization || !m_Initialized))
            StartCoroutine(RealignNavMeshNextFrame());

        if (!m_Initialized)
        {
            m_Initialized = true;
            if (navigationRoot != null)
            {
                navigationRoot.SetActive(true);
                Debug.Log("[RayNeoNavigation] First localization — navigation activated.");
            }
        }
    }

    // Wait one frame so Map Space's transform change is fully applied before re-registering data.
    private IEnumerator RealignNavMeshNextFrame()
    {
        yield return null;

        navMeshSurface.RemoveData();
        navMeshSurface.AddData(); // re-adds the baked data at Map Space's current world transform
        Debug.Log("[RayNeoNavigation] NavMesh re-aligned to localized Map Space at " +
                  navMeshSurface.transform.position.ToString("F3"));
    }
}
