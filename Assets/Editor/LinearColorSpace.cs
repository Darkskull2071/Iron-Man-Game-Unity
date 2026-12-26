using UnityEditor;
using UnityEngine;

namespace IronManGame.Editor
{
    /// <summary>
    /// Project-settings guard, run on every editor load.
    ///
    /// v0.1.16: HDRP does not support Gamma color space
    /// ("High Definition Render Pipeline doesn't support
    /// Gamma mode") — root cause of the dark/broken HDRP
    /// lighting in v0.1.12-0.1.15. Force Linear; Unity
    /// reimports assets once and HDRP then renders as
    /// authored. Also clears any legacy procedural skybox
    /// so the HDRP Physically Based Sky owns the sky
    /// (deprecated Procedural Sky warning).
    ///
    /// v0.1.17: the minimal ProjectSettings.asset shipped
    /// in v0.1.16 let Unity default active Input handling
    /// to the Input System package, but the game reads
    /// legacy UnityEngine.Input — Console flooded with
    /// InvalidOperationException and controls were dead.
    /// Force m_ActiveInputHandler = 2 (Both: legacy Input
    /// works, Input System package stays available for
    /// HDRP dependencies). PlayerSettings has no public
    /// setter for this, so go through SerializedObject on
    /// the ProjectSettings asset. Unity may prompt for an
    /// editor restart after the change; that is expected.
    ///
    /// Filename kept as LinearColorSpace.cs so the
    /// overwrite-only updater replaces the v0.1.16 copy
    /// instead of leaving a stale duplicate behind.
    /// </summary>
    [InitializeOnLoad]
    public static class LinearColorSpace
    {
        static LinearColorSpace()
        {
            EnforceProjectSettings();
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

        private static void EnforceProjectSettings()
        {
            Object[] assets = AssetDatabase
                .LoadAllAssetsAtPath(
                    "ProjectSettings/ProjectSettings.asset");
            if (assets == null || assets.Length == 0
                || assets[0] == null)
            {
                // Fall back to the public API for color
                // space; input handler has no public API.
                if (PlayerSettings.colorSpace
                    != ColorSpace.Linear)
                    PlayerSettings.colorSpace
                        = ColorSpace.Linear;
                Debug.LogWarning("IronManGame: could not "
                    + "load ProjectSettings.asset to enforce "
                    + "input handling.");
                return;
            }

            var so = new SerializedObject(assets[0]);
            bool changed = false;
            changed |= SetInt(so, "m_ActiveColorSpace", 1,
                "color space set to Linear "
                + "(HDRP requirement). Unity may reimport "
                + "assets once.");
            changed |= SetInt(so, "m_ActiveInputHandler", 2,
                "active Input handling set to Both "
                + "(legacy Input + Input System package). "
                + "Restart the editor if Unity asks.");
            if (changed)
            {
                so.ApplyModifiedProperties();
                AssetDatabase.SaveAssets();
            }
        }

        private static bool SetInt(SerializedObject so,
            string property, int value, string logMessage)
        {
            SerializedProperty prop
                = so.FindProperty(property);
            if (prop == null)
            {
                Debug.LogWarning("IronManGame: "
                    + property + " not found in "
                    + "ProjectSettings; skipped.");
                return false;
            }
            if (prop.intValue == value) return false;
            prop.intValue = value;
            Debug.Log("IronManGame: " + logMessage);
            return true;
        }
    }
}
