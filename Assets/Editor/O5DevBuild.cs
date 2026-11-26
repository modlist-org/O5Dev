using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace O5Dev.Editor
{
    public static class O5DevBuild
    {
        private const string ScenePath = "Assets/Scenes/SampleScene.unity";

        [MenuItem("O5Dev/Build/Mono")]
        public static void BuildMono() => Build("Mono", ScriptingImplementation.Mono2x);

        [MenuItem("O5Dev/Build/IL2CPP")]
        public static void BuildIL2CPP() => Build("IL2CPP", ScriptingImplementation.IL2CPP);

        private static void Build(string backendName, ScriptingImplementation backend)
        {
            EnsureTextMeshPro();
            EnsureTmpShadersIncluded();
            EnsureScene();

            NamedBuildTarget target = NamedBuildTarget.Standalone;
            PlayerSettings.companyName = "modlist.org";
            PlayerSettings.productName = "O5Dev";
            PlayerSettings.bundleVersion = "1.0.0";
            PlayerSettings.SetScriptingBackend(target, backend);
            PlayerSettings.SetApiCompatibilityLevel(target, ApiCompatibilityLevel.NET_Unity_4_8);
            PlayerSettings.SetManagedStrippingLevel(target, ManagedStrippingLevel.Disabled);
            PlayerSettings.stripEngineCode = false;
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.SplashScreen.showUnityLogo = false;
            PlayerSettings.SplashScreen.logos = Array.Empty<PlayerSettings.SplashScreenLogo>();
            if (backend == ScriptingImplementation.IL2CPP)
                PlayerSettings.SetIl2CppCompilerConfiguration(target, Il2CppCompilerConfiguration.Debug);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneLinux64, new[] { GraphicsDeviceType.OpenGLCore });
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.allowFullscreenSwitch = false;

            string output = GetOutputPath(backendName);
            Directory.CreateDirectory(Path.GetDirectoryName(output));

            BuildOptions buildOptions = backend == ScriptingImplementation.IL2CPP
                ? BuildOptions.Development
                : BuildOptions.None;

            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = output,
                target = BuildTarget.StandaloneLinux64,
                targetGroup = BuildTargetGroup.Standalone,
                options = buildOptions
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"O5Dev {backendName} build failed: {report.summary.result}");

            Debug.Log($"O5DEV_BUILD_OK backend={backendName} output={output}");
        }

        private static string GetOutputPath(string backendName)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-buildOutput")
                    return Path.GetFullPath(args[i + 1]);

            return Path.GetFullPath(Path.Combine(Application.dataPath, $"../Builds/{backendName}/O5Dev.x86_64"));
        }

        private static void EnsureTextMeshPro()
        {
            const string settingsPath = "Assets/TextMesh Pro/Resources/TMP Settings.asset";
            if (File.Exists(settingsPath))
                return;

            throw new InvalidOperationException(
                $"Missing '{settingsPath}'. Restore 'Assets/TextMesh Pro' or import 'Window > TextMeshPro > Import TMP Essential Resources' in Unity Editor before building.");
        }

        private static void EnsureTmpShadersIncluded()
        {
            UnityEngine.Object settings = GraphicsSettings.GetGraphicsSettings();
            if (settings == null)
                return;

            var serialized = new SerializedObject(settings);
            SerializedProperty list = serialized.FindProperty("m_AlwaysIncludedShaders");
            if (list == null)
                return;

            (string Name, string AssetPath)[] tmpShaders =
            {
                ("TextMeshPro/Mobile/Distance Field", "Assets/TextMesh Pro/Shaders/TMP_SDF-Mobile.shader"),
                ("TextMeshPro/Distance Field", "Assets/TextMesh Pro/Shaders/TMP_SDF.shader"),
                ("TextMeshPro/Sprite", "Assets/TextMesh Pro/Shaders/TMP_Sprite.shader"),
                ("TextMeshPro/Mobile/Bitmap", "Assets/TextMesh Pro/Shaders/TMP_Bitmap-Mobile.shader"),
            };

            bool changed = false;
            foreach ((string shaderName, string assetPath) in tmpShaders)
            {
                Shader shader = Shader.Find(shaderName) ?? AssetDatabase.LoadAssetAtPath<Shader>(assetPath);
                if (shader == null)
                    continue;

                bool exists = false;
                for (int i = 0; i < list.arraySize; i++)
                {
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists)
                    continue;

                int index = list.arraySize;
                list.InsertArrayElementAtIndex(index);
                list.GetArrayElementAtIndex(index).objectReferenceValue = shader;
                changed = true;
            }

            if (changed)
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(settings);
                AssetDatabase.SaveAssets();
            }
        }

        private static void EnsureScene()
        {
            if (File.Exists(ScenePath))
            {
                var existing = EditorSceneManager.OpenScene(ScenePath);
                if (UnityEngine.Object.FindAnyObjectByType<DevHost>() != null)
                {
                    EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
                    return;
                }
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var host = new GameObject("O5Dev", typeof(Camera), typeof(DevHost));
            var camera = host.GetComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.035f, 0.04f, 0.055f, 1f);
            camera.orthographic = true;

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.Refresh();
        }
    }
}
