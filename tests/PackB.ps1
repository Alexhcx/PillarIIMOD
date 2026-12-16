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

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("poe2_packb_test_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

$harnessCs = Join-Path $tmpDir "PackBHarness.cs"
$harnessExe = Join-Path $tmpDir "PackBHarness.exe"

@'
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Game;
using Game.UI;
using HarmonyLib;

static class PackBHarness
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
        Assembly gameAsm = Assembly.LoadFrom(System.IO.Path.Combine(managedDir, "Assembly-CSharp.dll"));
        Assembly pluginAsm = Assembly.LoadFrom(pluginPath);

        // 1. Version check (>= 1.6.0)
        Type tPlugin = pluginAsm.GetType("PoE2PerfFix.Plugin", true);
        string ver = (string)tPlugin.GetField("PluginVersion", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        Assert(new Version(ver) >= new Version(1, 6, 0), "Expected PluginVersion >= 1.6.0, got " + ver);

        // 2. DynamicMethod getters for all Pack B private fields
        Type tRef = pluginAsm.GetType("PoE2PerfFix.GameReflector", true);
        tRef.GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        MethodInfo createGetter = tRef.GetMethod("CreateFieldGetter", BindingFlags.Public | BindingFlags.Static);

        Assert(createGetter.MakeGenericMethod(typeof(UIStatusEffectBundleLine), typeof(StatusEffectBundle))
            .Invoke(null, new object[] { "m_bundle" }) != null, "m_bundle getter failed");
        Assert(createGetter.MakeGenericMethod(typeof(UIStatusEffectBundleLine), typeof(IAdvancedModeCapable))
            .Invoke(null, new object[] { "m_advancedModeParent" }) != null, "m_advancedModeParent getter failed");
        Assert(createGetter.MakeGenericMethod(typeof(UIPartyPortraitBar), typeof(UIPartyPortrait[]))
            .Invoke(null, new object[] { "m_Portraits" }) != null, "m_Portraits getter failed");
        Assert(createGetter.MakeGenericMethod(typeof(UIPartyPortraitBar), typeof(UIPartyPortrait))
            .Invoke(null, new object[] { "m_prevDragLeader" }) != null, "m_prevDragLeader getter failed");
        Assert(createGetter.MakeGenericMethod(typeof(UIPartyPortrait), typeof(PartyMember))
            .Invoke(null, new object[] { "m_partyMember" }) != null, "m_partyMember getter failed");

        // 3. Verify all Pack B Harmony target methods & private helpers exist
        BindingFlags anyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        BindingFlags anyStat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        Assert(typeof(UIStatusEffectBundleLine).GetMethod("OnyxUpdate", anyInst) != null, "UIStatusEffectBundleLine.OnyxUpdate missing");
        Assert(typeof(UIPartyPortraitBar).GetMethod("RefreshPortraits", anyInst) != null, "UIPartyPortraitBar.RefreshPortraits missing");
        Assert(typeof(UIPanel).GetMethod("OnyxLateUpdate", anyInst) != null, "UIPanel.OnyxLateUpdate missing");
        Assert(typeof(Game.Console).GetMethod("ProcessBatched", anyStat) != null, "Game.Console.ProcessBatched missing");
        Assert(typeof(Game.Console).GetField("m_MessageBuffer", anyStat) != null, "Game.Console.m_MessageBuffer missing");
        Assert(typeof(AbilityManager).GetMethod("OnyxUpdate", anyInst) != null, "AbilityManager.OnyxUpdate missing");
        Assert(typeof(GenericAbility).GetMethod("get_m_cooldownTimer", anyInst) != null, "GenericAbility.get_m_cooldownTimer missing");
        Assert(typeof(GenericAbility).GetMethod("get_m_perEncounterResetTimer", anyInst) != null, "GenericAbility.get_m_perEncounterResetTimer missing");

        // 4. Verify QuantizeDeciseconds behavior
        Type tUi = pluginAsm.GetType("PoE2PerfFix.UiAndAbilityPatches", true);
        MethodInfo quant = tUi.GetMethod("QuantizeDeciseconds", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
        Assert((int)quant.Invoke(null, new object[] { 0f }) == 0, "0f -> 0");
        Assert((int)quant.Invoke(null, new object[] { -1.5f }) == 0, "-1.5f -> 0");
        Assert((int)quant.Invoke(null, new object[] { 0.01f }) == 1, "0.01f -> 1");
        Assert((int)quant.Invoke(null, new object[] { 3.40f }) == 34, "3.40f -> 34");
        Assert((int)quant.Invoke(null, new object[] { 3.46f }) == 35, "3.46f -> 35");

        // 5. Verify UIPanel_OnyxLateUpdate_Transpiler actually replaces the Comparison<UIWidget> allocation in real IL
        MethodInfo uiPanelLate = typeof(UIPanel).GetMethod("OnyxLateUpdate", anyInst);
        List<CodeInstruction> orig = PatchProcessor.GetOriginalInstructions(uiPanelLate);
        MethodInfo transpiler = tUi.GetMethod("UIPanel_OnyxLateUpdate_Transpiler", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
        IEnumerable<CodeInstruction> outEnum = (IEnumerable<CodeInstruction>)transpiler.Invoke(null, new object[] { orig });
        List<CodeInstruction> patched = new List<CodeInstruction>(outEnum);

        ConstructorInfo compCtor = typeof(Comparison<UIWidget>).GetConstructor(new Type[] { typeof(object), typeof(IntPtr) });
        FieldInfo cachedField = tUi.GetField("CachedWidgetComparison", BindingFlags.Public | BindingFlags.Static);
        Assert(cachedField != null && cachedField.GetValue(null) != null, "CachedWidgetComparison must be non-null");

        int origNewComp = 0;
        foreach (CodeInstruction ci in orig)
            if (ci.opcode == OpCodes.Newobj && object.Equals(ci.operand, compCtor)) origNewComp++;
        int patchedNewComp = 0;
        int patchedLdsfld = 0;
        foreach (CodeInstruction ci in patched)
        {
            if (ci.opcode == OpCodes.Newobj && object.Equals(ci.operand, compCtor)) patchedNewComp++;
            if (ci.opcode == OpCodes.Ldsfld && object.Equals(ci.operand, cachedField)) patchedLdsfld++;
        }
        Assert(origNewComp == 1, "Expected 1 Comparison<UIWidget> allocation in original UIPanel.OnyxLateUpdate, got " + origNewComp);
        Assert(patchedNewComp == 0 && patchedLdsfld == 1,
            "Expected 0 allocations and 1 CachedWidgetComparison load after transpiler, got alloc=" + patchedNewComp + " ldsfld=" + patchedLdsfld);
        Assert(patched.Count == orig.Count - 2, "Expected instruction count reduced by 2");

        // 6. Verify OnyxProfiler.TakeLogSummary (Top8 + WorstBucket single-frame spike)
        Type tProf = pluginAsm.GetType("PoE2PerfFix.OnyxProfiler", true);
        tProf.GetProperty("Ready", BindingFlags.Public | BindingFlags.Static).SetValue(null, true, null);
        MethodInfo getOrCreate = tProf.GetMethod("GetOrCreateBucket", BindingFlags.NonPublic | BindingFlags.Static);
        object updMap = tProf.GetField("_updateStats", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        long oneMs = System.Diagnostics.Stopwatch.Frequency / 1000L;
        object b1 = getOrCreate.Invoke(null, new object[] { updMap, typeof(AIController), false });
        b1.GetType().GetField("LogTicks").SetValue(b1, 20L * oneMs);
        b1.GetType().GetField("LogMaxCallTicks").SetValue(b1, 3L * oneMs);
        b1.GetType().GetField("LogInstanceCalls").SetValue(b1, 1000L);
        object b2 = getOrCreate.Invoke(null, new object[] { updMap, typeof(VerletCloth), false });
        b2.GetType().GetField("LogTicks").SetValue(b2, 10L * oneMs);
        b2.GetType().GetField("LogMaxCallTicks").SetValue(b2, 42L * oneMs);
        b2.GetType().GetField("LogInstanceCalls").SetValue(b2, 120L);
        tProf.GetField("_logTotalUpdateTicks", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 30L * oneMs);
        tProf.GetField("_logMaxUpdateFrameTicks", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 45L * oneMs);
        tProf.GetField("_logUpdateFrames", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, 10);

        MethodInfo takeLog = tProf.GetMethod("TakeLogSummary", BindingFlags.Public | BindingFlags.Static);
        object[] logArgs = new object[] { "" };
        bool logOk = (bool)takeLog.Invoke(null, logArgs);
        string logStr = (string)logArgs[0];
        Assert(logOk, "TakeLogSummary should return true");
        Assert(logStr.Contains("WorstCall=VerletCloth[U] 42.00ms"), "Expected VerletCloth as WorstCall, got: " + logStr);
        Assert(logStr.Contains("AIController[U]=2.00ms"), "Expected AIController avg 2.00ms, got: " + logStr);
        System.Console.WriteLine("LogSummary: " + logStr);

        // 7. Verify v1.7.0 TownieScheduleManager.ClearTownies fix targets & prefab cache cap helpers
        Assert(new Version(ver) >= new Version(1, 7, 0), "Expected PluginVersion >= 1.7.0, got " + ver);
        Assert(createGetter.MakeGenericMethod(typeof(TownieScheduleManager), typeof(List<AIController>))
            .Invoke(null, new object[] { "m_activeTownies" }) != null, "TownieScheduleManager.m_activeTownies getter failed");
        Assert(typeof(TownieScheduleManager).GetMethod("ClearTownies", anyInst) != null, "TownieScheduleManager.ClearTownies missing");
        Assert(typeof(TownieScheduleManager).GetMethod("DeactivateTownie", anyInst) != null, "TownieScheduleManager.DeactivateTownie missing");
        Type tPerf = pluginAsm.GetType("PoE2PerfFix.PerfPatches", true);
        Assert(tPerf.GetMethod("GetPrefabCacheTotalCount", BindingFlags.Public | BindingFlags.Static) != null, "GetPrefabCacheTotalCount missing");
        Assert(tPerf.GetMethod("ClearResourcePrefabCaches", BindingFlags.Public | BindingFlags.Static) != null, "ClearResourcePrefabCaches missing");

        System.Console.WriteLine("UIPanel.OnyxLateUpdate transpiler verified: 1 alloc -> 0 allocs (ldsfld CachedWidgetComparison).");
        System.Console.WriteLine("PASS: All Pack B & v1.7.0 checks passed against real Assembly-CSharp.dll and compiled PoE2PerfFix.dll.");
        return 0;
    }
}
'@ | Set-Content -Path $harnessCs -Encoding UTF8

try {
    & $csc /nologo /target:exe /out:$harnessExe `
        "/r:$bepCore\0Harmony.dll" `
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
