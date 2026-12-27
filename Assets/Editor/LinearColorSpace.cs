using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace IronManGame.Editor
{
    /// <summary>
    /// Project-settings + scene guard, run on editor load
    /// and whenever a scene opens.
    ///
    /// v0.1.16: HDRP does not support Gamma color space —
    /// force Linear. Also clears any legacy procedural
    /// skybox so HDRP Physically Based Sky owns the sky.
    /// v0.1.17: force active Input handling = Both (2);
    /// the game reads legacy UnityEngine.Input.
    /// v0.1.20: Tucker's Console still showed the deprecated
    /// Procedural Sky warning, ~18 missing-script warnings,
    /// and "m_ActiveInputHandler not found". His locally
    /// saved Main.unity carries the procedural skybox (the
    /// shipped scene already has m_SkyboxMaterial: 0), so
    /// clear it on scene open and save; strip missing-script
    /// components from scene objects the same way; and find
    /// the input-handler property by scanning every object
    /// in ProjectSettings.asset plus a PlayerSettings
    /// reflection fallback, instead of assuming assets[0].
    ///
    /// Filename kept as LinearColorSpace.cs so the
    /// overwrite-only updater replaces older copies.
    /// </summary>
    [InitializeOnLoad]
    public static class LinearColorSpace
    {
        static LinearColorSpace()
        {
            Debug.Log("IronManGame: editor guard "
                + "v0.1.27 ran.");
            EnforceProjectSettings();
            // v0.1.22: input handling kept reverting after
            // auto-updates — the updater overwrote
            // ProjectSettings.asset while the editor held its
            // own in-memory copy, which Unity then saved back
            // over the file. Updater now skips settings files,
            // and this guard re-enforces before every Play.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode)
                    EnforceProjectSettings();
            };
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorApplication.delayCall += () =>
            {
                for (int i = 0;
                    i < SceneManager.sceneCount; i++)
                    CleanScene(SceneManager.GetSceneAt(i));
            };
            // Missing-script warnings persisted through
            // v0.1.23: they are on runtime-created objects
            // (not in the saved scene), so edit-mode scene
            // cleaning never sees them. Strip every loaded
            // object once Play starts, DontDestroyOnLoad
            // included.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode)
                {
                    // v0.1.27: legacy Input only reaches the
                    // game when the Game view has focus; after
                    // Play the Console/Project view often keeps
                    // it, so keys/clicks look dead. Focus the
                    // Game view once Play has started.
                    EditorApplication.delayCall += FocusGameView;
                    // Objects spawn over the first frames;
                    // strip repeatedly for ~5 s of Play.
                    double until = EditorApplication
                        .timeSinceStartup + 5.0;
                    EditorApplication.CallbackFunction tick
                        = null;
                    tick = () =>
                    {
                        StripRuntimeMissingScripts();
                        if (EditorApplication.timeSinceStartup
                                > until
                            || !EditorApplication.isPlaying)
                            EditorApplication.update -= tick;
                    };
                    EditorApplication.update += tick;
                }
            };
        }

        private static void FocusGameView()
        {
            try
            {
                System.Type gameView = System.Type.GetType(
                    "UnityEditor.GameView,UnityEditor");
                if (gameView == null) return;
                MethodInfo focus = typeof(EditorWindow)
                    .GetMethods(BindingFlags.Public
                        | BindingFlags.Static)
                    .FirstOrDefault(m =>
                        m.Name == "FocusWindowIfItsOpen"
                        && m.IsGenericMethodDefinition);
                if (focus != null)
                {
                    focus.MakeGenericMethod(gameView)
                        .Invoke(null, null);
                    Debug.Log("IronManGame: Game view focused "
                        + "for input.");
                    return;
                }
                EditorWindow window = EditorWindow.GetWindow(
                    gameView, false, null, false);
                if (window != null) window.Focus();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("IronManGame: could not focus "
                    + "Game view: " + e.Message);
            }
        }

        private static void OnSceneOpened(Scene scene,
            OpenSceneMode mode)
        {
            CleanScene(scene);
        }

        /// <summary>Clear a deprecated procedural skybox and
        /// remove missing-script components; save the scene
        /// only if something actually changed and we are not
        /// in Play mode.</summary>
        private static void CleanScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded
                || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            bool changed = false;
            // Any scene skybox, not just Skybox/Procedural:
            // the shader-name check missed on Tucker's
            // machine (warning persisted through v0.1.23).
            // HDRP volume sky owns the sky; a scene skybox
            // is always legacy here.
            if (RenderSettings.skybox != null)
            {
                RenderSettings.skybox = null;
                changed = true;
                Debug.Log("IronManGame: cleared deprecated "
                    + "Procedural Sky skybox.");
            }
            int removed = 0;
            foreach (GameObject go in
                scene.GetRootGameObjects())
                removed += StripMissingScripts(go.transform);
            if (removed > 0)
            {
                changed = true;
                Debug.Log("IronManGame: removed " + removed
                    + " missing-script component(s) from "
                    + scene.name + ".");
            }
            if (changed && !string.IsNullOrEmpty(scene.path))
            {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
        }

        private static void StripRuntimeMissingScripts()
        {
            int removed = 0;
            var names = new System.Collections.Generic
                .List<string>();
            foreach (GameObject go in Resources
                .FindObjectsOfTypeAll<GameObject>())
            {
                if (go == null || !go.scene.IsValid())
                    continue;
                int n = GameObjectUtility
                    .RemoveMonoBehavioursWithMissingScript(go);
                if (n > 0) { removed += n; names.Add(go.name); }
            }
            if (removed > 0)
                Debug.Log("IronManGame: stripped " + removed
                    + " runtime missing-script component(s) from: "
                    + string.Join(", ", names.ToArray()));
        }

        private static int StripMissingScripts(Transform t)
        {
            int removed = GameObjectUtility
                .RemoveMonoBehavioursWithMissingScript(
                    t.gameObject);
            for (int i = 0; i < t.childCount; i++)
                removed += StripMissingScripts(t.GetChild(i));
            return removed;
        }

        private static void EnforceProjectSettings()
        {
            bool colorDone = false;
            bool inputDone = false;
            Object[] assets = AssetDatabase
                .LoadAllAssetsAtPath(
                    "ProjectSettings/ProjectSettings.asset");
            if (assets != null)
            {
                foreach (Object asset in assets)
                {
                    if (asset == null) continue;
                    var so = new SerializedObject(asset);
                    if (!colorDone)
                        colorDone = TrySetInt(so,
                            "m_ActiveColorSpace", 1,
                            "color space set to Linear "
                            + "(HDRP requirement). Unity may "
                            + "reimport assets once.");
                    if (!inputDone)
                        // v0.1.25: Tucker's Console proved
                        // the serialized name is
                        // activeInputHandler (no m_ prefix).
                        inputDone = TrySetInt(so,
                            "activeInputHandler", 2,
                            "active Input handling set to "
                            + "Both (legacy Input + Input "
                            + "System package). Restart the "
                            + "editor if Unity asks.");
                    so.ApplyModifiedProperties();
                }
            }
            if (!colorDone
                && PlayerSettings.colorSpace
                    != ColorSpace.Linear)
            {
                PlayerSettings.colorSpace = ColorSpace.Linear;
                colorDone = true;
            }
            if (!inputDone)
                inputDone = TryPlayerSettingsInputHandler();
            if (!inputDone && assets != null)
            {
                // Diagnostic: name every Input-ish property
                // Unity actually exposes, so the next Console
                // screenshot pinpoints the real field name.
                var names = new System.Collections.Generic
                    .List<string>();
                foreach (Object asset in assets)
                {
                    if (asset == null) continue;
                    var so = new SerializedObject(asset);
                    SerializedProperty it = so.GetIterator();
                    while (it.Next(true))
                        if (it.name.IndexOf("Input",
                                System.StringComparison
                                    .OrdinalIgnoreCase) >= 0)
                            names.Add(it.name);
                }
                Debug.LogWarning("IronManGame: Input "
                    + "properties found: "
                    + string.Join(", ", names.ToArray()));
            }
            if (!inputDone)
                Debug.LogWarning("IronManGame: could not "
                    + "enforce active Input handling; set "
                    + "Player > Active Input Handling to "
                    + "Both manually if controls are dead.");
        }

        /// <summary>PlayerSettings.activeInputHandler exists
        /// in newer Unity but is not public on every version;
        /// set it by reflection when present.</summary>
        private static bool TryPlayerSettingsInputHandler()
        {
            try
            {
                PropertyInfo prop = typeof(PlayerSettings)
                    .GetProperty("activeInputHandler",
                        BindingFlags.Public
                        | BindingFlags.NonPublic
                        | BindingFlags.Static);
                if (prop == null || !prop.CanWrite)
                    return false;
                object value = System.Enum.ToObject(
                    prop.PropertyType, 2); // Both
                object current = prop.GetValue(null, null);
                if (current != null && current.Equals(value))
                    return true;
                prop.SetValue(null, value, null);
                object readback = prop.GetValue(null, null);
                Debug.Log("IronManGame: active Input handling "
                    + "set to Both via PlayerSettings "
                    + "(readback: " + readback + "). "
                    + "Restart the editor if Unity asks.");
                return readback != null
                    && readback.Equals(value);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("IronManGame: "
                    + "PlayerSettings.activeInputHandler "
                    + "reflection failed: " + e.Message);
                return false;
            }
        }

        /// <summary>True when the property exists (whether or
        /// not it needed changing).</summary>
        private static bool TrySetInt(SerializedObject so,
            string property, int value, string logMessage)
        {
            SerializedProperty prop = so.FindProperty(property);
            if (prop == null) return false;
            bool isEnum = prop.propertyType
                == SerializedPropertyType.Enum;
            int current = isEnum
                ? prop.enumValueIndex : prop.intValue;
            if (current != value)
            {
                if (isEnum) prop.enumValueIndex = value;
                else prop.intValue = value;
                so.ApplyModifiedProperties();
                AssetDatabase.SaveAssets();
                Debug.Log("IronManGame: " + logMessage);
            }
            // Readback so the Console proves the value.
            var verify = new SerializedObject(
                so.targetObject);
            SerializedProperty vp =
                verify.FindProperty(property);
            if (vp != null)
                Debug.Log("IronManGame: " + property
                    + " = " + (vp.propertyType
                        == SerializedPropertyType.Enum
                        ? vp.enumValueIndex : vp.intValue)
                    + " (2 = Both / 1 = Linear).");
            return true;
        }
    }
}
