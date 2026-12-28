using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace PatchHarmonyV3
{
    internal static class Program
    {
        static int Main(string[] args)
        {
            string baseIpa = args.Length > 0 ? args[0] : "/home/antigravity/SV/SVE-iOS/Stardew-Valley-Base-Clean-UI.ipa";
            string cleanUiDir = args.Length > 1 ? args[1] : "/home/antigravity/SV/TEMP/sdv-clean-ui";
            string outDir = args.Length > 2 ? args[2] : cleanUiDir;

            Directory.CreateDirectory(outDir);
            Console.WriteLine($"[patch_harmony_v3] Base IPA   : {baseIpa}");
            Console.WriteLine($"[patch_harmony_v3] Clean UI   : {cleanUiDir}");
            Console.WriteLine($"[patch_harmony_v3] Output Dir : {outDir}");

            byte[] realHarmonyBytes;
            byte[] realMonoModBytes;
            using (var zip = ZipFile.OpenRead(baseIpa))
            {
                realHarmonyBytes = ReadZipEntry(zip, "Payload/SDViOS.app/BundledGame/smapi-internal/0Harmony.dll");
                realMonoModBytes = ReadZipEntry(zip, "Payload/SDViOS.app/BundledGame/smapi-internal/MonoMod.Common.dll");
            }

            string outMonoMod  = Path.Combine(outDir, "v3-MonoMod.Common.dll");
            string outHarmony  = Path.Combine(outDir, "v3-0Harmony.dll");
            string outTouch    = Path.Combine(outDir, "v3-touch.dll");
            string outHost     = Path.Combine(outDir, "v3-host.dll");
            string outMonoGame = Path.Combine(outDir, "v3-monogame.dll");

            // Extract resolver search directory containing real SMAPI internals + clean-ui DLLs
            string tmpResolverDir = Path.Combine(Path.GetTempPath(), "garden_v3_cecil_refs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpResolverDir);
            try
            {
                using (var zip = ZipFile.OpenRead(baseIpa))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (entry.FullName.StartsWith("Payload/SDViOS.app/BundledGame/smapi-internal/") && entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        {
                            using var s = entry.Open();
                            using var fs = File.Create(Path.Combine(tmpResolverDir, entry.Name));
                            s.CopyTo(fs);
                        }
                        else if (entry.FullName.StartsWith("Payload/SDViOS.app/") && entry.FullName.Count(c => c == '/') == 2 && entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        {
                            string dst = Path.Combine(tmpResolverDir, entry.Name);
                            if (!File.Exists(dst))
                            {
                                using var s = entry.Open();
                                using var fs = File.Create(dst);
                                s.CopyTo(fs);
                            }
                        }
                    }
                }
                if (Directory.Exists("/home/antigravity/SV/TEMP/sdv-refs"))
                {
                    foreach (var f in Directory.GetFiles("/home/antigravity/SV/TEMP/sdv-refs", "*.dll"))
                    {
                        string dst = Path.Combine(tmpResolverDir, Path.GetFileName(f));
                        if (!File.Exists(dst)) File.Copy(f, dst);
                    }
                }

                // 1. Patch MonoMod.Common.dll -> v3-MonoMod.Common.dll
                PatchMonoModCommon(realMonoModBytes, outMonoMod, tmpResolverDir, cleanUiDir);

                // 2. Patch 0Harmony.dll -> v3-0Harmony.dll
                PatchZeroHarmony(realHarmonyBytes, outHarmony, tmpResolverDir, cleanUiDir);

                // 3. Neutralize all dormant Harmony patches + preserve SpaceCore monsters in v7-touch.dll -> v3-touch.dll
                string srcTouch = Path.Combine(cleanUiDir, "v7-touch.dll");
                PatchTouchControls(srcTouch, outTouch, tmpResolverDir, cleanUiDir);

                // 4. Patch host DLL (SafeDetourRuntimePlatform, EnsureHarmonyPatched, VKM guard, embedded resources) -> v3-host.dll
                string srcHost = Path.Combine(cleanUiDir, "v7-host.dll");
                PatchHostResources(srcHost, outHost, File.ReadAllBytes(outHarmony), File.ReadAllBytes(outTouch), tmpResolverDir, cleanUiDir);

                // 5. Patch MonoGame OggStreamSoundEffect with real native stb_vorbis decoding -> v3-monogame.dll
                string srcMonoGame = Path.Combine(cleanUiDir, "v7-monogame.dll");
                PatchMonoGame(srcMonoGame, outMonoGame, tmpResolverDir, cleanUiDir);

                // 6. Strict post-patch verification of all 5 assemblies (including 100% Static Registrar token preservation + Mono visibility parity!)
                VerifyAll(outMonoMod, outHarmony, outTouch, outHost, srcHost, outMonoGame, srcMonoGame, tmpResolverDir, cleanUiDir);
            }
            finally
            {
                try { Directory.Delete(tmpResolverDir, true); } catch { }
            }

            Console.WriteLine("[patch_harmony_v3] ALL 5 ASSEMBLIES PATCHED & VERIFIED SUCCESSFULLY!");
            return 0;
        }

        private static byte[] ReadZipEntry(ZipArchive zip, string path)
        {
            var e = zip.GetEntry(path) ?? throw new FileNotFoundException($"Missing zip entry: {path}");
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        private static DefaultAssemblyResolver MakeResolver(params string[] dirs)
        {
            var r = new DefaultAssemblyResolver();
            foreach (var d in dirs)
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d))
                    r.AddSearchDirectory(d);
            return r;
        }

        private static void PatchMonoModCommon(byte[] srcBytes, string outPath, params string[] searchDirs)
        {
            Console.WriteLine("[1/4] Patching MonoMod.Common.dll -> v3-MonoMod.Common.dll...");
            var rp = new ReaderParameters { AssemblyResolver = MakeResolver(searchDirs) };
            using var asm = AssemblyDefinition.ReadAssembly(new MemoryStream(srcBytes), rp);
            var mod = asm.MainModule;

            // 1a. DetourRuntimeILPlatform..ctor: keep PinnedMethods, PinnedHandles, Object..ctor(), remove native _HookSelftest!
            var ilPlat = mod.GetType("MonoMod.RuntimeDetour.Platforms.DetourRuntimeILPlatform")
                ?? throw new Exception("Missing DetourRuntimeILPlatform");
            var ctor = ilPlat.Methods.First(m => m.Name == ".ctor");
            {
                var ins = ctor.Body.Instructions;
                int objCtorIdx = -1;
                for (int i = 0; i < ins.Count; i++)
                {
                    if (ins[i].OpCode == OpCodes.Call && ins[i].Operand is MethodReference mr &&
                        mr.DeclaringType.FullName == "System.Object" && mr.Name == ".ctor")
                    {
                        objCtorIdx = i;
                        break;
                    }
                }
                if (objCtorIdx < 0) throw new Exception("Could not find Object..ctor in DetourRuntimeILPlatform..ctor");
                while (ins.Count > objCtorIdx + 1)
                    ins.RemoveAt(ins.Count - 1);
                ctor.Body.ExceptionHandlers.Clear();
                ctor.Body.Variables.Clear();
                ins.Add(Instruction.Create(OpCodes.Ret));
                Console.WriteLine($"  - Stripped native _HookSelftest from DetourRuntimeILPlatform..ctor (kept {ins.Count} IL instructions).");
            }

            // 1b. DetourRuntimeMonoPlatform..cctor: fix .NET 8 Mono DynamicMethod field name "mhandle" -> "_mhandle"
            var monoPlat = mod.GetType("MonoMod.RuntimeDetour.Platforms.DetourRuntimeMonoPlatform")
                ?? throw new Exception("Missing DetourRuntimeMonoPlatform");
            var monoCctor = monoPlat.Methods.First(m => m.Name == ".cctor");
            int renamed = 0;
            foreach (var i in monoCctor.Body.Instructions)
            {
                if (i.OpCode == OpCodes.Ldstr && (string)i.Operand == "mhandle")
                {
                    i.Operand = "_mhandle";
                    renamed++;
                }
            }
            if (renamed != 1) throw new Exception($"Expected 1 'mhandle' ldstr in DetourRuntimeMonoPlatform..cctor, found {renamed}");
            Console.WriteLine("  - Fixed DetourRuntimeMonoPlatform..cctor DynamicMethod field: \"mhandle\" -> \"_mhandle\".");

            // 1c. DetourRuntimeMonoPlatform.DisableInlining: safe no-op (inlining controlled cleanly in native Mono runtime)
            var disInl = monoPlat.Methods.First(m => m.Name == "DisableInlining");
            ReplaceWithRet(disInl);
            Console.WriteLine("  - Replaced DetourRuntimeMonoPlatform.DisableInlining with safe no-op.");

            // 1d. DetourRuntimeILPlatform.GetFunctionPointer(MethodBase, RuntimeMethodHandle) -> return handle.Value
            //     (unique MonoMethod* key for HarmonySharedState without invoking JIT/native GetFunctionPointer!)
            var getFp = ilPlat.Methods.First(m => m.Name == "GetFunctionPointer" && m.Parameters.Count == 2);
            {
                var rmhType = getFp.Parameters[1].ParameterType;
                var getValueRef = new MethodReference("get_Value", mod.TypeSystem.IntPtr, rmhType)
                {
                    HasThis = true
                };
                getFp.Body.ExceptionHandlers.Clear();
                getFp.Body.Variables.Clear();
                getFp.Body.Instructions.Clear();
                var il = getFp.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarga, getFp.Parameters[1]);
                il.Emit(OpCodes.Call, getValueRef);
                il.Emit(OpCodes.Ret);
                Console.WriteLine("  - Patched DetourRuntimeILPlatform.GetFunctionPointer -> handle.Value (0% JIT safe, zero CoreLib leak).");
            }

            // 1e. DetourRuntimeILPlatform.PrepareMethod (both overloads) -> safe no-op (native sdv_harmony_detour prepares directly)
            int prepCnt = 0;
            foreach (var pm in ilPlat.Methods.Where(m => m.Name == "PrepareMethod"))
            {
                ReplaceWithRet(pm);
                prepCnt++;
            }
            if (prepCnt < 2) throw new Exception($"Expected >=2 PrepareMethod overloads, found {prepCnt}");
            Console.WriteLine($"  - Patched {prepCnt} DetourRuntimeILPlatform.PrepareMethod overloads to safe no-op.");

            // 1f. MonoMod.Utils.Extensions.Clone(ParameterDefinition):
            //     CRITICAL v3.0.1 FIX for SIGABRT (`mono_class_from_mono_type_internal: implement me 0x00`)!
            //     DynamicMethodDefinition.Reload copies ParameterAttributes.HasDefault (0x1000) without setting
            //     ParameterDefinition.Constant, emitting a dangling HasDefault flag with NO Constant table row.
            //     Mono's param_objects_construct aborts when MethodBase.GetParameters() reads const_type=0x00.
            //     Strip HasDefault (0x1000) whenever !param.HasConstant!
            var extType = mod.GetType("MonoMod.Utils.Extensions")
                ?? throw new Exception("Missing MonoMod.Utils.Extensions");
            var cloneParam = extType.Methods.First(m =>
                m.Name == "Clone" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "ParameterDefinition");
            {
                var ins = cloneParam.Body.Instructions;
                var getAttrsIns = ins.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference mr &&
                    mr.Name == "get_Attributes" && mr.DeclaringType.Name == "ParameterDefinition")
                    ?? throw new Exception("Could not find ParameterDefinition::get_Attributes in Extensions.Clone");
                var getHasConstRef = ins.Select(i => i.Operand as MethodReference).FirstOrDefault(mr =>
                    mr != null && mr.Name == "get_HasConstant" && mr.DeclaringType.Name == "ParameterDefinition")
                    ?? throw new Exception("Could not find ParameterDefinition::get_HasConstant in Extensions.Clone");

                var il = cloneParam.Body.GetILProcessor();
                var nextIns = getAttrsIns.Next ?? throw new Exception("Unexpected end of Clone(ParameterDefinition)");
                // Stack currently has [paramName, paramAttrs]. If !param.HasConstant, mask off HasDefault (0x1000).
                il.InsertAfter(getAttrsIns, il.Create(OpCodes.And));
                il.InsertAfter(getAttrsIns, il.Create(OpCodes.Ldc_I4, ~0x1000));
                il.InsertAfter(getAttrsIns, il.Create(OpCodes.Brtrue_S, nextIns));
                il.InsertAfter(getAttrsIns, il.Create(OpCodes.Callvirt, getHasConstRef));
                il.InsertAfter(getAttrsIns, il.Create(OpCodes.Ldarg_0));
                Console.WriteLine("  - Fixed Extensions.Clone(ParameterDefinition): strip dangling ParameterAttributes.HasDefault when !HasConstant (fixes Mono SIGABRT).");
            }

            // 1g. MonoMod.Utils.DMDCecilGenerator._Generate:
            //     CRITICAL v3.0.1 FIX for Mono 8.0.33 `class.c` _can_access_member Family (protected) bug on 0% JIT & JIT!
            //     Mono's _can_access_member checks _is_valid_family_access() WITHOUT checking IgnoresAccessChecksTo.
            //     Make the generated `DMD<...>` type `public abstract class` inheriting from `orig.DeclaringType`
            //     (or nearest visible non-sealed non-generic reference ancestor) so all `protected` methods on `this`/base
            //     pass `_is_valid_family_access` natively on BOTH 0% JIT and ARM64 JIT!
            var dmdCecilType = mod.GetType("MonoMod.Utils.DMDCecilGenerator")
                ?? throw new Exception("Missing MonoMod.Utils.DMDCecilGenerator");
            var genMethod = dmdCecilType.Methods.First(m => m.Name == "_Generate");
            {
                var coreScope = mod.TypeSystem.CoreLibrary;
                var cecilScope = mod.AssemblyReferences.First(a => a.Name == "Mono.Cecil");
                var collScope = mod.AssemblyReferences.First(a => a.Name == "System.Collections");

                TypeReference RefIn(IMetadataScope scope, string ns, string name, bool isVal = false)
                    => new TypeReference(ns, name, mod, scope, isVal);
                MethodReference MRef(TypeReference decl, string name, TypeReference ret, bool hasThis, params TypeReference[] ps)
                {
                    var mr = new MethodReference(name, ret, decl) { HasThis = hasThis };
                    foreach (var pt in ps) mr.Parameters.Add(new ParameterDefinition(pt));
                    return mr;
                }

                var tVoid = mod.TypeSystem.Void;
                var tBool = mod.TypeSystem.Boolean;
                var tInt32 = mod.TypeSystem.Int32;
                var tString = mod.TypeSystem.String;
                var tObject = mod.TypeSystem.Object;
                var tType = RefIn(coreScope, "System", "Type");
                var tMethodBase = RefIn(coreScope, "System.Reflection", "MethodBase");
                var tAssembly = RefIn(coreScope, "System.Reflection", "Assembly");
                var tAssemblyName = RefIn(coreScope, "System.Reflection", "AssemblyName");
                var tException = RefIn(coreScope, "System", "Exception");

                // Reuse exact Cecil & MonoMod types already referenced in _Generate
                var tDmd = genMethod.Parameters[0].ParameterType;
                var dmdTypeDef = mod.GetType("MonoMod.Utils.DynamicMethodDefinition")
                    ?? throw new Exception("Missing MonoMod.Utils.DynamicMethodDefinition");
                var fGardenDeclType = new FieldDefinition("GardenDeclaringType", FieldAttributes.Public, tType);
                dmdTypeDef.Fields.Add(fGardenDeclType);

                var tTypeDef = genMethod.Body.Variables[1].VariableType; // Mono.Cecil.TypeDefinition
                var tHashSetStr = genMethod.Body.Variables[3].VariableType; // System.Collections.Generic.HashSet`1<string>
                var dispClass = genMethod.Body.Variables[0].VariableType.Resolve();
                var fDispModule = dispClass.Fields.First(f => f.Name == "module");
                var tModDef = fDispModule.FieldType; // Mono.Cecil.ModuleDefinition
                var tTypeRef = RefIn(cecilScope, "Mono.Cecil", "TypeReference");
                var tTypeAttrs = RefIn(cecilScope, "Mono.Cecil", "TypeAttributes", true);
                var tTypeSystem = RefIn(cecilScope, "Mono.Cecil", "TypeSystem");
                var tAsmDef = RefIn(cecilScope, "Mono.Cecil", "AssemblyDefinition");
                var tMethodRef = RefIn(cecilScope, "Mono.Cecil", "MethodReference");
                var tCustAttr = RefIn(cecilScope, "Mono.Cecil", "CustomAttribute");
                var tCustAttrArg = RefIn(cecilScope, "Mono.Cecil", "CustomAttributeArgument", true);
                var tColOpen = new TypeReference("Mono.Collections.Generic", "Collection`1", mod, cecilScope, false);
                tColOpen.GenericParameters.Add(new GenericParameter("T", tColOpen));
                var tColCustAttr = new GenericInstanceType(tColOpen);
                tColCustAttr.GenericArguments.Add(tCustAttr);
                var tColCustAttrArg = new GenericInstanceType(tColOpen);
                tColCustAttrArg.GenericArguments.Add(tCustAttrArg);

                var mOrigMethod = MRef(tDmd, "get_OriginalMethod", tMethodBase, true);
                var mDeclType = MRef(tMethodBase, "get_DeclaringType", tType, true);
                var mTypeFullName = MRef(tType, "get_FullName", tString, true);
                var mTypeBaseType = MRef(tType, "get_BaseType", tType, true);
                var mTypeIsInterface = MRef(tType, "get_IsInterface", tBool, true);
                var mTypeIsValueType = MRef(tType, "get_IsValueType", tBool, true);
                var mTypeIsSealed = MRef(tType, "get_IsSealed", tBool, true);
                var mTypeIsGenericType = MRef(tType, "get_IsGenericType", tBool, true);
                var mTypeContainsGP = MRef(tType, "get_ContainsGenericParameters", tBool, true);
                var mTypeIsArray = MRef(tType, "get_IsArray", tBool, true);
                var mTypeIsByRef = MRef(tType, "get_IsByRef", tBool, true);
                var mTypeIsPointer = MRef(tType, "get_IsPointer", tBool, true);
                var mTypeIsVisible = MRef(tType, "get_IsVisible", tBool, true);
                var mTypeAssembly = MRef(tType, "get_Assembly", tAssembly, true);
                var mAsmGetName = MRef(tAssembly, "GetName", tAssemblyName, true);
                var mAsmNameGetName = MRef(tAssemblyName, "get_Name", tString, true);
                var mStrEq = MRef(tString, "op_Equality", tBool, false, tString, tString);
                var mStrIsNullOrEmpty = MRef(tString, "IsNullOrEmpty", tBool, false, tString);

                var mModImportType = MRef(tModDef, "ImportReference", tTypeRef, true, tType);
                var mModImportMethod = MRef(tModDef, "ImportReference", tMethodRef, true, tMethodBase);
                var mModGetTypeSystem = MRef(tModDef, "get_TypeSystem", tTypeSystem, true);
                var mTsGetString = MRef(tTypeSystem, "get_String", tTypeRef, true);
                var mModGetAsm = MRef(tModDef, "get_Assembly", tAsmDef, true);
                var mAsmGetCAs = MRef(tAsmDef, "get_CustomAttributes", tColCustAttr, true);
                var mTypeDefSetBase = MRef(tTypeDef, "set_BaseType", tVoid, true, tTypeRef);
                var mTypeDefGetAttrs = MRef(tTypeDef, "get_Attributes", tTypeAttrs, true);
                var mTypeDefSetAttrs = MRef(tTypeDef, "set_Attributes", tVoid, true, tTypeAttrs);
                var mCaCtor = MRef(tCustAttr, ".ctor", tVoid, true, tMethodRef);
                var mCaGetArgs = MRef(tCustAttr, "get_ConstructorArguments", tColCustAttrArg, true);
                var mCaArgCtor = MRef(tCustAttrArg, ".ctor", tVoid, true, tTypeRef, tObject);

                var mColCaAdd = new MethodReference("Add", tVoid, tColCustAttr) { HasThis = true };
                mColCaAdd.Parameters.Add(new ParameterDefinition(tColOpen.GenericParameters[0]));
                var mColArgAdd = new MethodReference("Add", tVoid, tColCustAttrArg) { HasThis = true };
                mColArgAdd.Parameters.Add(new ParameterDefinition(tColOpen.GenericParameters[0]));

                var hashSetContainsRef = genMethod.Body.Instructions
                    .Select(i => i.Operand as MethodReference)
                    .First(mr => mr != null && mr.Name == "Contains" && mr.DeclaringType.Name.StartsWith("HashSet"));
                var hashSetAddRef = genMethod.Body.Instructions
                    .Select(i => i.Operand as MethodReference)
                    .First(mr => mr != null && mr.Name == "Add" && mr.DeclaringType.Name.StartsWith("HashSet"));
                var fIgnoresAccessChecksCtor = genMethod.Body.Instructions
                    .Select(i => i.Operand as FieldReference)
                    .First(fr => fr != null && fr.Name == "c_IgnoresAccessChecksToAttribute");

                // static void ConfigureDmdType(TypeDefinition typeDef, DynamicMethodDefinition dmd, ModuleDefinition module, HashSet<string> accessChecksIgnored)
                var mCfg = new MethodDefinition(
                    "ConfigureDmdType",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mCfg.Parameters.Add(new ParameterDefinition("typeDef", ParameterAttributes.None, tTypeDef));
                mCfg.Parameters.Add(new ParameterDefinition("dmd", ParameterAttributes.None, tDmd));
                mCfg.Parameters.Add(new ParameterDefinition("module", ParameterAttributes.None, tModDef));
                mCfg.Parameters.Add(new ParameterDefinition("accessChecksIgnored", ParameterAttributes.None, tHashSetStr));

                var vOrig = new VariableDefinition(tMethodBase);
                var vType = new VariableDefinition(tType);
                var vFullName = new VariableDefinition(tString);
                var vBaseRef = new VariableDefinition(tTypeRef);
                var vAsm = new VariableDefinition(tAssembly);
                var vAsmNameObj = new VariableDefinition(tAssemblyName);
                var vAsmName = new VariableDefinition(tString);
                var vCa = new VariableDefinition(tCustAttr);
                mCfg.Body.Variables.Add(vOrig);
                mCfg.Body.Variables.Add(vType);
                mCfg.Body.Variables.Add(vFullName);
                mCfg.Body.Variables.Add(vBaseRef);
                mCfg.Body.Variables.Add(vAsm);
                mCfg.Body.Variables.Add(vAsmNameObj);
                mCfg.Body.Variables.Add(vAsmName);
                mCfg.Body.Variables.Add(vCa);
                mCfg.Body.InitLocals = true;

                {
                    var il = mCfg.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ret);
                    var catchStart = il.Create(OpCodes.Pop);
                    var lblLeaveEnd = il.Create(OpCodes.Leave, endRet);

                    var tryStart = il.Create(OpCodes.Ldarg_0);
                    il.Append(tryStart);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // t = dmd.OriginalMethod?.DeclaringType ?? dmd.GardenDeclaringType;
                    var lblCheckGardenType = il.Create(OpCodes.Ldloc, vType);
                    var lblLoop = il.Create(OpCodes.Ldloc, vType);
                    var lblNextBase = il.Create(OpCodes.Ldloc, vType);

                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mOrigMethod);
                    il.Emit(OpCodes.Stloc, vOrig);
                    il.Emit(OpCodes.Ldloc, vOrig);
                    il.Emit(OpCodes.Brfalse, lblCheckGardenType);
                    il.Emit(OpCodes.Ldloc, vOrig);
                    il.Emit(OpCodes.Callvirt, mDeclType);
                    il.Emit(OpCodes.Stloc, vType);

                    il.Append(lblCheckGardenType);
                    il.Emit(OpCodes.Brtrue, lblLoop);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldfld, fGardenDeclType);
                    il.Emit(OpCodes.Stloc, vType);

                    il.Append(lblLoop);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // fullName = t.FullName; if (fullName == null) break;
                    il.Emit(OpCodes.Ldloc, vType);
                    il.Emit(OpCodes.Callvirt, mTypeFullName);
                    il.Emit(OpCodes.Stloc, vFullName);
                    il.Emit(OpCodes.Ldloc, vFullName);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // Reject ECMA-335 forbidden system base classes
                    foreach (var forbidden in new[] { "System.Object", "System.ValueType", "System.Enum", "System.Delegate", "System.MulticastDelegate", "System.Array" })
                    {
                        il.Emit(OpCodes.Ldloc, vFullName);
                        il.Emit(OpCodes.Ldstr, forbidden);
                        il.Emit(OpCodes.Call, mStrEq);
                        il.Emit(OpCodes.Brtrue, lblLeaveEnd);
                    }

                    // Check suitability: !IsInterface && !IsValueType && !IsSealed && !IsGenericType && !ContainsGenericParameters && !IsArray && !IsByRef && !IsPointer && IsVisible
                    foreach (var rejectProp in new[] { mTypeIsInterface, mTypeIsValueType, mTypeIsSealed, mTypeIsGenericType, mTypeContainsGP, mTypeIsArray, mTypeIsByRef, mTypeIsPointer })
                    {
                        il.Emit(OpCodes.Ldloc, vType);
                        il.Emit(OpCodes.Callvirt, rejectProp);
                        il.Emit(OpCodes.Brtrue, lblNextBase);
                    }
                    il.Emit(OpCodes.Ldloc, vType);
                    il.Emit(OpCodes.Callvirt, mTypeIsVisible);
                    il.Emit(OpCodes.Brfalse, lblNextBase);

                    // baseRef = module.ImportReference(t); if (baseRef == null) leave end;
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldloc, vType);
                    il.Emit(OpCodes.Callvirt, mModImportType);
                    il.Emit(OpCodes.Stloc, vBaseRef);
                    il.Emit(OpCodes.Ldloc, vBaseRef);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // typeDef.BaseType = baseRef;
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vBaseRef);
                    il.Emit(OpCodes.Callvirt, mTypeDefSetBase);

                    // typeDef.Attributes = (typeDef.Attributes & ~0x100) | 0x80; (clear Sealed, keep Public|Abstract)
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mTypeDefGetAttrs);
                    il.Emit(OpCodes.Ldc_I4, ~0x100);
                    il.Emit(OpCodes.And);
                    il.Emit(OpCodes.Ldc_I4, 0x80);
                    il.Emit(OpCodes.Or);
                    il.Emit(OpCodes.Callvirt, mTypeDefSetAttrs);

                    // Ensure IgnoresAccessChecksTo for t.Assembly if accessChecksIgnored != null
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldloc, vType);
                    il.Emit(OpCodes.Callvirt, mTypeAssembly);
                    il.Emit(OpCodes.Stloc, vAsm);
                    il.Emit(OpCodes.Ldloc, vAsm);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldloc, vAsm);
                    il.Emit(OpCodes.Callvirt, mAsmGetName);
                    il.Emit(OpCodes.Stloc, vAsmNameObj);
                    il.Emit(OpCodes.Ldloc, vAsmNameObj);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldloc, vAsmNameObj);
                    il.Emit(OpCodes.Callvirt, mAsmNameGetName);
                    il.Emit(OpCodes.Stloc, vAsmName);
                    il.Emit(OpCodes.Ldloc, vAsmName);
                    il.Emit(OpCodes.Call, mStrIsNullOrEmpty);
                    il.Emit(OpCodes.Brtrue, lblLeaveEnd);
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Ldloc, vAsmName);
                    il.Emit(OpCodes.Callvirt, hashSetContainsRef);
                    il.Emit(OpCodes.Brtrue, lblLeaveEnd);

                    // ca = new CustomAttribute(module.ImportReference(c_IgnoresAccessChecksToAttribute));
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldsfld, fIgnoresAccessChecksCtor);
                    il.Emit(OpCodes.Callvirt, mModImportMethod);
                    il.Emit(OpCodes.Newobj, mCaCtor);
                    il.Emit(OpCodes.Stloc, vCa);

                    // ca.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.String, asmName));
                    il.Emit(OpCodes.Ldloc, vCa);
                    il.Emit(OpCodes.Callvirt, mCaGetArgs);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Callvirt, mModGetTypeSystem);
                    il.Emit(OpCodes.Callvirt, mTsGetString);
                    il.Emit(OpCodes.Ldloc, vAsmName);
                    il.Emit(OpCodes.Newobj, mCaArgCtor);
                    il.Emit(OpCodes.Callvirt, mColArgAdd);

                    // module.Assembly.CustomAttributes.Add(ca); accessChecksIgnored.Add(asmName);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Callvirt, mModGetAsm);
                    il.Emit(OpCodes.Callvirt, mAsmGetCAs);
                    il.Emit(OpCodes.Ldloc, vCa);
                    il.Emit(OpCodes.Callvirt, mColCaAdd);
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Ldloc, vAsmName);
                    il.Emit(OpCodes.Callvirt, hashSetAddRef);
                    il.Emit(OpCodes.Pop);
                    il.Emit(OpCodes.Leave, endRet);

                    // Next base type in hierarchy: t = t.BaseType; goto loop;
                    il.Append(lblNextBase);
                    il.Emit(OpCodes.Callvirt, mTypeBaseType);
                    il.Emit(OpCodes.Stloc, vType);
                    il.Emit(OpCodes.Br, lblLoop);

                    il.Append(lblLeaveEnd);

                    // catch (Exception) { }
                    il.Append(catchStart);
                    il.Emit(OpCodes.Leave, endRet);

                    il.Append(endRet);

                    mCfg.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = tryStart,
                        TryEnd = catchStart,
                        HandlerStart = catchStart,
                        HandlerEnd = endRet,
                    });
                }
                dmdCecilType.Methods.Add(mCfg);

                // Hook ConfigureDmdType(V_1, arg1, V_0.module, V_3) right after `set_BaseType(Object); stloc.1` in _Generate!
                var setBaseIns = genMethod.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference mr &&
                    mr.Name == "set_BaseType" && mr.DeclaringType.Name == "TypeDefinition")
                    ?? throw new Exception("Could not find TypeDefinition::set_BaseType in DMDCecilGenerator._Generate");
                var stloc1 = setBaseIns.Next;
                if (stloc1 == null || (stloc1.OpCode != OpCodes.Stloc_1 && stloc1.OpCode != OpCodes.Stloc && stloc1.OpCode != OpCodes.Stloc_S))
                    throw new Exception($"Unexpected instruction after set_BaseType: {stloc1}");

                var gil = genMethod.Body.GetILProcessor();
                // Insert in reverse order after stloc.1
                gil.InsertAfter(stloc1, gil.Create(OpCodes.Call, mCfg));
                gil.InsertAfter(stloc1, gil.Create(OpCodes.Ldloc_3));
                gil.InsertAfter(stloc1, gil.Create(OpCodes.Ldfld, fDispModule));
                gil.InsertAfter(stloc1, gil.Create(OpCodes.Ldloc_0));
                gil.InsertAfter(stloc1, gil.Create(OpCodes.Ldarg_1));
                gil.InsertAfter(stloc1, gil.Create(OpCodes.Ldloc_1));
                Console.WriteLine("  - Injected DMDCecilGenerator.ConfigureDmdType (public abstract class inheriting safe ancestor for native Family/protected access).");

                // 1h. MonoMod.Utils.DMDCecilGenerator.SanitizeMonoCompatIL(MethodDefinition method):
                //     CRITICAL v3.0.2 FIX for Mono 8.0.33 strict ECMA-335 Table III.2 validation (InvalidProgramException)!
                //     Some PC mod transpilers (e.g. SpaceCore 1.28.4 AnimatedSpriteDrawExtrasPatch3 on NPC.draw) emit
                //     `ldc.i4* ; mul ; ldloc <Single/Double> ; mul` (STACK_I4 * STACK_R8 without conv.r4 / conv.i4).
                //     CoreCLR RyuJIT tolerates this, but Mono 8.0.33 (both JIT and 0% JIT Interpreter) rejects it with
                //     InvalidProgramException. Wrap any such illegal sequence with conv.r4/conv.r8 before ldloc and conv.i4 after binop,
                //     and widen short branches in modified methods so inserted bytes can never overflow sbyte offsets!
                var fDispClone = dispClass.Fields.First(f => f.Name == "clone");
                var fDispDef = dispClass.Fields.First(f => f.Name == "def");
                var tMethodDef = fDispClone.FieldType; // Mono.Cecil.MethodDefinition
                var tMethodBody = RefIn(cecilScope, "Mono.Cecil.Cil", "MethodBody");
                var tInstr = RefIn(cecilScope, "Mono.Cecil.Cil", "Instruction");
                var tOpCode = RefIn(cecilScope, "Mono.Cecil.Cil", "OpCode", true);
                var tOpCodes = RefIn(cecilScope, "Mono.Cecil.Cil", "OpCodes");
                var tCode = RefIn(cecilScope, "Mono.Cecil.Cil", "Code", true);
                var tVarRef = RefIn(cecilScope, "Mono.Cecil.Cil", "VariableReference");
                var tVarDef = RefIn(cecilScope, "Mono.Cecil.Cil", "VariableDefinition");

                var tColInstr = new GenericInstanceType(tColOpen);
                tColInstr.GenericArguments.Add(tInstr);
                var tColVarDef = new GenericInstanceType(tColOpen);
                tColVarDef.GenericArguments.Add(tVarDef);

                var mMdHasBody = MRef(tMethodDef, "get_HasBody", tBool, true);
                var mMdGetBody = MRef(tMethodDef, "get_Body", tMethodBody, true);
                var mBodyGetIns = MRef(tMethodBody, "get_Instructions", tColInstr, true);
                var mBodyGetVars = MRef(tMethodBody, "get_Variables", tColVarDef, true);

                var mColInsCount = new MethodReference("get_Count", tInt32, tColInstr) { HasThis = true };
                var mColInsItem = new MethodReference("get_Item", tColOpen.GenericParameters[0], tColInstr) { HasThis = true };
                mColInsItem.Parameters.Add(new ParameterDefinition(tInt32));
                var mColInsInsert = new MethodReference("Insert", tVoid, tColInstr) { HasThis = true };
                mColInsInsert.Parameters.Add(new ParameterDefinition(tInt32));
                mColInsInsert.Parameters.Add(new ParameterDefinition(tColOpen.GenericParameters[0]));

                var mColVarCount = new MethodReference("get_Count", tInt32, tColVarDef) { HasThis = true };
                var mColVarItem = new MethodReference("get_Item", tColOpen.GenericParameters[0], tColVarDef) { HasThis = true };
                mColVarItem.Parameters.Add(new ParameterDefinition(tInt32));

                var mInsGetOpCode = MRef(tInstr, "get_OpCode", tOpCode, true);
                var mInsSetOpCode = MRef(tInstr, "set_OpCode", tVoid, true, tOpCode);
                var mInsGetOperand = MRef(tInstr, "get_Operand", tObject, true);
                var mInsCreate = MRef(tInstr, "Create", tInstr, false, tOpCode);
                var tFlowControl = RefIn(cecilScope, "Mono.Cecil.Cil", "FlowControl", true);
                var tStackBehaviour = RefIn(cecilScope, "Mono.Cecil.Cil", "StackBehaviour", true);
                var mOpGetCode = MRef(tOpCode, "get_Code", tCode, true);
                var mOpGetFlow = MRef(tOpCode, "get_FlowControl", tFlowControl, true);
                var mOpGetPop = MRef(tOpCode, "get_StackBehaviourPop", tStackBehaviour, true);
                var mOpGetPush = MRef(tOpCode, "get_StackBehaviourPush", tStackBehaviour, true);
                var mVarGetType = MRef(tVarRef, "get_VariableType", tTypeRef, true);
                var mTrGetFullName = MRef(tTypeRef, "get_FullName", tString, true);

                FieldReference CecilOp(string fieldName) => new FieldReference(fieldName, tOpCode, tOpCodes);

                // Helper: static bool IsInt32TypeName(string fn)
                var mIsInt32Name = new MethodDefinition(
                    "IsInt32TypeName",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tBool);
                mIsInt32Name.Parameters.Add(new ParameterDefinition("fn", ParameterAttributes.None, tString));
                {
                    var il = mIsInt32Name.Body.GetILProcessor();
                    var lblRetTrue = il.Create(OpCodes.Ldc_I4_1);
                    var lblRetFalse = il.Create(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    foreach (var intTypeName in new[] { "System.Int32", "System.UInt32", "System.Int16", "System.UInt16", "System.SByte", "System.Byte" })
                    {
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldstr, intTypeName);
                        il.Emit(OpCodes.Call, mStrEq);
                        il.Emit(OpCodes.Brtrue, lblRetTrue);
                    }
                    il.Append(lblRetFalse);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRetTrue);
                    il.Emit(OpCodes.Ret);
                }
                dmdCecilType.Methods.Add(mIsInt32Name);

                // Helper: static int ClassifyTypeRef(TypeReference tr) -> 1=Int32-like, 2=Single, 3=Double, 0=Other
                var mClassifyTypeRef = new MethodDefinition(
                    "ClassifyTypeRef",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tInt32);
                mClassifyTypeRef.Parameters.Add(new ParameterDefinition("tr", ParameterAttributes.None, tTypeRef));
                {
                    var vFn = new VariableDefinition(tString);
                    mClassifyTypeRef.Body.Variables.Add(vFn);
                    mClassifyTypeRef.Body.InitLocals = true;
                    var il = mClassifyTypeRef.Body.GetILProcessor();
                    var lblRet0 = il.Create(OpCodes.Ldc_I4_0);
                    var lblRet1 = il.Create(OpCodes.Ldc_I4_1);
                    var lblRet2 = il.Create(OpCodes.Ldc_I4_2);
                    var lblRet3 = il.Create(OpCodes.Ldc_I4_3);

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mTrGetFullName);
                    il.Emit(OpCodes.Stloc, vFn);
                    il.Emit(OpCodes.Ldloc, vFn);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldloc, vFn);
                    il.Emit(OpCodes.Call, mIsInt32Name);
                    il.Emit(OpCodes.Brtrue, lblRet1);
                    il.Emit(OpCodes.Ldloc, vFn);
                    il.Emit(OpCodes.Ldstr, "System.Single");
                    il.Emit(OpCodes.Call, mStrEq);
                    il.Emit(OpCodes.Brtrue, lblRet2);
                    il.Emit(OpCodes.Ldloc, vFn);
                    il.Emit(OpCodes.Ldstr, "System.Double");
                    il.Emit(OpCodes.Call, mStrEq);
                    il.Emit(OpCodes.Brtrue, lblRet3);

                    il.Append(lblRet0);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet1);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet2);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet3);
                    il.Emit(OpCodes.Ret);
                }
                dmdCecilType.Methods.Add(mClassifyTypeRef);

                var tFieldRef = RefIn(cecilScope, "Mono.Cecil", "FieldReference");
                var tSanMethodRef = RefIn(cecilScope, "Mono.Cecil", "MethodReference");
                var tParamDef = RefIn(cecilScope, "Mono.Cecil", "ParameterDefinition");
                var tColParamDef = new GenericInstanceType(tColOpen);
                tColParamDef.GenericArguments.Add(tParamDef);
                var mFrGetFieldType = MRef(tFieldRef, "get_FieldType", tTypeRef, true);
                var mMrGetParams = MRef(tSanMethodRef, "get_Parameters", tColParamDef, true);
                var mMrGetRetType = MRef(tSanMethodRef, "get_ReturnType", tTypeRef, true);
                var mMrGetHasThis = MRef(tSanMethodRef, "get_HasThis", tBool, true);
                var mPdGetParamType = MRef(tParamDef, "get_ParameterType", tTypeRef, true);
                var mColPdCount = new MethodReference("get_Count", tInt32, tColParamDef) { HasThis = true };
                var mColPdItem = new MethodReference("get_Item", tColOpen.GenericParameters[0], tColParamDef) { HasThis = true };
                mColPdItem.Parameters.Add(new ParameterDefinition(tInt32));

                var tInstrArr = new ArrayType(tInstr);
                var tExHandler = RefIn(cecilScope, "Mono.Cecil.Cil", "ExceptionHandler");
                var tColExHandler = new GenericInstanceType(tColOpen);
                tColExHandler.GenericArguments.Add(tExHandler);
                var mInsSetOperand = MRef(tInstr, "set_Operand", tVoid, true, tObject);
                var mBodyHasEhs = MRef(tMethodBody, "get_HasExceptionHandlers", tBool, true);
                var mBodyGetEhs = MRef(tMethodBody, "get_ExceptionHandlers", tColExHandler, true);
                var mColEhCount = new MethodReference("get_Count", tInt32, tColExHandler) { HasThis = true };
                var mColEhItem = new MethodReference("get_Item", tColOpen.GenericParameters[0], tColExHandler) { HasThis = true };
                mColEhItem.Parameters.Add(new ParameterDefinition(tInt32));
                var mEhGetTryStart = MRef(tExHandler, "get_TryStart", tInstr, true);
                var mEhSetTryStart = MRef(tExHandler, "set_TryStart", tVoid, true, tInstr);
                var mEhGetTryEnd = MRef(tExHandler, "get_TryEnd", tInstr, true);
                var mEhSetTryEnd = MRef(tExHandler, "set_TryEnd", tVoid, true, tInstr);
                var mEhGetHStart = MRef(tExHandler, "get_HandlerStart", tInstr, true);
                var mEhSetHStart = MRef(tExHandler, "set_HandlerStart", tVoid, true, tInstr);
                var mEhGetHEnd = MRef(tExHandler, "get_HandlerEnd", tInstr, true);
                var mEhSetHEnd = MRef(tExHandler, "set_HandlerEnd", tVoid, true, tInstr);
                var mEhGetFStart = MRef(tExHandler, "get_FilterStart", tInstr, true);
                var mEhSetFStart = MRef(tExHandler, "set_FilterStart", tVoid, true, tInstr);

                // Helper: static bool IsBranchOrEhTarget(MethodBody body, Instruction target)
                var mIsBranchOrEhTarget = new MethodDefinition(
                    "IsBranchOrEhTarget",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tBool);
                mIsBranchOrEhTarget.Parameters.Add(new ParameterDefinition("body", ParameterAttributes.None, tMethodBody));
                mIsBranchOrEhTarget.Parameters.Add(new ParameterDefinition("target", ParameterAttributes.None, tInstr));
                {
                    var rIns = new VariableDefinition(tColInstr);
                    var rK = new VariableDefinition(tInt32);
                    var rOp = new VariableDefinition(tObject);
                    var rArr = new VariableDefinition(tInstrArr);
                    var rS = new VariableDefinition(tInt32);
                    var rEhs = new VariableDefinition(tColExHandler);
                    var rEh = new VariableDefinition(tExHandler);
                    foreach (var rv in new[] { rIns, rK, rOp, rArr, rS, rEhs, rEh })
                        mIsBranchOrEhTarget.Body.Variables.Add(rv);
                    mIsBranchOrEhTarget.Body.InitLocals = true;

                    var til = mIsBranchOrEhTarget.Body.GetILProcessor();
                    var tRetFalse = til.Create(OpCodes.Ldc_I4_0);
                    var tRetTrue = til.Create(OpCodes.Ldc_I4_1);

                    til.Emit(OpCodes.Ldarg_0);
                    til.Emit(OpCodes.Brfalse, tRetFalse);
                    til.Emit(OpCodes.Ldarg_1);
                    til.Emit(OpCodes.Brfalse, tRetFalse);

                    til.Emit(OpCodes.Ldarg_0);
                    til.Emit(OpCodes.Callvirt, mBodyGetIns);
                    til.Emit(OpCodes.Stloc, rIns);
                    til.Emit(OpCodes.Ldloc, rIns);
                    til.Emit(OpCodes.Brfalse, tRetFalse);

                    til.Emit(OpCodes.Ldc_I4_0);
                    til.Emit(OpCodes.Stloc, rK);
                    var tInsCond = til.Create(OpCodes.Ldloc, rK);
                    var tInsBody = til.Create(OpCodes.Ldloc, rIns);
                    var tInsInc = til.Create(OpCodes.Ldloc, rK);
                    var tCheckEhs = til.Create(OpCodes.Ldarg_0);
                    til.Emit(OpCodes.Br, tInsCond);

                    til.Append(tInsBody);
                    til.Emit(OpCodes.Ldloc, rK);
                    til.Emit(OpCodes.Callvirt, mColInsItem);
                    til.Emit(OpCodes.Callvirt, mInsGetOperand);
                    til.Emit(OpCodes.Stloc, rOp);
                    til.Emit(OpCodes.Ldloc, rOp);
                    til.Emit(OpCodes.Ldarg_1);
                    til.Emit(OpCodes.Beq, tRetTrue);

                    til.Emit(OpCodes.Ldloc, rOp);
                    til.Emit(OpCodes.Isinst, tInstrArr);
                    til.Emit(OpCodes.Stloc, rArr);
                    til.Emit(OpCodes.Ldloc, rArr);
                    til.Emit(OpCodes.Brfalse, tInsInc);
                    til.Emit(OpCodes.Ldc_I4_0);
                    til.Emit(OpCodes.Stloc, rS);
                    var tSwCond = til.Create(OpCodes.Ldloc, rS);
                    var tSwBody = til.Create(OpCodes.Ldloc, rArr);
                    var tSwInc = til.Create(OpCodes.Ldloc, rS);
                    til.Emit(OpCodes.Br, tSwCond);

                    til.Append(tSwBody);
                    til.Emit(OpCodes.Ldloc, rS);
                    til.Emit(OpCodes.Ldelem_Ref);
                    til.Emit(OpCodes.Ldarg_1);
                    til.Emit(OpCodes.Beq, tRetTrue);

                    til.Append(tSwInc);
                    til.Emit(OpCodes.Ldc_I4_1);
                    til.Emit(OpCodes.Add);
                    til.Emit(OpCodes.Stloc, rS);

                    til.Append(tSwCond);
                    til.Emit(OpCodes.Ldloc, rArr);
                    til.Emit(OpCodes.Ldlen);
                    til.Emit(OpCodes.Conv_I4);
                    til.Emit(OpCodes.Blt, tSwBody);

                    til.Append(tInsInc);
                    til.Emit(OpCodes.Ldc_I4_1);
                    til.Emit(OpCodes.Add);
                    til.Emit(OpCodes.Stloc, rK);

                    til.Append(tInsCond);
                    til.Emit(OpCodes.Ldloc, rIns);
                    til.Emit(OpCodes.Callvirt, mColInsCount);
                    til.Emit(OpCodes.Blt, tInsBody);

                    // ExceptionHandlers
                    til.Append(tCheckEhs);
                    til.Emit(OpCodes.Callvirt, mBodyHasEhs);
                    til.Emit(OpCodes.Brfalse, tRetFalse);
                    til.Emit(OpCodes.Ldarg_0);
                    til.Emit(OpCodes.Callvirt, mBodyGetEhs);
                    til.Emit(OpCodes.Stloc, rEhs);
                    til.Emit(OpCodes.Ldc_I4_0);
                    til.Emit(OpCodes.Stloc, rK);
                    var tEhCond = til.Create(OpCodes.Ldloc, rK);
                    var tEhBody = til.Create(OpCodes.Ldloc, rEhs);
                    til.Emit(OpCodes.Br, tEhCond);

                    til.Append(tEhBody);
                    til.Emit(OpCodes.Ldloc, rK);
                    til.Emit(OpCodes.Callvirt, mColEhItem);
                    til.Emit(OpCodes.Stloc, rEh);
                    foreach (var getter in new[] { mEhGetTryStart, mEhGetTryEnd, mEhGetHStart, mEhGetHEnd, mEhGetFStart })
                    {
                        til.Emit(OpCodes.Ldloc, rEh);
                        til.Emit(OpCodes.Callvirt, getter);
                        til.Emit(OpCodes.Ldarg_1);
                        til.Emit(OpCodes.Beq, tRetTrue);
                    }
                    til.Emit(OpCodes.Ldloc, rK);
                    til.Emit(OpCodes.Ldc_I4_1);
                    til.Emit(OpCodes.Add);
                    til.Emit(OpCodes.Stloc, rK);

                    til.Append(tEhCond);
                    til.Emit(OpCodes.Ldloc, rEhs);
                    til.Emit(OpCodes.Callvirt, mColEhCount);
                    til.Emit(OpCodes.Blt, tEhBody);

                    til.Append(tRetFalse);
                    til.Emit(OpCodes.Ret);
                    til.Append(tRetTrue);
                    til.Emit(OpCodes.Ret);
                }
                dmdCecilType.Methods.Add(mIsBranchOrEhTarget);

                // Helper: static int GetIntOrFloatKind(MethodDefinition method, Instruction ins)
                // Returns 1=Int32-compatible, 2=Single, 3=Double, 0=Other.
                var mGetKind = new MethodDefinition(
                    "GetIntOrFloatKind",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tInt32);
                mGetKind.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, tMethodDef));
                mGetKind.Parameters.Add(new ParameterDefinition("ins", ParameterAttributes.None, tInstr));
                {
                    var vOp = new VariableDefinition(tOpCode);
                    var vCode = new VariableDefinition(tInt32);
                    var vTr = new VariableDefinition(tTypeRef);
                    var vVars = new VariableDefinition(tColVarDef);
                    var vPds = new VariableDefinition(tColParamDef);
                    var vIdx = new VariableDefinition(tInt32);
                    var vVd = new VariableDefinition(tVarRef);
                    var vPd = new VariableDefinition(tParamDef);
                    foreach (var v in new[] { vOp, vCode, vTr, vVars, vPds, vIdx, vVd, vPd })
                        mGetKind.Body.Variables.Add(v);
                    mGetKind.Body.InitLocals = true;

                    var il = mGetKind.Body.GetILProcessor();
                    var lblRet0 = il.Create(OpCodes.Ldc_I4_0);
                    var lblRet1 = il.Create(OpCodes.Ldc_I4_1);
                    var lblRet2 = il.Create(OpCodes.Ldc_I4_2);
                    var lblRet3 = il.Create(OpCodes.Ldc_I4_3);
                    var lblClassifyTr = il.Create(OpCodes.Ldloc, vTr);

                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mInsGetOpCode);
                    il.Emit(OpCodes.Stloc, vOp);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetCode);
                    il.Emit(OpCodes.Stloc, vCode);

                    // Ldc_I4_M1..Ldc_I4 (21..32) -> 1
                    var lblNotLdcI4 = il.Create(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldc_I4_M1);
                    il.Emit(OpCodes.Blt, lblNotLdcI4);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldc_I4);
                    il.Emit(OpCodes.Ble, lblRet1);

                    // Conv_I1, Conv_I2, Conv_I4, Conv_U4, Conv_U2, Conv_U1 -> 1
                    il.Append(lblNotLdcI4);
                    foreach (var cv in new[] { (int)Code.Conv_I1, (int)Code.Conv_I2, (int)Code.Conv_I4, (int)Code.Conv_U4, (int)Code.Conv_U2, (int)Code.Conv_U1 })
                    {
                        il.Emit(OpCodes.Ldc_I4, cv);
                        il.Emit(OpCodes.Beq, lblRet1);
                        il.Emit(OpCodes.Ldloc, vCode);
                    }

                    // Ldc_R4 -> 2, Ldc_R8 -> 3
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldc_R4);
                    il.Emit(OpCodes.Beq, lblRet2);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldc_R8);
                    il.Emit(OpCodes.Beq, lblRet3);

                    // Ldloc_0..3
                    var lblCheckLdlocOp = il.Create(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldloc_0);
                    il.Emit(OpCodes.Blt, lblCheckLdlocOp);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldloc_3);
                    il.Emit(OpCodes.Bgt, lblCheckLdlocOp);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMdGetBody);
                    il.Emit(OpCodes.Callvirt, mBodyGetVars);
                    il.Emit(OpCodes.Stloc, vVars);
                    il.Emit(OpCodes.Ldloc, vVars);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldloc_0);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Stloc, vIdx);
                    il.Emit(OpCodes.Ldloc, vIdx);
                    il.Emit(OpCodes.Ldloc, vVars);
                    il.Emit(OpCodes.Callvirt, mColVarCount);
                    il.Emit(OpCodes.Bge, lblRet0);
                    il.Emit(OpCodes.Ldloc, vVars);
                    il.Emit(OpCodes.Ldloc, vIdx);
                    il.Emit(OpCodes.Callvirt, mColVarItem);
                    il.Emit(OpCodes.Callvirt, mVarGetType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblClassifyTr);

                    // Ldloc_S / Ldloc
                    var lblLdlocOp = il.Create(OpCodes.Ldarg_1);
                    var lblCheckLdarg03 = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblCheckLdlocOp);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldloc_S);
                    il.Emit(OpCodes.Beq, lblLdlocOp);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldloc);
                    il.Emit(OpCodes.Bne_Un, lblCheckLdarg03);
                    il.Append(lblLdlocOp);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tVarRef);
                    il.Emit(OpCodes.Stloc, vVd);
                    il.Emit(OpCodes.Ldloc, vVd);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldloc, vVd);
                    il.Emit(OpCodes.Callvirt, mVarGetType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblClassifyTr);

                    // Ldarg_0..3
                    var lblCheckLdargOp = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblCheckLdarg03);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldarg_0);
                    il.Emit(OpCodes.Blt, lblCheckLdargOp);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldarg_3);
                    il.Emit(OpCodes.Bgt, lblCheckLdargOp);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldarg_0);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Stloc, vIdx);
                    var lblIdxReady = il.Create(OpCodes.Ldloc, vIdx);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMrGetHasThis);
                    il.Emit(OpCodes.Brfalse, lblIdxReady);
                    il.Emit(OpCodes.Ldloc, vIdx);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Stloc, vIdx);
                    il.Append(lblIdxReady);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Blt, lblRet0);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMrGetParams);
                    il.Emit(OpCodes.Stloc, vPds);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldloc, vIdx);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Callvirt, mColPdCount);
                    il.Emit(OpCodes.Bge, lblRet0);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Ldloc, vIdx);
                    il.Emit(OpCodes.Callvirt, mColPdItem);
                    il.Emit(OpCodes.Callvirt, mPdGetParamType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblClassifyTr);

                    // Ldarg_S / Ldarg
                    var lblLdargOp = il.Create(OpCodes.Ldarg_1);
                    il.Append(lblCheckLdargOp);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldarg_S);
                    il.Emit(OpCodes.Beq, lblLdargOp);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldarg);
                    il.Emit(OpCodes.Bne_Un, lblRet0);
                    il.Append(lblLdargOp);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tParamDef);
                    il.Emit(OpCodes.Stloc, vPd);
                    il.Emit(OpCodes.Ldloc, vPd);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldloc, vPd);
                    il.Emit(OpCodes.Callvirt, mPdGetParamType);
                    il.Emit(OpCodes.Stloc, vTr);

                    il.Append(lblClassifyTr);
                    il.Emit(OpCodes.Call, mClassifyTypeRef);
                    il.Emit(OpCodes.Ret);

                    il.Append(lblRet0);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet1);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet2);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet3);
                    il.Emit(OpCodes.Ret);
                }
                dmdCecilType.Methods.Add(mGetKind);

                // Helper: static int GetResultKind(MethodDefinition method, Instruction ins)
                // Broader producer classifier used by ConsumerNeedsInt32 for RHS of binops/comparisons:
                // includes GetIntOrFloatKind + Conv_R4/R8/R_Un + Ldind/Ldelem + Ldfld/Ldsfld + Call/Callvirt.
                var mGetResultKind = new MethodDefinition(
                    "GetResultKind",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tInt32);
                mGetResultKind.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, tMethodDef));
                mGetResultKind.Parameters.Add(new ParameterDefinition("ins", ParameterAttributes.None, tInstr));
                {
                    var vK = new VariableDefinition(tInt32);
                    var vOp = new VariableDefinition(tOpCode);
                    var vCode = new VariableDefinition(tInt32);
                    var vFr = new VariableDefinition(tFieldRef);
                    var vMr = new VariableDefinition(tSanMethodRef);
                    foreach (var v in new[] { vK, vOp, vCode, vFr, vMr })
                        mGetResultKind.Body.Variables.Add(v);
                    mGetResultKind.Body.InitLocals = true;

                    var il = mGetResultKind.Body.GetILProcessor();
                    var lblRet0 = il.Create(OpCodes.Ldc_I4_0);
                    var lblRet1 = il.Create(OpCodes.Ldc_I4_1);
                    var lblRet2 = il.Create(OpCodes.Ldc_I4_2);
                    var lblRet3 = il.Create(OpCodes.Ldc_I4_3);
                    var lblCheckExtra = il.Create(OpCodes.Ldarg_1);

                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, mGetKind);
                    il.Emit(OpCodes.Stloc, vK);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Brfalse, lblCheckExtra);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ret);

                    il.Append(lblCheckExtra);
                    il.Emit(OpCodes.Callvirt, mInsGetOpCode);
                    il.Emit(OpCodes.Stloc, vOp);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetCode);
                    il.Emit(OpCodes.Stloc, vCode);

                    foreach (var c in new[] { (int)Code.Conv_R4, (int)Code.Conv_R_Un, (int)Code.Ldelem_R4, (int)Code.Ldind_R4 })
                    {
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, c);
                        il.Emit(OpCodes.Beq, lblRet2);
                    }
                    foreach (var c in new[] { (int)Code.Conv_R8, (int)Code.Ldelem_R8, (int)Code.Ldind_R8 })
                    {
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, c);
                        il.Emit(OpCodes.Beq, lblRet3);
                    }

                    // Ldind_I1..Ldind_U4 -> 1
                    var lblCheckLdelemI = il.Create(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldind_I1);
                    il.Emit(OpCodes.Blt, lblCheckLdelemI);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldind_U4);
                    il.Emit(OpCodes.Ble, lblRet1);

                    // Ldelem_I1..Ldelem_U4 -> 1
                    var lblCheckLdfld = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblCheckLdelemI);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldelem_I1);
                    il.Emit(OpCodes.Blt, lblCheckLdfld);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldelem_U4);
                    il.Emit(OpCodes.Ble, lblRet1);

                    // Ldfld / Ldsfld
                    var lblDoLdfld = il.Create(OpCodes.Ldarg_1);
                    var lblCheckCall = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblCheckLdfld);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldfld);
                    il.Emit(OpCodes.Beq, lblDoLdfld);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldsfld);
                    il.Emit(OpCodes.Bne_Un, lblCheckCall);
                    il.Append(lblDoLdfld);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tFieldRef);
                    il.Emit(OpCodes.Stloc, vFr);
                    il.Emit(OpCodes.Ldloc, vFr);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldloc, vFr);
                    il.Emit(OpCodes.Callvirt, mFrGetFieldType);
                    il.Emit(OpCodes.Call, mClassifyTypeRef);
                    il.Emit(OpCodes.Ret);

                    // Call / Callvirt
                    var lblDoCall = il.Create(OpCodes.Ldarg_1);
                    il.Append(lblCheckCall);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Call);
                    il.Emit(OpCodes.Beq, lblDoCall);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Callvirt);
                    il.Emit(OpCodes.Bne_Un, lblRet0);
                    il.Append(lblDoCall);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tSanMethodRef);
                    il.Emit(OpCodes.Stloc, vMr);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Brfalse, lblRet0);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Callvirt, mMrGetRetType);
                    il.Emit(OpCodes.Call, mClassifyTypeRef);
                    il.Emit(OpCodes.Ret);

                    il.Append(lblRet0);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet1);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet2);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRet3);
                    il.Emit(OpCodes.Ret);
                }
                dmdCecilType.Methods.Add(mGetResultKind);

                // Helper: static bool ConsumerNeedsInt32(MethodDefinition method, Collection<Instruction> ins, int startIndex, bool fromPass1)
                // Traces evaluation-stack depth forward from startIndex (bounded to 64 instructions) until our value
                // at depth == 0 is consumed (depth < pops), handling multi-arg calls/ctors (e.g. Rectangle::.ctor),
                // arithmetic binops (distinguishing float vs int RHS and tracing through outer binops), stores,
                // array indices/elements, bitwise/shift ops, comparisons, and returns.
                var mNeedsI4 = new MethodDefinition(
                    "ConsumerNeedsInt32",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tBool);
                mNeedsI4.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, tMethodDef));
                mNeedsI4.Parameters.Add(new ParameterDefinition("ins", ParameterAttributes.None, tColInstr));
                mNeedsI4.Parameters.Add(new ParameterDefinition("startIndex", ParameterAttributes.None, tInt32));
                mNeedsI4.Parameters.Add(new ParameterDefinition("fromPass1", ParameterAttributes.None, tBool));
                {
                    var vBody = new VariableDefinition(tMethodBody);
                    var vDepth = new VariableDefinition(tInt32);
                    var vPassedBinOp = new VariableDefinition(tBool);
                    var vLimit = new VariableDefinition(tInt32);
                    var vK = new VariableDefinition(tInt32);
                    var vCur = new VariableDefinition(tInstr);
                    var vOp = new VariableDefinition(tOpCode);
                    var vCode = new VariableDefinition(tInt32);
                    var vFlow = new VariableDefinition(tInt32);
                    var vPopBeh = new VariableDefinition(tInt32);
                    var vPushBeh = new VariableDefinition(tInt32);
                    var vPops = new VariableDefinition(tInt32);
                    var vPushes = new VariableDefinition(tInt32);
                    var vMr = new VariableDefinition(tSanMethodRef);
                    var vPds = new VariableDefinition(tColParamDef);
                    var vTr = new VariableDefinition(tTypeRef);
                    var vVars = new VariableDefinition(tColVarDef);
                    var vVd = new VariableDefinition(tVarRef);
                    var vPd = new VariableDefinition(tParamDef);
                    var vFr = new VariableDefinition(tFieldRef);
                    var vParamIdx = new VariableDefinition(tInt32);
                    var vRhsKind = new VariableDefinition(tInt32);
                    foreach (var v in new[] { vBody, vDepth, vPassedBinOp, vLimit, vK, vCur, vOp, vCode, vFlow, vPopBeh, vPushBeh, vPops, vPushes, vMr, vPds, vTr, vVars, vVd, vPd, vFr, vParamIdx, vRhsKind })
                        mNeedsI4.Body.Variables.Add(v);
                    mNeedsI4.Body.InitLocals = true;

                    var il = mNeedsI4.Body.GetILProcessor();
                    var lblRetFalse = il.Create(OpCodes.Ldc_I4_0);
                    var lblRetTrue = il.Create(OpCodes.Ldc_I4_1);
                    var lblRetFallback = il.Create(OpCodes.Ldloc, vPassedBinOp);
                    var lblTestType = il.Create(OpCodes.Ldloc, vTr);

                    // Guard null / negative startIndex
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Blt, lblRetFalse);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMdGetBody);
                    il.Emit(OpCodes.Stloc, vBody);
                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);

                    // depth = 0; passedBinOp = false; limit = Math.Min(startIndex + 64, ins.Count);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vDepth);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vPassedBinOp);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldc_I4, 64);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vLimit);
                    var lblLimitOk = il.Create(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldloc, vLimit);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Ble, lblLimitOk);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Stloc, vLimit);

                    il.Append(lblLimitOk);
                    il.Emit(OpCodes.Stloc, vK);
                    var lblLoopCond = il.Create(OpCodes.Ldloc, vK);
                    var lblLoopBody = il.Create(OpCodes.Ldarg_1);
                    var lblNextIter = il.Create(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Br, lblLoopCond);

                    // Loop body: cur = ins[k];
                    il.Append(lblLoopBody);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Stloc, vCur);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Stloc, vMr);

                    // If k > startIndex && IsBranchOrEhTarget(body, cur) -> return fallback
                    var lblAfterTargetGuard = il.Create(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ble, lblAfterTargetGuard);
                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Call, mIsBranchOrEhTarget);
                    il.Emit(OpCodes.Brtrue, lblRetFallback);

                    // Read OpCode, Code, FlowControl, StackBehaviourPop, StackBehaviourPush
                    il.Append(lblAfterTargetGuard);
                    il.Emit(OpCodes.Callvirt, mInsGetOpCode);
                    il.Emit(OpCodes.Stloc, vOp);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetCode);
                    il.Emit(OpCodes.Stloc, vCode);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetFlow);
                    il.Emit(OpCodes.Stloc, vFlow);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetPop);
                    il.Emit(OpCodes.Stloc, vPopBeh);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetPush);
                    il.Emit(OpCodes.Stloc, vPushBeh);

                    // --- Step 1: Compute vPops from vPopBeh ---
                    var lblPopsDone = il.Create(OpCodes.Nop);
                    var lblSetPop0 = il.Create(OpCodes.Ldc_I4_0);
                    var lblSetPop1 = il.Create(OpCodes.Ldc_I4_1);
                    var lblSetPop2 = il.Create(OpCodes.Ldc_I4_2);
                    var lblSetPop3 = il.Create(OpCodes.Ldc_I4_3);
                    var lblVarPop = il.Create(OpCodes.Ldloc, vCode);

                    il.Emit(OpCodes.Ldloc, vPopBeh);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Pop0);
                    il.Emit(OpCodes.Beq, lblSetPop0);

                    foreach (var p1 in new[] { (int)StackBehaviour.Pop1, (int)StackBehaviour.Popi, (int)StackBehaviour.Popref })
                    {
                        il.Emit(OpCodes.Ldloc, vPopBeh);
                        il.Emit(OpCodes.Ldc_I4, p1);
                        il.Emit(OpCodes.Beq, lblSetPop1);
                    }
                    foreach (var p2 in new[] { (int)StackBehaviour.Pop1_pop1, (int)StackBehaviour.Popi_pop1, (int)StackBehaviour.Popi_popi, (int)StackBehaviour.Popi_popi8, (int)StackBehaviour.Popi_popr4, (int)StackBehaviour.Popi_popr8, (int)StackBehaviour.Popref_pop1, (int)StackBehaviour.Popref_popi })
                    {
                        il.Emit(OpCodes.Ldloc, vPopBeh);
                        il.Emit(OpCodes.Ldc_I4, p2);
                        il.Emit(OpCodes.Beq, lblSetPop2);
                    }
                    il.Emit(OpCodes.Ldloc, vPopBeh);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Popi_popi_popi);
                    il.Emit(OpCodes.Beq, lblSetPop3);
                    var lblNotPop3Range = il.Create(OpCodes.Ldloc, vPopBeh);
                    il.Emit(OpCodes.Ldloc, vPopBeh);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Popref_popi_popi);
                    il.Emit(OpCodes.Blt, lblNotPop3Range);
                    il.Emit(OpCodes.Ldloc, vPopBeh);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Popref_popi_popref);
                    il.Emit(OpCodes.Ble, lblSetPop3);

                    il.Append(lblNotPop3Range);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Varpop);
                    il.Emit(OpCodes.Beq, lblVarPop);
                    // PopAll (Leave/Throw/Endfinally) -> fallback
                    il.Emit(OpCodes.Br, lblRetFallback);

                    il.Append(lblSetPop0); il.Emit(OpCodes.Stloc, vPops); il.Emit(OpCodes.Br, lblPopsDone);
                    il.Append(lblSetPop1); il.Emit(OpCodes.Stloc, vPops); il.Emit(OpCodes.Br, lblPopsDone);
                    il.Append(lblSetPop2); il.Emit(OpCodes.Stloc, vPops); il.Emit(OpCodes.Br, lblPopsDone);
                    il.Append(lblSetPop3); il.Emit(OpCodes.Stloc, vPops); il.Emit(OpCodes.Br, lblPopsDone);

                    // Varpop: Ret or Call/Callvirt/Newobj
                    var lblVarPopCall = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblVarPop);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ret);
                    il.Emit(OpCodes.Bne_Un, lblVarPopCall);
                    // Ret: if depth != 0 -> false; else check method.ReturnType != Void && IsInt32TypeName
                    il.Emit(OpCodes.Ldloc, vDepth);
                    il.Emit(OpCodes.Brtrue, lblRetFalse);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMrGetRetType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    var lblDoVarPopCall = il.Create(OpCodes.Ldloc, vCur);
                    il.Append(lblVarPopCall);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Call);
                    il.Emit(OpCodes.Beq, lblDoVarPopCall);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Callvirt);
                    il.Emit(OpCodes.Beq, lblDoVarPopCall);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Newobj);
                    il.Emit(OpCodes.Bne_Un, lblRetFalse);
                    il.Append(lblDoVarPopCall);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tSanMethodRef);
                    il.Emit(OpCodes.Stloc, vMr);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Callvirt, mMrGetParams);
                    il.Emit(OpCodes.Stloc, vPds);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Callvirt, mColPdCount);
                    il.Emit(OpCodes.Stloc, vPops);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Newobj);
                    il.Emit(OpCodes.Beq, lblPopsDone);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Callvirt, mMrGetHasThis);
                    il.Emit(OpCodes.Brfalse, lblPopsDone);
                    il.Emit(OpCodes.Ldloc, vPops);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vPops);

                    il.Append(lblPopsDone);

                    // --- Step 2: Compute vPushes from vPushBeh ---
                    var lblPushesDone = il.Create(OpCodes.Nop);
                    var lblSetPush0 = il.Create(OpCodes.Ldc_I4_0);
                    var lblSetPush1 = il.Create(OpCodes.Ldc_I4_1);
                    var lblSetPush2 = il.Create(OpCodes.Ldc_I4_2);
                    var lblVarPush = il.Create(OpCodes.Ldloc, vMr);

                    il.Emit(OpCodes.Ldloc, vPushBeh);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Push0);
                    il.Emit(OpCodes.Beq, lblSetPush0);
                    il.Emit(OpCodes.Ldloc, vPushBeh);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Push1_push1);
                    il.Emit(OpCodes.Beq, lblSetPush2);
                    il.Emit(OpCodes.Ldloc, vPushBeh);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Varpush);
                    il.Emit(OpCodes.Beq, lblVarPush);
                    il.Emit(OpCodes.Br, lblSetPush1);

                    il.Append(lblVarPush);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Newobj);
                    il.Emit(OpCodes.Beq, lblSetPush1);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Callvirt, mMrGetRetType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Ldloc, vTr);
                    il.Emit(OpCodes.Brfalse, lblSetPush0);
                    il.Emit(OpCodes.Ldloc, vTr);
                    il.Emit(OpCodes.Callvirt, mTrGetFullName);
                    il.Emit(OpCodes.Ldstr, "System.Void");
                    il.Emit(OpCodes.Call, mStrEq);
                    il.Emit(OpCodes.Brtrue, lblSetPush0);
                    il.Emit(OpCodes.Br, lblSetPush1);

                    il.Append(lblSetPush0); il.Emit(OpCodes.Stloc, vPushes); il.Emit(OpCodes.Br, lblPushesDone);
                    il.Append(lblSetPush1); il.Emit(OpCodes.Stloc, vPushes); il.Emit(OpCodes.Br, lblPushesDone);
                    il.Append(lblSetPush2); il.Emit(OpCodes.Stloc, vPushes);

                    il.Append(lblPushesDone);

                    // --- Step 3: If depth < pops, cur IS the consumer of our tracked value (argFromTop == depth) ---
                    var lblNotConsumed = il.Create(OpCodes.Ldloc, vFlow);
                    il.Emit(OpCodes.Ldloc, vDepth);
                    il.Emit(OpCodes.Ldloc, vPops);
                    il.Emit(OpCodes.Bge, lblNotConsumed);

                    // Dup / Neg: preserve tracked value at depth = 0 and keep tracing
                    var lblResetDepthCont = il.Create(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Dup);
                    il.Emit(OpCodes.Beq, lblResetDepthCont);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Neg);
                    il.Emit(OpCodes.Beq, lblResetDepthCont);

                    // Pop: value discarded -> false
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Pop);
                    il.Emit(OpCodes.Beq, lblRetFalse);

                    // Explicit conversions Conv_* -> already converting (except Conv_R4/R8 right after passedBinOp in Pass 1)
                    var lblIsConv = il.Create(OpCodes.Ldloc, vPassedBinOp);
                    var lblAfterConv = il.Create(OpCodes.Ldloc, vMr);
                    void EmitBranchIfCodeInRange(int lo, int hi, Instruction target)
                    {
                        var lblSkip = il.Create(OpCodes.Nop);
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, lo);
                        il.Emit(OpCodes.Blt, lblSkip);
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, hi);
                        il.Emit(OpCodes.Ble, target);
                        il.Append(lblSkip);
                    }
                    EmitBranchIfCodeInRange((int)Code.Conv_I1, (int)Code.Conv_U8, lblIsConv);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Conv_R_Un);
                    il.Emit(OpCodes.Beq, lblIsConv);
                    EmitBranchIfCodeInRange((int)Code.Conv_Ovf_I1_Un, (int)Code.Conv_Ovf_U_Un, lblIsConv);
                    EmitBranchIfCodeInRange((int)Code.Conv_Ovf_I1, (int)Code.Conv_Ovf_U8, lblIsConv);
                    EmitBranchIfCodeInRange((int)Code.Conv_U2, (int)Code.Conv_Ovf_U, lblIsConv);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Conv_U);
                    il.Emit(OpCodes.Beq, lblIsConv);
                    il.Emit(OpCodes.Br, lblAfterConv);

                    il.Append(lblIsConv);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldarg_3); // fromPass1
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Conv_R4);
                    il.Emit(OpCodes.Beq, lblRetTrue);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Conv_R8);
                    il.Emit(OpCodes.Beq, lblRetTrue);
                    il.Emit(OpCodes.Br, lblRetFalse);

                    // Call / Callvirt / Newobj (vMr != null): paramIdx = vPds.Count - 1 - vDepth
                    var lblCheckStloc = il.Create(OpCodes.Nop);
                    il.Append(lblAfterConv);
                    il.Emit(OpCodes.Brfalse, lblCheckStloc);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Callvirt, mColPdCount);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Ldloc, vDepth);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Stloc, vParamIdx);
                    il.Emit(OpCodes.Ldloc, vParamIdx);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Blt, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vParamIdx);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Callvirt, mColPdCount);
                    il.Emit(OpCodes.Bge, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vPds);
                    il.Emit(OpCodes.Ldloc, vParamIdx);
                    il.Emit(OpCodes.Callvirt, mColPdItem);
                    il.Emit(OpCodes.Callvirt, mPdGetParamType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    // Stloc_0..3
                    var lblCheckStlocOp = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblCheckStloc);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stloc_0);
                    il.Emit(OpCodes.Blt, lblCheckStlocOp);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stloc_3);
                    il.Emit(OpCodes.Bgt, lblCheckStlocOp);
                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Callvirt, mBodyGetVars);
                    il.Emit(OpCodes.Stloc, vVars);
                    il.Emit(OpCodes.Ldloc, vVars);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stloc_0);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Stloc, vParamIdx);
                    il.Emit(OpCodes.Ldloc, vParamIdx);
                    il.Emit(OpCodes.Ldloc, vVars);
                    il.Emit(OpCodes.Callvirt, mColVarCount);
                    il.Emit(OpCodes.Bge, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vVars);
                    il.Emit(OpCodes.Ldloc, vParamIdx);
                    il.Emit(OpCodes.Callvirt, mColVarItem);
                    il.Emit(OpCodes.Callvirt, mVarGetType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    // Stloc_S / Stloc
                    var lblDoStlocOp = il.Create(OpCodes.Ldloc, vCur);
                    var lblCheckStarg = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblCheckStlocOp);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stloc_S);
                    il.Emit(OpCodes.Beq, lblDoStlocOp);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stloc);
                    il.Emit(OpCodes.Bne_Un, lblCheckStarg);
                    il.Append(lblDoStlocOp);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tVarRef);
                    il.Emit(OpCodes.Stloc, vVd);
                    il.Emit(OpCodes.Ldloc, vVd);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vVd);
                    il.Emit(OpCodes.Callvirt, mVarGetType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    // Starg_S / Starg
                    var lblDoStarg = il.Create(OpCodes.Ldloc, vCur);
                    var lblCheckStfld = il.Create(OpCodes.Ldloc, vCode);
                    il.Append(lblCheckStarg);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Starg_S);
                    il.Emit(OpCodes.Beq, lblDoStarg);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Starg);
                    il.Emit(OpCodes.Bne_Un, lblCheckStfld);
                    il.Append(lblDoStarg);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tParamDef);
                    il.Emit(OpCodes.Stloc, vPd);
                    il.Emit(OpCodes.Ldloc, vPd);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vPd);
                    il.Emit(OpCodes.Callvirt, mPdGetParamType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    // Stfld (only argFromTop == 0 is value) / Stsfld
                    var lblDoStfld = il.Create(OpCodes.Ldloc, vCur);
                    var lblCheckStelem = il.Create(OpCodes.Nop);
                    il.Append(lblCheckStfld);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stsfld);
                    il.Emit(OpCodes.Beq, lblDoStfld);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stfld);
                    il.Emit(OpCodes.Bne_Un, lblCheckStelem);
                    il.Emit(OpCodes.Ldloc, vDepth);
                    il.Emit(OpCodes.Brtrue, lblRetFalse);
                    il.Append(lblDoStfld);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tFieldRef);
                    il.Emit(OpCodes.Stloc, vFr);
                    il.Emit(OpCodes.Ldloc, vFr);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vFr);
                    il.Emit(OpCodes.Callvirt, mFrGetFieldType);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    // Stelem_* (pops 3: array=2, index=1, value=0)
                    var lblIsStelem = il.Create(OpCodes.Ldloc, vDepth);
                    var lblCheckLdelem = il.Create(OpCodes.Nop);
                    il.Append(lblCheckStelem);
                    EmitBranchIfCodeInRange((int)Code.Stelem_I, (int)Code.Stelem_Ref, lblIsStelem);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stelem_Any);
                    il.Emit(OpCodes.Beq, lblIsStelem);
                    il.Emit(OpCodes.Br, lblCheckLdelem);

                    il.Append(lblIsStelem);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Beq, lblRetTrue); // index -> Int32
                    il.Emit(OpCodes.Ldloc, vDepth);
                    il.Emit(OpCodes.Brtrue, lblRetFalse); // array ref -> false
                    EmitBranchIfCodeInRange((int)Code.Stelem_I1, (int)Code.Stelem_I4, lblRetTrue);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Stelem_Any);
                    il.Emit(OpCodes.Bne_Un, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tTypeRef);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    // Ldelem_* / Ldelema (pops 2: array=1, index=0)
                    var lblIsLdelem = il.Create(OpCodes.Ldloc, vDepth);
                    var lblCheckIntOnly = il.Create(OpCodes.Nop);
                    il.Append(lblCheckLdelem);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldelema);
                    il.Emit(OpCodes.Beq, lblIsLdelem);
                    EmitBranchIfCodeInRange((int)Code.Ldelem_I1, (int)Code.Ldelem_Ref, lblIsLdelem);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Ldelem_Any);
                    il.Emit(OpCodes.Beq, lblIsLdelem);
                    il.Emit(OpCodes.Br, lblCheckIntOnly);

                    il.Append(lblIsLdelem);
                    il.Emit(OpCodes.Brfalse, lblRetTrue); // index == 0 -> Int32
                    il.Emit(OpCodes.Br, lblRetFalse);

                    // Always-integer consumers: Newarr, Switch, Brtrue*, Brfalse*, Bitwise/Shift/Not, Div_Un/Rem_Un, *_Ovf*
                    il.Append(lblCheckIntOnly);
                    foreach (var c in new[] { (int)Code.Newarr, (int)Code.Switch, (int)Code.Brtrue_S, (int)Code.Brtrue, (int)Code.Brfalse_S, (int)Code.Brfalse, (int)Code.Not, (int)Code.Div_Un, (int)Code.Rem_Un })
                    {
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, c);
                        il.Emit(OpCodes.Beq, lblRetTrue);
                    }
                    EmitBranchIfCodeInRange((int)Code.And, (int)Code.Shr_Un, lblRetTrue);
                    EmitBranchIfCodeInRange((int)Code.Add_Ovf, (int)Code.Sub_Ovf_Un, lblRetTrue);

                    // Stind_I1..Stind_I4 (argFromTop == 0 -> true)
                    var lblIsStindI = il.Create(OpCodes.Ldloc, vDepth);
                    var lblCheckBox = il.Create(OpCodes.Ldloc, vCode);
                    EmitBranchIfCodeInRange((int)Code.Stind_I1, (int)Code.Stind_I4, lblIsStindI);
                    il.Emit(OpCodes.Br, lblCheckBox);
                    il.Append(lblIsStindI);
                    il.Emit(OpCodes.Brfalse, lblRetTrue);
                    il.Emit(OpCodes.Br, lblRetFalse);

                    // Box
                    var lblCheckArith = il.Create(OpCodes.Nop);
                    il.Append(lblCheckBox);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Box);
                    il.Emit(OpCodes.Bne_Un, lblCheckArith);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Isinst, tTypeRef);
                    il.Emit(OpCodes.Stloc, vTr);
                    il.Emit(OpCodes.Br, lblTestType);

                    // Arithmetic binops: Add, Sub, Mul, Div, Rem
                    var lblIsArith = il.Create(OpCodes.Ldloc, vDepth);
                    var lblCheckCmp = il.Create(OpCodes.Nop);
                    il.Append(lblCheckArith);
                    EmitBranchIfCodeInRange((int)Code.Add, (int)Code.Div, lblIsArith);
                    il.Emit(OpCodes.Ldloc, vCode);
                    il.Emit(OpCodes.Ldc_I4, (int)Code.Rem);
                    il.Emit(OpCodes.Beq, lblIsArith);
                    il.Emit(OpCodes.Br, lblCheckCmp);

                    var lblArithTraceOut = il.Create(OpCodes.Ldc_I4_1);
                    il.Append(lblIsArith);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Bne_Un, lblArithTraceOut); // argFromTop == 0 -> trace output forward!
                    // argFromTop == 1: inspect RHS ins[k - 1]
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ble, lblArithTraceOut);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Call, mGetResultKind);
                    il.Emit(OpCodes.Stloc, vRhsKind);
                    il.Emit(OpCodes.Ldloc, vRhsKind);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Bge, lblRetFalse); // float RHS -> keep float!
                    il.Emit(OpCodes.Ldloc, vRhsKind);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Beq, lblRetTrue); // int32 RHS -> convert to Int32!

                    il.Append(lblArithTraceOut);
                    il.Emit(OpCodes.Stloc, vPassedBinOp);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vDepth);
                    il.Emit(OpCodes.Br, lblNextIter);

                    // Comparisons: Ceq..Clt_Un, Beq_S..Blt_Un_S, Beq..Blt_Un
                    var lblIsCmp = il.Create(OpCodes.Ldloc, vDepth);
                    il.Append(lblCheckCmp);
                    EmitBranchIfCodeInRange((int)Code.Ceq, (int)Code.Clt_Un, lblIsCmp);
                    EmitBranchIfCodeInRange((int)Code.Beq_S, (int)Code.Blt_Un_S, lblIsCmp);
                    EmitBranchIfCodeInRange((int)Code.Beq, (int)Code.Blt_Un, lblIsCmp);
                    il.Emit(OpCodes.Br, lblRetFalse);

                    var lblCmpArg0 = il.Create(OpCodes.Ldarg_3);
                    il.Append(lblIsCmp);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Bne_Un, lblCmpArg0);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ble, lblRetFalse);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Call, mGetResultKind);
                    il.Emit(OpCodes.Stloc, vRhsKind);
                    il.Emit(OpCodes.Ldloc, vRhsKind);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Beq, lblRetTrue);
                    il.Emit(OpCodes.Br, lblRetFalse);

                    il.Append(lblCmpArg0);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Beq, lblRetTrue);
                    il.Emit(OpCodes.Br, lblRetFalse);

                    // Dup / Neg reset depth = 0 and continue
                    il.Append(lblResetDepthCont);
                    il.Emit(OpCodes.Stloc, vDepth);
                    il.Emit(OpCodes.Br, lblNextIter);

                    // --- Step 4: Not consumed (depth >= pops) ---
                    il.Append(lblNotConsumed);
                    il.Emit(OpCodes.Ldc_I4, (int)FlowControl.Branch);
                    il.Emit(OpCodes.Beq, lblRetFallback);
                    il.Emit(OpCodes.Ldloc, vFlow);
                    il.Emit(OpCodes.Ldc_I4, (int)FlowControl.Return);
                    il.Emit(OpCodes.Beq, lblRetFallback);
                    il.Emit(OpCodes.Ldloc, vFlow);
                    il.Emit(OpCodes.Ldc_I4, (int)FlowControl.Throw);
                    il.Emit(OpCodes.Beq, lblRetFallback);

                    il.Emit(OpCodes.Ldloc, vDepth);
                    il.Emit(OpCodes.Ldloc, vPops);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Ldloc, vPushes);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vDepth);

                    il.Append(lblNextIter);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vK);

                    il.Append(lblLoopCond);
                    il.Emit(OpCodes.Ldloc, vLimit);
                    il.Emit(OpCodes.Blt, lblLoopBody);
                    il.Emit(OpCodes.Br, lblRetFallback);

                    il.Append(lblTestType);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldloc, vTr);
                    il.Emit(OpCodes.Callvirt, mTrGetFullName);
                    il.Emit(OpCodes.Call, mIsInt32Name);
                    il.Emit(OpCodes.Ret);

                    il.Append(lblRetFallback);
                    il.Emit(OpCodes.Brfalse, lblRetFalse);
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Ret);

                    il.Append(lblRetFalse);
                    il.Emit(OpCodes.Ret);
                    il.Append(lblRetTrue);
                    il.Emit(OpCodes.Ret);
                }
                dmdCecilType.Methods.Add(mNeedsI4);

                var mSan = new MethodDefinition(
                    "SanitizeMonoCompatIL",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mSan.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, tMethodDef));
                {
                    var vBody = new VariableDefinition(tMethodBody);
                    var vIns = new VariableDefinition(tColInstr);
                    var vVars = new VariableDefinition(tColVarDef);
                    var vMod = new VariableDefinition(tBool);
                    var vI = new VariableDefinition(tInt32);
                    var vOp = new VariableDefinition(tOpCode);
                    var vCode = new VariableDefinition(tInt32);
                    var vCur = new VariableDefinition(tInstr);
                    var vVd = new VariableDefinition(tVarDef);
                    var vVt = new VariableDefinition(tTypeRef);
                    var vFn = new VariableDefinition(tString);
                    var vIsSingle = new VariableDefinition(tBool);
                    var vJ = new VariableDefinition(tInt32);
                    var vInstJ = new VariableDefinition(tInstr);
                    var vKPrev = new VariableDefinition(tInt32);
                    var vKCur = new VariableDefinition(tInt32);
                    var vInsPos = new VariableDefinition(tInt32);
                    foreach (var v in new[] { vBody, vIns, vVars, vMod, vI, vOp, vCode, vCur, vVd, vVt, vFn, vIsSingle, vJ, vInstJ, vKPrev, vKCur, vInsPos })
                        mSan.Body.Variables.Add(v);
                    mSan.Body.InitLocals = true;

                    var il = mSan.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ret);
                    var catchStart = il.Create(OpCodes.Pop);
                    var lblLeaveEnd = il.Create(OpCodes.Leave, endRet);

                    // Helper to emit: vCode = (int)ins[indexPush].OpCode.Code
                    void EmitLoadCodeFromInstOnStack()
                    {
                        il.Emit(OpCodes.Callvirt, mInsGetOpCode);
                        il.Emit(OpCodes.Stloc, vOp);
                        il.Emit(OpCodes.Ldloca, vOp);
                        il.Emit(OpCodes.Call, mOpGetCode);
                        il.Emit(OpCodes.Stloc, vCode);
                    }

                    // Helper to branch to skipLbl unless vCode is Add(87), Sub(88), Mul(89), Div(90), or Rem(92)
                    void EmitBranchIfNotArithBinOp(Instruction skipLbl)
                    {
                        var lblOk = il.Create(OpCodes.Nop);
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, (int)Code.Rem);
                        il.Emit(OpCodes.Beq, lblOk);
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, (int)Code.Add);
                        il.Emit(OpCodes.Blt, skipLbl);
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, (int)Code.Div);
                        il.Emit(OpCodes.Bgt, skipLbl);
                        il.Append(lblOk);
                    }

                    var tryStart = il.Create(OpCodes.Ldarg_0);
                    il.Append(tryStart);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMdHasBody);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMdGetBody);
                    il.Emit(OpCodes.Stloc, vBody);
                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Callvirt, mBodyGetIns);
                    il.Emit(OpCodes.Stloc, vIns);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Blt, lblLeaveEnd);

                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Callvirt, mBodyGetVars);
                    il.Emit(OpCodes.Stloc, vVars);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vMod);

                    // RetargetInserted(body, oldTarget, newTarget)
                    var mRetarget = new MethodDefinition(
                        "RetargetInserted",
                        MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                        tVoid);
                    mRetarget.Parameters.Add(new ParameterDefinition("body", ParameterAttributes.None, tMethodBody));
                    mRetarget.Parameters.Add(new ParameterDefinition("oldTarget", ParameterAttributes.None, tInstr));
                    mRetarget.Parameters.Add(new ParameterDefinition("newTarget", ParameterAttributes.None, tInstr));
                    {
                        var rIns = new VariableDefinition(tColInstr);
                        var rK = new VariableDefinition(tInt32);
                        var rCur = new VariableDefinition(tInstr);
                        var rOp = new VariableDefinition(tObject);
                        var rArr = new VariableDefinition(tInstrArr);
                        var rS = new VariableDefinition(tInt32);
                        var rEhs = new VariableDefinition(tColExHandler);
                        var rEh = new VariableDefinition(tExHandler);
                        foreach (var rv in new[] { rIns, rK, rCur, rOp, rArr, rS, rEhs, rEh })
                            mRetarget.Body.Variables.Add(rv);
                        mRetarget.Body.InitLocals = true;

                        var ril = mRetarget.Body.GetILProcessor();
                        var rEnd = ril.Create(OpCodes.Ret);

                        ril.Emit(OpCodes.Ldarg_0);
                        ril.Emit(OpCodes.Callvirt, mBodyGetIns);
                        ril.Emit(OpCodes.Stloc, rIns);
                        ril.Emit(OpCodes.Ldc_I4_0);
                        ril.Emit(OpCodes.Stloc, rK);

                        var rInsCond = ril.Create(OpCodes.Ldloc, rK);
                        var rInsBody = ril.Create(OpCodes.Ldloc, rIns);
                        var rInsInc = ril.Create(OpCodes.Ldloc, rK);
                        var rCheckEhs = ril.Create(OpCodes.Ldarg_0);
                        ril.Emit(OpCodes.Br, rInsCond);

                        ril.Append(rInsBody);
                        ril.Emit(OpCodes.Ldloc, rK);
                        ril.Emit(OpCodes.Callvirt, mColInsItem);
                        ril.Emit(OpCodes.Stloc, rCur);
                        ril.Emit(OpCodes.Ldloc, rCur);
                        ril.Emit(OpCodes.Ldarg_2);
                        ril.Emit(OpCodes.Beq, rInsInc);
                        ril.Emit(OpCodes.Ldloc, rCur);
                        ril.Emit(OpCodes.Callvirt, mInsGetOperand);
                        ril.Emit(OpCodes.Stloc, rOp);
                        ril.Emit(OpCodes.Ldloc, rOp);
                        ril.Emit(OpCodes.Ldarg_1);
                        var rNotSingle = ril.Create(OpCodes.Ldloc, rOp);
                        ril.Emit(OpCodes.Bne_Un, rNotSingle);
                        ril.Emit(OpCodes.Ldloc, rCur);
                        ril.Emit(OpCodes.Ldarg_2);
                        ril.Emit(OpCodes.Callvirt, mInsSetOperand);
                        ril.Emit(OpCodes.Br, rInsInc);

                        ril.Append(rNotSingle);
                        ril.Emit(OpCodes.Isinst, tInstrArr);
                        ril.Emit(OpCodes.Stloc, rArr);
                        ril.Emit(OpCodes.Ldloc, rArr);
                        ril.Emit(OpCodes.Brfalse, rInsInc);
                        ril.Emit(OpCodes.Ldc_I4_0);
                        ril.Emit(OpCodes.Stloc, rS);
                        var rSwCond = ril.Create(OpCodes.Ldloc, rS);
                        var rSwBody = ril.Create(OpCodes.Ldloc, rArr);
                        var rSwInc = ril.Create(OpCodes.Ldloc, rS);
                        ril.Emit(OpCodes.Br, rSwCond);

                        ril.Append(rSwBody);
                        ril.Emit(OpCodes.Ldloc, rS);
                        ril.Emit(OpCodes.Ldelem_Ref);
                        ril.Emit(OpCodes.Ldarg_1);
                        ril.Emit(OpCodes.Bne_Un, rSwInc);
                        ril.Emit(OpCodes.Ldloc, rArr);
                        ril.Emit(OpCodes.Ldloc, rS);
                        ril.Emit(OpCodes.Ldarg_2);
                        ril.Emit(OpCodes.Stelem_Ref);

                        ril.Append(rSwInc);
                        ril.Emit(OpCodes.Ldc_I4_1);
                        ril.Emit(OpCodes.Add);
                        ril.Emit(OpCodes.Stloc, rS);

                        ril.Append(rSwCond);
                        ril.Emit(OpCodes.Ldloc, rArr);
                        ril.Emit(OpCodes.Ldlen);
                        ril.Emit(OpCodes.Conv_I4);
                        ril.Emit(OpCodes.Blt, rSwBody);

                        ril.Append(rInsInc);
                        ril.Emit(OpCodes.Ldc_I4_1);
                        ril.Emit(OpCodes.Add);
                        ril.Emit(OpCodes.Stloc, rK);

                        ril.Append(rInsCond);
                        ril.Emit(OpCodes.Ldloc, rIns);
                        ril.Emit(OpCodes.Callvirt, mColInsCount);
                        ril.Emit(OpCodes.Blt, rInsBody);

                        // ExceptionHandlers
                        ril.Append(rCheckEhs);
                        ril.Emit(OpCodes.Callvirt, mBodyHasEhs);
                        ril.Emit(OpCodes.Brfalse, rEnd);
                        ril.Emit(OpCodes.Ldarg_0);
                        ril.Emit(OpCodes.Callvirt, mBodyGetEhs);
                        ril.Emit(OpCodes.Stloc, rEhs);
                        ril.Emit(OpCodes.Ldc_I4_0);
                        ril.Emit(OpCodes.Stloc, rK);
                        var rEhCond = ril.Create(OpCodes.Ldloc, rK);
                        var rEhBody = ril.Create(OpCodes.Ldloc, rEhs);
                        ril.Emit(OpCodes.Br, rEhCond);

                        ril.Append(rEhBody);
                        ril.Emit(OpCodes.Ldloc, rK);
                        ril.Emit(OpCodes.Callvirt, mColEhItem);
                        ril.Emit(OpCodes.Stloc, rEh);

                        void EmitEhPatch(MethodReference getter, MethodReference setter)
                        {
                            var lblNext = ril.Create(OpCodes.Nop);
                            ril.Emit(OpCodes.Ldloc, rEh);
                            ril.Emit(OpCodes.Callvirt, getter);
                            ril.Emit(OpCodes.Ldarg_1);
                            ril.Emit(OpCodes.Bne_Un, lblNext);
                            ril.Emit(OpCodes.Ldloc, rEh);
                            ril.Emit(OpCodes.Ldarg_2);
                            ril.Emit(OpCodes.Callvirt, setter);
                            ril.Append(lblNext);
                        }
                        EmitEhPatch(mEhGetTryStart, mEhSetTryStart);
                        EmitEhPatch(mEhGetTryEnd, mEhSetTryEnd);
                        EmitEhPatch(mEhGetHStart, mEhSetHStart);
                        EmitEhPatch(mEhGetHEnd, mEhSetHEnd);
                        EmitEhPatch(mEhGetFStart, mEhSetFStart);

                        ril.Emit(OpCodes.Ldloc, rK);
                        ril.Emit(OpCodes.Ldc_I4_1);
                        ril.Emit(OpCodes.Add);
                        ril.Emit(OpCodes.Stloc, rK);

                        ril.Append(rEhCond);
                        ril.Emit(OpCodes.Ldloc, rEhs);
                        ril.Emit(OpCodes.Callvirt, mColEhCount);
                        ril.Emit(OpCodes.Blt, rEhBody);

                        ril.Append(rEnd);
                    }
                    dmdCecilType.Methods.Add(mRetarget);

                    var vConvIns = new VariableDefinition(tInstr);
                    var vOrigIns = new VariableDefinition(tInstr);
                    mSan.Body.Variables.Add(vConvIns);
                    mSan.Body.Variables.Add(vOrigIns);

                    // Pass 1: 4-instruction `intLoad ; add/sub/mul/div/rem ; floatLoad ; add/sub/mul/div/rem`
                    // (e.g. SpaceCore NPC.draw `ldc.i4* ; mul ; ldloc <float> ; mul`)
                    var lblLoopCond = il.Create(OpCodes.Ldloc, vI);
                    var lblLoopBody = il.Create(OpCodes.Ldloc, vIns);
                    var lblLoopInc = il.Create(OpCodes.Ldloc, vI);
                    var lblAfterLoop = il.Create(OpCodes.Ldloc, vMod);

                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Br, lblLoopCond);

                    // Check ins[i - 1] is Add/Sub/Mul/Div/Rem
                    il.Append(lblLoopBody);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    EmitLoadCodeFromInstOnStack();
                    EmitBranchIfNotArithBinOp(lblLoopInc);

                    // Check ins[i - 2] is int32-compatible load
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Call, mGetKind);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Bne_Un, lblLoopInc);

                    // Check ins[i + 1] is Add/Sub/Mul/Div/Rem
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    EmitLoadCodeFromInstOnStack();
                    EmitBranchIfNotArithBinOp(lblLoopInc);

                    // Check ins[i] is pure 0-pop Single(2) or Double(3) load
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Stloc, vCur);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Callvirt, mInsGetOpCode);
                    il.Emit(OpCodes.Stloc, vOp);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetPop);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Pop0);
                    il.Emit(OpCodes.Bne_Un, lblLoopInc);

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Call, mGetKind);
                    il.Emit(OpCodes.Stloc, vKCur);
                    il.Emit(OpCodes.Ldloc, vKCur);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Blt, lblLoopInc);

                    // Branch/Switch/EH target safety guard on interior instructions ins[i-1], ins[i], ins[i+1]
                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Call, mIsBranchOrEhTarget);
                    il.Emit(OpCodes.Brtrue, lblLoopInc);

                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Call, mIsBranchOrEhTarget);
                    il.Emit(OpCodes.Brtrue, lblLoopInc);

                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Call, mIsBranchOrEhTarget);
                    il.Emit(OpCodes.Brtrue, lblLoopInc);

                    // Insert Conv_R4 (kCur==2) or Conv_R8 (kCur==3) before ins[i] + RetargetInserted
                    var lblUseR8 = il.Create(OpCodes.Ldsfld, CecilOp("Conv_R8"));
                    var lblCreateConvF = il.Create(OpCodes.Call, mInsCreate);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Stloc, vOrigIns);
                    il.Emit(OpCodes.Ldloc, vKCur);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Bne_Un, lblUseR8);
                    il.Emit(OpCodes.Ldsfld, CecilOp("Conv_R4"));
                    il.Emit(OpCodes.Br, lblCreateConvF);
                    il.Append(lblUseR8);
                    il.Append(lblCreateConvF);
                    il.Emit(OpCodes.Stloc, vConvIns);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldloc, vConvIns);
                    il.Emit(OpCodes.Callvirt, mColInsInsert);
                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Ldloc, vOrigIns);
                    il.Emit(OpCodes.Ldloc, vConvIns);
                    il.Emit(OpCodes.Call, mRetarget);

                    // Emit Conv_I4 at i + 3 only when forward stack-depth consumer trace proves Int32 is expected
                    var lblSkipConvI4 = il.Create(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Bge, lblSkipConvI4);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldc_I4_1); // fromPass1 = true
                    il.Emit(OpCodes.Call, mNeedsI4);
                    il.Emit(OpCodes.Brfalse, lblSkipConvI4);

                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldsfld, CecilOp("Conv_I4"));
                    il.Emit(OpCodes.Call, mInsCreate);
                    il.Emit(OpCodes.Callvirt, mColInsInsert);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vMod);
                    il.Emit(OpCodes.Br, lblLoopInc);

                    il.Append(lblSkipConvI4);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vMod);

                    il.Append(lblLoopInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);

                    il.Append(lblLoopCond);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Blt, lblLoopBody);

                    // Pass 2 (v3.0.12 hardened): Fix ALL 3-instruction mixed int/float arithmetic sequences
                    // (`intLoad ; floatLoad ; add/sub/mul/div/rem` AND reversed `floatLoad ; intLoad ; add/sub/mul/div/rem`),
                    // requiring ins[i] to be a pure 0-pop load (never unary Conv_*!) + branch/EH target guard + forward ConsumerNeedsInt32!
                    var lblLitCond = il.Create(OpCodes.Ldloc, vI);
                    var lblLitBody = il.Create(OpCodes.Ldloc, vIns);
                    var lblLitInc = il.Create(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Br, lblLitCond);

                    // Check ins[i + 1] is Add/Sub/Mul/Div/Rem
                    il.Append(lblLitBody);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    EmitLoadCodeFromInstOnStack();
                    EmitBranchIfNotArithBinOp(lblLitInc);

                    // Require ins[i] to be a pure 0-pop load (rejects unary Conv_I1/I2/I4/U1/U2/U4 etc.!)
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Stloc, vCur);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Callvirt, mInsGetOpCode);
                    il.Emit(OpCodes.Stloc, vOp);
                    il.Emit(OpCodes.Ldloca, vOp);
                    il.Emit(OpCodes.Call, mOpGetPop);
                    il.Emit(OpCodes.Ldc_I4, (int)StackBehaviour.Pop0);
                    il.Emit(OpCodes.Bne_Un, lblLitInc);

                    // kPrev = GetIntOrFloatKind(method, ins[i - 1]); kCur = GetIntOrFloatKind(method, ins[i]);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Call, mGetKind);
                    il.Emit(OpCodes.Stloc, vKPrev);

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Call, mGetKind);
                    il.Emit(OpCodes.Stloc, vKCur);

                    var lblCheckCaseB = il.Create(OpCodes.Ldloc, vKCur);
                    var lblDoPass2Insert = il.Create(OpCodes.Ldloc, vBody);

                    // Case A: kPrev == 1 (int) && kCur >= 2 (Single=2 / Double=3) -> insert at i
                    il.Emit(OpCodes.Ldloc, vKPrev);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Bne_Un, lblCheckCaseB);
                    il.Emit(OpCodes.Ldloc, vKCur);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Blt, lblLitInc);
                    il.Emit(OpCodes.Ldloc, vKCur);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Ceq);
                    il.Emit(OpCodes.Stloc, vIsSingle);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Stloc, vInsPos);
                    il.Emit(OpCodes.Br, lblDoPass2Insert);

                    // Case B: kCur == 1 (int, pure 0-pop load) && kPrev >= 2 (Single=2 / Double=3) -> insert at i + 1 (right before binop)
                    il.Append(lblCheckCaseB);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Bne_Un, lblLitInc);
                    il.Emit(OpCodes.Ldloc, vKPrev);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Blt, lblLitInc);
                    il.Emit(OpCodes.Ldloc, vKPrev);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Ceq);
                    il.Emit(OpCodes.Stloc, vIsSingle);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vInsPos);

                    // Branch/Switch/EH target safety guard on interior instructions ins[i] and ins[i+1]
                    il.Append(lblDoPass2Insert);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Call, mIsBranchOrEhTarget);
                    il.Emit(OpCodes.Brtrue, lblLitInc);

                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Call, mIsBranchOrEhTarget);
                    il.Emit(OpCodes.Brtrue, lblLitInc);

                    // origIns = ins[vInsPos]; convIns = Create(Conv_R4/R8); ins.Insert(vInsPos, convIns); RetargetInserted(body, origIns, convIns);
                    var lblLitUseR8 = il.Create(OpCodes.Ldsfld, CecilOp("Conv_R8"));
                    var lblLitCreate = il.Create(OpCodes.Call, mInsCreate);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vInsPos);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Stloc, vOrigIns);
                    il.Emit(OpCodes.Ldloc, vIsSingle);
                    il.Emit(OpCodes.Brfalse, lblLitUseR8);
                    il.Emit(OpCodes.Ldsfld, CecilOp("Conv_R4"));
                    il.Emit(OpCodes.Br, lblLitCreate);
                    il.Append(lblLitUseR8);
                    il.Append(lblLitCreate);
                    il.Emit(OpCodes.Stloc, vConvIns);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vInsPos);
                    il.Emit(OpCodes.Ldloc, vConvIns);
                    il.Emit(OpCodes.Callvirt, mColInsInsert);
                    il.Emit(OpCodes.Ldloc, vBody);
                    il.Emit(OpCodes.Ldloc, vOrigIns);
                    il.Emit(OpCodes.Ldloc, vConvIns);
                    il.Emit(OpCodes.Call, mRetarget);

                    // Emit Conv_I4 at i + 3 only when forward stack-depth consumer trace proves Int32 is expected
                    var lblLitSkipConvI4 = il.Create(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Bge, lblLitSkipConvI4);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldc_I4_0); // fromPass1 = false
                    il.Emit(OpCodes.Call, mNeedsI4);
                    il.Emit(OpCodes.Brfalse, lblLitSkipConvI4);

                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Ldsfld, CecilOp("Conv_I4"));
                    il.Emit(OpCodes.Call, mInsCreate);
                    il.Emit(OpCodes.Callvirt, mColInsInsert);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_3);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vMod);
                    il.Emit(OpCodes.Br, lblLitInc);

                    il.Append(lblLitSkipConvI4);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vMod);

                    il.Append(lblLitInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);

                    il.Append(lblLitCond);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Sub);
                    il.Emit(OpCodes.Blt, lblLitBody);

                    // if (!modified) leave endRet;
                    il.Append(lblAfterLoop);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // Widen all short branch opcodes so inserted instructions can never overflow sbyte offsets
                    var lblWidenCond = il.Create(OpCodes.Ldloc, vJ);
                    var lblWidenBody = il.Create(OpCodes.Ldloc, vIns);
                    var lblWidenInc = il.Create(OpCodes.Ldloc, vJ);

                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vJ);
                    il.Emit(OpCodes.Br, lblWidenCond);

                    il.Append(lblWidenBody);
                    il.Emit(OpCodes.Ldloc, vJ);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Stloc, vInstJ);
                    il.Emit(OpCodes.Ldloc, vInstJ);
                    EmitLoadCodeFromInstOnStack();

                    var widenPairs = new (int shortCode, string longField)[]
                    {
                        (42, "Br"), (43, "Brfalse"), (44, "Brtrue"), (45, "Beq"),
                        (46, "Bge"), (47, "Bgt"), (48, "Ble"), (49, "Blt"),
                        (50, "Bne_Un"), (51, "Bge_Un"), (52, "Bgt_Un"), (53, "Ble_Un"),
                        (54, "Blt_Un"), (188, "Leave")
                    };
                    foreach (var (sc, lf) in widenPairs)
                    {
                        var lblSkip = il.Create(OpCodes.Nop);
                        il.Emit(OpCodes.Ldloc, vCode);
                        il.Emit(OpCodes.Ldc_I4, sc);
                        il.Emit(OpCodes.Bne_Un, lblSkip);
                        il.Emit(OpCodes.Ldloc, vInstJ);
                        il.Emit(OpCodes.Ldsfld, CecilOp(lf));
                        il.Emit(OpCodes.Callvirt, mInsSetOpCode);
                        il.Emit(OpCodes.Br, lblWidenInc);
                        il.Append(lblSkip);
                    }

                    il.Append(lblWidenInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vJ);

                    il.Append(lblWidenCond);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Blt, lblWidenBody);

                    il.Append(lblLeaveEnd);

                    // catch (Exception) { }
                    il.Append(catchStart);
                    il.Emit(OpCodes.Leave, endRet);

                    il.Append(endRet);

                    mSan.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = tryStart,
                        TryEnd = catchStart,
                        HandlerStart = catchStart,
                        HandlerEnd = endRet,
                    });
                }
                dmdCecilType.Methods.Add(mSan);

                // 1i. Universal 0% JIT DMD Visibility Helper: DMDCecilGenerator.AllowDmdAccesses(MethodDefinition method)
                //     Covers ALL DynamicMethodDefinitions (AccessTools.FieldRefAccess, MethodDelegate, FastAccess,
                //     MethodInvoker, ReversePatch, PatchFunctions.UpdateWrapper, etc.) by calling native
                //     sdv_harmony_allow_method / sdv_harmony_allow_field on every non-public method/field operand!
                //     On ARM64 JIT both P/Invokes return immediately; on non-iOS Linux tests EntryPointNotFoundException
                //     disables native calls cleanly on first miss with zero runtime overhead afterwards.
                var mmInternalRef = mod.ModuleReferences.FirstOrDefault(r => r.Name == "__Internal");
                if (mmInternalRef == null)
                {
                    mmInternalRef = new ModuleReference("__Internal");
                    mod.ModuleReferences.Add(mmInternalRef);
                }
                var tIntPtr = mod.TypeSystem.IntPtr;
                var tFieldInfo = RefIn(coreScope, "System.Reflection", "FieldInfo");
                var tRuntimeMethodHandle = RefIn(coreScope, "System", "RuntimeMethodHandle", true);
                var tRuntimeFieldHandle = RefIn(coreScope, "System", "RuntimeFieldHandle", true);
                var tMemberRef = RefIn(cecilScope, "Mono.Cecil", "MemberReference");
                var tMetaScope = RefIn(cecilScope, "Mono.Cecil", "IMetadataScope");
                var mMemGetDeclType = MRef(tMemberRef, "get_DeclaringType", tTypeRef, true);
                var mTrGetScope = MRef(tTypeRef, "get_Scope", tMetaScope, true);
                var mMdGetModule = MRef(tMemberRef, "get_Module", tModDef, true);
                var mFiGetIsPublic = MRef(tFieldInfo, "get_IsPublic", tBool, true);
                var mFiGetHandle = MRef(tFieldInfo, "get_FieldHandle", tRuntimeFieldHandle, true);
                var mRfhGetVal = MRef(tRuntimeFieldHandle, "get_Value", tIntPtr, true);
                var mMbGetIsPublic = MRef(tMethodBase, "get_IsPublic", tBool, true);
                var mMbGetContainsGP = MRef(tMethodBase, "get_ContainsGenericParameters", tBool, true);
                var mMbGetHandle = MRef(tMethodBase, "get_MethodHandle", tRuntimeMethodHandle, true);
                var mRmhGetVal = MRef(tRuntimeMethodHandle, "get_Value", tIntPtr, true);
                var mIntPtrZero = MRef(tIntPtr, "op_Equality", tBool, false, tIntPtr, tIntPtr);
                var fIntPtrZero = new FieldReference("Zero", tIntPtr, tIntPtr);

                var reflHelperType = mod.GetType("MonoMod.Utils.ReflectionHelper")
                    ?? throw new Exception("Missing MonoMod.Utils.ReflectionHelper");
                var mResolveFieldRef = reflHelperType.Methods.First(m =>
                    m.Name == "ResolveReflection" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "FieldReference");
                var mResolveMethodRef = reflHelperType.Methods.First(m =>
                    m.Name == "ResolveReflection" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "MethodReference");

                var fAllowDisabled = new FieldDefinition("_allowNativeDisabled", FieldAttributes.Private | FieldAttributes.Static, tBool);
                dmdCecilType.Fields.Add(fAllowDisabled);

                var pAllowMethod = new MethodDefinition(
                    "NativeAllowMethod",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.PInvokeImpl | MethodAttributes.HideBySig,
                    tVoid)
                {
                    ImplAttributes = MethodImplAttributes.PreserveSig,
                    PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl, "sdv_harmony_allow_method", mmInternalRef),
                };
                pAllowMethod.Parameters.Add(new ParameterDefinition("monoMethod", ParameterAttributes.None, tIntPtr));
                dmdCecilType.Methods.Add(pAllowMethod);

                var pAllowField = new MethodDefinition(
                    "NativeAllowField",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.PInvokeImpl | MethodAttributes.HideBySig,
                    tVoid)
                {
                    ImplAttributes = MethodImplAttributes.PreserveSig,
                    PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl, "sdv_harmony_allow_field", mmInternalRef),
                };
                pAllowField.Parameters.Add(new ParameterDefinition("monoField", ParameterAttributes.None, tIntPtr));
                dmdCecilType.Methods.Add(pAllowField);

                // SafeAllow(IntPtr handle, bool isField): calls __Internal P/Invoke inside try/catch(Exception)
                // so missing native symbol on non-iOS hosts sets _allowNativeDisabled = true cleanly with zero extra TypeRefs.
                var mSafeAllow = new MethodDefinition(
                    "SafeAllowNative",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mSafeAllow.Parameters.Add(new ParameterDefinition("handle", ParameterAttributes.None, tIntPtr));
                mSafeAllow.Parameters.Add(new ParameterDefinition("isField", ParameterAttributes.None, tBool));
                {
                    var sil = mSafeAllow.Body.GetILProcessor();
                    var sRet = sil.Create(OpCodes.Ret);
                    sil.Emit(OpCodes.Ldsfld, fAllowDisabled);
                    sil.Emit(OpCodes.Brtrue, sRet);
                    sil.Emit(OpCodes.Ldarg_0);
                    sil.Emit(OpCodes.Ldsfld, fIntPtrZero);
                    sil.Emit(OpCodes.Call, mIntPtrZero);
                    sil.Emit(OpCodes.Brtrue, sRet);

                    var sTry = sil.Create(OpCodes.Ldarg_1);
                    var sMethod = sil.Create(OpCodes.Ldarg_0);
                    var sCatch = sil.Create(OpCodes.Pop);
                    sil.Append(sTry);
                    sil.Emit(OpCodes.Brfalse, sMethod);
                    sil.Emit(OpCodes.Ldarg_0);
                    sil.Emit(OpCodes.Call, pAllowField);
                    sil.Emit(OpCodes.Leave, sRet);
                    sil.Append(sMethod);
                    sil.Emit(OpCodes.Call, pAllowMethod);
                    sil.Emit(OpCodes.Leave, sRet);
                    sil.Append(sCatch);
                    sil.Emit(OpCodes.Ldc_I4_1);
                    sil.Emit(OpCodes.Stsfld, fAllowDisabled);
                    sil.Emit(OpCodes.Leave, sRet);
                    sil.Append(sRet);

                    mSafeAllow.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = sTry,
                        TryEnd = sCatch,
                        HandlerStart = sCatch,
                        HandlerEnd = sRet,
                    });
                }
                dmdCecilType.Methods.Add(mSafeAllow);

                var mAllowDmd = new MethodDefinition(
                    "AllowDmdAccesses",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mAllowDmd.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, tMethodDef));
                {
                    var vModDef = new VariableDefinition(tModDef);
                    var vIns = new VariableDefinition(tColInstr);
                    var vI = new VariableDefinition(tInt32);
                    var vOp = new VariableDefinition(tObject);
                    var vFr = new VariableDefinition(tFieldRef);
                    var vMr = new VariableDefinition(tSanMethodRef);
                    var vDeclTr = new VariableDefinition(tTypeRef);
                    var vFi = new VariableDefinition(tFieldInfo);
                    var vMb = new VariableDefinition(tMethodBase);
                    var vRfh = new VariableDefinition(tRuntimeFieldHandle);
                    var vRmh = new VariableDefinition(tRuntimeMethodHandle);
                    foreach (var v in new[] { vModDef, vIns, vI, vOp, vFr, vMr, vDeclTr, vFi, vMb, vRfh, vRmh })
                        mAllowDmd.Body.Variables.Add(v);
                    mAllowDmd.Body.InitLocals = true;

                    var il = mAllowDmd.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ret);

                    il.Emit(OpCodes.Ldsfld, fAllowDisabled);
                    il.Emit(OpCodes.Brtrue, endRet);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Brfalse, endRet);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMdHasBody);
                    il.Emit(OpCodes.Brfalse, endRet);

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMdGetModule);
                    il.Emit(OpCodes.Stloc, vModDef);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mMdGetBody);
                    il.Emit(OpCodes.Callvirt, mBodyGetIns);
                    il.Emit(OpCodes.Stloc, vIns);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Brfalse, endRet);

                    var lblCond = il.Create(OpCodes.Ldsfld, fAllowDisabled);
                    var lblBody = il.Create(OpCodes.Ldloc, vIns);
                    var lblInc = il.Create(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Br, lblCond);

                    il.Append(lblBody);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Callvirt, mColInsItem);
                    il.Emit(OpCodes.Callvirt, mInsGetOperand);
                    il.Emit(OpCodes.Stloc, vOp);
                    il.Emit(OpCodes.Ldloc, vOp);
                    il.Emit(OpCodes.Brfalse, lblInc);

                    // Per-operand try { FieldReference | MethodReference } catch (Exception) {}
                    var opTryStart = il.Create(OpCodes.Ldloc, vOp);
                    var lblCheckMr = il.Create(OpCodes.Ldloc, vOp);
                    var lblLeaveInc = il.Create(OpCodes.Leave, lblInc);
                    var catchGen = il.Create(OpCodes.Pop);

                    il.Append(opTryStart);
                    il.Emit(OpCodes.Isinst, tFieldRef);
                    il.Emit(OpCodes.Stloc, vFr);
                    il.Emit(OpCodes.Ldloc, vFr);
                    il.Emit(OpCodes.Brfalse, lblCheckMr);
                    il.Emit(OpCodes.Ldloc, vFr);
                    il.Emit(OpCodes.Callvirt, mMemGetDeclType);
                    il.Emit(OpCodes.Stloc, vDeclTr);
                    il.Emit(OpCodes.Ldloc, vDeclTr);
                    il.Emit(OpCodes.Brfalse, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vDeclTr);
                    il.Emit(OpCodes.Callvirt, mTrGetScope);
                    il.Emit(OpCodes.Ldloc, vModDef);
                    il.Emit(OpCodes.Beq, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vFr);
                    il.Emit(OpCodes.Call, mResolveFieldRef);
                    il.Emit(OpCodes.Stloc, vFi);
                    il.Emit(OpCodes.Ldloc, vFi);
                    il.Emit(OpCodes.Brfalse, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vFi);
                    il.Emit(OpCodes.Callvirt, mFiGetIsPublic);
                    il.Emit(OpCodes.Brtrue, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vFi);
                    il.Emit(OpCodes.Callvirt, mFiGetHandle);
                    il.Emit(OpCodes.Stloc, vRfh);
                    il.Emit(OpCodes.Ldloca, vRfh);
                    il.Emit(OpCodes.Call, mRfhGetVal);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Call, mSafeAllow);
                    il.Emit(OpCodes.Leave, lblInc);

                    il.Append(lblCheckMr);
                    il.Emit(OpCodes.Isinst, tSanMethodRef);
                    il.Emit(OpCodes.Stloc, vMr);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Brfalse, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Callvirt, mMemGetDeclType);
                    il.Emit(OpCodes.Stloc, vDeclTr);
                    il.Emit(OpCodes.Ldloc, vDeclTr);
                    il.Emit(OpCodes.Brfalse, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vDeclTr);
                    il.Emit(OpCodes.Callvirt, mTrGetScope);
                    il.Emit(OpCodes.Ldloc, vModDef);
                    il.Emit(OpCodes.Beq, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vMr);
                    il.Emit(OpCodes.Call, mResolveMethodRef);
                    il.Emit(OpCodes.Stloc, vMb);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Brfalse, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Callvirt, mMbGetIsPublic);
                    il.Emit(OpCodes.Brtrue, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Callvirt, mMbGetContainsGP);
                    il.Emit(OpCodes.Brtrue, lblLeaveInc);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Callvirt, mMbGetHandle);
                    il.Emit(OpCodes.Stloc, vRmh);
                    il.Emit(OpCodes.Ldloca, vRmh);
                    il.Emit(OpCodes.Call, mRmhGetVal);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Call, mSafeAllow);
                    il.Append(lblLeaveInc);

                    il.Append(catchGen);
                    il.Emit(OpCodes.Leave, lblInc);

                    il.Append(lblInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);

                    il.Append(lblCond);
                    il.Emit(OpCodes.Brtrue, endRet);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mColInsCount);
                    il.Emit(OpCodes.Blt, lblBody);
                    il.Append(endRet);

                    mAllowDmd.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = opTryStart,
                        TryEnd = catchGen,
                        HandlerStart = catchGen,
                        HandlerEnd = lblInc,
                    });
                }
                dmdCecilType.Methods.Add(mAllowDmd);

                // Hook SanitizeMonoCompatIL(V_0.clone) AND AllowDmdAccesses(V_0.def) right at `ldstr "MONOMOD_DMD_DUMP"` in _Generate!
                // Note: V_0.def retains DynamicMethodDefinition's CecilSourcedModule metadata so ReflectionHelper.ResolveReflection
                // resolves every imported FieldReference/MethodReference cleanly (whereas V_0.clone's bare AssemblyNameReferences NRE)!
                // Mutate the existing ldstr instruction in-place to `ldloc.0` so ALL branches targeting it
                // (notably `brfalse.s` when !def.HasThis) automatically execute both helpers!
                var dumpLdstr = genMethod.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Ldstr && (string)i.Operand == "MONOMOD_DMD_DUMP")
                    ?? throw new Exception("Could not find ldstr \"MONOMOD_DMD_DUMP\" in DMDCecilGenerator._Generate");
                dumpLdstr.OpCode = OpCodes.Ldloc_0;
                dumpLdstr.Operand = null;
                gil.InsertAfter(dumpLdstr, gil.Create(OpCodes.Ldstr, "MONOMOD_DMD_DUMP"));
                gil.InsertAfter(dumpLdstr, gil.Create(OpCodes.Call, mAllowDmd));
                gil.InsertAfter(dumpLdstr, gil.Create(OpCodes.Ldfld, fDispDef));
                gil.InsertAfter(dumpLdstr, gil.Create(OpCodes.Ldloc_0));
                gil.InsertAfter(dumpLdstr, gil.Create(OpCodes.Call, mSan));
                gil.InsertAfter(dumpLdstr, gil.Create(OpCodes.Ldfld, fDispClone));
                Console.WriteLine("  - Injected DMDCecilGenerator.SanitizeMonoCompatIL (generalized int/float + Rem + consumer check) & AllowDmdAccesses(V_0.def) (universal 0% JIT DMD visibility).");
            }

            asm.Write(outPath);
            Console.WriteLine($"  [OK] Wrote {outPath} ({new FileInfo(outPath).Length} B)");
        }

        private static void PatchZeroHarmony(byte[] srcBytes, string outPath, params string[] searchDirs)
        {
            Console.WriteLine("[2/4] Patching real 0Harmony.dll -> v3-0Harmony.dll...");
            var rp = new ReaderParameters { AssemblyResolver = MakeResolver(searchDirs) };
            using var asm = AssemblyDefinition.ReadAssembly(new MemoryStream(srcBytes), rp);
            var mod = asm.MainModule;

            // Align MonoMod.Common reference version (22.6.3.1 -> 22.3.5.1) to match bundled SMAPI 4.5.2 MonoMod.Common.dll
            // so .NET 8 AssemblyLoadContext binds cleanly even if loaded before SMAPI's AssemblyResolve hook.
            var mmRef = mod.AssemblyReferences.FirstOrDefault(a => a.Name == "MonoMod.Common");
            if (mmRef != null && mmRef.Version > new Version(22, 3, 5, 1))
            {
                mmRef.Version = new Version(22, 3, 5, 1);
                Console.WriteLine("  - Aligned MonoMod.Common AssemblyReference version to 22.3.5.1.");
            }

            // Find the core library scope already referenced by 0Harmony.dll (netstandard / mscorlib)
            // so we emit ZERO extraneous System.Private.CoreLib references!
            var coreScope = mod.TypeSystem.CoreLibrary;

            TypeReference RefCore(string ns, string name, bool isValueType = false)
                => new TypeReference(ns, name, mod, coreScope, isValueType);

            var tVoid = mod.TypeSystem.Void;
            var tBool = mod.TypeSystem.Boolean;
            var tInt32 = mod.TypeSystem.Int32;
            var tIntPtr = mod.TypeSystem.IntPtr;
            var tString = mod.TypeSystem.String;
            var tObject = mod.TypeSystem.Object;
            var tType = RefCore("System", "Type");
            var tRuntimeTypeHandle = RefCore("System", "RuntimeTypeHandle", true);
            var tMethodBase = RefCore("System.Reflection", "MethodBase");
            var tMethodInfo = RefCore("System.Reflection", "MethodInfo");
            var tFieldInfo = RefCore("System.Reflection", "FieldInfo");
            var emitLightScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Reflection.Emit.Lightweight") ?? coreScope;
            var tRuntimeMethodHandle = RefCore("System", "RuntimeMethodHandle", true);
            var tDynamicMethod = new TypeReference("System.Reflection.Emit", "DynamicMethod", mod, emitLightScope, false);
            var tBindingFlags = RefCore("System.Reflection", "BindingFlags", true);
            var tException = RefCore("System", "Exception");
            var tObjectArr = new ArrayType(tObject);

            // Helper to locate existing MethodReferences inside 0Harmony.dll or construct clean ones in coreScope
            MethodReference CoreMethod(TypeReference decl, string name, TypeReference ret, bool hasThis, params TypeReference[] paramTypes)
            {
                var mr = new MethodReference(name, ret, decl) { HasThis = hasThis };
                foreach (var pt in paramTypes) mr.Parameters.Add(new ParameterDefinition(pt));
                return mr;
            }

            var mGetTypeFromHandle = CoreMethod(tType, "GetTypeFromHandle", tType, false, tRuntimeTypeHandle);
            var mTypeGetMethod = CoreMethod(tType, "GetMethod", tMethodInfo, true, tString, tBindingFlags);
            var mTypeGetField = CoreMethod(tType, "GetField", tFieldInfo, true, tString, tBindingFlags);
            var mMethodBaseInvoke = CoreMethod(tMethodBase, "Invoke", tObject, true, tObject, tObjectArr);
            var mMethodBaseGetHandle = CoreMethod(tMethodBase, "get_MethodHandle", tRuntimeMethodHandle, true);
            var mFieldInfoGetValue = CoreMethod(tFieldInfo, "GetValue", tObject, true, tObject);
            var mRmhGetValue = CoreMethod(tRuntimeMethodHandle, "get_Value", tIntPtr, true);
            var mIntPtrOpEq = CoreMethod(tIntPtr, "op_Equality", tBool, false, tIntPtr, tIntPtr);
            var mIntPtrZero = new FieldReference("Zero", tIntPtr, tIntPtr);
            var mStringConcat2 = CoreMethod(tString, "Concat", tString, false, tString, tString);
            var mInt32ToString = CoreMethod(tInt32, "ToString", tString, true);

            // Create native ModuleReference "__Internal" for iOS static executable P/Invoke
            var modRefInternal = mod.ModuleReferences.FirstOrDefault(r => r.Name == "__Internal");
            if (modRefInternal == null)
            {
                modRefInternal = new ModuleReference("__Internal");
                mod.ModuleReferences.Add(modRefInternal);
            }

            // Create internal static helper class HarmonyLib.GardenHarmonyBridge
            var bridgeType = new TypeDefinition(
                "HarmonyLib",
                "GardenHarmonyBridge",
                TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                tObject);
            mod.Types.Add(bridgeType);

            // Static cache fields for DynamicMethod reflection on .NET 8 Mono
            var fDmInit = new FieldDefinition("_dmInit", FieldAttributes.Private | FieldAttributes.Static, tBool);
            var fDmCreate = new FieldDefinition("_dmCreate", FieldAttributes.Private | FieldAttributes.Static, tMethodInfo);
            var fDmMhandle = new FieldDefinition("_dmMhandle", FieldAttributes.Private | FieldAttributes.Static, tFieldInfo);
            var fDummyMethod = new FieldDefinition("_dummyMethod", FieldAttributes.Private | FieldAttributes.Static, tMethodInfo);
            bridgeType.Fields.Add(fDmInit);
            bridgeType.Fields.Add(fDmCreate);
            bridgeType.Fields.Add(fDmMhandle);
            bridgeType.Fields.Add(fDummyMethod);

            MethodDefinition MakePInvoke(string name, string entryPoint, TypeReference ret, params (string pName, TypeReference pType)[] ps)
            {
                var m = new MethodDefinition(
                    name,
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.PInvokeImpl,
                    ret);
                foreach (var (pn, pt) in ps)
                    m.Parameters.Add(new ParameterDefinition(pn, ParameterAttributes.None, pt));
                m.PInvokeInfo = new PInvokeInfo(
                    PInvokeAttributes.CallConvCdecl | PInvokeAttributes.NoMangle,
                    entryPoint,
                    modRefInternal);
                m.ImplAttributes = MethodImplAttributes.PreserveSig;
                bridgeType.Methods.Add(m);
                return m;
            }

            var pNativeDetour = MakePInvoke("NativeDetour", "sdv_harmony_detour", tInt32, ("orig", tIntPtr), ("repl", tIntPtr));
            var pNativeUndetour = MakePInvoke("NativeUndetour", "sdv_harmony_undetour", tInt32, ("orig", tIntPtr));
            var pNativeIsEnabled = MakePInvoke("NativeIsEnabled", "sdv_harmony_is_enabled", tInt32);
            var pNativeAllowMethod = MakePInvoke("NativeAllowMethod", "sdv_harmony_allow_method", tVoid, ("m", tIntPtr));
            var pNativeAllowField = MakePInvoke("NativeAllowField", "sdv_harmony_allow_field", tVoid, ("f", tIntPtr));
            var pNativeLastError = MakePInvoke("NativeLastError", "sdv_harmony_last_error", tIntPtr);

            var interopScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Runtime.InteropServices") ?? coreScope;
            var tMarshal = new TypeReference("System.Runtime.InteropServices", "Marshal", mod, interopScope, false);
            var mMarshalPtrToStringAnsi = CoreMethod(tMarshal, "PtrToStringAnsi", tString, false, tIntPtr);
            var mStringIsNullOrEmpty = CoreMethod(tString, "IsNullOrEmpty", tBool, false, tString);

            // Dummy placeholder method returned when Safe Mode skips constructor patching (prevents Dictionary<MethodInfo, MethodBase> null-key exception!)
            var mDummyNoop = new MethodDefinition("SafeModePlaceholder", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, tVoid);
            mDummyNoop.Body.GetILProcessor().Emit(OpCodes.Ret);
            bridgeType.Methods.Add(mDummyNoop);

            // static MethodInfo GetSafePlaceholder(MethodBase original)
            //   return (original as MethodInfo) ?? (_dummyMethod ??= typeof(GardenHarmonyBridge).GetMethod("SafeModePlaceholder", NonPublic|Static));
            var mGetPlaceholder = new MethodDefinition("GetSafePlaceholder", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, tMethodInfo);
            mGetPlaceholder.Parameters.Add(new ParameterDefinition("original", ParameterAttributes.None, tMethodBase));
            {
                var vMi = new VariableDefinition(tMethodInfo);
                mGetPlaceholder.Body.Variables.Add(vMi);
                mGetPlaceholder.Body.InitLocals = true;
                var il = mGetPlaceholder.Body.GetILProcessor();
                var lblRetMi = il.Create(OpCodes.Ldloc, vMi);
                var lblRetDummy = il.Create(OpCodes.Ldsfld, fDummyMethod);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Isinst, tMethodInfo);
                il.Emit(OpCodes.Stloc, vMi);
                il.Emit(OpCodes.Ldloc, vMi);
                il.Emit(OpCodes.Brtrue, lblRetMi);

                il.Emit(OpCodes.Ldsfld, fDummyMethod);
                il.Emit(OpCodes.Brtrue, lblRetDummy);
                il.Emit(OpCodes.Ldtoken, bridgeType);
                il.Emit(OpCodes.Call, mGetTypeFromHandle);
                il.Emit(OpCodes.Ldstr, "SafeModePlaceholder");
                il.Emit(OpCodes.Ldc_I4, 40); // BindingFlags.Static | BindingFlags.NonPublic (8 | 32)
                il.Emit(OpCodes.Callvirt, mTypeGetMethod);
                il.Emit(OpCodes.Stsfld, fDummyMethod);

                il.Append(lblRetDummy);
                il.Emit(OpCodes.Ret);
                il.Append(lblRetMi);
                il.Emit(OpCodes.Ret);
            }
            bridgeType.Methods.Add(mGetPlaceholder);

            // static IntPtr ExtractMonoMethodPtr(MethodBase m)
            var mExtractPtr = new MethodDefinition("ExtractMonoMethodPtr", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, tIntPtr);
            mExtractPtr.Parameters.Add(new ParameterDefinition("m", ParameterAttributes.None, tMethodBase));
            {
                var vDm = new VariableDefinition(tDynamicMethod);
                var vRmh = new VariableDefinition(tRuntimeMethodHandle);
                var vObj = new VariableDefinition(tObject);
                mExtractPtr.Body.Variables.Add(vDm);
                mExtractPtr.Body.Variables.Add(vRmh);
                mExtractPtr.Body.Variables.Add(vObj);
                mExtractPtr.Body.InitLocals = true;
                var il = mExtractPtr.Body.GetILProcessor();

                var lblNotNull = il.Create(OpCodes.Nop);
                var lblRegular = il.Create(OpCodes.Nop);
                var lblDmInited = il.Create(OpCodes.Nop);
                var lblSkipCreate = il.Create(OpCodes.Nop);
                var lblHasField = il.Create(OpCodes.Nop);
                var lblRetZero = il.Create(OpCodes.Ldsfld, mIntPtrZero);

                // if (m == null) return IntPtr.Zero;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brtrue, lblNotNull);
                il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                il.Emit(OpCodes.Ret);

                il.Append(lblNotNull);
                // var dm = m as DynamicMethod; if (dm == null) goto regular;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Isinst, tDynamicMethod);
                il.Emit(OpCodes.Stloc, vDm);
                il.Emit(OpCodes.Ldloc, vDm);
                il.Emit(OpCodes.Brfalse, lblRegular);

                // Initialize _dmCreate and _dmMhandle once
                il.Emit(OpCodes.Ldsfld, fDmInit);
                il.Emit(OpCodes.Brtrue, lblDmInited);
                il.Emit(OpCodes.Ldtoken, tDynamicMethod);
                il.Emit(OpCodes.Call, mGetTypeFromHandle);
                il.Emit(OpCodes.Ldstr, "CreateDynMethod");
                il.Emit(OpCodes.Ldc_I4, 36); // Instance | NonPublic (4 | 32)
                il.Emit(OpCodes.Callvirt, mTypeGetMethod);
                il.Emit(OpCodes.Stsfld, fDmCreate);

                il.Emit(OpCodes.Ldtoken, tDynamicMethod);
                il.Emit(OpCodes.Call, mGetTypeFromHandle);
                il.Emit(OpCodes.Ldstr, "_mhandle");
                il.Emit(OpCodes.Ldc_I4, 36);
                il.Emit(OpCodes.Callvirt, mTypeGetField);
                il.Emit(OpCodes.Stsfld, fDmMhandle);

                // Fallback to "mhandle" if _mhandle is null
                il.Emit(OpCodes.Ldsfld, fDmMhandle);
                il.Emit(OpCodes.Brtrue, lblHasField);
                il.Emit(OpCodes.Ldtoken, tDynamicMethod);
                il.Emit(OpCodes.Call, mGetTypeFromHandle);
                il.Emit(OpCodes.Ldstr, "mhandle");
                il.Emit(OpCodes.Ldc_I4, 36);
                il.Emit(OpCodes.Callvirt, mTypeGetField);
                il.Emit(OpCodes.Stsfld, fDmMhandle);

                il.Append(lblHasField);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stsfld, fDmInit);

                il.Append(lblDmInited);
                // if (_dmCreate != null) _dmCreate.Invoke(dm, null);
                il.Emit(OpCodes.Ldsfld, fDmCreate);
                il.Emit(OpCodes.Brfalse, lblSkipCreate);
                il.Emit(OpCodes.Ldsfld, fDmCreate);
                il.Emit(OpCodes.Ldloc, vDm);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Callvirt, mMethodBaseInvoke);
                il.Emit(OpCodes.Pop);

                il.Append(lblSkipCreate);
                // if (_dmMhandle == null) return IntPtr.Zero;
                il.Emit(OpCodes.Ldsfld, fDmMhandle);
                il.Emit(OpCodes.Brfalse, lblRetZero);
                il.Emit(OpCodes.Ldsfld, fDmMhandle);
                il.Emit(OpCodes.Ldloc, vDm);
                il.Emit(OpCodes.Callvirt, mFieldInfoGetValue);
                il.Emit(OpCodes.Stloc, vObj);
                il.Emit(OpCodes.Ldloc, vObj);
                il.Emit(OpCodes.Brfalse, lblRetZero);
                il.Emit(OpCodes.Ldloc, vObj);
                il.Emit(OpCodes.Unbox_Any, tRuntimeMethodHandle);
                il.Emit(OpCodes.Stloc, vRmh);
                il.Emit(OpCodes.Ldloca, vRmh);
                il.Emit(OpCodes.Call, mRmhGetValue);
                il.Emit(OpCodes.Ret);

                // Regular RuntimeMethodInfo / RuntimeConstructorInfo
                il.Append(lblRegular);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mMethodBaseGetHandle);
                il.Emit(OpCodes.Stloc, vRmh);
                il.Emit(OpCodes.Ldloca, vRmh);
                il.Emit(OpCodes.Call, mRmhGetValue);
                il.Emit(OpCodes.Ret);

                il.Append(lblRetZero);
                il.Emit(OpCodes.Ret);
            }
            bridgeType.Methods.Add(mExtractPtr);

            // static bool IsSafeModeDisabled()
            var mIsDisabled = new MethodDefinition("IsSafeModeDisabled", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, tBool);
            {
                var vRet = new VariableDefinition(tBool);
                mIsDisabled.Body.Variables.Add(vRet);
                mIsDisabled.Body.InitLocals = true;
                var il = mIsDisabled.Body.GetILProcessor();

                var tryStart = il.Create(OpCodes.Call, pNativeIsEnabled);
                var catchStart = il.Create(OpCodes.Pop);
                var afterTry = il.Create(OpCodes.Ldloc, vRet);

                il.Append(tryStart);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ceq);
                il.Emit(OpCodes.Stloc, vRet);
                il.Emit(OpCodes.Leave, afterTry);

                il.Append(catchStart);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vRet);
                il.Emit(OpCodes.Leave, afterTry);

                il.Append(afterTry);
                il.Emit(OpCodes.Ret);

                mIsDisabled.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = afterTry,
                });
            }
            bridgeType.Methods.Add(mIsDisabled);

            // static void TryUndetour(MethodBase original)
            var mTryUndetour = new MethodDefinition("TryUndetour", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, tVoid);
            mTryUndetour.Parameters.Add(new ParameterDefinition("original", ParameterAttributes.None, tMethodBase));
            {
                var vPtr = new VariableDefinition(tIntPtr);
                mTryUndetour.Body.Variables.Add(vPtr);
                mTryUndetour.Body.InitLocals = true;
                var il = mTryUndetour.Body.GetILProcessor();

                var tryStart = il.Create(OpCodes.Call, pNativeIsEnabled);
                var lblLeave = il.Create(OpCodes.Leave, il.Create(OpCodes.Ret)); // temp target replaced below
                var catchStart = il.Create(OpCodes.Pop);
                var endRet = il.Create(OpCodes.Ret);

                il.Append(tryStart);
                il.Emit(OpCodes.Brfalse, lblLeave);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, mExtractPtr);
                il.Emit(OpCodes.Stloc, vPtr);
                il.Emit(OpCodes.Ldloc, vPtr);
                il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                il.Emit(OpCodes.Call, mIntPtrOpEq);
                il.Emit(OpCodes.Brtrue, lblLeave);
                il.Emit(OpCodes.Ldloc, vPtr);
                il.Emit(OpCodes.Call, pNativeUndetour);
                il.Emit(OpCodes.Pop);
                lblLeave.Operand = endRet;
                il.Append(lblLeave);

                il.Append(catchStart);
                il.Emit(OpCodes.Leave, endRet);

                il.Append(endRet);

                mTryUndetour.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = endRet,
                });
            }
            bridgeType.Methods.Add(mTryUndetour);

            // Helper types for AllowPatchMethods
            var piType = mod.GetType("HarmonyLib.PatchInfo") ?? throw new Exception("Missing PatchInfo");
            var patchType = mod.GetType("HarmonyLib.Patch") ?? throw new Exception("Missing HarmonyLib.Patch");
            var fPref = piType.Fields.First(f => f.Name == "prefixes");
            var fPost = piType.Fields.First(f => f.Name == "postfixes");
            var fTran = piType.Fields.First(f => f.Name == "transpilers");
            var fFin  = piType.Fields.First(f => f.Name == "finalizers");
            var mPatchGetMethod = patchType.Methods.First(m => m.Name == "get_PatchMethod");

            // static void AllowPatchArray(Patch[] arr)
            var mAllowPatchArray = new MethodDefinition("AllowPatchArray", MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig, tVoid);
            mAllowPatchArray.Parameters.Add(new ParameterDefinition("arr", ParameterAttributes.None, new ArrayType(patchType)));
            {
                var vIdx = new VariableDefinition(tInt32);
                var vP = new VariableDefinition(patchType);
                var vMi = new VariableDefinition(tMethodInfo);
                var vPtr = new VariableDefinition(tIntPtr);
                mAllowPatchArray.Body.Variables.Add(vIdx);
                mAllowPatchArray.Body.Variables.Add(vP);
                mAllowPatchArray.Body.Variables.Add(vMi);
                mAllowPatchArray.Body.Variables.Add(vPtr);
                mAllowPatchArray.Body.InitLocals = true;
                var il = mAllowPatchArray.Body.GetILProcessor();

                var lblRet = il.Create(OpCodes.Ret);
                var lblCond = il.Create(OpCodes.Ldloc, vIdx);
                var lblBody = il.Create(OpCodes.Ldarg_0);
                var lblInc = il.Create(OpCodes.Ldloc, vIdx);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, lblRet);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vIdx);
                il.Emit(OpCodes.Br, lblCond);

                il.Append(lblBody);
                il.Emit(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Stloc, vP);
                il.Emit(OpCodes.Ldloc, vP);
                il.Emit(OpCodes.Brfalse, lblInc);
                il.Emit(OpCodes.Ldloc, vP);
                il.Emit(OpCodes.Callvirt, mPatchGetMethod);
                il.Emit(OpCodes.Stloc, vMi);
                il.Emit(OpCodes.Ldloc, vMi);
                il.Emit(OpCodes.Brfalse, lblInc);
                il.Emit(OpCodes.Ldloc, vMi);
                il.Emit(OpCodes.Call, mExtractPtr);
                il.Emit(OpCodes.Stloc, vPtr);
                il.Emit(OpCodes.Ldloc, vPtr);
                il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                il.Emit(OpCodes.Call, mIntPtrOpEq);
                il.Emit(OpCodes.Brtrue, lblInc);
                il.Emit(OpCodes.Ldloc, vPtr);
                il.Emit(OpCodes.Call, pNativeAllowMethod);

                il.Append(lblInc);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vIdx);

                il.Append(lblCond);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Blt, lblBody);

                il.Append(lblRet);
            }
            bridgeType.Methods.Add(mAllowPatchArray);

            // static void AllowPatchMethods(PatchInfo patchInfo)
            //   Promotes protected (Family / FamANDAssem) mod patch handlers to Public so 0% JIT & JIT wrappers can always call them.
            var mAllowPatchMethods = new MethodDefinition("AllowPatchMethods", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, tVoid);
            mAllowPatchMethods.Parameters.Add(new ParameterDefinition("patchInfo", ParameterAttributes.None, piType));
            {
                var il = mAllowPatchMethods.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ret);
                var catchStart = il.Create(OpCodes.Pop);
                var lblLeave = il.Create(OpCodes.Leave, endRet);
                var tryStart = il.Create(OpCodes.Ldarg_0);

                il.Append(tryStart);
                il.Emit(OpCodes.Brfalse, lblLeave);

                foreach (var f in new[] { fPref, fPost, fFin })
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldfld, f);
                    il.Emit(OpCodes.Call, mAllowPatchArray);
                }
                il.Append(lblLeave);

                il.Append(catchStart);
                il.Emit(OpCodes.Leave, endRet);

                il.Append(endRet);

                mAllowPatchMethods.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = endRet,
                });
            }
            bridgeType.Methods.Add(mAllowPatchMethods);

            // static string DetourBridge(MethodBase original, MethodBase replacement)
            var mDetourBridge = new MethodDefinition("DetourBridge", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, tString);
            mDetourBridge.Parameters.Add(new ParameterDefinition("original", ParameterAttributes.None, tMethodBase));
            mDetourBridge.Parameters.Add(new ParameterDefinition("replacement", ParameterAttributes.None, tMethodBase));
            {
                var vOrig = new VariableDefinition(tIntPtr);
                var vRepl = new VariableDefinition(tIntPtr);
                var vRc = new VariableDefinition(tInt32);
                var vRes = new VariableDefinition(tString);
                var vErrPtr = new VariableDefinition(tIntPtr);
                var vErrStr = new VariableDefinition(tString);
                mDetourBridge.Body.Variables.Add(vOrig);
                mDetourBridge.Body.Variables.Add(vRepl);
                mDetourBridge.Body.Variables.Add(vRc);
                mDetourBridge.Body.Variables.Add(vRes);
                mDetourBridge.Body.Variables.Add(vErrPtr);
                mDetourBridge.Body.Variables.Add(vErrStr);
                mDetourBridge.Body.InitLocals = true;
                var il = mDetourBridge.Body.GetILProcessor();

                var endLoad = il.Create(OpCodes.Ldloc, vRes);
                var catchStart = il.Create(OpCodes.Pop);

                // Null check outside try
                var lblArgsOk = il.Create(OpCodes.Nop);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, lblArgsOk);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Brtrue, il.Create(OpCodes.Nop)); // patched below
                var brReplOk = il.Body.Instructions[^1];

                il.Append(lblArgsOk);
                il.Emit(OpCodes.Ldstr, "Null original or replacement method");
                il.Emit(OpCodes.Ret);

                var tryStart = il.Create(OpCodes.Call, pNativeIsEnabled);
                brReplOk.Operand = tryStart;

                var lblEnabled = il.Create(OpCodes.Ldarg_0);
                var lblBadHandle = il.Create(OpCodes.Ldstr, "Missing MonoMethod handle");
                var lblCheckRc = il.Create(OpCodes.Ldloc, vRc);
                var lblRcNonZero = il.Create(OpCodes.Ldloc, vRc);
                var lblRcNotDisabled = il.Create(OpCodes.Ldloc, vRc);
                var lblRcNotAot = il.Create(OpCodes.Ldloc, vRc);
                var lblRcGeneric = il.Create(OpCodes.Ldstr, "GardenHarmony native detour failed (code=");
                var lblCloseParen = il.Create(OpCodes.Ldloc, vRes);

                // try {
                il.Append(tryStart);
                il.Emit(OpCodes.Brtrue, lblEnabled);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                il.Append(lblEnabled);
                il.Emit(OpCodes.Call, mExtractPtr);
                il.Emit(OpCodes.Stloc, vOrig);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, mExtractPtr);
                il.Emit(OpCodes.Stloc, vRepl);

                il.Emit(OpCodes.Ldloc, vOrig);
                il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                il.Emit(OpCodes.Call, mIntPtrOpEq);
                il.Emit(OpCodes.Brtrue, lblBadHandle);
                il.Emit(OpCodes.Ldloc, vRepl);
                il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                il.Emit(OpCodes.Call, mIntPtrOpEq);
                il.Emit(OpCodes.Brfalse, lblCheckRc);

                il.Append(lblBadHandle);
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                // rc = NativeDetour(orig, repl);
                lblCheckRc.OpCode = OpCodes.Ldloc;
                lblCheckRc.Operand = vOrig;
                il.Append(lblCheckRc);
                il.Emit(OpCodes.Ldloc, vRepl);
                il.Emit(OpCodes.Call, pNativeDetour);
                il.Emit(OpCodes.Stloc, vRc);

                // if (rc == 0 || rc == -2) return null;
                il.Emit(OpCodes.Ldloc, vRc);
                il.Emit(OpCodes.Brtrue, lblRcNonZero);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                il.Append(lblRcNonZero);
                il.Emit(OpCodes.Ldc_I4, -2);
                il.Emit(OpCodes.Bne_Un, lblRcNotDisabled);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                // if (rc == -3) return "AOT method cannot be detoured";
                il.Append(lblRcNotDisabled);
                il.Emit(OpCodes.Ldc_I4, -3);
                il.Emit(OpCodes.Bne_Un, lblRcNotAot);
                il.Emit(OpCodes.Ldstr, "AOT method cannot be detoured");
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                // if (rc == -5) return "Signature mismatch between original and replacement";
                il.Append(lblRcNotAot);
                il.Emit(OpCodes.Ldc_I4, -5);
                il.Emit(OpCodes.Bne_Un, lblRcGeneric);
                il.Emit(OpCodes.Ldstr, "Signature mismatch between original and replacement");
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                // res = "GardenHarmony native detour failed (code=" + rc.ToString();
                il.Append(lblRcGeneric);
                il.Emit(OpCodes.Ldloca, vRc);
                il.Emit(OpCodes.Call, mInt32ToString);
                il.Emit(OpCodes.Call, mStringConcat2);
                il.Emit(OpCodes.Stloc, vRes);

                // Append exact native Mono error string if available
                il.Emit(OpCodes.Call, pNativeLastError);
                il.Emit(OpCodes.Stloc, vErrPtr);
                il.Emit(OpCodes.Ldloc, vErrPtr);
                il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                il.Emit(OpCodes.Call, mIntPtrOpEq);
                il.Emit(OpCodes.Brtrue, lblCloseParen);
                il.Emit(OpCodes.Ldloc, vErrPtr);
                il.Emit(OpCodes.Call, mMarshalPtrToStringAnsi);
                il.Emit(OpCodes.Stloc, vErrStr);
                il.Emit(OpCodes.Ldloc, vErrStr);
                il.Emit(OpCodes.Call, mStringIsNullOrEmpty);
                il.Emit(OpCodes.Brtrue, lblCloseParen);
                il.Emit(OpCodes.Ldloc, vRes);
                il.Emit(OpCodes.Ldstr, ": ");
                il.Emit(OpCodes.Call, mStringConcat2);
                il.Emit(OpCodes.Ldloc, vErrStr);
                il.Emit(OpCodes.Call, mStringConcat2);
                il.Emit(OpCodes.Stloc, vRes);

                il.Append(lblCloseParen);
                il.Emit(OpCodes.Ldstr, ")");
                il.Emit(OpCodes.Call, mStringConcat2);
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                // } catch (Exception) { return null; }  // graceful fallback outside custom SDViOS binary
                il.Append(catchStart);
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Stloc, vRes);
                il.Emit(OpCodes.Leave, endLoad);

                il.Append(endLoad);
                il.Emit(OpCodes.Ret);

                mDetourBridge.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = endLoad,
                });
            }
            bridgeType.Methods.Add(mDetourBridge);

            // 2a. Patch HarmonyLib.StructReturnBuffer.NeedsFix(MethodBase) -> return false;
            var srb = mod.GetType("HarmonyLib.StructReturnBuffer") ?? throw new Exception("Missing StructReturnBuffer");
            var needsFix = srb.Methods.First(m => m.Name == "NeedsFix");
            needsFix.Body.ExceptionHandlers.Clear();
            needsFix.Body.Variables.Clear();
            needsFix.Body.Instructions.Clear();
            {
                var il = needsFix.Body.GetILProcessor();
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);
            }
            Console.WriteLine("  - Patched HarmonyLib.StructReturnBuffer.NeedsFix -> false (ARM64/Interpreter native retbuf).");

            // 2b. Patch HarmonyLib.Memory
            var mem = mod.GetType("HarmonyLib.Memory") ?? throw new Exception("Missing HarmonyLib.Memory");
            var markNoInl = mem.Methods.First(m => m.Name == "MarkForNoInlining");
            ReplaceWithRet(markNoInl);

            var detourCompiled = mem.Methods.First(m => m.Name == "DetourCompiledMethod");
            ReplaceWithRet(detourCompiled);

            var detourMethod = mem.Methods.First(m => m.Name == "DetourMethod");
            detourMethod.Body.ExceptionHandlers.Clear();
            detourMethod.Body.Variables.Clear();
            detourMethod.Body.Instructions.Clear();
            {
                var il = detourMethod.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, mDetourBridge);
                il.Emit(OpCodes.Ret);
            }
            // v3.0.7: Neutralize HarmonyLib.Memory.WriteJump(long, long) so mods calling it directly never touch DetourHelper.Native / raw mprotect!
            var writeJump = mem.Methods.FirstOrDefault(m => m.Name == "WriteJump" && m.HasBody);
            if (writeJump != null)
            {
                writeJump.Body.ExceptionHandlers.Clear();
                writeJump.Body.Variables.Clear();
                writeJump.Body.Instructions.Clear();
                var wjil = writeJump.Body.GetILProcessor();
                wjil.Emit(OpCodes.Ldstr, "Direct Memory.WriteJump is disabled on iOS W^X (use Harmony.Patch).");
                wjil.Emit(OpCodes.Ret);
            }
            Console.WriteLine("  - Wired HarmonyLib.Memory.DetourMethod -> GardenHarmonyBridge.DetourBridge & neutralized Memory.WriteJump.");

            // 2c. Patch HarmonyLib.PatchFunctions.UpdateWrapper:
            //     1) If Safe Mode disabled -> return GetSafePlaceholder(original) (0 CPU/RAM overhead!)
            //     2) If all 4 patch arrays are empty (full Unpatch!) -> TryUndetour(original) & return GetSafePlaceholder(original)
            //     3) Promote any protected (Family/FamANDAssem) mod patch handlers via AllowPatchMethods(patchInfo)
            var pf = mod.GetType("HarmonyLib.PatchFunctions") ?? throw new Exception("Missing PatchFunctions");
            var updWrap = pf.Methods.First(m => m.Name == "UpdateWrapper");
            {
                var il = updWrap.Body.GetILProcessor();
                var origFirst = updWrap.Body.Instructions[0];

                var insList = new List<Instruction>();
                var lblAllowAndContinue = il.Create(OpCodes.Ldarg_1);
                var lblCheckEmpty = il.Create(OpCodes.Ldarg_1);

                // if (GardenHarmonyBridge.IsSafeModeDisabled()) return GetSafePlaceholder(original);
                insList.Add(il.Create(OpCodes.Call, mIsDisabled));
                insList.Add(il.Create(OpCodes.Brfalse, lblCheckEmpty));
                insList.Add(il.Create(OpCodes.Ldarg_0));
                insList.Add(il.Create(OpCodes.Call, mGetPlaceholder));
                insList.Add(il.Create(OpCodes.Ret));

                // if (patchInfo != null && prefixes.Length == 0 && postfixes.Length == 0 && transpilers.Length == 0 && finalizers.Length == 0)
                //     { TryUndetour(original); return GetSafePlaceholder(original); }
                insList.Add(lblCheckEmpty);
                insList.Add(il.Create(OpCodes.Brfalse, lblAllowAndContinue));
                foreach (var f in new[] { fPref, fPost, fTran, fFin })
                {
                    insList.Add(il.Create(OpCodes.Ldarg_1));
                    insList.Add(il.Create(OpCodes.Ldfld, f));
                    insList.Add(il.Create(OpCodes.Brfalse, lblAllowAndContinue));
                    insList.Add(il.Create(OpCodes.Ldarg_1));
                    insList.Add(il.Create(OpCodes.Ldfld, f));
                    insList.Add(il.Create(OpCodes.Ldlen));
                    insList.Add(il.Create(OpCodes.Conv_I4));
                    insList.Add(il.Create(OpCodes.Brtrue, lblAllowAndContinue));
                }
                insList.Add(il.Create(OpCodes.Ldarg_0));
                insList.Add(il.Create(OpCodes.Call, mTryUndetour));
                insList.Add(il.Create(OpCodes.Ldarg_0));
                insList.Add(il.Create(OpCodes.Call, mGetPlaceholder));
                insList.Add(il.Create(OpCodes.Ret));

                // AllowPatchMethods(patchInfo);
                insList.Add(lblAllowAndContinue);
                insList.Add(il.Create(OpCodes.Call, mAllowPatchMethods));

                foreach (var instr in insList)
                    il.InsertBefore(origFirst, instr);
            }
            Console.WriteLine("  - Patched HarmonyLib.PatchFunctions.UpdateWrapper (Safe Mode bypass + native Unpatch + Family patch handler promotion).");

            // 2d. Patch HarmonyLib.MethodPatcher.CreateDynamicMethod(MethodBase original, ...):
            //     Set `dmd.GardenDeclaringType = original.DeclaringType` so DMDCecilGenerator.ConfigureDmdType knows
            //     the original declaring type even though Harmony builds DMD via signature ctor (OriginalMethod == null)!
            var mpType = mod.GetType("HarmonyLib.MethodPatcher") ?? throw new Exception("Missing HarmonyLib.MethodPatcher");
            var cdm = mpType.Methods.First(m => m.Name == "CreateDynamicMethod");
            {
                var dmdTypeRef = cdm.ReturnType; // MonoMod.Utils.DynamicMethodDefinition
                var fGardenDeclTypeRef = new FieldReference("GardenDeclaringType", tType, dmdTypeRef);
                var mGetDeclType = CoreMethod(RefCore("System.Reflection", "MemberInfo"), "get_DeclaringType", tType, true);
                var retIns = cdm.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret);
                var il = cdm.Body.GetILProcessor();
                // Stack at retIns holds [dmd]; dup -> [dmd, dmd], load original.DeclaringType, stfld -> leaves [dmd] to return!
                il.InsertBefore(retIns, il.Create(OpCodes.Dup));
                il.InsertBefore(retIns, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(retIns, il.Create(OpCodes.Callvirt, mGetDeclType));
                il.InsertBefore(retIns, il.Create(OpCodes.Stfld, fGardenDeclTypeRef));
                Console.WriteLine("  - Patched HarmonyLib.MethodPatcher.CreateDynamicMethod -> sets dmd.GardenDeclaringType = original.DeclaringType.");
            }

            // 2e. Patch HarmonyLib.Transpilers.MethodReplacer(IEnumerable<CodeInstruction>, MethodBase, MethodBase):
            //     CRITICAL v3.0.2 FIX for JsonAssets.Patches.HoeDirtPatcher (and similar Stardew 1.5->1.6 mod transpilers)!
            //     When a mod replaces a void method `from` (e.g. HoeDirt.destroyCrop(bool), pops 2) with an outdated empty
            //     no-op void method `to` of mismatched arity (e.g. HoeDirtPatcher.DestroyCrop(Vector2, bool, GameLocation) {}, pops 4),
            //     calling `to` directly causes an IL evaluation-stack underflow (InvalidProgramException on BOTH Mono & CoreCLR).
            //     When `from` & `to` both return void, `fromPop != toPop`, AND `to`'s IL body is an empty no-op (`ret` or `nop; ret`),
            //     replace the call to `from` with `fromPop` `Pop` instructions (or `Nop` if 0), preserving labels & exception blocks!
            {
                var transpilersType = mod.GetType("HarmonyLib.Transpilers") ?? throw new Exception("Missing HarmonyLib.Transpilers");
                var mrMethod = transpilersType.Methods.First(m => m.Name == "MethodReplacer");
                var mrNested = transpilersType.NestedTypes.First(t => t.Name.Contains("MethodReplacer"));
                var mrMoveNext = mrNested.Methods.First(m => m.Name == "MoveNext");
                var ciType = mod.GetType("HarmonyLib.CodeInstruction") ?? throw new Exception("Missing HarmonyLib.CodeInstruction");
                var fCiOpcode = ciType.Fields.First(f => f.Name == "opcode");
                var fCiOperand = ciType.Fields.First(f => f.Name == "operand");
                var fCiBlocks = ciType.Fields.First(f => f.Name == "blocks");
                var mCiCtor2 = ciType.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 2);
                var ebType = mod.GetType("HarmonyLib.ExceptionBlock") ?? throw new Exception("Missing HarmonyLib.ExceptionBlock");
                var fEbBlockType = ebType.Fields.First(f => f.Name == "blockType");

                var tSreOpCode = fCiOpcode.FieldType; // System.Reflection.Emit.OpCode (struct, exact scope)
                var primScope = tSreOpCode.Scope;
                var tSreOpCodes = new TypeReference("System.Reflection.Emit", "OpCodes", mod, primScope, false);
                var fOpCall = new FieldReference("Call", tSreOpCode, tSreOpCodes);
                var fOpNewobj = new FieldReference("Newobj", tSreOpCode, tSreOpCodes);
                var fOpPop = new FieldReference("Pop", tSreOpCode, tSreOpCodes);
                var fOpNop = new FieldReference("Nop", tSreOpCode, tSreOpCodes);

                var collScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Collections") ?? coreScope;
                var tListOpen = new TypeReference("System.Collections.Generic", "List`1", mod, collScope, false);
                tListOpen.GenericParameters.Add(new GenericParameter("T", tListOpen));
                var tListCi = new GenericInstanceType(tListOpen);
                tListCi.GenericArguments.Add(ciType);
                var mListCiCtor = new MethodReference(".ctor", tVoid, tListCi) { HasThis = true };
                var mListCiAdd = new MethodReference("Add", tVoid, tListCi) { HasThis = true };
                mListCiAdd.Parameters.Add(new ParameterDefinition(tListOpen.GenericParameters[0]));

                var tListEb = fCiBlocks.FieldType;
                var mListEbCount = new MethodReference("get_Count", tInt32, tListEb) { HasThis = true };
                var mListEbItem = new MethodReference("get_Item", ((GenericInstanceType)tListEb).ElementType.GenericParameters[0], tListEb) { HasThis = true };
                mListEbItem.Parameters.Add(new ParameterDefinition(tInt32));
                var mListEbAdd = new MethodReference("Add", tVoid, tListEb) { HasThis = true };
                mListEbAdd.Parameters.Add(new ParameterDefinition(((GenericInstanceType)tListEb).ElementType.GenericParameters[0]));
                var mListEbRemoveAt = new MethodReference("RemoveAt", tVoid, tListEb) { HasThis = true };
                mListEbRemoveAt.Parameters.Add(new ParameterDefinition(tInt32));

                var tIEnumCi = mrMethod.ReturnType;
                var tIEnumeratorCi = mrNested.Fields.First(f => f.FieldType.Name.StartsWith("IEnumerator")).FieldType;
                var mIEnumGetEnum = mrMoveNext.Body.Instructions
                    .Select(i => i.Operand as MethodReference)
                    .First(mr => mr != null && mr.Name == "GetEnumerator");
                var mIEnumeratorCurrent = mrMoveNext.Body.Instructions
                    .Select(i => i.Operand as MethodReference)
                    .First(mr => mr != null && mr.Name == "get_Current");
                var mIEnumeratorMoveNext = mrMoveNext.Body.Instructions
                    .Select(i => i.Operand as MethodReference)
                    .First(mr => mr != null && mr.Name == "MoveNext");
                var mDisposableDispose = CoreMethod(RefCore("System", "IDisposable"), "Dispose", tVoid, true);

                var tArgEx = RefCore("System", "ArgumentException");
                var mArgExCtor = CoreMethod(tArgEx, ".ctor", tVoid, true, tString, tString);
                var tParamInfo = RefCore("System.Reflection", "ParameterInfo");
                var tParamInfoArr = new ArrayType(tParamInfo);
                var tRefMethodBody = RefCore("System.Reflection", "MethodBody");
                var tByteArr = new ArrayType(mod.TypeSystem.Byte);

                var mMiGetRetType = CoreMethod(tMethodInfo, "get_ReturnType", tType, true);
                var mTypeOpEq = CoreMethod(tType, "op_Equality", tBool, false, tType, tType);
                var mMbGetIsStatic = CoreMethod(tMethodBase, "get_IsStatic", tBool, true);
                var mMbGetIsCtor = CoreMethod(tMethodBase, "get_IsConstructor", tBool, true);
                var mMbGetParams = CoreMethod(tMethodBase, "GetParameters", tParamInfoArr, true);
                var mMbGetBody = CoreMethod(tMethodBase, "GetMethodBody", tRefMethodBody, true);
                var mMbOpEq = CoreMethod(tMethodBase, "op_Equality", tBool, false, tMethodBase, tMethodBase);
                var mBodyGetIl = CoreMethod(tRefMethodBody, "GetILAsByteArray", tByteArr, true);

                var mSafeRepl = new MethodDefinition(
                    "SafeMethodReplacer",
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tIEnumCi);
                mSafeRepl.Parameters.Add(new ParameterDefinition("instructions", ParameterAttributes.None, tIEnumCi));
                mSafeRepl.Parameters.Add(new ParameterDefinition("from", ParameterAttributes.None, tMethodBase));
                mSafeRepl.Parameters.Add(new ParameterDefinition("to", ParameterAttributes.None, tMethodBase));
                {
                    var vUseNoop = new VariableDefinition(tBool);
                    var vFromPop = new VariableDefinition(tInt32);
                    var vToPop = new VariableDefinition(tInt32);
                    var vFromMi = new VariableDefinition(tMethodInfo);
                    var vToMi = new VariableDefinition(tMethodInfo);
                    var vVoidType = new VariableDefinition(tType);
                    var vPs = new VariableDefinition(tParamInfoArr);
                    var vMb = new VariableDefinition(tRefMethodBody);
                    var vIlBytes = new VariableDefinition(tByteArr);
                    var vLen = new VariableDefinition(tInt32);
                    var vResult = new VariableDefinition(tListCi);
                    var vEnum = new VariableDefinition(tIEnumeratorCi);
                    var vIns = new VariableDefinition(ciType);
                    var vK = new VariableDefinition(tInt32);
                    var vLastPop = new VariableDefinition(ciType);
                    var vBlocks = new VariableDefinition(tListEb);
                    var vLastBlocks = new VariableDefinition(tListEb);
                    var vB = new VariableDefinition(tInt32);
                    var vEb = new VariableDefinition(ebType);
                    foreach (var v in new[] { vUseNoop, vFromPop, vToPop, vFromMi, vToMi, vVoidType, vPs, vMb, vIlBytes, vLen, vResult, vEnum, vIns, vK, vLastPop, vBlocks, vLastBlocks, vB, vEb })
                        mSafeRepl.Body.Variables.Add(v);
                    mSafeRepl.Body.InitLocals = true;

                    var il = mSafeRepl.Body.GetILProcessor();

                    // if (from == null) throw new ArgumentException("Unexpected null argument", "from");
                    var lblFromOk = il.Create(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brtrue, lblFromOk);
                    il.Emit(OpCodes.Ldstr, "Unexpected null argument");
                    il.Emit(OpCodes.Ldstr, "from");
                    il.Emit(OpCodes.Newobj, mArgExCtor);
                    il.Emit(OpCodes.Throw);

                    // if (to == null) throw new ArgumentException("Unexpected null argument", "to");
                    var lblToOk = il.Create(OpCodes.Ldc_I4_0);
                    il.Append(lblFromOk);
                    il.Emit(OpCodes.Brtrue, lblToOk);
                    il.Emit(OpCodes.Ldstr, "Unexpected null argument");
                    il.Emit(OpCodes.Ldstr, "to");
                    il.Emit(OpCodes.Newobj, mArgExCtor);
                    il.Emit(OpCodes.Throw);

                    il.Append(lblToOk);
                    il.Emit(OpCodes.Stloc, vUseNoop);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vFromPop);

                    // Try block: detect mismatched-arity empty no-op void replacement
                    var lblAfterDetect = il.Create(OpCodes.Newobj, mListCiCtor);
                    var lblLeaveDetect = il.Create(OpCodes.Leave, lblAfterDetect);
                    var detectCatchStart = il.Create(OpCodes.Pop);

                    var detectTryStart = il.Create(OpCodes.Ldarg_1);
                    il.Append(detectTryStart);
                    il.Emit(OpCodes.Isinst, tMethodInfo);
                    il.Emit(OpCodes.Stloc, vFromMi);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Isinst, tMethodInfo);
                    il.Emit(OpCodes.Stloc, vToMi);
                    il.Emit(OpCodes.Ldloc, vFromMi);
                    il.Emit(OpCodes.Brfalse, lblLeaveDetect);
                    il.Emit(OpCodes.Ldloc, vToMi);
                    il.Emit(OpCodes.Brfalse, lblLeaveDetect);

                    // vVoidType = typeof(void); check both ReturnType == typeof(void)
                    il.Emit(OpCodes.Ldtoken, tVoid);
                    il.Emit(OpCodes.Call, mGetTypeFromHandle);
                    il.Emit(OpCodes.Stloc, vVoidType);

                    il.Emit(OpCodes.Ldloc, vFromMi);
                    il.Emit(OpCodes.Callvirt, mMiGetRetType);
                    il.Emit(OpCodes.Ldloc, vVoidType);
                    il.Emit(OpCodes.Call, mTypeOpEq);
                    il.Emit(OpCodes.Brfalse, lblLeaveDetect);

                    il.Emit(OpCodes.Ldloc, vToMi);
                    il.Emit(OpCodes.Callvirt, mMiGetRetType);
                    il.Emit(OpCodes.Ldloc, vVoidType);
                    il.Emit(OpCodes.Call, mTypeOpEq);
                    il.Emit(OpCodes.Brfalse, lblLeaveDetect);

                    // fromPop = (from.IsStatic ? 0 : 1) + (from.GetParameters()?.Length ?? 0)
                    var lblFromStatic = il.Create(OpCodes.Ldc_I4_0);
                    var lblFromPopSet = il.Create(OpCodes.Stloc, vFromPop);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mMbGetIsStatic);
                    il.Emit(OpCodes.Brtrue, lblFromStatic);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Br, lblFromPopSet);
                    il.Append(lblFromStatic);
                    il.Append(lblFromPopSet);

                    var lblFromPsDone = il.Create(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mMbGetParams);
                    il.Emit(OpCodes.Stloc, vPs);
                    il.Emit(OpCodes.Ldloc, vPs);
                    il.Emit(OpCodes.Brfalse, lblFromPsDone);
                    il.Emit(OpCodes.Ldloc, vFromPop);
                    il.Emit(OpCodes.Ldloc, vPs);
                    il.Emit(OpCodes.Ldlen);
                    il.Emit(OpCodes.Conv_I4);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vFromPop);

                    // toPop = (to.IsStatic ? 0 : 1) + (to.GetParameters()?.Length ?? 0)
                    var lblToStatic = il.Create(OpCodes.Ldc_I4_0);
                    var lblToPopSet = il.Create(OpCodes.Stloc, vToPop);
                    il.Append(lblFromPsDone);
                    il.Emit(OpCodes.Callvirt, mMbGetIsStatic);
                    il.Emit(OpCodes.Brtrue, lblToStatic);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Br, lblToPopSet);
                    il.Append(lblToStatic);
                    il.Append(lblToPopSet);

                    var lblToPsDone = il.Create(OpCodes.Ldloc, vFromPop);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Callvirt, mMbGetParams);
                    il.Emit(OpCodes.Stloc, vPs);
                    il.Emit(OpCodes.Ldloc, vPs);
                    il.Emit(OpCodes.Brfalse, lblToPsDone);
                    il.Emit(OpCodes.Ldloc, vToPop);
                    il.Emit(OpCodes.Ldloc, vPs);
                    il.Emit(OpCodes.Ldlen);
                    il.Emit(OpCodes.Conv_I4);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vToPop);

                    // if (fromPop == toPop) leave detect;
                    il.Append(lblToPsDone);
                    il.Emit(OpCodes.Ldloc, vToPop);
                    il.Emit(OpCodes.Beq, lblLeaveDetect);

                    // Check `to` IL body is strictly empty no-op: [0x2A] (ret) or [0x00, 0x2A] (nop; ret)
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Callvirt, mMbGetBody);
                    il.Emit(OpCodes.Stloc, vMb);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Brfalse, lblLeaveDetect);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Callvirt, mBodyGetIl);
                    il.Emit(OpCodes.Stloc, vIlBytes);
                    il.Emit(OpCodes.Ldloc, vIlBytes);
                    il.Emit(OpCodes.Brfalse, lblLeaveDetect);
                    il.Emit(OpCodes.Ldloc, vIlBytes);
                    il.Emit(OpCodes.Ldlen);
                    il.Emit(OpCodes.Conv_I4);
                    il.Emit(OpCodes.Stloc, vLen);

                    var lblCheckLen2 = il.Create(OpCodes.Ldloc, vLen);
                    var lblMarkNoop = il.Create(OpCodes.Ldc_I4_1);

                    // len == 1 && ilBytes[0] == 0x2A
                    il.Emit(OpCodes.Ldloc, vLen);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Bne_Un, lblCheckLen2);
                    il.Emit(OpCodes.Ldloc, vIlBytes);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldelem_U1);
                    il.Emit(OpCodes.Ldc_I4, 0x2A);
                    il.Emit(OpCodes.Beq, lblMarkNoop);
                    il.Emit(OpCodes.Br, lblLeaveDetect);

                    // len == 2 && ilBytes[0] == 0x00 && ilBytes[1] == 0x2A
                    il.Append(lblCheckLen2);
                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Bne_Un, lblLeaveDetect);
                    il.Emit(OpCodes.Ldloc, vIlBytes);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldelem_U1);
                    il.Emit(OpCodes.Brtrue, lblLeaveDetect);
                    il.Emit(OpCodes.Ldloc, vIlBytes);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Ldelem_U1);
                    il.Emit(OpCodes.Ldc_I4, 0x2A);
                    il.Emit(OpCodes.Bne_Un, lblLeaveDetect);

                    il.Append(lblMarkNoop);
                    il.Emit(OpCodes.Stloc, vUseNoop);
                    il.Append(lblLeaveDetect);

                    // catch (Exception) { useNoop = false; }
                    il.Append(detectCatchStart);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vUseNoop);
                    il.Emit(OpCodes.Leave, lblAfterDetect);

                    // result = new List<CodeInstruction>();
                    il.Append(lblAfterDetect);
                    il.Emit(OpCodes.Stloc, vResult);

                    // e = instructions.GetEnumerator(); try { while (e.MoveNext()) ... } finally { e?.Dispose(); }
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mIEnumGetEnum);
                    il.Emit(OpCodes.Stloc, vEnum);

                    var lblRetResult = il.Create(OpCodes.Ldloc, vResult);
                    var lblEnumCond = il.Create(OpCodes.Ldloc, vEnum);
                    var lblEnumBody = il.Create(OpCodes.Ldloc, vEnum);
                    var lblAddIns = il.Create(OpCodes.Ldloc, vResult);
                    var lblNormalReplace = il.Create(OpCodes.Ldloc, vIns);

                    var enumTryStart = il.Create(OpCodes.Br, lblEnumCond);
                    il.Append(enumTryStart);

                    il.Append(lblEnumBody);
                    il.Emit(OpCodes.Callvirt, mIEnumeratorCurrent);
                    il.Emit(OpCodes.Stloc, vIns);

                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Brfalse, lblAddIns);

                    // if ((ins.operand as MethodBase) == from)
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldfld, fCiOperand);
                    il.Emit(OpCodes.Isinst, tMethodBase);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Call, mMbOpEq);
                    il.Emit(OpCodes.Brfalse, lblAddIns);

                    il.Emit(OpCodes.Ldloc, vUseNoop);
                    il.Emit(OpCodes.Brfalse, lblNormalReplace);

                    // Safe no-op replacement:
                    // if (fromPop <= 0) { ins.opcode = OpCodes.Nop; ins.operand = null; result.Add(ins); }
                    // else { ins.opcode = OpCodes.Pop; ins.operand = null; result.Add(ins);
                    //        for (k=1; k<fromPop; k++) { lastPop = new CodeInstruction(OpCodes.Pop, null); result.Add(lastPop); }
                    //        move EndExceptionBlock entries from ins.blocks -> lastPop.blocks so EH ranges cover ALL Pops! }
                    var lblHasPops = il.Create(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldloc, vFromPop);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Bgt, lblHasPops);

                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldsfld, fOpNop);
                    il.Emit(OpCodes.Stfld, fCiOpcode);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Stfld, fCiOperand);
                    il.Emit(OpCodes.Br, lblAddIns);

                    il.Append(lblHasPops);
                    il.Emit(OpCodes.Ldsfld, fOpPop);
                    il.Emit(OpCodes.Stfld, fCiOpcode);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Stfld, fCiOperand);
                    il.Emit(OpCodes.Ldloc, vResult);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mListCiAdd);

                    var lblPopCond = il.Create(OpCodes.Ldloc, vK);
                    var lblPopBody = il.Create(OpCodes.Ldsfld, fOpPop);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Stloc, vLastPop);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vK);
                    il.Emit(OpCodes.Br, lblPopCond);

                    il.Append(lblPopBody);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Newobj, mCiCtor2);
                    il.Emit(OpCodes.Stloc, vLastPop);
                    il.Emit(OpCodes.Ldloc, vResult);
                    il.Emit(OpCodes.Ldloc, vLastPop);
                    il.Emit(OpCodes.Callvirt, mListCiAdd);
                    il.Emit(OpCodes.Ldloc, vK);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vK);

                    il.Append(lblPopCond);
                    il.Emit(OpCodes.Ldloc, vFromPop);
                    il.Emit(OpCodes.Blt, lblPopBody);

                    // If vLastPop != null && vIns.blocks != null && vLastPop.blocks != null:
                    // move all EndExceptionBlock (5) entries from vIns.blocks -> vLastPop.blocks in original order
                    il.Emit(OpCodes.Ldloc, vLastPop);
                    il.Emit(OpCodes.Brfalse, lblEnumCond);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldfld, fCiBlocks);
                    il.Emit(OpCodes.Stloc, vBlocks);
                    il.Emit(OpCodes.Ldloc, vBlocks);
                    il.Emit(OpCodes.Brfalse, lblEnumCond);
                    il.Emit(OpCodes.Ldloc, vLastPop);
                    il.Emit(OpCodes.Ldfld, fCiBlocks);
                    il.Emit(OpCodes.Stloc, vLastBlocks);
                    il.Emit(OpCodes.Ldloc, vLastBlocks);
                    il.Emit(OpCodes.Brfalse, lblEnumCond);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vB);

                    var lblEbCond = il.Create(OpCodes.Ldloc, vB);
                    var lblEbBody = il.Create(OpCodes.Ldloc, vBlocks);
                    var lblEbInc = il.Create(OpCodes.Ldloc, vB);
                    il.Emit(OpCodes.Br, lblEbCond);

                    il.Append(lblEbBody);
                    il.Emit(OpCodes.Ldloc, vB);
                    il.Emit(OpCodes.Callvirt, mListEbItem);
                    il.Emit(OpCodes.Stloc, vEb);
                    il.Emit(OpCodes.Ldloc, vEb);
                    il.Emit(OpCodes.Brfalse, lblEbInc);
                    il.Emit(OpCodes.Ldloc, vEb);
                    il.Emit(OpCodes.Ldfld, fEbBlockType);
                    il.Emit(OpCodes.Ldc_I4_5); // ExceptionBlockType.EndExceptionBlock == 5
                    il.Emit(OpCodes.Bne_Un, lblEbInc);
                    il.Emit(OpCodes.Ldloc, vLastBlocks);
                    il.Emit(OpCodes.Ldloc, vEb);
                    il.Emit(OpCodes.Callvirt, mListEbAdd);
                    il.Emit(OpCodes.Ldloc, vBlocks);
                    il.Emit(OpCodes.Ldloc, vB);
                    il.Emit(OpCodes.Callvirt, mListEbRemoveAt);
                    il.Emit(OpCodes.Br, lblEbCond);

                    il.Append(lblEbInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vB);

                    il.Append(lblEbCond);
                    il.Emit(OpCodes.Ldloc, vBlocks);
                    il.Emit(OpCodes.Callvirt, mListEbCount);
                    il.Emit(OpCodes.Blt, lblEbBody);
                    il.Emit(OpCodes.Br, lblEnumCond);

                    // Normal upstream MethodReplacer behavior:
                    // ins.opcode = to.IsConstructor ? OpCodes.Newobj : OpCodes.Call; ins.operand = to;
                    var lblUseNewobj = il.Create(OpCodes.Ldsfld, fOpNewobj);
                    var lblStoreOp = il.Create(OpCodes.Stfld, fCiOpcode);
                    il.Append(lblNormalReplace);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Callvirt, mMbGetIsCtor);
                    il.Emit(OpCodes.Brtrue, lblUseNewobj);
                    il.Emit(OpCodes.Ldsfld, fOpCall);
                    il.Emit(OpCodes.Br, lblStoreOp);
                    il.Append(lblUseNewobj);
                    il.Append(lblStoreOp);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Stfld, fCiOperand);

                    il.Append(lblAddIns);
                    il.Emit(OpCodes.Ldloc, vIns);
                    il.Emit(OpCodes.Callvirt, mListCiAdd);

                    il.Append(lblEnumCond);
                    il.Emit(OpCodes.Callvirt, mIEnumeratorMoveNext);
                    il.Emit(OpCodes.Brtrue, lblEnumBody);
                    il.Emit(OpCodes.Leave, lblRetResult);

                    // finally { if (e != null) e.Dispose(); }
                    var finStart = il.Create(OpCodes.Ldloc, vEnum);
                    var lblEndFin = il.Create(OpCodes.Endfinally);
                    il.Append(finStart);
                    il.Emit(OpCodes.Brfalse, lblEndFin);
                    il.Emit(OpCodes.Ldloc, vEnum);
                    il.Emit(OpCodes.Callvirt, mDisposableDispose);
                    il.Append(lblEndFin);

                    il.Append(lblRetResult);
                    il.Emit(OpCodes.Ret);

                    mSafeRepl.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = detectTryStart,
                        TryEnd = detectCatchStart,
                        HandlerStart = detectCatchStart,
                        HandlerEnd = lblAfterDetect,
                    });
                    mSafeRepl.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                    {
                        TryStart = enumTryStart,
                        TryEnd = finStart,
                        HandlerStart = finStart,
                        HandlerEnd = lblRetResult,
                    });
                }
                bridgeType.Methods.Add(mSafeRepl);

                mrMethod.Body.ExceptionHandlers.Clear();
                mrMethod.Body.Variables.Clear();
                mrMethod.Body.Instructions.Clear();
                {
                    var il = mrMethod.Body.GetILProcessor();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldarg_2);
                    il.Emit(OpCodes.Call, mSafeRepl);
                    il.Emit(OpCodes.Ret);
                }
                Console.WriteLine("  - Patched HarmonyLib.Transpilers.MethodReplacer -> GardenHarmonyBridge.SafeMethodReplacer (fixes mismatched-arity empty no-op calls like JsonAssets HoeDirtPatcher).");

                // 2f. Inject GardenHarmonyBridge.AllowFinalInstructions(Dictionary<int, CodeInstruction>) into UpdateWrapper:
                //     On 0% JIT, mono_interp_transform_method checks mono_method_can_access_method & mono_method_can_access_field.
                //     Widening any protected (Family/FamANDAssem) MethodBase & FieldInfo target referenced in the DMD
                //     before DetourMethodAndPersist guarantees 100% parity with ARM64 JIT's sdv_jit_can_access_* with 0% RX writes!
                var vFinalDict = updWrap.Body.Variables.First(v => v.VariableType.Name.StartsWith("Dictionary`2"));
                var tDictIntCi = vFinalDict.VariableType;
                var sampleGetValues = mod.GetMemberReferences().OfType<MethodReference>()
                    .First(m => m.Name == "get_Values" && m.DeclaringType.Name == "Dictionary`2");
                var mDictGetValues = new MethodReference("get_Values", sampleGetValues.ReturnType, tDictIntCi) { HasThis = true };
                var tRuntimeFieldHandle = RefCore("System", "RuntimeFieldHandle", true);
                var mFiGetFieldType = CoreMethod(tFieldInfo, "get_FieldType", tType, true);
                var mFiGetIsLiteral = CoreMethod(tFieldInfo, "get_IsLiteral", tBool, true);
                var mFiGetHandle = CoreMethod(tFieldInfo, "get_FieldHandle", tRuntimeFieldHandle, true);
                var mRfhGetValue = CoreMethod(tRuntimeFieldHandle, "get_Value", tIntPtr, true);

                var mAllowFinal = new MethodDefinition(
                    "AllowFinalInstructions",
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mAllowFinal.Parameters.Add(new ParameterDefinition("finalInstructions", ParameterAttributes.None, tDictIntCi));
                {
                    var vEnum = new VariableDefinition(tIEnumeratorCi);
                    var vCi = new VariableDefinition(ciType);
                    var vOpObj = new VariableDefinition(tObject);
                    var vMb = new VariableDefinition(tMethodBase);
                    var vFi = new VariableDefinition(tFieldInfo);
                    var vRfh = new VariableDefinition(tRuntimeFieldHandle);
                    var vPtr = new VariableDefinition(tIntPtr);
                    foreach (var v in new[] { vEnum, vCi, vOpObj, vMb, vFi, vRfh, vPtr })
                        mAllowFinal.Body.Variables.Add(v);
                    mAllowFinal.Body.InitLocals = true;

                    var il = mAllowFinal.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ret);
                    var outerCatch = il.Create(OpCodes.Pop);
                    var lblLeaveEnd = il.Create(OpCodes.Leave, endRet);

                    var outerTryStart = il.Create(OpCodes.Ldarg_0);
                    il.Append(outerTryStart);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mDictGetValues);
                    il.Emit(OpCodes.Callvirt, mIEnumGetEnum);
                    il.Emit(OpCodes.Stloc, vEnum);

                    var lblLoopCond = il.Create(OpCodes.Ldloc, vEnum);
                    var lblLoopBody = il.Create(OpCodes.Ldloc, vEnum);
                    var lblCheckField = il.Create(OpCodes.Ldloc, vOpObj);
                    var lblItemDone = il.Create(OpCodes.Leave, lblLoopCond);
                    var lblItemCatch = il.Create(OpCodes.Pop);
                    var finStart = il.Create(OpCodes.Ldloc, vEnum);
                    var lblAfterInner = il.Create(OpCodes.Leave, endRet);

                    var innerTryStart = il.Create(OpCodes.Br, lblLoopCond);
                    il.Append(innerTryStart);

                    il.Append(lblLoopBody);
                    il.Emit(OpCodes.Callvirt, mIEnumeratorCurrent);
                    il.Emit(OpCodes.Stloc, vCi);
                    il.Emit(OpCodes.Ldloc, vCi);
                    il.Emit(OpCodes.Brfalse, lblLoopCond);
                    il.Emit(OpCodes.Ldloc, vCi);
                    il.Emit(OpCodes.Ldfld, fCiOperand);
                    il.Emit(OpCodes.Stloc, vOpObj);
                    il.Emit(OpCodes.Ldloc, vOpObj);
                    il.Emit(OpCodes.Brfalse, lblLoopCond);

                    // Per-item try/catch: ensures a const (IsLiteral) field, FieldBuilder, open-generic, or DynamicMethod operand
                    // can NEVER abort widening subsequent protected methods/fields in this wrapper!
                    var itemTryStart = il.Create(OpCodes.Ldloc, vOpObj);
                    il.Append(itemTryStart);

                    // Case 1: MethodBase operand -> NativeAllowMethod
                    il.Emit(OpCodes.Isinst, tMethodBase);
                    il.Emit(OpCodes.Stloc, vMb);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Brfalse, lblCheckField);
                    il.Emit(OpCodes.Ldloc, vMb);
                    il.Emit(OpCodes.Call, mExtractPtr);
                    il.Emit(OpCodes.Stloc, vPtr);
                    il.Emit(OpCodes.Ldloc, vPtr);
                    il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                    il.Emit(OpCodes.Call, mIntPtrOpEq);
                    il.Emit(OpCodes.Brtrue, lblItemDone);
                    il.Emit(OpCodes.Ldloc, vPtr);
                    il.Emit(OpCodes.Call, pNativeAllowMethod);
                    il.Emit(OpCodes.Br, lblItemDone);

                    // Case 2: FieldInfo operand -> skip const (IsLiteral), touch fi.FieldType + NativeAllowField
                    il.Append(lblCheckField);
                    il.Emit(OpCodes.Isinst, tFieldInfo);
                    il.Emit(OpCodes.Stloc, vFi);
                    il.Emit(OpCodes.Ldloc, vFi);
                    il.Emit(OpCodes.Brfalse, lblItemDone);
                    il.Emit(OpCodes.Ldloc, vFi);
                    il.Emit(OpCodes.Callvirt, mFiGetIsLiteral);
                    il.Emit(OpCodes.Brtrue, lblItemDone);
                    il.Emit(OpCodes.Ldloc, vFi);
                    il.Emit(OpCodes.Callvirt, mFiGetFieldType);
                    il.Emit(OpCodes.Pop);
                    il.Emit(OpCodes.Ldloc, vFi);
                    il.Emit(OpCodes.Callvirt, mFiGetHandle);
                    il.Emit(OpCodes.Stloc, vRfh);
                    il.Emit(OpCodes.Ldloca, vRfh);
                    il.Emit(OpCodes.Call, mRfhGetValue);
                    il.Emit(OpCodes.Stloc, vPtr);
                    il.Emit(OpCodes.Ldloc, vPtr);
                    il.Emit(OpCodes.Ldsfld, mIntPtrZero);
                    il.Emit(OpCodes.Call, mIntPtrOpEq);
                    il.Emit(OpCodes.Brtrue, lblItemDone);
                    il.Emit(OpCodes.Ldloc, vPtr);
                    il.Emit(OpCodes.Call, pNativeAllowField);

                    il.Append(lblItemDone);
                    il.Append(lblItemCatch);
                    il.Emit(OpCodes.Leave, lblLoopCond);

                    il.Append(lblLoopCond);
                    il.Emit(OpCodes.Callvirt, mIEnumeratorMoveNext);
                    il.Emit(OpCodes.Brtrue, lblLoopBody);
                    il.Emit(OpCodes.Leave, lblAfterInner);

                    var lblEndFin = il.Create(OpCodes.Endfinally);
                    il.Append(finStart);
                    il.Emit(OpCodes.Brfalse, lblEndFin);
                    il.Emit(OpCodes.Ldloc, vEnum);
                    il.Emit(OpCodes.Callvirt, mDisposableDispose);
                    il.Append(lblEndFin);

                    il.Append(lblAfterInner);
                    il.Append(lblLeaveEnd);

                    il.Append(outerCatch);
                    il.Emit(OpCodes.Leave, endRet);
                    il.Append(endRet);

                    // Exception handlers ordered strictly innermost -> outermost (ECMA-335)
                    mAllowFinal.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = itemTryStart,
                        TryEnd = lblItemCatch,
                        HandlerStart = lblItemCatch,
                        HandlerEnd = lblLoopCond,
                    });
                    mAllowFinal.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                    {
                        TryStart = innerTryStart,
                        TryEnd = finStart,
                        HandlerStart = finStart,
                        HandlerEnd = lblAfterInner,
                    });
                    mAllowFinal.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = outerTryStart,
                        TryEnd = outerCatch,
                        HandlerStart = outerCatch,
                        HandlerEnd = endRet,
                    });
                }
                bridgeType.Methods.Add(mAllowFinal);

                var dmpIns = updWrap.Body.Instructions.First(i =>
                    i.OpCode == OpCodes.Call && i.Operand is MethodReference mr && mr.Name == "DetourMethodAndPersist");
                var anchorBeforeDetour = dmpIns.Previous.Previous; // ldarg.0 before ldloc.s V_5; call DetourMethodAndPersist
                var uwIl = updWrap.Body.GetILProcessor();
                uwIl.InsertBefore(anchorBeforeDetour, uwIl.Create(OpCodes.Ldloc, vFinalDict));
                uwIl.InsertBefore(anchorBeforeDetour, uwIl.Create(OpCodes.Call, mAllowFinal));
                Console.WriteLine("  - Wired GardenHarmonyBridge.AllowFinalInstructions into PatchFunctions.UpdateWrapper (0% JIT Family method & field parity).");

                // Bug #3 [CRITICAL]: Also wire Safe Mode bypass + AllowFinalInstructions into HarmonyLib.PatchFunctions.ReversePatch!
                // ReversePatcher.Patch() calls PatchFunctions.ReversePatch() directly, bypassing UpdateWrapper!
                var revPatch = pf.Methods.FirstOrDefault(m => m.Name == "ReversePatch");
                if (revPatch != null && revPatch.HasBody)
                {
                    var rpIl = revPatch.Body.GetILProcessor();
                    var rpFirst = revPatch.Body.Instructions[0];
                    var hmTypeRp = mod.GetType("HarmonyLib.HarmonyMethod") ?? throw new Exception("Missing HarmonyLib.HarmonyMethod");
                    var fHmMethodRp = hmTypeRp.Fields.First(f => f.Name == "method");

                    // At entry: if (GardenHarmonyBridge.IsSafeModeDisabled()) return standin != null ? standin.method : null;
                    var lblNotDisabled = rpFirst;
                    var lblRetNull = rpIl.Create(OpCodes.Ldnull);
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Call, mIsDisabled));
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Brfalse, lblNotDisabled));
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Ldarg_0));
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Brfalse, lblRetNull));
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Ldarg_0));
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Ldfld, fHmMethodRp));
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Ret));
                    rpIl.InsertBefore(rpFirst, lblRetNull);
                    rpIl.InsertBefore(rpFirst, rpIl.Create(OpCodes.Ret));

                    // Right before Memory.DetourMethod: AllowFinalInstructions(finalInstructions)!
                    var rpFinalDict = revPatch.Body.Variables.FirstOrDefault(v =>
                        v.VariableType.FullName.Contains("Dictionary") && v.VariableType.FullName.Contains("CodeInstruction"));
                    var rpDetourIns = revPatch.Body.Instructions.FirstOrDefault(i =>
                        i.OpCode == OpCodes.Call && i.Operand is MethodReference mr && mr.Name == "DetourMethod");
                    if (rpFinalDict != null && rpDetourIns != null)
                    {
                        // Anchor before ldarg.0; ldfld standin.method; ldloc.3; call Memory.DetourMethod
                        var rpAnchor = rpDetourIns.Previous.Previous.Previous;
                        rpIl.InsertBefore(rpAnchor, rpIl.Create(OpCodes.Ldloc, rpFinalDict));
                        rpIl.InsertBefore(rpAnchor, rpIl.Create(OpCodes.Call, mAllowFinal));
                        Console.WriteLine("  - Wired Safe Mode bypass + AllowFinalInstructions into PatchFunctions.ReversePatch (Bug #3 [HarmonyReversePatch] parity!).");
                    }
                }
            }

            // 2g. Inject GardenHarmonyBridge.FixTranspilerCompat & FixTranspilerList into Harmony.Patch, PatchProcessor.Patch AND PatchFunctions.UpdateWrapper:
            //     CRITICAL v3.0.4/v3.0.5 FIX for SpaceCore.Patches.GameLocationPatcher TargetInvocationException (ArgumentNullException: source)!
            //     Bug #34 fix: PatchClassProcessor.ProcessPatchJob (Harmony.PatchAll() / [HarmonyPatch]) bypasses Harmony.Patch & PatchProcessor.Patch!
            //     Calling FixTranspilerList(original, transpilers) directly inside PatchFunctions.UpdateWrapper covers 100% of ALL Harmony paths!
            {
                var hmType = mod.GetType("HarmonyLib.HarmonyMethod") ?? throw new Exception("Missing HarmonyLib.HarmonyMethod");
                var fHmMethod = hmType.Fields.First(f => f.Name == "method");
                var fHmMethodName = hmType.Fields.First(f => f.Name == "methodName");
                var tMemberInfo = RefCore("System.Reflection", "MemberInfo");
                var tAssembly = RefCore("System.Reflection", "Assembly");
                var mMiGetName = CoreMethod(tMemberInfo, "get_Name", tString, true);
                var mMiGetDeclType = CoreMethod(tMemberInfo, "get_DeclaringType", tType, true);
                var mTypeGetFullName = CoreMethod(tType, "get_FullName", tString, true);
                var mTypeGetAssembly = CoreMethod(tType, "get_Assembly", tAssembly, true);
                var mAsmGetType = CoreMethod(tAssembly, "GetType", tType, true, tString);
                var mStrEq = CoreMethod(tString, "op_Equality", tBool, false, tString, tString);

                // Helper: MethodInfo ResolveTranspilerCompat(MethodBase original, MethodInfo mi)
                var mResolveTr = new MethodDefinition(
                    "ResolveTranspilerCompat",
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tMethodInfo);
                mResolveTr.Parameters.Add(new ParameterDefinition("original", ParameterAttributes.None, tMethodBase));
                mResolveTr.Parameters.Add(new ParameterDefinition("mi", ParameterAttributes.None, tMethodInfo));
                {
                    var vDt = new VariableDefinition(tType);
                    var vAsm = new VariableDefinition(tAssembly);
                    var vScType = new VariableDefinition(tType);
                    var vGetLocal = new VariableDefinition(tMethodInfo);
                    var vArgs = new VariableDefinition(tObjectArr);
                    var vMob = new VariableDefinition(tMethodInfo);
                    var vRes = new VariableDefinition(tMethodInfo);
                    foreach (var v in new[] { vDt, vAsm, vScType, vGetLocal, vArgs, vMob, vRes })
                        mResolveTr.Body.Variables.Add(v);
                    mResolveTr.Body.InitLocals = true;

                    var il = mResolveTr.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ldloc, vRes);
                    var catchStart = il.Create(OpCodes.Pop);
                    var lblLeaveEnd = il.Create(OpCodes.Leave, endRet);

                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Stloc, vRes);

                    var tryStart = il.Create(OpCodes.Ldarg_0);
                    il.Append(tryStart);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // if (mi.Name != "Transpile_AnswerDialogueAction") return mi;
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mMiGetName);
                    il.Emit(OpCodes.Ldstr, "Transpile_AnswerDialogueAction");
                    il.Emit(OpCodes.Call, mStrEq);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // dt = mi.DeclaringType; if (dt == null || dt.FullName != "SpaceCore.Patches.GameLocationPatcher") return mi;
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mMiGetDeclType);
                    il.Emit(OpCodes.Stloc, vDt);
                    il.Emit(OpCodes.Ldloc, vDt);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldloc, vDt);
                    il.Emit(OpCodes.Callvirt, mTypeGetFullName);
                    il.Emit(OpCodes.Ldstr, "SpaceCore.Patches.GameLocationPatcher");
                    il.Emit(OpCodes.Call, mStrEq);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // Check if SpaceCore.SpaceCore.GetLocalIndexForMethod(original, "skill_responses") != null
                    var lblLookupMob = il.Create(OpCodes.Ldloc, vDt);
                    il.Emit(OpCodes.Ldloc, vDt);
                    il.Emit(OpCodes.Callvirt, mTypeGetAssembly);
                    il.Emit(OpCodes.Stloc, vAsm);
                    il.Emit(OpCodes.Ldloc, vAsm);
                    il.Emit(OpCodes.Brfalse, lblLookupMob);
                    il.Emit(OpCodes.Ldloc, vAsm);
                    il.Emit(OpCodes.Ldstr, "SpaceCore.SpaceCore");
                    il.Emit(OpCodes.Callvirt, mAsmGetType);
                    il.Emit(OpCodes.Stloc, vScType);
                    il.Emit(OpCodes.Ldloc, vScType);
                    il.Emit(OpCodes.Brfalse, lblLookupMob);
                    il.Emit(OpCodes.Ldloc, vScType);
                    il.Emit(OpCodes.Ldstr, "GetLocalIndexForMethod");
                    il.Emit(OpCodes.Ldc_I4, 56); // Public | NonPublic | Static
                    il.Emit(OpCodes.Callvirt, mTypeGetMethod);
                    il.Emit(OpCodes.Stloc, vGetLocal);
                    il.Emit(OpCodes.Ldloc, vGetLocal);
                    il.Emit(OpCodes.Brfalse, lblLookupMob);

                    il.Emit(OpCodes.Ldc_I4_2);
                    il.Emit(OpCodes.Newarr, tObject);
                    il.Emit(OpCodes.Stloc, vArgs);
                    il.Emit(OpCodes.Ldloc, vArgs);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Stelem_Ref);
                    il.Emit(OpCodes.Ldloc, vArgs);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Ldstr, "skill_responses");
                    il.Emit(OpCodes.Stelem_Ref);
                    il.Emit(OpCodes.Ldloc, vGetLocal);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Ldloc, vArgs);
                    il.Emit(OpCodes.Callvirt, mMethodBaseInvoke);
                    il.Emit(OpCodes.Brtrue, lblLeaveEnd); // PDB locals available -> keep original transpiler!

                    // mob = dt.GetMethod("Transpile_AnswerDialogueActionMobile", Public | NonPublic | Static);
                    il.Append(lblLookupMob);
                    il.Emit(OpCodes.Ldstr, "Transpile_AnswerDialogueActionMobile");
                    il.Emit(OpCodes.Ldc_I4, 56);
                    il.Emit(OpCodes.Callvirt, mTypeGetMethod);
                    il.Emit(OpCodes.Stloc, vMob);
                    il.Emit(OpCodes.Ldloc, vMob);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldloc, vMob);
                    il.Emit(OpCodes.Stloc, vRes);

                    il.Append(lblLeaveEnd);
                    il.Append(catchStart);
                    il.Emit(OpCodes.Leave, endRet);
                    il.Append(endRet);
                    il.Emit(OpCodes.Ret);

                    mResolveTr.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = tryStart,
                        TryEnd = catchStart,
                        HandlerStart = catchStart,
                        HandlerEnd = endRet,
                    });
                }
                bridgeType.Methods.Add(mResolveTr);

                var mFixTranspiler = new MethodDefinition(
                    "FixTranspilerCompat",
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mFixTranspiler.Parameters.Add(new ParameterDefinition("original", ParameterAttributes.None, tMethodBase));
                mFixTranspiler.Parameters.Add(new ParameterDefinition("transpiler", ParameterAttributes.None, hmType));
                {
                    var vMob = new VariableDefinition(tMethodInfo);
                    mFixTranspiler.Body.Variables.Add(vMob);
                    mFixTranspiler.Body.InitLocals = true;
                    var il = mFixTranspiler.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ret);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Brfalse, endRet);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brfalse, endRet);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldfld, fHmMethod);
                    il.Emit(OpCodes.Call, mResolveTr);
                    il.Emit(OpCodes.Stloc, vMob);
                    il.Emit(OpCodes.Ldloc, vMob);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldfld, fHmMethod);
                    il.Emit(OpCodes.Beq, endRet);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloc, vMob);
                    il.Emit(OpCodes.Stfld, fHmMethod);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldfld, fHmMethodName);
                    il.Emit(OpCodes.Brfalse, endRet);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloc, vMob);
                    il.Emit(OpCodes.Callvirt, mMiGetName);
                    il.Emit(OpCodes.Stfld, fHmMethodName);
                    il.Append(endRet);
                }
                bridgeType.Methods.Add(mFixTranspiler);

                // Bug #34 [HIGH]: FixTranspilerList(MethodBase original, List<MethodInfo> list) called in PatchFunctions.UpdateWrapper!
                var getSortedTranCall = updWrap.Body.Instructions.Where(i =>
                    i.OpCode == OpCodes.Call && i.Operand is MethodReference mr && mr.Name == "GetSortedPatchMethods").ElementAt(2);
                var stlocTran = getSortedTranCall.Next; // stloc.3 (List<MethodInfo> transpilers)
                var tListMi = getSortedTranCall.Operand is MethodReference gsr ? gsr.ReturnType : throw new Exception("Missing GetSortedPatchMethods return type");
                var tListMiGen = (GenericInstanceType)tListMi;
                var mListMiCount = new MethodReference("get_Count", tInt32, tListMiGen) { HasThis = true };
                var mListMiGet = new MethodReference("get_Item", tListMiGen.ElementType.GenericParameters[0], tListMiGen) { HasThis = true };
                mListMiGet.Parameters.Add(new ParameterDefinition(tInt32));
                var mListMiSet = new MethodReference("set_Item", tVoid, tListMiGen) { HasThis = true };
                mListMiSet.Parameters.Add(new ParameterDefinition(tInt32));
                mListMiSet.Parameters.Add(new ParameterDefinition(tListMiGen.ElementType.GenericParameters[0]));

                var mFixTranspilerList = new MethodDefinition(
                    "FixTranspilerList",
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mFixTranspilerList.Parameters.Add(new ParameterDefinition("original", ParameterAttributes.None, tMethodBase));
                mFixTranspilerList.Parameters.Add(new ParameterDefinition("transpilers", ParameterAttributes.None, tListMi));
                {
                    var vI = new VariableDefinition(tInt32);
                    var vCur = new VariableDefinition(tMethodInfo);
                    var vRep = new VariableDefinition(tMethodInfo);
                    foreach (var v in new[] { vI, vCur, vRep })
                        mFixTranspilerList.Body.Variables.Add(v);
                    mFixTranspilerList.Body.InitLocals = true;

                    var il = mFixTranspilerList.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ret);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Brfalse, endRet);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Brfalse, endRet);

                    var lblCond = il.Create(OpCodes.Ldloc, vI);
                    var lblBody = il.Create(OpCodes.Ldarg_1);
                    var lblInc = il.Create(OpCodes.Ldloc, vI);

                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vI);
                    il.Emit(OpCodes.Br, lblCond);

                    il.Append(lblBody);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Callvirt, mListMiGet);
                    il.Emit(OpCodes.Stloc, vCur);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Call, mResolveTr);
                    il.Emit(OpCodes.Stloc, vRep);
                    il.Emit(OpCodes.Ldloc, vRep);
                    il.Emit(OpCodes.Ldloc, vCur);
                    il.Emit(OpCodes.Beq, lblInc);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldloc, vRep);
                    il.Emit(OpCodes.Callvirt, mListMiSet);

                    il.Append(lblInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);

                    il.Append(lblCond);
                    il.Emit(OpCodes.Ldarg_1);
                    il.Emit(OpCodes.Callvirt, mListMiCount);
                    il.Emit(OpCodes.Blt, lblBody);
                    il.Append(endRet);
                }
                bridgeType.Methods.Add(mFixTranspilerList);

                // Inject FixTranspilerList(original, transpilers) immediately after stloc.3 in PatchFunctions.UpdateWrapper
                {
                    var uwIl2 = updWrap.Body.GetILProcessor();
                    var afterTran = stlocTran.Next;
                    uwIl2.InsertBefore(afterTran, uwIl2.Create(OpCodes.Ldarg_0));
                    uwIl2.InsertBefore(afterTran, uwIl2.Create(OpCodes.Ldloc_3));
                    uwIl2.InsertBefore(afterTran, uwIl2.Create(OpCodes.Call, mFixTranspilerList));
                }

                var harmType = mod.GetType("HarmonyLib.Harmony") ?? throw new Exception("Missing HarmonyLib.Harmony");
                var harmPatch = harmType.Methods.First(m => m.Name == "Patch" && m.Parameters.Count == 5);
                var hpIl = harmPatch.Body.GetILProcessor();
                var hpFirst = harmPatch.Body.Instructions[0];
                hpIl.InsertBefore(hpFirst, hpIl.Create(OpCodes.Ldarg_1));
                hpIl.InsertBefore(hpFirst, hpIl.Create(OpCodes.Ldarg_S, harmPatch.Parameters[3]));
                hpIl.InsertBefore(hpFirst, hpIl.Create(OpCodes.Call, mFixTranspiler));

                var ppType = mod.GetType("HarmonyLib.PatchProcessor") ?? throw new Exception("Missing HarmonyLib.PatchProcessor");
                var fPpOrig = ppType.Fields.First(f => f.Name == "original");
                var fPpTran = ppType.Fields.First(f => f.Name == "transpiler");
                var ppPatch = ppType.Methods.First(m => m.Name == "Patch" && m.Parameters.Count == 0);
                var ppIl = ppPatch.Body.GetILProcessor();
                var ppFirst = ppPatch.Body.Instructions[0];
                ppIl.InsertBefore(ppFirst, ppIl.Create(OpCodes.Ldarg_0));
                ppIl.InsertBefore(ppFirst, ppIl.Create(OpCodes.Ldfld, fPpOrig));
                ppIl.InsertBefore(ppFirst, ppIl.Create(OpCodes.Ldarg_0));
                ppIl.InsertBefore(ppFirst, ppIl.Create(OpCodes.Ldfld, fPpTran));
                ppIl.InsertBefore(ppFirst, ppIl.Create(OpCodes.Call, mFixTranspiler));
                Console.WriteLine("  - Wired GardenHarmonyBridge.FixTranspilerCompat + FixTranspilerList into Harmony.Patch, PatchProcessor.Patch & PatchFunctions.UpdateWrapper (Bug #34: 100% PatchAll/attribute coverage!).");
            }

            asm.Write(outPath);
            Console.WriteLine($"  [OK] Wrote {outPath} ({new FileInfo(outPath).Length} B)");
        }

        private static void PatchTouchControls(string srcPath, string outPath, params string[] searchDirs)
        {
            Console.WriteLine("[3/4] Neutralizing dormant Harmony patches in v7-touch.dll -> v3-touch.dll...");
            var rp = new ReaderParameters { AssemblyResolver = MakeResolver(searchDirs) };
            using var asm = AssemblyDefinition.ReadAssembly(srcPath, rp);
            var mod = asm.MainModule;

            var me = mod.GetType("SDViOSTouchControls.ModEntry") ?? throw new Exception("Missing SDViOSTouchControls.ModEntry");
            var dml = mod.GetType("SDViOSTouchControls.DeferredMapLoader") ?? throw new Exception("Missing SDViOSTouchControls.DeferredMapLoader");

            // 3a. Replace pure-Harmony methods and unsafe eager Texture2D disPoser with clean ret
            ReplaceWithRet(me.Methods.First(m => m.Name == "ApplyHarmonyPatches"));
            ReplaceWithRet(me.Methods.First(m => m.Name == "PatchClientBounds"));
            ReplaceWithRet(dml.Methods.First(m => m.Name == "ApplyHarmonyPatches"));
            var mPurge = me.Methods.FirstOrDefault(m => m.Name == "PurgeNonCoreAssets" && m.HasBody);
            if (mPurge != null)
            {
                ReplaceWithRet(mPurge);
                Console.WriteLine("  - Neutralized ModEntry.PurgeNonCoreAssets (prevents ReturnToTitle/QuickLoad ObjectDisposedException on C# mod Texture2Ds; MapRamOptimizer handles safe GC pruning).");
            }
            Console.WriteLine("  - Neutralized ModEntry.ApplyHarmonyPatches, ModEntry.PatchClientBounds, DeferredMapLoader.ApplyHarmonyPatches.");

            // 3b. NeutralizeOldTouchVirtualPad: skip only the Harmony try-block (keep 100% of Reflection field neutralization!)
            var neut = me.Methods.First(m => m.Name == "NeutralizeOldTouchVirtualPad");
            {
                var il = neut.Body.GetILProcessor();
                var harmonyNew = neut.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Newobj && i.Operand is MethodReference mr && mr.DeclaringType.FullName == "HarmonyLib.Harmony");
                if (harmonyNew == null) throw new Exception("Could not locate Harmony.ctor in NeutralizeOldTouchVirtualPad");
                // The ldstr right before newobj Harmony::.ctor is the start of the inner Harmony try block
                var harmonyTryStart = harmonyNew.Previous;
                var innerEh = neut.Body.ExceptionHandlers.FirstOrDefault(eh => eh.TryStart == harmonyTryStart)
                    ?? throw new Exception("Could not locate Harmony inner ExceptionHandler in NeutralizeOldTouchVirtualPad");
                var skipTarget = innerEh.HandlerEnd;
                // Insert Leave to HandlerEnd right at harmonyTryStart (valid inside try block!)
                var leaveIns = il.Create(OpCodes.Leave, skipTarget);
                il.InsertBefore(harmonyTryStart, leaveIns);
                // Keep innerEh.TryStart anchored at leaveIns so EH bounds stay valid
                innerEh.TryStart = leaveIns;
                Console.WriteLine("  - Skipped Harmony detour block in NeutralizeOldTouchVirtualPad (kept Reflection cleanup).");
            }

            // 3c. ConfigureBufferedEngineLogger: skip Harmony block after AutoFlush = false (keep AutoFlush = false!)
            var cfgLog = me.Methods.First(m => m.Name == "ConfigureBufferedEngineLogger");
            {
                var il = cfgLog.Body.GetILProcessor();
                var harmonyNew = cfgLog.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Newobj && i.Operand is MethodReference mr && mr.DeclaringType.FullName == "HarmonyLib.Harmony");
                if (harmonyNew == null) throw new Exception("Could not locate Harmony.ctor in ConfigureBufferedEngineLogger");
                var ldstrBefore = harmonyNew.Previous;
                var outerRet = cfgLog.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret);
                var leaveIns = il.Create(OpCodes.Leave, outerRet);
                il.InsertBefore(ldstrBefore, leaveIns);
                // H12 fix: retarget IL_00ae `brfalse.s ldstrBefore` (when _engineLoggerWriter == null) to `leaveIns`!
                foreach (var brIns in cfgLog.Body.Instructions)
                {
                    if (brIns != leaveIns && brIns.Operand == ldstrBefore)
                        brIns.Operand = leaveIns;
                }
                Console.WriteLine("  - Skipped Harmony detour block in ConfigureBufferedEngineLogger (kept AutoFlush = false + retargeted null-writer branch).");
            }

            // 3d. Bug #6 [HIGH]: QuickSaveManager.SanitizeNonVanillaMonsters deletes ALL custom C# monsters!
            //     Inject IsMonsterRegisteredForSave(Type) checking SpaceCore.SpaceCore.ModTypes via reflection
            //     so SpaceCore-registered custom monsters (SVE/RSV/Sword & Sorcery/East Scarp) are preserved on Save!
            var qsm = mod.GetType("SDViOSTouchControls.QuickSaveManager");
            var mSanMon = qsm?.Methods.FirstOrDefault(m => m.Name == "SanitizeNonVanillaMonsters" && m.HasBody);
            if (qsm != null && mSanMon != null)
            {
                var coreScope = mod.TypeSystem.CoreLibrary;
                var tBool = mod.TypeSystem.Boolean;
                var tInt32 = mod.TypeSystem.Int32;
                var tObject = mod.TypeSystem.Object;
                var tString = mod.TypeSystem.String;
                var tVoid = mod.TypeSystem.Void;
                var tType = new TypeReference("System", "Type", mod, coreScope, false);
                var tAppDomain = new TypeReference("System", "AppDomain", mod, coreScope, false);
                var tAsm = new TypeReference("System.Reflection", "Assembly", mod, coreScope, false);
                var tAsmArr = new ArrayType(tAsm);
                var tAsmName = new TypeReference("System.Reflection", "AssemblyName", mod, coreScope, false);
                var tFieldInfo = new TypeReference("System.Reflection", "FieldInfo", mod, coreScope, false);
                var tPropInfo = new TypeReference("System.Reflection", "PropertyInfo", mod, coreScope, false);
                var tBindingFlags = new TypeReference("System.Reflection", "BindingFlags", mod, coreScope, true);
                var tIEnum = new TypeReference("System.Collections", "IEnumerable", mod, coreScope, false);
                var tIEnumerator = new TypeReference("System.Collections", "IEnumerator", mod, coreScope, false);
                var tIDisposable = new TypeReference("System", "IDisposable", mod, coreScope, false);
                var tException = new TypeReference("System", "Exception", mod, coreScope, false);

                MethodReference CoreRef(TypeReference decl, string name, TypeReference ret, bool hasThis, params TypeReference[] ps)
                {
                    var mr = new MethodReference(name, ret, decl) { HasThis = hasThis };
                    foreach (var p in ps) mr.Parameters.Add(new ParameterDefinition(p));
                    return mr;
                }

                var mCurDom = CoreRef(tAppDomain, "get_CurrentDomain", tAppDomain, false);
                var mGetAsms = CoreRef(tAppDomain, "GetAssemblies", tAsmArr, true);
                var mAsmGetName = CoreRef(tAsm, "GetName", tAsmName, true);
                var mAsmNameGetName = CoreRef(tAsmName, "get_Name", tString, true);
                var mStrEq = CoreRef(tString, "op_Equality", tBool, false, tString, tString);
                var mAsmGetType = CoreRef(tAsm, "GetType", tType, true, tString);
                var mTypeGetField = CoreRef(tType, "GetField", tFieldInfo, true, tString, tBindingFlags);
                var mTypeGetProp = CoreRef(tType, "GetProperty", tPropInfo, true, tString, tBindingFlags);
                var mTypeGetProp1 = CoreRef(tType, "GetProperty", tPropInfo, true, tString);
                var mTypeGetBase = CoreRef(tType, "get_BaseType", tType, true);
                var mObjArr = new ArrayType(tObject);
                var tMemberInfo = new TypeReference("System.Reflection", "MemberInfo", mod, coreScope, false);
                var mMiGetCustomAttrs = CoreRef(tMemberInfo, "GetCustomAttributes", mObjArr, true, tBool);
                var mMiGetName = CoreRef(tMemberInfo, "get_Name", tString, true);
                var mObjGetType = CoreRef(tObject, "GetType", tType, true);
                var mFieldGetVal = CoreRef(tFieldInfo, "GetValue", tObject, true, tObject);
                var mPropGetVal = CoreRef(tPropInfo, "GetValue", tObject, true, tObject);
                var mGetEnum = CoreRef(tIEnum, "GetEnumerator", tIEnumerator, true);
                var mMoveNext = CoreRef(tIEnumerator, "MoveNext", tBool, true);
                var mGetCur = CoreRef(tIEnumerator, "get_Current", tObject, true);
                var mObjEquals = CoreRef(tObject, "Equals", tBool, false, tObject, tObject);
                var mDispose = CoreRef(tIDisposable, "Dispose", tVoid, true);

                var fScInit = new FieldDefinition("_scModTypesInit", FieldAttributes.Private | FieldAttributes.Static, tBool);
                var fScField = new FieldDefinition("_scModTypesField", FieldAttributes.Private | FieldAttributes.Static, tFieldInfo);
                var fScProp = new FieldDefinition("_scModTypesProp", FieldAttributes.Private | FieldAttributes.Static, tPropInfo);
                qsm.Fields.Add(fScInit);
                qsm.Fields.Add(fScField);
                qsm.Fields.Add(fScProp);

                var mIsReg = new MethodDefinition(
                    "IsMonsterRegisteredForSave",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tBool);
                mIsReg.Parameters.Add(new ParameterDefinition("monsterType", ParameterAttributes.None, tType));
                {
                    var vRes = new VariableDefinition(tBool);
                    var vAsms = new VariableDefinition(tAsmArr);
                    var vI = new VariableDefinition(tInt32);
                    var vScAsm = new VariableDefinition(tAsm);
                    var vScType = new VariableDefinition(tType);
                    var vRaw = new VariableDefinition(tObject);
                    var vFld = new VariableDefinition(tFieldInfo);
                    var vPrp = new VariableDefinition(tPropInfo);
                    var vEn = new VariableDefinition(tIEnumerator);
                    var vDisp = new VariableDefinition(tIDisposable);
                    var vBase = new VariableDefinition(tType);
                    var vAttrs = new VariableDefinition(mObjArr);
                    var vA = new VariableDefinition(tInt32);
                    var vAttr = new VariableDefinition(tObject);
                    var vAttrType = new VariableDefinition(tType);
                    foreach (var v in new[] { vRes, vAsms, vI, vScAsm, vScType, vRaw, vFld, vPrp, vEn, vDisp, vBase, vAttrs, vA, vAttr, vAttrType })
                        mIsReg.Body.Variables.Add(v);
                    mIsReg.Body.InitLocals = true;

                    var il = mIsReg.Body.GetILProcessor();
                    var endRet = il.Create(OpCodes.Ldloc, vRes);
                    var catchStart = il.Create(OpCodes.Pop);
                    var lblLeaveEnd = il.Create(OpCodes.Leave, endRet);

                    var tryStart = il.Create(OpCodes.Ldarg_0);
                    il.Append(tryStart);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);

                    // 1. Generic [XmlInclude(typeof(monsterType))] check along monsterType's base chain (non-SpaceCore mods)
                    var lblCheckScCache = il.Create(OpCodes.Ldsfld, fScInit);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Callvirt, mTypeGetBase);
                    il.Emit(OpCodes.Stloc, vBase);

                    var lblBaseCond = il.Create(OpCodes.Ldloc, vBase);
                    var lblBaseBody = il.Create(OpCodes.Ldloc, vBase);
                    var lblBaseNext = il.Create(OpCodes.Ldloc, vBase);
                    il.Emit(OpCodes.Br, lblBaseCond);

                    il.Append(lblBaseBody);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Callvirt, mMiGetCustomAttrs);
                    il.Emit(OpCodes.Stloc, vAttrs);
                    il.Emit(OpCodes.Ldloc, vAttrs);
                    il.Emit(OpCodes.Brfalse, lblBaseNext);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vA);

                    var lblAttrCond = il.Create(OpCodes.Ldloc, vA);
                    var lblAttrBody = il.Create(OpCodes.Ldloc, vAttrs);
                    var lblAttrInc = il.Create(OpCodes.Ldloc, vA);
                    il.Emit(OpCodes.Br, lblAttrCond);

                    il.Append(lblAttrBody);
                    il.Emit(OpCodes.Ldloc, vA);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Stloc, vAttr);
                    il.Emit(OpCodes.Ldloc, vAttr);
                    il.Emit(OpCodes.Brfalse, lblAttrInc);
                    il.Emit(OpCodes.Ldloc, vAttr);
                    il.Emit(OpCodes.Callvirt, mObjGetType);
                    il.Emit(OpCodes.Stloc, vAttrType);
                    il.Emit(OpCodes.Ldloc, vAttrType);
                    il.Emit(OpCodes.Callvirt, mMiGetName);
                    il.Emit(OpCodes.Ldstr, "XmlIncludeAttribute");
                    il.Emit(OpCodes.Call, mStrEq);
                    il.Emit(OpCodes.Brfalse, lblAttrInc);
                    il.Emit(OpCodes.Ldloc, vAttrType);
                    il.Emit(OpCodes.Ldstr, "Type");
                    il.Emit(OpCodes.Callvirt, mTypeGetProp1);
                    il.Emit(OpCodes.Stloc, vPrp);
                    il.Emit(OpCodes.Ldloc, vPrp);
                    il.Emit(OpCodes.Brfalse, lblAttrInc);
                    il.Emit(OpCodes.Ldloc, vPrp);
                    il.Emit(OpCodes.Ldloc, vAttr);
                    il.Emit(OpCodes.Callvirt, mPropGetVal);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, mObjEquals);
                    il.Emit(OpCodes.Brfalse, lblAttrInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vRes);
                    il.Emit(OpCodes.Leave, endRet);

                    il.Append(lblAttrInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vA);

                    il.Append(lblAttrCond);
                    il.Emit(OpCodes.Ldloc, vAttrs);
                    il.Emit(OpCodes.Ldlen);
                    il.Emit(OpCodes.Conv_I4);
                    il.Emit(OpCodes.Blt, lblAttrBody);

                    il.Append(lblBaseNext);
                    il.Emit(OpCodes.Callvirt, mTypeGetBase);
                    il.Emit(OpCodes.Stloc, vBase);

                    il.Append(lblBaseCond);
                    il.Emit(OpCodes.Brtrue, lblBaseBody);

                    // 2. Cached SpaceCore.SpaceCore.ModTypes reflection lookup (AppDomain.GetAssemblies runs AT MOST ONCE!)
                    var lblReadCached = il.Create(OpCodes.Ldsfld, fScField);
                    il.Append(lblCheckScCache);
                    il.Emit(OpCodes.Brtrue, lblReadCached);

                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stsfld, fScInit);
                    il.Emit(OpCodes.Call, mCurDom);
                    il.Emit(OpCodes.Callvirt, mGetAsms);
                    il.Emit(OpCodes.Stloc, vAsms);
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Stloc, vI);

                    var lblAsmCond = il.Create(OpCodes.Ldloc, vI);
                    var lblAsmBody = il.Create(OpCodes.Ldloc, vAsms);
                    var lblAsmInc = il.Create(OpCodes.Ldloc, vI);
                    var lblAfterAsm = il.Create(OpCodes.Ldloc, vScAsm);

                    il.Emit(OpCodes.Br, lblAsmCond);
                    il.Append(lblAsmBody);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Callvirt, mAsmGetName);
                    il.Emit(OpCodes.Callvirt, mAsmNameGetName);
                    il.Emit(OpCodes.Ldstr, "SpaceCore");
                    il.Emit(OpCodes.Call, mStrEq);
                    il.Emit(OpCodes.Brfalse, lblAsmInc);
                    il.Emit(OpCodes.Ldloc, vAsms);
                    il.Emit(OpCodes.Ldloc, vI);
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Stloc, vScAsm);
                    il.Emit(OpCodes.Br, lblAfterAsm);

                    il.Append(lblAsmInc);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Add);
                    il.Emit(OpCodes.Stloc, vI);

                    il.Append(lblAsmCond);
                    il.Emit(OpCodes.Ldloc, vAsms);
                    il.Emit(OpCodes.Ldlen);
                    il.Emit(OpCodes.Conv_I4);
                    il.Emit(OpCodes.Blt, lblAsmBody);

                    il.Append(lblAfterAsm);
                    il.Emit(OpCodes.Brfalse, lblReadCached);

                    il.Emit(OpCodes.Ldloc, vScAsm);
                    il.Emit(OpCodes.Ldstr, "SpaceCore.SpaceCore");
                    il.Emit(OpCodes.Callvirt, mAsmGetType);
                    il.Emit(OpCodes.Stloc, vScType);
                    il.Emit(OpCodes.Ldloc, vScType);
                    il.Emit(OpCodes.Brfalse, lblReadCached);

                    il.Emit(OpCodes.Ldloc, vScType);
                    il.Emit(OpCodes.Ldstr, "ModTypes");
                    il.Emit(OpCodes.Ldc_I4, 56);
                    il.Emit(OpCodes.Callvirt, mTypeGetField);
                    il.Emit(OpCodes.Stsfld, fScField);

                    il.Emit(OpCodes.Ldloc, vScType);
                    il.Emit(OpCodes.Ldstr, "ModTypes");
                    il.Emit(OpCodes.Ldc_I4, 56);
                    il.Emit(OpCodes.Callvirt, mTypeGetProp);
                    il.Emit(OpCodes.Stsfld, fScProp);

                    // Read value from cached FieldInfo or PropertyInfo
                    var lblHaveRaw = il.Create(OpCodes.Ldloc, vRaw);
                    var lblTryProp = il.Create(OpCodes.Ldsfld, fScProp);
                    il.Append(lblReadCached);
                    il.Emit(OpCodes.Stloc, vFld);
                    il.Emit(OpCodes.Ldloc, vFld);
                    il.Emit(OpCodes.Brfalse, lblTryProp);
                    il.Emit(OpCodes.Ldloc, vFld);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Callvirt, mFieldGetVal);
                    il.Emit(OpCodes.Stloc, vRaw);
                    il.Emit(OpCodes.Ldloc, vRaw);
                    il.Emit(OpCodes.Brtrue, lblHaveRaw);

                    il.Append(lblTryProp);
                    il.Emit(OpCodes.Stloc, vPrp);
                    il.Emit(OpCodes.Ldloc, vPrp);
                    il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                    il.Emit(OpCodes.Ldloc, vPrp);
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Callvirt, mPropGetVal);
                    il.Emit(OpCodes.Stloc, vRaw);

                    il.Append(lblHaveRaw);
                    il.Emit(OpCodes.Isinst, tIEnum);
                    il.Emit(OpCodes.Dup);
                    var lblNotEnum = il.Create(OpCodes.Pop);
                    il.Emit(OpCodes.Brfalse, lblNotEnum);
                    il.Emit(OpCodes.Callvirt, mGetEnum);
                    il.Emit(OpCodes.Stloc, vEn);

                    var lblEnumTryStart = il.Create(OpCodes.Br, lblLeaveEnd); // patched below
                    var lblEnumCond = il.Create(OpCodes.Ldloc, vEn);
                    lblEnumTryStart.Operand = lblEnumCond;
                    var lblEnumBody = il.Create(OpCodes.Ldloc, vEn);
                    var lblEnumFin = il.Create(OpCodes.Ldloc, vEn);
                    var lblAfterFin = il.Create(OpCodes.Leave, endRet);

                    il.Append(lblEnumTryStart);
                    il.Append(lblEnumBody);
                    il.Emit(OpCodes.Callvirt, mGetCur);
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Call, mObjEquals);
                    il.Emit(OpCodes.Brfalse, lblEnumCond);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stloc, vRes);
                    il.Emit(OpCodes.Leave, lblAfterFin);

                    il.Append(lblEnumCond);
                    il.Emit(OpCodes.Callvirt, mMoveNext);
                    il.Emit(OpCodes.Brtrue, lblEnumBody);
                    il.Emit(OpCodes.Leave, lblAfterFin);

                    il.Append(lblEnumFin);
                    il.Emit(OpCodes.Isinst, tIDisposable);
                    il.Emit(OpCodes.Stloc, vDisp);
                    il.Emit(OpCodes.Ldloc, vDisp);
                    var lblEndFin = il.Create(OpCodes.Endfinally);
                    il.Emit(OpCodes.Brfalse, lblEndFin);
                    il.Emit(OpCodes.Ldloc, vDisp);
                    il.Emit(OpCodes.Callvirt, mDispose);
                    il.Append(lblEndFin);

                    il.Append(lblAfterFin);
                    il.Append(lblNotEnum);
                    il.Append(lblLeaveEnd);
                    il.Append(catchStart);
                    il.Emit(OpCodes.Leave, endRet);
                    il.Append(endRet);
                    il.Emit(OpCodes.Ret);

                    mIsReg.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                    {
                        TryStart = lblEnumTryStart,
                        TryEnd = lblEnumFin,
                        HandlerStart = lblEnumFin,
                        HandlerEnd = lblAfterFin,
                    });
                    mIsReg.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                    {
                        CatchType = tException,
                        TryStart = tryStart,
                        TryEnd = catchStart,
                        HandlerStart = catchStart,
                        HandlerEnd = endRet,
                    });
                }
                qsm.Methods.Add(mIsReg);

                // In SanitizeNonVanillaMonsters: right after `Assembly::op_Inequality` + `brfalse <skip>` (IL_0089..008e),
                // skip removing the monster if IsMonsterRegisteredForSave(npc.GetType()) is true!
                var assemNeq = mSanMon.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Call && i.Operand is MethodReference mr &&
                    mr.DeclaringType.Name == "Assembly" && mr.Name == "op_Inequality");
                if (assemNeq != null && assemNeq.Next != null && assemNeq.Next.Operand is Instruction skipTarget)
                {
                    var getTypeIns = mSanMon.Body.Instructions.First(i =>
                        i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference mr && mr.Name == "GetType");
                    var ldNpc = getTypeIns.Previous;
                    var afterBr = assemNeq.Next.Next;
                    var sil = mSanMon.Body.GetILProcessor();
                    sil.InsertBefore(afterBr, ldNpc.Operand is VariableDefinition vdNpc
                        ? sil.Create(ldNpc.OpCode, vdNpc)
                        : sil.Create(ldNpc.OpCode));
                    sil.InsertBefore(afterBr, sil.Create(OpCodes.Callvirt, (MethodReference)getTypeIns.Operand));
                    sil.InsertBefore(afterBr, sil.Create(OpCodes.Call, mIsReg));
                    sil.InsertBefore(afterBr, sil.Create(OpCodes.Brtrue, skipTarget));
                    Console.WriteLine("  - Patched QuickSaveManager.SanitizeNonVanillaMonsters (XmlInclude + cached SpaceCore.ModTypes).");
                }
            }

            asm.Write(outPath);
            Console.WriteLine($"  [OK] Wrote {outPath} ({new FileInfo(outPath).Length} B)");
        }

        private static void PatchHostResources(string srcHost, string outHost, byte[] v3HarmonyBytes, byte[] v3TouchBytes, params string[] searchDirs)
        {
            Console.WriteLine("[4/5] Patching host DLL (SafeDetourRuntimePlatform, EnsureHarmonyPatched, VKM guard & embedded resources) -> v3-host.dll...");
            var rp = new ReaderParameters { AssemblyResolver = MakeResolver(searchDirs) };
            using var asm = AssemblyDefinition.ReadAssembly(srcHost, rp);
            var mod = asm.MainModule;
            var res = mod.Resources;

            // 4a. Patch SafeDetourRuntimePlatform in SDViOS.dll (v3.0.3):
            //     CRITICAL 0% JIT STATIC REGISTRAR RULE:
            //     NEVER add fields or methods to SafeDetourRuntimePlatform (Type 0x02000003) or any type preceding
            //     SDViOS.AppDelegate (Type 0x0200000E)! The 0% JIT SDViOS executable's Static Objective-C Registrar
            //     hardcodes SDViOS.AppDelegate's exact MethodDef/FieldDef tokens (e.g. AppDelegate..ctor == 0x06000040).
            //     Instead, append GardenSafePinStore at the VERY END of mod.Types (after 0x0200002E) so 100% of existing
            //     TypeDef, FieldDef, and MethodDef tokens remain bit-for-bit identical to v7-host.dll!
            var safePlat = mod.Types.FirstOrDefault(t => t.Name == "SafeDetourRuntimePlatform")
                ?? throw new Exception("Missing SafeDetourRuntimePlatform in v7-host.dll");
            {
                var coreScope = mod.TypeSystem.CoreLibrary;
                var collScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Collections") ?? coreScope;
                var thrScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Threading") ?? coreScope;

                var tVoid = mod.TypeSystem.Void;
                var tObject = mod.TypeSystem.Object;
                var tIntPtr = mod.TypeSystem.IntPtr;
                var tMethodBase = new TypeReference("System.Reflection", "MethodBase", mod, coreScope, false);

                // Patch GetNativeStart in-place (0 added methods/fields!): replace GetFunctionPointer() with get_Value()
                var getNative = safePlat.Methods.First(m => m.Name == "GetNativeStart");
                bool replacedGetFp = false;
                foreach (var ins in getNative.Body.Instructions)
                {
                    if (ins.OpCode == OpCodes.Call && ins.Operand is MethodReference mr &&
                        mr.DeclaringType.Name == "RuntimeMethodHandle" && mr.Name == "GetFunctionPointer")
                    {
                        ins.Operand = new MethodReference("get_Value", tIntPtr, mr.DeclaringType) { HasThis = true };
                        replacedGetFp = true;
                        break;
                    }
                }
                if (!replacedGetFp) throw new Exception("Could not find RuntimeMethodHandle::GetFunctionPointer in SafeDetourRuntimePlatform.GetNativeStart");
                Console.WriteLine("  - Patched SafeDetourRuntimePlatform.GetNativeStart -> MethodHandle.Value (0% JIT safe).");

                // Append internal static GardenSafePinStore at the VERY END of mod.Types (preserves all existing RIDs!)
                var tListOpen = new TypeReference("System.Collections.Generic", "List`1", mod, collScope, false);
                tListOpen.GenericParameters.Add(new GenericParameter("T", tListOpen));
                var tListMb = new GenericInstanceType(tListOpen);
                tListMb.GenericArguments.Add(tMethodBase);

                var mObjCtor = new MethodReference(".ctor", tVoid, tObject) { HasThis = true };
                var mListCtor = new MethodReference(".ctor", tVoid, tListMb) { HasThis = true };
                var mListAdd = new MethodReference("Add", tVoid, tListMb) { HasThis = true };
                mListAdd.Parameters.Add(new ParameterDefinition(tListOpen.GenericParameters[0]));

                var tMonitor = new TypeReference("System.Threading", "Monitor", mod, thrScope, false);
                var mMonEnter = new MethodReference("Enter", tVoid, tMonitor) { HasThis = false };
                mMonEnter.Parameters.Add(new ParameterDefinition(tObject));
                var mMonExit = new MethodReference("Exit", tVoid, tMonitor) { HasThis = false };
                mMonExit.Parameters.Add(new ParameterDefinition(tObject));

                var pinStore = new TypeDefinition(
                    "SDViOS",
                    "GardenSafePinStore",
                    TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                    tObject);
                var fPinLock = new FieldDefinition("_gardenPinLock", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly, tObject);
                var fPinned = new FieldDefinition("_gardenPinned", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly, tListMb);
                pinStore.Fields.Add(fPinLock);
                pinStore.Fields.Add(fPinned);

                var cctor = new MethodDefinition(
                    ".cctor",
                    MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                    tVoid);
                {
                    var cil = cctor.Body.GetILProcessor();
                    cil.Emit(OpCodes.Newobj, mObjCtor);
                    cil.Emit(OpCodes.Stsfld, fPinLock);
                    cil.Emit(OpCodes.Newobj, mListCtor);
                    cil.Emit(OpCodes.Stsfld, fPinned);
                    cil.Emit(OpCodes.Ret);
                }
                pinStore.Methods.Add(cctor);

                var mPinImpl = new MethodDefinition(
                    "PinImpl",
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tVoid);
                mPinImpl.Parameters.Add(new ParameterDefinition("method", ParameterAttributes.None, tMethodBase));
                {
                    var pil = mPinImpl.Body.GetILProcessor();
                    var endRet = pil.Create(OpCodes.Ret);

                    pil.Emit(OpCodes.Ldarg_0);
                    pil.Emit(OpCodes.Brfalse, endRet);

                    pil.Emit(OpCodes.Ldsfld, fPinLock);
                    pil.Emit(OpCodes.Call, mMonEnter);

                    var tryStart = pil.Create(OpCodes.Ldsfld, fPinned);
                    pil.Append(tryStart);
                    pil.Emit(OpCodes.Ldarg_0);
                    pil.Emit(OpCodes.Callvirt, mListAdd);
                    pil.Emit(OpCodes.Leave, endRet);

                    var finStart = pil.Create(OpCodes.Ldsfld, fPinLock);
                    pil.Append(finStart);
                    pil.Emit(OpCodes.Call, mMonExit);
                    pil.Emit(OpCodes.Endfinally);

                    pil.Append(endRet);

                    mPinImpl.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                    {
                        TryStart = tryStart,
                        TryEnd = finStart,
                        HandlerStart = finStart,
                        HandlerEnd = endRet,
                    });
                }
                pinStore.Methods.Add(mPinImpl);
                mod.Types.Add(pinStore); // Appended at END -> 0 token shifts on any existing type!

                var pinMethod = safePlat.Methods.First(m => m.Name == "Pin");
                pinMethod.Body.ExceptionHandlers.Clear();
                pinMethod.Body.Variables.Clear();
                pinMethod.Body.Instructions.Clear();
                {
                    var pil = pinMethod.Body.GetILProcessor();
                    pil.Emit(OpCodes.Ldarg_1);
                    pil.Emit(OpCodes.Call, mPinImpl);
                    pil.Emit(OpCodes.Ret);
                }
                Console.WriteLine("  - Patched SafeDetourRuntimePlatform.Pin -> SDViOS.GardenSafePinStore.PinImpl (appended at end, 100% Static Registrar tokens preserved!).");
            }

            // 4a-2. Bug #1 [CRITICAL] & #33: Patch RuntimeHarmonyPatcher.EnsureHarmonyPatched IN-PLACE (0 added fields/methods!):
            //       1) Never overwrite an existing non-empty 0Harmony.dll (preserves Garden.m SHA-256 sync, smapi_v1.stamp & OTA hot-patches!).
            //       2) Completely short-circuit the legacy Mono.Cecil mutation block (which stripped DetourHelper::get_Runtime & broke SHA-256!).
            var rhpType = mod.Types.FirstOrDefault(t => t.Name == "RuntimeHarmonyPatcher")
                ?? throw new Exception("Missing RuntimeHarmonyPatcher in v7-host.dll");
            var ehpMethod = rhpType.Methods.First(m => m.Name == "EnsureHarmonyPatched" && m.HasBody);
            {
                var fileExistsCall = ehpMethod.Body.Instructions.First(i =>
                    i.OpCode == OpCodes.Call && i.Operand is MethodReference mr &&
                    mr.DeclaringType.Name == "File" && mr.Name == "Exists");
                var mFileExists = (MethodReference)fileExistsCall.Operand;
                var fileScope = mFileExists.DeclaringType.Scope;
                var tFileInfo = new TypeReference("System.IO", "FileInfo", mod, fileScope, false);
                var mFiCtor = new MethodReference(".ctor", mod.TypeSystem.Void, tFileInfo) { HasThis = true };
                mFiCtor.Parameters.Add(new ParameterDefinition(mod.TypeSystem.String));
                var mFiLen = new MethodReference("get_Length", mod.TypeSystem.Int64, tFileInfo) { HasThis = true };

                var mStrNullOrEmpty = (MethodReference)ehpMethod.Body.Instructions.First(i =>
                    i.OpCode == OpCodes.Call && i.Operand is MethodReference mr &&
                    mr.DeclaringType.Name == "String" && mr.Name == "IsNullOrEmpty").Operand;

                var il = ehpMethod.Body.GetILProcessor();
                // Insert early return right after the `.app/` guard (first `ret` instruction -> next instruction is GetExecutingAssembly)
                var firstRet = ehpMethod.Body.Instructions.First(i => i.OpCode == OpCodes.Ret);
                var deployStart = firstRet.Next;
                var earlyTry = il.Create(OpCodes.Ldarg_0);
                var lblDoDeploy = deployStart;

                // C6 fix: if (string.IsNullOrEmpty(path)) return; if (File.Exists(path) && new FileInfo(path).Length > 0) return;
                // AND retarget existing IL_0001 / IL_0011 `brfalse deployStart` instructions to `earlyTry` so the guard is NOT dead code!
                il.InsertBefore(deployStart, earlyTry);
                il.InsertBefore(deployStart, il.Create(OpCodes.Call, mStrNullOrEmpty));
                il.InsertBefore(deployStart, il.Create(OpCodes.Brtrue, firstRet));
                il.InsertBefore(deployStart, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(deployStart, il.Create(OpCodes.Call, mFileExists));
                il.InsertBefore(deployStart, il.Create(OpCodes.Brfalse, lblDoDeploy));
                il.InsertBefore(deployStart, il.Create(OpCodes.Ldarg_0));
                il.InsertBefore(deployStart, il.Create(OpCodes.Newobj, mFiCtor));
                il.InsertBefore(deployStart, il.Create(OpCodes.Callvirt, mFiLen));
                il.InsertBefore(deployStart, il.Create(OpCodes.Ldc_I4_0));
                il.InsertBefore(deployStart, il.Create(OpCodes.Conv_I8));
                il.InsertBefore(deployStart, il.Create(OpCodes.Ble, lblDoDeploy));
                il.InsertBefore(deployStart, il.Create(OpCodes.Ret));

                // Retarget all existing branches before earlyTry (IL_0001, IL_0011) whose target was deployStart
                foreach (var brIns in ehpMethod.Body.Instructions)
                {
                    if (brIns == earlyTry) break;
                    if (brIns.Operand == deployStart)
                        brIns.Operand = earlyTry;
                }

                // Neutralize the legacy Cecil rewrite block right at `fileExistsCall.Previous` (`ldarg.0; call File::Exists`):
                // Replace `ldarg.0` with `ret` so any fallback path returns immediately without ever touching Mono.Cecil!
                var cecilEntry = fileExistsCall.Previous;
                cecilEntry.OpCode = OpCodes.Ret;
                cecilEntry.Operand = null;
                Console.WriteLine("  - Patched RuntimeHarmonyPatcher.EnsureHarmonyPatched (preserves existing/hot-patched 0Harmony.dll + neutralized legacy Cecil mutation; Bug #1/#33).");
            }

            // 4a-3. Bug #35 [HIGH]: Patch VirtualKeyboardManager.Update() IN-PLACE (0 added fields/methods!):
            //       When SDVMobileControls sets GameHost.DisableBuiltInTouchInput = true, skip legacy UIAlertController
            //       keyboard polling so it NEVER races ahead of SDVKeyboardInputVC!
            var vkmType = mod.Types.FirstOrDefault(t => t.Name == "VirtualKeyboardManager");
            var ghType = mod.Types.FirstOrDefault(t => t.Name == "GameHost");
            var mGetDisableTouch = ghType?.Methods.FirstOrDefault(m => m.Name == "get_DisableBuiltInTouchInput");
            var vkmUpdate = vkmType?.Methods.FirstOrDefault(m => m.Name == "Update" && m.HasBody);
            if (vkmUpdate != null && mGetDisableTouch != null)
            {
                var vil = vkmUpdate.Body.GetILProcessor();
                var vFirst = vkmUpdate.Body.Instructions[0];
                vil.InsertBefore(vFirst, vil.Create(OpCodes.Call, mGetDisableTouch));
                vil.InsertBefore(vFirst, vil.Create(OpCodes.Brfalse, vFirst));
                vil.InsertBefore(vFirst, vil.Create(OpCodes.Ret));
                Console.WriteLine("  - Patched VirtualKeyboardManager.Update to respect GameHost.DisableBuiltInTouchInput (Bug #35).");
            }

            // 4a-4. v3.0.7 [CRITICAL]: Neutralize SafeDetourNativePlatform.SetMemPerms, Apply, Copy IN-PLACE (0 added fields/methods!):
            //       Because SafeDetourRuntimePlatform.GetNativeStart returns MethodHandle.Value (a MonoMethod* heap pointer),
            //       any mod invoking MonoMod.RuntimeDetour directly would otherwise call raw mprotect(RWX) and overwrite
            //       the MonoMethod C struct with ARM64 jump bytes -> instant heap corruption & SIGSEGV!
            var safeNativePlat = mod.Types.FirstOrDefault(t => t.Name == "SafeDetourNativePlatform");
            if (safeNativePlat != null)
            {
                int neutralized = 0;
                foreach (var mName in new[] { "SetMemPerms", "Apply", "Copy" })
                {
                    var sm = safeNativePlat.Methods.FirstOrDefault(m => m.Name == mName && m.HasBody);
                    if (sm != null)
                    {
                        ReplaceWithRet(sm);
                        neutralized++;
                    }
                }
                Console.WriteLine($"  - Neutralized SafeDetourNativePlatform.{neutralized}/3 unsafe raw-mprotect/write methods in-place (0 token shifts).");
            }

            // 4a-5. v3.0.8 [PERF]: Short-circuit *.XmlSerializers.dll probes in GameHost.<SetupAssemblyResolver>b__0 IN-PLACE (0 token shifts!):
            //       .NET XmlSerializer always probes for optional *.XmlSerializers.dll; logging them as WARN triggered 22 sync disk flushes per session!
            var asmResLambda = mod.GetTypes()
                .SelectMany(t => t.Methods)
                .FirstOrDefault(m => m.HasBody && m.Name.Contains("SetupAssemblyResolver") &&
                    m.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "System.Private.CoreLib.dll"));
            if (asmResLambda != null)
            {
                var eqIns = asmResLambda.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference mr &&
                    mr.DeclaringType.FullName == "System.String" && mr.Name == "Equals" && mr.Parameters.Count == 2);
                var coreLibLdstr = asmResLambda.Body.Instructions.FirstOrDefault(i =>
                    i.OpCode == OpCodes.Ldstr && (string)i.Operand == "System.Private.CoreLib.dll");
                var retNullBr = asmResLambda.Body.Instructions.FirstOrDefault(i =>
                    (i.OpCode == OpCodes.Brtrue_S || i.OpCode == OpCodes.Brtrue) &&
                    i.Operand is Instruction tgt && tgt.OpCode == OpCodes.Ldnull && tgt.Next?.OpCode == OpCodes.Ret);
                if (eqIns != null && coreLibLdstr?.Previous != null && retNullBr?.Operand is Instruction retNullTarget)
                {
                    var eqMr = (MethodReference)eqIns.Operand;
                    var mEndsWith = new MethodReference("EndsWith", mod.TypeSystem.Boolean, eqMr.DeclaringType) { HasThis = true };
                    mEndsWith.Parameters.Add(new ParameterDefinition(eqMr.Parameters[0].ParameterType));
                    mEndsWith.Parameters.Add(new ParameterDefinition(eqMr.Parameters[1].ParameterType));

                    var anchor = coreLibLdstr.Previous; // ldloc.0 before "System.Private.CoreLib.dll"
                    var ail = asmResLambda.Body.GetILProcessor();
                    ail.InsertBefore(anchor, ail.Create(OpCodes.Ldloc_0));
                    ail.InsertBefore(anchor, ail.Create(OpCodes.Ldstr, ".XmlSerializers.dll"));
                    ail.InsertBefore(anchor, ail.Create(OpCodes.Ldc_I4_5)); // StringComparison.OrdinalIgnoreCase
                    ail.InsertBefore(anchor, ail.Create(OpCodes.Callvirt, mEndsWith));
                    ail.InsertBefore(anchor, ail.Create(OpCodes.Brtrue, retNullTarget));
                    Console.WriteLine("  - Patched GameHost.<SetupAssemblyResolver> to short-circuit *.XmlSerializers.dll probes (0 WARN flushes, 0 token shifts).");
                }
            }

            // Keep the reflection wrapper, inner exception and stack in this warning.
            var launch = ghType.Methods.First(m => m.Name == "Launch" && m.HasBody);
            var initWarning = launch.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr &&
                (string)i.Operand == "[GameHost] InitializeBeforeFirstAssetLoaded invocation warning: ");
            var exceptionLoad = initWarning.Next;
            var messageCall = exceptionLoad?.Next;
            if (exceptionLoad?.Operand is not VariableDefinition warningException || warningException.Index != 55 ||
                warningException.VariableType.FullName != "System.Exception" ||
                messageCall?.OpCode != OpCodes.Callvirt || messageCall.Operand is not MethodReference messageGetter ||
                messageGetter.DeclaringType.FullName != "System.Exception" || messageGetter.Name != "get_Message")
                throw new Exception("Unexpected GameHost.Launch initialization warning IL (expected V_55 Exception.get_Message)");
            messageCall.Operand = new MethodReference("ToString", mod.TypeSystem.String, mod.TypeSystem.Object) { HasThis = true };

            // 4b. Replace embedded 0Harmony.dll + SDViOSTouchControls.dll resources
            bool repHarmony = false, repTouch = false;
            for (int i = 0; i < res.Count; i++)
            {
                if (res[i].Name == "SDViOS.Resources.0Harmony.dll")
                {
                    res[i] = new EmbeddedResource("SDViOS.Resources.0Harmony.dll", ManifestResourceAttributes.Public, v3HarmonyBytes);
                    repHarmony = true;
                }
                else if (res[i].Name == "SDViOS.Resources.Mods.SDViOSTouchControls.SDViOSTouchControls.dll")
                {
                    res[i] = new EmbeddedResource("SDViOS.Resources.Mods.SDViOSTouchControls.SDViOSTouchControls.dll", ManifestResourceAttributes.Public, v3TouchBytes);
                    repTouch = true;
                }
            }
            if (!repHarmony) throw new Exception("Missing embedded resource SDViOS.Resources.0Harmony.dll in v7-host.dll");
            if (!repTouch) throw new Exception("Missing embedded resource SDViOS.Resources.Mods.SDViOSTouchControls.SDViOSTouchControls.dll in v7-host.dll");

            asm.Write(outHost);
            Console.WriteLine($"  - Replaced embedded 0Harmony.dll ({v3HarmonyBytes.Length} B) & SDViOSTouchControls.dll ({v3TouchBytes.Length} B).");
            Console.WriteLine($"  [OK] Wrote {outHost} ({new FileInfo(outHost).Length} B)");
        }

        private static void PatchMonoGame(string srcMg, string outMg, params string[] searchDirs)
        {
            Console.WriteLine("[5/5] Patching MonoGame Lazy OggStreamSoundEffect (6-track LRU) + FromStream(Stream, isOgg) -> native stb_vorbis (v7-monogame.dll -> v3-monogame.dll)...");
            var rp = new ReaderParameters { AssemblyResolver = MakeResolver(searchDirs) };
            using var asm = AssemblyDefinition.ReadAssembly(srcMg, rp);
            var mod = asm.MainModule;

            var tSe = mod.GetType("Microsoft.Xna.Framework.Audio.SoundEffect")
                ?? throw new Exception("Missing SoundEffect in MonoGame.Framework.dll");
            var tOgg = mod.GetType("Microsoft.Xna.Framework.Audio.OggStreamSoundEffect")
                ?? throw new Exception("Missing OggStreamSoundEffect in MonoGame.Framework.dll");
            var tSei = mod.GetType("Microsoft.Xna.Framework.Audio.SoundEffectInstance")
                ?? throw new Exception("Missing SoundEffectInstance in MonoGame.Framework.dll");
            var tOalBuf = mod.GetType("Microsoft.Xna.Framework.Audio.OALSoundBuffer")
                ?? throw new Exception("Missing OALSoundBuffer in MonoGame.Framework.dll");
            var tSePool = mod.GetType("Microsoft.Xna.Framework.Audio.SoundEffectInstancePool")
                ?? throw new Exception("Missing SoundEffectInstancePool in MonoGame.Framework.dll");

            var mSeCtor3 = tSe.Methods.First(m =>
                m.Name == ".ctor" && m.Parameters.Count == 3 &&
                m.Parameters[0].ParameterType.FullName == "System.Byte[]");
            var mSeCtorStream = tSe.Methods.First(m =>
                m.Name == ".ctor" && m.Parameters.Count == 1 &&
                m.Parameters[0].ParameterType.FullName == "System.IO.Stream");
            var mSeFromStream1 = tSe.Methods.First(m =>
                m.Name == "FromStream" && m.Parameters.Count == 1);
            var mSeFromStream2 = tSe.Methods.First(m =>
                m.Name == "FromStream" && m.Parameters.Count == 2);
            var mSePlatformDispose = tSe.Methods.First(m =>
                m.Name == "PlatformDispose" && m.HasBody);
            var fSeSoundBuffer = tSe.Fields.First(f => f.Name == "SoundBuffer");
            var fSeDuration = tSe.Fields.First(f => f.Name == "_duration");

            // v3.0.8 [CRITICAL AUDIO FIX]: Mono 8.0.33 (both 0% JIT & ARM64 JIT) enforces ECMA-335 member visibility
            // upfront when transforming/compiling GardenOggDecoder. SoundEffect._duration and SoundEffect..ctor(Stream)
            // are Private in MonoGame.Framework.dll, causing FieldAccessException (100% audio loss + 32/32 OpenAL leak)
            // and MethodAccessException (UI Info Suite 2 crash). Flip access bits Private -> Assembly (internal) in-place (0 token shifts!).
            fSeDuration.IsPrivate = false;
            fSeDuration.IsAssembly = true;
            mSeCtorStream.IsPrivate = false;
            mSeCtorStream.IsAssembly = true;

            var fPoolPlaying = tSePool.Fields.First(f => f.Name == "_playingInstances");
            var fPoolLocker = tSePool.Fields.First(f => f.Name == "_locker");
            fPoolPlaying.IsPrivate = false;
            fPoolPlaying.IsAssembly = true;
            fPoolLocker.IsPrivate = false;
            fPoolLocker.IsAssembly = true;

            var mOggCtor = tOgg.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 1 && m.HasBody);
            var mSeiPlatformPlay = tSei.Methods.First(m => m.Name == "PlatformPlay" && m.HasBody);
            var mSeiPlatformResume = tSei.Methods.First(m => m.Name == "PlatformResume" && m.HasBody);
            var mSeiStop1 = tSei.Methods.First(m => m.Name == "Stop" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Boolean");
            var fSeiEffect = tSei.Fields.First(f => f.Name == "_effect");
            var mSeiGetIsDisposed = tSei.Methods.First(m => m.Name == "get_IsDisposed" && m.Parameters.Count == 0);
            var mSeiGetState = tSei.Methods.First(m => m.Name == "get_State" && m.Parameters.Count == 0);

            var mOalCtor = tOalBuf.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 0);
            var mOalBind = tOalBuf.Methods.First(m => m.Name == "BindDataBuffer" && m.Parameters.Count == 5);
            var mOalDispose = tOalBuf.Methods.First(m => m.Name == "Dispose" && m.Parameters.Count == 0);
            var mPoolStop = tSePool.Methods.First(m => m.Name == "StopPooledInstances" && m.Parameters.Count == 1);

            var coreScope = mod.TypeSystem.CoreLibrary;
            var interopScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Runtime.InteropServices") ?? coreScope;
            var collScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Collections") ?? coreScope;
            var thrScope = (IMetadataScope)mod.AssemblyReferences.FirstOrDefault(a => a.Name == "System.Threading") ?? coreScope;

            var tVoid = mod.TypeSystem.Void;
            var tBool = mod.TypeSystem.Boolean;
            var tObject = mod.TypeSystem.Object;
            var tString = mod.TypeSystem.String;
            var tInt32 = mod.TypeSystem.Int32;
            var tDouble = mod.TypeSystem.Double;
            var tIntPtr = mod.TypeSystem.IntPtr;
            var tByteArr = new ArrayType(mod.TypeSystem.Byte);
            var tByRefInt = new ByReferenceType(tInt32);
            var tException = new TypeReference("System", "Exception", mod, coreScope, false);
            var tArgNullEx = new TypeReference("System", "ArgumentNullException", mod, coreScope, false);
            var tTimeSpan = new TypeReference("System", "TimeSpan", mod, coreScope, true);
            var tWeakRef = new TypeReference("System", "WeakReference", mod, coreScope, false);
            var tStream = mSeCtorStream.Parameters[0].ParameterType;
            var tMemStream = new TypeReference("System.IO", "MemoryStream", mod, coreScope, false);
            var tMarshal = new TypeReference("System.Runtime.InteropServices", "Marshal", mod, interopScope, false);
            var tMonitor = new TypeReference("System.Threading", "Monitor", mod, thrScope, false);

            // M11 fix: ConditionalWeakTable<SoundEffect, string> so un-disposed OggStreamSoundEffects can be GC'd!
            var tCwtOpen = new TypeReference("System.Runtime.CompilerServices", "ConditionalWeakTable`2", mod, coreScope, false);
            tCwtOpen.GenericParameters.Add(new GenericParameter("TKey", tCwtOpen));
            tCwtOpen.GenericParameters.Add(new GenericParameter("TValue", tCwtOpen));
            var tCwtSeStr = new GenericInstanceType(tCwtOpen);
            tCwtSeStr.GenericArguments.Add(tSe);
            tCwtSeStr.GenericArguments.Add(tString);

            var tListOpen = new TypeReference("System.Collections.Generic", "List`1", mod, collScope, false);
            tListOpen.GenericParameters.Add(new GenericParameter("T", tListOpen));
            var tListSe = new GenericInstanceType(tListOpen);
            tListSe.GenericArguments.Add(tSe);
            var tListSei = new GenericInstanceType(tListOpen);
            tListSei.GenericArguments.Add(tSei);
            var tListWr = new GenericInstanceType(tListOpen);
            tListWr.GenericArguments.Add(tWeakRef);

            var mObjCtor = new MethodReference(".ctor", tVoid, tObject) { HasThis = true };
            var mArgNullCtor = new MethodReference(".ctor", tVoid, tArgNullEx) { HasThis = true };
            mArgNullCtor.Parameters.Add(new ParameterDefinition(tString));
            var mTimeSpanFromSec = new MethodReference("FromSeconds", tTimeSpan, tTimeSpan) { HasThis = false };
            mTimeSpanFromSec.Parameters.Add(new ParameterDefinition(tDouble));
            var mWrCtor = new MethodReference(".ctor", tVoid, tWeakRef) { HasThis = true };
            mWrCtor.Parameters.Add(new ParameterDefinition(tObject));
            var mWrGetTarget = new MethodReference("get_Target", tObject, tWeakRef) { HasThis = true };

            var mMsCtor0 = new MethodReference(".ctor", tVoid, tMemStream) { HasThis = true };
            var mMsCtorBytes = new MethodReference(".ctor", tVoid, tMemStream) { HasThis = true };
            mMsCtorBytes.Parameters.Add(new ParameterDefinition(tByteArr));
            var mMsToArray = new MethodReference("ToArray", tByteArr, tMemStream) { HasThis = true };
            var mStreamCopyTo = new MethodReference("CopyTo", tVoid, tStream) { HasThis = true };
            mStreamCopyTo.Parameters.Add(new ParameterDefinition(tStream));

            var mMonEnter = new MethodReference("Enter", tVoid, tMonitor) { HasThis = false };
            mMonEnter.Parameters.Add(new ParameterDefinition(tObject));
            var mMonExit = new MethodReference("Exit", tVoid, tMonitor) { HasThis = false };
            mMonExit.Parameters.Add(new ParameterDefinition(tObject));

            var mCwtCtor = new MethodReference(".ctor", tVoid, tCwtSeStr) { HasThis = true };
            var mCwtAdd = new MethodReference("Add", tVoid, tCwtSeStr) { HasThis = true };
            mCwtAdd.Parameters.Add(new ParameterDefinition(tCwtOpen.GenericParameters[0]));
            mCwtAdd.Parameters.Add(new ParameterDefinition(tCwtOpen.GenericParameters[1]));
            var mCwtRemove = new MethodReference("Remove", tBool, tCwtSeStr) { HasThis = true };
            mCwtRemove.Parameters.Add(new ParameterDefinition(tCwtOpen.GenericParameters[0]));
            var mCwtTryGet = new MethodReference("TryGetValue", tBool, tCwtSeStr) { HasThis = true };
            mCwtTryGet.Parameters.Add(new ParameterDefinition(tCwtOpen.GenericParameters[0]));
            mCwtTryGet.Parameters.Add(new ParameterDefinition(new ByReferenceType(tCwtOpen.GenericParameters[1])));

            var mListCtor = new MethodReference(".ctor", tVoid, tListSe) { HasThis = true };
            var mListAdd = new MethodReference("Add", tVoid, tListSe) { HasThis = true };
            mListAdd.Parameters.Add(new ParameterDefinition(tListOpen.GenericParameters[0]));
            var mListRemove = new MethodReference("Remove", tBool, tListSe) { HasThis = true };
            mListRemove.Parameters.Add(new ParameterDefinition(tListOpen.GenericParameters[0]));
            var mListRemoveAt = new MethodReference("RemoveAt", tVoid, tListSe) { HasThis = true };
            mListRemoveAt.Parameters.Add(new ParameterDefinition(tInt32));
            var mListIndexOf = new MethodReference("IndexOf", tInt32, tListSe) { HasThis = true };
            mListIndexOf.Parameters.Add(new ParameterDefinition(tListOpen.GenericParameters[0]));
            var mListGetCount = new MethodReference("get_Count", tInt32, tListSe) { HasThis = true };
            var mListGetItem = new MethodReference("get_Item", tListOpen.GenericParameters[0], tListSe) { HasThis = true };
            mListGetItem.Parameters.Add(new ParameterDefinition(tInt32));

            var mListSeiCount = new MethodReference("get_Count", tInt32, tListSei) { HasThis = true };
            var mListSeiItem = new MethodReference("get_Item", tListOpen.GenericParameters[0], tListSei) { HasThis = true };
            mListSeiItem.Parameters.Add(new ParameterDefinition(tInt32));

            var mListWrCtor = new MethodReference(".ctor", tVoid, tListWr) { HasThis = true };
            var mListWrAdd = new MethodReference("Add", tVoid, tListWr) { HasThis = true };
            mListWrAdd.Parameters.Add(new ParameterDefinition(tListOpen.GenericParameters[0]));
            var mListWrRemoveAt = new MethodReference("RemoveAt", tVoid, tListWr) { HasThis = true };
            mListWrRemoveAt.Parameters.Add(new ParameterDefinition(tInt32));
            var mListWrCount = new MethodReference("get_Count", tInt32, tListWr) { HasThis = true };
            var mListWrItem = new MethodReference("get_Item", tListOpen.GenericParameters[0], tListWr) { HasThis = true };
            mListWrItem.Parameters.Add(new ParameterDefinition(tInt32));

            var mIntPtrNeq = new MethodReference("op_Inequality", tBool, tIntPtr) { HasThis = false };
            mIntPtrNeq.Parameters.Add(new ParameterDefinition(tIntPtr));
            mIntPtrNeq.Parameters.Add(new ParameterDefinition(tIntPtr));
            var fIntPtrZero = new FieldReference("Zero", tIntPtr, tIntPtr);

            var mMarshalCopy = new MethodReference("Copy", tVoid, tMarshal) { HasThis = false };
            mMarshalCopy.Parameters.Add(new ParameterDefinition(tIntPtr));
            mMarshalCopy.Parameters.Add(new ParameterDefinition(tByteArr));
            mMarshalCopy.Parameters.Add(new ParameterDefinition(tInt32));
            mMarshalCopy.Parameters.Add(new ParameterDefinition(tInt32));

            var modRefInternal = mod.ModuleReferences.FirstOrDefault(r => r.Name == "__Internal");
            if (modRefInternal == null)
            {
                modRefInternal = new ModuleReference("__Internal");
                mod.ModuleReferences.Add(modRefInternal);
            }

            // Append GardenOggDecoder at the VERY END of mod.Types (0 token shifts on all 561 existing MonoGame types!)
            var decType = new TypeDefinition(
                "Microsoft.Xna.Framework.Audio",
                "GardenOggDecoder",
                TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                tObject);

            var fLock = new FieldDefinition("_lock", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly, tObject);
            var fLazyPaths = new FieldDefinition("_lazyPaths", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly, tCwtSeStr);
            var fLoadedLru = new FieldDefinition("_loadedLru", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly, tListSe);
            var fActiveInsts = new FieldDefinition("_activeInstances", FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.InitOnly, tListWr);
            decType.Fields.Add(fLock);
            decType.Fields.Add(fLazyPaths);
            decType.Fields.Add(fLoadedLru);
            decType.Fields.Add(fActiveInsts);

            var cctor = new MethodDefinition(
                ".cctor",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                tVoid);
            {
                var cil = cctor.Body.GetILProcessor();
                cil.Emit(OpCodes.Newobj, mObjCtor);
                cil.Emit(OpCodes.Stsfld, fLock);
                cil.Emit(OpCodes.Newobj, mCwtCtor);
                cil.Emit(OpCodes.Stsfld, fLazyPaths);
                cil.Emit(OpCodes.Newobj, mListCtor);
                cil.Emit(OpCodes.Stsfld, fLoadedLru);
                cil.Emit(OpCodes.Newobj, mListWrCtor);
                cil.Emit(OpCodes.Stsfld, fActiveInsts);
                cil.Emit(OpCodes.Ret);
            }
            decType.Methods.Add(cctor);

            var pDecode = new MethodDefinition(
                "NativeDecodeOgg",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.PInvokeImpl | MethodAttributes.HideBySig,
                tIntPtr)
            {
                ImplAttributes = MethodImplAttributes.PreserveSig,
                PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl | PInvokeAttributes.CharSetAnsi, "sdv_decode_ogg_file", modRefInternal),
            };
            pDecode.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, tString));
            pDecode.Parameters.Add(new ParameterDefinition("outRate", ParameterAttributes.Out, tByRefInt));
            pDecode.Parameters.Add(new ParameterDefinition("outChannels", ParameterAttributes.Out, tByRefInt));
            pDecode.Parameters.Add(new ParameterDefinition("outByteLen", ParameterAttributes.Out, tByRefInt));
            decType.Methods.Add(pDecode);

            var pDecodeMem = new MethodDefinition(
                "NativeDecodeOggMem",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.PInvokeImpl | MethodAttributes.HideBySig,
                tIntPtr)
            {
                ImplAttributes = MethodImplAttributes.PreserveSig,
                PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl, "sdv_decode_ogg_memory", modRefInternal),
            };
            pDecodeMem.Parameters.Add(new ParameterDefinition("data", ParameterAttributes.None, tByteArr));
            pDecodeMem.Parameters.Add(new ParameterDefinition("dataLen", ParameterAttributes.None, tInt32));
            pDecodeMem.Parameters.Add(new ParameterDefinition("outRate", ParameterAttributes.Out, tByRefInt));
            pDecodeMem.Parameters.Add(new ParameterDefinition("outChannels", ParameterAttributes.Out, tByRefInt));
            pDecodeMem.Parameters.Add(new ParameterDefinition("outByteLen", ParameterAttributes.Out, tByRefInt));
            decType.Methods.Add(pDecodeMem);

            var pFree = new MethodDefinition(
                "NativeFreeOgg",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.PInvokeImpl | MethodAttributes.HideBySig,
                tVoid)
            {
                ImplAttributes = MethodImplAttributes.PreserveSig,
                PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl, "sdv_free_ogg_pcm", modRefInternal),
            };
            pFree.Parameters.Add(new ParameterDefinition("ptr", ParameterAttributes.None, tIntPtr));
            decType.Methods.Add(pFree);

            var pProbeDur = new MethodDefinition(
                "NativeProbeOggDuration",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.PInvokeImpl | MethodAttributes.HideBySig,
                mod.TypeSystem.Double)
            {
                ImplAttributes = MethodImplAttributes.PreserveSig,
                PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl | PInvokeAttributes.CharSetAnsi, "sdv_probe_ogg_duration_sec", modRefInternal),
            };
            pProbeDur.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, tString));
            decType.Methods.Add(pProbeDur);

            MethodDefinition BuildPcmDecodeMethod(string name, TypeReference firstArgType, MethodReference nativeFn, bool passArrayLen)
            {
                var m = new MethodDefinition(
                    name,
                    MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                    tByteArr);
                m.Parameters.Add(new ParameterDefinition("src", ParameterAttributes.None, firstArgType));
                m.Parameters.Add(new ParameterDefinition("sampleRate", ParameterAttributes.Out, tByRefInt));
                m.Parameters.Add(new ParameterDefinition("channels", ParameterAttributes.Out, tByRefInt));

                var vPtr = new VariableDefinition(tIntPtr);
                var vSr = new VariableDefinition(tInt32);
                var vCh = new VariableDefinition(tInt32);
                var vLen = new VariableDefinition(tInt32);
                var vBuf = new VariableDefinition(tByteArr);
                foreach (var v in new[] { vPtr, vSr, vCh, vLen, vBuf })
                    m.Body.Variables.Add(v);
                m.Body.InitLocals = true;

                var il = m.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4, 22050);
                il.Emit(OpCodes.Stind_I4);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stind_I4);
                il.Emit(OpCodes.Ldc_I4_4);
                il.Emit(OpCodes.Newarr, mod.TypeSystem.Byte);
                il.Emit(OpCodes.Stloc, vBuf);

                var endRet = il.Create(OpCodes.Ldloc, vBuf);
                var catchStart = il.Create(OpCodes.Pop);
                var lblLeaveEnd = il.Create(OpCodes.Leave, endRet);

                var tryStart = il.Create(OpCodes.Ldarg_0);
                il.Append(tryStart);
                il.Emit(OpCodes.Brfalse, lblLeaveEnd);
                if (passArrayLen)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldlen);
                    il.Emit(OpCodes.Conv_I4);
                    il.Emit(OpCodes.Ldc_I4_4);
                    il.Emit(OpCodes.Blt, lblLeaveEnd);
                }

                il.Emit(OpCodes.Ldarg_0);
                if (passArrayLen)
                {
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldlen);
                    il.Emit(OpCodes.Conv_I4);
                }
                il.Emit(OpCodes.Ldloca, vSr);
                il.Emit(OpCodes.Ldloca, vCh);
                il.Emit(OpCodes.Ldloca, vLen);
                il.Emit(OpCodes.Call, nativeFn);
                il.Emit(OpCodes.Stloc, vPtr);

                var lblFinStart = il.Create(OpCodes.Ldloc, vPtr);
                var lblAfterFin = il.Create(OpCodes.Leave, endRet);
                var lblInnerLeave = il.Create(OpCodes.Leave, lblAfterFin);

                var innerTryStart = il.Create(OpCodes.Ldloc, vPtr);
                il.Append(innerTryStart);
                il.Emit(OpCodes.Ldsfld, fIntPtrZero);
                il.Emit(OpCodes.Call, mIntPtrNeq);
                il.Emit(OpCodes.Brfalse, lblInnerLeave);
                il.Emit(OpCodes.Ldloc, vLen);
                il.Emit(OpCodes.Ldc_I4_4);
                il.Emit(OpCodes.Blt, lblInnerLeave);
                il.Emit(OpCodes.Ldloc, vSr);
                il.Emit(OpCodes.Ldc_I4, 8000);
                il.Emit(OpCodes.Blt, lblInnerLeave);
                il.Emit(OpCodes.Ldloc, vCh);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Blt, lblInnerLeave);
                il.Emit(OpCodes.Ldloc, vCh);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Bgt, lblInnerLeave);

                il.Emit(OpCodes.Ldloc, vLen);
                il.Emit(OpCodes.Newarr, mod.TypeSystem.Byte);
                il.Emit(OpCodes.Stloc, vBuf);
                il.Emit(OpCodes.Ldloc, vPtr);
                il.Emit(OpCodes.Ldloc, vBuf);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldloc, vLen);
                il.Emit(OpCodes.Call, mMarshalCopy);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldloc, vSr);
                il.Emit(OpCodes.Stind_I4);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloc, vCh);
                il.Emit(OpCodes.Stind_I4);
                il.Append(lblInnerLeave);

                il.Append(lblFinStart);
                il.Emit(OpCodes.Ldsfld, fIntPtrZero);
                il.Emit(OpCodes.Call, mIntPtrNeq);
                var lblEndFin = il.Create(OpCodes.Endfinally);
                il.Emit(OpCodes.Brfalse, lblEndFin);
                il.Emit(OpCodes.Ldloc, vPtr);
                il.Emit(OpCodes.Call, pFree);
                il.Append(lblEndFin);

                il.Append(lblAfterFin);
                il.Append(lblLeaveEnd);
                il.Append(catchStart);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(endRet);
                il.Emit(OpCodes.Ret);

                m.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                {
                    TryStart = innerTryStart,
                    TryEnd = lblFinStart,
                    HandlerStart = lblFinStart,
                    HandlerEnd = lblAfterFin,
                });
                m.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = endRet,
                });
                return m;
            }

            var mDecode = BuildPcmDecodeMethod("Decode", tString, pDecode, passArrayLen: false);
            var mDecodeMem = BuildPcmDecodeMethod("DecodeMemory", tByteArr, pDecodeMem, passArrayLen: true);
            decType.Methods.Add(mDecode);
            decType.Methods.Add(mDecodeMem);

            var mSafeDispose = new MethodDefinition(
                "SafeDisposeBuffer",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                tVoid);
            mSafeDispose.Parameters.Add(new ParameterDefinition("buf", ParameterAttributes.None, tOalBuf));
            {
                var il = mSafeDispose.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ret);
                var catchStart = il.Create(OpCodes.Pop);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, endRet);
                var tryStart = il.Create(OpCodes.Ldarg_0);
                il.Append(tryStart);
                il.Emit(OpCodes.Callvirt, mOalDispose);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(catchStart);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(endRet);
                mSafeDispose.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = tryStart,
                    TryEnd = catchStart,
                    HandlerStart = catchStart,
                    HandlerEnd = endRet,
                });
            }
            decType.Methods.Add(mSafeDispose);

            var mIsEffectActive = new MethodDefinition(
                "IsEffectActive",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                tBool);
            mIsEffectActive.Parameters.Add(new ParameterDefinition("se", ParameterAttributes.None, tSe));
            {
                var vAct = new VariableDefinition(tBool);
                var vList = new VariableDefinition(tListSei);
                var vK = new VariableDefinition(tInt32);
                var vInst = new VariableDefinition(tSei);
                var vWr = new VariableDefinition(tWeakRef);
                foreach (var v in new[] { vAct, vList, vK, vInst, vWr })
                    mIsEffectActive.Body.Variables.Add(v);
                mIsEffectActive.Body.InitLocals = true;

                var il = mIsEffectActive.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ldloc, vAct);
                var outerCatch = il.Create(OpCodes.Pop);
                var afterLock = il.Create(OpCodes.Ldloc, vAct);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, endRet);

                var outerTry = il.Create(OpCodes.Ldsfld, fPoolLocker);
                il.Append(outerTry);
                il.Emit(OpCodes.Call, mMonEnter);

                var lockTry = il.Create(OpCodes.Ldsfld, fPoolPlaying);
                il.Append(lockTry);
                il.Emit(OpCodes.Stloc, vList);
                il.Emit(OpCodes.Ldloc, vList);
                var leaveLock = il.Create(OpCodes.Leave, afterLock);
                il.Emit(OpCodes.Brfalse, leaveLock);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vK);

                var lblCond = il.Create(OpCodes.Ldloc, vK);
                var lblBody = il.Create(OpCodes.Ldloc, vList);
                var lblInc = il.Create(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Br, lblCond);

                il.Append(lblBody);
                il.Emit(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Callvirt, mListSeiItem);
                il.Emit(OpCodes.Stloc, vInst);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Brfalse, lblInc);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Ldfld, fSeiEffect);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Bne_Un, lblInc);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Callvirt, mSeiGetIsDisposed);
                il.Emit(OpCodes.Brtrue, lblInc);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Callvirt, mSeiGetState);
                il.Emit(OpCodes.Ldc_I4_2); // SoundState.Stopped == 2
                il.Emit(OpCodes.Beq, lblInc);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stloc, vAct);
                il.Emit(OpCodes.Leave, afterLock);

                il.Append(lblInc);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vK);

                il.Append(lblCond);
                il.Emit(OpCodes.Ldloc, vList);
                il.Emit(OpCodes.Callvirt, mListSeiCount);
                il.Emit(OpCodes.Blt, lblBody);
                il.Append(leaveLock);

                var finStart = il.Create(OpCodes.Ldsfld, fPoolLocker);
                il.Append(finStart);
                il.Emit(OpCodes.Call, mMonExit);
                il.Emit(OpCodes.Endfinally);

                // Also scan tracked unpooled SoundEffectInstances (created via SoundEffect.CreateInstance())!
                // Caller already holds _lock; prune dead/disposed/stopped entries in reverse order.
                var lblLeaveOuter = il.Create(OpCodes.Leave, endRet);
                il.Append(afterLock);
                il.Emit(OpCodes.Brtrue, lblLeaveOuter);

                il.Emit(OpCodes.Ldsfld, fActiveInsts);
                il.Emit(OpCodes.Callvirt, mListWrCount);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Stloc, vK);

                var lblUnpCond = il.Create(OpCodes.Ldloc, vK);
                var lblUnpBody = il.Create(OpCodes.Ldsfld, fActiveInsts);
                var lblUnpDec = il.Create(OpCodes.Ldloc, vK);
                var lblUnpPrune = il.Create(OpCodes.Ldsfld, fActiveInsts);
                il.Emit(OpCodes.Br, lblUnpCond);

                il.Append(lblUnpBody);
                il.Emit(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Callvirt, mListWrItem);
                il.Emit(OpCodes.Stloc, vWr);
                il.Emit(OpCodes.Ldloc, vWr);
                il.Emit(OpCodes.Brfalse, lblUnpPrune);
                il.Emit(OpCodes.Ldloc, vWr);
                il.Emit(OpCodes.Callvirt, mWrGetTarget);
                il.Emit(OpCodes.Isinst, tSei);
                il.Emit(OpCodes.Stloc, vInst);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Brfalse, lblUnpPrune);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Callvirt, mSeiGetIsDisposed);
                il.Emit(OpCodes.Brtrue, lblUnpPrune);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Callvirt, mSeiGetState);
                il.Emit(OpCodes.Ldc_I4_2); // SoundState.Stopped == 2
                il.Emit(OpCodes.Beq, lblUnpPrune);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Ldfld, fSeiEffect);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Bne_Un, lblUnpDec);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stloc, vAct);
                il.Emit(OpCodes.Leave, endRet);

                il.Append(lblUnpPrune);
                il.Emit(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Callvirt, mListWrRemoveAt);

                il.Append(lblUnpDec);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Stloc, vK);

                il.Append(lblUnpCond);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Bge, lblUnpBody);
                il.Append(lblLeaveOuter);

                il.Append(outerCatch);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(endRet);
                il.Emit(OpCodes.Ret);

                mIsEffectActive.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                {
                    TryStart = lockTry,
                    TryEnd = finStart,
                    HandlerStart = finStart,
                    HandlerEnd = afterLock,
                });
                mIsEffectActive.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = outerTry,
                    TryEnd = outerCatch,
                    HandlerStart = outerCatch,
                    HandlerEnd = endRet,
                });
            }
            decType.Methods.Add(mIsEffectActive);

            // Helper: StopTrackedInstances(SoundEffect se) — called under _lock before emergency buffer eviction
            // so unpooled OpenAL sources bound to `se` are cleanly stopped & unbound before AL buffer disposal.
            var mStopTracked = new MethodDefinition(
                "StopTrackedInstances",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig,
                tVoid);
            mStopTracked.Parameters.Add(new ParameterDefinition("se", ParameterAttributes.None, tSe));
            {
                var vK = new VariableDefinition(tInt32);
                var vWr = new VariableDefinition(tWeakRef);
                var vInst = new VariableDefinition(tSei);
                foreach (var v in new[] { vK, vWr, vInst })
                    mStopTracked.Body.Variables.Add(v);
                mStopTracked.Body.InitLocals = true;

                var il = mStopTracked.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ret);
                var outerCatch = il.Create(OpCodes.Pop);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, endRet);

                var outerTry = il.Create(OpCodes.Ldsfld, fActiveInsts);
                il.Append(outerTry);
                il.Emit(OpCodes.Callvirt, mListWrCount);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Stloc, vK);

                var lblCond = il.Create(OpCodes.Ldloc, vK);
                var lblBody = il.Create(OpCodes.Ldsfld, fActiveInsts);
                var lblDec = il.Create(OpCodes.Ldloc, vK);
                var lblPrune = il.Create(OpCodes.Ldsfld, fActiveInsts);
                il.Emit(OpCodes.Br, lblCond);

                il.Append(lblBody);
                il.Emit(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Callvirt, mListWrItem);
                il.Emit(OpCodes.Stloc, vWr);
                il.Emit(OpCodes.Ldloc, vWr);
                il.Emit(OpCodes.Brfalse, lblPrune);
                il.Emit(OpCodes.Ldloc, vWr);
                il.Emit(OpCodes.Callvirt, mWrGetTarget);
                il.Emit(OpCodes.Isinst, tSei);
                il.Emit(OpCodes.Stloc, vInst);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Brfalse, lblPrune);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Callvirt, mSeiGetIsDisposed);
                il.Emit(OpCodes.Brtrue, lblPrune);
                il.Emit(OpCodes.Ldloc, vInst);
                il.Emit(OpCodes.Ldfld, fSeiEffect);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Bne_Un, lblDec);

                var stopTry = il.Create(OpCodes.Ldloc, vInst);
                var stopCatch = il.Create(OpCodes.Pop);
                il.Append(stopTry);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Callvirt, mSeiStop1);
                il.Emit(OpCodes.Leave, lblPrune);
                il.Append(stopCatch);
                il.Emit(OpCodes.Leave, lblPrune);

                il.Append(lblPrune);
                il.Emit(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Callvirt, mListWrRemoveAt);

                il.Append(lblDec);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Stloc, vK);

                il.Append(lblCond);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Bge, lblBody);
                il.Emit(OpCodes.Leave, endRet);

                il.Append(outerCatch);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(endRet);

                mStopTracked.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = stopTry,
                    TryEnd = stopCatch,
                    HandlerStart = stopCatch,
                    HandlerEnd = lblPrune,
                });
                mStopTracked.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = outerTry,
                    TryEnd = outerCatch,
                    HandlerStart = outerCatch,
                    HandlerEnd = endRet,
                });
            }
            decType.Methods.Add(mStopTracked);

            var mRegLazy = new MethodDefinition(
                "RegisterLazy",
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                tVoid);
            mRegLazy.Parameters.Add(new ParameterDefinition("se", ParameterAttributes.None, tSe));
            mRegLazy.Parameters.Add(new ParameterDefinition("path", ParameterAttributes.None, tString));
            {
                var vDur = new VariableDefinition(mod.TypeSystem.Double);
                mRegLazy.Body.Variables.Add(vDur);
                mRegLazy.Body.InitLocals = true;

                var il = mRegLazy.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ret);
                var afterLock = il.Create(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, endRet);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Brfalse, endRet);

                il.Emit(OpCodes.Ldsfld, fLock);
                il.Emit(OpCodes.Call, mMonEnter);
                var tryStart = il.Create(OpCodes.Ldsfld, fLazyPaths);
                il.Append(tryStart);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mCwtRemove);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldsfld, fLazyPaths);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Callvirt, mCwtAdd);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mListRemove);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Leave, afterLock);

                var finStart = il.Create(OpCodes.Ldsfld, fLock);
                il.Append(finStart);
                il.Emit(OpCodes.Call, mMonExit);
                il.Emit(OpCodes.Endfinally);

                // Probe Ogg stream duration from header (~50us, 0 PCM RAM) outside _lock
                var probeCatch = il.Create(OpCodes.Pop);
                il.Append(afterLock);
                il.Emit(OpCodes.Call, pProbeDur);
                il.Emit(OpCodes.Stloc, vDur);
                il.Emit(OpCodes.Ldloc, vDur);
                il.Emit(OpCodes.Ldc_R8, 0.0);
                var skipSetDur = il.Create(OpCodes.Leave, endRet);
                il.Emit(OpCodes.Ble_Un, skipSetDur);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, vDur);
                il.Emit(OpCodes.Call, mTimeSpanFromSec);
                il.Emit(OpCodes.Stfld, fSeDuration);
                il.Append(skipSetDur);

                il.Append(probeCatch);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(endRet);

                mRegLazy.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                {
                    TryStart = tryStart,
                    TryEnd = finStart,
                    HandlerStart = finStart,
                    HandlerEnd = afterLock,
                });
                mRegLazy.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = afterLock,
                    TryEnd = probeCatch,
                    HandlerStart = probeCatch,
                    HandlerEnd = endRet,
                });
            }
            decType.Methods.Add(mRegLazy);

            var mUnreg = new MethodDefinition(
                "Unregister",
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                tVoid);
            mUnreg.Parameters.Add(new ParameterDefinition("se", ParameterAttributes.None, tSe));
            {
                var il = mUnreg.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ret);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Isinst, tOgg);
                il.Emit(OpCodes.Brfalse, endRet);

                il.Emit(OpCodes.Ldsfld, fLock);
                il.Emit(OpCodes.Call, mMonEnter);
                var tryStart = il.Create(OpCodes.Ldsfld, fLazyPaths);
                il.Append(tryStart);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mCwtRemove);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mListRemove);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Leave, endRet);

                var finStart = il.Create(OpCodes.Ldsfld, fLock);
                il.Append(finStart);
                il.Emit(OpCodes.Call, mMonExit);
                il.Emit(OpCodes.Endfinally);
                il.Append(endRet);

                mUnreg.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                {
                    TryStart = tryStart,
                    TryEnd = finStart,
                    HandlerStart = finStart,
                    HandlerEnd = endRet,
                });
            }
            decType.Methods.Add(mUnreg);

            var mEnsureLoaded = new MethodDefinition(
                "EnsureLoaded",
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                tVoid);
            mEnsureLoaded.Parameters.Add(new ParameterDefinition("se", ParameterAttributes.None, tSe));
            {
                var vIdx = new VariableDefinition(tInt32);
                var vPath = new VariableDefinition(tString);
                var vSr = new VariableDefinition(tInt32);
                var vCh = new VariableDefinition(tInt32);
                var vPcm = new VariableDefinition(tByteArr);
                var vNewBuf = new VariableDefinition(tOalBuf);
                var vOldBuf = new VariableDefinition(tOalBuf);
                var vEv = new VariableDefinition(tSe);
                var vTiny = new VariableDefinition(tOalBuf);
                var vScan = new VariableDefinition(tInt32);
                var vCand = new VariableDefinition(tSe);
                foreach (var v in new[] { vIdx, vPath, vSr, vCh, vPcm, vNewBuf, vOldBuf, vEv, vTiny, vScan, vCand })
                    mEnsureLoaded.Body.Variables.Add(v);
                mEnsureLoaded.Body.InitLocals = true;

                var il = mEnsureLoaded.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ret);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Isinst, tOgg);
                il.Emit(OpCodes.Brfalse, endRet);

                var outerCatch = il.Create(OpCodes.Pop);
                var lblAfterLock = il.Create(OpCodes.Leave, endRet);
                var lblLeaveLock = il.Create(OpCodes.Leave, lblAfterLock);

                var outerTryStart = il.Create(OpCodes.Ldsfld, fLock);
                il.Append(outerTryStart);
                il.Emit(OpCodes.Call, mMonEnter);

                var lockTryStart = il.Create(OpCodes.Ldsfld, fLoadedLru);
                il.Append(lockTryStart);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mListIndexOf);
                il.Emit(OpCodes.Stloc, vIdx);

                var lblNotLoaded = il.Create(OpCodes.Ldsfld, fLazyPaths);
                il.Emit(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Blt, lblNotLoaded);
                il.Emit(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Callvirt, mListGetCount);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Beq, lblLeaveLock);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Callvirt, mListRemoveAt);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mListAdd);
                il.Emit(OpCodes.Leave, lblAfterLock);

                il.Append(lblNotLoaded);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloca, vPath);
                il.Emit(OpCodes.Callvirt, mCwtTryGet);
                il.Emit(OpCodes.Brfalse, lblLeaveLock);
                il.Emit(OpCodes.Ldloc, vPath);
                il.Emit(OpCodes.Brfalse, lblLeaveLock);

                il.Emit(OpCodes.Ldloc, vPath);
                il.Emit(OpCodes.Ldloca, vSr);
                il.Emit(OpCodes.Ldloca, vCh);
                il.Emit(OpCodes.Call, mDecode);
                il.Emit(OpCodes.Stloc, vPcm);

                il.Emit(OpCodes.Newobj, mOalCtor);
                il.Emit(OpCodes.Stloc, vNewBuf);
                il.Emit(OpCodes.Ldloc, vNewBuf);
                il.Emit(OpCodes.Ldloc, vPcm);
                var lblFmtStereo = il.Create(OpCodes.Ldc_I4, 4355);
                var lblAfterFmt = il.Create(OpCodes.Ldloc, vPcm);
                il.Emit(OpCodes.Ldloc, vCh);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Beq, lblFmtStereo);
                il.Emit(OpCodes.Ldc_I4, 4353);
                il.Emit(OpCodes.Br, lblAfterFmt);
                il.Append(lblFmtStereo);
                il.Append(lblAfterFmt);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldloc, vSr);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Callvirt, mOalBind);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fSeSoundBuffer);
                il.Emit(OpCodes.Stloc, vOldBuf);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, vNewBuf);
                il.Emit(OpCodes.Stfld, fSeSoundBuffer);
                il.Emit(OpCodes.Ldloc, vOldBuf);
                il.Emit(OpCodes.Call, mSafeDispose);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, vPcm);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_R8);
                il.Emit(OpCodes.Ldloc, vSr);
                il.Emit(OpCodes.Ldloc, vCh);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Conv_R8);
                il.Emit(OpCodes.Div);
                il.Emit(OpCodes.Call, mTimeSpanFromSec);
                il.Emit(OpCodes.Stfld, fSeDuration);

                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Callvirt, mListAdd);

                // H13 fix: Evict oldest INACTIVE SoundEffect first so playing/paused BGM is NEVER cut off mid-song!
                // If all loaded OGGs are actively playing, allow up to 12 before emergency eviction (Jetsam cap).
                var lblEvictCond = il.Create(OpCodes.Ldsfld, fLoadedLru);
                var lblEvictBody = il.Create(OpCodes.Ldc_I4_M1);
                il.Emit(OpCodes.Br, lblEvictCond);

                il.Append(lblEvictBody);
                il.Emit(OpCodes.Stloc, vIdx);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vScan);
                var lblScanCond = il.Create(OpCodes.Ldloc, vScan);
                var lblScanBody = il.Create(OpCodes.Ldsfld, fLoadedLru);
                var lblScanInc = il.Create(OpCodes.Ldloc, vScan);
                var lblAfterScan = il.Create(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Br, lblScanCond);

                il.Append(lblScanBody);
                il.Emit(OpCodes.Ldloc, vScan);
                il.Emit(OpCodes.Callvirt, mListGetItem);
                il.Emit(OpCodes.Stloc, vCand);
                il.Emit(OpCodes.Ldloc, vCand);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Beq, lblScanInc);
                var lblPickCand = il.Create(OpCodes.Ldloc, vScan);
                il.Emit(OpCodes.Ldloc, vCand);
                il.Emit(OpCodes.Brfalse, lblPickCand);
                il.Emit(OpCodes.Ldloc, vCand);
                il.Emit(OpCodes.Call, mIsEffectActive);
                il.Emit(OpCodes.Brtrue, lblScanInc);
                il.Append(lblPickCand);
                il.Emit(OpCodes.Stloc, vIdx);
                il.Emit(OpCodes.Br, lblAfterScan);

                il.Append(lblScanInc);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vScan);

                il.Append(lblScanCond);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Callvirt, mListGetCount);
                il.Emit(OpCodes.Blt, lblScanBody);

                // If no inactive candidate found: stop eviction when Count <= 12, else pick oldest != se
                il.Append(lblAfterScan);
                var lblDoEvict = il.Create(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Bge, lblDoEvict);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Callvirt, mListGetCount);
                il.Emit(OpCodes.Ldc_I4, 12);
                il.Emit(OpCodes.Ble, lblLeaveLock);

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, vScan);
                var lblEmCond = il.Create(OpCodes.Ldloc, vScan);
                var lblEmBody = il.Create(OpCodes.Ldsfld, fLoadedLru);
                var lblEmInc = il.Create(OpCodes.Ldloc, vScan);
                var lblAfterEm = il.Create(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Br, lblEmCond);

                il.Append(lblEmBody);
                il.Emit(OpCodes.Ldloc, vScan);
                il.Emit(OpCodes.Callvirt, mListGetItem);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Beq, lblEmInc);
                il.Emit(OpCodes.Ldloc, vScan);
                il.Emit(OpCodes.Stloc, vIdx);
                il.Emit(OpCodes.Br, lblAfterEm);

                il.Append(lblEmInc);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, vScan);

                il.Append(lblEmCond);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Callvirt, mListGetCount);
                il.Emit(OpCodes.Blt, lblEmBody);

                il.Append(lblAfterEm);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Blt, lblLeaveLock);

                il.Append(lblDoEvict);
                il.Emit(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Callvirt, mListGetItem);
                il.Emit(OpCodes.Stloc, vEv);
                il.Emit(OpCodes.Ldsfld, fLoadedLru);
                il.Emit(OpCodes.Ldloc, vIdx);
                il.Emit(OpCodes.Callvirt, mListRemoveAt);
                il.Emit(OpCodes.Ldloc, vEv);
                il.Emit(OpCodes.Brfalse, lblEvictCond);
                il.Emit(OpCodes.Ldloc, vEv);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Beq, lblEvictCond);

                // v3.0.8/v3.0.11: Stop BOTH pooled AND tracked unpooled OpenAL instances bound to vEv before deleting its native AL buffer!
                il.Emit(OpCodes.Ldloc, vEv);
                il.Emit(OpCodes.Call, mPoolStop);
                il.Emit(OpCodes.Ldloc, vEv);
                il.Emit(OpCodes.Call, mStopTracked);

                il.Emit(OpCodes.Ldloc, vEv);
                il.Emit(OpCodes.Ldfld, fSeSoundBuffer);
                il.Emit(OpCodes.Stloc, vOldBuf);
                il.Emit(OpCodes.Newobj, mOalCtor);
                il.Emit(OpCodes.Stloc, vTiny);
                il.Emit(OpCodes.Ldloc, vTiny);
                il.Emit(OpCodes.Ldc_I4_4);
                il.Emit(OpCodes.Newarr, mod.TypeSystem.Byte);
                il.Emit(OpCodes.Ldc_I4, 4353);
                il.Emit(OpCodes.Ldc_I4_4);
                il.Emit(OpCodes.Ldc_I4, 22050);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Callvirt, mOalBind);
                il.Emit(OpCodes.Ldloc, vEv);
                il.Emit(OpCodes.Ldloc, vTiny);
                il.Emit(OpCodes.Stfld, fSeSoundBuffer);
                il.Emit(OpCodes.Ldloc, vOldBuf);
                il.Emit(OpCodes.Call, mSafeDispose);

                il.Append(lblEvictCond);
                il.Emit(OpCodes.Callvirt, mListGetCount);
                il.Emit(OpCodes.Ldc_I4_6);
                il.Emit(OpCodes.Bgt, lblEvictBody);
                il.Append(lblLeaveLock);

                var lockFinStart = il.Create(OpCodes.Ldsfld, fLock);
                il.Append(lockFinStart);
                il.Emit(OpCodes.Call, mMonExit);
                il.Emit(OpCodes.Endfinally);

                il.Append(lblAfterLock);
                il.Append(outerCatch);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(endRet);

                mEnsureLoaded.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                {
                    TryStart = lockTryStart,
                    TryEnd = lockFinStart,
                    HandlerStart = lockFinStart,
                    HandlerEnd = lblAfterLock,
                });
                mEnsureLoaded.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = outerTryStart,
                    TryEnd = outerCatch,
                    HandlerStart = outerCatch,
                    HandlerEnd = endRet,
                });
            }
            decType.Methods.Add(mEnsureLoaded);

            // TrackAndEnsureLoaded(SoundEffectInstance inst): ensures lazy OGG PCM is decoded & registers
            // weak reference to `inst` so unpooled CreateInstance() OGG playback is protected from LRU eviction!
            var mTrackAndEnsure = new MethodDefinition(
                "TrackAndEnsureLoaded",
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                tVoid);
            mTrackAndEnsure.Parameters.Add(new ParameterDefinition("inst", ParameterAttributes.None, tSei));
            {
                var vSe = new VariableDefinition(tSe);
                var vFound = new VariableDefinition(tBool);
                var vK = new VariableDefinition(tInt32);
                var vWr = new VariableDefinition(tWeakRef);
                var vCur = new VariableDefinition(tSei);
                foreach (var v in new[] { vSe, vFound, vK, vWr, vCur })
                    mTrackAndEnsure.Body.Variables.Add(v);
                mTrackAndEnsure.Body.InitLocals = true;

                var il = mTrackAndEnsure.Body.GetILProcessor();
                var endRet = il.Create(OpCodes.Ret);

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brfalse, endRet);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, fSeiEffect);
                il.Emit(OpCodes.Stloc, vSe);
                il.Emit(OpCodes.Ldloc, vSe);
                il.Emit(OpCodes.Isinst, tOgg);
                il.Emit(OpCodes.Brfalse, endRet);

                il.Emit(OpCodes.Ldloc, vSe);
                il.Emit(OpCodes.Call, mEnsureLoaded);

                var outerCatch = il.Create(OpCodes.Pop);
                var afterLock = il.Create(OpCodes.Leave, endRet);
                var outerTry = il.Create(OpCodes.Ldsfld, fLock);
                il.Append(outerTry);
                il.Emit(OpCodes.Call, mMonEnter);

                var lockTry = il.Create(OpCodes.Ldc_I4_0);
                il.Append(lockTry);
                il.Emit(OpCodes.Stloc, vFound);
                il.Emit(OpCodes.Ldsfld, fActiveInsts);
                il.Emit(OpCodes.Callvirt, mListWrCount);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Stloc, vK);

                var lblCond = il.Create(OpCodes.Ldloc, vK);
                var lblBody = il.Create(OpCodes.Ldsfld, fActiveInsts);
                var lblDec = il.Create(OpCodes.Ldloc, vK);
                var lblPrune = il.Create(OpCodes.Ldsfld, fActiveInsts);
                il.Emit(OpCodes.Br, lblCond);

                il.Append(lblBody);
                il.Emit(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Callvirt, mListWrItem);
                il.Emit(OpCodes.Stloc, vWr);
                il.Emit(OpCodes.Ldloc, vWr);
                il.Emit(OpCodes.Brfalse, lblPrune);
                il.Emit(OpCodes.Ldloc, vWr);
                il.Emit(OpCodes.Callvirt, mWrGetTarget);
                il.Emit(OpCodes.Isinst, tSei);
                il.Emit(OpCodes.Stloc, vCur);
                il.Emit(OpCodes.Ldloc, vCur);
                il.Emit(OpCodes.Brfalse, lblPrune);
                // Keep `inst` itself even when its State is still Stopped right before PlatformPlay!
                var lblCheckOther = il.Create(OpCodes.Ldloc, vCur);
                il.Emit(OpCodes.Ldloc, vCur);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Bne_Un, lblCheckOther);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stloc, vFound);
                il.Emit(OpCodes.Br, lblDec);

                il.Append(lblCheckOther);
                il.Emit(OpCodes.Callvirt, mSeiGetIsDisposed);
                il.Emit(OpCodes.Brtrue, lblPrune);
                il.Emit(OpCodes.Ldloc, vCur);
                il.Emit(OpCodes.Callvirt, mSeiGetState);
                il.Emit(OpCodes.Ldc_I4_2); // SoundState.Stopped == 2
                il.Emit(OpCodes.Beq, lblPrune);
                il.Emit(OpCodes.Br, lblDec);

                il.Append(lblPrune);
                il.Emit(OpCodes.Ldloc, vK);
                il.Emit(OpCodes.Callvirt, mListWrRemoveAt);

                il.Append(lblDec);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Sub);
                il.Emit(OpCodes.Stloc, vK);

                il.Append(lblCond);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Bge, lblBody);

                var lblLeaveLock = il.Create(OpCodes.Leave, afterLock);
                il.Emit(OpCodes.Ldloc, vFound);
                il.Emit(OpCodes.Brtrue, lblLeaveLock);
                il.Emit(OpCodes.Ldsfld, fActiveInsts);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Newobj, mWrCtor);
                il.Emit(OpCodes.Callvirt, mListWrAdd);
                il.Append(lblLeaveLock);

                var finStart = il.Create(OpCodes.Ldsfld, fLock);
                il.Append(finStart);
                il.Emit(OpCodes.Call, mMonExit);
                il.Emit(OpCodes.Endfinally);

                il.Append(afterLock);
                il.Append(outerCatch);
                il.Emit(OpCodes.Leave, endRet);
                il.Append(endRet);

                mTrackAndEnsure.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
                {
                    TryStart = lockTry,
                    TryEnd = finStart,
                    HandlerStart = finStart,
                    HandlerEnd = afterLock,
                });
                mTrackAndEnsure.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
                {
                    CatchType = tException,
                    TryStart = outerTry,
                    TryEnd = outerCatch,
                    HandlerStart = outerCatch,
                    HandlerEnd = endRet,
                });
            }
            decType.Methods.Add(mTrackAndEnsure);

            var mDecodeStream = new MethodDefinition(
                "DecodeFromStream",
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig,
                tSe);
            mDecodeStream.Parameters.Add(new ParameterDefinition("stream", ParameterAttributes.None, tStream));
            mDecodeStream.Parameters.Add(new ParameterDefinition("isOgg", ParameterAttributes.None, tBool));
            {
                var vMs = new VariableDefinition(tMemStream);
                var vRaw = new VariableDefinition(tByteArr);
                var vSr = new VariableDefinition(tInt32);
                var vCh = new VariableDefinition(tInt32);
                var vPcm = new VariableDefinition(tByteArr);
                foreach (var v in new[] { vMs, vRaw, vSr, vCh, vPcm })
                    mDecodeStream.Body.Variables.Add(v);
                mDecodeStream.Body.InitLocals = true;

                var il = mDecodeStream.Body.GetILProcessor();
                var lblNotNull = il.Create(OpCodes.Newobj, mMsCtor0);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Brtrue, lblNotNull);
                il.Emit(OpCodes.Ldstr, "stream");
                il.Emit(OpCodes.Newobj, mArgNullCtor);
                il.Emit(OpCodes.Throw);

                il.Append(lblNotNull);
                il.Emit(OpCodes.Stloc, vMs);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, vMs);
                il.Emit(OpCodes.Callvirt, mStreamCopyTo);
                il.Emit(OpCodes.Ldloc, vMs);
                il.Emit(OpCodes.Callvirt, mMsToArray);
                il.Emit(OpCodes.Stloc, vRaw);

                // v3.0.8: Check container magic bytes FIRST: "OggS" -> OGG, "RIFF" -> WAV (even if isOgg=true), else fallback to isOgg.
                var lblCheckRiff = il.Create(OpCodes.Ldloc, vRaw);
                var lblFallbackFlag = il.Create(OpCodes.Ldarg_1);
                var lblDoWav = il.Create(OpCodes.Ldloc, vRaw);
                var lblDoOgg = il.Create(OpCodes.Ldloc, vRaw);

                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldc_I4_4);
                il.Emit(OpCodes.Blt, lblFallbackFlag);

                // Check "OggS"
                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'O');
                il.Emit(OpCodes.Bne_Un, lblCheckRiff);
                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'g');
                il.Emit(OpCodes.Bne_Un, lblCheckRiff);
                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'g');
                il.Emit(OpCodes.Bne_Un, lblCheckRiff);
                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'S');
                il.Emit(OpCodes.Beq, lblDoOgg);

                // Check "RIFF"
                il.Append(lblCheckRiff);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'R');
                il.Emit(OpCodes.Bne_Un, lblFallbackFlag);
                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'I');
                il.Emit(OpCodes.Bne_Un, lblFallbackFlag);
                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'F');
                il.Emit(OpCodes.Bne_Un, lblFallbackFlag);
                il.Emit(OpCodes.Ldloc, vRaw);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Ldelem_U1);
                il.Emit(OpCodes.Ldc_I4, (int)'F');
                il.Emit(OpCodes.Beq, lblDoWav);

                // Fallback to explicit isOgg flag
                il.Append(lblFallbackFlag);
                il.Emit(OpCodes.Brtrue, lblDoOgg);

                il.Append(lblDoWav);
                il.Emit(OpCodes.Newobj, mMsCtorBytes);
                il.Emit(OpCodes.Newobj, mSeCtorStream);
                il.Emit(OpCodes.Ret);

                il.Append(lblDoOgg);
                il.Emit(OpCodes.Ldloca, vSr);
                il.Emit(OpCodes.Ldloca, vCh);
                il.Emit(OpCodes.Call, mDecodeMem);
                il.Emit(OpCodes.Stloc, vPcm);
                il.Emit(OpCodes.Ldloc, vPcm);
                il.Emit(OpCodes.Ldloc, vSr);
                il.Emit(OpCodes.Ldloc, vCh);
                il.Emit(OpCodes.Newobj, mSeCtor3);
                il.Emit(OpCodes.Ret);
            }
            decType.Methods.Add(mDecodeStream);

            mod.Types.Add(decType); // Appended at END -> 100% original 561-type token parity!

            // 5a. Rewrite OggStreamSoundEffect..ctor(string path) -> 4-byte placeholder + RegisterLazy (0 ms & 0 MB at boot!)
            tSe.IsSealed = false;
            mOggCtor.Body.ExceptionHandlers.Clear();
            mOggCtor.Body.Variables.Clear();
            mOggCtor.Body.Instructions.Clear();
            {
                var il = mOggCtor.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4_4);
                il.Emit(OpCodes.Newarr, mod.TypeSystem.Byte);
                il.Emit(OpCodes.Ldc_I4, 22050);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Call, mSeCtor3);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, mRegLazy);
                il.Emit(OpCodes.Ret);
            }

            // 5b. Wire SoundEffectInstance.PlatformPlay() & PlatformResume() -> GardenOggDecoder.TrackAndEnsureLoaded(this)
            //     CRITICAL v3.0.8/v3.0.11: Insert at IL_0000 (BEFORE ReserveSource()!) so OpenAL sources never leak
            //     AND unpooled CreateInstance() OGG playback + paused resumes are 100% protected from LRU eviction!
            {
                var pFirst = mSeiPlatformPlay.Body.Instructions[0];
                var pil = mSeiPlatformPlay.Body.GetILProcessor();
                pil.InsertBefore(pFirst, pil.Create(OpCodes.Ldarg_0));
                pil.InsertBefore(pFirst, pil.Create(OpCodes.Call, mTrackAndEnsure));

                var rFirst = mSeiPlatformResume.Body.Instructions[0];
                var ril = mSeiPlatformResume.Body.GetILProcessor();
                ril.InsertBefore(rFirst, ril.Create(OpCodes.Ldarg_0));
                ril.InsertBefore(rFirst, ril.Create(OpCodes.Call, mTrackAndEnsure));
            }

            // 5c. Wire SoundEffect.PlatformDispose(bool) -> GardenOggDecoder.Unregister(this)
            {
                var dil = mSePlatformDispose.Body.GetILProcessor();
                var dFirst = mSePlatformDispose.Body.Instructions[0];
                dil.InsertBefore(dFirst, dil.Create(OpCodes.Ldarg_0));
                dil.InsertBefore(dFirst, dil.Create(OpCodes.Call, mUnreg));
            }

            // 5d. Rewrite SoundEffect.FromStream(Stream, bool isOgg) & SoundEffect.FromStream(Stream) -> DecodeFromStream!
            mSeFromStream2.Body.ExceptionHandlers.Clear();
            mSeFromStream2.Body.Variables.Clear();
            mSeFromStream2.Body.Instructions.Clear();
            {
                var il = mSeFromStream2.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, mDecodeStream);
                il.Emit(OpCodes.Ret);
            }
            mSeFromStream1.Body.ExceptionHandlers.Clear();
            mSeFromStream1.Body.Variables.Clear();
            mSeFromStream1.Body.Instructions.Clear();
            {
                var il = mSeFromStream1.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Call, mDecodeStream);
                il.Emit(OpCodes.Ret);
            }

            // 5e. Guard OALSoundBuffer.BindDataBuffer against DivideByZeroException when AL.GetBuffer returns bits=0 or channels=0
            //     (e.g., parallel background audio cue loading from SinZational Speedy Solutions before OpenAL context is current).
            {
                var mSetDur = tOalBuf.Methods.FirstOrDefault(m => m.Name == "set_Duration" && m.Parameters.Count == 1);
                if (mOalBind.HasBody && mSetDur != null)
                {
                    ExpandShortBranches(mOalBind);
                    var ins = mOalBind.Body.Instructions;
                    int divIdx = -1;
                    for (int i = 5; i < ins.Count; i++)
                    {
                        if (ins[i].OpCode == OpCodes.Div &&
                            ins[i - 1].OpCode == OpCodes.Mul &&
                            ins[i - 3].OpCode == OpCodes.Div &&
                            ins[i - 4].OpCode == OpCodes.Ldc_I4_8)
                        {
                            divIdx = i;
                            break;
                        }
                    }
                    if (divIdx >= 0)
                    {
                        var vDenom = new VariableDefinition(tInt32);
                        mOalBind.Body.Variables.Add(vDenom);
                        mOalBind.Body.InitLocals = true;
                        var bil = mOalBind.Body.GetILProcessor();
                        var divOp = ins[divIdx];
                        // Stack at divOp: [this, bufSize, bytesPerFrame]
                        // Store bytesPerFrame -> vDenom; if vDenom <= 0 || sampleRate <= 0 -> pop bufSize, set_Duration(0.0), ret
                        var lblNormal = bil.Create(OpCodes.Ldloc, vDenom);
                        var lblZero = bil.Create(OpCodes.Pop);
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Stloc, vDenom));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ldloc, vDenom));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ldc_I4_0));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ble, lblZero));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ldarg_S, mOalBind.Parameters[3])); // sampleRate
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ldc_I4_0));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ble, lblZero));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Br, lblNormal));
                        bil.InsertBefore(divOp, lblZero); // pops bufSize, leaving [this]
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ldc_R8, 0.0));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Call, mSetDur));
                        bil.InsertBefore(divOp, bil.Create(OpCodes.Ret));
                        bil.InsertBefore(divOp, lblNormal);
                        Console.WriteLine("  - Guarded OALSoundBuffer.BindDataBuffer against DivideByZeroException (bits/channels/sampleRate <= 0).");
                    }
                    else
                    {
                        throw new Exception("Could not locate duration division pattern in OALSoundBuffer.BindDataBuffer!");
                    }
                }
            }

            PatchMonoGameCompatibility(mod);
            asm.Write(outMg);
            Console.WriteLine("  - Wired Lazy OggStreamSoundEffect (6-track LRU + StopPooledInstances) + PlatformPlay@IL_0000 + FromStream(OggS/RIFF) -> native stb_vorbis.");
            Console.WriteLine($"  [OK] Wrote {outMg} ({new FileInfo(outMg).Length} B)");
        }

        private static void ExpandShortBranches(MethodDefinition method)
        {
            foreach (var ins in method.Body.Instructions)
                ins.OpCode = ins.OpCode.Code switch
                {
                    Code.Br_S => OpCodes.Br, Code.Brfalse_S => OpCodes.Brfalse, Code.Brtrue_S => OpCodes.Brtrue,
                    Code.Beq_S => OpCodes.Beq, Code.Bge_S => OpCodes.Bge, Code.Bgt_S => OpCodes.Bgt,
                    Code.Ble_S => OpCodes.Ble, Code.Blt_S => OpCodes.Blt, Code.Bne_Un_S => OpCodes.Bne_Un,
                    Code.Bge_Un_S => OpCodes.Bge_Un, Code.Bgt_Un_S => OpCodes.Bgt_Un,
                    Code.Ble_Un_S => OpCodes.Ble_Un, Code.Blt_Un_S => OpCodes.Blt_Un,
                    Code.Leave_S => OpCodes.Leave, _ => ins.OpCode
                };
        }

        private static void PatchMonoGameCompatibility(ModuleDefinition mod)
        {
            var effect = mod.GetType("Microsoft.Xna.Framework.Graphics.Effect");
            var version = effect.Fields.Single(f => f.Name == "CurrentMgfxVersion");
            var readCount = effect.Methods.Single(m => m.Name == "ReadMgfxCount");
            var readByte = (MethodReference)readCount.Body.Instructions.Single(i =>
                i.Operand is MethodReference mr && mr.Name == "ReadByte").Operand;
            var readInt32 = (MethodReference)readCount.Body.Instructions.Single(i =>
                i.Operand is MethodReference mr && mr.Name == "ReadInt32").Operand;
            var ioScope = readByte.DeclaringType.Scope;
            var invalidData = new TypeReference("System.IO", "InvalidDataException", mod, ioScope, false);
            var invalidCtor = new MethodReference(".ctor", mod.TypeSystem.Void, invalidData) { HasThis = true };
            invalidCtor.Parameters.Add(new ParameterDefinition(mod.TypeSystem.String));
            // A separate last TypeDef keeps every existing MethodDef RID unchanged.
            var helper = mod.GetType("Microsoft.Xna.Framework.Graphics.GardenMgfxHelper");
            bool newHelper = helper == null;
            helper ??= new TypeDefinition("Microsoft.Xna.Framework.Graphics", "GardenMgfxHelper",
                TypeAttributes.NotPublic | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
                mod.TypeSystem.Object);
            var paramCount = newHelper ? new MethodDefinition("ReadMgfxParamCount",
                MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, mod.TypeSystem.Int32) :
                helper.Methods.Single(m => m.Name == "ReadMgfxParamCount");
            if (newHelper) paramCount.Parameters.Add(new ParameterDefinition("reader", ParameterAttributes.None, readByte.DeclaringType));
            paramCount.Body.Instructions.Clear();
            paramCount.Body.Variables.Clear();
            paramCount.Body.ExceptionHandlers.Clear();
            paramCount.Body.InitLocals = true;
            // Int64 prevents malformed fifth-byte payload bits wrapping into an in-bounds Int32.
            var count = new VariableDefinition(mod.TypeSystem.Int64);
            var shift = new VariableDefinition(mod.TypeSystem.Int32);
            var value = new VariableDefinition(mod.TypeSystem.Int32);
            paramCount.Body.Variables.Add(count);
            paramCount.Body.Variables.Add(shift);
            paramCount.Body.Variables.Add(value);
            var il = paramCount.Body.GetILProcessor();
            var legacy = il.Create(OpCodes.Ldarg_0);
            var modern = il.Create(OpCodes.Ldarg_0);
            var loop = il.Create(OpCodes.Ldloc, shift);
            var badEncoding = il.Create(OpCodes.Ldstr, "Bad MGFX9 7-bit count");
            var bounds = il.Create(OpCodes.Ldloc, count);
            var badBounds = il.Create(OpCodes.Ldstr, "MGFX9 param count out of bounds");
            il.Emit(OpCodes.Ldsfld, version);
            il.Emit(OpCodes.Ldc_I4, 9);
            il.Emit(OpCodes.Blt, legacy);
            il.Emit(OpCodes.Ldsfld, version);
            il.Emit(OpCodes.Ldc_I4, 9);
            il.Emit(OpCodes.Bgt, modern);
            il.Append(loop);
            il.Emit(OpCodes.Ldc_I4, 35);
            il.Emit(OpCodes.Bge, badEncoding);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, readByte);
            il.Emit(OpCodes.Stloc, value);
            il.Emit(OpCodes.Ldloc, count);
            il.Emit(OpCodes.Ldloc, value);
            il.Emit(OpCodes.Ldc_I4, 127);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Ldloc, shift);
            il.Emit(OpCodes.Shl);
            il.Emit(OpCodes.Or);
            il.Emit(OpCodes.Stloc, count);
            il.Emit(OpCodes.Ldloc, value);
            il.Emit(OpCodes.Ldc_I4, 128);
            il.Emit(OpCodes.And);
            il.Emit(OpCodes.Brfalse, bounds);
            il.Emit(OpCodes.Ldloc, shift);
            il.Emit(OpCodes.Ldc_I4_7);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stloc, shift);
            il.Emit(OpCodes.Br, loop);
            il.Append(bounds);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Blt, badBounds);
            il.Emit(OpCodes.Ldloc, count);
            il.Emit(OpCodes.Ldc_I4, 4096);
            il.Emit(OpCodes.Conv_I8);
            il.Emit(OpCodes.Bgt, badBounds);
            il.Emit(OpCodes.Ldloc, count);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Ret);
            il.Append(badEncoding);
            il.Emit(OpCodes.Newobj, invalidCtor);
            il.Emit(OpCodes.Throw);
            il.Append(badBounds);
            il.Emit(OpCodes.Newobj, invalidCtor);
            il.Emit(OpCodes.Throw);
            il.Append(legacy);
            il.Emit(OpCodes.Callvirt, readByte);
            il.Emit(OpCodes.Ret);
            il.Append(modern);
            il.Emit(OpCodes.Callvirt, readInt32);
            il.Emit(OpCodes.Ret);
            if (newHelper)
            {
                helper.Methods.Add(paramCount);
                mod.Types.Add(helper);
            }
            var parameters = effect.Methods.Single(m => m.Name == "ReadParameters");
            var countCall = parameters.Body.Instructions.Single(i =>
                i.Operand is MethodReference mr && (mr.Name == "ReadMgfxCount" || mr.Name == "ReadMgfxParamCount"));
            countCall.OpCode = OpCodes.Call;
            countCall.Operand = paramCount;

            // 0x06001086 stays in place; only 255 is a missing shader sentinel.
            var shaderIndex = effect.Methods.Single(m => m.Name == "ReadMgfxShaderIndex");
            shaderIndex.Body.Instructions.Clear();
            shaderIndex.Body.Variables.Clear();
            shaderIndex.Body.ExceptionHandlers.Clear();
            il = shaderIndex.Body.GetILProcessor();
            modern = il.Create(OpCodes.Ldarg_0);
            var indexReturn = il.Create(OpCodes.Ret);
            il.Emit(OpCodes.Ldsfld, version);
            il.Emit(OpCodes.Ldc_I4, 10);
            il.Emit(OpCodes.Bge, modern);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Callvirt, readByte);
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, 255);
            il.Emit(OpCodes.Bne_Un, indexReturn);
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ldc_I4_M1);
            il.Append(indexReturn);
            il.Append(modern);
            il.Emit(OpCodes.Callvirt, readInt32);
            il.Emit(OpCodes.Ret);

            PatchMonoGameGlslAndAudio(mod);
            Console.WriteLine("  - Patched MGFX9 parameter LEB128, unsigned shader indices, gradient GLSL and XACT null guards in-place.");
        }

        private static void PatchMonoGameGlslAndAudio(ModuleDefinition mod)
        {
            var glsl = mod.GetType("Microsoft.Xna.Framework.Graphics.Shader").Methods.Single(m => m.Name == "PatchGlslForIosEs");
            ExpandShortBranches(glsl);
            var il = glsl.Body.GetILProcessor();
            if (!glsl.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "texture2DGrad("))
            {
                var lodReplacement = glsl.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "texture2DLod(");
                var replace = (MethodReference)lodReplacement.Next.Next.Operand;
                var afterReplace = lodReplacement.Next.Next.Next.Next;
                foreach (var ins in new[] { il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldstr, "texture2DGrad("),
                    il.Create(OpCodes.Ldstr, "texture2DGradEXT("), il.Create(OpCodes.Callvirt, replace),
                    il.Create(OpCodes.Starg, glsl.Parameters[0]) }) il.InsertBefore(afterReplace, ins);
                var lodUse = glsl.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "texture2DLodEXT(" &&
                    i.Next?.Operand is MethodReference mr && mr.Name == "Contains");
                var contains = (MethodReference)lodUse.Next.Operand;
                var skipExtension = lodUse.Next.Next;
                var precision = (Instruction)skipExtension.Operand;
                var addExtension = skipExtension.Next;
                skipExtension.OpCode = OpCodes.Brtrue;
                skipExtension.Operand = addExtension;
                foreach (var ins in new[] { il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldstr, "texture2DGradEXT("),
                    il.Create(OpCodes.Callvirt, contains), il.Create(OpCodes.Brfalse, precision) }) il.InsertBefore(addExtension, ins);
            }

            var sound = mod.GetType("Microsoft.Xna.Framework.Audio.XactSound");
            var category = mod.GetType("Microsoft.Xna.Framework.Audio.AudioCategory");
            var update = sound.Methods.Single(m => m.Name == "UpdateState");
            ExpandShortBranches(update);
            il = update.Body.GetILProcessor();
            // Regenerated v7 inputs already have the equivalent null checks from patch_perf_v7.ps1.
            if (!update.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldfld &&
                i.Operand is FieldReference f && f.Name == "_volume" && f.DeclaringType.FullName == category.FullName &&
                (i.Next?.OpCode == OpCodes.Brfalse || i.Next?.OpCode == OpCodes.Brfalse_S)))
            {
                var cats = update.Body.Variables.Single(v => v.VariableType.FullName == category.FullName + "[]");
                var cat = new VariableDefinition(category);
                update.Body.Variables.Add(cat);
                update.Body.InitLocals = true;
                var categoryId = sound.Fields.Single(f => f.Name == "_categoryID");
                var volume = category.Fields.Single(f => f.Name == "_volume");
                var bodyStart = update.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
                    i.Operand is FieldReference f && f.Name == "_cueVolume").Previous.Previous;
                var end = update.Body.Instructions.Last();
                var categoryCheck = il.Create(OpCodes.Ldloc, cats);
                // The existing in-range branch must also execute the new null checks.
                foreach (var ins in update.Body.Instructions)
                    if (ins.Operand == bodyStart) ins.Operand = categoryCheck;
                foreach (var ins in new[] { categoryCheck, il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, categoryId),
                    il.Create(OpCodes.Ldelem_Ref), il.Create(OpCodes.Stloc, cat), il.Create(OpCodes.Ldloc, cat),
                    il.Create(OpCodes.Brfalse, end), il.Create(OpCodes.Ldloc, cat), il.Create(OpCodes.Ldfld, volume),
                    il.Create(OpCodes.Brfalse, end), il.Create(OpCodes.Ldloc, cat), il.Create(OpCodes.Ldfld, volume),
                    il.Create(OpCodes.Ldlen), il.Create(OpCodes.Brfalse, end) }) il.InsertBefore(bodyStart, ins);
                var clipsLoad = update.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldfld &&
                    i.Operand is FieldReference f && f.Name == "_soundClips");
                var clips = update.Body.Variables.Single(v => v.VariableType.FullName == "Microsoft.Xna.Framework.Audio.XactClip[]");
                var afterClipsStore = clipsLoad.Next.Next;
                il.InsertBefore(afterClipsStore, il.Create(OpCodes.Ldloc, clips));
                il.InsertBefore(afterClipsStore, il.Create(OpCodes.Brfalse, end));
                var clipCall = update.Body.Instructions.Single(i => i.Operand is MethodReference mr &&
                    mr.DeclaringType.Name == "XactClip" && mr.Name == "UpdateState");
                var clipElement = clipsLoad;
                while (clipElement.OpCode != OpCodes.Ldelem_Ref) clipElement = clipElement.Next;
                var clipArgs = clipElement.Next;
                foreach (var ins in new[] { il.Create(OpCodes.Dup), il.Create(OpCodes.Brtrue, clipArgs),
                    il.Create(OpCodes.Pop), il.Create(OpCodes.Br, clipCall.Next) }) il.InsertBefore(clipArgs, ins);
            }
            foreach (var ins in update.Body.Instructions)
                if (ins.OpCode == OpCodes.Ldelema && ins.Operand is TypeReference tr && tr.FullName == category.FullName)
                { ins.OpCode = OpCodes.Ldelem_Ref; ins.Operand = null; }
            var play = sound.Methods.Single(m => m.Name == "Play");
            foreach (var ins in play.Body.Instructions)
                if ((ins.OpCode == OpCodes.Ldloca || ins.OpCode == OpCodes.Ldloca_S) &&
                    ins.Next?.Operand is MethodReference mr && mr.DeclaringType.FullName == category.FullName)
                { ins.OpCode = OpCodes.Ldloc; ins.Next.OpCode = OpCodes.Callvirt; }
            ExpandShortBranches(play);
        }

        private static void ReplaceWithRet(MethodDefinition m)
        {
            m.Body.ExceptionHandlers.Clear();
            m.Body.Variables.Clear();
            m.Body.Instructions.Clear();
            m.Body.GetILProcessor().Emit(OpCodes.Ret);
        }

        private static bool IsSameOrNestedType(TypeDefinition caller, TypeDefinition target)
        {
            for (var cur = caller; cur != null; cur = cur.DeclaringType)
                if (cur == target) return true;
            return false;
        }

        private static bool IsSubclassOfDef(TypeDefinition sub, TypeDefinition sup)
        {
            var cur = sub;
            int guard = 0;
            while (cur != null && guard++ < 64)
            {
                if (cur == sup) return true;
                if (cur.BaseType == null) return false;
                try { cur = cur.BaseType.Resolve(); }
                catch { return false; }
            }
            return false;
        }

        private static void VerifyAssemblyVisibility(AssemblyDefinition asm, string label)
        {
            var violations = new List<string>();
            var mod = asm.MainModule;
            string callerAsmName = asm.Name.Name;
            foreach (var td in mod.GetTypes())
            {
                foreach (var m in td.Methods)
                {
                    if (!m.HasBody) continue;
                    foreach (var ins in m.Body.Instructions)
                    {
                        if (ins.Operand is FieldReference fr)
                        {
                            FieldDefinition fd = null;
                            try { fd = fr.Resolve(); } catch { }
                            if (fd == null) continue;
                            var decl = fd.DeclaringType;
                            if (IsSameOrNestedType(td, decl)) continue;
                            bool sameAsm = (fd.Module == mod);
                            bool ivt = !sameAsm && fd.Module.Assembly.CustomAttributes.Any(ca =>
                                ca.AttributeType.Name == "InternalsVisibleToAttribute" &&
                                ca.ConstructorArguments.Count > 0 &&
                                ca.ConstructorArguments[0].Value is string s &&
                                s.StartsWith(callerAsmName, StringComparison.OrdinalIgnoreCase));
                            bool ok = (sameAsm || ivt)
                                ? (fd.IsPublic || fd.IsAssembly || fd.IsFamilyOrAssembly ||
                                   ((fd.IsFamily || fd.IsFamilyAndAssembly) && IsSubclassOfDef(td, decl)))
                                : (fd.IsPublic || ((fd.IsFamily || fd.IsFamilyOrAssembly) && IsSubclassOfDef(td, decl)));
                            if (!ok)
                                violations.Add($"FIELD {m.FullName} -> {fd.FullName} ({fd.Attributes & FieldAttributes.FieldAccessMask})");
                        }
                        else if (ins.Operand is MethodReference mr)
                        {
                            MethodDefinition md = null;
                            try { md = mr.Resolve(); } catch { }
                            if (md == null) continue;
                            var decl = md.DeclaringType;
                            if (IsSameOrNestedType(td, decl)) continue;
                            bool sameAsm = (md.Module == mod);
                            bool ivt = !sameAsm && md.Module.Assembly.CustomAttributes.Any(ca =>
                                ca.AttributeType.Name == "InternalsVisibleToAttribute" &&
                                ca.ConstructorArguments.Count > 0 &&
                                ca.ConstructorArguments[0].Value is string s &&
                                s.StartsWith(callerAsmName, StringComparison.OrdinalIgnoreCase));
                            bool ok = (sameAsm || ivt)
                                ? (md.IsPublic || md.IsAssembly || md.IsFamilyOrAssembly ||
                                   ((md.IsFamily || md.IsFamilyAndAssembly) && IsSubclassOfDef(td, decl)))
                                : (md.IsPublic || ((md.IsFamily || md.IsFamilyOrAssembly) && IsSubclassOfDef(td, decl)));
                            if (!ok)
                                violations.Add($"METHOD {m.FullName} -> {md.FullName} ({md.Attributes & MethodAttributes.MemberAccessMask})");
                        }
                    }
                }
            }
            if (violations.Count > 0)
            {
                throw new Exception($"FAIL: Mono ECMA-335 visibility audit found {violations.Count} violation(s) in {label}:\n  - " +
                    string.Join("\n  - ", violations.Take(10)));
            }
            Console.WriteLine($"  [OK] Mono visibility parity verified (0 violations) in {label}!");
        }

        private static void VerifyExistingTokens(ModuleDefinition source, ModuleDefinition patched)
        {
            // Nested MethodDefs also participate in the static registrar's RID layout.
            var types = patched.GetTypes().ToDictionary(t => t.FullName);
            foreach (var original in source.GetTypes())
            {
                if (!types.TryGetValue(original.FullName, out var current) || original.MetadataToken != current.MetadataToken ||
                    original.Methods.Count != current.Methods.Count || original.Fields.Count != current.Fields.Count)
                    throw new Exception($"FAIL: Existing metadata layout changed on {original.FullName}!");
                for (int i = 0; i < original.Methods.Count; i++)
                    if (original.Methods[i].FullName != current.Methods[i].FullName || original.Methods[i].MetadataToken != current.Methods[i].MetadataToken)
                        throw new Exception($"FAIL: Existing MethodDef changed: {original.Methods[i].FullName}!");
                for (int i = 0; i < original.Fields.Count; i++)
                    if (original.Fields[i].FullName != current.Fields[i].FullName || original.Fields[i].MetadataToken != current.Fields[i].MetadataToken)
                        throw new Exception($"FAIL: Existing FieldDef changed: {original.Fields[i].FullName}!");
            }
        }

        private static void VerifyMonoGameCompatibility(ModuleDefinition mod, ModuleDefinition source)
        {
            var helper = mod.GetType("Microsoft.Xna.Framework.Graphics.GardenMgfxHelper")
                ?? throw new Exception("FAIL: Missing GardenMgfxHelper!");
            if ((!source.GetTypes().Any(t => t.FullName == helper.FullName) && mod.Types.Last() != helper) ||
                !helper.IsAbstract || !helper.IsSealed)
                throw new Exception("FAIL: New GardenMgfxHelper must be a static type appended last!");
            var count = helper.Methods.Single(m => m.Name == "ReadMgfxParamCount");
            var effect = mod.GetType("Microsoft.Xna.Framework.Graphics.Effect");
            if (!effect.Methods.Single(m => m.Name == "ReadParameters").Body.Instructions.Any(i =>
                i.OpCode == OpCodes.Call && i.Operand is MethodReference mr && mr.FullName == count.FullName))
                throw new Exception("FAIL: Effect.ReadParameters does not call GardenMgfxHelper.ReadMgfxParamCount!");
            if (effect.Methods.Single(m => m.Name == "ReadMgfxShaderIndex").Body.Instructions.Any(i => i.OpCode == OpCodes.Conv_I1))
                throw new Exception("FAIL: Effect.ReadMgfxShaderIndex still sign-extends shader indices!");
            var sound = mod.GetType("Microsoft.Xna.Framework.Audio.XactSound");
            const string category = "Microsoft.Xna.Framework.Audio.AudioCategory";
            if (sound.Methods.Single(m => m.Name == "UpdateState").Body.Instructions.Any(i =>
                i.OpCode == OpCodes.Ldelema && i.Operand is TypeReference tr && tr.FullName == category))
                throw new Exception("FAIL: XactSound.UpdateState still uses ldelema AudioCategory!");
            if (sound.Methods.Single(m => m.Name == "Play").Body.Instructions.Any(i =>
                (i.OpCode == OpCodes.Ldloca || i.OpCode == OpCodes.Ldloca_S) &&
                i.Next?.Operand is MethodReference mr && mr.DeclaringType.FullName == category))
                throw new Exception("FAIL: XactSound.Play still passes a local address to AudioCategory!");
            var device = mod.GetType("Microsoft.Xna.Framework.Graphics.GraphicsDevice");
            foreach (var name in new[] { "PlatformApplyDefaultRenderTarget", "PlatformApplyRenderTargets", "set_Viewport" })
                if (!device.Methods.Single(m => m.Name == name).Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld &&
                    i.Operand is FieldReference f && f.Name == "_vertexShaderDirty" &&
                    (i.Previous?.OpCode == OpCodes.Ldc_I4_1 ||
                     (i.Previous?.OpCode == OpCodes.Ldc_I4 && (int)i.Previous.Operand == 1))))
                    throw new Exception($"FAIL: GraphicsDevice.{name} does not invalidate posFixup via _vertexShaderDirty!");
        }

        private static void VerifyAll(string mmPath, string hPath, string tPath, string hostPath, string srcHostPath, string mgPath, string srcMgPath, params string[] searchDirs)
        {
            Console.WriteLine("[Verify] Auditing all 5 patched DLLs...");
            ReaderParameters MakeRp() => new ReaderParameters { AssemblyResolver = MakeResolver(searchDirs) };
            using (var mm = AssemblyDefinition.ReadAssembly(mmPath, MakeRp()))
            {
                var ilPlat = mm.MainModule.GetType("MonoMod.RuntimeDetour.Platforms.DetourRuntimeILPlatform");
                var ctor = ilPlat.Methods.First(m => m.Name == ".ctor");
                if (ctor.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("Selftest") == true))
                    throw new Exception("FAIL: DetourRuntimeILPlatform..ctor still calls Selftest!");
                var monoPlat = mm.MainModule.GetType("MonoMod.RuntimeDetour.Platforms.DetourRuntimeMonoPlatform");
                var cctor = monoPlat.Methods.First(m => m.Name == ".cctor");
                if (!cctor.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "_mhandle"))
                    throw new Exception("FAIL: DetourRuntimeMonoPlatform..cctor missing _mhandle!");
                var ext = mm.MainModule.GetType("MonoMod.Utils.Extensions");
                var cloneP = ext.Methods.First(m => m.Name == "Clone" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "ParameterDefinition");
                if (!cloneP.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldc_I4 && (int)i.Operand == ~0x1000))
                    throw new Exception("FAIL: Extensions.Clone(ParameterDefinition) missing HasDefault strip mask!");
                var dmdType = mm.MainModule.GetType("MonoMod.Utils.DynamicMethodDefinition");
                if (dmdType.Fields.All(f => f.Name != "GardenDeclaringType"))
                    throw new Exception("FAIL: DynamicMethodDefinition missing GardenDeclaringType field!");
                var dmdGen = mm.MainModule.GetType("MonoMod.Utils.DMDCecilGenerator");
                if (dmdGen.Methods.All(m => m.Name != "ConfigureDmdType"))
                    throw new Exception("FAIL: DMDCecilGenerator missing ConfigureDmdType!");
                if (dmdGen.Methods.All(m => m.Name != "SanitizeMonoCompatIL"))
                    throw new Exception("FAIL: DMDCecilGenerator missing SanitizeMonoCompatIL!");
                var gen = dmdGen.Methods.First(m => m.Name == "_Generate");
                if (!gen.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("ConfigureDmdType") == true))
                    throw new Exception("FAIL: DMDCecilGenerator._Generate does not call ConfigureDmdType!");
                if (!gen.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("SanitizeMonoCompatIL") == true))
                    throw new Exception("FAIL: DMDCecilGenerator._Generate does not call SanitizeMonoCompatIL!");
                if (mm.MainModule.AssemblyReferences.Any(a => a.Name == "System.Private.CoreLib"))
                    throw new Exception("FAIL: Extraneous System.Private.CoreLib reference introduced in v3-MonoMod.Common.dll!");
                VerifyAssemblyVisibility(mm, "v3-MonoMod.Common.dll");
            }

            using (var h = AssemblyDefinition.ReadAssembly(hPath, MakeRp()))
            {
                var bridge = h.MainModule.GetType("HarmonyLib.GardenHarmonyBridge")
                    ?? throw new Exception("FAIL: Missing HarmonyLib.GardenHarmonyBridge!");
                var pinvokes = bridge.Methods.Where(m => m.IsPInvokeImpl).Select(m => m.PInvokeInfo.EntryPoint).ToHashSet();
                foreach (var ep in new[] { "sdv_harmony_detour", "sdv_harmony_undetour", "sdv_harmony_is_enabled", "sdv_harmony_allow_method", "sdv_harmony_allow_field", "sdv_harmony_last_error" })
                    if (!pinvokes.Contains(ep))
                        throw new Exception($"FAIL: Missing P/Invoke {ep}!");
                if (bridge.Methods.All(m => m.Name != "SafeMethodReplacer"))
                    throw new Exception("FAIL: Missing HarmonyLib.GardenHarmonyBridge.SafeMethodReplacer!");
                if (bridge.Methods.All(m => m.Name != "AllowFinalInstructions"))
                    throw new Exception("FAIL: Missing HarmonyLib.GardenHarmonyBridge.AllowFinalInstructions!");
                if (bridge.Methods.All(m => m.Name != "FixTranspilerCompat"))
                    throw new Exception("FAIL: Missing HarmonyLib.GardenHarmonyBridge.FixTranspilerCompat!");
                if (bridge.Methods.All(m => m.Name != "FixTranspilerList"))
                    throw new Exception("FAIL: Missing HarmonyLib.GardenHarmonyBridge.FixTranspilerList!");
                var hp = h.MainModule.GetType("HarmonyLib.Harmony").Methods.First(m => m.Name == "Patch" && m.Parameters.Count == 5);
                if (!hp.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::FixTranspilerCompat") == true))
                    throw new Exception("FAIL: Harmony.Patch missing FixTranspilerCompat call!");
                var ppp = h.MainModule.GetType("HarmonyLib.PatchProcessor").Methods.First(m => m.Name == "Patch" && m.Parameters.Count == 0);
                if (!ppp.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::FixTranspilerCompat") == true))
                    throw new Exception("FAIL: PatchProcessor.Patch missing FixTranspilerCompat call!");
                var memT = h.MainModule.GetType("HarmonyLib.Memory");
                var dm = memT.Methods.First(m => m.Name == "DetourMethod");
                if (!dm.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::DetourBridge") == true))
                    throw new Exception("FAIL: Memory.DetourMethod not wired to GardenHarmonyBridge!");
                var wj = memT.Methods.First(m => m.Name == "WriteJump");
                if (wj.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("DetourHelper") == true))
                    throw new Exception("FAIL: Memory.WriteJump still calls DetourHelper.Native!");
                var pfType = h.MainModule.GetType("HarmonyLib.PatchFunctions");
                var uw = pfType.Methods.First(m => m.Name == "UpdateWrapper");
                if (!uw.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::AllowPatchMethods") == true))
                    throw new Exception("FAIL: PatchFunctions.UpdateWrapper missing AllowPatchMethods call!");
                if (!uw.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::AllowFinalInstructions") == true))
                    throw new Exception("FAIL: PatchFunctions.UpdateWrapper missing AllowFinalInstructions call!");
                if (!uw.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::FixTranspilerList") == true))
                    throw new Exception("FAIL: PatchFunctions.UpdateWrapper missing FixTranspilerList call!");
                var rpM = pfType.Methods.First(m => m.Name == "ReversePatch");
                if (!rpM.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::IsSafeModeDisabled") == true))
                    throw new Exception("FAIL: PatchFunctions.ReversePatch missing IsSafeModeDisabled guard!");
                if (!rpM.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::AllowFinalInstructions") == true))
                    throw new Exception("FAIL: PatchFunctions.ReversePatch missing AllowFinalInstructions call!");
                var cdm = h.MainModule.GetType("HarmonyLib.MethodPatcher").Methods.First(m => m.Name == "CreateDynamicMethod");
                if (!cdm.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenDeclaringType") == true))
                    throw new Exception("FAIL: MethodPatcher.CreateDynamicMethod missing GardenDeclaringType propagation!");
                var trMr = h.MainModule.GetType("HarmonyLib.Transpilers").Methods.First(m => m.Name == "MethodReplacer");
                if (!trMr.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::SafeMethodReplacer") == true))
                    throw new Exception("FAIL: Transpilers.MethodReplacer not wired to GardenHarmonyBridge.SafeMethodReplacer!");
                if (h.MainModule.AssemblyReferences.Any(a => a.Name == "System.Private.CoreLib"))
                    throw new Exception("FAIL: Extraneous System.Private.CoreLib reference introduced in v3-0Harmony.dll!");
                VerifyAssemblyVisibility(h, "v3-0Harmony.dll");
            }

            using (var t = AssemblyDefinition.ReadAssembly(tPath, MakeRp()))
            {
                var me = t.MainModule.GetType("SDViOSTouchControls.ModEntry");
                if (me.Methods.First(m => m.Name == "ApplyHarmonyPatches").Body.Instructions.Count != 1)
                    throw new Exception("FAIL: v3-touch.dll ApplyHarmonyPatches not neutralized!");
                if (me.Methods.First(m => m.Name == "PatchClientBounds").Body.Instructions.Count != 1)
                    throw new Exception("FAIL: v3-touch.dll PatchClientBounds not neutralized!");
                if (me.Methods.First(m => m.Name == "PurgeNonCoreAssets").Body.Instructions.Count != 1)
                    throw new Exception("FAIL: v3-touch.dll PurgeNonCoreAssets not neutralized!");
                var dml = t.MainModule.GetType("SDViOSTouchControls.DeferredMapLoader");
                if (dml.Methods.First(m => m.Name == "ApplyHarmonyPatches").Body.Instructions.Count != 1)
                    throw new Exception("FAIL: v3-touch.dll DeferredMapLoader.ApplyHarmonyPatches not neutralized!");
                var qsm = t.MainModule.GetType("SDViOSTouchControls.QuickSaveManager");
                var sm = qsm.Methods.First(m => m.Name == "SanitizeNonVanillaMonsters");
                if (!sm.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("IsMonsterRegisteredForSave") == true))
                    throw new Exception("FAIL: v3-touch.dll QuickSaveManager.SanitizeNonVanillaMonsters missing SpaceCore check!");
                VerifyAssemblyVisibility(t, "v3-touch.dll");
            }

            using (var srcHost = AssemblyDefinition.ReadAssembly(srcHostPath, MakeRp()))
            using (var host = AssemblyDefinition.ReadAssembly(hostPath, MakeRp()))
            {
                VerifyExistingTokens(srcHost.MainModule, host.MainModule);
                var launchWarning = host.MainModule.GetTypes().SelectMany(t => t.Methods)
                    .Single(m => m.Name == "Launch" && m.HasBody).Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr &&
                        (string)i.Operand == "[GameHost] InitializeBeforeFirstAssetLoaded invocation warning: ");
                if (launchWarning.Next?.Next?.Operand is not MethodReference warningCall ||
                    warningCall.DeclaringType.FullName != "System.Object" || warningCall.Name != "ToString")
                    throw new Exception("FAIL: GameHost.Launch initialization warning must log the full exception!");
                var safePlat = host.MainModule.Types.First(t => t.Name == "SafeDetourRuntimePlatform");
                var gn = safePlat.Methods.First(m => m.Name == "GetNativeStart");
                if (!gn.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("RuntimeMethodHandle::get_Value") == true))
                    throw new Exception("FAIL: SafeDetourRuntimePlatform.GetNativeStart not patched to get_Value!");
                var pin = safePlat.Methods.First(m => m.Name == "Pin");
                if (!pin.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenSafePinStore::PinImpl") == true))
                    throw new Exception("FAIL: SafeDetourRuntimePlatform.Pin not wired to GardenSafePinStore.PinImpl!");
                var safeNative = host.MainModule.Types.First(t => t.Name == "SafeDetourNativePlatform");
                foreach (var mn in new[] { "SetMemPerms", "Apply", "Copy" })
                    if (safeNative.Methods.First(m => m.Name == mn).Body.Instructions.Count != 1)
                        throw new Exception($"FAIL: SafeDetourNativePlatform.{mn} not neutralized!");
                if (host.MainModule.GetType("SDViOS.GardenSafePinStore") == null)
                    throw new Exception("FAIL: Missing SDViOS.GardenSafePinStore in v3-host.dll!");
                var vkmU = host.MainModule.Types.First(t => t.Name == "VirtualKeyboardManager").Methods.First(m => m.Name == "Update");
                if (!vkmU.Body.Instructions.Take(3).Any(i => i.Operand?.ToString()?.Contains("get_DisableBuiltInTouchInput") == true))
                    throw new Exception("FAIL: VirtualKeyboardManager.Update missing DisableBuiltInTouchInput guard!");
                var hasXmlSerGuard = host.MainModule.GetTypes()
                    .SelectMany(t => t.Methods)
                    .Any(m => m.HasBody && m.Name.Contains("SetupAssemblyResolver") &&
                         m.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == ".XmlSerializers.dll"));
                if (!hasXmlSerGuard)
                    throw new Exception("FAIL: GameHost.<SetupAssemblyResolver> missing .XmlSerializers.dll short-circuit!");

                // STRICT 0% JIT STATIC REGISTRAR METADATA TOKEN PARITY CHECK:
                if (host.EntryPoint.MetadataToken.ToUInt32() != srcHost.EntryPoint.MetadataToken.ToUInt32())
                    throw new Exception($"FAIL: EntryPoint token shifted! 0x{srcHost.EntryPoint.MetadataToken.ToUInt32():X8} -> 0x{host.EntryPoint.MetadataToken.ToUInt32():X8}");
                for (int ti = 0; ti < srcHost.MainModule.Types.Count; ti++)
                {
                    var st = srcHost.MainModule.Types[ti];
                    var dt = host.MainModule.Types[ti];
                    if (st.FullName != dt.FullName || st.MetadataToken.ToUInt32() != dt.MetadataToken.ToUInt32())
                        throw new Exception($"FAIL: TypeDef token mismatch at index {ti}: {st.FullName} vs {dt.FullName}!");
                    if (st.Fields.Count != dt.Fields.Count)
                        throw new Exception($"FAIL: Field count changed on {st.FullName}!");
                    for (int fi = 0; fi < st.Fields.Count; fi++)
                        if (st.Fields[fi].MetadataToken.ToUInt32() != dt.Fields[fi].MetadataToken.ToUInt32())
                            throw new Exception($"FAIL: FieldDef token shifted on {st.FullName}.{st.Fields[fi].Name}!");
                    if (st.Methods.Count != dt.Methods.Count)
                        throw new Exception($"FAIL: Method count changed on {st.FullName}!");
                    for (int mi = 0; mi < st.Methods.Count; mi++)
                        if (st.Methods[mi].MetadataToken.ToUInt32() != dt.Methods[mi].MetadataToken.ToUInt32())
                            throw new Exception($"FAIL: MethodDef token shifted on {st.FullName}::{st.Methods[mi].Name}!");
                }
                var appDel = host.MainModule.GetType("SDViOS.AppDelegate");
                if (appDel.Methods.First(m => m.Name == ".ctor").MetadataToken.ToUInt32() != 0x06000040u)
                    throw new Exception("FAIL: SDViOS.AppDelegate..ctor token is not 0x06000040!");

                if (host.MainModule.AssemblyReferences.Any(a => a.Name == "System.Private.CoreLib"))
                    throw new Exception("FAIL: Extraneous System.Private.CoreLib reference introduced in v3-host.dll!");
                var hRes = (EmbeddedResource)host.MainModule.Resources.First(r => r.Name == "SDViOS.Resources.0Harmony.dll");
                var tRes = (EmbeddedResource)host.MainModule.Resources.First(r => r.Name == "SDViOS.Resources.Mods.SDViOSTouchControls.SDViOSTouchControls.dll");
                if (!hRes.GetResourceData().SequenceEqual(File.ReadAllBytes(hPath)))
                    throw new Exception("FAIL: Embedded 0Harmony.dll mismatch in v3-host.dll!");
                if (!tRes.GetResourceData().SequenceEqual(File.ReadAllBytes(tPath)))
                    throw new Exception("FAIL: Embedded SDViOSTouchControls.dll mismatch in v3-host.dll!");
                Console.WriteLine($"  [OK] Verified 100% metadata token parity across all {srcHost.MainModule.Types.Count} original types in v3-host.dll (AppDelegate..ctor == 0x06000040)!");
                VerifyAssemblyVisibility(host, "v3-host.dll");
            }

            using (var srcMg = AssemblyDefinition.ReadAssembly(srcMgPath, MakeRp()))
            using (var mg = AssemblyDefinition.ReadAssembly(mgPath, MakeRp()))
            {
                VerifyExistingTokens(srcMg.MainModule, mg.MainModule);
                VerifyMonoGameCompatibility(mg.MainModule, srcMg.MainModule);
                var ogg = mg.MainModule.GetType("Microsoft.Xna.Framework.Audio.OggStreamSoundEffect");
                var oggCtor = ogg.Methods.First(m => m.Name == ".ctor");
                if (!oggCtor.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenOggDecoder::RegisterLazy") == true))
                    throw new Exception("FAIL: v3-monogame.dll OggStreamSoundEffect..ctor not wired to GardenOggDecoder.RegisterLazy!");
                var sei = mg.MainModule.GetType("Microsoft.Xna.Framework.Audio.SoundEffectInstance");
                var playM = sei.Methods.First(m => m.Name == "PlatformPlay");
                var pIns = playM.Body.Instructions;
                int ensureIdx = -1, reserveIdx = -1;
                for (int idx = 0; idx < pIns.Count; idx++)
                {
                    string op = pIns[idx].Operand?.ToString() ?? "";
                    if (ensureIdx < 0 && op.Contains("GardenOggDecoder::TrackAndEnsureLoaded")) ensureIdx = idx;
                    if (reserveIdx < 0 && op.Contains("OpenALSoundController::ReserveSource")) reserveIdx = idx;
                }
                if (ensureIdx < 0)
                    throw new Exception("FAIL: v3-monogame.dll SoundEffectInstance.PlatformPlay not wired to GardenOggDecoder.TrackAndEnsureLoaded!");
                if (reserveIdx >= 0 && ensureIdx > reserveIdx)
                    throw new Exception($"FAIL: TrackAndEnsureLoaded (idx={ensureIdx}) must run BEFORE ReserveSource (idx={reserveIdx}) in PlatformPlay!");
                var resumeM = sei.Methods.First(m => m.Name == "PlatformResume");
                if (!resumeM.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenOggDecoder::TrackAndEnsureLoaded") == true))
                    throw new Exception("FAIL: v3-monogame.dll SoundEffectInstance.PlatformResume not wired to GardenOggDecoder.TrackAndEnsureLoaded!");

                var se = mg.MainModule.GetType("Microsoft.Xna.Framework.Audio.SoundEffect");
                var fDur = se.Fields.First(f => f.Name == "_duration");
                if (fDur.IsPrivate)
                    throw new Exception("FAIL: v3-monogame.dll SoundEffect._duration is still Private (causes FieldAccessException on Mono)!");
                var mSeCtorS = se.Methods.First(m => m.Name == ".ctor" && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.IO.Stream");
                if (mSeCtorS.IsPrivate)
                    throw new Exception("FAIL: v3-monogame.dll SoundEffect..ctor(Stream) is still Private (causes MethodAccessException on Mono)!");
                foreach (var fs in se.Methods.Where(m => m.Name == "FromStream"))
                    if (!fs.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenOggDecoder::DecodeFromStream") == true))
                        throw new Exception($"FAIL: v3-monogame.dll {fs.FullName} not wired to GardenOggDecoder.DecodeFromStream!");
                var dec = mg.MainModule.GetType("Microsoft.Xna.Framework.Audio.GardenOggDecoder");
                var fLazy = dec.Fields.First(f => f.Name == "_lazyPaths");
                if (!fLazy.FieldType.FullName.Contains("ConditionalWeakTable"))
                    throw new Exception($"FAIL: v3-monogame.dll GardenOggDecoder._lazyPaths is not ConditionalWeakTable ({fLazy.FieldType.FullName})!");
                var mEnsure = dec.Methods.First(m => m.Name == "EnsureLoaded");
                if (!mEnsure.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("SoundEffectInstancePool::StopPooledInstances") == true))
                    throw new Exception("FAIL: v3-monogame.dll GardenOggDecoder.EnsureLoaded missing StopPooledInstances before LRU eviction!");
                if (!mEnsure.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenOggDecoder::StopTrackedInstances") == true))
                    throw new Exception("FAIL: v3-monogame.dll GardenOggDecoder.EnsureLoaded missing StopTrackedInstances before LRU eviction!");
                if (!mEnsure.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenOggDecoder::IsEffectActive") == true))
                    throw new Exception("FAIL: v3-monogame.dll GardenOggDecoder.EnsureLoaded missing IsEffectActive check (H13)!");
                var decPinvokes = dec.Methods.Where(m => m.IsPInvokeImpl).Select(m => m.PInvokeInfo.EntryPoint).ToHashSet();
                foreach (var ep in new[] { "sdv_decode_ogg_file", "sdv_decode_ogg_memory", "sdv_free_ogg_pcm", "sdv_probe_ogg_duration_sec" })
                    if (!decPinvokes.Contains(ep))
                        throw new Exception($"FAIL: v3-monogame.dll GardenOggDecoder missing P/Invoke {ep}!");
                for (int ti = 0; ti < srcMg.MainModule.Types.Count; ti++)
                {
                    var st = srcMg.MainModule.Types[ti];
                    var dt = mg.MainModule.Types[ti];
                    if (st.FullName != dt.FullName || st.MetadataToken.ToUInt32() != dt.MetadataToken.ToUInt32())
                        throw new Exception($"FAIL: MonoGame TypeDef token mismatch at index {ti}: {st.FullName} vs {dt.FullName}!");
                    if (st.Methods.Count != dt.Methods.Count)
                        throw new Exception($"FAIL: MonoGame method count changed on {st.FullName}!");
                    for (int mi = 0; mi < st.Methods.Count; mi++)
                        if (st.Methods[mi].MetadataToken.ToUInt32() != dt.Methods[mi].MetadataToken.ToUInt32())
                            throw new Exception($"FAIL: MonoGame MethodDef token shifted on {st.FullName}::{st.Methods[mi].Name}!");
                }
                Console.WriteLine($"  [OK] Verified 100% metadata token parity across all {srcMg.MainModule.Types.Count} original types in v3-monogame.dll!");
                VerifyAssemblyVisibility(mg, "v3-monogame.dll");
            }
            Console.WriteLine("[Verify] ALL 5 ASSEMBLIES PASSED STRICT IL, MONO VISIBILITY, TOKEN PARITY & RESOURCE INTEGRITY AUDIT!");
        }
    }
}
