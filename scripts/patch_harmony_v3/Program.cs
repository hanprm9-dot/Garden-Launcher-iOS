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

            string outMonoMod = Path.Combine(outDir, "v3-MonoMod.Common.dll");
            string outHarmony = Path.Combine(outDir, "v3-0Harmony.dll");
            string outTouch   = Path.Combine(outDir, "v3-touch.dll");
            string outHost    = Path.Combine(outDir, "v3-host.dll");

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

                // 3. Neutralize all dormant Harmony patches in v7-touch.dll -> v3-touch.dll
                string srcTouch = Path.Combine(cleanUiDir, "v7-touch.dll");
                PatchTouchControls(srcTouch, outTouch, tmpResolverDir, cleanUiDir);

                // 4. Update embedded 0Harmony.dll + SDViOSTouchControls.dll in v7-host.dll -> v3-host.dll
                string srcHost = Path.Combine(cleanUiDir, "v7-host.dll");
                PatchHostResources(srcHost, outHost, File.ReadAllBytes(outHarmony), File.ReadAllBytes(outTouch), tmpResolverDir, cleanUiDir);

                // 5. Strict post-patch verification of all 4 assemblies
                VerifyAll(outMonoMod, outHarmony, outTouch, outHost);
            }
            finally
            {
                try { Directory.Delete(tmpResolverDir, true); } catch { }
            }

            Console.WriteLine("[patch_harmony_v3] ALL 4 ASSEMBLIES PATCHED & VERIFIED SUCCESSFULLY!");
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
                var getValueRef = new MethodReference("get_Value", mod.ImportReference(typeof(IntPtr)), rmhType)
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
                Console.WriteLine("  - Patched DetourRuntimeILPlatform.GetFunctionPointer -> handle.Value (0% JIT safe).");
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

            // static string DetourBridge(MethodBase original, MethodBase replacement)
            var mDetourBridge = new MethodDefinition("DetourBridge", MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig, tString);
            mDetourBridge.Parameters.Add(new ParameterDefinition("original", ParameterAttributes.None, tMethodBase));
            mDetourBridge.Parameters.Add(new ParameterDefinition("replacement", ParameterAttributes.None, tMethodBase));
            {
                var vOrig = new VariableDefinition(tIntPtr);
                var vRepl = new VariableDefinition(tIntPtr);
                var vRc = new VariableDefinition(tInt32);
                var vRes = new VariableDefinition(tString);
                mDetourBridge.Body.Variables.Add(vOrig);
                mDetourBridge.Body.Variables.Add(vRepl);
                mDetourBridge.Body.Variables.Add(vRc);
                mDetourBridge.Body.Variables.Add(vRes);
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

                // return "GardenHarmony native detour failed (code=" + rc.ToString() + ")";
                il.Append(lblRcGeneric);
                il.Emit(OpCodes.Ldloca, vRc);
                il.Emit(OpCodes.Call, mInt32ToString);
                il.Emit(OpCodes.Call, mStringConcat2);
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
            Console.WriteLine("  - Wired HarmonyLib.Memory.DetourMethod -> GardenHarmonyBridge.DetourBridge (__Internal sdv_harmony_detour).");

            // 2c. Patch HarmonyLib.PatchFunctions.UpdateWrapper:
            //     1) If Safe Mode disabled -> return GetSafePlaceholder(original) (0 CPU/RAM overhead!)
            //     2) If all 4 patch arrays are empty (full Unpatch!) -> TryUndetour(original) & return GetSafePlaceholder(original)
            var pf = mod.GetType("HarmonyLib.PatchFunctions") ?? throw new Exception("Missing PatchFunctions");
            var updWrap = pf.Methods.First(m => m.Name == "UpdateWrapper");
            var piType = mod.GetType("HarmonyLib.PatchInfo") ?? throw new Exception("Missing PatchInfo");
            var fPref = piType.Fields.First(f => f.Name == "prefixes");
            var fPost = piType.Fields.First(f => f.Name == "postfixes");
            var fTran = piType.Fields.First(f => f.Name == "transpilers");
            var fFin  = piType.Fields.First(f => f.Name == "finalizers");
            {
                var il = updWrap.Body.GetILProcessor();
                var origFirst = updWrap.Body.Instructions[0];

                var insList = new List<Instruction>();
                var lblContinue = origFirst;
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
                insList.Add(il.Create(OpCodes.Brfalse, lblContinue));
                foreach (var f in new[] { fPref, fPost, fTran, fFin })
                {
                    insList.Add(il.Create(OpCodes.Ldarg_1));
                    insList.Add(il.Create(OpCodes.Ldfld, f));
                    insList.Add(il.Create(OpCodes.Brfalse, lblContinue));
                    insList.Add(il.Create(OpCodes.Ldarg_1));
                    insList.Add(il.Create(OpCodes.Ldfld, f));
                    insList.Add(il.Create(OpCodes.Ldlen));
                    insList.Add(il.Create(OpCodes.Conv_I4));
                    insList.Add(il.Create(OpCodes.Brtrue, lblContinue));
                }
                insList.Add(il.Create(OpCodes.Ldarg_0));
                insList.Add(il.Create(OpCodes.Call, mTryUndetour));
                insList.Add(il.Create(OpCodes.Ldarg_0));
                insList.Add(il.Create(OpCodes.Call, mGetPlaceholder));
                insList.Add(il.Create(OpCodes.Ret));

                foreach (var instr in insList)
                    il.InsertBefore(origFirst, instr);
            }
            Console.WriteLine("  - Patched HarmonyLib.PatchFunctions.UpdateWrapper (Safe Mode zero-cost bypass + native Unpatch restore).");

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

            // 3a. Replace pure-Harmony methods with clean ret
            ReplaceWithRet(me.Methods.First(m => m.Name == "ApplyHarmonyPatches"));
            ReplaceWithRet(me.Methods.First(m => m.Name == "PatchClientBounds"));
            ReplaceWithRet(dml.Methods.First(m => m.Name == "ApplyHarmonyPatches"));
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
                Console.WriteLine("  - Skipped Harmony detour block in ConfigureBufferedEngineLogger (kept AutoFlush = false).");
            }

            asm.Write(outPath);
            Console.WriteLine($"  [OK] Wrote {outPath} ({new FileInfo(outPath).Length} B)");
        }

        private static void PatchHostResources(string srcHost, string outHost, byte[] v3HarmonyBytes, byte[] v3TouchBytes, params string[] searchDirs)
        {
            Console.WriteLine("[4/4] Updating embedded resources in v7-host.dll -> v3-host.dll...");
            var rp = new ReaderParameters { AssemblyResolver = MakeResolver(searchDirs) };
            using var asm = AssemblyDefinition.ReadAssembly(srcHost, rp);
            var res = asm.MainModule.Resources;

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

        private static void ReplaceWithRet(MethodDefinition m)
        {
            m.Body.ExceptionHandlers.Clear();
            m.Body.Variables.Clear();
            m.Body.Instructions.Clear();
            m.Body.GetILProcessor().Emit(OpCodes.Ret);
        }

        private static void VerifyAll(string mmPath, string hPath, string tPath, string hostPath)
        {
            Console.WriteLine("[Verify] Auditing all 4 patched DLLs...");
            using (var mm = AssemblyDefinition.ReadAssembly(mmPath))
            {
                var ilPlat = mm.MainModule.GetType("MonoMod.RuntimeDetour.Platforms.DetourRuntimeILPlatform");
                var ctor = ilPlat.Methods.First(m => m.Name == ".ctor");
                if (ctor.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("Selftest") == true))
                    throw new Exception("FAIL: DetourRuntimeILPlatform..ctor still calls Selftest!");
                var monoPlat = mm.MainModule.GetType("MonoMod.RuntimeDetour.Platforms.DetourRuntimeMonoPlatform");
                var cctor = monoPlat.Methods.First(m => m.Name == ".cctor");
                if (!cctor.Body.Instructions.Any(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == "_mhandle"))
                    throw new Exception("FAIL: DetourRuntimeMonoPlatform..cctor missing _mhandle!");
            }

            using (var h = AssemblyDefinition.ReadAssembly(hPath))
            {
                var bridge = h.MainModule.GetType("HarmonyLib.GardenHarmonyBridge")
                    ?? throw new Exception("FAIL: Missing HarmonyLib.GardenHarmonyBridge!");
                var pinvokes = bridge.Methods.Where(m => m.IsPInvokeImpl).Select(m => m.PInvokeInfo.EntryPoint).ToHashSet();
                foreach (var ep in new[] { "sdv_harmony_detour", "sdv_harmony_undetour", "sdv_harmony_is_enabled" })
                    if (!pinvokes.Contains(ep))
                        throw new Exception($"FAIL: Missing P/Invoke {ep}!");
                var dm = h.MainModule.GetType("HarmonyLib.Memory").Methods.First(m => m.Name == "DetourMethod");
                if (!dm.Body.Instructions.Any(i => i.Operand?.ToString()?.Contains("GardenHarmonyBridge::DetourBridge") == true))
                    throw new Exception("FAIL: Memory.DetourMethod not wired to GardenHarmonyBridge!");
                // Ensure zero extraneous System.Private.CoreLib reference was introduced
                if (h.MainModule.AssemblyReferences.Any(a => a.Name == "System.Private.CoreLib"))
                    throw new Exception("FAIL: Extraneous System.Private.CoreLib reference introduced in v3-0Harmony.dll!");
            }

            using (var t = AssemblyDefinition.ReadAssembly(tPath))
            {
                var me = t.MainModule.GetType("SDViOSTouchControls.ModEntry");
                if (me.Methods.First(m => m.Name == "ApplyHarmonyPatches").Body.Instructions.Count != 1)
                    throw new Exception("FAIL: v3-touch.dll ApplyHarmonyPatches not neutralized!");
                if (me.Methods.First(m => m.Name == "PatchClientBounds").Body.Instructions.Count != 1)
                    throw new Exception("FAIL: v3-touch.dll PatchClientBounds not neutralized!");
                var dml = t.MainModule.GetType("SDViOSTouchControls.DeferredMapLoader");
                if (dml.Methods.First(m => m.Name == "ApplyHarmonyPatches").Body.Instructions.Count != 1)
                    throw new Exception("FAIL: v3-touch.dll DeferredMapLoader.ApplyHarmonyPatches not neutralized!");
            }

            using (var host = AssemblyDefinition.ReadAssembly(hostPath))
            {
                var hRes = (EmbeddedResource)host.MainModule.Resources.First(r => r.Name == "SDViOS.Resources.0Harmony.dll");
                var tRes = (EmbeddedResource)host.MainModule.Resources.First(r => r.Name == "SDViOS.Resources.Mods.SDViOSTouchControls.SDViOSTouchControls.dll");
                if (!hRes.GetResourceData().SequenceEqual(File.ReadAllBytes(hPath)))
                    throw new Exception("FAIL: Embedded 0Harmony.dll mismatch in v3-host.dll!");
                if (!tRes.GetResourceData().SequenceEqual(File.ReadAllBytes(tPath)))
                    throw new Exception("FAIL: Embedded SDViOSTouchControls.dll mismatch in v3-host.dll!");
            }
            Console.WriteLine("[Verify] ALL 4 ASSEMBLIES PASSED STRICT IL & RESOURCE INTEGRITY AUDIT!");
        }
    }
}
