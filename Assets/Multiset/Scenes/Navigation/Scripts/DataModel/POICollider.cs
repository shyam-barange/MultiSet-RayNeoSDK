using UnityEngine;

/**
 * Handles arrival of user (ARCamera) in collider of poi.
 * 
 * Note: Is only triggered when collider of ARCamera is enabled during navigation.
 */
public class POICollider : MonoBehaviour
{
    // assigned POI to this collider
    POI poi;

    // True when the collider belongs to the user's head/AR camera. Robust to the camera
    // GameObject's name: accepts the legacy "ARCamera" name OR whatever Camera.main is on
    // RayNeo (the head camera), so arrival detection works without renaming the rig camera.
    private static bool IsUserCamera(Collider other)
    {
        if (other.gameObject.name == "ARCamera")
            return true;
        return Camera.main != null && other.gameObject == Camera.main.gameObject;
    }

    // Detect if user (respectively head camera) hits collider of POI.
    void OnTriggerEnter(Collider other)
    {
        if (IsUserCamera(other))
        {
            Debug.Log("User visited " + poi.poiName);
            poi.Arrived();
        }
    }

    // Detect if user (respectively head camera) left collider of POI.
    void OnTriggerExit(Collider other)
    {
        if (IsUserCamera(other))
        {
            Debug.Log("User left " + poi.poiName);
        }
    }

    // Set poi from POI script.
    public void SetPOI(POI aPoi)
    {
        poi = aPoi;
    }
}
