"""Build the Real ARM64 Mono JIT edition of Garden Launcher (iOS / iPadOS 16–27+, A10–A19 & M1–M4).

Universal All-iPhone / All-iPad Architecture (iOS 16–27+):
  1. 5-Tier Startup Hardware Probe (sigsetjmp-guarded, zero unhandled SIGTRAP):
       - Mode 5: iOS 26 / iOS 27 TXM Mirrored Pool (JIT26PrepareRegion brk #0xf00d + vm_remap RW mirror + JIT26Detach)
                 with auto-bundled universal.js & LiveContainer LCAppInfo.plist auto-configuration
       - Mode 1: MAP_JIT RWX + Apple Silicon APRR/SPRR (pthread_jit_write_protect_np with per-thread nesting + demand fallback)
       - Mode 2: Direct RWX (no MAP_JIT)
       - Mode 3: Strict W^X Per-16KB-Page Demand Engine (verified 2-cycle RW <-> RX via SIGBUS/SIGSEGV + ESR_EL1) for iOS 17–18.7
       - Mode 4: iOS 26+ Non-TXM Mirrored RX/RW Dual-Mapping (mmap PROT_READ|PROT_EXEC + vm_remap RW mirror, 0 script needed)
  2. Dual-Mapped Mirror Write Bridge (for Modes 4 & 5):
       - Fast-path bulk write redirects (_memcpy/_memmove/_memset -> _jmcpy0/_jmmov00/_jmset0 in Mono JIT codegen objects)
       - Universal ARM64 Store Instruction Redirector in SIGBUS/SIGSEGV handler (STR/STUR/STP/STNP int+SIMD, STLR, STXR, DC ZVA)
  3. Hardware-Exact ARM64 SIGILL ISA Emulator (0 overhead on A13–A19 / M1–M4; full support on A10–A12):
       - EOR3 / BCAX (ARMv8.2-SHA3)
       - UDOT / SDOT vector & indexed (ARMv8.2-DotProd)
       - CAS* / LDADD* / LDCLR* / LDEOR* / LDSET* / SWP* (ARMv8.1-LSE)
  4. Hidden Static ICU (-load_hidden on libicui18n/libicuuc/libicudata) so zero C++ weak_def symbols collide with iOS libicucore.A.dylib.
  5. Native UIKit StikDebug/LiveContainer guide screen (landscape-locked, bilingual EN/VI, 1-tap StikDebug URL + live re-check).
"""
import hashlib
import os
import plistlib
import shutil
import struct
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
TEMP = Path(os.environ.get("TEMP", tempfile.gettempdir()))
PROBE = Path(os.environ.get("GARDEN_JIT_ROOT", str(TEMP / "jit-probe")))
LIBS = PROBE / "libs"
WORK = PROBE / "build_jit"
WORK.mkdir(parents=True, exist_ok=True)

BUILD_TOOLS = Path(os.environ.get("GARDEN_IOS_TOOLS", str(TEMP / "sv-ios-build")))
IS_WIN = (os.name == "nt")
ZIG = Path(os.environ.get("GARDEN_IOS_ZIG", str(BUILD_TOOLS / "zig17" / "ziglang" / ("zig.exe" if IS_WIN else "zig"))))
CC_OVERRIDE = os.environ.get("GARDEN_IOS_CC", "")
if CC_OVERRIDE:
    CC_CMD_PREFIX = [CC_OVERRIDE]
    CC_TARGET = "arm64-apple-ios16.0"
elif ZIG.is_file() and os.access(ZIG, os.X_OK):
    CC_CMD_PREFIX = [str(ZIG), "cc"]
    CC_TARGET = "aarch64-ios.16.0-none"
else:
    CC_CMD_PREFIX = [shutil.which("clang") or "clang"]
    CC_TARGET = "arm64-apple-ios16.0"

LLD_DEFAULT = BUILD_TOOLS / "lld23" / "ld64.lld.exe" if IS_WIN else Path(shutil.which("ld64.lld") or "ld64.lld")
LLD = Path(os.environ.get("GARDEN_IOS_LLD", str(LLD_DEFAULT)))
SDK = Path(os.environ.get("GARDEN_IOS_SDK", str(BUILD_TOOLS / "sdkrepo" / "iPhoneOS16.5.sdk")))
ZSIGN_DEFAULT = BUILD_TOOLS / "zsign.exe" if IS_WIN else Path(shutil.which("zsign") or "zsign")
ZSIGN = Path(os.environ.get("GARDEN_ZSIGN", str(ZSIGN_DEFAULT)))
SEC_HDR = Path(os.environ.get("GARDEN_BUG_REPORT_HDR", str(TEMP / "sdv_bug_report_local.h")))

BASE_IPA = Path(os.environ.get("GARDEN_BASE_IPA", str(REPO.parent / "SVE-iOS" / "Stardew-Valley-Base-Clean-UI.ipa")))
CLEAN_UI = Path(os.environ.get("GARDEN_CLEAN_UI_DIR", str(TEMP / "sdv-clean-ui")))
HOST_DLL = CLEAN_UI / "v3-host.dll"
TCH_DLL = CLEAN_UI / "v3-touch.dll"
HARM_DLL = CLEAN_UI / "v3-0Harmony.dll"
MM_DLL = CLEAN_UI / "v3-MonoMod.Common.dll"
MG_DLL = CLEAN_UI / "v3-monogame.dll"
LID_DLL = CLEAN_UI / "Lidgren.Network.dll"
OUT_DIR = Path(os.environ.get("GARDEN_JIT_OUT_DIR", str(REPO.parent / "Release-v3.0.11")))
OUT_DIR.mkdir(parents=True, exist_ok=True)
OUT_IPA = OUT_DIR / "Garden-Launcher-3.0.11-JIT-iOS16-27.ipa"

# Official StikDebug / StikJIT universal.js protocol for iOS 26 / iOS 27 TXM devices
JIT_SRC_DIR = Path(__file__).resolve().parent / 'jit'
UNIVERSAL_JS = (JIT_SRC_DIR / 'universal.js').read_text(encoding='utf-8')


def patch_macho_obj_platform_to_ios(buf: bytearray, min_ios=(14, 0, 0), sdk_ver=(16, 5, 0)) -> int:
    if len(buf) < 32 or buf[:4] != bytes.fromhex("cffaedfe"):
        return 0
    ncmds = struct.unpack_from("<I", buf, 16)[0]
    pos = 32
    patched = 0
    minos_u = (min_ios[0] << 16) | (min_ios[1] << 8) | min_ios[2]
    sdk_u = (sdk_ver[0] << 16) | (sdk_ver[1] << 8) | sdk_ver[2]
    for _ in range(ncmds):
        if pos + 8 > len(buf):
            break
        cmd, sz = struct.unpack_from("<II", buf, pos)
        if cmd == 0x32 and sz >= 24:
            plat = struct.unpack_from("<I", buf, pos + 8)[0]
            if plat != 2:
                struct.pack_into("<III", buf, pos + 8, 2, minos_u, sdk_u)
                patched += 1
        pos += sz
    return patched


def rename_macho_sym(buf: bytearray, old_sym: bytes, new_sym: bytes, only_undef: bool = False, optional: bool = False, allow_append: bool = False) -> int:
    """Suffix-safe symbol rename inside a Mach-O object's LC_SYMTAB string table.
    When allow_append=True and a symbol is suffix-shared with no free slack, appends to the end-of-file string table."""
    if len(buf) < 32 or buf[:4] != bytes.fromhex("cffaedfe"):
        return 0
    ncmds = struct.unpack_from("<I", buf, 16)[0]
    pos = 32
    symtab_cmd_pos = -1
    symoff = nsyms = stroff = strsize = 0
    for _ in range(ncmds):
        cmd, sz = struct.unpack_from("<II", buf, pos)
        if cmd == 2:
            symtab_cmd_pos = pos
            symoff, nsyms, stroff, strsize = struct.unpack_from("<4I", buf, pos + 8)
        pos += sz
    if not stroff or symtab_cmd_pos < 0:
        return 0
    count = 0
    for i in range(nsyms):
        strx, nt, ns, nd, nv = struct.unpack_from("<IBBHQ", buf, symoff + i * 16)
        if nt & 0xE0:
            continue
        if only_undef and (nt & 0x0E) != 0:
            continue
        start = stroff + strx
        end = buf.index(b"\0", start)
        if bytes(buf[start:end]) != old_sym:
            continue
        # Detect Mach-O string-table suffix sharing (e.g. _mprotect sharing the tail of _mono_mprotect!)
        is_suffix_shared = (strx > 0 and buf[start - 1] != 0)
        if not is_suffix_shared and len(new_sym) == len(old_sym):
            buf[start:end] = new_sym
            count += 1
        else:
            need = len(new_sym) + 1
            used = bytearray(strsize)
            for j in range(nsyms):
                j_strx = struct.unpack_from("<I", buf, symoff + j * 16)[0]
                j_end = buf.index(b"\0", stroff + j_strx) - stroff
                for k in range(j_strx, min(j_end + 1, strsize)):
                    used[k] = 1
            placed = False
            run_start = -1
            for k in range(1, strsize):
                if used[k] == 0:
                    if run_start < 0:
                        run_start = k
                    if (k - run_start + 1) >= need:
                        buf[stroff + run_start : stroff + run_start + len(new_sym)] = new_sym
                        buf[stroff + run_start + len(new_sym)] = 0
                        struct.pack_into("<I", buf, symoff + i * 16, run_start)
                        placed = True
                        count += 1
                        break
                else:
                    run_start = -1
            if not placed and allow_append and (stroff + strsize == len(buf)):
                new_strx = strsize
                chunk = new_sym + b"\0"
                pad = (8 - ((len(buf) + len(chunk)) & 7)) & 7
                buf.extend(chunk + (b"\0" * pad))
                strsize += len(chunk) + pad
                struct.pack_into("<I", buf, symtab_cmd_pos + 20, strsize)
                struct.pack_into("<I", buf, symoff + i * 16, new_strx)
                placed = True
                count += 1
            if not placed:
                if optional:
                    continue
                raise RuntimeError(f"No {need}-byte unused strtab slack for suffix-shared symbol {old_sym!r} -> {new_sym!r}")
    return count


MONO_BULK_WRITE_OBJS = {
    "mono-codeman.c.o",
    "mini.c.o",
    "mini-runtime.c.o",
    "method-to-ir.c.o",
    "jit-icalls.c.o",
    "jit-info.c.o",
    "marshal.c.o",
    "marshal-lightweight.c.o",
    "method-builder-ilgen.c.o",
    "aot-runtime.c.o",
    "aot-compiler.c.o",
    "mini-codegen.c.o",
    "mini-trampolines.c.o",
    "mini-exceptions.c.o",
    "mini-generic-sharing.c.o",
    "mini-arm64.c.o",
    "exceptions-arm64.c.o",
    "mach-support-arm64.c.o",
    "tramp-arm64.c.o",
    "mini-arm64-gsharedvt.c.o",
    "tramp-arm64-gsharedvt.c.o",
}


def convert_maccat_archive_to_ios(src_ar: Path, dst_ar: Path) -> None:
    src = src_ar.read_bytes()
    assert src[:8] == b"!<arch>\n"
    out = bytearray(b"!<arch>\n")
    pos = 8
    total_objs = 0
    total_patched = 0
    renames = 0
    bulk_renames = 0
    access_hooks = 0
    offset_map = {}
    symdef_spans = []
    while pos + 60 <= len(src):
        old_member_off = pos
        new_member_off = len(out)
        offset_map[old_member_off] = new_member_off

        hdr = bytearray(src[pos : pos + 60])
        raw_name = hdr[:16].decode("ascii", "ignore").strip()
        size = int(hdr[48:58].decode("ascii", "ignore").strip())
        body_start = pos + 60
        obj_start = body_start
        name_prefix = b""
        name = raw_name
        if raw_name.startswith("#1/"):
            nlen = int(raw_name[3:])
            name_prefix = src[body_start : body_start + nlen]
            name = name_prefix.rstrip(b"\0").decode("ascii", "ignore")
            obj_start += nlen
        obj_end = body_start + size

        if name.startswith("__.SYMDEF"):
            sub = bytearray(src[obj_start:obj_end])
            for old_s, new_s in (
                (b"_mono_codeman_enable_write\0", b"_mono_codeman_enable_writ0\0"),
                (b"_mono_codeman_disable_write\0", b"_mono_codeman_disable_writ0\0"),
            ):
                idx = sub.find(old_s)
                if idx >= 0:
                    sub[idx : idx + len(new_s)] = new_s
                    renames += 1
            symdef_spans.append((new_member_off + 60 + len(name_prefix), len(sub)))
        elif obj_end - obj_start >= 32 and src[obj_start : obj_start + 4] == bytes.fromhex("cffaedfe"):
            total_objs += 1
            sub = bytearray(src[obj_start:obj_end])
            n = patch_macho_obj_platform_to_ios(sub)
            if n:
                total_patched += 1
            if name == "mono-mmap.c.o":
                renames += rename_macho_sym(sub, b"_mmap", b"_jmmp")
                renames += rename_macho_sym(sub, b"_munmap", b"_jmunmp")
                renames += rename_macho_sym(sub, b"_mprotect", b"_jmpr")
            elif name == "mono-codeman.c.o":
                renames += rename_macho_sym(sub, b"_mono_codeman_enable_write", b"_mono_codeman_enable_writ0")
                renames += rename_macho_sym(sub, b"_mono_codeman_disable_write", b"_mono_codeman_disable_writ0")
            elif name in ("mini-posix.c.o", "mini-exceptions.c.o"):
                renames += rename_macho_sym(sub, b"_sigaction", b"_jsigacton")
            if name in ("method-to-ir.c.o", "transform.c.o"):
                # v3.0.1: Redirect visibility checks for Harmony DMDASM / skip_visibility methods
                # (fixes Mono 8.0.33 class.c _can_access_member Family/protected bug on 19+ Stardew methods!)
                access_hooks += rename_macho_sym(
                    sub, b"_mono_method_can_access_field", b"_sdv_jit_can_access_field",
                    only_undef=True, allow_append=True,
                )
                access_hooks += rename_macho_sym(
                    sub, b"_mono_method_can_access_method", b"_sdv_jit_can_access_method",
                    only_undef=True, allow_append=True,
                )
            if name in MONO_BULK_WRITE_OBJS:
                for old_s, new_s in (
                    (b"_memcpy", b"_jmcpy0"),
                    (b"_memmove", b"_jmmov00"),
                    (b"_memset", b"_jmset0"),
                    (b"_bzero", b"_jbzer0"),
                    (b"_memset_pattern16", b"_jmset_pattern160"),
                    (b"___memcpy_chk", b"_jmcpy_chk000"),
                    (b"___memmove_chk", b"_jmmov_chk0000"),
                    (b"___memset_chk", b"_jmset_chk000"),
                ):
                    bulk_renames += rename_macho_sym(sub, old_s, new_s, only_undef=True, optional=True, allow_append=True)
        else:
            sub = bytearray(src[obj_start:obj_end])

        member_body = name_prefix + sub
        hdr[48:58] = f"{len(member_body):<10d}".encode("ascii")
        out.extend(hdr)
        out.extend(member_body)
        if len(member_body) & 1:
            out.append(0x0A)
        pos = obj_end + (size & 1)

    # Relocate BSD ranlib member offsets in __.SYMDEF if any .o grew via string-table append
    for sd_off, sd_len in symdef_spans:
        if sd_len >= 4:
            ranlib_bytes = struct.unpack_from("<I", out, sd_off)[0]
            num_entries = ranlib_bytes // 8
            for k in range(num_entries):
                eoff = sd_off + 4 + k * 8
                r_strx, r_off = struct.unpack_from("<II", out, eoff)
                if r_off in offset_map:
                    struct.pack_into("<I", out, eoff + 4, offset_map[r_off])

    assert renames >= 9, f"Expected >=9 W^X symbol renames, got {renames}"
    assert access_hooks == 4, f"Expected 4 Harmony visibility hooks (method-to-ir + transform), got {access_hooks}"
    dst_ar.write_bytes(out)
    print(f"[OK] Converted {src_ar.name} -> {dst_ar.name}: {total_patched}/{total_objs} .o to iOS platform=2, {renames} W^X hooks, {bulk_renames} TXM bulk-write hooks, {access_hooks} Harmony visibility hooks")


def verify_no_icu_weak_leaks(exe_path: Path) -> None:
    buf = exe_path.read_bytes()
    nc = struct.unpack_from("<I", buf, 16)[0]
    p = 32
    symoff = nsyms = stroff = 0
    for _ in range(nc):
        cmd, sz = struct.unpack_from("<II", buf, p)
        if cmd == 2:
            symoff, nsyms, stroff, _ = struct.unpack_from("<4I", buf, p + 8)
        p += sz
    icu_ext = 0
    weak_defs = []
    for i in range(nsyms):
        strx, nt, ns, nd, nv = struct.unpack_from("<IBBHQ", buf, symoff + i * 16)
        if nt & 1:
            end = buf.index(b"\0", stroff + strx)
            nm = buf[stroff + strx : end].decode("ascii", "ignore")
            if nd & 0x0080:
                weak_defs.append(nm)
            if "_ZN3icu" in nm or "_ZNK3icu" in nm or "_ZNO3icu" in nm or "_ZNKR3icu" in nm:
                icu_ext += 1
    assert icu_ext == 0, f"ICU C++ symbols leaked into dyld namespace ({icu_ext})!"
    print(f"[OK] Verified 0 exported C++ ICU symbols (N_WEAK_DEF={len(weak_defs)}: {weak_defs[:5]})")


MAIN_JIT_M = (JIT_SRC_DIR / 'main_jit.m').read_text(encoding='utf-8')


def main():
    jit_mono_a = WORK / "libmonosgen-2.0-ios-jit.a"
    convert_maccat_archive_to_ios(LIBS / "maccat" / "libmonosgen-2.0.a", jit_mono_a)

    skia_fw = WORK / "Frameworks" / "libSkiaSharp.framework"
    skia_fw.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(BASE_IPA) as z:
        (skia_fw / "libSkiaSharp").write_bytes(z.read("Payload/SDViOS.app/Frameworks/libSkiaSharp.framework/libSkiaSharp"))

    main_m = WORK / "main_jit.m"
    main_m.write_text(MAIN_JIT_M, encoding="utf-8")

    # 1. Compile main_jit.m (strict ARMv8.0 target so SIGILL emulator itself never uses LSE/SHA3/DotProd)
    main_o = WORK / "main_jit.o"
    is_zig_cc = (len(CC_CMD_PREFIX) >= 2 and CC_CMD_PREFIX[1] == "cc")
    sdk_isystem = ["-isystem", str(SDK / "usr" / "include")] if is_zig_cc else []
    # Zig parses CPU/features itself and rejects Clang's -march=armv8-a+nolse.
    # Keep ALL native objects on the ARMv8.0 baseline, including Embedded and Vorbis.
    baseline_isa = ["-mcpu=generic"] if is_zig_cc else ["-march=armv8-a+nolse"]
    baseline_isa += ["-mno-outline-atomics"]
    cc_cmd = [
        *CC_CMD_PREFIX, "-c", str(main_m),
        "-ObjC", "-fobjc-arc", "-O2", "-Wall", "-Wextra",
        "-Wno-unused-parameter", "-Wno-nullability-completeness",
        "-target", CC_TARGET,
        *baseline_isa,
        "-miphoneos-version-min=16.0",
        "-isysroot", str(SDK),
        *sdk_isystem,
        "-iframework", str(SDK / "System" / "Library" / "Frameworks"),
        "-I", str(LIBS / "mios"),
        "-I", str(LIBS / "maccat" / "include" / "mono-2.0"),
        "-o", str(main_o),
    ]
    print("=== Compiling main_jit.m ===")
    r = subprocess.run(cc_cmd, capture_output=True, text=True)
    if r.stdout: print(r.stdout)
    if r.stderr: print(r.stderr)
    if r.returncode != 0:
        raise RuntimeError(f"main_jit.m compile failed ({r.returncode})")
    print(f"[OK] Compiled {main_o.name} ({main_o.stat().st_size} B)")

    # 2. Link SDViOS_JIT executable (with -load_hidden on ICU libs so 0 weak C++ symbols collide with iOS libicucore!)
    ios_mono = LIBS / "ios_mono"
    mios = LIBS / "mios"
    sdk_extra = PROBE / "sdk_extra"
    if (sdk_extra / "usr" / "lib" / "libiconv.2.tbd").is_file():
        shutil.copy2(sdk_extra / "usr" / "lib" / "libiconv.2.tbd", sdk_extra / "usr" / "lib" / "libiconv.tbd")
    out_exe = WORK / "SDViOS_JIT"

    ld_cmd = [
        str(LLD),
        "-execute", "-arch", "arm64",
        "-platform_version", "ios", "16.0", "16.5",
        "-syslibroot", str(SDK),
        "-F", str(SDK / "System" / "Library" / "Frameworks"),
        "-F", str(sdk_extra / "System" / "Library" / "Frameworks"),
        "-F", str(WORK / "Frameworks"),
        "-L", str(SDK / "usr" / "lib"),
        "-L", str(sdk_extra / "usr" / "lib"),
        "-rpath", "@executable_path/Frameworks",
        "-headerpad", "0x2000",
        "-export_dynamic",
        "-fixup_chains",
        str(main_o),
        "-force_load", str(mios / "Microsoft.iOS.registrar.a"),
        "-force_load", str(mios / "libxamarin-dotnet.a"),
        str(jit_mono_a),
        str(ios_mono / "libmono-component-marshal-ilgen-static.a"),
        str(ios_mono / "libmono-component-debugger-stub-static.a"),
        str(ios_mono / "libmono-component-hot_reload-stub-static.a"),
        str(ios_mono / "libmono-component-diagnostics_tracing-stub-static.a"),
        "-force_load", str(ios_mono / "libSystem.Native.a"),
        "-force_load", str(ios_mono / "libSystem.Globalization.Native.a"),
        "-force_load", str(ios_mono / "libSystem.IO.Compression.Native.a"),
        "-force_load", str(ios_mono / "libSystem.Net.Security.Native.a"),
        "-force_load", str(ios_mono / "libSystem.Security.Cryptography.Native.Apple.a"),
        "-load_hidden", str(ios_mono / "libicui18n.a"),
        "-load_hidden", str(ios_mono / "libicuuc.a"),
        "-load_hidden", str(ios_mono / "libicudata.a"),
        "-framework", "Foundation", "-framework", "CoreFoundation", "-framework", "UIKit",
        "-framework", "CoreGraphics", "-framework", "QuartzCore", "-framework", "Metal",
        "-framework", "OpenGLES", "-framework", "OpenAL", "-framework", "AudioToolbox",
        "-framework", "AVFoundation", "-framework", "GameController", "-framework", "Security",
        "-framework", "CFNetwork", "-framework", "SystemConfiguration",
        "-weak_framework", "CoreImage", "-weak_framework", "GSS", "-weak_framework", "CoreHaptics",
        "-weak_framework", "CoreText", "-weak_framework", "CoreVideo", "-weak_framework", "CoreMedia",
        "-framework", "libSkiaSharp",
        "-lobjc", "-lc++", "-lz", "-lcompression", "-lSystem",
        "-o", str(out_exe),
    ]
    print("=== Linking SDViOS_JIT (Universal ARM64 Mono JIT iOS 16–27+!) ===")
    r2 = subprocess.run(ld_cmd, capture_output=True, text=True)
    if r2.stdout: print(r2.stdout)
    if r2.stderr: print(r2.stderr)
    if r2.returncode != 0:
        raise RuntimeError(f"SDViOS_JIT link failed ({r2.returncode})")
    verify_no_icu_weak_leaks(out_exe)
    print(f"[SUCCESS] LINKED REAL ARM64 JIT EXECUTABLE: {out_exe} ({out_exe.stat().st_size/(1024*1024):.2f} MB)!")

    # 3. Compile unified ModGarden Embedded.m directly (runtime-aware of GARDEN_JIT_BUILD/ACTIVE/MODE!)
    mod_dir = REPO / "ModGarden"
    emb_o = WORK / "Embedded_jit_v307.o"
    cc_emb = [
        *CC_CMD_PREFIX, "-c", str(mod_dir / "Embedded.m"),
        "-ObjC", "-fobjc-arc", "-O2", "-Wall", "-Wextra", "-Wunguarded-availability-new",
        "-Wno-unused-parameter", "-Wno-nullability-completeness",
        "-isysroot", str(SDK), *sdk_isystem,
        "-iframework", str(SDK / "System" / "Library" / "Frameworks"),
        "-I", str(mod_dir), "-I", str(mod_dir / "vendor"),
        "-target", CC_TARGET, *baseline_isa, "-miphoneos-version-min=16.0",
        "-o", str(emb_o),
    ]
    if SEC_HDR.is_file():
        cc_emb.extend(["-include", str(SEC_HDR)])
    r3 = subprocess.run(cc_emb, capture_output=True, text=True)
    if r3.stdout: print(r3.stdout)
    if r3.stderr: print(r3.stderr)
    if r3.returncode != 0:
        raise RuntimeError(f"Embedded.m JIT compile failed ({r3.returncode})")

    stb_o = WORK / "stb_vorbis_jit.o"
    cc_stb = [
        *CC_CMD_PREFIX, "-x", "c", "-c", str(mod_dir / "vendor" / "stb_vorbis.c"),
        "-O2", "-Wno-unused-function", "-Wno-unused-variable", "-Wno-sign-compare",
        "-Wno-implicit-function-declaration", "-Wno-parentheses",
        "-isysroot", str(SDK), *sdk_isystem,
        "-target", CC_TARGET, *baseline_isa, "-miphoneos-version-min=16.0",
        "-o", str(stb_o),
    ]
    r3b = subprocess.run(cc_stb, capture_output=True, text=True)
    if r3b.returncode != 0:
        if r3b.stderr: print(r3b.stderr)
        raise RuntimeError(f"stb_vorbis.c JIT compile failed ({r3b.returncode})")

    # Build the checked-in miniz source with this toolchain too. A cached object
    # from a previous machine can be absent, stale, or target the wrong platform.
    miniz_o = WORK / "miniz.o"
    cc_miniz = [
        *CC_CMD_PREFIX, "-x", "c", "-c", str(mod_dir / "vendor" / "miniz.c"),
        "-O2", "-isysroot", str(SDK), *sdk_isystem,
        "-target", CC_TARGET, *baseline_isa, "-miphoneos-version-min=16.0",
        "-o", str(miniz_o),
    ]
    r_miniz = subprocess.run(cc_miniz, capture_output=True, text=True)
    if r_miniz.returncode != 0:
        if r_miniz.stderr: print(r_miniz.stderr)
        raise RuntimeError(f"miniz.c JIT compile failed ({r_miniz.returncode})")

    jit_dylib = WORK / "SDVModGarden_jit_v308.dylib"
    ld_dy = [
        str(LLD), str(emb_o), str(miniz_o), str(stb_o),
        "-dylib", "-arch", "arm64", "-syslibroot", str(SDK),
        "-F", str(SDK / "System" / "Library" / "Frameworks"), "-L", str(SDK / "usr" / "lib"),
        "-install_name", "@rpath/SDVModGarden.framework/SDVModGarden",
        "-fixup_chains", "-headerpad", "0x800",
        "-framework", "Foundation", "-framework", "CoreFoundation", "-lobjc",
        "-framework", "CoreGraphics", "-framework", "UIKit", "-framework", "QuartzCore",
        "-framework", "AVFoundation", "-framework", "PhotosUI", "-framework", "GameController",
        "-framework", "UniformTypeIdentifiers", "-weak_framework", "CoreHaptics",
        "-larchive.2", "-lSystem", "-platform_version", "ios", "16.0", "16.5",
        "-o", str(jit_dylib),
    ]
    r4 = subprocess.run(ld_dy, capture_output=True, text=True)
    if r4.stdout: print(r4.stdout)
    if r4.stderr: print(r4.stderr)
    if r4.returncode != 0:
        raise RuntimeError(f"SDVModGarden_jit_v308.dylib link failed ({r4.returncode})")

    # 4. Package, Sign (get-task-allow=true), Verify
    sys.path.insert(0, str(REPO / "scripts"))
    import package_embedded as pe

    ent_plist = WORK / "jit_entitlements.plist"
    ent_plist.write_text(
        '<?xml version="1.0" encoding="UTF-8"?>\n'
        '<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">\n'
        '<plist version="1.0">\n<dict>\n\t<key>get-task-allow</key>\n\t<true/>\n</dict>\n</plist>\n',
        encoding="utf-8",
    )

    FRAMEWORK = "SDVModGarden"
    APP = "Payload/SDViOS.app/"
    if not HARM_DLL.is_file() or not MM_DLL.is_file():
        raise FileNotFoundError(f"Missing v3 Harmony DLLs ({HARM_DLL}, {MM_DLL}) — run scripts/patch_harmony_v3 first!")
    harm_bytes = HARM_DLL.read_bytes()
    mm_bytes = MM_DLL.read_bytes()

    with tempfile.TemporaryDirectory() as tmpdir, zipfile.ZipFile(BASE_IPA) as original:
        root = Path(tmpdir)
        for item in original.infolist():
            if "/BundledGame/" in item.filename or "/BundledCompatibility/" in item.filename or item.filename.endswith(".aotdata.arm64"):
                continue
            original.extract(item, root)
        app = root / APP
        fw = app / "Frameworks" / (FRAMEWORK + ".framework")
        fw.mkdir(parents=True, exist_ok=True)

        # Bundle official StikDebug universal.js for iOS 26 / iOS 27 TXM devices
        (app / "universal.js").write_text(UNIVERSAL_JS, encoding="utf-8")

        smapi_dir = fw / "BundledSMAPI"
        smapi_dir.mkdir(parents=True, exist_ok=True)
        (smapi_dir / "StardewModdingAPI.dll").write_bytes(original.read(APP + "BundledCompatibility/StardewModdingAPI.dll"))
        si_prefix = APP + "BundledGame/smapi-internal/"
        for item in original.infolist():
            if not item.is_dir() and item.filename.startswith(si_prefix):
                rel = item.filename[len(si_prefix):]
                if rel.lower().endswith(".xml"):
                    continue
                dst = smapi_dir / "smapi-internal" / rel
                dst.parent.mkdir(parents=True, exist_ok=True)
                dst.write_bytes(original.read(item.filename))
        # Deploy real v3.0.11 patched 0Harmony.dll & MonoMod.Common.dll in BOTH app root AND BundledSMAPI/smapi-internal/!
        (app / "0Harmony.dll").write_bytes(harm_bytes)
        (app / "MonoMod.Common.dll").write_bytes(mm_bytes)
        (smapi_dir / "smapi-internal" / "0Harmony.dll").write_bytes(harm_bytes)
        (smapi_dir / "smapi-internal" / "MonoMod.Common.dll").write_bytes(mm_bytes)

        for mit_helper in ("System.Data.HashFunction.Interfaces.dll", "System.Data.HashFunction.xxHash.dll", "TextCopy.dll"):
            mkey = APP + "BundledGame/" + mit_helper
            if not (app / mit_helper).exists() and mkey in original.NameToInfo:
                (app / mit_helper).write_bytes(original.read(mkey))

        (fw / FRAMEWORK).write_bytes(jit_dylib.read_bytes())
        pe.prepare_binary(fw / FRAMEWORK, sig_capacity=48 * 1024)
        (fw / "Info.plist").write_bytes(plistlib.dumps(dict(
            CFBundleExecutable=FRAMEWORK, CFBundleName=FRAMEWORK,
            CFBundleIdentifier="dev.stardewmobile.gardenkit.jit",
            CFBundlePackageType="FMWK", CFBundleVersion="30011", CFBundleShortVersionString="3.0.11",
            MinimumOSVersion="16.0", CFBundleSupportedPlatforms=["iPhoneOS"],
        )))

        mc_src = mod_dir / "SDVMobileControls"
        mc_dst = fw / "BundledMods" / "SDVMobileControls"
        mc_dst.mkdir(parents=True, exist_ok=True)
        mc_dll = Path(os.environ.get("GARDEN_MOBILE_CONTROLS_DLL", str(mc_src / "bin" / "Release" / "net6.0" / "SDVMobileControls.dll")))
        (mc_dst / "SDVMobileControls.dll").write_bytes(mc_dll.read_bytes())
        (mc_dst / "manifest.json").write_bytes((mc_src / "manifest.json").read_bytes())
        for asset in ("boot_bg.jpg", "boot_title_main.png", "boot_title_sub.png"):
            ap = mod_dir / asset
            if ap.is_file():
                (fw / asset).write_bytes(ap.read_bytes())
        if (mod_dir / "orchard.png").is_file():
            (app / "orchard.png").write_bytes((mod_dir / "orchard.png").read_bytes())

        (fw / "Lidgren.Network.dll").write_bytes(LID_DLL.read_bytes())
        (app / "SDViOS.dll").write_bytes(HOST_DLL.read_bytes())
        if not MG_DLL.is_file():
            raise FileNotFoundError(f"Missing patched MonoGame.Framework.dll: {MG_DLL} (run scripts/patch_perf_v7.ps1 first)")
        (app / "MonoGame.Framework.dll").write_bytes(MG_DLL.read_bytes())

        touch_dir = app / "Mods" / "SDViOSTouchControls"
        touch_dir.mkdir(parents=True, exist_ok=True)
        tb = TCH_DLL.read_bytes()
        (touch_dir / "SDViOSTouchControls.dll").write_bytes(tb)
        (touch_dir / "SDViOSTouchControlsMod.dll").write_bytes(tb)

        (app / "SDViOS").write_bytes(out_exe.read_bytes())
        pe.prepare_binary(app / "SDViOS", f"@rpath/{FRAMEWORK}.framework/{FRAMEWORK}", sig_capacity=256 * 1024)
        (app / "archived-expanded-entitlements.xcent").write_bytes(ent_plist.read_bytes())

        info = plistlib.loads((app / "Info.plist").read_bytes())
        ls_env = dict(info.get("LSEnvironment") or {})
        ls_env["MONO_GC_PARAMS"] = "nursery-size=4m,evacuation-threshold=66"
        info.update(
            UIFileSharingEnabled=True, LSSupportsOpeningDocumentsInPlace=True,
            UIApplicationSupportsIndirectInputEvents=True,
            LSEnvironment=ls_env,
            CFBundleVersion="30011", CFBundleShortVersionString="3.0.11", MinimumOSVersion="16.0",
            CFBundleDisplayName="Garden JIT", CFBundleName="Garden JIT",
            CFBundleIdentifier="com.gardenlauncher.sdvios.jit",
            NSLocalNetworkUsageDescription="Garden JIT uses Local Network access to host and join Stardew Valley Co-op sessions over LAN or direct IP.",
            NSBonjourServices=["_stardew._udp", "_lidgren._udp"],
            LSApplicationQueriesSchemes=["stikdebug", "stikjit", "livecontainer"],
            NSAppTransportSecurity={"NSAllowsArbitraryLoads": True, "NSAllowsLocalNetworking": True},
            UIApplicationSceneManifest={
                "UIApplicationSupportsMultipleScenes": False,
                "UISceneConfigurations": {"UIWindowSceneSessionRoleApplication": [{"UISceneConfigurationName": "Default Configuration", "UISceneDelegateClassName": "SDVSceneDelegate"}]},
            },
            UIDesignRequiresCompatibility=True,
            CFBundleIcons={"CFBundlePrimaryIcon": {"CFBundleIconFiles": ["AppIcon20x20", "AppIcon29x29", "AppIcon40x40", "AppIcon60x60"]}},
            **{"CFBundleIcons~ipad": {"CFBundlePrimaryIcon": {"CFBundleIconFiles": ["AppIcon20x20", "AppIcon29x29", "AppIcon40x40", "AppIcon60x60", "AppIcon76x76", "AppIcon83.5x83.5"]}}},
        )
        info.pop("NSPhotoLibraryUsageDescription", None)
        info.pop("NSPhotoLibraryAddUsageDescription", None)
        shutil.rmtree(app / "AppIcons", ignore_errors=True)
        for stale in list(app.glob("iTunesArtwork*")) + list(app.glob("AppIcon512*")) + list(app.glob("AppIcon1024*")) + list(app.glob("AppIcon-1024*")):
            stale.unlink(missing_ok=True)
        allowed = ("AppIcon20x20", "AppIcon29x29", "AppIcon40x40", "AppIcon60x60", "AppIcon76x76", "AppIcon83.5x83.5")
        for ipng in (mod_dir / "GardenLauncherIcons").glob("*.png"):
            if ipng.name.startswith(allowed):
                (app / ipng.name).write_bytes(ipng.read_bytes())
        (app / "Info.plist").write_bytes(plistlib.dumps(info, fmt=plistlib.FMT_BINARY))

        subprocess.run([str(ZSIGN), "-a", "-f", "-e", str(ent_plist), str(app)], cwd=tmpdir, check=True)

        pending = OUT_IPA.with_suffix(".building")
        with zipfile.ZipFile(pending, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as outz:
            for p in sorted(app.rglob("*")):
                if not p.is_file():
                    continue
                name = p.relative_to(root).as_posix()
                entry = zipfile.ZipInfo.from_file(p, name)
                entry.compress_type = zipfile.ZIP_DEFLATED
                entry.create_system = 3
                executable = p.name in {"SDViOS", FRAMEWORK, "libSkiaSharp"} or p.suffix == ".dylib"
                entry.external_attr = (0o100755 if executable else 0o100644) << 16
                outz.writestr(entry, p.read_bytes(), compresslevel=9)

        with zipfile.ZipFile(pending) as res:
            assert res.testzip() is None
            assert (APP + "universal.js") in res.NameToInfo, "Missing bundled universal.js for iOS 26/27 TXM!"
            sdv_b = res.read(APP + "SDViOS")
            fw_b = res.read(APP + f"Frameworks/{FRAMEWORK}.framework/{FRAMEWORK}")
            pe.validate_macho(sdv_b, "SDViOS (JIT)", is_dylib=False, require_chained=True)
            pe.validate_macho(fw_b, "SDVModGarden (JIT)", is_dylib=True, require_chained=True)
            for proof in (
                b"method-to-ir.c", b"linear-scan.c", b"mini-codegen.c", b"mini-arm64.c",
                b"Strict W^X", b"TXM Mirrored Pool", b"get-task-allow",
                b"sdv_jit_harmony_detour", b"sdv_jit_can_access_field",
                b"sdv_jit_can_access_method", b"sdv_jit_harmony_last_error",
            ):
                assert proof in sdv_b, f"Missing proof {proof!r}"
            for fw_proof in (b"sdv_harmony_detour", b"sdv_harmony_allow_method", b"sdv_harmony_allow_field", b"sdv_harmony_last_error"):
                assert fw_proof in fw_b, f"Missing {fw_proof!r} in SDVModGarden!"
            assert hashlib.sha256(res.read(APP + "0Harmony.dll")).digest() == hashlib.sha256(harm_bytes).digest()
            assert hashlib.sha256(res.read(APP + "MonoMod.Common.dll")).digest() == hashlib.sha256(mm_bytes).digest()
            assert hashlib.sha256(res.read(APP + f"Frameworks/{FRAMEWORK}.framework/BundledSMAPI/smapi-internal/0Harmony.dll")).digest() == hashlib.sha256(harm_bytes).digest()
            assert hashlib.sha256(res.read(APP + f"Frameworks/{FRAMEWORK}.framework/BundledSMAPI/smapi-internal/MonoMod.Common.dll")).digest() == hashlib.sha256(mm_bytes).digest()
            assert hashlib.sha256(res.read(APP + f"Frameworks/{FRAMEWORK}.framework/BundledMods/SDVMobileControls/SDVMobileControls.dll")).digest() == hashlib.sha256(mc_dll.read_bytes()).digest()
        os.replace(pending, OUT_IPA)
        sha = hashlib.sha256(OUT_IPA.read_bytes()).hexdigest()
        print(f"\n=== BUILD & VERIFY UNIVERSAL ARM64 JIT + HARMONY v3.0.11 IPA 100% PASSED ===")
        print(f"File: {OUT_IPA} ({OUT_IPA.stat().st_size/(1024*1024):.2f} MB) | SHA256: {sha}")


if __name__ == "__main__":
    main()
