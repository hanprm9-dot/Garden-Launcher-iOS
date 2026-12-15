#!/usr/bin/env python3
"""Exercise the actual Harmony discovery methods with a controlled assembly list.

Only assembly enumeration is replaced by a fixture seam, so late loading can be
tested without shipping Harmony or game binaries. --source accepts a baseline.
"""
import argparse
import os
from pathlib import Path
import re
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--source', type=Path, default=Path(__file__).resolve().parents[1] / 'ModGarden/SDVMobileControls/ModEntry.cs')
parser.add_argument('--dotnet', default=os.environ.get('DOTNET', 'dotnet'))
args = parser.parse_args()
source = args.source.read_text()


def method(name):
    match = re.search(r'^        (?:private|internal) static [^\n]+\b' + name + r'\([^\n]*\)\s*\{', source, re.M)
    if not match:
        raise ValueError('Missing method ' + name)
    pos = source.index('{', match.start()) + 1
    depth = 1
    while depth:
        depth += (source[pos] == '{') - (source[pos] == '}')
        pos += 1
    return source[match.start():pos].replace('AppDomain.CurrentDomain.GetAssemblies()', '_assemblies')


fixture = r'''
using System;
using System.Collections.Generic;
using System.Reflection;
static class Program {
    static bool _harmonyGetPatchInfoResolved;
    static MethodInfo _harmonyGetPatchInfoMethod;
    static PropertyInfo _harmonyPatchesOwnersProp;
    static readonly Dictionary<MethodBase, (long tickMs, bool patched)> _externalHarmonyPatchCache = new();
    static Assembly[] _assemblies = Array.Empty<Assembly>();
    static void Target() {}
    static int Main() {
        int failures=0;
        void Check(bool result, string label) { Console.WriteLine((result ? "PASS " : "FAIL ")+label); if(!result)failures++; }
        var target=typeof(Program).GetMethod("Target", BindingFlags.Static|BindingFlags.NonPublic);
        Check(!HasExternalHarmonyPatches(target), "Harmony absent before loading");
        _assemblies=new[]{typeof(HarmonyLib.Harmony).Assembly};
        _externalHarmonyPatchCache.Clear(); // simulate normal two-second result-cache expiry
        Check(HasExternalHarmonyPatches(target), "external patch discovered after late Harmony load");
        HarmonyLib.Harmony.Owners=new[]{"GardenLauncher.MobileControls.Patches", "SMAPI.Framework"};
        _externalHarmonyPatchCache.Clear();
        Check(!HasExternalHarmonyPatches(target), "internal-only patches do not disable mobile behavior");
        HarmonyLib.Harmony.Owners=new[]{"UnrelatedAuthor.CustomFishing"};
        _externalHarmonyPatchCache.Clear();
        Check(HasExternalHarmonyPatches(target), "arbitrary external owner recognized");
        Check(!HasExternalHarmonyPatches(null), "null method remains safe");
        Console.WriteLine($"{failures} failure(s)");return failures==0?0:1;
    }
    // ACTUAL_METHODS
}
namespace HarmonyLib {
    public class Patches { public IEnumerable<string> Owners {get;set;} }
    public static class Harmony {
        public static string[] Owners={"AnyAuthor.AnyMod"};
        public static Patches GetPatchInfo(MethodBase method) => new Patches { Owners=Owners };
    }
}
'''
fixture = fixture.replace('// ACTUAL_METHODS', '\n'.join(method(name) for name in ['IsInternalHarmonyOwner', 'HasExternalHarmonyPatches']))
with tempfile.TemporaryDirectory(prefix='garden-harmony-discovery-') as temp:
    root = Path(temp)
    (root / 'Test.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>')
    (root / 'Program.cs').write_text(fixture)
    raise SystemExit(subprocess.run([args.dotnet, 'run', '--project', str(root / 'Test.csproj'), '--nologo']).returncode)
