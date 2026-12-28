# PoE2PerfFix  Copyright (C) 2026  Alexhcx
#     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
#     This is free software, and you are welcome to redistribute it
#     under certain conditions.

param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Pillars of Eternity II"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$managed = Join-Path $GameDir "PillarsOfEternityII_Data\Managed"
$bepCore = Join-Path $root "vendor\BepInEx\BepInEx\core"
$pluginDll = Join-Path $root "dist\PoE2PerfFix.dll"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path -LiteralPath $pluginDll)) {
    throw "Compiled plugin not found at $pluginDll. Run build.ps1 first."
}

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("poe2_packa_test_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

$harnessCs = Join-Path $tmpDir "PackAHarness.cs"
$harnessExe = Join-Path $tmpDir "PackAHarness.exe"

@'
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Game;
using Onyx;

static class PackAHarness
{
    static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception("ASSERT FAILED: " + msg);
    }

    static int Main(string[] args)
    {
        string managedDir = args[0];
        string bepCoreDir = args[1];
        string pluginPath = args[2];

        AppDomain.CurrentDomain.AssemblyResolve += delegate(object s, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            string p1 = System.IO.Path.Combine(managedDir, name);
            if (System.IO.File.Exists(p1)) return Assembly.LoadFrom(p1);
            string p2 = System.IO.Path.Combine(bepCoreDir, name);
            if (System.IO.File.Exists(p2)) return Assembly.LoadFrom(p2);
            return null;
        };

        return Run(managedDir, pluginPath);
    }

    static int Run(string managedDir, string pluginPath)
    {
        // Load Assembly-CSharp first so GameReflector finds it in AppDomain.
        Assembly gameAsm = Assembly.LoadFrom(System.IO.Path.Combine(managedDir, "Assembly-CSharp.dll"));
        Assembly pluginAsm = Assembly.LoadFrom(pluginPath);

        // 1. Version check (>= 1.5.0)
        Type tPlugin = pluginAsm.GetType("PoE2PerfFix.Plugin", true);
        string ver = (string)tPlugin.GetField("PluginVersion", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        Assert(new Version(ver) >= new Version(1, 5, 0), "Expected PluginVersion >= 1.5.0, got " + ver);

        // 2. GameReflector.Initialize() + Tier 3 discovery
        Type tRef = pluginAsm.GetType("PoE2PerfFix.GameReflector", true);
        tRef.GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

        Array staticEvents = (Array)tRef.GetField("StaticOnyxEvents", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        Assert(staticEvents != null && staticEvents.Length >= 50,
            "Expected >= 50 discovered static BaseOnyxEvent<T> fields, got " + (staticEvents != null ? staticEvents.Length : -1));
        System.Console.WriteLine("Discovered static BaseOnyxEvent<T> fields: " + staticEvents.Length);

        FieldInfo fGlossary = (FieldInfo)tRef.GetField("FieldGlossaryCachedResults", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        Assert(fGlossary != null, "FieldGlossaryCachedResults must resolve");
        FieldInfo fFading = (FieldInfo)tRef.GetField("FieldFadingEffects", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        Assert(fFading != null, "FieldFadingEffects must resolve");
        FieldInfo fCons = (FieldInfo)tRef.GetField("FieldConsumableItems", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        Assert(fCons != null, "FieldConsumableItems must resolve");

        // 3. DynamicMethod getters/setters on real Assembly-CSharp private fields
        MethodInfo createGetter = tRef.GetMethod("CreateFieldGetter", BindingFlags.Public | BindingFlags.Static);
        MethodInfo createSetter = tRef.GetMethod("CreateFieldSetter", BindingFlags.Public | BindingFlags.Static);

        object getNextLow = createGetter.MakeGenericMethod(typeof(ItemManager), typeof(GameDateTime))
            .Invoke(null, new object[] { "m_nextLowFrequencyUpdate" });
        object setNextLow = createSetter.MakeGenericMethod(typeof(ItemManager), typeof(GameDateTime))
            .Invoke(null, new object[] { "m_nextLowFrequencyUpdate" });
        Assert(getNextLow != null && setNextLow != null, "ItemManager.m_nextLowFrequencyUpdate getter/setter failed");

        object setLocked = createSetter.MakeGenericMethod(typeof(OnyxBehaviorManagerBase), typeof(bool))
            .Invoke(null, new object[] { "m_updateLocked" });
        object getUpdLists = createGetter.MakeGenericMethod(typeof(OnyxBehaviorManagerBase), typeof(List<List<OnyxBehavior>>))
            .Invoke(null, new object[] { "m_updateInstancesForIteration" });
        object getLateLists = createGetter.MakeGenericMethod(typeof(OnyxBehaviorManagerBase), typeof(List<List<OnyxBehavior>>))
            .Invoke(null, new object[] { "m_lateUpdateInstancesForIteration" });
        Assert(setLocked != null && getUpdLists != null && getLateLists != null,
            "OnyxBehaviorManagerBase DynamicMethod field accessors failed");

        // 4. Verify all Harmony patch targets exist with exact names & accessibility
        BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        BindingFlags anyStat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        Assert(typeof(VerletCloth).GetMethod("OnyxUpdate", anyInst) != null, "VerletCloth.OnyxUpdate missing");
        Assert(typeof(VerletCloth).GetField("m_meshFilter", anyInst) != null, "VerletCloth.m_meshFilter missing");
        Assert(typeof(Consumable).GetMethod("SetTrigger", anyInst) != null, "Consumable.SetTrigger missing");
        Assert(typeof(Consumable).GetMethod("PostLoad", anyInst) != null, "Consumable.PostLoad missing");
        Assert(typeof(Consumable).GetMethod("get_m_triggerTimer", anyInst) != null, "Consumable.get_m_triggerTimer missing");
        Assert(typeof(ItemManager).GetMethod("TrackConsumable", anyStat) != null, "ItemManager.TrackConsumable missing");
        Assert(typeof(ItemManager).GetMethod("OnyxUpdate", anyInst) != null, "ItemManager.OnyxUpdate missing");
        Assert(typeof(AttackBase).GetMethod("set_CurrentState", anyInst) != null, "AttackBase.set_CurrentState missing");
        Assert(typeof(AttackManager).GetMethod("OnyxUpdate", anyInst) != null, "AttackManager.OnyxUpdate missing");
        Assert(typeof(AttackManager).GetField("m_attacksToResolveDelayed", anyInst) != null, "AttackManager.m_attacksToResolveDelayed missing");
        Assert(typeof(OnyxBehaviorManagerBase).GetMethod("Update", anyInst) != null, "OnyxBehaviorManagerBase.Update missing");
        Assert(typeof(OnyxBehaviorManagerBase).GetMethod("LateUpdate", anyInst) != null, "OnyxBehaviorManagerBase.LateUpdate missing");
        Assert(typeof(OnyxBehaviorManagerBase).GetMethod("ProcessRegistrations", anyInst) != null, "OnyxBehaviorManagerBase.ProcessRegistrations missing");

        // 5. Verify HotPathPatches.IsActiveAttackState for all enum values
        Type tHot = pluginAsm.GetType("PoE2PerfFix.HotPathPatches", true);
        MethodInfo isAct = tHot.GetMethod("IsActiveAttackState", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
        Assert(!(bool)isAct.Invoke(null, new object[] { AttackBase.State.Idle }), "Idle must be inactive");
        Assert((bool)isAct.Invoke(null, new object[] { AttackBase.State.Entered }), "Entered must be active");
        Assert((bool)isAct.Invoke(null, new object[] { AttackBase.State.Independent }), "Independent must be active");
        Assert(!(bool)isAct.Invoke(null, new object[] { AttackBase.State.Interrupted }), "Interrupted must be inactive");
        Assert(!(bool)isAct.Invoke(null, new object[] { AttackBase.State.Completed }), "Completed must be inactive");

        // 6. Verify TrimGlossaryCache threshold behavior
        Type tPerf = pluginAsm.GetType("PoE2PerfFix.PerfPatches", true);
        MethodInfo trimGlos = tPerf.GetMethod("TrimGlossaryCache", BindingFlags.Public | BindingFlags.Static);
        IDictionary glosDict = (IDictionary)fGlossary.GetValue(null);
        Assert(glosDict != null, "Glossary.s_cachedResults must be initialized");
        glosDict.Clear();
        // Add 2 synthetic entries: non-forced trim should preserve (< 1500)
        Type keyType = gameAsm.GetType("Game.GlossaryCacheKey", true);
        ConstructorInfo keyCtor = keyType.GetConstructors()[0];
        Type paramType = keyCtor.GetParameters()[1].ParameterType;
        object paramDefault = paramType.GetField("ForAll", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        glosDict.Add(keyCtor.Invoke(new object[] { "alpha", paramDefault }), "alpha_res");
        glosDict.Add(keyCtor.Invoke(new object[] { "beta", paramDefault }), "beta_res");
        int clearedSoft = (int)trimGlos.Invoke(null, new object[] { false });
        Assert(clearedSoft == 0 && glosDict.Count == 2, "Soft trim should keep entries under threshold");
        int clearedForce = (int)trimGlos.Invoke(null, new object[] { true });
        Assert(clearedForce == 2 && glosDict.Count == 0, "Forced trim should clear entries");

        // 7. Verify OnyxProfiler Top-5 ranking math & window reset
        Type tProf = pluginAsm.GetType("PoE2PerfFix.OnyxProfiler", true);
        tProf.GetProperty("Ready", BindingFlags.Public | BindingFlags.Static).SetValue(null, true, null);
        tProf.GetField("Enabled", BindingFlags.Public | BindingFlags.Static).SetValue(null, true);
        MethodInfo getOrCreate = tProf.GetMethod("GetOrCreateBucket", BindingFlags.NonPublic | BindingFlags.Static);
        object updMap = tProf.GetField("_updateStats", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        object lateMap = tProf.GetField("_lateStats", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

        long oneMsTicks = Stopwatch.Frequency / 1000L;
        Type[] sampleTypes = new Type[] { typeof(VerletCloth), typeof(AIController), typeof(Mover), typeof(Faction), typeof(Stealth), typeof(ItemManager) };
        int[] sampleMs = new int[] { 5, 3, 2, 4, 1, 6 }; // expected top 5: ItemManager(6), VerletCloth(5), Faction(4), AIController(3), Mover(2)
        for (int i = 0; i < sampleTypes.Length; i++)
        {
            object b = getOrCreate.Invoke(null, new object[] { i == 0 ? lateMap : updMap, sampleTypes[i], i == 0 });
            b.GetType().GetField("Ticks").SetValue(b, sampleMs[i] * oneMsTicks * 10);
            b.GetType().GetField("InstanceCalls").SetValue(b, 20L * 10L);
        }
        tProf.GetField("_totalUpdateTicks", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 16L * oneMsTicks * 10L);
        tProf.GetField("_totalLateTicks", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 5L * oneMsTicks * 10L);
        tProf.GetField("_updateFrames", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 10);
        tProf.GetField("_lateFrames", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 10);

        MethodInfo takeSummary = tProf.GetMethod("TakeWindowSummary", BindingFlags.Public | BindingFlags.Static);
        object[] outArgs = new object[] { 0.0, 0.0, "", "" };
        bool ok = (bool)takeSummary.Invoke(null, outArgs);
        Assert(ok, "TakeWindowSummary should return true");
        double updMs = (double)outArgs[0];
        double lateMs = (double)outArgs[1];
        string line1 = (string)outArgs[2];
        string line2 = (string)outArgs[3];
        Assert(System.Math.Abs(updMs - 16.0) < 0.2, "Expected updMs ~16, got " + updMs);
        Assert(System.Math.Abs(lateMs - 5.0) < 0.2, "Expected lateMs ~5, got " + lateMs);
        Assert(line1.StartsWith("ItemManager[U]") && line1.Contains("VerletCloth[L]") && line1.Contains("Faction[U]"),
            "Unexpected Top1-3 ranking: " + line1);
        Assert(line2.Contains("AIController[U]") && line2.Contains("Mover[U]") && !line2.Contains("Stealth"),
            "Unexpected Top4-5 ranking: " + line2);

        System.Console.WriteLine("Top1-3: " + line1);
        System.Console.WriteLine("Top4-5: " + line2);
        System.Console.WriteLine("PASS: All Pack A checks passed against real Assembly-CSharp.dll and compiled PoE2PerfFix.dll.");
        return 0;
    }
}
'@ | Set-Content -Path $harnessCs -Encoding UTF8

try {
    & $csc /nologo /target:exe /out:$harnessExe `
        "/r:$managed\Assembly-CSharp.dll" `
        "/r:$managed\OEIFormats.dll" `
        "/r:$managed\UnityEngine.dll" `
        "/r:$managed\UnityEngine.CoreModule.dll" `
        $harnessCs
    if ($LASTEXITCODE -ne 0) { throw "Harness compile failed" }

    & $harnessExe $managed $bepCore $pluginDll
    if ($LASTEXITCODE -ne 0) { throw "Harness execution failed with exit code $LASTEXITCODE" }
}
finally {
    if (Test-Path -LiteralPath $tmpDir) {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
