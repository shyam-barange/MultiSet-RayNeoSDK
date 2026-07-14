// Built-in Render Pipeline occlusion shader for the RayNeo X3 Pro project.
//
// Writes depth but no color (ColorMask 0), rendered early (Queue "Geometry-1"), so the real-world
// object's mesh occludes virtual content placed behind it — the AR "phantom/occluder" effect.
// Built-in equivalent of the SDK's URP OcclusionMat, which won't compile in this project.
//
// Referenced by Resources/Materials/OcclusionMat (repointed to this Built-in shader), used by the
// MultiSet ObjectMeshHandler / MapMeshHandler for the occlusion visualization option.
Shader "RayNeo/Occlusion"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry-1" }

        Pass
        {
            ZWrite On
            ZTest LEqual
            ColorMask 0
        }
    }

    Fallback Off
}
