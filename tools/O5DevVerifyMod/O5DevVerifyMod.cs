// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using O5Kit.Behaviour;
using O5Kit.Control;
using O5Kit.Core;
using O5Kit.Eval;
using O5Kit.Factory;
using O5Kit.Input;
using O5Kit.Resource;
using Overlayer.Compat;
using Overlayer.Core;
using Overlayer.IO.Overlay;
using Overlayer.IO.UnityComponent.Impl;
using Overlayer.Overlay;
using Overlayer.Tag.Core;
using Overlayer.UI;
using Overlayer.UI.Factory;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[assembly: MelonInfo(typeof(O5DevVerifyMod.VerifyRunner), "O5DevVerifyMod", "1.0.0", "modlist.org")]
[assembly: MelonGame("modlist.org", "O5Dev")]

namespace O5DevVerifyMod;

[Flags]
internal enum VerifyFlags
{
    None = 0,
    Alpha = 1,
    Beta = 2,
}

public sealed class VerifyRunner : MelonMod
{
    private readonly List<string> _failures = new();
    private int _passed;
    private bool _active;
    private bool _done;
    private int _stepIndex;
    private int _waitFrames;
    private int _bootWaitFrames;

    private OvCanvas? _tempCanvas;
    private OvObject? _tempText;
    private OvObject? _tempImage;
    private OvObject? _tempGroup;
    private OvObject? _tempCustom;

    private O5Context? _kitCtx;
    private GameObject? _kitRoot;
    private O5WindowManager? _kitWindows;
    private readonly List<O5Object> _kitControls = new();

    private HarmonyLib.Harmony? _inputLockHarmony;
    private GameObject? _inputShieldObj;
    private Func<bool>? _prevShortcutSuspended;
    private static volatile bool _blockUserInput;

    private (string Name, Action Run, int WaitAfter)[] _steps = Array.Empty<(string, Action, int)>();

    private static Assembly OverlayerAsm => typeof(MainCore).Assembly;
    private static Type? TutorialType => OverlayerAsm.GetType("Overlayer.Tutorial.Tutorial");
    private static Type? HudEditorType => OverlayerAsm.GetType("Overlayer.HudEdit.HudEditor");
    private static Type? KeyboardNavType => OverlayerAsm.GetType("Overlayer.UI.UIKeyboardNav");

    private string? _shotsDir;
    private RectTransform? _navDropdownHeader;
    private RectTransform? _navColorToggleArea;
    private double _savedSliderSensitivity;
    private bool _savedShowTooltip;

    public override void OnInitializeMelon()
    {
        _active = string.Equals(Environment.GetEnvironmentVariable("O5DEV_VERIFY"), "1", StringComparison.Ordinal);
        if (!_active)
        {
            return;
        }
        _shotsDir = Environment.GetEnvironmentVariable("O5DEV_VERIFY_SHOTS_DIR");
        if (!string.IsNullOrWhiteSpace(_shotsDir))
        {
            System.IO.Directory.CreateDirectory(_shotsDir);
        }

        InstallInputBlock();

        _steps = new (string, Action, int)[]
        {
            ("EnvAndRegistrations", TestEnvAndRegistrations, 1),
            ("FontsAndGlyphs", TestFontsAndGlyphs, 1),
            ("PanelOpenAndTick", TestPanelOpenAndTick, 4),
            ("PageTransitionsAndMasking", TestPageTransitionsAndMasking, 4),
            ("ResizeAndScrollHelpers", TestResizeAndScrollHelpers, 2),
            ("TutorialOllyStart", TestTutorialStart, 4),
            ("TutorialOllyVerifyAndStop", TestTutorialVerifyAndStop, 2),
            ("CanvasOvObjectsAndComponents", TestCanvasAndAllComponents, 4),
            ("CanvasVerifyAndSerialize", TestCanvasVerifyAndSerialize, 2),
            ("KeyboardNavMenuAndTab", TestKeyboardNavMenuAndTab, 4),
            ("KeyboardNavEnterSettings", TestKeyboardNavEnterSettings, 35),
            ("KeyboardNavSettingsDropdown", TestKeyboardNavSettingsDropdown, 18),
            ("KeyboardNavDropdownRow", TestKeyboardNavDropdownRow, 4),
            ("KeyboardNavDropdownEscAndSlider", TestKeyboardNavDropdownEscAndSlider, 6),
            ("KeyboardNavToggle", TestKeyboardNavToggle, 4),
            ("KeyboardNavInput", TestKeyboardNavInput, 4),
            ("KeyboardNavColorPickerOpen", TestKeyboardNavColorPickerOpen, 22),
            ("KeyboardNavColorPickerShot", TestKeyboardNavColorPickerShot, 4),
            ("KeyboardNavColorPickerEsc", TestKeyboardNavColorPickerEsc, 22),
            ("KeyboardNavOverlayerGo", TestKeyboardNavOverlayerGo, 35),
            ("KeyboardNavOverlayerTile", TestKeyboardNavOverlayerTile, 4),
            ("KeyboardNavEscClear", TestKeyboardNavEscClear, 4),
            ("HudEditorOpenAndExercise", TestHudEditorOpen, 4),
            ("HudEditorVerifyAndClose", TestHudEditorVerifyAndClose, 2),
            ("StandaloneO5KitBuild", TestStandaloneO5KitBuild, 4),
            ("StandaloneO5KitInteractAndDispose", TestStandaloneO5KitInteractAndDispose, 2),
            ("SetupIntroBlocksUntilFinish", TestSetupIntroBlocksUntilFinish, 2),
            ("CleanupAndClosePanel", TestCleanupAndClose, 2),
        };
        LoggerInstance.Msg($"O5DEV_VERIFY_START backend={(MelonUtils.IsGameIl2Cpp() ? "IL2CPP" : "Mono")} steps={_steps.Length}");
    }

    public override void OnUpdate()
    {
        if (!_active || _done)
        {
            return;
        }

        EnforceInputBlockFrame();

        if (UICore.Panel == null || O5KitAdapters.Ctx == null || (TagManager.Count == 0 && _bootWaitFrames < 120))
        {
            _bootWaitFrames++;
            if (_bootWaitFrames > 600)
            {
                Fail("Bootstrap", "Timed out waiting for Overlayer UICore.Panel / O5KitAdapters.Ctx");
                Finish();
            }
            return;
        }

        if (_waitFrames > 0)
        {
            _waitFrames--;
            return;
        }

        if (_stepIndex >= _steps.Length)
        {
            Finish();
            return;
        }

        var (name, run, waitAfter) = _steps[_stepIndex++];
        LoggerInstance.Msg($"[VERIFY] Running: {name}");
        int failuresBefore = _failures.Count;
        try
        {
            run();
            if (_failures.Count == failuresBefore)
            {
                _passed++;
                LoggerInstance.Msg($"[VERIFY] PASS: {name}");
            }
        }
        catch (Exception ex)
        {
            Fail(name, $"Unhandled {ex}");
        }
        _waitFrames = waitAfter;
    }

    private void Check(string step, bool condition, string message)
    {
        if (!condition)
        {
            Fail(step, message);
        }
    }

    private void Fail(string step, string message)
    {
        string line = $"{step}: {message}";
        _failures.Add(line);
        LoggerInstance.Error($"[VERIFY] FAIL: {line}");
    }

    private void Finish()
    {
        _done = true;
        TryCleanup();
        string backend = MelonUtils.IsGameIl2Cpp() ? "IL2CPP" : "Mono";
        LoggerInstance.Msg($"O5DEV_VERIFY_SUMMARY backend={backend} passed={_passed} failed={_failures.Count} total={_steps.Length}");
        if (_failures.Count == 0)
        {
            LoggerInstance.Msg($"O5DEV_VERIFY_PASS backend={backend}");
        }
        else
        {
            LoggerInstance.Error($"O5DEV_VERIFY_FAIL backend={backend} count={_failures.Count}");
        }
        Application.Quit();
    }

    private void TryCleanup()
    {
        try
        {
            if (GetStaticBool(TutorialType, "IsRunning"))
            {
                InvokeStatic(TutorialType, "Stop");
            }
        }
        catch { }
        try
        {
            if (GetStaticBool(HudEditorType, "IsOpen"))
            {
                InvokeStatic(HudEditorType, "Close");
            }
        }
        catch { }
        try
        {
            if (_tempCanvas != null)
            {
                OverlayCore.DeleteOvCanvas(_tempCanvas);
                _tempCanvas = null;
            }
        }
        catch { }
        try
        {
            foreach (var c in _kitControls) c.Dispose();
            _kitControls.Clear();
            _kitWindows?.Dispose();
            _kitWindows = null;
            _kitCtx?.Dispose();
            _kitCtx = null;
            if (_kitRoot != null) { UnityEngine.Object.Destroy(_kitRoot); _kitRoot = null; }
        }
        catch { }
        try
        {
            UninstallInputBlock();
        }
        catch { }
    }

    // ---- User input lock during GUI verification (OS window close X / Alt+F4 stay unaffected) ----
    private void InstallInputBlock()
    {
        _blockUserInput = true;
        _prevShortcutSuspended = O5ShortcutManager.IsSuspended;
        O5ShortcutManager.IsSuspended = static () => _blockUserInput;
        _inputLockHarmony = new HarmonyLib.Harmony("org.modlist.o5dev.verify.inputlock");

        var returnFalse = new HarmonyMethod(typeof(VerifyRunner).GetMethod(nameof(PrefixReturnFalse), BindingFlags.Static | BindingFlags.NonPublic));
        var returnFalseBool = new HarmonyMethod(typeof(VerifyRunner).GetMethod(nameof(PrefixReturnFalseBool), BindingFlags.Static | BindingFlags.NonPublic));
        var returnZeroFloat = new HarmonyMethod(typeof(VerifyRunner).GetMethod(nameof(PrefixReturnZeroFloat), BindingFlags.Static | BindingFlags.NonPublic));
        var returnZeroInt = new HarmonyMethod(typeof(VerifyRunner).GetMethod(nameof(PrefixReturnZeroInt), BindingFlags.Static | BindingFlags.NonPublic));
        var returnZeroV2 = new HarmonyMethod(typeof(VerifyRunner).GetMethod(nameof(PrefixReturnZeroV2), BindingFlags.Static | BindingFlags.NonPublic));
        var returnEmptyStr = new HarmonyMethod(typeof(VerifyRunner).GetMethod(nameof(PrefixReturnEmptyString), BindingFlags.Static | BindingFlags.NonPublic));

        void PatchAll(Type? target, string methodName, HarmonyMethod prefix)
        {
            if (target == null) return;
            foreach (var m in target.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (m.Name != methodName || m.IsAbstract) continue;
                try { _inputLockHarmony.Patch(m, prefix: prefix); } catch { }
            }
        }

        // Block O5Input polling
        PatchAll(typeof(O5Input), nameof(O5Input.GetKey), returnFalseBool);
        PatchAll(typeof(O5Input), nameof(O5Input.GetKeyDown), returnFalseBool);
        PatchAll(typeof(O5Input), nameof(O5Input.GetKeyUp), returnFalseBool);
        PatchAll(typeof(O5Input), nameof(O5Input.GetMouseButton), returnFalseBool);
        PatchAll(typeof(O5Input), nameof(O5Input.GetMouseButtonDown), returnFalseBool);
        PatchAll(typeof(O5Input), nameof(O5Input.GetMouseButtonUp), returnFalseBool);
        PatchAll(typeof(O5Input), "get_" + nameof(O5Input.AnyKey), returnFalseBool);
        PatchAll(typeof(O5Input), "get_" + nameof(O5Input.AnyKeyDown), returnFalseBool);
        PatchAll(typeof(O5Input), "get_" + nameof(O5Input.AnyKeyboardKeyDown), returnFalseBool);
        PatchAll(typeof(O5Input), nameof(O5Input.GetDownKeyCount), returnZeroInt);
        PatchAll(typeof(O5Input), "get_" + nameof(O5Input.MouseDelta), returnZeroV2);
        PatchAll(typeof(O5Input), "get_" + nameof(O5Input.MouseScrollDelta), returnZeroV2);
        PatchAll(typeof(O5Input), "get_" + nameof(O5Input.CompositionString), returnEmptyStr);

        // Block legacy UnityEngine.Input polling (covers DevHost F12/Alt+Enter, HudEditor, Tutorial, etc.)
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetKey), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetKeyDown), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetKeyUp), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetMouseButton), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetMouseButtonDown), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetMouseButtonUp), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetAxis), returnZeroFloat);
        PatchAll(typeof(UnityEngine.Input), nameof(UnityEngine.Input.GetAxisRaw), returnZeroFloat);
        PatchAll(typeof(UnityEngine.Input), "get_" + nameof(UnityEngine.Input.anyKey), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), "get_" + nameof(UnityEngine.Input.anyKeyDown), returnFalseBool);
        PatchAll(typeof(UnityEngine.Input), "get_" + nameof(UnityEngine.Input.mouseScrollDelta), returnZeroV2);
        PatchAll(typeof(UnityEngine.Input), "get_" + nameof(UnityEngine.Input.inputString), returnEmptyStr);

        // Block HudEditor interactive keyboard/mouse handlers
        PatchAll(HudEditorType, "HandleKeys", returnFalse);
        PatchAll(HudEditorType, "HandleMouse", returnFalse);
    }

    private void EnforceInputBlockFrame()
    {
        if (O5ShortcutManager.IsSuspended == null || !O5ShortcutManager.IsSuspended())
        {
            _prevShortcutSuspended = O5ShortcutManager.IsSuspended;
            O5ShortcutManager.IsSuspended = static () => _blockUserInput;
        }

        if (_inputShieldObj == null)
        {
            _inputShieldObj = new GameObject("O5DevVerifyInputShield");
            UnityEngine.Object.DontDestroyOnLoad(_inputShieldObj);
            var c = _inputShieldObj.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = short.MaxValue;
            _inputShieldObj.AddComponent<GraphicRaycaster>();
            var imgObj = new GameObject("Shield");
            imgObj.transform.SetParent(_inputShieldObj.transform, false);
            var rt = imgObj.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            var img = imgObj.AddComponent<Image>();
            img.color = new Color(0f, 0f, 0f, 0f);
            img.raycastTarget = true;
        }

        var es = EventSystem.current;
        if (es != null)
        {
            es.sendNavigationEvents = false;
            var modules = es.GetComponents<BaseInputModule>();
            if (modules != null)
            {
                for (int i = 0; i < modules.Length; i++)
                {
                    if (modules[i] != null && modules[i].enabled)
                    {
                        modules[i].enabled = false;
                    }
                }
            }
        }
    }

    private void UninstallInputBlock()
    {
        _blockUserInput = false;
        O5ShortcutManager.IsSuspended = _prevShortcutSuspended;
        _prevShortcutSuspended = null;
        _inputLockHarmony?.UnpatchSelf();
        _inputLockHarmony = null;
        if (_inputShieldObj != null)
        {
            UnityEngine.Object.Destroy(_inputShieldObj);
            _inputShieldObj = null;
        }
    }

    private static bool PrefixReturnFalse() => !_blockUserInput;
    private static bool PrefixReturnFalseBool(ref bool __result) { if (!_blockUserInput) return true; __result = false; return false; }
    private static bool PrefixReturnZeroFloat(ref float __result) { if (!_blockUserInput) return true; __result = 0f; return false; }
    private static bool PrefixReturnZeroInt(ref int __result) { if (!_blockUserInput) return true; __result = 0; return false; }
    private static bool PrefixReturnZeroV2(ref Vector2 __result) { if (!_blockUserInput) return true; __result = Vector2.zero; return false; }
    private static bool PrefixReturnEmptyString(ref string __result) { if (!_blockUserInput) return true; __result = string.Empty; return false; }

    private static bool GetStaticBool(Type? type, string propName)
    {
        if (type == null) return false;
        PropertyInfo? p = type.GetProperty(propName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        return p != null && (bool)(p.GetValue(null) ?? false);
    }

    private static object? InvokeStatic(Type? type, string name, params object[] args)
    {
        if (type == null) return null;
        foreach (MethodInfo m in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (m.Name != name) continue;
            ParameterInfo[] ps = m.GetParameters();
            if (ps.Length == args.Length)
            {
                return m.Invoke(null, args);
            }
        }
        return null;
    }

    // ---- 1. Host & IL2CPP registrations ----
    private void TestEnvAndRegistrations()
    {
        const string s = "EnvAndRegistrations";
        Check(s, TMPro.TMP_Settings.defaultFontAsset != null, "TMP_Settings.defaultFontAsset is null");
        Check(s, O5KitAdapters.Ctx != null, "O5KitAdapters.Ctx is null");
        Check(s, UICore.Canvas != null && UICore.Panel != null, "UICore Canvas/Panel missing");
        Check(s, O5ShortcutManager.IsSuspended?.Invoke() == true, "O5ShortcutManager.IsSuspended must return true during verify");
        Check(s, _inputShieldObj != null && _inputShieldObj.activeInHierarchy, "Input shield overlay not active during verify");
        Check(s, TutorialType != null, "Could not reflect Overlayer.Tutorial.Tutorial");
        Check(s, HudEditorType != null, "Could not reflect Overlayer.HudEdit.HudEditor");
#if IL2CPP
        Check(s, MelonUtils.IsGameIl2Cpp(), "IL2CPP build must report IsGameIl2Cpp()==true");
        CheckRegistered<EmptyGraphic>(s);
        CheckRegistered<DragHandler>(s);
        CheckRegistered<NonRaycastButton>(s);
        CheckRegistered<OventHandler>(s);
        CheckRegistered<ResizeHandle>(s);
        CheckRegistered<ResizeFrameFollower>(s);
        CheckRegistered<UIScrollController>(s);
        CheckRegistered<OvRainComponent>(s);
        CheckRegistered<OvRainGraphic>(s);
        CheckRegistered<MovingManComponent>(s);
        CheckRegistered<ColorRangeComponent>(s);
#else
        Check(s, !MelonUtils.IsGameIl2Cpp(), "Mono build must report IsGameIl2Cpp()==false");
#endif
    }

#if IL2CPP
    private void CheckRegistered<T>(string step) where T : Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase
    {
        Check(step, Il2CppInterop.Runtime.Il2CppClassPointerStore<T>.NativeClassPtr != IntPtr.Zero,
            $"NativeClassPtr is Zero for {typeof(T).FullName}");
    }
#endif

    // ---- 2. Fonts & Glyphs ----
    private void TestFontsAndGlyphs()
    {
        const string s = "FontsAndGlyphs";
        var fonts = O5KitAdapters.Ctx.Fonts;
        Check(s, fonts.Regular != null, "Fonts.Regular is null");
        Check(s, fonts.Medium != null, "Fonts.Medium is null");
        Check(s, fonts.Monospace != null, "Fonts.Monospace is null");
        Check(s, fonts.Icons != null, "Fonts.Icons (O5KitIcons) is null");
        Check(s, MainCore.Icons?.O5KitFont != null, "MainCore.Icons.O5KitFont is null");
        Check(s, MainCore.Icons?.OverlayerFont != null, "MainCore.Icons.OverlayerFont is null");

        if (fonts.Regular != null)
        {
            string regName = fonts.Regular.name ?? "";
            Check(s, regName.IndexOf("LiberationSans", StringComparison.OrdinalIgnoreCase) < 0,
                $"Fonts.Regular fell back to game font '{regName}' instead of SUIT");
            Check(s, fonts.Regular.HasCharacter('A', true, true), "Fonts.Regular missing 'A'");
            Check(s, fonts.Regular.HasCharacter('한', true, true), "Fonts.Regular missing Korean '한'");
            Check(s, fonts.Regular.HasCharacter('오', true, true), "Fonts.Regular missing Korean '오'");
        }
        if (fonts.Monospace != null)
        {
            Check(s, fonts.Monospace.HasCharacter('{', true, true), "Fonts.Monospace missing '{'");
        }
        if (MainCore.Icons?.O5KitFont != null)
        {
            Check(s, MainCore.Icons.O5KitFont.HasCharacter(O5Icons.Triangle, false, true),
                "O5KitFont missing O5Icons.Triangle glyph");
        }

        using var standalone = new DefaultFontProvider();
        Check(s, standalone.Regular != null, "DefaultFontProvider.Regular is null");
        Check(s, standalone.Medium != null, "DefaultFontProvider.Medium is null");
        Check(s, standalone.Monospace != null, "DefaultFontProvider.Monospace is null");
        Check(s, standalone.Icons != null, "DefaultFontProvider.Icons is null");
    }

    // ---- 3. Panel open + real frame tick + O5ColorSpace ----
    private void TestPanelOpenAndTick()
    {
        const string s = "PanelOpenAndTick";
        UICore.Open(noAnimate: true);
        Check(s, UICore.CanvasObj.activeInHierarchy, "UICore.CanvasObj not active after Open");
        Check(s, UICore.Panel.gameObject.activeInHierarchy, "UICore.Panel not active after Open");
        Canvas.ForceUpdateCanvases();
        if (O5ColorSpace.HasGammaVertexColors)
        {
            var prop = typeof(Canvas).GetProperty("vertexColorAlwaysGammaSpace");
            if (prop != null)
            {
                bool gamma = (bool)(prop.GetValue(UICore.Canvas) ?? false);
                Check(s, gamma, "UICore.Canvas.vertexColorAlwaysGammaSpace is false");
            }
        }
    }

    // ---- 4. Page transitions & DiagonalTileGraphic masking ----
    private void TestPageTransitionsAndMasking()
    {
        const string s = "PageTransitionsAndMasking";
        UICore.OpenMenu();
        OriginalMenuState[] order =
        {
            OriginalMenuState.Overlayer,
            OriginalMenuState.Settings,
            OriginalMenuState.Resources,
            OriginalMenuState.Easing,
            OriginalMenuState.JS,
            OriginalMenuState.Docs,
            OriginalMenuState.Tutorial,
            OriginalMenuState.Credits,
            OriginalMenuState.Practice,
            OriginalMenuState.Overlayer,
        };
        foreach (var state in order)
        {
            MenuFactory.GoTo((int)state);
            Canvas.ForceUpdateCanvases();
        }

        // Every menu tab item must be treated as a specialized click target by UISound
        // so mouse-down doesn't play Click on top of MenuFactory's PointerClick PlayConfirm().
        var uiSoundType = OverlayerAsm.GetType("Overlayer.UI.UISound");
        var isSpec = uiSoundType?.GetMethod("IsSpecializedClickTarget", BindingFlags.Static | BindingFlags.NonPublic);
        if (isSpec != null && UICore.MenuContent != null)
        {
            var triggers = UICore.MenuContent.GetComponentsInChildren<EventTrigger>(true);
            Check(s, triggers.Length >= 5, $"Expected >=5 menu tab EventTriggers, found {triggers.Length}");
            foreach (var tr in triggers)
            {
                bool specialized = (bool)(isSpec.Invoke(null, new object[] { tr.gameObject }) ?? false);
                Check(s, specialized, $"Menu tab '{tr.gameObject.name}' not recognized by UISound.IsSpecializedClickTarget (causes double click sound)");
            }
        }

        RectTransform ovPage = UICore.Pages[(int)OriginalMenuState.Overlayer];
        var graphics = ovPage.GetComponentsInChildren<MaskableGraphic>(true);
        int diagCount = 0;
        foreach (var g in graphics)
        {
            string typeName = g.GetType().Name;
#if IL2CPP
            typeName = g.GetIl2CppType().Name;
#endif
            if (typeName == "DiagonalTileGraphic")
            {
                diagCount++;
                Check(s, g.maskable, $"DiagonalTileGraphic '{g.name}' has maskable==false");
#if IL2CPP
                Check(s, g.m_Corners != null && g.m_Corners.Length == 4,
                    $"DiagonalTileGraphic '{g.name}' has null/bad m_Corners");
                Check(s, g.m_OnCullStateChanged != null && g.m_OnCullStateChanged.m_Calls != null && g.m_OnCullStateChanged.m_PersistentCalls != null,
                    $"DiagonalTileGraphic '{g.name}' has null/hollow m_OnCullStateChanged (would NRE on RectMask2D cull)");
                g.m_OnCullStateChanged?.Invoke(false);
#endif
            }
        }
        Check(s, diagCount > 0, "Expected at least 1 DiagonalTileGraphic on PageOverlayer");

        // Exercise UICodeInputField lifecycle (OnEnable/LateUpdate/OnDisable) to catch IL2CPP base.* recursion.
        RectTransform jsPage = UICore.Pages[(int)OriginalMenuState.JS];
        if (jsPage != null)
        {
            var codeFields = jsPage.GetComponentsInChildren<Overlayer.UI.Objects.Impl.UICodeInputField>(true);
            foreach (var cf in codeFields)
            {
                bool wasActive = cf.gameObject.activeSelf;
                cf.gameObject.SetActive(true);
                cf.gameObject.SetActive(false);
                cf.gameObject.SetActive(wasActive);
            }
        }
    }

    // ---- 5. ResizeFrameFollower & UIScrollController / GetWorldCornersSafe ----
    private void TestResizeAndScrollHelpers()
    {
        const string s = "ResizeAndScrollHelpers";
        var corners = new Vector3[4];
        UnityUtils.GetWorldCornersSafe(UICore.Panel, corners);
        float w = Math.Abs(corners[2].x - corners[0].x);
        float h = Math.Abs(corners[2].y - corners[0].y);
        Check(s, w > 50f && h > 50f, $"GetWorldCornersSafe(UICore.Panel) returned degenerate rect ({w}x{h})");

        var followers = UICore.CanvasObj.GetComponentsInChildren<ResizeFrameFollower>(true);
        Check(s, followers.Length > 0, "No ResizeFrameFollower found under UICore.CanvasObj");
        foreach (var f in followers)
        {
            f.Sync();
            var rt = f.transform.AsRectTransform();
            Check(s, rt != null, "ResizeFrameFollower.transform.AsRectTransform() returned null");
            if (rt != null && f.Panel != null)
            {
                Check(s, Vector2.Distance(rt.sizeDelta, f.Panel.sizeDelta) < 1f,
                    $"ResizeFrameFollower sizeDelta {rt.sizeDelta} != Panel {f.Panel.sizeDelta}");
            }
        }

        var scrollers = UICore.Panel.GetComponentsInChildren<UIScrollController>(true);
        Check(s, scrollers.Length > 0, "No UIScrollController found under UICore.Panel");
        foreach (var sc in scrollers)
        {
            Check(s, sc.transform.AsRectTransform() != null, $"UIScrollController '{sc.name}' AsRectTransform() null");
        }
    }

    // ---- 6 & 7. Tutorial (Olly) highlight & placement ----
    private void TestTutorialStart()
    {
        const string s = "TutorialOllyStart";
        PropertyInfo? chaptersProp = TutorialType?.GetProperty("Chapters", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        FieldInfo? chaptersField = TutorialType?.GetField("Chapters", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        var chapters = (chaptersProp?.GetValue(null) ?? chaptersField?.GetValue(null)) as IList;
        Check(s, chapters != null && chapters.Count >= 2, "Tutorial.Chapters missing");
        if (chapters == null || chapters.Count < 2) return;

        InvokeStatic(TutorialType, "Start", chapters[1]!, 0, false);
        Check(s, GetStaticBool(TutorialType, "IsRunning"), "Tutorial.IsRunning is false after Start");
        Canvas.ForceUpdateCanvases();
    }

    private void TestTutorialVerifyAndStop()
    {
        const string s = "TutorialOllyVerifyAndStop";
        Check(s, GetStaticBool(TutorialType, "IsRunning"), "Tutorial stopped unexpectedly");
        FieldInfo? frameField = TutorialType?.GetField("frame", BindingFlags.Static | BindingFlags.NonPublic);
        FieldInfo? bubbleField = TutorialType?.GetField("bubble", BindingFlags.Static | BindingFlags.NonPublic);
        var frame = frameField?.GetValue(null) as RectTransform;
        var bubble = bubbleField?.GetValue(null) as RectTransform;
        Check(s, frame != null, "Tutorial highlight frame is null");
        Check(s, bubble != null, "Tutorial Olly bubble is null");
        if (frame != null && frame.gameObject.activeInHierarchy)
        {
            Check(s, frame.sizeDelta.x > 10f && frame.sizeDelta.y > 10f,
                $"Tutorial highlight frame has degenerate sizeDelta={frame.sizeDelta} (GetWorldCorners bug?)");
        }
        if (bubble != null)
        {
            var c = new Vector3[4];
            UnityUtils.GetWorldCornersSafe(bubble, c);
            Check(s, Math.Abs(c[2].x - c[0].x) > 50f, "Tutorial bubble has zero width");
        }
        InvokeStatic(TutorialType, "Stop");
        Check(s, !GetStaticBool(TutorialType, "IsRunning"), "Tutorial still running after Stop()");
    }

    // ---- 8 & 9. OvCanvas, OvObject, all 2D/3D/Custom components ----
    private void TestCanvasAndAllComponents()
    {
        const string s = "CanvasOvObjectsAndComponents";
        _tempCanvas = OverlayCore.CreateOvCanvas();
        Check(s, _tempCanvas != null, "OverlayCore.CreateOvCanvas() returned null");
        if (_tempCanvas == null) return;
        _tempCanvas.Config.Name.Value = "__O5DevVerifyCanvas__";

        _tempText = _tempCanvas.CreateOvObject();
        _tempText.Config.Name.Value = "VerifyText";
        _tempText.Config.TextConfig = new TextMeshProUGUISettings();
        _tempText.Config.TextEngineConfig = OvTextSettings.FromLegacy("FPS {Fps} 한글");
        _tempText.Config.OutlineConfig = new OutlineSettings();
        _tempText.Config.ShadowConfig = new ShadowSettings();
        _tempText.Config.ColorRangeConfig = new ColorRangeSettings();
        _tempText.Config.MovingManConfig = new MovingManSettings();
        _tempText.Config.ContentSizeFitterConfig = new ContentSizeFitterSettings();
        _tempText.ApplyComponent();
        _tempText.ApplyConfig();

        _tempImage = _tempCanvas.CreateOvObject();
        _tempImage.Config.Name.Value = "VerifyImage";
        _tempImage.Config.ImageConfig = new ImageSettings();
        _tempImage.Config.MaskConfig = new MaskSettings();
        _tempImage.Config.HasRectMask2D.Value = true;
        _tempImage.Config.CanvasGroupConfig = new CanvasGroupSettings();
        _tempImage.ApplyComponent();
        _tempImage.ApplyConfig();

        _tempGroup = _tempCanvas.CreateOvObject();
        _tempGroup.Config.Name.Value = "VerifyGroup";
        _tempGroup.Config.VerticalLayoutGroupConfig = new VerticalLayoutGroupSettings();
        var child = _tempGroup.CreateOvObject();
        child.Config.Name.Value = "VerifyChild";
        child.Config.TextConfig = new TextMeshProUGUISettings();
        child.Config.TextEngineConfig = OvTextSettings.FromLegacy("Child");
        _tempGroup.ApplyComponent();
        _tempGroup.ApplyConfig();
        child.ApplyComponent();
        child.ApplyConfig();

        _tempCustom = _tempCanvas.CreateOvObject();
        _tempCustom.Config.Name.Value = "VerifyCustomAnd3D";
        _tempCustom.Config.GraphConfig = new GraphSettings();
        _tempCustom.Config.RainConfig = new RainSettings();
        _tempCustom.Config.SphereColliderConfig = new SphereColliderSettings();
        _tempCustom.Config.BoxColliderConfig = new BoxColliderSettings();
        _tempCustom.Config.CapsuleColliderConfig = new CapsuleColliderSettings();
        _tempCustom.Config.MeshFilterConfig = new MeshFilterSettings();
        _tempCustom.Config.MeshRendererConfig = new MeshRendererSettings();
        _tempCustom.Config.RigidbodyConfig = new RigidbodySettings();
        _tempCustom.Config.LightConfig = new LightSettings();
        _tempCustom.ApplyComponent();
        _tempCustom.ApplyConfig();
    }

    private void TestCanvasVerifyAndSerialize()
    {
        const string s = "CanvasVerifyAndSerialize";
        Check(s, _tempCanvas != null && _tempText != null && _tempCustom != null, "Temp canvas/objects missing");
        if (_tempCanvas == null || _tempText == null || _tempCustom == null) return;

        var tmp = _tempText.GameObject.GetComponent<TMPro.TextMeshProUGUI>();
        Check(s, tmp != null, "VerifyText missing TextMeshProUGUI");
        if (tmp != null)
        {
            Check(s, tmp.font != null, "VerifyText TMP font is null");
        }

        var rainGraphic = _tempCustom.GameObject.GetComponentInChildren<OvRainGraphic>(true);
        Check(s, rainGraphic != null, "VerifyCustom missing OvRainGraphic");
        if (rainGraphic != null)
        {
            Check(s, rainGraphic.maskable, "OvRainGraphic.maskable is false");
#if IL2CPP
            Check(s, rainGraphic.m_OnCullStateChanged != null, "OvRainGraphic.m_OnCullStateChanged is null");
#endif
        }

#if !IL2CPP
        var graph = _tempCustom.GameObject.GetComponent<OvGraphComponent>();
        Check(s, graph != null, "VerifyCustom missing OvGraphComponent");
        if (graph != null)
        {
            Check(s, graph.maskable, "OvGraphComponent.maskable is false");
        }
#endif

        var canvasToken = _tempCanvas.Config.Serialize();
        var textToken = _tempText.Config.Serialize();
        Check(s, canvasToken != null && canvasToken.ToString().Contains("__O5DevVerifyCanvas__"), "OvCanvas Config.Serialize() missing canvas name");
        Check(s, textToken != null && textToken.ToString().Contains("VerifyText"), "OvObject Config.Serialize() missing VerifyText");

        // Exercise OvCanvasSettingPage + btn_hier_add_text + Add Component -> Text!
        var pageOverlayerType = OverlayerAsm.GetType("Overlayer.UI.Factory.Page.PageOverlayer");
        var settingPage = pageOverlayerType?.GetField("settingPage", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        if (settingPage != null)
        {
            var spType = settingPage.GetType();
            spType.GetMethod("Open", new[] { typeof(OvCanvas), typeof(bool) })?.Invoke(settingPage, new object[] { _tempCanvas, true });
            Canvas.ForceUpdateCanvases();

            // Path 1: click btn_hier_add_text (exact user flow in OvCanvasSettingPage)
            if (spType.GetField("permanentUiObjects", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(settingPage) is IEnumerable permObjs)
            {
                foreach (var o in permObjs)
                {
                    if (o is O5Button btn && btn.Id == "btn_hier_add_text")
                    {
                        LoggerInstance.Msg("[VERIFY] Clicking btn_hier_add_text...");
                        btn.Click();
                        Canvas.ForceUpdateCanvases();
                        break;
                    }
                }
            }

            // Path 2: create empty object and select "Text" in Add Component dropdown
            if (spType.GetMethod("CreateChildObject", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(settingPage, null) is OvObject emptyObj)
            {
                spType.GetMethod("SelectObject", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(settingPage, new object[] { emptyObj });
                Canvas.ForceUpdateCanvases();
                if (spType.GetField("inspectorBuilder", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(settingPage) is object builder)
                {
                    var ctrls = builder.GetType().GetField("controls", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(builder) as IEnumerable;
                    if (ctrls != null)
                    {
                        foreach (var c in ctrls)
                        {
                            if (c is O5Dropdown<string> dd && dd.Id == "add_component")
                            {
                                LoggerInstance.Msg("[VERIFY] Selecting 'Text' in add_component dropdown...");
                                dd.Set("Text", true);
                                Canvas.ForceUpdateCanvases();
                                break;
                            }
                        }
                    }
                }
            }

            // Stress GC while UICodeInputField + MaskableGraphic are active so Boehm GC regressions fail immediately.
            GC.Collect();
            Canvas.ForceUpdateCanvases();
        }
    }

    // ---- 10 & 11. HUD Editor full flow ----
    private void TestHudEditorOpen()
    {
        const string s = "HudEditorOpenAndExercise";
        InvokeStatic(HudEditorType, "Open");
        Check(s, GetStaticBool(HudEditorType, "IsOpen"), "HudEditor.IsOpen is false after Open()");
        Canvas.ForceUpdateCanvases();

        InvokeStatic(HudEditorType, "Tick");
        Canvas.ForceUpdateCanvases();

        FieldInfo? elementsField = HudEditorType?.GetField("elements", BindingFlags.Static | BindingFlags.NonPublic);
        FieldInfo? selectionField = HudEditorType?.GetField("selection", BindingFlags.Static | BindingFlags.NonPublic);
        if (elementsField?.GetValue(null) is IEnumerable els && selectionField?.GetValue(null) is IList sel)
        {
            sel.Clear();
            foreach (var el in els)
            {
                var objField = el.GetType().GetField("Object", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (ReferenceEquals(objField?.GetValue(el), _tempText))
                {
                    sel.Add(el);
                    break;
                }
            }
            Check(s, sel.Count == 1, "Failed to find _tempText in HudEditor.elements");
            object? tempTextEl = sel.Count == 1 ? sel[0] : null;
            FieldInfo? allPropsField = HudEditorType?.GetField("allPropsShown", BindingFlags.Static | BindingFlags.NonPublic);
            allPropsField?.SetValue(null, true);
            InvokeStatic(HudEditorType, "RefreshPanel");
            InvokeStatic(HudEditorType, "Tick");
            Canvas.ForceUpdateCanvases();
            allPropsField?.SetValue(null, false);
            InvokeStatic(HudEditorType, "RefreshPanel");

            // Exercise the floating inline mini code editor (80% opacity, draggable title, gutter, Enter-to-save)
            if (tempTextEl != null)
            {
                InvokeStatic(HudEditorType, "BeginInlineEdit", tempTextEl);
                Canvas.ForceUpdateCanvases();
                FieldInfo? inlineHostField = HudEditorType?.GetField("inlineHost", BindingFlags.Static | BindingFlags.NonPublic);
                FieldInfo? inlineFieldInfo = HudEditorType?.GetField("inlineField", BindingFlags.Static | BindingFlags.NonPublic);
                var inlineHost = inlineHostField?.GetValue(null) as RectTransform;
                var inlineField = inlineFieldInfo?.GetValue(null) as O5InputField;
                Check(s, inlineHost != null, "HudEditor.BeginInlineEdit did not create inlineHost");
                Check(s, inlineField != null, "HudEditor.BeginInlineEdit did not create inlineField");
                if (inlineHost != null && inlineField != null)
                {
                    var cg = inlineHost.GetComponent<CanvasGroup>();
                    Check(s, cg != null && Mathf.Abs(cg.alpha - 0.8f) < 0.01f, $"InlineText CanvasGroup alpha expected 0.8, got {cg?.alpha}");
                    Check(s, inlineHost.Find("Title") != null, "InlineText missing draggable Title bar");
                    Check(s, inlineHost.Find("Title/Dot") != null, "InlineText missing top-left tether Dot");
                    FieldInfo? tetherLineField = HudEditorType?.GetField("inlineTetherLine", BindingFlags.Static | BindingFlags.NonPublic);
                    Check(s, tetherLineField?.GetValue(null) != null, "InlineText missing inlineTetherLine");
                    Check(s, inlineField.InputField.transform.Find("LineNumberGutter") != null, "InlineText missing LineNumberGutter");

                    // Trigger syntax highlighting, verify Enter inserts newline (not intercepted), and Esc saves & closes
                    var codeType = OverlayerAsm.GetType("Overlayer.UI.Objects.Impl.UICodeInputField");
                    var fromMethod = codeType?.GetMethod("From", BindingFlags.Static | BindingFlags.Public);
                    object? codeInput = fromMethod?.Invoke(null, new object[] { inlineField.InputField });
                    Check(s, codeInput != null, "InlineText missing UICodeInputField");
                    inlineField.InputField.text = "FPS {Fps:0}\nLine2";
                    Canvas.ForceUpdateCanvases();
                    var handleKeyField = codeType?.GetField("HandleKey", BindingFlags.Instance | BindingFlags.Public);
                    if (handleKeyField?.GetValue(codeInput) is Func<KeyCode, bool> handleKey)
                    {
                        Check(s, !handleKey(KeyCode.Return), "InlineText HandleKey(Return) should allow normal newline");
                        Check(s, handleKey(KeyCode.Escape), "InlineText HandleKey(Escape) did not save & close");
                    }
                    else
                    {
                        Check(s, false, "InlineText UICodeInputField.HandleKey was null");
                    }
                }
            }
        }
        // Also exercise HudEditor's CreateOnCanvas(NewKind.Text, _tempCanvas)
        var newKindType = OverlayerAsm.GetType("Overlayer.HudEdit.NewKind");
        if (newKindType != null && _tempCanvas != null)
        {
            object textKind = Enum.Parse(newKindType, "Text");
            InvokeStatic(HudEditorType, "CreateOnCanvas", textKind, _tempCanvas);
            InvokeStatic(HudEditorType, "Tick");
            Canvas.ForceUpdateCanvases();
        }
        InvokeStatic(HudEditorType, "Tick");
        Canvas.ForceUpdateCanvases();
    }

    private void TestHudEditorVerifyAndClose()
    {
        const string s = "HudEditorVerifyAndClose";
        Check(s, GetStaticBool(HudEditorType, "IsOpen"), "HudEditor closed unexpectedly");
        FieldInfo? closedInlineHost = HudEditorType?.GetField("inlineHost", BindingFlags.Static | BindingFlags.NonPublic);
        Check(s, closedInlineHost?.GetValue(null) == null, "InlineText did not close after Enter");
        InvokeStatic(HudEditorType, "Tick");

        FieldInfo? placementField = HudEditorType?.GetField("placementButton", BindingFlags.Static | BindingFlags.NonPublic);
        if (placementField?.GetValue(null) is O5Button pb && pb.Label != null)
        {
            string txt = pb.Label.text ?? "";
            var font = pb.Label.font;
            Check(s, font != null, "HudEditor placementButton font is null");
            if (font != null)
            {
                foreach (char ch in txt)
                {
                    if (!char.IsWhiteSpace(ch))
                    {
                        Check(s, font.HasCharacter(ch, true, true),
                            $"HudEditor placementButton font '{font.name}' missing glyph U+{(int)ch:X4} ('{ch}') in '{txt}'");
                    }
                }
            }
        }

        FieldInfo? rootField = HudEditorType?.GetField("root", BindingFlags.Static | BindingFlags.NonPublic);
        if (rootField?.GetValue(null) is RectTransform hudRoot)
        {
            var tmps = hudRoot.GetComponentsInChildren<TMPro.TextMeshProUGUI>(false);
            Check(s, tmps.Length > 5, $"Expected >5 active TMP_Text in HudEditor, found {tmps.Length}");
            foreach (var t in tmps)
            {
                Check(s, t.font != null, $"HudEditor TMP '{t.name}' has null font");
            }
        }

        // Select AutoLayout group and verify alignButtons labels & all-properties inspector.
        FieldInfo? elementsField = HudEditorType?.GetField("elements", BindingFlags.Static | BindingFlags.NonPublic);
        FieldInfo? selectionField = HudEditorType?.GetField("selection", BindingFlags.Static | BindingFlags.NonPublic);
        if (elementsField?.GetValue(null) is IEnumerable els && selectionField?.GetValue(null) is IList sel)
        {
            sel.Clear();
            foreach (var el in els)
            {
                var objField = el.GetType().GetField("Object", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (ReferenceEquals(objField?.GetValue(el), _tempGroup))
                {
                    sel.Add(el);
                    break;
                }
            }
            Check(s, sel.Count == 1, "Failed to find _tempGroup in HudEditor.elements");
            InvokeStatic(HudEditorType, "RefreshPanel");
            InvokeStatic(HudEditorType, "Tick");
            Canvas.ForceUpdateCanvases();

            FieldInfo? alignField = HudEditorType?.GetField("alignButtons", BindingFlags.Static | BindingFlags.NonPublic);
            if (alignField?.GetValue(null) is O5Button[] alignBtns && alignBtns.Length == 3)
            {
                for (int i = 0; i < 3; i++)
                {
                    string lbl = alignBtns[i]?.Label?.text ?? "";
                    Check(s, !string.IsNullOrWhiteSpace(lbl), $"HudEditor AutoLayout alignButtons[{i}] has empty label");
                }
            }

            FieldInfo? allPropsField = HudEditorType?.GetField("allPropsShown", BindingFlags.Static | BindingFlags.NonPublic);
            allPropsField?.SetValue(null, true);
            InvokeStatic(HudEditorType, "RefreshPanel");
            InvokeStatic(HudEditorType, "Tick");
            Canvas.ForceUpdateCanvases();
            allPropsField?.SetValue(null, false);
        }

        InvokeStatic(HudEditorType, "Close");
        Check(s, !GetStaticBool(HudEditorType, "IsOpen"), "HudEditor still open after Close()");
        if (_tempCanvas != null)
        {
            OverlayCore.DeleteOvCanvas(_tempCanvas);
            _tempCanvas = null;
            _tempText = _tempImage = _tempGroup = _tempCustom = null;
        }
    }

    // ---- 12 & 13. Standalone O5Kit Control Matrix ----
    private void TestStandaloneO5KitBuild()
    {
        const string s = "StandaloneO5KitBuild";
        _kitCtx = new O5Context(new O5Config { UIScale = 1f }, O5Theme.Dark);
        _kitRoot = new GameObject("O5DevVerifyKitRoot");
        UnityEngine.Object.DontDestroyOnLoad(_kitRoot);

        _kitWindows = O5WindowManager.Create(_kitCtx, _kitRoot.transform, "O5DevVerifyCanvas");
        var canvas = _kitWindows.Canvas;
        var win = _kitWindows.Create(new O5WindowOptions
        {
            Id = "verify-win",
            Title = "Verify O5Kit",
            Size = new Vector2(540f, 420f),
            Resizable = true,
            Draggable = true,
        });
        Check(s, win != null && win.Content != null, "O5WindowManager.Open failed");
        if (win == null) return;

        var (_, content, scroller) = O5Factory.ScrollView(_kitCtx, win.Content!, spacing: 8f);
        Check(s, content != null && scroller != null, "O5Factory.ScrollView failed");
        if (content == null) return;

        var (_, cardBody) = O5Factory.Card(_kitCtx, content, "Verify Card", true, _ => { }, null, showDeleteButton: false);
        _kitControls.Add(O5Factory.Button(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.btn", new O5ButtonOptions { Text = "Click", OnClick = () => { } }));
        _kitControls.Add(O5Factory.Toggle(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.tgl", new O5ToggleOptions { Text = "Toggle", Value = true, OnChanged = _ => { } }));
        _kitControls.Add(O5Factory.Slider(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.sld", new O5SliderOptions { Label = "Slider", Min = 0, Max = 100, Value = 42, OnChanged = _ => { } }));
        _kitControls.Add(O5Factory.Input(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.inp", new O5InputOptions { Value = "hello", Placeholder = "Type...", OnChanged = _ => { } }));
        _kitControls.Add(O5Factory.DropDown(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.dd", new O5DropdownOptions<string>
        {
            Values = new[] { "A", "B", "C" },
            Value = "B",
            OnChanged = _ => { },
        }));
        _kitControls.Add(O5Factory.MultiDropDown(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.mdd", new O5MultiDropdownOptions<VerifyFlags>
        {
            Values = new[] { VerifyFlags.Alpha, VerifyFlags.Beta },
            Value = VerifyFlags.Alpha,
            OnChanged = _ => { },
        }));
        _kitControls.Add(O5Factory.Segmented(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.seg", new O5SegmentedOptions<int>
        {
            Values = new[] { 1, 2, 3 },
            Display = v => $"Opt {v}",
            Value = 2,
            OnChanged = _ => { },
        }));
        _kitControls.Add(O5Factory.ColorPicker(_kitCtx, O5Factory.Row(_kitCtx, cardBody), "v.col", new O5ColorPickerOptions
        {
            CanvasRect = canvas.Canvas.transform.AsRectTransform(),
            Label = "Color",
            Value = new Color(0.4f, 0.6f, 0.9f, 1f),
            OnChanged = _ => { },
        }));

        Canvas.ForceUpdateCanvases();
        _kitCtx.Shapes.Tick(canvas.Canvas.scaleFactor);
    }

    private void TestStandaloneO5KitInteractAndDispose()
    {
        const string s = "StandaloneO5KitInteractAndDispose";
        Check(s, _kitCtx != null && _kitControls.Count == 8, $"Expected 8 O5Kit controls, got {_kitControls.Count}");
        if (_kitCtx == null) return;

        _kitCtx.SetTheme(O5Theme.Light);
        _kitCtx.SetTheme(O5Theme.Overlayer);
        Canvas.ForceUpdateCanvases();

        var corners = new Vector3[4];
        UnityUtils.GetWorldCornersSafe(_kitControls[0].Rect, corners);
        Check(s, Math.Abs(corners[2].x - corners[0].x) > 10f, "O5Button GetWorldCornersSafe returned zero width");

        var (val, state) = Evaluator<double>.Evaluate("2 + 3 * 4", 0d, -100d, 100d);
        Check(s, state == EvalState.Ok && Math.Abs(val - 14d) < 1e-6, $"Evaluator failed: val={val} state={state}");

        O5ShortcutManager.Register("verify.key", new O5KeyCombo(KeyCode.F9, KeyCode.LeftControl), 0f, _ => { });
        O5ShortcutManager.HandleUpdate();
        O5ShortcutManager.Unregister("verify.key");

        foreach (var c in _kitControls) c.Dispose();
        _kitControls.Clear();
        _kitWindows?.Dispose();
        _kitWindows = null;
        _kitCtx.Dispose();
        _kitCtx = null;
        if (_kitRoot != null)
        {
            UnityEngine.Object.Destroy(_kitRoot);
            _kitRoot = null;
        }
    }

    // ---- Keyboard Navigation (Tab / Arrows / Enter / Esc / Olly-style Focus Frame) ----
    private void CaptureShot(string name)
    {
        if (string.IsNullOrWhiteSpace(_shotsDir)) return;
        string backend = MelonUtils.IsGameIl2Cpp() ? "il2cpp" : "mono";
        string path = System.IO.Path.Combine(_shotsDir, $"{backend}_{name}.png");
        ScreenCapture.CaptureScreenshot(path);
        LoggerInstance.Msg($"[VERIFY] Shot queued: {path}");
    }

    private static RectTransform? NavFocused =>
        KeyboardNavType?.GetProperty("Focused", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) as RectTransform;

    private static int NavCandidateCount =>
        (int)(KeyboardNavType?.GetProperty("CandidateCount", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) ?? 0);

    private static void NavCall(string method, params object[] args)
    {
        var m = KeyboardNavType?.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (m == null) throw new MissingMethodException("UIKeyboardNav", method);
        m.Invoke(null, args);
    }

    private static bool NavAdjustSlider(int dir)
    {
        var m = KeyboardNavType?.GetMethod("TryAdjustFocusedSlider", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (m == null) throw new MissingMethodException("UIKeyboardNav", "TryAdjustFocusedSlider");
        return (bool)(m.Invoke(null, new object[] { dir }) ?? false);
    }

    private static RectTransform? GetFocusFrameRect()
    {
        if (UICore.CanvasObj == null) return null;
        var tr = UICore.CanvasObj.transform.Find("KeyboardFocusFrame");
        return tr != null ? tr.GetComponent<RectTransform>() : null;
    }

    private static bool StepUntilFocused(Func<RectTransform, bool> predicate, int maxSteps = 120)
    {
        for (int i = 0; i < maxSteps; i++)
        {
            NavCall("StepSequential", 1);
            var f = NavFocused;
            if (f != null && predicate(f)) return true;
        }
        return false;
    }

    private void TestKeyboardNavMenuAndTab()
    {
        const string s = "KeyboardNavMenuAndTab";
        Check(s, KeyboardNavType != null, "Overlayer.UI.UIKeyboardNav type not found");
        if (KeyboardNavType == null) return;

        // Ensure OvCanvasSettingPage from earlier canvas test is closed instantly so PageOverlayer shows its tile grid.
        var pageOverlayerType = OverlayerAsm.GetType("Overlayer.UI.Factory.Page.PageOverlayer");
        var settingPage = pageOverlayerType?.GetField("settingPage", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
        settingPage?.GetType().GetMethod("Close", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null)?.Invoke(settingPage, new object[] { true });

        UICore.Open(noAnimate: true);
        UICore.OpenMenu();
        MenuFactory.GoTo((int)OriginalMenuState.Overlayer);
        Canvas.ForceUpdateCanvases();

        NavCall("ClearFocus");
        int count = NavCandidateCount;
        Check(s, count >= 10, $"Expected >=10 keyboard nav candidates on Overlayer page, got {count}");

        NavCall("StepSequential", 1);
        var first = NavFocused;
        Check(s, first != null, "First Tab did not focus any element");

        // Step to the Settings sidebar menu tab.
        bool foundSettings = StepUntilFocused(rt =>
            UICore.MenuContent != null
            && rt.IsChildOf(UICore.MenuContent)
            && rt.gameObject.name.IndexOf("Settings", StringComparison.OrdinalIgnoreCase) >= 0);
        Check(s, foundSettings, "Could not Tab to Settings sidebar menu tab");
        var settingsTab = NavFocused;

        // Verify Shift+Tab moves backward and Tab returns to Settings tab.
        NavCall("StepSequential", -1);
        var prev = NavFocused;
        Check(s, prev != null && prev != settingsTab, "Shift+Tab did not move to previous candidate");
        NavCall("StepSequential", 1);
        Check(s, NavFocused == settingsTab, "Tab did not return to Settings sidebar tab");

        NavCall("UpdateFrame");
        var frame = GetFocusFrameRect();
        Check(s, frame != null && frame.gameObject.activeSelf, "KeyboardFocusFrame not visible when sidebar tab focused");
        if (frame != null)
        {
            Check(s, frame.sizeDelta.x > 20f && frame.sizeDelta.y > 20f,
                $"KeyboardFocusFrame has degenerate size: {frame.sizeDelta}");
        }

        CaptureShot("01_sidebar_settings_tab");
    }

    private void TestKeyboardNavEnterSettings()
    {
        const string s = "KeyboardNavEnterSettings";
        // Press Enter on the focused Settings sidebar tab -> should switch page to Settings!
        NavCall("ActivateFocused");
        Canvas.ForceUpdateCanvases();
        Check(s, UICore.CurrentMenuState == (int)OriginalMenuState.Settings,
            $"Enter on Settings tab did not switch page (CurrentMenuState={UICore.CurrentMenuState})");

        // Press RightArrow from sidebar immediately (even mid-slide!) -> spatial nav must jump into PageSettings!
        NavCall("StepDirectional", Vector2.right);
        var jumped = NavFocused;
        Check(s, jumped != null && PageFactory.PagesContaner != null && jumped.IsChildOf(PageFactory.PagesContaner),
            $"RightArrow from sidebar did not enter PageSettings (focused={(jumped != null ? jumped.name : "null")})");
    }

    private void TestKeyboardNavSettingsDropdown()
    {
        const string s = "KeyboardNavSettingsDropdown";
        Canvas.ForceUpdateCanvases();

        // Tab to an O5Dropdown header (e.g. language_dropdown -> parent "Dropdown") on Settings page.
        bool foundDropdown = StepUntilFocused(rt =>
            rt.parent != null && rt.parent.name == "Dropdown"
            && PageFactory.PagesContaner != null && rt.IsChildOf(PageFactory.PagesContaner));
        Check(s, foundDropdown, "Could not focus any O5Dropdown header on PageSettings");
        _navDropdownHeader = NavFocused;

        // Press Enter to expand the dropdown.
        NavCall("ActivateFocused");
        Canvas.ForceUpdateCanvases();

        var listObj = _navDropdownHeader != null && _navDropdownHeader.parent != null
            ? _navDropdownHeader.parent.Find("List")?.gameObject : null;
        Check(s, listObj != null && listObj.activeInHierarchy, "Enter on O5Dropdown header did not expand its List");

        NavCall("UpdateFrame");
        CaptureShot("02_settings_dropdown_expanded_header");
    }

    private O5ColorPicker? _navColorPicker;

    private void TestKeyboardNavDropdownRow()
    {
        const string s = "KeyboardNavDropdownRow";
        // Press DownArrow from expanded dropdown header -> should enter a List Row!
        NavCall("StepDirectional", Vector2.down);
        var row = NavFocused;
        Check(s, row != null && row.parent != null && row.parent.name == "List",
            $"DownArrow from expanded dropdown header did not focus a List Row (focused={row?.name ?? "null"}, parent={row?.parent?.name ?? "null"})");

        NavCall("UpdateFrame");
        CaptureShot("03_settings_dropdown_row_focused");
    }

    private void TestKeyboardNavDropdownEscAndSlider()
    {
        const string s = "KeyboardNavDropdownEscAndSlider";
        // Press Esc -> should close the dropdown and return focus to its header (NOT clear focus!).
        NavCall("HandleEscape");
        Canvas.ForceUpdateCanvases();
        GameObject? listObj = null;
        if (_navDropdownHeader != null && _navDropdownHeader.parent != null)
        {
            var listTr = _navDropdownHeader.parent.Find("List");
            if (listTr != null) listObj = listTr.gameObject;
        }
        Check(s, listObj == null || !listObj.activeInHierarchy, "Esc did not collapse open O5Dropdown");
        Check(s, NavFocused != null && NavFocused == _navDropdownHeader,
            $"Esc did not restore focus to dropdown header (focused={(NavFocused != null ? NavFocused.name : "null")})");

        _savedSliderSensitivity = MainCore.Conf.SliderSensitivity;

        var tickablesField = typeof(O5Object).GetField("_tickables", BindingFlags.Static | BindingFlags.NonPublic);
        O5Slider? targetSlider = null;
        if (tickablesField?.GetValue(null) is IList list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is O5Slider sl && !sl.IsDisposed && sl.Id == "slider_sensitivity")
                {
                    targetSlider = sl;
                    break;
                }
            }
        }
        Check(s, targetSlider != null, "Could not find slider_sensitivity O5Slider");
        if (targetSlider != null)
        {
            bool foundSlider = StepUntilFocused(rt => rt == targetSlider.Rect, 200);
            Check(s, foundSlider, "Could not Tab to slider_sensitivity O5Slider");
            NavCall("UpdateFrame");
            Canvas.ForceUpdateCanvases();

            double before = targetSlider.Value;
            bool adjusted = NavAdjustSlider(1);
            Check(s, adjusted && Math.Abs(targetSlider.Value - before) > 0.001,
                $"RightArrow slider adjust failed (adjusted={adjusted}, before={before}, after={targetSlider.Value})");
            targetSlider.Set(_savedSliderSensitivity, true);
            NavCall("UpdateFrame");
            CaptureShot("04_settings_slider_scrolled");
        }
    }

    private void TestKeyboardNavToggle()
    {
        const string s = "KeyboardNavToggle";
        _savedShowTooltip = MainCore.Conf.Tooltip;

        var pageSettingsType = OverlayerAsm.GetType("Overlayer.UI.Factory.Page.PageSettings");
        var tooltipToggle = pageSettingsType?.GetField("tooltipToggle", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as O5Toggle;
        Check(s, tooltipToggle != null, "Could not find PageSettings.tooltipToggle O5Toggle");
        if (tooltipToggle != null)
        {
            bool foundToggle = StepUntilFocused(rt => rt == tooltipToggle.Rect, 200);
            Check(s, foundToggle, "Could not Tab to show_tooltip O5Toggle");
            bool before = tooltipToggle.Value;
            NavCall("ActivateFocused");
            Check(s, tooltipToggle.Value != before, "Enter on O5Toggle did not flip its value");
            NavCall("ActivateFocused");
            Check(s, tooltipToggle.Value == before, "Second Enter on O5Toggle did not restore its value");
            NavCall("UpdateFrame");
            CaptureShot("05_settings_toggle_focused");
        }
    }

    private void TestKeyboardNavInput()
    {
        const string s = "KeyboardNavInput";
        var tickablesField = typeof(O5Object).GetField("_tickables", BindingFlags.Static | BindingFlags.NonPublic);
        O5InputField? targetInput = null;
        if (tickablesField?.GetValue(null) is IList list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is O5InputField inp && !inp.IsDisposed && inp.Id == "search_find")
                {
                    targetInput = inp;
                    break;
                }
            }
        }
        Check(s, targetInput != null, "Could not find search_find O5InputField");
        if (targetInput != null)
        {
            bool foundInput = StepUntilFocused(rt => rt == targetInput.Rect, 200);
            Check(s, foundInput, "Could not Tab to search_find O5InputField");
            NavCall("ActivateFocused");
            Check(s, targetInput.InputField.isFocused
                || EventSystem.current?.currentSelectedGameObject == targetInput.InputField.gameObject,
                "Enter on O5InputField did not focus TMP_InputField");
            targetInput.InputField.DeactivateInputField();
            EventSystem.current?.SetSelectedGameObject(null);
        }
    }

    private void TestKeyboardNavColorPickerOpen()
    {
        const string s = "KeyboardNavColorPickerOpen";
        var tickablesField = typeof(O5Object).GetField("_tickables", BindingFlags.Static | BindingFlags.NonPublic);
        _navColorPicker = null;
        if (tickablesField?.GetValue(null) is IList list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is O5ColorPicker cp && !cp.IsDisposed && cp.Id == "ui_palette_color")
                {
                    _navColorPicker = cp;
                    break;
                }
            }
        }
        Check(s, _navColorPicker != null, "Could not find ui_palette_color O5ColorPicker on PageSettings");
        if (_navColorPicker == null) return;

        var toggleArea = _navColorPicker.Rect?.Find("Header/ToggleArea")?.GetComponent<RectTransform>();
        Check(s, toggleArea != null, "ColorPicker Header/ToggleArea not found");
        if (toggleArea == null) return;
        _navColorToggleArea = toggleArea;

        bool foundPicker = StepUntilFocused(rt => rt == toggleArea, 250);
        Check(s, foundPicker, "Could not Tab to ColorPicker Header/ToggleArea");

        // Press Enter -> opens ColorPicker modal popup!
        NavCall("ActivateFocused");
        Canvas.ForceUpdateCanvases();
        Check(s, _navColorPicker.Expanded, "Enter on ColorPicker ToggleArea did not open ColorPicker modal");

        // Press Tab inside modal -> focus should be trapped inside the modal popup (not on UICore.Panel!).
        NavCall("StepSequential", 1);
        var inModal = NavFocused;
        Check(s, inModal != null && !inModal.IsChildOf(UICore.Panel),
            $"Focus was not trapped inside open ColorPicker modal (focused={(inModal != null ? inModal.name : "null")})");
    }

    private void TestKeyboardNavColorPickerShot()
    {
        NavCall("UpdateFrame");
        CaptureShot("06_colorpicker_modal_trapped");
    }

    private void TestKeyboardNavColorPickerEsc()
    {
        const string s = "KeyboardNavColorPickerEsc";
        if (_navColorPicker == null) return;
        // Press Esc -> closes ColorPicker modal and restores focus to ToggleArea.
        NavCall("HandleEscape");
        Canvas.ForceUpdateCanvases();
        Check(s, !_navColorPicker.Expanded, "Esc did not close ColorPicker modal");
        Check(s, NavFocused == _navColorToggleArea,
            $"Esc did not restore focus to ColorPicker ToggleArea (focused={(NavFocused != null ? NavFocused.name : "null")})");

        // Exercise rapid palette updates (simulates ColorPicker drag) + verify lazy page remap on Docs switch.
        Color origBase = UIColors.BaseColor;
        bool origStatic = UIColors.IsStatic;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 20; i++)
        {
            UIColors.ApplyBaseColor(Color.HSVToRGB((i % 20) / 20f, 0.65f, 0.85f), true);
        }
        sw.Stop();
        LoggerInstance.Msg($"[VERIFY] Palette 20x drag remap elapsed: {sw.Elapsed.TotalMilliseconds:F1}ms ({sw.Elapsed.TotalMilliseconds / 20.0:F2}ms/step)");
        if (origStatic) UIColors.ApplyStatic(true);
        else UIColors.ApplyBaseColor(origBase, true);
    }

    private void TestKeyboardNavOverlayerGo()
    {
        MenuFactory.GoTo((int)OriginalMenuState.Overlayer);
        Canvas.ForceUpdateCanvases();
        NavCall("ClearFocus");
    }

    private void TestKeyboardNavOverlayerTile()
    {
        const string s = "KeyboardNavOverlayerTile";
        Canvas.ForceUpdateCanvases();

        // Tab to an item inside PageOverlayer (canvas tile or add tile).
        bool foundPageItem = StepUntilFocused(rt =>
            PageFactory.PagesContaner != null && rt.IsChildOf(PageFactory.PagesContaner), 100);
        Check(s, foundPageItem, "Could not focus any item on PageOverlayer");
        NavCall("UpdateFrame");
        CaptureShot("07_overlayer_tile_focused");
    }

    private void TestKeyboardNavEscClear()
    {
        const string s = "KeyboardNavEscClear";
        // Press Esc -> clears focus and hides KeyboardFocusFrame!
        NavCall("HandleEscape");
        Check(s, NavFocused == null, "Esc did not clear focus");
        var frame = GetFocusFrameRect();
        Check(s, frame == null || !frame.gameObject.activeSelf, "KeyboardFocusFrame still active after Esc");
        CaptureShot("08_after_esc_cleared");
    }

    // ---- First-run & Intro input blocking ----
    private void TestSetupIntroBlocksUntilFinish()
    {
        const string s = "SetupIntroBlocksUntilFinish";
        var introType = OverlayerAsm.GetType("Overlayer.Setup.SetupIntro");
        Check(s, introType != null, "Overlayer.Setup.SetupIntro type not found");
        if (introType == null) return;

        bool GetIntroBool(string prop) =>
            (bool)(introType.GetProperty(prop, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) ?? false);

        bool origSetupPending = MainCore.Conf.SetupPending.Value;
        try
        {
            // Phase 1: fresh-install pending (before intro starts) must block opening the menu/window and HUD editor.
            UICore.Close(noAnimate: true);
            Check(s, !UICore.IsOpen, "Precondition failed: UICore still open before first-run block test");

            MainCore.Conf.SetupPending.Value = true;
            Check(s, GetIntroBool("IsPendingFirstRun"), "IsPendingFirstRun should be true when SetupPending is true");
            Check(s, GetIntroBool("IsBlocking"), "IsBlocking should be true before first-run intro starts");

            UICore.Open(noAnimate: true);
            Check(s, !UICore.IsOpen, "UICore.Open was not blocked while first-run intro was pending");
            UICore.Toggle(noAnimate: true);
            Check(s, !UICore.IsOpen, "UICore.Toggle was not blocked while first-run intro was pending");
            InvokeStatic(HudEditorType, "Open");
            Check(s, !GetStaticBool(HudEditorType, "IsOpen"), "HudEditor.Open was not blocked while first-run intro was pending");

            // Phase 2: intro playback itself opens the window, spawns the full-screen blocker, and blocks Close/Toggle/Menu/HudEditor.
            introType.GetMethod("Play", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
            Check(s, GetIntroBool("IsPlaying"), "SetupIntro.IsPlaying should be true after Play()");
            Check(s, GetIntroBool("IsBlocking"), "SetupIntro.IsBlocking should be true during playback");
            Check(s, UICore.IsOpen, "SetupIntro.Play() failed to open UICore window");
            Check(s, UICore.CanvasObj.transform.Find("OverlayerIntroInputBlocker") != null,
                "OverlayerIntroInputBlocker not found on UICore.CanvasObj during intro");

            UICore.Close(noAnimate: true);
            Check(s, UICore.IsOpen, "UICore.Close was not blocked during SetupIntro playback");
            UICore.Toggle(noAnimate: true);
            Check(s, UICore.IsOpen, "UICore.Toggle was not blocked during SetupIntro playback");
            UICore.OpenMenu();
            Check(s, !UICore.IsMenuOpen, "UICore.OpenMenu was not blocked during SetupIntro playback");
            InvokeStatic(HudEditorType, "Open");
            Check(s, !GetStaticBool(HudEditorType, "IsOpen"), "HudEditor.Open was not blocked during SetupIntro playback");

            // Phase 3: finishing/aborting intro tears down blocker and restores normal control.
            introType.GetMethod("Finish", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
            Check(s, !GetIntroBool("IsPlaying"), "SetupIntro.IsPlaying still true after Finish()");
            Check(s, UICore.CanvasObj.transform.Find("OverlayerIntroInputBlocker") == null,
                "OverlayerIntroInputBlocker still present after Finish()");

            // Phase 4: ResetAllSettings immediately enters first-run state and launches SetupIntro.
            var savedConf = MainCore.Conf.Serialize();
            var pageSettingsType = OverlayerAsm.GetType("Overlayer.UI.Factory.Page.PageSettings");
            pageSettingsType?.GetMethod("ResetAllSettings", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
            Check(s, MainCore.Conf.SetupPending.Value, "ResetAllSettings did not set SetupPending=true");
            Check(s, GetIntroBool("IsPlaying"), "ResetAllSettings did not immediately start SetupIntro");
            introType.GetMethod("Abort", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
            MainCore.Conf.Deserialize(savedConf);
            MainCore.Conf.SetupPending.Value = origSetupPending;
            MainCore.ConfMgr.Save();

            // Phase 5: Enable3DFeatures toggle immediately updates PageOverlayer objectActionTile and OvCanvasSettingPage add3DButton.
            var pageOverlayerType = OverlayerAsm.GetType("Overlayer.UI.Factory.Page.PageOverlayer");
            var threeDToggle = pageSettingsType?.GetField("threeDToggle", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as O5Toggle;
            var objActionField = pageOverlayerType?.GetField("objectActionTile", BindingFlags.Static | BindingFlags.NonPublic);
            Check(s, threeDToggle != null && objActionField != null, "threeDToggle or objectActionTile field not found");
            if (threeDToggle != null && objActionField != null)
            {
                bool orig3D = threeDToggle.Value;
                threeDToggle.Set(true, true);
                Check(s, objActionField.GetValue(null) is GameObject gOn && gOn != null,
                    "Enable3DFeatures=true did not immediately create objectActionTile on PageOverlayer");
                threeDToggle.Set(false, true);
                Check(s, objActionField.GetValue(null) == null,
                    "Enable3DFeatures=false did not immediately remove objectActionTile on PageOverlayer");
                threeDToggle.Set(orig3D, true);
            }

            // Phase 6: EmptyObject opened in inspector can be deleted via btn_hier_del HoldToConfirm.
            var emptyObj = OverlayCore.CreateEmptyObject();
            Check(s, emptyObj != null, "OverlayCore.CreateEmptyObject returned null");
            if (emptyObj != null)
            {
                var settingPage = pageOverlayerType?.GetField("settingPage", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null);
                if (settingPage != null)
                {
                    var spType = settingPage.GetType();
                    spType.GetMethod("OpenObject", new[] { typeof(OvObject), typeof(bool) })?.Invoke(settingPage, new object[] { emptyObj, true });
                    Canvas.ForceUpdateCanvases();
                    O5Button? delBtn = null;
                    if (spType.GetField("permanentUiObjects", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(settingPage) is IEnumerable permObjs)
                    {
                        foreach (var o in permObjs)
                        {
                            if (o is O5Button b && b.Id == "btn_hier_del")
                            {
                                delBtn = b;
                                break;
                            }
                        }
                    }
                    Check(s, delBtn != null, "btn_hier_del not found in OvCanvasSettingPage");
                    if (delBtn != null)
                    {
                        var holdType = OverlayerAsm.GetType("Overlayer.UI.Utility.HoldToConfirm");
                        var setHold = holdType?.GetMethod("SetKeyboardHold", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                        setHold?.Invoke(null, new object[] { delBtn.Rect.gameObject, true, true });
                        Check(s, !OverlayCore.Objects.Contains(emptyObj), "EmptyObject was not removed from OverlayCore.Objects after inspector delete");
                    }
                }
            }
        }
        finally
        {
            introType.GetMethod("Abort", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
            MainCore.Conf.SetupPending.Value = origSetupPending;
        }
    }

    // ---- 14. Clean close ----
    private void TestCleanupAndClose()
    {
        const string s = "CleanupAndClosePanel";
        UICore.Close(noAnimate: true);
        Check(s, !UICore.CanvasObj.activeInHierarchy, "UICore.CanvasObj still active after Close");
    }
}
