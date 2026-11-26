using System;
using System.Globalization;
using UnityEngine;

namespace O5Dev
{
    public sealed class DevHost : MonoBehaviour
    {
        private float quitAfter = -1f;
        private float elapsed;
        private float fpsElapsed;
        private int frames;
        private int fps;
        private bool showHud = true;
        private int windowedWidth = 1280;
        private int windowedHeight = 720;

        private void Awake()
        {
            Application.runInBackground = true;
            Application.targetFrameRate = 120;

            foreach (string arg in Environment.GetCommandLineArgs())
            {
                const string prefix = "--o5dev-quit-after=";
                if (arg.StartsWith(prefix, StringComparison.Ordinal) &&
                    float.TryParse(arg.Substring(prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds))
                    quitAfter = seconds;
            }
        }

        private void Start()
        {
#if ENABLE_IL2CPP
            const string backend = "IL2CPP";
#else
            const string backend = "Mono";
#endif
            bool hasTmp = TMPro.TMP_Settings.defaultFontAsset != null;
            (int, int) tupleCheck = (1, 2);
            Debug.Log($"O5DEV_READY backend={backend} unity={Application.unityVersion} version={Application.version} tmp={hasTmp} tuple={tupleCheck.Item1 + tupleCheck.Item2}");
        }

        private void Update()
        {
            elapsed += Time.unscaledDeltaTime;
            fpsElapsed += Time.unscaledDeltaTime;
            frames++;

            if (fpsElapsed >= 1f)
            {
                fps = Mathf.RoundToInt(frames / fpsElapsed);
                frames = 0;
                fpsElapsed = 0f;
            }

            if (Input.GetKeyDown(KeyCode.F12))
                showHud = !showHud;

            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (alt && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                ToggleFullscreen();

            if (quitAfter >= 0f && elapsed >= quitAfter)
                Application.Quit();
        }

        private void ToggleFullscreen()
        {
            if (Screen.fullScreen)
            {
                Screen.SetResolution(windowedWidth, windowedHeight, FullScreenMode.Windowed);
                return;
            }

            if (Screen.width > 0 && Screen.height > 0)
            {
                windowedWidth = Screen.width;
                windowedHeight = Screen.height;
            }

            DisplayInfo display = Screen.mainWindowDisplayInfo;
            int width = display.width > 0 ? display.width : Screen.currentResolution.width;
            int height = display.height > 0 ? display.height : Screen.currentResolution.height;
            Screen.SetResolution(width, height, FullScreenMode.FullScreenWindow);
        }

        private void OnGUI()
        {
            if (!showHud)
                return;

#if ENABLE_IL2CPP
            const string backend = "IL2CPP";
#else
            const string backend = "Mono";
#endif
            GUI.Box(new Rect(12f, 12f, 420f, 96f), GUIContent.none);
            GUI.Label(new Rect(26f, 20f, 400f, 26f), $"O5Dev  {backend}  |  Unity {Application.unityVersion}");
            GUI.Label(new Rect(26f, 50f, 400f, 22f), $"FPS {fps}  |  Mouse {Input.mousePosition}");
            GUI.Label(new Rect(26f, 76f, 400f, 22f), "F12: hide this HUD");
        }
    }
}
