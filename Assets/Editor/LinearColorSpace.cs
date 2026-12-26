using UnityEditor;
using UnityEngine;

namespace IronManGame.Editor
{
    /// <summary>
    /// v0.1.16 hotfix: HDRP does not support Gamma color
    /// space ("High Definition Render Pipeline doesn't
    /// support Gamma mode") — that was the root cause of
    /// the dark/broken HDRP lighting in v0.1.12-0.1.15.
    /// The project shipped without ProjectSettings.asset,
    /// so Unity defaulted to Gamma. Force Linear on editor
    /// load; Unity reimports assets once and HDRP then
    /// renders as authored. Also clears any legacy
    /// procedural skybox so the HDRP Physically Based Sky
    /// owns the sky (deprecated Procedural Sky warning).
    /// </summary>
    [InitializeOnLoad]
    public static class LinearColorSpace
    {
        static LinearColorSpace()
        {
            if (PlayerSettings.colorSpace != ColorSpace.Linear)
            {
                PlayerSettings.colorSpace = ColorSpace.Linear;
                Debug.Log("IronManGame: color space set to "
                    + "Linear (HDRP requirement). Unity may "
                    + "reimport assets once.");
            }
            if (RenderSettings.skybox != null
                && RenderSettings.skybox.shader != null
                && RenderSettings.skybox.shader.name
                    == "Skybox/Procedural")
            {
                RenderSettings.skybox = null;
                Debug.Log("IronManGame: cleared deprecated "
                    + "Procedural Sky skybox.");
            }
        }
    }
}
