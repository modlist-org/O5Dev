using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using MelonLoader;
using MelonLoader.Utils;

[assembly: MelonInfo(typeof(O5DevIl2CppPlugin.Plugin), "O5DevIl2CppPlugin", "1.0.0", "modlist.org")]

namespace O5DevIl2CppPlugin;

/// <summary>
/// Resolves Il2CppInterop injection targets from unstripped Linux ELF <c>.symtab</c> symbols
/// in <c>GameAssembly.so</c> on Unity 6000.3+ debug builds where MSVC/stripped signatures miss.
/// </summary>
public sealed class Plugin : MelonPlugin
{
    private const string InitSymbol = "il2cpp_init";
    private const string ClassInitSymbol = "_ZN6il2cpp2vm5Class4InitEP11Il2CppClass";

    private static readonly (string TypeName, string Symbol)[] HookSpecs =
    {
        (
            "Il2CppInterop.Runtime.Injection.Hooks.GenericMethod_GetMethod_Unity6_Hook",
            "_ZN6il2cpp8metadata13GenericMethod9GetMethodEPK10MethodInfoPK17Il2CppGenericInstS7_"
        ),
        (
            "Il2CppInterop.Runtime.Injection.Hooks.MetadataCache_GetTypeInfoFromTypeDefinitionIndex_Hook",
            "_ZN6il2cpp2vm14GlobalMetadata34GetTypeInfoFromTypeDefinitionIndexEi"
        ),
        (
            "Il2CppInterop.Runtime.Injection.Hooks.Class_GetFieldDefaultValue_Hook",
            "_ZN6il2cpp2vm5Class20GetFieldDefaultValueEPK9FieldInfoPPK10Il2CppType"
        ),
        (
            "Il2CppInterop.Runtime.Injection.Hooks.Class_FromIl2CppType_Hook",
            "_ZN6il2cpp2vm5Class14FromIl2CppTypeEPK10Il2CppTypeb"
        ),
        (
            "Il2CppInterop.Runtime.Injection.Hooks.Class_FromName_Hook",
            "_ZN6il2cpp2vm5Class8FromNameEPK11Il2CppImagePKcS6_"
        ),
    };

    private static readonly Dictionary<Type, IntPtr> HookTargets = new();
    private static IntPtr _classInitAddr;
    private static FieldInfo? _classInitField;

    public override void OnPreModsLoaded()
    {
        if (!MelonUtils.IsGameIl2Cpp() || !OperatingSystem.IsLinux())
        {
            return;
        }

        string gaPath = Path.Combine(MelonEnvironment.GameRootDirectory, "GameAssembly.so");
        if (!File.Exists(gaPath))
        {
            LoggerInstance.Warning($"GameAssembly.so not found at {gaPath}");
            return;
        }

        if (!System.Runtime.InteropServices.NativeLibrary.TryLoad(gaPath, out IntPtr handle)
            || !System.Runtime.InteropServices.NativeLibrary.TryGetExport(handle, InitSymbol, out IntPtr runtimeInitAddr))
        {
            LoggerInstance.Warning("Failed to resolve il2cpp_init export from GameAssembly.so");
            return;
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal) { InitSymbol, ClassInitSymbol };
        foreach (var spec in HookSpecs)
        {
            wanted.Add(spec.Symbol);
        }

        string symSource = gaPath;
        Dictionary<string, ulong> fileSymbols = ReadElfSymtab(gaPath, wanted);
        if (!fileSymbols.TryGetValue(InitSymbol, out ulong fileInitAddr))
        {
            string? debugPath = FindSeparateDebugFile(MelonEnvironment.GameRootDirectory);
            if (debugPath != null)
            {
                fileSymbols = ReadElfSymtab(debugPath, wanted);
                symSource = debugPath;
            }
        }
        if (!fileSymbols.TryGetValue(InitSymbol, out fileInitAddr))
        {
            LoggerInstance.Warning("ELF .symtab lacks il2cpp_init (checked GameAssembly.so and GameAssembly.debug); skipping symbol-based hook resolution");
            return;
        }

        long loadBias = unchecked(runtimeInitAddr.ToInt64() - (long)fileInitAddr);
        Assembly interopAsm = typeof(Il2CppInterop.Runtime.IL2CPP).Assembly;

        int resolvedCount = 0;
        var findPrefix = new HarmonyMethod(typeof(Plugin).GetMethod(nameof(FindTargetMethodPrefix), BindingFlags.Static | BindingFlags.NonPublic)!);
        var patchedFindMethods = new HashSet<MethodInfo>();

        foreach ((string typeName, string sym) in HookSpecs)
        {
            if (!fileSymbols.TryGetValue(sym, out ulong stValue) || stValue == 0)
            {
                continue;
            }

            Type? hookType = interopAsm.GetType(typeName);
            MethodInfo? findMethod = hookType?.GetMethod("FindTargetMethod", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (hookType == null || findMethod == null)
            {
                continue;
            }

            HookTargets[hookType] = FollowTailJump(new IntPtr(checked((long)stValue + loadBias)));
            if (patchedFindMethods.Add(findMethod))
            {
                HarmonyInstance.Patch(findMethod, prefix: findPrefix);
            }
            resolvedCount++;
        }

        if (fileSymbols.TryGetValue(ClassInitSymbol, out ulong classInitStValue) && classInitStValue != 0)
        {
            Type? injectorHelpers = interopAsm.GetType("Il2CppInterop.Runtime.Injection.InjectorHelpers");
            MethodInfo? setupMethod = injectorHelpers?.GetMethod("Setup", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo? classInitField = injectorHelpers?.GetField("ClassInit", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (setupMethod != null && classInitField != null)
            {
                _classInitAddr = FollowTailJump(new IntPtr(checked((long)classInitStValue + loadBias)));
                _classInitField = classInitField;
                var setupPrefix = new HarmonyMethod(typeof(Plugin).GetMethod(nameof(SetupPrefix), BindingFlags.Static | BindingFlags.NonPublic)!);
                HarmonyInstance.Patch(setupMethod, prefix: setupPrefix);
                resolvedCount++;
            }
        }

        LoggerInstance.Msg($"Resolved {resolvedCount}/6 Il2CppInterop targets from {Path.GetFileName(symSource)} ELF .symtab (bias=0x{loadBias:x})");
    }

    private static string? FindSeparateDebugFile(string gameRoot)
    {
        string direct = Path.Combine(gameRoot, "GameAssembly.debug");
        if (File.Exists(direct))
        {
            return direct;
        }
        foreach (string dir in Directory.EnumerateDirectories(gameRoot, "*_BackUpThisFolder_ButDontShipItWithYourGame"))
        {
            string candidate = Path.Combine(dir, "GameAssembly.debug");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static bool FindTargetMethodPrefix(object __instance, ref IntPtr __result)
    {
        if (HookTargets.TryGetValue(__instance.GetType(), out IntPtr addr) && addr != IntPtr.Zero)
        {
            __result = addr;
            return false;
        }
        return true;
    }

    private static void SetupPrefix()
    {
        if (_classInitAddr != IntPtr.Zero && _classInitField != null && _classInitField.GetValue(null) == null)
        {
            _classInitField.SetValue(null, Marshal.GetDelegateForFunctionPointer(_classInitAddr, _classInitField.FieldType));
        }
    }

    // In -O2 (Il2CppCompilerConfiguration.Release), thin wrappers like Class::FromName or
    // Class::GetFieldDefaultValue compile down to a 5-byte `jmp rel32` (0xE9) tail-call thunk.
    // Following that jump lands NativeDetour on the full callee body instead of the 5-byte thunk.
    private static IntPtr FollowTailJump(IntPtr addr)
    {
        for (int depth = 0; depth < 4 && addr != IntPtr.Zero; depth++)
        {
            if (Marshal.ReadByte(addr) != 0xE9)
            {
                break;
            }
            int rel = Marshal.ReadInt32(addr, 1);
            addr = new IntPtr(checked(addr.ToInt64() + 5 + rel));
        }
        return addr;
    }

    private static Dictionary<string, ulong> ReadElfSymtab(string path, HashSet<string> wanted)
    {
        var found = new Dictionary<string, ulong>(StringComparer.Ordinal);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);

        byte[] ident = br.ReadBytes(16);
        if (ident.Length < 16 || ident[0] != 0x7f || ident[1] != (byte)'E' || ident[2] != (byte)'L' || ident[3] != (byte)'F')
        {
            return found;
        }
        if (ident[4] != 2 || ident[5] != 1) // ELF64, little-endian
        {
            return found;
        }

        fs.Position = 40;
        ulong shoff = br.ReadUInt64();
        fs.Position = 58;
        ushort shentsize = br.ReadUInt16();
        ushort shnum = br.ReadUInt16();
        if (shoff == 0 || shentsize < 64 || shnum == 0)
        {
            return found;
        }

        const uint ShtSymtab = 2;
        ulong symOffset = 0, symSize = 0, symEntSize = 0;
        uint strtabIndex = 0;

        for (int i = 0; i < shnum; i++)
        {
            fs.Position = (long)(shoff + ((ulong)i * shentsize));
            br.ReadUInt32(); // sh_name
            uint shType = br.ReadUInt32();
            if (shType != ShtSymtab)
            {
                continue;
            }
            fs.Position += 16; // sh_flags, sh_addr
            symOffset = br.ReadUInt64();
            symSize = br.ReadUInt64();
            strtabIndex = br.ReadUInt32();
            fs.Position += 12; // sh_info, sh_addralign
            symEntSize = br.ReadUInt64();
            break;
        }

        if (symOffset == 0 || symSize == 0 || symEntSize < 24 || strtabIndex >= shnum)
        {
            return found;
        }

        fs.Position = (long)(shoff + ((ulong)strtabIndex * shentsize) + 24);
        ulong strOffset = br.ReadUInt64();
        ulong strSize = br.ReadUInt64();
        if (strOffset == 0 || strSize == 0 || strSize > int.MaxValue)
        {
            return found;
        }

        fs.Position = (long)strOffset;
        byte[] strtab = br.ReadBytes((int)strSize);

        ulong count = symSize / symEntSize;
        for (ulong i = 0; i < count && found.Count < wanted.Count; i++)
        {
            fs.Position = (long)(symOffset + (i * symEntSize));
            uint stName = br.ReadUInt32();
            fs.Position += 2; // st_info, st_other
            ushort stShndx = br.ReadUInt16();
            ulong stValue = br.ReadUInt64();

            if (stName == 0 || stShndx == 0 || stValue == 0 || stName >= strtab.Length)
            {
                continue;
            }

            int end = Array.IndexOf(strtab, (byte)0, (int)stName);
            if (end <= (int)stName)
            {
                continue;
            }

            string name = Encoding.ASCII.GetString(strtab, (int)stName, end - (int)stName);
            if (wanted.Contains(name))
            {
                found[name] = stValue;
            }
        }

        return found;
    }
}
