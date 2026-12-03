using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TailArmWorkshop
{
    public static class TailArmBuild
    {
        private const string ScenePath = "Assets/Scenes/Workshop.unity";

        [MenuItem("Workshop/Create or Open Workshop Scene")]
        public static void CreateScene()
        {
            PrepareScene();
        }

        public static void BuildAndOpenGame()
        {
            BuildWindows();
            EditorApplication.EnterPlaymode();
        }

        [MenuItem("Workshop/Build Windows Player")]
        public static void BuildWindows()
        {
            if (!PrepareScene()) return;

            string project = Directory.GetParent(Application.dataPath).FullName;
            string output = Path.Combine(project, "Build", "TailArmWorkshop.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.StrictMode
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"Windows build {report.summary.result} ({report.summary.totalErrors} errors).");
            Debug.Log($"Windows player built: {output}");
        }

        private static bool PrepareScene()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return false;

            Scene scene = SceneManager.GetActiveScene();
            if (scene.path != ScenePath)
            {
                if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath))
                {
                    scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                }
                else
                {
                    if (!AssetDatabase.IsValidFolder("Assets/Scenes"))
                        AssetDatabase.CreateFolder("Assets", "Scenes");
                    scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                    new GameObject("Workshop").AddComponent<TailArmGame>();
                    if (!EditorSceneManager.SaveScene(scene, ScenePath))
                        throw new IOException($"Could not save {ScenePath}.");
                }
            }

            int controllers = scene.GetRootGameObjects()
                .Sum(root => root.GetComponentsInChildren<TailArmGame>(true).Length);
            if (controllers != 1)
                throw new InvalidOperationException($"{ScenePath} must contain one TailArmGame. Found {controllers}.");

            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            PlayerSettings.productName = "Tail Arm Workshop";
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            var settings = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]);
            var inputMode = settings.FindProperty("activeInputHandler");
            if (inputMode != null && inputMode.intValue != 0)
            {
                inputMode.intValue = 0; // Built-in Input Manager.
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            // Arena and arm materials are created during play, so the player must retain this shader.
            var graphics = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset")[0]);
            var alwaysIncluded = graphics.FindProperty("m_AlwaysIncludedShaders");
            var standard = Shader.Find("Standard");
            if (alwaysIncluded != null && standard != null &&
                !Enumerable.Range(0, alwaysIncluded.arraySize)
                    .Any(i => alwaysIncluded.GetArrayElementAtIndex(i).objectReferenceValue == standard))
            {
                int index = alwaysIncluded.arraySize;
                alwaysIncluded.InsertArrayElementAtIndex(index);
                alwaysIncluded.GetArrayElementAtIndex(index).objectReferenceValue = standard;
                graphics.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssets();
            return true;
        }

        // Batch entry point: omit -quit so Play Mode can run before this check exits the editor.
        private const string SmokeFlag = "TailArmWorkshop.SmokeTest";
        private const string SmokeDeadline = SmokeFlag + ".deadline";
        private static int firstFrame = -1;
        private static string playError;

        public static void SmokeTest()
        {
            if (!Application.isBatchMode)
                throw new InvalidOperationException("Use SmokeTest in batch mode.");
            PrepareScene();
            SessionState.SetBool(SmokeFlag, true);
            SessionState.SetFloat(SmokeDeadline, (float)EditorApplication.timeSinceStartup + 90f);
            ResumeSmokeTest();
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        private static void ResumeSmokeTest()
        {
            if (!SessionState.GetBool(SmokeFlag, false)) return;
            EditorApplication.update -= CheckPlayMode;
            EditorApplication.update += CheckPlayMode;
            Application.logMessageReceived -= RecordPlayError;
            Application.logMessageReceived += RecordPlayError;
        }

        private static void RecordPlayError(string message, string trace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                playError = message + "\n" + trace;
        }

        private static void CheckPlayMode()
        {
            string result = playError;
            if (result == null && EditorApplication.timeSinceStartup > SessionState.GetFloat(SmokeDeadline, 0))
                result = "Timed out waiting for the workshop to enter Play Mode.";
            if (result == null)
            {
                if (!EditorApplication.isPlaying) return;
                if (firstFrame < 0) firstFrame = Time.frameCount;
                if (Time.frameCount - firstFrame < 5) return;
                var game = UnityEngine.Object.FindFirstObjectByType<TailArmGame>();
                var camera = UnityEngine.Object.FindFirstObjectByType<Camera>();
                if (!game || !game.isActiveAndEnabled || !camera || !camera.isActiveAndEnabled)
                    result = "The workshop controller or camera did not start.";
            }
            SessionState.EraseBool(SmokeFlag);
            SessionState.EraseFloat(SmokeDeadline);
            EditorApplication.update -= CheckPlayMode;
            Application.logMessageReceived -= RecordPlayError;
            if (result == null) Debug.Log("Workshop Play Mode startup passed.");
            else Debug.LogError(result);
            EditorApplication.Exit(result == null ? 0 : 1);
        }
    }
}
