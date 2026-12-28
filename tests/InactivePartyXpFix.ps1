# PoE2PerfFix  Copyright (C) 2026  Alexhcx
#     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
#     This is free software, and you are welcome to redistribute it
#     under certain conditions.

param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Pillars of Eternity II",
    [switch]$SkipGameCheck
)

# Exercises InactivePartyXpFix with stubbed Game/Harmony types (verifying toggle on/off,
# non-compounding XP across multiple inactive companions, higher-level cap, and filtering)
# and verifies the real PartyManager.AssignXPToInactiveParty target signature in Assembly-CSharp.dll.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }

$tempDir = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ("poe2-inactivexp-" + [guid]::NewGuid().ToString("N"))))
try {
    $harnessPath = Join-Path $tempDir.FullName "Harness.cs"
    $exePath = Join-Path $tempDir.FullName "Harness.exe"

    $harnessCode = @'
using System;
using System.Collections.Generic;
using System.Reflection;
using Game;
using Game.GameData;
using HarmonyLib;
using PoE2PerfFix;

namespace HarmonyLib
{
    public class Harmony { }
    public class HarmonyMethod
    {
        public Type Type;
        public string Name;
        public HarmonyMethod(Type type, string name) { Type = type; Name = name; }
    }
}

namespace Game.GameData
{
    public enum PartyMemberType { Undefined = 0, Primary = 1, AnimalCompanion = 2, Summon = 3, Pet = 4 }

    public class ExperienceTableGameData
    {
        public Guid ID = Guid.NewGuid();
        public int StoredExperiencePercent = 90;
        public int StoredExperienceHigherLevelPercent = 50;
    }
}

namespace Game
{
    public class CharacterStats { public int Level; }
    public class Player { public CharacterStats Stats; }
    public static class GameState { public static Player PlayerCharacter; }
    public static class ExperienceTable { public static ExperienceTableGameData GameData; }

    public class PartyMemberData
    {
        public PartyMemberType MemberType = PartyMemberType.Primary;
        public int Level;
        public int Experience;
    }

    public class PartyManager
    {
        public List<PartyMemberData> Inactive = new List<PartyMemberData>();
        public List<PartyMemberData> GetPartyMembersOfInactiveStatus() { return Inactive; }
    }
}

namespace PoE2PerfFix
{
    internal class Entry<T> { public T Value; }
    internal static class Plugin
    {
        public static Entry<bool> FixInactivePartyXp = new Entry<bool> { Value = true };
    }
    internal static class PerfPatches
    {
        public static Type PatchedType;
        public static string PatchedMethod;
        public static void TryPatch(Harmony harmony, Type targetType, string methodName,
            HarmonyMethod prefix, HarmonyMethod postfix, HarmonyMethod finalizer = null)
        {
            PatchedType = targetType;
            PatchedMethod = methodName;
        }
    }
}

internal static class TestRunner
{
    private static readonly MethodInfo Prefix = typeof(InactivePartyXpFix)
        .GetMethod("AssignXPToInactiveParty_Prefix", BindingFlags.Static | BindingFlags.NonPublic);

    private static bool InvokePrefix(PartyManager manager, int xp)
    {
        return (bool)Prefix.Invoke(null, new object[] { manager, xp });
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception("Assertion failed: " + message);
    }

    private static void Main()
    {
        InactivePartyXpFix.Apply(new Harmony());
        Assert(PerfPatches.PatchedType == typeof(PartyManager) &&
            PerfPatches.PatchedMethod == "AssignXPToInactiveParty",
            "Apply registers PartyManager::AssignXPToInactiveParty");

        // Verify ComputeMemberXp formula directly.
        Assert(InactivePartyXpFix.ComputeMemberXp(1000, 5, 5, 90, 50) == 900, "equal level gets 90%");
        Assert(InactivePartyXpFix.ComputeMemberXp(1000, 3, 5, 90, 50) == 900, "lower level gets 90%");
        Assert(InactivePartyXpFix.ComputeMemberXp(1000, 6, 5, 90, 50) == 500, "higher level gets 50%");
        Assert(InactivePartyXpFix.ComputeMemberXp(50000000, 5, 5, 90, 50) == 45000000, "no 32-bit overflow");

        GameState.PlayerCharacter = new Player { Stats = new CharacterStats { Level = 10 } };
        ExperienceTable.GameData = new ExperienceTableGameData
        {
            ID = Guid.NewGuid(),
            StoredExperiencePercent = 90,
            StoredExperienceHigherLevelPercent = 50
        };

        PartyManager pm = new PartyManager();
        PartyMemberData higherFirst = new PartyMemberData { Level = 11, Experience = 100 };
        PartyMemberData companion1 = new PartyMemberData { Level = 10, Experience = 100 };
        PartyMemberData companion2 = new PartyMemberData { Level = 8, Experience = 100 };
        PartyMemberData companion3 = new PartyMemberData { Level = 9, Experience = 100 };
        PartyMemberData companion4 = new PartyMemberData { Level = 10, Experience = 100 };
        PartyMemberData animal = new PartyMemberData { MemberType = PartyMemberType.AnimalCompanion, Level = 10, Experience = 100 };
        pm.Inactive.Add(higherFirst);
        pm.Inactive.Add(companion1);
        pm.Inactive.Add(null);
        pm.Inactive.Add(animal);
        pm.Inactive.Add(companion2);
        pm.Inactive.Add(companion3);
        pm.Inactive.Add(companion4);

        // Toggle OFF -> prefix returns true (delegates to vanilla) and does not modify Experience.
        Plugin.FixInactivePartyXp.Value = false;
        Assert(InvokePrefix(pm, 1000), "disabled toggle passes through to vanilla");
        Assert(companion1.Experience == 100 && higherFirst.Experience == 100, "disabled toggle does not alter XP");

        // Toggle ON -> every equal/lower inactive primary companion gets the exact same 900 XP,
        // even after a higher-level companion (which gets 500 XP). Non-primary is untouched.
        Plugin.FixInactivePartyXp.Value = true;
        Assert(!InvokePrefix(pm, 1000), "enabled toggle replaces vanilla method");
        Assert(higherFirst.Experience == 600, "higher-level companion receives 50% (500)");
        Assert(companion1.Experience == 1000, "1st equal-level companion receives full 90% (900), unaffected by higherFirst");
        Assert(companion2.Experience == 1000, "2nd companion receives full 90% (900), no compounding decay");
        Assert(companion3.Experience == 1000, "3rd companion receives full 90% (900), no compounding decay");
        Assert(companion4.Experience == 1000, "4th companion receives full 90% (900), no compounding decay");
        Assert(animal.Experience == 100, "non-primary member ignored");

        // Empty ExperienceTable.GameData -> safe no-op.
        ExperienceTable.GameData.ID = Guid.Empty;
        Assert(!InvokePrefix(pm, 1000), "empty ExperienceTable returns safely");
        Assert(companion1.Experience == 1000, "empty ExperienceTable adds no XP");

        // Null PlayerCharacter -> safe no-op.
        GameState.PlayerCharacter = null;
        Assert(!InvokePrefix(pm, 1000), "null player returns safely");
    }
}
'@
    [IO.File]::WriteAllText($harnessPath, $harnessCode)

    & $csc /nologo /target:exe /warn:4 /out:$exePath $harnessPath (Join-Path $root "src\InactivePartyXpFix.cs")
    if ($LASTEXITCODE -ne 0) { throw "Harness compilation failed with exit code $LASTEXITCODE" }

    & $exePath
    if ($LASTEXITCODE -ne 0) { throw "Harness execution failed with exit code $LASTEXITCODE" }
} finally {
    $tempDir.Delete($true)
}

if (-not $SkipGameCheck) {
    $managed = Join-Path $GameDir "PillarsOfEternityII_Data\Managed"
    $bepCore = Join-Path $root "vendor\BepInEx\BepInEx\core"
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $bepCore "0Harmony.dll"))
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $bepCore "BepInEx.dll"))
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $managed "UnityEngine.CoreModule.dll"))
    $asm = [Reflection.Assembly]::LoadFrom((Join-Path $managed "Assembly-CSharp.dll"))
    $plugin = [Reflection.Assembly]::LoadFrom((Join-Path $root "dist\PoE2PerfFix.dll"))

    $flags = [Reflection.BindingFlags]"Instance,NonPublic,Public"
    $target = $asm.GetType("Game.PartyManager", $true).GetMethod("AssignXPToInactiveParty", $flags)
    if ($null -eq $target) { throw "Game.PartyManager.AssignXPToInactiveParty not found" }
    $parms = $target.GetParameters()
    if ($parms.Length -ne 1 -or $parms[0].ParameterType -ne [int] -or $parms[0].Name -ne "xp") {
        throw "Unexpected AssignXPToInactiveParty signature"
    }

    $compute = $plugin.GetType("PoE2PerfFix.InactivePartyXpFix", $true).GetMethod("ComputeMemberXp", [Reflection.BindingFlags]"Static,NonPublic")
    if ($compute.Invoke($null, @(1000, 5, 5, 90, 50)) -ne 900) { throw "Compiled ComputeMemberXp failed (<= player)" }
    if ($compute.Invoke($null, @(1000, 6, 5, 90, 50)) -ne 500) { throw "Compiled ComputeMemberXp failed (> player)" }
}

Write-Host "PASS: InactivePartyXpFix applies uniform percentage to every inactive companion, supports live on/off toggle, and matches Assembly-CSharp.dll"
