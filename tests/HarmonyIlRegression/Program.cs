using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;

// Exercise the helpers actually emitted into MonoMod.Common by patch_harmony_v3.
// The fixture assemblies contain only synthetic IL; no game files are embedded here.
if (args.Length != 1) throw new ArgumentException("Pass the rebuilt v3-MonoMod.Common.dll path");
var generator = Assembly.LoadFrom(Path.GetFullPath(args[0])).GetType("MonoMod.Utils.DMDCecilGenerator", true)!;
var flags = BindingFlags.Static | BindingFlags.NonPublic;
var needsInt = generator.GetMethod("ConsumerNeedsInt32", flags)!;
var sanitize = generator.GetMethod("SanitizeMonoCompatIL", flags)!;
int failures = 0, passed = 0;
void Check(bool result, string name)
{
    Console.WriteLine((result ? "PASS " : "FAIL ") + name);
    if (result) passed++; else failures++;
}

using var module = ModuleDefinition.CreateModule("ArrayFixtures_" + Guid.NewGuid().ToString("N"), ModuleKind.Dll);
var type = new TypeDefinition("Fixtures", "Arrays", TypeAttributes.Public | TypeAttributes.Class, module.TypeSystem.Object);
module.Types.Add(type);

foreach (var (op, expected) in new[] {
    (OpCodes.Stelem_I1, true), (OpCodes.Stelem_I2, true), (OpCodes.Stelem_I4, true),
    (OpCodes.Stelem_I8, false), (OpCodes.Stelem_R4, false), (OpCodes.Stelem_R8, false),
    (OpCodes.Stelem_Ref, false) })
{
    var method = new MethodDefinition("Probe", MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Void);
    Check((bool)needsInt.Invoke(null, new object[] { method, Instruction.Create(op) })! == expected,
        "array consumer classification: " + op.Name);
}

// Both mixed operand orders, two precisions, arithmetic operations and integer consumers.
foreach (bool reversed in new[] { false, true })
foreach (var (name, element, store, load, expected) in new[] {
    ("Byte", module.TypeSystem.Byte, OpCodes.Stelem_I1, OpCodes.Ldelem_U1, 5.0),
    ("Short", module.TypeSystem.Int16, OpCodes.Stelem_I2, OpCodes.Ldelem_I2, 5.0),
    ("Int", module.TypeSystem.Int32, OpCodes.Stelem_I4, OpCodes.Ldelem_I4, 5.0),
    ("Float", module.TypeSystem.Single, OpCodes.Stelem_R4, OpCodes.Ldelem_R4, 5.5),
    ("Double", module.TypeSystem.Double, OpCodes.Stelem_R8, OpCodes.Ldelem_R8, 5.5) })
{
    var method = new MethodDefinition(name + (reversed ? "Reversed" : "Forward"),
        MethodAttributes.Public | MethodAttributes.Static, module.TypeSystem.Double);
    type.Methods.Add(method);
    var array = new VariableDefinition(new ArrayType(element));
    method.Body.Variables.Add(array);
    method.Body.InitLocals = true;
    var il = method.Body.GetILProcessor();
    il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Newarr, element); il.Emit(OpCodes.Stloc, array);
    il.Emit(OpCodes.Ldloc, array); il.Emit(OpCodes.Ldc_I4_0);
    void Float() { if (name == "Double") il.Emit(OpCodes.Ldc_R8, 2.75); else il.Emit(OpCodes.Ldc_R4, 2.75f); }
    if (reversed) { Float(); il.Emit(OpCodes.Ldc_I4_2); }
    else { il.Emit(OpCodes.Ldc_I4_2); Float(); }
    il.Emit(OpCodes.Mul); il.Emit(store);
    il.Emit(OpCodes.Ldloc, array); il.Emit(OpCodes.Ldc_I4_0); il.Emit(load);
    il.Emit(OpCodes.Conv_R8); il.Emit(OpCodes.Ret);
    sanitize.Invoke(null, new object[] { method });
    // Check the inserted conversion too: a permissive desktop JIT can otherwise hide bad store IL.
    Check(method.Body.Instructions.Any(i => i.OpCode == OpCodes.Conv_I4) == (expected == 5.0),
        "integer conversion only for integer array: " + method.Name);
}

// Never execute known-invalid IL in the host JIT: an integer array store with an
// unconverted float can corrupt memory on permissive runtimes instead of throwing.
if (failures != 0)
{
    Console.WriteLine($"{passed} passed; {failures} failure(s); execution skipped for invalid IL");
    return 1;
}
using var bytes = new MemoryStream();
module.Write(bytes);
var runtimeType = Assembly.Load(bytes.ToArray()).GetType("Fixtures.Arrays", true)!;
foreach (var method in runtimeType.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
{
    double expected = method.Name.StartsWith("Float") || method.Name.StartsWith("Double") ? 5.5 : 5.0;
    try { Check((double)method.Invoke(null, null)! == expected, "execute sanitized array math: " + method.Name); }
    catch (Exception e) { Check(false, "execute " + method.Name + ": " + e.GetBaseException().Message); }
}
Console.WriteLine($"{passed} passed; {failures} failure(s)");
return failures == 0 ? 0 : 1;
