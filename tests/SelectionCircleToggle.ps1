# PoE2PerfFix  Copyright (C) 2026  Alexhcx
#     This program comes with ABSOLUTELY NO WARRANTY; for details type `show w'.
#     This is free software, and you are welcome to redistribute it
#     under certain conditions.

param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Pillars of Eternity II",
    [switch]$SkipGameLayoutCheck
)

# Exercises SelectionCircleToggle.cs directly with stubbed Unity/Game types (no Unity runtime needed)
# and verifies the reflected field/method layout against the installed Assembly-CSharp.dll.
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }

$tempDir = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ("poe2-rings-" + [guid]::NewGuid().ToString("N"))))
try {
    $harnessPath = Join-Path $tempDir.FullName "Harness.cs"
    $exePath = Join-Path $tempDir.FullName "Harness.exe"

    $harnessCode = @'
using System;
using System.Collections.Generic;
using System.Reflection;
using Game;
using PoE2PerfFix;
using UnityEngine;

namespace UnityEngine
{
    public class Object { }
    public class MonoBehaviour : Object { public bool enabled = true; }
    public class MeshRenderer : Object
    {
        public bool forceRenderingOff;
        public bool enabled = true;
    }
    public static class Input
    {
        public static bool pressed;
        public static bool GetKeyDown(int key)
        {
            bool hit = pressed && key == 11;
            pressed = false;
            return hit;
        }
    }
}

namespace Game
{
    public class SingletonBehavior<T> : MonoBehaviour { public static T s_instance; }
    public class PartyManager : SingletonBehavior<PartyManager>
    {
        public List<PartyMember> m_activePartyMembers = new List<PartyMember>();
        public List<PartyMember> m_selectedPartyMembers = new List<PartyMember>();
    }
    public class PartyMember : MonoBehaviour
    {
        public Faction Faction { get; set; }
        public PartyMember() { Faction = new Faction(); }
    }
    public class Faction : MonoBehaviour
    {
        public SelectionCircle m_selectionCircle = new SelectionCircle();
        public bool Hostile;
        public bool IsHostileToPlayer() { return Hostile; }
    }
    public class SelectionCircle : MonoBehaviour
    {
        public MeshRenderer m_Circle = new MeshRenderer();
        public MeshRenderer m_EngageRenderer = new MeshRenderer();
        public MeshRenderer m_FlankRenderer = new MeshRenderer();
    }
}

namespace PoE2PerfFix
{
    internal static class GameReflector
    {
        public static Assembly GameAssembly = typeof(PartyManager).Assembly;
    }
    internal class Entry<T> { public T Value; }
    internal static class Plugin
    {
        public static Entry<int> ToggleSelectionCirclesKey = new Entry<int> { Value = 11 };
        public static Entry<bool> HideSelectionCircles = new Entry<bool>();
        public static Logger Log = new Logger();
        public class Logger
        {
            public void LogWarning(string message) { throw new Exception(message); }
        }
    }
}

internal static class TestRunner
{
    private static readonly SelectionCircleToggle Toggle = new SelectionCircleToggle();

    private static void Call(string method)
    {
        Toggle.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Toggle, null);
    }

    private static void Frame(bool pressToggle = false)
    {
        Input.pressed = pressToggle;
        Call("LateUpdate");
    }

    private static void Assert(bool condition, string scenario)
    {
        if (!condition) throw new Exception("Assertion failed: " + scenario);
    }

    private static void Main()
    {
        Call("Awake");
        Assert(Toggle.enabled, "Awake succeeded");
        Frame();

        PartyManager party = PartyManager.s_instance = new PartyManager();
        PartyMember watcher = new PartyMember();
        PartyMember eder = new PartyMember();
        PartyMember bear = new PartyMember();
        PartyMember alreadyOff = new PartyMember();
        Faction enemy = new Faction { Hostile = true };

        MeshRenderer watcherRing = watcher.Faction.m_selectionCircle.m_Circle;
        MeshRenderer ederRing = eder.Faction.m_selectionCircle.m_Circle;
        MeshRenderer bearRing = bear.Faction.m_selectionCircle.m_Circle;
        MeshRenderer alreadyOffRing = alreadyOff.Faction.m_selectionCircle.m_Circle;
        MeshRenderer enemyRing = enemy.m_selectionCircle.m_Circle;
        alreadyOffRing.forceRenderingOff = true;

        party.m_activePartyMembers.Add(watcher);
        party.m_activePartyMembers.Add(eder);
        party.m_activePartyMembers.Add(bear);
        party.m_activePartyMembers.Add(alreadyOff);

        // All selected, toggle still OFF by default.
        party.m_selectedPartyMembers.Add(watcher);
        party.m_selectedPartyMembers.Add(eder);
        party.m_selectedPartyMembers.Add(bear);
        Frame();
        Assert(!watcherRing.forceRenderingOff && !ederRing.forceRenderingOff && !bearRing.forceRenderingOff && !enemyRing.forceRenderingOff,
            "default off leaves rings visible");

        // Toggle F11 ON with all selected -> all active party rings hidden, combat meshes and enemy untouched.
        Frame(true);
        Assert(watcherRing.forceRenderingOff && ederRing.forceRenderingOff && bearRing.forceRenderingOff,
            "all active party rings hidden when all selected");
        Assert(watcherRing.enabled && !watcher.Faction.m_selectionCircle.m_EngageRenderer.forceRenderingOff &&
            !watcher.Faction.m_selectionCircle.m_FlankRenderer.forceRenderingOff && !enemyRing.forceRenderingOff,
            "combat meshes and enemy untouched");

        // Select ONLY ONE main character -> unselected companion and animal companion MUST STAY HIDDEN.
        party.m_selectedPartyMembers.Clear();
        party.m_selectedPartyMembers.Add(watcher);
        Frame();
        Assert(watcherRing.forceRenderingOff && ederRing.forceRenderingOff && bearRing.forceRenderingOff,
            "single main character selected still hides unselected companions and animal companion");

        // Select ONLY a companion -> Watcher and other companions MUST STAY HIDDEN.
        party.m_selectedPartyMembers.Clear();
        party.m_selectedPartyMembers.Add(eder);
        Frame();
        Assert(watcherRing.forceRenderingOff && ederRing.forceRenderingOff && bearRing.forceRenderingOff,
            "single companion selected still hides main character and other companions");

        // Companion gets charmed/dominated (hostile) -> ring restored so hostile indicator is visible.
        eder.Faction.Hostile = true;
        party.m_selectedPartyMembers.Remove(eder);
        Frame();
        Assert(watcherRing.forceRenderingOff && !ederRing.forceRenderingOff && bearRing.forceRenderingOff,
            "charmed/hostile party member restores its ring");

        // Charm wears off -> ring hidden again automatically.
        eder.Faction.Hostile = false;
        Frame();
        Assert(ederRing.forceRenderingOff, "friendly again hides ring");

        // Companion leaves active party -> ring restored.
        party.m_activePartyMembers.Remove(bear);
        Frame();
        Assert(!bearRing.forceRenderingOff && watcherRing.forceRenderingOff && ederRing.forceRenderingOff,
            "removed companion restores its ring");

        // SelectionCircle component replaced on active companion -> old ring restored, new ring hidden.
        eder.Faction.m_selectionCircle = new SelectionCircle();
        MeshRenderer newEderRing = eder.Faction.m_selectionCircle.m_Circle;
        Frame();
        Assert(!ederRing.forceRenderingOff && newEderRing.forceRenderingOff,
            "replaced selection circle restores old ring and hides new ring");

        // PartyManager torn down on scene unload -> rings restored, externally hidden ring untouched.
        PartyManager.s_instance = null;
        Frame();
        Assert(!watcherRing.forceRenderingOff && !newEderRing.forceRenderingOff && alreadyOffRing.forceRenderingOff,
            "scene unload restores hidden rings without touching pre-existing forceRenderingOff");

        // Re-enter scene, hide again, then toggle F11 OFF -> all hidden rings restored.
        PartyManager.s_instance = party;
        Frame();
        Assert(watcherRing.forceRenderingOff && newEderRing.forceRenderingOff, "re-hides after scene load");
        Frame(true);
        Assert(!watcherRing.forceRenderingOff && !newEderRing.forceRenderingOff && alreadyOffRing.forceRenderingOff,
            "toggle off restores all hidden rings");

        // Toggle back ON, then OnDisable -> restores cleanly.
        Frame(true);
        Assert(watcherRing.forceRenderingOff && newEderRing.forceRenderingOff, "re-toggled on");
        Call("OnDisable");
        Assert(!watcherRing.forceRenderingOff && !newEderRing.forceRenderingOff && alreadyOffRing.forceRenderingOff,
            "OnDisable restores all hidden rings");
    }
}
'@
    [IO.File]::WriteAllText($harnessPath, $harnessCode)

    & $csc /nologo /target:exe /warn:4 /out:$exePath $harnessPath (Join-Path $root "src\SelectionCircleToggle.cs")
    if ($LASTEXITCODE -ne 0) { throw "Harness compilation failed with exit code $LASTEXITCODE" }

    & $exePath
    if ($LASTEXITCODE -ne 0) { throw "Harness execution failed with exit code $LASTEXITCODE" }
} finally {
    $tempDir.Delete($true)
}

if (-not $SkipGameLayoutCheck) {
    $managed = Join-Path $GameDir "PillarsOfEternityII_Data\Managed"
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $managed "UnityEngine.CoreModule.dll"))
    $asm = [Reflection.Assembly]::LoadFrom((Join-Path $managed "Assembly-CSharp.dll"))
    $flags = [Reflection.BindingFlags]"Instance,NonPublic,Public"
    $party = $asm.GetType("Game.PartyManager", $true)
    $faction = $asm.GetType("Game.Faction", $true)

    $fields = @(
        $party.BaseType.GetField("s_instance", [Reflection.BindingFlags]"Static,NonPublic,Public"),
        $party.GetField("m_activePartyMembers", $flags),
        $party.GetField("m_selectedPartyMembers", $flags),
        $asm.GetType("Game.PartyMember", $true).GetField("<Faction>k__BackingField", $flags),
        $faction.GetField("m_selectionCircle", $flags),
        $asm.GetType("Game.SelectionCircle", $true).GetField("m_Circle", $flags)
    )
    if ($fields -contains $null) { throw "One or more required fields missing from Assembly-CSharp.dll" }
    $isHostile = $faction.GetMethod("IsHostileToPlayer", $flags, $null, [Type]::EmptyTypes, $null)
    if ($null -eq $isHostile -or $isHostile.ReturnType -ne [bool]) {
        throw "Game.Faction.IsHostileToPlayer() missing or unexpected return type"
    }
}

Write-Host "PASS: SelectionCircleToggle hides all active party/companion rings when 1 or all are selected, preserves hostile/enemy rings, and restores cleanly"
