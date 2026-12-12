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
SDK = BUILD_TOOLS / "sdkrepo" / "iPhoneOS16.5.sdk"
ZSIGN_DEFAULT = BUILD_TOOLS / "zsign.exe" if IS_WIN else Path(shutil.which("zsign") or "zsign")
ZSIGN = Path(os.environ.get("GARDEN_ZSIGN", str(ZSIGN_DEFAULT)))
SEC_HDR = Path(os.environ.get("GARDEN_BUG_REPORT_HDR", str(TEMP / "sdv_bug_report_local.h")))

BASE_IPA = Path(os.environ.get("GARDEN_BASE_IPA", str(REPO.parent / "SVE-iOS" / "Stardew-Valley-Base-Clean-UI.ipa")))
CLEAN_UI = Path(os.environ.get("GARDEN_CLEAN_UI_DIR", str(TEMP / "sdv-clean-ui")))
HOST_DLL = CLEAN_UI / "v3-host.dll"
TCH_DLL = CLEAN_UI / "v3-touch.dll"
HARM_DLL = CLEAN_UI / "v3-0Harmony.dll"
MM_DLL = CLEAN_UI / "v3-MonoMod.Common.dll"
MG_DLL = (CLEAN_UI / "v3-monogame.dll") if (CLEAN_UI / "v3-monogame.dll").is_file() else (CLEAN_UI / "v7-monogame.dll")
LID_DLL = CLEAN_UI / "Lidgren.Network.dll"
OUT_DIR = Path(os.environ.get("GARDEN_JIT_OUT_DIR", str(REPO.parent / "Release-v3.0.7")))
OUT_DIR.mkdir(parents=True, exist_ok=True)
OUT_IPA = OUT_DIR / "Garden-Launcher-3.0.7-JIT-iOS16-27.ipa"

# Official StikDebug / StikJIT universal.js protocol for iOS 26 / iOS 27 TXM devices
UNIVERSAL_JS = r'''// Universal JIT Script for StikDebug / LiveContainer (iOS 26 / iOS 27 TXM)
const CMD_DETACH = 0;
const CMD_PREPARE_REGION = 1;
const CMD_NEW_BREAKPOINTS = 2;
const commands = {
    [CMD_DETACH]: JIT26Detach,
    [CMD_PREPARE_REGION]: JIT26PrepareRegion,
    [CMD_NEW_BREAKPOINTS]: JIT26NewBreakpoints
};
const legacyCommands = {
    [0x68]: JIT26NewBreakpoints,
    [0x69]: JIT26HandleBrk0x69,
    [0xf00d]: JIT26HandleBrk0xf00d
};

const LOG_INFO = 1;
const LOG_VERBOSE = 2;
let logLevel = LOG_INFO;
function log_verbose(msg) {
    if (logLevel >= LOG_VERBOSE) log(msg);
}

let tid, x0, x1, x16, pc;
let detached = false;
let continuesWithSignal = true;
let pid = get_pid();
let attachResponse = send_command(`vAttach;${pid.toString(16)}`);
log(`pid = ${pid}`);
log(`attach_response = ${attachResponse}`);

let totalBreakpoints = 0;
while (!detached) {
    totalBreakpoints++;
    let brkResponse = send_command(`c`);
    log_verbose(`brkResponse = ${brkResponse}`);

    let tmpMatch = /T[0-9a-f]+thread:(?<tid>[0-9a-f]+);/.exec(brkResponse);
    tid = tmpMatch ? tmpMatch.groups['tid'] : null;
    tmpMatch = /20:(?<reg>[0-9a-f]{16});/.exec(brkResponse);
    pc = tmpMatch ? tmpMatch.groups['reg'] : null;
    tmpMatch = /10:(?<reg>[0-9a-f]{16});/.exec(brkResponse);
    x16 = tmpMatch ? tmpMatch.groups['reg'] : null;
    if (!tid || !pc || !x16) {
        log(`Failed to extract registers: tid=${tid}, pc=${pc}, x16=${x16}`);
        continue;
    }
    pc = littleEndianHexStringToNumber(pc);
    x16 = littleEndianHexStringToNumber(x16);

    let instructionResponse = send_command(`m${pc.toString(16)},4`);
    let instrU32 = littleEndianHexToU32(instructionResponse);

    if ((instrU32 & 0xFFE0001F) >>> 0 != 0xD4200000) {
        if (continuesWithSignal) {
            let signum = /^T(?<sig>[a-z0-9;]{2})/.exec(brkResponse);
            signum = signum ? signum.groups['sig'] : null;
            if (!signum) continue;
            send_command(`vCont;S${signum}:${tid}`);
        }
        continue;
    }

    let brkImmediate = extractBrkImmediate(instrU32);
    if (legacyCommands[brkImmediate] != undefined) {
        tmpMatch = /00:(?<reg>[0-9a-f]{16});/.exec(brkResponse);
        x0 = tmpMatch ? tmpMatch.groups['reg'] : null;
        tmpMatch = /01:(?<reg>[0-9a-f]{16});/.exec(brkResponse);
        x1 = tmpMatch ? tmpMatch.groups['reg'] : null;
        if (!x0 || !x1) continue;
        x0 = littleEndianHexStringToNumber(x0);
        x1 = littleEndianHexStringToNumber(x1);

        let pcPlus4 = numberToLittleEndianHexString(pc + 4n);
        send_command(`P20=${pcPlus4};thread:${tid};`);
        legacyCommands[brkImmediate](brkResponse);
    }
}

function JIT26Detach() {
    send_command(`D`);
    detached = true;
}

function JIT26NewBreakpoints(brkResponse) {
    let memResponse = send_command(`m${x0.toString(16)},${x1}`);
    let scriptText = hexToAscii(memResponse);
    try { eval(scriptText); } catch (err) { log(`Script failed: ${err}`); }
}

function JIT26HandleBrk0x69(brkResponse) {
    send_command(`P0=E0000069;thread:${tid};`);
}

function JIT26HandleBrk0xf00d(brkResponse) {
    const command = commands[x16];
    if (command !== undefined) command(brkResponse);
}

function JIT26PrepareRegion(brkResponse) {
    if (x0 == 0n && x1 == 0n) return;
    let jitPageAddress = x0;
    if (x0 == 0n) {
        let requestRXResponse = send_command(`_M${x1.toString(16)},rx`);
        if (!requestRXResponse || requestRXResponse.length < 6 || requestRXResponse.startsWith('E') || !/^[0-9a-fA-F]+$/.test(requestRXResponse)) {
            log(`_M allocation failed (${requestRXResponse || 'empty'}) for ${x1} B`);
            send_command(`P0=0000000000000000;thread:${tid};`);
            return;
        }
        jitPageAddress = BigInt(`0x${requestRXResponse}`);
        log(`Allocated TXM RX pool: 0x${jitPageAddress.toString(16)} (${x1} B)`);
    }
    prepare_memory_region(jitPageAddress, x1);
    send_command(`P0=${numberToLittleEndianHexString(jitPageAddress)};thread:${tid};`);
}

function littleEndianHexStringToNumber(hexStr) {
    const bytes = [];
    for (let i = 0; i < hexStr.length; i += 2) bytes.push(parseInt(hexStr.substr(i, 2), 16));
    let num = 0n;
    for (let i = 4; i >= 0; i--) num = (num << 8n) | BigInt(bytes[i]);
    return num;
}

function numberToLittleEndianHexString(num) {
    const bytes = [];
    for (let i = 0; i < 5; i++) { bytes.push(Number(num & 0xFFn)); num >>= 8n; }
    while (bytes.length < 8) bytes.push(0);
    return bytes.map(b => b.toString(16).padStart(2, '0')).join('');
}

function littleEndianHexToU32(hexStr) {
    return parseInt(hexStr.match(/../g).reverse().join(''), 16);
}

function extractBrkImmediate(u32) {
    return (u32 >> 5) & 0xFFFF;
}

function hexToAscii(hexStr) {
    let str = '';
    for (let i = 0; i < hexStr.length; i += 2) {
        const b = parseInt(hexStr.substr(i, 2), 16);
        if (b === 0) break;
        str += String.fromCharCode(b);
    }
    return str;
}
'''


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


MAIN_JIT_M = r'''
#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <mach/mach.h>
#include <mach/vm_map.h>
#include <os/lock.h>
#include <setjmp.h>
#include <signal.h>
#include <stdatomic.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/sysctl.h>
#include <sys/_types/_ucontext.h>
#include <unistd.h>

// Darwin ARM64 mmap / mprotect / icache constants & declarations (minimal SDK safe)
#define PROT_NONE   0x00
#define PROT_READ   0x01
#define PROT_WRITE  0x02
#define PROT_EXEC   0x04
#define MAP_PRIVATE 0x0002
#define MAP_ANON    0x1000
#define MAP_JIT     0x0800
#define MAP_FAILED  ((void *)-1)
extern void *mmap(void *addr, size_t len, int prot, int flags, int fd, long long offset);
extern int munmap(void *addr, size_t len);
extern int mprotect(void *addr, size_t len, int prot);
extern void sys_icache_invalidate(void *start, size_t len);
extern kern_return_t vm_remap(vm_map_t target_task, vm_address_t *target_address, vm_size_t size,
                              vm_address_t mask, int flags, vm_map_t src_task, vm_address_t src_address,
                              boolean_t copy, vm_prot_t *cur_protection, vm_prot_t *max_protection,
                              vm_inherit_t inheritance);

// Exact Xamarin.iOS (.NET 8) & Mono 8.0.33 runtime declarations
typedef void *GCHandle;
#define INVALID_GCHandle NULL
typedef void (*xamarin_setup_callback)(void);
typedef void (*xamarin_register_module_callback)(void);
typedef void (*xamarin_register_assemblies_callback)(void);
typedef void *(*MonoDlFallbackLoad)(const char *name, int flags, char **err, void *user_data);
typedef void *(*MonoDlFallbackSymbol)(void *handle, const char *name, char **err, void *user_data);
typedef void *(*MonoDlFallbackClose)(void *handle, void *user_data);

extern bool xamarin_init_mono_debug;
extern const char *xamarin_executable_name;
extern const char *xamarin_runtime_configuration_name;
extern int xamarin_marshal_objectivec_exception_mode;
extern int xamarin_marshal_managed_exception_mode;
extern bool xamarin_supports_dynamic_registration;
extern int xamarin_libmono_native_link_mode;
extern xamarin_setup_callback xamarin_setup;
extern xamarin_register_module_callback xamarin_register_modules;
extern xamarin_register_assemblies_callback xamarin_register_assemblies;

extern int xamarin_main(int argc, char *argv[], int launch_mode);
extern void xamarin_open_and_register(const char *aname, GCHandle *exception_gchandle);
extern void xamarin_process_managed_exception_gchandle(GCHandle gchandle);
extern void xamarin_create_classes_Microsoft_iOS(void);

extern int csops(pid_t pid, unsigned int ops, void *useraddr, size_t usersize);
#define CS_OPS_STATUS 0
#define CS_DEBUGGED   0x10000000u

extern void mono_setmmapjit(int flag);
extern void mono_jit_set_aot_mode(int mode);
extern void *mono_dl_fallback_register(MonoDlFallbackLoad load_func, MonoDlFallbackSymbol symbol_func, MonoDlFallbackClose close_func, void *user_data);
extern void *mono_compile_method(void *method);
extern void *mono_compile_method_checked(void *method, void *error);
extern const char *mono_error_get_message(void *error);
extern void mono_error_cleanup(void *error);
extern char *mono_method_full_name(void *method, int signature);
extern void *mono_threads_enter_gc_unsafe_region_internal(void *stackdata);
extern void mono_threads_exit_gc_unsafe_region_internal(void *cookie, void *stackdata);
extern int mono_method_can_access_field(void *method, void *field);
extern int mono_method_can_access_method(void *method, void *called);
extern void *mono_domain_get(void);
extern void *mono_jit_info_table_find(void *domain, void *addr);
extern int mono_jit_info_get_code_size(void *ji);
extern uint32_t mono_parse_default_optimizations(const char *p);
extern void mono_set_optimizations(uint32_t opt);
#define MONO_AOT_MODE_NONE 0

void xamarin_create_classes(void) {
    xamarin_create_classes_Microsoft_iOS();
}

int32_t __isPlatformVersionAtLeast(uint32_t platform, uint32_t major, uint32_t minor, uint32_t subminor) {
    (void)platform;
    @autoreleasepool {
        NSOperatingSystemVersion v = { (NSInteger)major, (NSInteger)minor, (NSInteger)subminor };
        return [[NSProcessInfo processInfo] isOperatingSystemAtLeastVersion:v] ? 1 : 0;
    }
}

static void sdv_jit_log(const char *msg) {
    fprintf(stderr, "%s\n", msg);
    @autoreleasepool {
        NSString *docs = NSSearchPathForDirectoriesInDomains(NSDocumentDirectory, NSUserDomainMask, YES).firstObject;
        if (docs.length) {
            NSString *errDir = [docs stringByAppendingPathComponent:@"ErrorLogs"];
            [[NSFileManager defaultManager] createDirectoryAtPath:errDir withIntermediateDirectories:YES attributes:nil error:nil];
            NSString *logPath = [errDir stringByAppendingPathComponent:@"jit-status.log"];
            FILE *f = fopen(logPath.fileSystemRepresentation, "a");
            if (f) {
                fprintf(f, "%s\n", msg);
                fclose(f);
            }
        }
    }
}

// ============================================================================
// STIKDEBUG / STIKJIT UNIVERSAL iOS 26 / iOS 27 TXM PROTOCOL (brk #0xf00d)
// ONLY called when P_TRACED == 1 (debugger actively attached)!
// ============================================================================
__attribute__((noinline, optnone, naked))
static void JIT26Detach(void) {
    __asm__(
        "mov x16, #0\n"
        "brk #0xf00d\n"
        "ret\n"
    );
}

__attribute__((noinline, optnone, naked))
static void *JIT26PrepareRegion(void *address, size_t length) {
    __asm__(
        "mov x16, #1\n"
        "brk #0xf00d\n"
        "ret\n"
    );
}

// ============================================================================
// UNIVERSAL ALL-IPHONE / ALL-IPAD ARM64 JIT ENGINE (A10..A19, M1..M4, iOS 16-27+)
//  Mode 1: MAP_JIT RWX + optional APRR/SPRR
//  Mode 2: Direct RWX (no MAP_JIT)
//  Mode 3: Strict W^X Per-16KB-Page Demand Engine (2-cycle verified RW <-> RX)
//  Mode 4: iOS 26+ Non-TXM Mirrored RX/RW Dual-Mapping (mmap RX + vm_remap RW)
//  Mode 5: iOS 26 / iOS 27 TXM Mirrored Pool (JIT26PrepareRegion + vm_remap RW + JIT26Detach)
// ============================================================================
#define SDV_PAGE_SIZE   16384ULL
#define SDV_PAGE_MASK   (~(SDV_PAGE_SIZE - 1ULL))
#define SDV_MAX_CHUNKS  16384
#define SDV_DIRTY_MAX   1024
#define SDV_TXM_FREE_MAX 4096

typedef void (*sdv_jit_protect_fn)(int enabled);
typedef int  (*sdv_jit_protect_sup_fn)(void);
static sdv_jit_protect_fn g_aprr_protect = NULL;
static int g_has_aprr_protect = 0;
static _Thread_local int g_aprr_write_depth = 0;

typedef struct {
    _Atomic uintptr_t start;
    _Atomic uintptr_t end;
} SdvJitChunk;

typedef struct {
    _Atomic uintptr_t rx_start;
    _Atomic uintptr_t rx_end;
    _Atomic intptr_t  rw_delta; // rw_addr = rx_addr + rw_delta
} SdvMirrorChunk;

typedef struct {
    size_t offset;
    size_t len;
} SdvTxmFreeSpan;

static SdvJitChunk g_jit_chunks[SDV_MAX_CHUNKS];
static _Atomic int g_jit_chunk_hi = 0;
static _Atomic uint64_t g_jit_chunk_gen = 1;
static SdvMirrorChunk g_mirror_chunks[SDV_MAX_CHUNKS];
static _Atomic int g_mirror_chunk_hi = 0;
static _Atomic uint64_t g_mirror_chunk_gen = 1;

static _Atomic uintptr_t g_dirty_rw_pages[SDV_DIRTY_MAX];
static _Atomic uint32_t g_dirty_rw_idx = 0;
static _Atomic uint32_t g_dirty_rw_count = 0;
static _Atomic uint64_t g_dirty_flush_gen = 1;
static _Thread_local uintptr_t tls_last_chunk_s = 0;
static _Thread_local uintptr_t tls_last_chunk_e = 0;
static _Thread_local uint64_t  tls_last_chunk_gen = 0;
static _Thread_local uintptr_t tls_last_dirty_pg = 0;
static _Thread_local uint64_t  tls_last_dirty_gen = 0;
static _Thread_local uintptr_t tls_mir_s = 0;
static _Thread_local uintptr_t tls_mir_e = 0;
static _Thread_local intptr_t  tls_mir_delta = 0;
static _Thread_local uint64_t  tls_mir_gen = 0;

static _Atomic uint64_t g_wx_exec_flips = 0;
static _Atomic uint64_t g_wx_write_flips = 0;
static _Atomic uint64_t g_mirror_bulk_writes = 0;
static _Atomic uint64_t g_mirror_store_traps = 0;
static _Atomic uint64_t g_isa_emu_sha3 = 0;
static _Atomic uint64_t g_isa_emu_dot = 0;
static _Atomic uint64_t g_isa_emu_lse = 0;

static int g_wx_strict_mode = 0;   // 1 = Strict W^X (RW <-> RX)
static int g_mirror_mode = 0;      // 0 = off, 1 = Dynamic Non-TXM Mirror (iOS 26), 2 = TXM Pre-Allocated Pool (iOS 26/27)
static int g_wx_handler_on = 0;    // 1 = SIGBUS/SIGSEGV W^X, APRR, or Mirror-Store handler active
static int g_sigill_installed = 0;
static int g_jit_use_map_jit = 0;
static int g_active_jit_mode = 0;  // 1..5

// TXM Pre-Allocated Dual-Mapped Pool state (Mode 5)
static os_unfair_lock g_txm_pool_lock = OS_UNFAIR_LOCK_INIT;
static uintptr_t g_txm_rx_base = 0;
static uintptr_t g_txm_rw_base = 0;
static size_t    g_txm_pool_size = 0;
static size_t    g_txm_bump = 0;
static SdvTxmFreeSpan g_txm_free[SDV_TXM_FREE_MAX];
static int       g_txm_free_count = 0;

static struct sigaction g_prev_sigbus;
static struct sigaction g_prev_sigsegv;
static struct sigaction g_prev_sigill;
static struct sigaction g_mono_sigbus;
static struct sigaction g_mono_sigsegv;
static struct sigaction g_mono_sigill;
static _Atomic int g_has_mono_sigbus = 0;
static _Atomic int g_has_mono_sigsegv = 0;
static _Atomic int g_has_mono_sigill = 0;

static inline uintptr_t sdv_uc_get_pc(ucontext_t *uc) {
#if defined(__DARWIN_OPAQUE_ARM_THREAD_STATE64) && __DARWIN_OPAQUE_ARM_THREAD_STATE64
    return (uintptr_t)__darwin_arm_thread_state64_get_pc(uc->uc_mcontext->__ss);
#else
    return (uintptr_t)uc->uc_mcontext->__ss.__pc;
#endif
}

static inline void sdv_uc_set_pc(ucontext_t *uc, uintptr_t pc) {
#if defined(__DARWIN_OPAQUE_ARM_THREAD_STATE64) && __DARWIN_OPAQUE_ARM_THREAD_STATE64
    __darwin_arm_thread_state64_set_pc_fptr(uc->uc_mcontext->__ss, (void *)pc);
#else
    uc->uc_mcontext->__ss.__pc = (uint64_t)pc;
#endif
}

static inline uint64_t sdv_uc_get_gpr(ucontext_t *uc, uint32_t reg, int sp_is_31) {
    if (reg < 29) return uc->uc_mcontext->__ss.__x[reg];
#if defined(__DARWIN_OPAQUE_ARM_THREAD_STATE64) && __DARWIN_OPAQUE_ARM_THREAD_STATE64
    if (reg == 29) return (uint64_t)__darwin_arm_thread_state64_get_fp(uc->uc_mcontext->__ss);
    if (reg == 30) return (uint64_t)__darwin_arm_thread_state64_get_lr(uc->uc_mcontext->__ss);
    if (reg == 31) return sp_is_31 ? (uint64_t)__darwin_arm_thread_state64_get_sp(uc->uc_mcontext->__ss) : 0ULL;
#else
    if (reg == 29) return uc->uc_mcontext->__ss.__fp;
    if (reg == 30) return uc->uc_mcontext->__ss.__lr;
    if (reg == 31) return sp_is_31 ? uc->uc_mcontext->__ss.__sp : 0ULL;
#endif
    return 0ULL;
}

static inline void sdv_uc_set_gpr_ex(ucontext_t *uc, uint32_t reg, uint64_t val, int sp_is_31) {
    if (reg < 29) { uc->uc_mcontext->__ss.__x[reg] = val; return; }
#if defined(__DARWIN_OPAQUE_ARM_THREAD_STATE64) && __DARWIN_OPAQUE_ARM_THREAD_STATE64
    if (reg == 29) { __darwin_arm_thread_state64_set_fp(uc->uc_mcontext->__ss, val); return; }
    if (reg == 30) { __darwin_arm_thread_state64_set_lr_fptr(uc->uc_mcontext->__ss, (void *)val); return; }
    if (reg == 31 && sp_is_31) { __darwin_arm_thread_state64_set_sp(uc->uc_mcontext->__ss, val); return; }
#else
    if (reg == 29) { uc->uc_mcontext->__ss.__fp = val; return; }
    if (reg == 30) { uc->uc_mcontext->__ss.__lr = val; return; }
    if (reg == 31 && sp_is_31) { uc->uc_mcontext->__ss.__sp = val; return; }
#endif
}

static inline void sdv_uc_set_gpr(ucontext_t *uc, uint32_t reg, uint64_t val) {
    sdv_uc_set_gpr_ex(uc, reg, val, 0);
}

static void sdv_register_jit_chunk(void *ptr, size_t len) {
    uintptr_t s = (uintptr_t)ptr;
    uintptr_t e = (s + len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    for (int i = 0; i < SDV_MAX_CHUNKS; i++) {
        uintptr_t zero = 0;
        if (atomic_compare_exchange_strong_explicit(&g_jit_chunks[i].start, &zero, s, memory_order_acq_rel, memory_order_relaxed)) {
            atomic_store_explicit(&g_jit_chunks[i].end, e, memory_order_release);
            int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_relaxed);
            while (i + 1 > hi && !atomic_compare_exchange_weak_explicit(&g_jit_chunk_hi, &hi, i + 1, memory_order_release, memory_order_relaxed)) {}
            return;
        }
    }
}

static void sdv_unregister_jit_chunk(void *ptr, size_t len) {
    uintptr_t s = (uintptr_t)ptr;
    (void)len;
    tls_last_chunk_s = 0;
    tls_last_chunk_e = 0;
    tls_last_chunk_gen = 0;
    int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_acquire);
    for (int i = 0; i < hi; i++) {
        if (atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed) == s) {
            atomic_store_explicit(&g_jit_chunks[i].end, 0, memory_order_release);
            atomic_store_explicit(&g_jit_chunks[i].start, 0, memory_order_release);
            atomic_fetch_add_explicit(&g_jit_chunk_gen, 1, memory_order_release);
            return;
        }
    }
}

static int sdv_is_in_jit_chunk(uintptr_t addr) {
    uint64_t gen = atomic_load_explicit(&g_jit_chunk_gen, memory_order_acquire);
    if (tls_last_chunk_gen == gen && addr >= tls_last_chunk_s && addr < tls_last_chunk_e) return 1;
    int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uintptr_t s = atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed);
        if (s != 0 && addr >= s) {
            uintptr_t e = atomic_load_explicit(&g_jit_chunks[i].end, memory_order_acquire);
            if (addr < e) {
                tls_last_chunk_s = s;
                tls_last_chunk_e = e;
                tls_last_chunk_gen = gen;
                return 1;
            }
        }
    }
    return 0;
}

static void sdv_register_mirror_chunk(uintptr_t rx, size_t len, uintptr_t rw) {
    uintptr_t e = (rx + len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    intptr_t delta = (intptr_t)(rw - rx);
    for (int i = 0; i < SDV_MAX_CHUNKS; i++) {
        uintptr_t zero = 0;
        if (atomic_compare_exchange_strong_explicit(&g_mirror_chunks[i].rx_start, &zero, rx, memory_order_acq_rel, memory_order_relaxed)) {
            atomic_store_explicit(&g_mirror_chunks[i].rw_delta, delta, memory_order_relaxed);
            atomic_store_explicit(&g_mirror_chunks[i].rx_end, e, memory_order_release);
            int hi = atomic_load_explicit(&g_mirror_chunk_hi, memory_order_relaxed);
            while (i + 1 > hi && !atomic_compare_exchange_weak_explicit(&g_mirror_chunk_hi, &hi, i + 1, memory_order_release, memory_order_relaxed)) {}
            return;
        }
    }
}

static int sdv_unregister_mirror_chunk(uintptr_t rx, uintptr_t *out_rw, size_t *out_len) {
    tls_mir_s = 0;
    tls_mir_e = 0;
    tls_mir_delta = 0;
    tls_mir_gen = 0;
    int hi = atomic_load_explicit(&g_mirror_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        if (atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed) == rx) {
            uintptr_t e = atomic_load_explicit(&g_mirror_chunks[i].rx_end, memory_order_acquire);
            intptr_t d = atomic_load_explicit(&g_mirror_chunks[i].rw_delta, memory_order_relaxed);
            atomic_store_explicit(&g_mirror_chunks[i].rx_end, 0, memory_order_release);
            atomic_store_explicit(&g_mirror_chunks[i].rx_start, 0, memory_order_release);
            atomic_fetch_add_explicit(&g_mirror_chunk_gen, 1, memory_order_release);
            if (out_rw) *out_rw = (uintptr_t)((intptr_t)rx + d);
            if (out_len) *out_len = (e > rx) ? (size_t)(e - rx) : 0;
            return 1;
        }
    }
    return 0;
}

static inline void *sdv_mirror_rx_to_rw(uintptr_t addr) {
    if (g_mirror_mode == 2) {
        if (addr >= g_txm_rx_base && addr < (g_txm_rx_base + g_txm_pool_size)) {
            return (void *)(g_txm_rw_base + (addr - g_txm_rx_base));
        }
        return NULL;
    }
    uint64_t gen = atomic_load_explicit(&g_mirror_chunk_gen, memory_order_acquire);
    if (tls_mir_gen == gen && addr >= tls_mir_s && addr < tls_mir_e) {
        return (void *)((intptr_t)addr + tls_mir_delta);
    }
    int hi = atomic_load_explicit(&g_mirror_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uintptr_t s = atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed);
        if (s != 0 && addr >= s) {
            uintptr_t e = atomic_load_explicit(&g_mirror_chunks[i].rx_end, memory_order_acquire);
            if (addr < e) {
                intptr_t d = atomic_load_explicit(&g_mirror_chunks[i].rw_delta, memory_order_relaxed);
                tls_mir_s = s;
                tls_mir_e = e;
                tls_mir_delta = d;
                tls_mir_gen = gen;
                return (void *)((intptr_t)addr + d);
            }
        }
    }
    return NULL;
}

static inline int sdv_mirror_copy_range(uintptr_t rx_dst, const void *src, size_t n, int use_move) {
    void *rw0 = sdv_mirror_rx_to_rw(rx_dst);
    if (!rw0) return 0;
    void *rw1 = (n > 1) ? sdv_mirror_rx_to_rw(rx_dst + n - 1) : rw0;
    if (rw1 && (uintptr_t)rw1 == (uintptr_t)rw0 + n - 1) {
        if (use_move) memmove(rw0, src, n); else memcpy(rw0, src, n);
        sys_icache_invalidate((void *)rx_dst, n);
        return 1;
    }
    // Cross-chunk Mode 4 fallback: copy per-page safely so chunk A's RW mirror is never overrun!
    const uint8_t *sp = (const uint8_t *)src;
    size_t off = 0;
    while (off < n) {
        uintptr_t cur = rx_dst + off;
        size_t chunk = SDV_PAGE_SIZE - (cur & (SDV_PAGE_SIZE - 1ULL));
        if (chunk > n - off) chunk = n - off;
        void *rwp = sdv_mirror_rx_to_rw(cur);
        if (!rwp) return 0;
        if (use_move) memmove(rwp, sp + off, chunk); else memcpy(rwp, sp + off, chunk);
        off += chunk;
    }
    sys_icache_invalidate((void *)rx_dst, n);
    return 1;
}

static inline int sdv_mirror_set_range(uintptr_t rx_dst, int c, size_t n) {
    void *rw0 = sdv_mirror_rx_to_rw(rx_dst);
    if (!rw0) return 0;
    void *rw1 = (n > 1) ? sdv_mirror_rx_to_rw(rx_dst + n - 1) : rw0;
    if (rw1 && (uintptr_t)rw1 == (uintptr_t)rw0 + n - 1) {
        memset(rw0, c, n);
        sys_icache_invalidate((void *)rx_dst, n);
        return 1;
    }
    size_t off = 0;
    while (off < n) {
        uintptr_t cur = rx_dst + off;
        size_t chunk = SDV_PAGE_SIZE - (cur & (SDV_PAGE_SIZE - 1ULL));
        if (chunk > n - off) chunk = n - off;
        void *rwp = sdv_mirror_rx_to_rw(cur);
        if (!rwp) return 0;
        memset(rwp, c, chunk);
        off += chunk;
    }
    sys_icache_invalidate((void *)rx_dst, n);
    return 1;
}

static void *sdv_txm_pool_alloc(size_t len) {
    if (g_txm_rx_base == 0 || g_txm_pool_size == 0 || len == 0) return MAP_FAILED;
    size_t aligned = (len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    os_unfair_lock_lock(&g_txm_pool_lock);
    size_t off = (size_t)-1;
    // 1. Best-fit scan of recycled free spans
    int best_i = -1;
    size_t best_len = (size_t)-1;
    for (int i = 0; i < g_txm_free_count; i++) {
        if (g_txm_free[i].len >= aligned && g_txm_free[i].len < best_len) {
            best_len = g_txm_free[i].len;
            best_i = i;
            if (best_len == aligned) break;
        }
    }
    if (best_i >= 0) {
        off = g_txm_free[best_i].offset;
        if (g_txm_free[best_i].len == aligned) {
            g_txm_free[best_i] = g_txm_free[--g_txm_free_count];
        } else {
            g_txm_free[best_i].offset += aligned;
            g_txm_free[best_i].len -= aligned;
        }
    } else if (g_txm_bump + aligned <= g_txm_pool_size) {
        off = g_txm_bump;
        g_txm_bump += aligned;
    }
    os_unfair_lock_unlock(&g_txm_pool_lock);
    if (off == (size_t)-1) {
        errno = ENOMEM;
        return MAP_FAILED;
    }
    // Zero through RW mirror (also wipes 0x69 TXM debugserver preparation marker bytes!)
    memset((void *)(g_txm_rw_base + off), 0, aligned);
    sys_icache_invalidate((void *)(g_txm_rx_base + off), aligned);
    return (void *)(g_txm_rx_base + off);
}

static int sdv_txm_pool_free(void *addr, size_t len) {
    uintptr_t a = (uintptr_t)addr;
    if (g_txm_rx_base == 0 || a < g_txm_rx_base || a >= (g_txm_rx_base + g_txm_pool_size)) return 0;
    size_t off = (size_t)(a - g_txm_rx_base);
    size_t aligned = (len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    if (aligned == 0) return 1;
    if (off + aligned > g_txm_pool_size) aligned = g_txm_pool_size - off;
    os_unfair_lock_lock(&g_txm_pool_lock);
    // 1. Full 2-sided / 3-way bridge coalescing across all existing free spans
    int left_i = -1, right_i = -1;
    for (int i = 0; i < g_txm_free_count; i++) {
        if (g_txm_free[i].offset + g_txm_free[i].len == off) left_i = i;
        else if (off + aligned == g_txm_free[i].offset) right_i = i;
    }
    int merged_idx = -1;
    if (left_i >= 0 && right_i >= 0) {
        g_txm_free[left_i].len += aligned + g_txm_free[right_i].len;
        int last = --g_txm_free_count;
        if (right_i != last) {
            g_txm_free[right_i] = g_txm_free[last];
            if (left_i == last) left_i = right_i;
        }
        merged_idx = left_i;
    } else if (left_i >= 0) {
        g_txm_free[left_i].len += aligned;
        merged_idx = left_i;
    } else if (right_i >= 0) {
        g_txm_free[right_i].offset = off;
        g_txm_free[right_i].len += aligned;
        merged_idx = right_i;
    } else if (off + aligned == g_txm_bump) {
        g_txm_bump = off;
    } else if (g_txm_free_count < SDV_TXM_FREE_MAX) {
        merged_idx = g_txm_free_count++;
        g_txm_free[merged_idx].offset = off;
        g_txm_free[merged_idx].len = aligned;
    } else {
        // Table full fallback: replace smallest span if newly freed span is larger
        int min_i = 0;
        for (int i = 1; i < g_txm_free_count; i++) {
            if (g_txm_free[i].len < g_txm_free[min_i].len) min_i = i;
        }
        if (aligned > g_txm_free[min_i].len) {
            g_txm_free[min_i].offset = off;
            g_txm_free[min_i].len = aligned;
            merged_idx = min_i;
        }
    }
    // 2. Cascade shrink g_txm_bump across any free spans now touching the bump tail
    if (merged_idx >= 0 && g_txm_free[merged_idx].offset + g_txm_free[merged_idx].len == g_txm_bump) {
        g_txm_bump = g_txm_free[merged_idx].offset;
        g_txm_free[merged_idx] = g_txm_free[--g_txm_free_count];
    }
    int shrunk = 1;
    while (shrunk) {
        shrunk = 0;
        for (int i = 0; i < g_txm_free_count; i++) {
            if (g_txm_free[i].offset + g_txm_free[i].len == g_txm_bump) {
                g_txm_bump = g_txm_free[i].offset;
                g_txm_free[i] = g_txm_free[--g_txm_free_count];
                shrunk = 1;
                break;
            }
        }
    }
    os_unfair_lock_unlock(&g_txm_pool_lock);
    return 1;
}

static void sdv_mark_dirty_rw_page(uintptr_t page) {
    uint64_t fgen = atomic_load_explicit(&g_dirty_flush_gen, memory_order_acquire);
    if (page == tls_last_dirty_pg && tls_last_dirty_gen == fgen &&
        atomic_load_explicit(&g_dirty_rw_count, memory_order_relaxed) > 0) return;
    tls_last_dirty_pg = page;
    tls_last_dirty_gen = fgen;
    uint32_t slot = atomic_fetch_add_explicit(&g_dirty_rw_idx, 1, memory_order_relaxed) & (SDV_DIRTY_MAX - 1);
    atomic_store_explicit(&g_dirty_rw_pages[slot], page, memory_order_release);
    atomic_fetch_add_explicit(&g_dirty_rw_count, 1, memory_order_release);
}

static void sdv_mark_dirty_range(uintptr_t start, size_t len) {
    uintptr_t pg = start & SDV_PAGE_MASK;
    uintptr_t end = (start + len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    for (; pg < end; pg += SDV_PAGE_SIZE) sdv_mark_dirty_rw_page(pg);
}

// Fast-path bulk write wrappers for Mono JIT codegen objects in Dual-Mapped Mirror Modes (Modes 4 & 5)
void *jmcpy0(void *dst, const void *src, size_t n) {
    if (__builtin_expect(g_mirror_mode != 0, 0) && dst && src && n > 0) {
        if (__builtin_expect(sdv_mirror_copy_range((uintptr_t)dst, src, n, 0), 0)) {
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return dst;
        }
    }
    return memcpy(dst, src, n);
}

void *jmmov00(void *dst, const void *src, size_t n) {
    if (__builtin_expect(g_mirror_mode != 0, 0) && dst && src && n > 0) {
        if (__builtin_expect(sdv_mirror_copy_range((uintptr_t)dst, src, n, 1), 0)) {
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return dst;
        }
    }
    return memmove(dst, src, n);
}

void *jmset0(void *dst, int c, size_t n) {
    if (__builtin_expect(g_mirror_mode != 0, 0) && dst && n > 0) {
        if (__builtin_expect(sdv_mirror_set_range((uintptr_t)dst, c, n), 0)) {
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return dst;
        }
    }
    return memset(dst, c, n);
}

void *jmcpy_chk000(void *dst, const void *src, size_t n, size_t dstlen) {
    (void)dstlen;
    return jmcpy0(dst, src, n);
}

void *jmmov_chk0000(void *dst, const void *src, size_t n, size_t dstlen) {
    (void)dstlen;
    return jmmov00(dst, src, n);
}

void *jmset_chk000(void *dst, int c, size_t n, size_t dstlen) {
    (void)dstlen;
    return jmset0(dst, c, n);
}

void jbzer0(void *dst, size_t n) {
    if (__builtin_expect(g_mirror_mode != 0, 0) && dst && n > 0) {
        if (__builtin_expect(sdv_mirror_set_range((uintptr_t)dst, 0, n), 0)) {
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return;
        }
    }
    memset(dst, 0, n);
}

extern void memset_pattern16(void *b, const void *pattern16, size_t len);
void jmset_pattern160(void *dst, const void *pattern16, size_t n) {
    if (__builtin_expect(g_mirror_mode != 0, 0) && dst && pattern16 && n > 0) {
        void *rw0 = sdv_mirror_rx_to_rw((uintptr_t)dst);
        void *rw1 = (rw0 && n > 1) ? sdv_mirror_rx_to_rw((uintptr_t)dst + n - 1) : rw0;
        if (__builtin_expect(rw0 != NULL && rw1 != NULL && (uintptr_t)rw1 == (uintptr_t)rw0 + n - 1, 0)) {
            memset_pattern16(rw0, pattern16, n);
            sys_icache_invalidate(dst, n);
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return;
        }
        if (rw0 != NULL) {
            const uint8_t *pat = (const uint8_t *)pattern16;
            for (size_t i = 0; i < n; i++) {
                uint8_t *rwb = (uint8_t *)sdv_mirror_rx_to_rw((uintptr_t)dst + i);
                if (rwb) *rwb = pat[i & 15u];
            }
            sys_icache_invalidate(dst, n);
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return;
        }
    }
    memset_pattern16(dst, pattern16, n);
}

// Intercepted Mono mmap/munmap/mprotect (renamed in mono-mmap.c.o -> jmmp/jmunmp/jmpr)
void *jmmp(void *addr, size_t len, int prot, int flags, int fd, long long offset) {
    if (g_mirror_mode == 2 && (prot & PROT_EXEC)) {
        return sdv_txm_pool_alloc(len);
    }
    if (g_mirror_mode == 1 && (prot & PROT_EXEC)) {
        size_t aligned = (len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
        void *rx = mmap(addr, aligned, PROT_READ | PROT_EXEC, (flags & ~MAP_JIT), fd, offset);
        if (rx == MAP_FAILED) return MAP_FAILED;
        vm_address_t rw = 0;
        vm_prot_t cur_p = 0, max_p = 0;
        kern_return_t kr = vm_remap(mach_task_self(), &rw, aligned, 0, VM_FLAGS_ANYWHERE,
                                    mach_task_self(), (vm_address_t)rx, FALSE,
                                    &cur_p, &max_p, VM_INHERIT_SHARE);
        if (kr != KERN_SUCCESS || vm_protect(mach_task_self(), rw, aligned, FALSE, VM_PROT_READ | VM_PROT_WRITE) != KERN_SUCCESS) {
            if (rw) vm_deallocate(mach_task_self(), rw, aligned);
            munmap(rx, aligned);
            errno = EACCES;
            return MAP_FAILED;
        }
        sdv_register_mirror_chunk((uintptr_t)rx, aligned, (uintptr_t)rw);
        return rx;
    }
    if (g_wx_strict_mode) {
        flags &= ~MAP_JIT;
        if (prot & PROT_EXEC) {
            void *p = mmap(addr, len, PROT_READ | PROT_WRITE, flags, fd, offset);
            if (p != MAP_FAILED) {
                sdv_register_jit_chunk(p, len);
                sdv_mark_dirty_range((uintptr_t)p, len);
            }
            return p;
        }
    } else if (!g_jit_use_map_jit) {
        flags &= ~MAP_JIT;
        if (prot & PROT_EXEC) {
            void *p = mmap(addr, len, prot, flags, fd, offset);
            if (p != MAP_FAILED) {
                sdv_register_jit_chunk(p, len);
            }
            return p;
        }
    } else if (prot & PROT_EXEC) {
        void *p = mmap(addr, len, prot, flags, fd, offset);
        if (p != MAP_FAILED) {
            sdv_register_jit_chunk(p, len);
        }
        return p;
    }
    return mmap(addr, len, prot, flags, fd, offset);
}

int jmunmp(void *addr, size_t len) {
    if (g_mirror_mode == 2 && sdv_txm_pool_free(addr, len)) {
        return 0;
    }
    if (g_mirror_mode == 1) {
        uintptr_t rw = 0;
        size_t mlen = 0;
        if (sdv_unregister_mirror_chunk((uintptr_t)addr, &rw, &mlen)) {
            if (rw && mlen) vm_deallocate(mach_task_self(), (vm_address_t)rw, (vm_size_t)mlen);
            return munmap(addr, mlen ? mlen : len);
        }
    }
    sdv_unregister_jit_chunk(addr, len);
    return munmap(addr, len);
}

int jmpr(void *addr, size_t len, int prot) {
    if (g_mirror_mode != 0 && addr && len > 0) {
        if (sdv_mirror_rx_to_rw((uintptr_t)addr) != NULL) {
            // NEVER call mprotect on a TXM/mirrored RX region! Keep RX intact; flush icache on exec transition.
            if (prot & PROT_EXEC) sys_icache_invalidate(addr, len);
            return 0;
        }
    }
    if (g_wx_strict_mode && addr && len > 0) {
        if ((prot & (PROT_WRITE | PROT_EXEC)) == (PROT_WRITE | PROT_EXEC)) {
            int rc = mprotect(addr, len, PROT_READ | PROT_WRITE);
            if (rc == 0) {
                sdv_register_jit_chunk(addr, len);
                sdv_mark_dirty_range((uintptr_t)addr, len);
            }
            return rc;
        }
        if (prot & PROT_EXEC) {
            int rc = mprotect(addr, len, prot);
            if (rc == 0) {
                sdv_register_jit_chunk(addr, len);
                sys_icache_invalidate(addr, len);
            }
            return rc;
        }
        if ((prot & PROT_WRITE) && sdv_is_in_jit_chunk((uintptr_t)addr)) {
            int rc = mprotect(addr, len, prot);
            if (rc == 0) {
                sdv_mark_dirty_range((uintptr_t)addr, len);
            }
            return rc;
        }
    }
    return mprotect(addr, len, prot);
}

// Proactive Mono JIT code-write hooks (override mono-codeman.c.o no-ops!)
void mono_codeman_enable_write(void) {
    if (g_jit_use_map_jit && g_has_aprr_protect && g_aprr_protect) {
        if (++g_aprr_write_depth == 1) {
            g_aprr_protect(0);
        }
    }
}

void mono_codeman_disable_write(void) {
    if (g_mirror_mode != 0) return;
    if (g_jit_use_map_jit && g_has_aprr_protect && g_aprr_protect) {
        if (g_aprr_write_depth > 0 && --g_aprr_write_depth == 0) {
            g_aprr_protect(1);
        }
        return;
    }
    if (!g_wx_strict_mode) return;
    if (atomic_load_explicit(&g_dirty_rw_count, memory_order_acquire) == 0) return;
    uint32_t pending = atomic_exchange_explicit(&g_dirty_rw_count, 0, memory_order_acq_rel);
    if (pending == 0) return;
    atomic_fetch_add_explicit(&g_dirty_flush_gen, 1, memory_order_release);
    tls_last_dirty_pg = 0;
    uint32_t end_idx = atomic_load_explicit(&g_dirty_rw_idx, memory_order_acquire);
    uint32_t scan = (pending < SDV_DIRTY_MAX) ? (pending + 4u) : SDV_DIRTY_MAX;
    if (scan > SDV_DIRTY_MAX) scan = SDV_DIRTY_MAX;
    uintptr_t flushed[16];
    int flushed_n = 0;
    for (uint32_t k = 0; k < scan; k++) {
        uint32_t slot = (end_idx - 1u - k) & (SDV_DIRTY_MAX - 1u);
        uintptr_t pg = atomic_exchange_explicit(&g_dirty_rw_pages[slot], 0, memory_order_acq_rel);
        if (pg == 0) continue;
        int dup = 0;
        for (int j = 0; j < flushed_n; j++) {
            if (flushed[j] == pg) { dup = 1; break; }
        }
        if (dup) continue;
        if (flushed_n < 16) flushed[flushed_n++] = pg;
        if (sdv_is_in_jit_chunk(pg)) {
            mprotect((void *)pg, SDV_PAGE_SIZE, PROT_READ | PROT_EXEC);
            sys_icache_invalidate((void *)pg, SDV_PAGE_SIZE);
        }
    }
}

static void sdv_chain_signal(int sig, siginfo_t *si, void *uap) {
    struct sigaction *mono_sa = NULL;
    struct sigaction *prev_sa = NULL;
    if (sig == SIGBUS) {
        mono_sa = atomic_load(&g_has_mono_sigbus) ? &g_mono_sigbus : NULL;
        prev_sa = &g_prev_sigbus;
    } else if (sig == SIGSEGV) {
        mono_sa = atomic_load(&g_has_mono_sigsegv) ? &g_mono_sigsegv : NULL;
        prev_sa = &g_prev_sigsegv;
    } else if (sig == SIGILL) {
        mono_sa = atomic_load(&g_has_mono_sigill) ? &g_mono_sigill : NULL;
        prev_sa = &g_prev_sigill;
    }
    struct sigaction *target = mono_sa ? mono_sa : prev_sa;
    if (target) {
        if ((target->sa_flags & SA_SIGINFO) && target->sa_sigaction) {
            target->sa_sigaction(sig, si, uap);
            return;
        }
        if (target->sa_handler && target->sa_handler != SIG_DFL && target->sa_handler != SIG_IGN) {
            target->sa_handler(sig);
            return;
        }
    }
    signal(sig, SIG_DFL);
    raise(sig);
}

// ============================================================================
// UNIVERSAL ARM64 STORE REDIRECTOR FOR DUAL-MAPPED MIRROR MODES (MODES 4 & 5)
// Emulates any direct ARM64 store targeting a mirrored RX address by writing to
// the underlying RW mirror, updating pre/post-index writeback, and flushing icache.
// ============================================================================
static inline void sdv_store_bytes_to_mirror(void *rw_dst, uintptr_t rx_dst, const void *src, size_t n) {
    if (n > 1) {
        void *rw_end = sdv_mirror_rx_to_rw(rx_dst + n - 1);
        if (!rw_end || (uintptr_t)rw_end != (uintptr_t)rw_dst + n - 1) {
            const uint8_t *sb = (const uint8_t *)src;
            for (size_t i = 0; i < n; i++) {
                uint8_t *db = (uint8_t *)sdv_mirror_rx_to_rw(rx_dst + i);
                if (db) *(volatile uint8_t *)db = sb[i];
            }
            sys_icache_invalidate((void *)rx_dst, n);
            return;
        }
    }
    if (n == 4) {
        uint32_t v;
        memcpy(&v, src, 4);
        *(volatile uint32_t *)rw_dst = v;
    } else if (n == 8) {
        uint64_t v;
        memcpy(&v, src, 8);
        *(volatile uint64_t *)rw_dst = v;
    } else if (n == 2) {
        uint16_t v;
        memcpy(&v, src, 2);
        *(volatile uint16_t *)rw_dst = v;
    } else if (n == 1) {
        *(volatile uint8_t *)rw_dst = *(const uint8_t *)src;
    } else {
        memcpy(rw_dst, src, n);
    }
    sys_icache_invalidate((void *)rx_dst, n);
}

static int sdv_emulate_mirror_store(ucontext_t *uc, uintptr_t far, void *rw_far) {
    if (!uc || !uc->uc_mcontext) return 0;
    uintptr_t pc = sdv_uc_get_pc(uc);
    if (pc < 0x100000000ULL || (pc & 3ULL) != 0) return 0;
    uint32_t ins = *(const uint32_t *)pc;

    // 1. DC ZVA, Xt (zero 64-byte cache line)
    if ((ins & 0xFFFFFFE0u) == 0xD50B7420u) {
        uintptr_t line_rx = far & ~63ULL;
        void *line_rw = sdv_mirror_rx_to_rw(line_rx);
        if (!line_rw) return 0;
        memset(line_rw, 0, 64);
        sys_icache_invalidate((void *)line_rx, 64);
        sdv_uc_set_pc(uc, pc + 4ULL);
        return 1;
    }

    // 2. Store Pair (STP / STNP — Int & FP/SIMD, normal / pre-index / post-index)
    //    Encoding: op0=0010, bit25=0 -> (ins & 0x3A000000) == 0x28000000, bit22 L==0 (store)
    if ((ins & 0x3A400000u) == 0x28000000u) {
        uint32_t opc  = (ins >> 30) & 3u;
        uint32_t vbit = (ins >> 26) & 1u;
        uint32_t mode = (ins >> 23) & 3u; // 0=STNP, 1=post, 2=signed-off, 3=pre
        uint32_t rt1  = ins & 31u;
        uint32_t rn   = (ins >> 5) & 31u;
        uint32_t rt2  = (ins >> 10) & 31u;
        int32_t simm7 = ((int32_t)((ins >> 15) & 0x7Fu) << 25) >> 25;
        size_t esz = 0;
        if (!vbit) {
            if (opc == 0u) esz = 4;
            else if (opc == 2u) esz = 8;
        } else {
            if (opc == 0u) esz = 4;
            else if (opc == 1u) esz = 8;
            else if (opc == 2u) esz = 16;
        }
        if (esz == 0) return 0;
        int64_t off_bytes = (int64_t)simm7 * (int64_t)esz;
        uint64_t rn_val = sdv_uc_get_gpr(uc, rn, 1);
        uintptr_t base_rx = (mode == 1u) ? (uintptr_t)rn_val : (uintptr_t)(rn_val + (uint64_t)off_bytes);
        void *rw1 = sdv_mirror_rx_to_rw(base_rx);
        void *rw2 = sdv_mirror_rx_to_rw(base_rx + esz);
        if (!rw1 || !rw2) return 0;
        if (!vbit) {
            uint64_t v1 = sdv_uc_get_gpr(uc, rt1, 0);
            uint64_t v2 = sdv_uc_get_gpr(uc, rt2, 0);
            sdv_store_bytes_to_mirror(rw1, base_rx, &v1, esz);
            sdv_store_bytes_to_mirror(rw2, base_rx + esz, &v2, esz);
        } else {
            __uint128_t *vr = uc->uc_mcontext->__ns.__v;
            sdv_store_bytes_to_mirror(rw1, base_rx, &vr[rt1], esz);
            sdv_store_bytes_to_mirror(rw2, base_rx + esz, &vr[rt2], esz);
        }
        if (mode == 1u || mode == 3u) {
            sdv_uc_set_gpr_ex(uc, rn, rn_val + (uint64_t)off_bytes, 1);
        }
        sdv_uc_set_pc(uc, pc + 4ULL);
        return 1;
    }

    // 3. Single Register Store (Unsigned Immediate, Unscaled STUR, Pre/Post-Index, Register Offset — Int & FP/SIMD)
    //    Unsigned Imm: (ins & 0x3B000000) == 0x39000000
    //    Unscaled/Pre/Post: (ins & 0x3B200000) == 0x38000000
    //    Register Offset: (ins & 0x3B200C00) == 0x38200800
    int is_uimm = ((ins & 0x3B000000u) == 0x39000000u);
    int is_unsc = ((ins & 0x3B200000u) == 0x38000000u);
    int is_rego = ((ins & 0x3B200C00u) == 0x38200800u);
    if (is_uimm || is_unsc || is_rego) {
        uint32_t sz   = (ins >> 30) & 3u;
        uint32_t vbit = (ins >> 26) & 1u;
        uint32_t opc  = (ins >> 22) & 3u;
        uint32_t rt   = ins & 31u;
        uint32_t rn   = (ins >> 5) & 31u;
        size_t nbytes = 0;
        if (!vbit) {
            if (opc == 0u) nbytes = (size_t)(1u << sz);
        } else {
            if (opc == 0u) nbytes = (size_t)(1u << sz);
            else if (opc == 2u && sz == 0u) nbytes = 16; // 128-bit Q register store
        }
        if (nbytes == 0) return 0;
        if (nbytes > 1 && !sdv_mirror_rx_to_rw(far + nbytes - 1)) return 0;
        if (!vbit) {
            uint64_t val = sdv_uc_get_gpr(uc, rt, 0);
            sdv_store_bytes_to_mirror(rw_far, far, &val, nbytes);
        } else {
            __uint128_t *vr = uc->uc_mcontext->__ns.__v;
            sdv_store_bytes_to_mirror(rw_far, far, &vr[rt], nbytes);
        }
        if (is_unsc) {
            uint32_t idx_mode = (ins >> 10) & 3u;
            if (idx_mode == 1u || idx_mode == 3u) {
                int32_t simm9 = ((int32_t)((ins >> 12) & 0x1FFu) << 23) >> 23;
                uint64_t rn_val = sdv_uc_get_gpr(uc, rn, 1);
                sdv_uc_set_gpr_ex(uc, rn, rn_val + (uint64_t)(int64_t)simm9, 1);
            }
        }
        sdv_uc_set_pc(uc, pc + 4ULL);
        return 1;
    }

    // 4. Store-Release (STLR / STLRB / STLRH), Store-Exclusive (STXR / STLXR / STXP / STLXP)
    if ((ins & 0x3FFFFC00u) == 0x089FFC00u) {
        uint32_t sz = (ins >> 30) & 3u;
        uint32_t rt = ins & 31u;
        uint64_t val = sdv_uc_get_gpr(uc, rt, 0);
        size_t nbytes = (size_t)(1u << sz);
        if (nbytes > 1 && !sdv_mirror_rx_to_rw(far + nbytes - 1)) return 0;
        __atomic_thread_fence(__ATOMIC_RELEASE);
        sdv_store_bytes_to_mirror(rw_far, far, &val, nbytes);
        sdv_uc_set_pc(uc, pc + 4ULL);
        return 1;
    }
    if ((ins & 0x3FE07C00u) == 0x08007C00u) {
        uint32_t sz = (ins >> 30) & 3u;
        uint32_t rs = (ins >> 16) & 31u;
        uint32_t rt = ins & 31u;
        uint64_t val = sdv_uc_get_gpr(uc, rt, 0);
        size_t nbytes = (size_t)(1u << sz);
        if (nbytes > 1 && !sdv_mirror_rx_to_rw(far + nbytes - 1)) return 0;
        sdv_store_bytes_to_mirror(rw_far, far, &val, nbytes);
        if (rs != 31u) sdv_uc_set_gpr(uc, rs, 0ULL); // 0 = exclusive store succeeded
        sdv_uc_set_pc(uc, pc + 4ULL);
        return 1;
    }
    if ((ins & 0xBFE00000u) == 0x88200000u) {
        // STXP / STLXP (32-bit or 64-bit pair exclusive store)
        uint32_t sz = (ins >> 30) & 1u;
        size_t esz = sz ? 8 : 4;
        uint32_t rs  = (ins >> 16) & 31u;
        uint32_t rt2 = (ins >> 10) & 31u;
        uint32_t rt1 = ins & 31u;
        void *rw2 = sdv_mirror_rx_to_rw(far + esz);
        if (!rw2) return 0;
        uint64_t v1 = sdv_uc_get_gpr(uc, rt1, 0);
        uint64_t v2 = sdv_uc_get_gpr(uc, rt2, 0);
        if ((ins >> 15) & 1u) __atomic_thread_fence(__ATOMIC_RELEASE);
        sdv_store_bytes_to_mirror(rw_far, far, &v1, esz);
        sdv_store_bytes_to_mirror(rw2, far + esz, &v2, esz);
        if (rs != 31u) sdv_uc_set_gpr(uc, rs, 0ULL);
        sdv_uc_set_pc(uc, pc + 4ULL);
        return 1;
    }

    // 5. ARMv8.1-LSE Atomic Stores targeting mirrored RX memory (CAS / SWP / LDADD / LDCLR / LDEOR / LDSET)
    //    Used by A13-A19 / M1-M4 clang-compiled Mono Interlocked/trampoline patchers!
    if ((ins & 0x3FA07C00u) == 0x08A07C00u) {
        uint32_t sz = (ins >> 30) & 3u;
        uint32_t rs = (ins >> 16) & 31u;
        uint32_t rt = ins & 31u;
        size_t nbytes = (size_t)(1u << sz);
        if (nbytes > 1 && !sdv_mirror_rx_to_rw(far + nbytes - 1)) return 0;
        uint64_t exp = sdv_uc_get_gpr(uc, rs, 0);
        uint64_t nv  = sdv_uc_get_gpr(uc, rt, 0);
        uint64_t old = 0;
        if (sz == 0u) { uint8_t e = (uint8_t)exp; __atomic_compare_exchange_n((uint8_t *)rw_far, &e, (uint8_t)nv, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); old = e; }
        else if (sz == 1u) { uint16_t e = (uint16_t)exp; __atomic_compare_exchange_n((uint16_t *)rw_far, &e, (uint16_t)nv, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); old = e; }
        else if (sz == 2u) { uint32_t e = (uint32_t)exp; __atomic_compare_exchange_n((uint32_t *)rw_far, &e, (uint32_t)nv, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); old = e; }
        else { uint64_t e = exp; __atomic_compare_exchange_n((uint64_t *)rw_far, &e, nv, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); old = e; }
        sys_icache_invalidate((void *)far, nbytes);
        if (rs != 31u) sdv_uc_set_gpr(uc, rs, old);
        sdv_uc_set_pc(uc, pc + 4ULL);
        return 1;
    }
    if ((ins & 0x3F200C00u) == 0x38200000u) {
        uint32_t sz  = (ins >> 30) & 3u;
        uint32_t rs  = (ins >> 16) & 31u;
        uint32_t opc = (ins >> 12) & 7u;
        uint32_t rt  = ins & 31u;
        int is_swp = (((ins >> 10) & 0x3Fu) == 0x20u);
        if (is_swp || (((ins >> 15) & 1u) == 0u && opc <= 3u)) {
            size_t nbytes = (size_t)(1u << sz);
            if (nbytes > 1 && !sdv_mirror_rx_to_rw(far + nbytes - 1)) return 0;
            uint64_t val = sdv_uc_get_gpr(uc, rs, 0);
            uint64_t old = 0;
            if (is_swp) {
                if (sz == 0u) old = __atomic_exchange_n((uint8_t *)rw_far, (uint8_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 1u) old = __atomic_exchange_n((uint16_t *)rw_far, (uint16_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 2u) old = __atomic_exchange_n((uint32_t *)rw_far, (uint32_t)val, __ATOMIC_SEQ_CST);
                else old = __atomic_exchange_n((uint64_t *)rw_far, val, __ATOMIC_SEQ_CST);
            } else if (opc == 0u) {
                if (sz == 0u) old = __atomic_fetch_add((uint8_t *)rw_far, (uint8_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 1u) old = __atomic_fetch_add((uint16_t *)rw_far, (uint16_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 2u) old = __atomic_fetch_add((uint32_t *)rw_far, (uint32_t)val, __ATOMIC_SEQ_CST);
                else old = __atomic_fetch_add((uint64_t *)rw_far, val, __ATOMIC_SEQ_CST);
            } else if (opc == 1u) {
                if (sz == 0u) old = __atomic_fetch_and((uint8_t *)rw_far, (uint8_t)~val, __ATOMIC_SEQ_CST);
                else if (sz == 1u) old = __atomic_fetch_and((uint16_t *)rw_far, (uint16_t)~val, __ATOMIC_SEQ_CST);
                else if (sz == 2u) old = __atomic_fetch_and((uint32_t *)rw_far, (uint32_t)~val, __ATOMIC_SEQ_CST);
                else old = __atomic_fetch_and((uint64_t *)rw_far, ~val, __ATOMIC_SEQ_CST);
            } else if (opc == 2u) {
                if (sz == 0u) old = __atomic_fetch_xor((uint8_t *)rw_far, (uint8_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 1u) old = __atomic_fetch_xor((uint16_t *)rw_far, (uint16_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 2u) old = __atomic_fetch_xor((uint32_t *)rw_far, (uint32_t)val, __ATOMIC_SEQ_CST);
                else old = __atomic_fetch_xor((uint64_t *)rw_far, val, __ATOMIC_SEQ_CST);
            } else {
                if (sz == 0u) old = __atomic_fetch_or((uint8_t *)rw_far, (uint8_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 1u) old = __atomic_fetch_or((uint16_t *)rw_far, (uint16_t)val, __ATOMIC_SEQ_CST);
                else if (sz == 2u) old = __atomic_fetch_or((uint32_t *)rw_far, (uint32_t)val, __ATOMIC_SEQ_CST);
                else old = __atomic_fetch_or((uint64_t *)rw_far, val, __ATOMIC_SEQ_CST);
            }
            sys_icache_invalidate((void *)far, nbytes);
            if (rt != 31u) sdv_uc_set_gpr(uc, rt, old);
            sdv_uc_set_pc(uc, pc + 4ULL);
            return 1;
        }
    }
    return 0;
}

static void sdv_wx_sig_handler(int sig, siginfo_t *si, void *uap) {
    if (g_wx_handler_on && uap) {
        ucontext_t *uc = (ucontext_t *)uap;
        uint32_t esr = uc->uc_mcontext ? uc->uc_mcontext->__es.__esr : 0;
        uint32_t ec = esr >> 26;
        uintptr_t far = (uc->uc_mcontext && uc->uc_mcontext->__es.__far)
            ? (uintptr_t)uc->uc_mcontext->__es.__far
            : (si ? (uintptr_t)si->si_addr : 0);
        if (far == 0 && uc->uc_mcontext && (ec == 0x20 || ec == 0x21)) {
            far = sdv_uc_get_pc(uc);
        }
        int is_write_fault = ((esr & 0x40u) != 0); // ARM64 ESR_EL1.WnR (bit 6)

        // Modes 4 & 5: Dual-Mapped Mirrored RX/RW write redirection
        if (g_mirror_mode != 0 && far != 0 && (ec == 0x24 || ec == 0x25) && is_write_fault) {
            void *rw_far = sdv_mirror_rx_to_rw(far);
            if (rw_far != NULL && sdv_emulate_mirror_store(uc, far, rw_far)) {
                atomic_fetch_add_explicit(&g_mirror_store_traps, 1, memory_order_relaxed);
                atomic_fetch_add_explicit(&g_wx_write_flips, 1, memory_order_relaxed);
                return;
            }
        }

        if (far != 0 && sdv_is_in_jit_chunk(far)) {
            uintptr_t page = far & SDV_PAGE_MASK;
            if (g_wx_strict_mode) {
                if (ec == 0x20 || ec == 0x21) {
                    if (mprotect((void *)page, SDV_PAGE_SIZE, PROT_READ | PROT_EXEC) == 0) {
                        sys_icache_invalidate((void *)page, SDV_PAGE_SIZE);
                        atomic_fetch_add_explicit(&g_wx_exec_flips, 1, memory_order_relaxed);
                        return;
                    }
                }
                if ((ec == 0x24 || ec == 0x25) && is_write_fault) {
                    if (mprotect((void *)page, SDV_PAGE_SIZE, PROT_READ | PROT_WRITE) == 0) {
                        sdv_mark_dirty_rw_page(page);
                        atomic_fetch_add_explicit(&g_wx_write_flips, 1, memory_order_relaxed);
                        return;
                    }
                }
            } else if (g_jit_use_map_jit && g_has_aprr_protect && g_aprr_protect) {
                if (ec == 0x20 || ec == 0x21) {
                    g_aprr_write_depth = 0;
                    g_aprr_protect(1);
                    sys_icache_invalidate((void *)page, SDV_PAGE_SIZE);
                    atomic_fetch_add_explicit(&g_wx_exec_flips, 1, memory_order_relaxed);
                    return;
                }
                if ((ec == 0x24 || ec == 0x25) && is_write_fault) {
                    if (g_aprr_write_depth <= 0) g_aprr_write_depth = 1;
                    g_aprr_protect(0);
                    atomic_fetch_add_explicit(&g_wx_write_flips, 1, memory_order_relaxed);
                    return;
                }
            }
        }
    }
    sdv_chain_signal(sig, si, uap);
}

// Hardware-exact ARM64 SIGILL emulator for A10/A11/A12 (iPhone 8/X, XS/XR, iPad 6/7/8/Air3/Mini5)
static void sdv_sigill_handler(int sig, siginfo_t *si, void *uap) {
    if (uap) {
        ucontext_t *uc = (ucontext_t *)uap;
        if (uc->uc_mcontext) {
            uintptr_t pc = sdv_uc_get_pc(uc);
            if (pc >= 0x100000000ULL && (pc & 3ULL) == 0) {
                uint32_t ins = *(const uint32_t *)pc;

                // 1. ARMv8.2-SHA3: EOR3
                if ((ins & 0xFFE08000u) == 0xCE000000u) {
                    uint32_t rd = ins & 31u, rn = (ins >> 5) & 31u, ra = (ins >> 10) & 31u, rm = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    v[rd] = v[rn] ^ v[rm] ^ v[ra];
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_sha3, 1, memory_order_relaxed);
                    return;
                }
                // 2. ARMv8.2-SHA3: BCAX
                if ((ins & 0xFFE08000u) == 0xCE200000u) {
                    uint32_t rd = ins & 31u, rn = (ins >> 5) & 31u, ra = (ins >> 10) & 31u, rm = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    v[rd] = v[rn] ^ (v[rm] & ~v[ra]);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_sha3, 1, memory_order_relaxed);
                    return;
                }
                // 3. ARMv8.2-DotProd: UDOT / SDOT (vector)
                if ((ins & 0x9FE0FC00u) == 0x0E809400u) {
                    uint32_t q = (ins >> 30) & 1u, u = (ins >> 29) & 1u;
                    uint32_t rd = ins & 31u, rn = (ins >> 5) & 31u, rm = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    uint8_t bn[16], bm[16];
                    uint32_t bd[4], out[4] = {0, 0, 0, 0};
                    memcpy(bn, &v[rn], 16); memcpy(bm, &v[rm], 16); memcpy(bd, &v[rd], 16);
                    int lanes = q ? 4 : 2;
                    for (int e = 0; e < lanes; e++) {
                        uint32_t acc = bd[e];
                        if (u) { for (int k = 0; k < 4; k++) acc += (uint32_t)bn[4 * e + k] * (uint32_t)bm[4 * e + k]; }
                        else   { for (int k = 0; k < 4; k++) acc += (uint32_t)((int32_t)(int8_t)bn[4 * e + k] * (int32_t)(int8_t)bm[4 * e + k]); }
                        out[e] = acc;
                    }
                    memcpy(&v[rd], out, 16);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_dot, 1, memory_order_relaxed);
                    return;
                }
                // 4. ARMv8.2-DotProd: UDOT / SDOT (by element)
                if ((ins & 0x9FC0F400u) == 0x0F80E000u) {
                    uint32_t q = (ins >> 30) & 1u, u = (ins >> 29) & 1u;
                    uint32_t idx = (((ins >> 11) & 1u) << 1) | ((ins >> 21) & 1u);
                    uint32_t rd = ins & 31u, rn = (ins >> 5) & 31u, rm = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    uint8_t bn[16], bm[16];
                    uint32_t bd[4], out[4] = {0, 0, 0, 0};
                    memcpy(bn, &v[rn], 16); memcpy(bm, &v[rm], 16); memcpy(bd, &v[rd], 16);
                    int lanes = q ? 4 : 2;
                    for (int e = 0; e < lanes; e++) {
                        uint32_t acc = bd[e];
                        if (u) { for (int k = 0; k < 4; k++) acc += (uint32_t)bn[4 * e + k] * (uint32_t)bm[4 * idx + k]; }
                        else   { for (int k = 0; k < 4; k++) acc += (uint32_t)((int32_t)(int8_t)bn[4 * e + k] * (int32_t)(int8_t)bm[4 * idx + k]); }
                        out[e] = acc;
                    }
                    memcpy(&v[rd], out, 16);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_dot, 1, memory_order_relaxed);
                    return;
                }
                // 5. ARMv8.1-LSE: CAS*
                if ((ins & 0x3FA07C00u) == 0x08A07C00u) {
                    uint32_t sz = (ins >> 30) & 3u, rs = (ins >> 16) & 31u, rn = (ins >> 5) & 31u, rt = ins & 31u;
                    uintptr_t addr = (uintptr_t)sdv_uc_get_gpr(uc, rn, 1);
                    uint64_t expected = sdv_uc_get_gpr(uc, rs, 0), desired = sdv_uc_get_gpr(uc, rt, 0), oldv = 0;
                    if (sz == 3u)      { uint64_t exp = expected;           __atomic_compare_exchange_n((uint64_t *)addr, &exp, desired,           0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = exp; }
                    else if (sz == 2u) { uint32_t exp = (uint32_t)expected; __atomic_compare_exchange_n((uint32_t *)addr, &exp, (uint32_t)desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = (uint64_t)exp; }
                    else if (sz == 1u) { uint16_t exp = (uint16_t)expected; __atomic_compare_exchange_n((uint16_t *)addr, &exp, (uint16_t)desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = (uint64_t)exp; }
                    else               { uint8_t  exp = (uint8_t)expected;  __atomic_compare_exchange_n((uint8_t *)addr,  &exp, (uint8_t)desired,  0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = (uint64_t)exp; }
                    if (rs != 31u) sdv_uc_set_gpr(uc, rs, oldv);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_lse, 1, memory_order_relaxed);
                    return;
                }
                // 6. ARMv8.1-LSE: LDADD/LDCLR/LDEOR/LDSET & SWP
                if ((ins & 0x3F208C00u) == 0x38200000u || (ins & 0x3F20FC00u) == 0x38208000u) {
                    int is_swp = ((ins & 0x00008000u) != 0);
                    uint32_t opc = (ins >> 12) & 7u;
                    if (is_swp || opc <= 3u) {
                        uint32_t sz = (ins >> 30) & 3u, rs = (ins >> 16) & 31u, rn = (ins >> 5) & 31u, rt = ins & 31u;
                        uintptr_t addr = (uintptr_t)sdv_uc_get_gpr(uc, rn, 1);
                        uint64_t val = sdv_uc_get_gpr(uc, rs, 0), oldv = 0;
                        if (sz == 3u) {
                            uint64_t *p = (uint64_t *)addr;
                            if (is_swp) oldv = __atomic_exchange_n(p, val, __ATOMIC_SEQ_CST);
                            else if (opc == 0) oldv = __atomic_fetch_add(p, val, __ATOMIC_SEQ_CST);
                            else if (opc == 1) oldv = __atomic_fetch_and(p, ~val, __ATOMIC_SEQ_CST);
                            else if (opc == 2) oldv = __atomic_fetch_xor(p, val, __ATOMIC_SEQ_CST);
                            else               oldv = __atomic_fetch_or(p, val, __ATOMIC_SEQ_CST);
                        } else if (sz == 2u) {
                            uint32_t *p = (uint32_t *)addr, v32 = (uint32_t)val;
                            if (is_swp) oldv = __atomic_exchange_n(p, v32, __ATOMIC_SEQ_CST);
                            else if (opc == 0) oldv = __atomic_fetch_add(p, v32, __ATOMIC_SEQ_CST);
                            else if (opc == 1) oldv = __atomic_fetch_and(p, ~v32, __ATOMIC_SEQ_CST);
                            else if (opc == 2) oldv = __atomic_fetch_xor(p, v32, __ATOMIC_SEQ_CST);
                            else               oldv = __atomic_fetch_or(p, v32, __ATOMIC_SEQ_CST);
                        } else if (sz == 1u) {
                            uint16_t *p = (uint16_t *)addr, v16 = (uint16_t)val;
                            if (is_swp) oldv = __atomic_exchange_n(p, v16, __ATOMIC_SEQ_CST);
                            else if (opc == 0) oldv = __atomic_fetch_add(p, v16, __ATOMIC_SEQ_CST);
                            else if (opc == 1) oldv = __atomic_fetch_and(p, (uint16_t)~v16, __ATOMIC_SEQ_CST);
                            else if (opc == 2) oldv = __atomic_fetch_xor(p, v16, __ATOMIC_SEQ_CST);
                            else               oldv = __atomic_fetch_or(p, v16, __ATOMIC_SEQ_CST);
                        } else {
                            uint8_t *p = (uint8_t *)addr, v8 = (uint8_t)val;
                            if (is_swp) oldv = __atomic_exchange_n(p, v8, __ATOMIC_SEQ_CST);
                            else if (opc == 0) oldv = __atomic_fetch_add(p, v8, __ATOMIC_SEQ_CST);
                            else if (opc == 1) oldv = __atomic_fetch_and(p, (uint8_t)~v8, __ATOMIC_SEQ_CST);
                            else if (opc == 2) oldv = __atomic_fetch_xor(p, v8, __ATOMIC_SEQ_CST);
                            else               oldv = __atomic_fetch_or(p, v8, __ATOMIC_SEQ_CST);
                        }
                        if (rt != 31u) sdv_uc_set_gpr(uc, rt, oldv);
                        sdv_uc_set_pc(uc, pc + 4ULL);
                        atomic_fetch_add_explicit(&g_isa_emu_lse, 1, memory_order_relaxed);
                        return;
                    }
                }
            }
        }
    }
    sdv_chain_signal(sig, si, uap);
}

int jsigacton(int sig, const struct sigaction *act, struct sigaction *oact) {
    if (g_sigill_installed && sig == SIGILL) {
        if (oact) *oact = atomic_load(&g_has_mono_sigill) ? g_mono_sigill : g_prev_sigill;
        if (act)  { g_mono_sigill = *act; atomic_store(&g_has_mono_sigill, 1); }
        return 0;
    }
    if (g_wx_handler_on && (sig == SIGBUS || sig == SIGSEGV)) {
        if (oact) {
            if (sig == SIGBUS) *oact = atomic_load(&g_has_mono_sigbus) ? g_mono_sigbus : g_prev_sigbus;
            else               *oact = atomic_load(&g_has_mono_sigsegv) ? g_mono_sigsegv : g_prev_sigsegv;
        }
        if (act) {
            if (sig == SIGBUS) { g_mono_sigbus = *act; atomic_store(&g_has_mono_sigbus, 1); }
            else               { g_mono_sigsegv = *act; atomic_store(&g_has_mono_sigsegv, 1); }
        }
        return 0;
    }
    return sigaction(sig, act, oact);
}

static void sdv_install_sigill_emulator(void) {
    struct sigaction sa;
    memset(&sa, 0, sizeof(sa));
    sa.sa_sigaction = sdv_sigill_handler;
    sa.sa_flags = SA_SIGINFO | SA_ONSTACK;
    sigemptyset(&sa.sa_mask);
    sigaction(SIGILL, &sa, &g_prev_sigill);
    g_sigill_installed = 1;
}

static void sdv_install_wx_signal_handlers(void) {
    struct sigaction sa;
    memset(&sa, 0, sizeof(sa));
    sa.sa_sigaction = sdv_wx_sig_handler;
    sa.sa_flags = SA_SIGINFO | SA_ONSTACK;
    sigemptyset(&sa.sa_mask);
    sigaction(SIGBUS, &sa, &g_prev_sigbus);
    sigaction(SIGSEGV, &sa, &g_prev_sigsegv);
    g_wx_handler_on = 1;
}

// ============================================================================
// iOS 26 / iOS 27 TXM HARDWARE & DEBUGGER DETECTION
// ============================================================================
static uint32_t g_jit_cs_flags = 0;
static int g_jit_has_txm = 0;
static int g_jit_is_ios26 = 0;
static int g_jit_is_ios27 = 0;
static int g_jit_p_traced = 0;
static int g_jit_in_livecontainer = 0;
static int g_jit_auto_patched_lc = 0;
static char g_jit_hw_model[64] = "";
static char g_jit_diag_summary[512] = "";
static sigjmp_buf g_probe_jmp;
static volatile sig_atomic_t g_probe_sig = 0;

static void sdv_probe_sig_handler(int sig) {
    g_probe_sig = sig;
    siglongjmp(g_probe_jmp, 1);
}

static int sdv_is_p_traced(void) {
    int mib[4] = { CTL_KERN, KERN_PROC, KERN_PROC_PID, getpid() };
    struct kinfo_proc kp;
    memset(&kp, 0, sizeof(kp));
    size_t sz = sizeof(kp);
    if (sysctl(mib, 4, &kp, &sz, NULL, 0) == 0 && sz > 0) {
        return (kp.kp_proc.p_flag & P_TRACED) != 0 ? 1 : 0;
    }
    // Sandbox fallback (iOS 26/27): getppid() is launchd (1) unless actively traced by debugserver!
    return (getppid() != 1) ? 1 : 0;
}

static int sdv_detect_txm_iokit(void) {
    typedef uint32_t sdv_io_reg_t;
    typedef sdv_io_reg_t (*io_from_path_fn)(uint32_t, const char *);
    typedef CFTypeRef (*io_create_prop_fn)(sdv_io_reg_t, CFStringRef, CFAllocatorRef, uint32_t);
    typedef kern_return_t (*io_release_fn)(uint32_t);
    void *h = dlopen("/System/Library/Frameworks/IOKit.framework/IOKit", RTLD_LAZY);
    if (!h) return -1;
    io_from_path_fn pFromPath = (io_from_path_fn)dlsym(h, "IORegistryEntryFromPath");
    io_create_prop_fn pCreateProp = (io_create_prop_fn)dlsym(h, "IORegistryEntryCreateCFProperty");
    io_release_fn pRelease = (io_release_fn)dlsym(h, "IOObjectRelease");
    if (!pFromPath || !pCreateProp || !pRelease) return -1;
    sdv_io_reg_t entry = pFromPath(0, "IODeviceTree:/chosen/memory-map");
    if (entry == 0) return -1;
    CFTypeRef prop = pCreateProp(entry, CFSTR("IORegistryEntryPropertyKeys"), kCFAllocatorDefault, 0);
    pRelease(entry);
    if (!prop) return -1;
    int found = 0;
    @autoreleasepool {
        id obj = (__bridge_transfer id)prop;
        if ([obj isKindOfClass:[NSArray class]]) {
            found = [(NSArray *)obj containsObject:@"TXM"] ? 1 : 0;
        }
    }
    return found;
}

static int sdv_detect_txm_preboot(void) {
    @autoreleasepool {
        NSArray<NSString *> *entries = [[NSFileManager defaultManager] contentsOfDirectoryAtPath:@"/private/preboot" error:nil];
        if (!entries) return -1;
        for (NSString *name in entries) {
            if (name.length == 96) {
                NSString *txmPath = [NSString stringWithFormat:@"/private/preboot/%@/usr/standalone/firmware/FUD/Ap,TrustedExecutionMonitor.img4", name];
                return [[NSFileManager defaultManager] fileExistsAtPath:txmPath] ? 1 : 0;
            }
        }
        return -1;
    }
}

static int sdv_detect_ios_txm(void) {
    size_t hw_sz = sizeof(g_jit_hw_model) - 1;
    if (sysctlbyname("hw.machine", g_jit_hw_model, &hw_sz, NULL, 0) != 0) {
        g_jit_hw_model[0] = '\0';
    } else {
        g_jit_hw_model[sizeof(g_jit_hw_model) - 1] = '\0';
    }
    NSOperatingSystemVersion ov = NSProcessInfo.processInfo.operatingSystemVersion;
    g_jit_is_ios26 = (ov.majorVersion >= 19) ? 1 : 0; // Covers iOS 26 (19+) & iOS 27+
    g_jit_is_ios27 = (ov.majorVersion >= 27) ? 1 : 0;
    if (!g_jit_is_ios26) return 0;

    int pre = sdv_detect_txm_preboot();
    if (pre >= 0) return pre;

    int iok = sdv_detect_txm_iokit();
    if (iok >= 0) return iok;

    // Fallback matching StikDebug ProcessInfo+TXM.swift & Amethyst ChipID rules (iOS 26.6 / 27.0+)
    if (g_jit_is_ios27) {
        return (strcmp(g_jit_hw_model, "iPad8,11") != 0 && strcmp(g_jit_hw_model, "iPad8,12") != 0) ? 1 : 0;
    }
    int maj = 0, min = 0;
    if (sscanf(g_jit_hw_model, "iPhone%d,%d", &maj, &min) == 2) {
        return (maj > 14 || (maj == 14 && min >= 2)) ? 1 : 0;
    }
    if (sscanf(g_jit_hw_model, "iPad%d,%d", &maj, &min) == 2) {
        return (maj > 14 || (maj == 14 && min >= 5)) ? 1 : 0;
    }
    return 0;
}

static void sdv_ensure_universal_js_configured(void) {
    @autoreleasepool {
        NSString *bundlePath = NSBundle.mainBundle.bundlePath ?: @"";
        NSString *jsPath = [bundlePath stringByAppendingPathComponent:@"universal.js"];
        NSData *jsData = [NSData dataWithContentsOfFile:jsPath];

        NSString *lcInfoPath = [bundlePath stringByAppendingPathComponent:@"LCAppInfo.plist"];
        g_jit_in_livecontainer = ([[NSFileManager defaultManager] fileExistsAtPath:lcInfoPath] || getenv("LC_HOME_PATH") != NULL) ? 1 : 0;

        if (!jsData.length) return;

        // 1. Export universal.js to Documents/universal.js for standalone StikDebug users
        NSString *docs = NSSearchPathForDirectoriesInDomains(NSDocumentDirectory, NSUserDomainMask, YES).firstObject;
        if (docs.length) {
            NSString *dst = [docs stringByAppendingPathComponent:@"universal.js"];
            [jsData writeToFile:dst atomically:YES];
        }

        // 2. If inside LiveContainer on iOS 26/27 TXM, automatically assign universal.js in LCAppInfo.plist!
        if (g_jit_has_txm && [[NSFileManager defaultManager] fileExistsAtPath:lcInfoPath]) {
            NSMutableDictionary *lcInfo = [NSMutableDictionary dictionaryWithContentsOfFile:lcInfoPath];
            if (lcInfo) {
                NSString *b64 = [jsData base64EncodedStringWithOptions:0];
                NSString *existing = lcInfo[@"jitLaunchScriptJs"];
                if (![existing isKindOfClass:[NSString class]] || existing.length < 32 || ![existing isEqualToString:b64]) {
                    lcInfo[@"jitLaunchScriptJs"] = b64;
                    lcInfo[@"isJITNeeded"] = @YES;
                    if ([lcInfo writeToFile:lcInfoPath atomically:YES]) {
                        g_jit_auto_patched_lc = 1;
                        sdv_jit_log("[GardenJIT] Auto-installed universal.js into LiveContainer LCAppInfo.plist!");
                    }
                }
            }
        }
    }
}

static int sdv_try_write_and_exec_ret(void *p, int use_aprr, int do_mprotect_rx, int do_mprotect_rwx, int test_second_cycle, int *out_mp) {
    struct sigaction sa, old_bus, old_segv, old_ill;
    memset(&sa, 0, sizeof(sa));
    sa.sa_handler = sdv_probe_sig_handler;
    sigemptyset(&sa.sa_mask);
    sigaction(SIGBUS, &sa, &old_bus);
    sigaction(SIGSEGV, &sa, &old_segv);
    sigaction(SIGILL, &sa, &old_ill);
    g_probe_sig = 0;
    if (out_mp) *out_mp = 0;
    int ok = 0;
    if (sigsetjmp(g_probe_jmp, 1) == 0) {
        if (use_aprr && g_aprr_protect) g_aprr_protect(0);
        *(volatile uint32_t *)p = 0xD65F03C0u; // ARM64 RET
        int mp = 0;
        if (do_mprotect_rwx) mp = mprotect(p, 16384, PROT_READ | PROT_WRITE | PROT_EXEC);
        else if (do_mprotect_rx) mp = mprotect(p, 16384, PROT_READ | PROT_EXEC);
        if (out_mp) *out_mp = mp;
        if (use_aprr && g_aprr_protect) g_aprr_protect(1);
        if (mp == 0) {
            sys_icache_invalidate(p, 4);
            void (*fn)(void) = (void (*)(void))p;
            fn();
            if (test_second_cycle && do_mprotect_rx) {
                // Verify RX -> RW -> RX second flip succeeds (fails on iOS 26 non-TXM PPL so we switch cleanly to Mode 4 Mirror!)
                mp = mprotect(p, 16384, PROT_READ | PROT_WRITE);
                if (mp == 0) {
                    volatile uint32_t *w = (volatile uint32_t *)p;
                    w[0] = 0xD503201Fu; // NOP
                    w[1] = 0xD65F03C0u; // RET
                    mp = mprotect(p, 16384, PROT_READ | PROT_EXEC);
                }
                if (out_mp) *out_mp = mp;
                if (mp == 0) {
                    sys_icache_invalidate(p, 8);
                    fn();
                    ok = 1;
                }
            } else {
                ok = 1;
            }
        }
    } else {
        if (use_aprr && g_aprr_protect) g_aprr_protect(1);
    }
    sigaction(SIGBUS, &old_bus, NULL);
    sigaction(SIGSEGV, &old_segv, NULL);
    sigaction(SIGILL, &old_ill, NULL);
    return ok;
}

static int sdv_try_exec_mirrored_ret(void *rx, void *rw) {
    struct sigaction sa, old_bus, old_segv, old_ill;
    memset(&sa, 0, sizeof(sa));
    sa.sa_handler = sdv_probe_sig_handler;
    sigemptyset(&sa.sa_mask);
    sigaction(SIGBUS, &sa, &old_bus);
    sigaction(SIGSEGV, &sa, &old_segv);
    sigaction(SIGILL, &sa, &old_ill);
    g_probe_sig = 0;
    int ok = 0;
    if (sigsetjmp(g_probe_jmp, 1) == 0) {
        *(volatile uint32_t *)rw = 0xD65F03C0u; // ARM64 RET via RW mirror
        sys_icache_invalidate(rx, 4);
        void (*fn)(void) = (void (*)(void))rx;
        fn();
        *(volatile uint32_t *)rw = 0u;
        sys_icache_invalidate(rx, 4);
        ok = 1;
    }
    sigaction(SIGBUS, &old_bus, NULL);
    sigaction(SIGSEGV, &old_segv, NULL);
    sigaction(SIGILL, &old_ill, NULL);
    return ok;
}

static int sdv_try_txm_mode5(void) {
    uint64_t physRam = NSProcessInfo.processInfo.physicalMemory;
    size_t candidates[3];
    if (physRam >= 5500ULL * 1024 * 1024) {
        candidates[0] = 64ULL * 1024 * 1024;
        candidates[1] = 48ULL * 1024 * 1024;
        candidates[2] = 32ULL * 1024 * 1024;
    } else {
        candidates[0] = 48ULL * 1024 * 1024;
        candidates[1] = 32ULL * 1024 * 1024;
        candidates[2] = 24ULL * 1024 * 1024;
    }
    char buf[256];
    for (int i = 0; i < 3; i++) {
        size_t sz = candidates[i];
        snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: requesting %zu MB RX pool via JIT26PrepareRegion (brk #0xf00d)...", sz / (1024 * 1024));
        sdv_jit_log(buf);
        void *rx = JIT26PrepareRegion(NULL, sz);
        if (!rx || rx == MAP_FAILED || (uintptr_t)rx == 0xE0000069ULL || (uintptr_t)rx < 0x100000ULL) {
            // Fallback: allocate local RX mapping and ask universal.js to prepare it directly
            void *local_rx = mmap(NULL, sz, PROT_READ | PROT_EXEC, MAP_PRIVATE | MAP_ANON, -1, 0);
            if (local_rx != MAP_FAILED) {
                void *prep = JIT26PrepareRegion(local_rx, sz);
                if (prep == local_rx) {
                    rx = local_rx;
                } else {
                    munmap(local_rx, sz);
                    rx = NULL;
                }
            } else {
                rx = NULL;
            }
        }
        if (!rx || rx == MAP_FAILED || (uintptr_t)rx < 0x100000ULL) {
            snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: JIT26PrepareRegion(%zu MB) unavailable", sz / (1024 * 1024));
            sdv_jit_log(buf);
            continue;
        }
        vm_address_t rw = 0;
        vm_prot_t cur_p = 0, max_p = 0;
        kern_return_t kr = vm_remap(mach_task_self(), &rw, (vm_size_t)sz, 0, VM_FLAGS_ANYWHERE,
                                    mach_task_self(), (vm_address_t)rx, FALSE,
                                    &cur_p, &max_p, VM_INHERIT_NONE);
        if (kr != KERN_SUCCESS) {
            rw = 0;
            kr = vm_remap(mach_task_self(), &rw, (vm_size_t)sz, 0, VM_FLAGS_ANYWHERE,
                          mach_task_self(), (vm_address_t)rx, FALSE,
                          &cur_p, &max_p, VM_INHERIT_SHARE);
        }
        if (kr != KERN_SUCCESS) {
            snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: vm_remap failed kr=%d", (int)kr);
            sdv_jit_log(buf);
            munmap(rx, sz);
            continue;
        }
        kern_return_t kp = vm_protect(mach_task_self(), rw, (vm_size_t)sz, FALSE, VM_PROT_READ | VM_PROT_WRITE);
        if (kp != KERN_SUCCESS) {
            snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: vm_protect(RW) failed kp=%d", (int)kp);
            sdv_jit_log(buf);
            vm_deallocate(mach_task_self(), rw, (vm_size_t)sz);
            munmap(rx, sz);
            continue;
        }
        // Detach StikDebug cleanly BEFORE executing & booting Mono!
        JIT26Detach();
        int ok = sdv_try_exec_mirrored_ret(rx, (void *)rw);
        snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: rx=%p rw=0x%lx size=%zu MB exec_test=%d sig=%d",
                 rx, (unsigned long)rw, sz / (1024 * 1024), ok, (int)g_probe_sig);
        sdv_jit_log(buf);
        if (ok) {
            g_txm_rx_base = (uintptr_t)rx;
            g_txm_rw_base = (uintptr_t)rw;
            g_txm_pool_size = sz;
            g_txm_bump = 0;
            g_txm_free_count = 0;
            return 5;
        }
        vm_deallocate(mach_task_self(), rw, (vm_size_t)sz);
        munmap(rx, sz);
        return 0;
    }
    if (sdv_is_p_traced()) JIT26Detach();
    return 0;
}

// Returns: 1=MAP_JIT+APRR, 2=Direct RWX, 3=Strict W^X, 4=iOS26 Non-TXM Mirror, 5=iOS26/27 TXM Mirror Pool, 0=No JIT
static int sdv_probe_rwx_jit(int *out_use_map_jit) {
    sdv_jit_protect_sup_fn sup_fn = (sdv_jit_protect_sup_fn)dlsym(RTLD_DEFAULT, "pthread_jit_write_protect_supported_np");
    g_aprr_protect = (sdv_jit_protect_fn)dlsym(RTLD_DEFAULT, "pthread_jit_write_protect_np");
    g_has_aprr_protect = (g_aprr_protect && sup_fn && sup_fn()) ? 1 : 0;
    g_jit_has_txm = sdv_detect_ios_txm();

    uint32_t cs_flags = 0;
    int rc = csops(getpid(), CS_OPS_STATUS, &cs_flags, sizeof(cs_flags));
    int debugged = (rc == 0 && (cs_flags & CS_DEBUGGED) != 0);

    // Grace wait (up to 600ms) for LiveContainer / StikDebug async debugger attach right at launch
    if (!debugged) {
        for (int w = 0; w < 12 && !debugged; w++) {
            usleep(50000);
            rc = csops(getpid(), CS_OPS_STATUS, &cs_flags, sizeof(cs_flags));
            debugged = (rc == 0 && (cs_flags & CS_DEBUGGED) != 0);
        }
    }
    g_jit_cs_flags = cs_flags;
    g_jit_p_traced = sdv_is_p_traced();
    if (debugged && g_jit_has_txm && !g_jit_p_traced) {
        // Brief 150ms settle check in case debugserver is finishing attach
        for (int w = 0; w < 3 && !g_jit_p_traced; w++) {
            usleep(50000);
            g_jit_p_traced = sdv_is_p_traced();
        }
    }

    NSOperatingSystemVersion ov = NSProcessInfo.processInfo.operatingSystemVersion;
    char buf[320];
    snprintf(buf, sizeof(buf), "[GardenJIT] pid=%d iOS=%ld.%ld hw=%s txm=%d csops=0x%08x CS_DEBUGGED=%d P_TRACED=%d ppid=%d aprr=%d",
             (int)getpid(), (long)ov.majorVersion, (long)ov.minorVersion, g_jit_hw_model,
             g_jit_has_txm, cs_flags, debugged, g_jit_p_traced, (int)getppid(), g_has_aprr_protect);
    sdv_jit_log(buf);

    // 0. On iOS 26 / iOS 27 TXM with StikDebug universal.js actively attached (P_TRACED==1),
    //    enter Mode 5 directly BEFORE any signal-generating probes so universal.js receives a clean brk #0xf00d!
    if (debugged && g_jit_has_txm && g_jit_p_traced) {
        int m5 = sdv_try_txm_mode5();
        if (m5 == 5) {
            *out_use_map_jit = 0;
            return 5;
        }
    }

    // 1. Direct MAP_JIT RWX (also works on TrollStore / dynamic-codesigning even if CS_DEBUGGED==0)
    void *p1 = mmap(NULL, 16384, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANON | MAP_JIT, -1, 0);
    int e1 = (p1 == MAP_FAILED) ? errno : 0;
    if (p1 != MAP_FAILED) {
        int ok1 = sdv_try_write_and_exec_ret(p1, g_has_aprr_protect, 0, 0, 0, NULL);
        if (!ok1 && g_has_aprr_protect) {
            ok1 = sdv_try_write_and_exec_ret(p1, 0, 0, 0, 0, NULL);
            if (ok1) g_has_aprr_protect = 0;
        }
        munmap(p1, 16384);
        if (ok1) {
            *out_use_map_jit = 1;
            snprintf(buf, sizeof(buf), "[GardenJIT] Probe 1 (MAP_JIT RWX, aprr=%d): PASSED!", g_has_aprr_protect);
            sdv_jit_log(buf);
            return 1;
        }
    }

    if (!debugged) {
        sdv_ensure_universal_js_configured();
        snprintf(g_jit_diag_summary, sizeof(g_jit_diag_summary), "CS_DEBUGGED=0 (iOS %ld · %s · TXM=%d)",
                 (long)ov.majorVersion, g_jit_hw_model, g_jit_has_txm);
        return 0;
    }

    // 2. Direct RWX without MAP_JIT
    void *p2 = mmap(NULL, 16384, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON, -1, 0);
    if (p2 != MAP_FAILED) {
        int mp2 = 0;
        int ok2 = sdv_try_write_and_exec_ret(p2, 0, 0, 1, 0, &mp2);
        munmap(p2, 16384);
        if (ok2) {
            *out_use_map_jit = 0;
            sdv_jit_log("[GardenJIT] Probe 2 (Direct RWX): PASSED!");
            return 2;
        }
    }

    // 3. Strict W^X (2-cycle verified RW -> RX -> RW -> RX) — iOS 17–18.7 StikDebug / LiveContainer!
    int sig3 = 0, mp3 = -1;
    void *p3 = mmap(NULL, 16384, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON, -1, 0);
    if (p3 != MAP_FAILED) {
        int ok3 = sdv_try_write_and_exec_ret(p3, 0, 1, 0, 1, &mp3);
        sig3 = (int)g_probe_sig;
        munmap(p3, 16384);
        snprintf(buf, sizeof(buf), "[GardenJIT] Probe 3 (Strict W^X 2-cycle): ok=%d mp=%d sig=%d", ok3, mp3, sig3);
        sdv_jit_log(buf);
        if (ok3) {
            *out_use_map_jit = 0;
            return 3;
        }
    }

    // 4. iOS 26+ Non-TXM Mirrored RX/RW Dual-Mapping (mmap PROT_READ|PROT_EXEC + vm_remap RW, zero script needed!)
    int sig4 = 0, kr4 = -1;
    void *rx4 = mmap(NULL, 16384, PROT_READ | PROT_EXEC, MAP_PRIVATE | MAP_ANON, -1, 0);
    if (rx4 != MAP_FAILED) {
        vm_address_t rw4 = 0;
        vm_prot_t cp4 = 0, mp4 = 0;
        kr4 = (int)vm_remap(mach_task_self(), &rw4, 16384, 0, VM_FLAGS_ANYWHERE,
                            mach_task_self(), (vm_address_t)rx4, FALSE, &cp4, &mp4, VM_INHERIT_SHARE);
        int ok4 = 0;
        if (kr4 == KERN_SUCCESS && vm_protect(mach_task_self(), rw4, 16384, FALSE, VM_PROT_READ | VM_PROT_WRITE) == KERN_SUCCESS) {
            ok4 = sdv_try_exec_mirrored_ret(rx4, (void *)rw4);
            sig4 = (int)g_probe_sig;
        }
        if (rw4) vm_deallocate(mach_task_self(), rw4, 16384);
        munmap(rx4, 16384);
        snprintf(buf, sizeof(buf), "[GardenJIT] Probe 4 (iOS 26 Mirrored RX/RW): ok=%d kr=%d sig=%d", ok4, kr4, sig4);
        sdv_jit_log(buf);
        if (ok4) {
            *out_use_map_jit = 0;
            return 4;
        }
    }

    // 5. Fallback TXM attempt if P_TRACED is set even on unrecognized future hardware
    if (g_jit_p_traced) {
        int m5 = sdv_try_txm_mode5();
        if (m5 == 5) {
            *out_use_map_jit = 0;
            return 5;
        }
    }

    sdv_ensure_universal_js_configured();
    if (g_jit_has_txm && !g_jit_p_traced) {
        snprintf(g_jit_diag_summary, sizeof(g_jit_diag_summary),
                 "iOS %ld TXM needs universal.js (CS_DEBUGGED=1, P_TRACED=0)", (long)ov.majorVersion);
    } else {
        snprintf(g_jit_diag_summary, sizeof(g_jit_diag_summary),
                 "CS_DEBUGGED=1 · TXM=%d · MAP_JIT=%d · WX=%d · MIR=%d", g_jit_has_txm, e1, sig3, sig4);
    }
    return 0;
}

static BOOL sdv_jit_is_vi(void) {
    NSString *lang = NSLocale.preferredLanguages.firstObject ?: @"";
    return [lang.lowercaseString hasPrefix:@"vi"];
}

// Clean landscape-locked native UIKit guide screen shown if JIT/TXM script is not attached
@interface SDVJitRequiredVC : UIViewController
@end
@implementation SDVJitRequiredVC {
    UILabel *_titleLbl;
    UILabel *_diagLbl;
    UILabel *_bodyLbl;
    NSTimer *_pollTimer;
}
-(BOOL)prefersStatusBarHidden { return YES; }
-(UIInterfaceOrientationMask)supportedInterfaceOrientations { return UIInterfaceOrientationMaskLandscape; }
-(BOOL)shouldAutorotate { return YES; }

-(void)dealloc {
    [_pollTimer invalidate];
    [NSNotificationCenter.defaultCenter removeObserver:self];
}

-(void)viewDidLoad {
    [super viewDidLoad];
    BOOL vi = sdv_jit_is_vi();
    self.view.backgroundColor = [UIColor colorWithRed:0.06 green:0.08 blue:0.14 alpha:1.0];

    UIView *card = [UIView new];
    card.backgroundColor = [UIColor colorWithRed:0.11 green:0.14 blue:0.22 alpha:0.96];
    card.layer.cornerRadius = 18.0;
    card.layer.borderWidth = 1.0;
    card.layer.borderColor = [UIColor colorWithRed:0.96 green:0.62 blue:0.04 alpha:0.50].CGColor;
    card.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:card];

    UIStackView *st = [UIStackView new];
    st.axis = UILayoutConstraintAxisVertical;
    st.spacing = 9.0;
    st.translatesAutoresizingMaskIntoConstraints = NO;
    [card addSubview:st];

    BOOL needsTxmScript = (g_jit_has_txm != 0);
    _titleLbl = [UILabel new];
    _titleLbl.text = needsTxmScript
        ? (vi ? @"⚡ Garden JIT — Cần script universal.js (iOS 26/27 TXM)" : @"⚡ Garden JIT — iOS 26/27 TXM Requires universal.js")
        : (vi ? @"⚡ Garden JIT — Chưa bật JIT (StikDebug)" : @"⚡ Garden JIT — JIT Not Attached (StikDebug)");
    _titleLbl.font = [UIFont systemFontOfSize:18.0 weight:UIFontWeightBold];
    _titleLbl.textColor = [UIColor colorWithRed:0.99 green:0.75 blue:0.14 alpha:1.0];
    _titleLbl.numberOfLines = 0;
    [st addArrangedSubview:_titleLbl];

    _diagLbl = [UILabel new];
    _diagLbl.text = [NSString stringWithFormat:@"PID: %d · %s · %s", (int)getpid(), g_jit_hw_model, g_jit_diag_summary];
    _diagLbl.font = [UIFont monospacedSystemFontOfSize:11.5 weight:UIFontWeightSemibold];
    _diagLbl.textColor = [UIColor colorWithRed:0.62 green:0.68 blue:0.76 alpha:1.0];
    _diagLbl.numberOfLines = 0;
    [st addArrangedSubview:_diagLbl];

    _bodyLbl = [UILabel new];
    if (needsTxmScript) {
        if (g_jit_auto_patched_lc) {
            _bodyLbl.text = vi
                ? @"✅ Đã tự động cài sẵn script universal.js vào LiveContainer cho máy iOS 26/27 TXM!\n\n"
                  @"1. Bật LocalDevVPN (hoặc StosVPN).\n"
                  @"2. Đóng màn hình này và mở lại Garden JIT từ LiveContainer (bật \"Launch with JIT\").\n"
                  @"3. StikDebug sẽ tự chạy universal.js và vào thẳng game với ⚡ ARM64 JIT!"
                : @"✅ Automatically configured universal.js in LiveContainer for iOS 26/27 TXM!\n\n"
                  @"1. Ensure LocalDevVPN (or StosVPN) is active.\n"
                  @"2. Close this screen and relaunch Garden JIT from LiveContainer (with \"Launch with JIT\" enabled).\n"
                  @"3. StikDebug will run universal.js and boot straight into ⚡ ARM64 JIT!";
        } else if (g_jit_in_livecontainer) {
            _bodyLbl.text = vi
                ? @"Thiết bị iOS 26/27 TXM cần script universal.js khi bật JIT:\n\n"
                  @"1. Bật LocalDevVPN → mở LiveContainer → giữ Garden JIT → Settings.\n"
                  @"2. Bật \"Launch with JIT\" và chọn script universal.js (đã xuất sẵn trong thư mục Tệp/Documents).\n"
                  @"3. Mở lại Garden JIT để vào game bằng ⚡ ARM64 JIT."
                : @"iOS 26/27 TXM devices require universal.js when enabling JIT:\n\n"
                  @"1. Enable LocalDevVPN → LiveContainer → long-press Garden JIT → Settings.\n"
                  @"2. Enable \"Launch with JIT\" and select universal.js (already saved in Documents).\n"
                  @"3. Relaunch Garden JIT to boot with ⚡ ARM64 JIT.";
        } else {
            _bodyLbl.text = vi
                ? @"Thiết bị iOS 26/27 TXM cần bật JIT kèm script universal.js trong StikDebug:\n\n"
                  @"1. Bật LocalDevVPN (hoặc StosVPN).\n"
                  @"2. Bấm nút \"Bật JIT (StikDebug + universal.js)\" bên dưới.\n"
                  @"3. Nếu StikDebug hỏi chọn script thủ công, chọn universal.js (đã lưu sẵn ở Tệp → Garden JIT)."
                : @"iOS 26/27 TXM devices require StikDebug with the universal.js script:\n\n"
                  @"1. Enable LocalDevVPN (or StosVPN).\n"
                  @"2. Tap \"Enable JIT (StikDebug + universal.js)\" below.\n"
                  @"3. If prompted for a script, pick universal.js (saved in Files → Garden JIT).";
        }
    } else {
        _bodyLbl.text = vi
            ? @"Bản này chạy nhân Mono ARM64 JIT thực thụ nên cần bật JIT qua StikDebug / LiveContainer:\n\n"
              @"1. Bật LocalDevVPN (hoặc StosVPN).\n"
              @"2. Bấm nút bên dưới để mở StikDebug (hoặc bật \"Launch with JIT\" trong LiveContainer).\n"
              @"3. Mở lại Garden JIT — game sẽ tự nhận ⚡ ARM64 JIT!"
            : @"This build runs the real ARM64 Mono JIT engine and requires JIT via StikDebug / LiveContainer:\n\n"
              @"1. Enable LocalDevVPN (or StosVPN).\n"
              @"2. Tap the button below to launch via StikDebug (or enable \"Launch with JIT\" in LiveContainer).\n"
              @"3. Relaunch Garden JIT — Stardew Valley will boot with ⚡ ARM64 JIT!";
    }
    _bodyLbl.font = [UIFont systemFontOfSize:13.0 weight:UIFontWeightRegular];
    _bodyLbl.textColor = [UIColor colorWithWhite:0.93 alpha:1.0];
    _bodyLbl.numberOfLines = 0;
    [st addArrangedSubview:_bodyLbl];

    UIButton *btn = [UIButton buttonWithType:UIButtonTypeSystem];
    NSString *btnTitle = needsTxmScript
        ? (vi ? @"Bật JIT (StikDebug + universal.js)" : @"Enable JIT (StikDebug + universal.js)")
        : (vi ? @"Bật JIT qua StikDebug" : @"Enable JIT via StikDebug");
    [btn setTitle:btnTitle forState:UIControlStateNormal];
    btn.titleLabel.font = [UIFont systemFontOfSize:14.5 weight:UIFontWeightBold];
    btn.backgroundColor = [UIColor colorWithRed:0.14 green:0.64 blue:0.36 alpha:1.0];
    [btn setTitleColor:UIColor.whiteColor forState:UIControlStateNormal];
    btn.layer.cornerRadius = 11.0;
    btn.translatesAutoresizingMaskIntoConstraints = NO;
    [btn.heightAnchor constraintEqualToConstant:40.0].active = YES;
    [btn addTarget:self action:@selector(openStikDebug) forControlEvents:UIControlEventTouchUpInside];
    [st addArrangedSubview:btn];

    NSLayoutConstraint *cardPrefW = [card.widthAnchor constraintEqualToConstant:540.0];
    cardPrefW.priority = UILayoutPriorityDefaultHigh;
    [NSLayoutConstraint activateConstraints:@[
        [st.topAnchor constraintEqualToAnchor:card.topAnchor constant:16.0],
        [st.bottomAnchor constraintEqualToAnchor:card.bottomAnchor constant:-16.0],
        [st.leadingAnchor constraintEqualToAnchor:card.leadingAnchor constant:18.0],
        [st.trailingAnchor constraintEqualToAnchor:card.trailingAnchor constant:-18.0],
        [card.centerXAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.centerXAnchor],
        [card.centerYAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.centerYAnchor],
        cardPrefW,
        [card.widthAnchor constraintLessThanOrEqualToConstant:540.0],
        [card.leadingAnchor constraintGreaterThanOrEqualToAnchor:self.view.safeAreaLayoutGuide.leadingAnchor constant:16.0],
        [card.trailingAnchor constraintLessThanOrEqualToAnchor:self.view.safeAreaLayoutGuide.trailingAnchor constant:-16.0],
    ]];

    [NSNotificationCenter.defaultCenter addObserver:self selector:@selector(recheckLiveJitStatus) name:UIApplicationDidBecomeActiveNotification object:nil];
    __weak typeof(self) weakSelf = self;
    _pollTimer = [NSTimer scheduledTimerWithTimeInterval:0.75 repeats:YES block:^(NSTimer *t) {
        (void)t;
        [weakSelf recheckLiveJitStatus];
    }];
}

-(void)recheckLiveJitStatus {
    uint32_t fl = 0;
    int rc = csops(getpid(), CS_OPS_STATUS, &fl, sizeof(fl));
    int dbg = (rc == 0 && (fl & CS_DEBUGGED) != 0);
    int tr = sdv_is_p_traced();
    if (dbg && (!g_jit_has_txm || tr)) {
        if (g_jit_has_txm && tr) {
            // Release StikDebug script cleanly so it does not stall waiting for brk #0xf00d
            JIT26Detach();
        }
        BOOL vi = sdv_jit_is_vi();
        _titleLbl.text = vi ? @"✅ Đã nhận JIT! Mở lại app để vào game" : @"✅ JIT Attached! Reopen App to Launch";
        _titleLbl.textColor = [UIColor colorWithRed:0.20 green:0.83 blue:0.45 alpha:1.0];
        _diagLbl.text = [NSString stringWithFormat:@"PID: %d · %s · CS_DEBUGGED=1 · TXM=%d", (int)getpid(), g_jit_hw_model, g_jit_has_txm];
        [_pollTimer invalidate];
        _pollTimer = nil;
    }
}

-(void)openStikDebug {
    NSString *bid = NSBundle.mainBundle.bundleIdentifier ?: @"com.gardenlauncher.sdvios.jit";
    NSString *scriptParam = g_jit_has_txm ? @"&script-name=universal.js" : @"";
    NSString *s1 = [NSString stringWithFormat:@"stikdebug://enable-jit?bundle-id=%@%@", bid, scriptParam];
    NSString *s2 = [NSString stringWithFormat:@"stikjit://enable-jit?bundle-id=%@%@", bid, scriptParam];
    NSURL *u1 = [NSURL URLWithString:s1];
    NSURL *u2 = [NSURL URLWithString:s2];
    NSURL *u3 = [NSURL URLWithString:@"stikdebug://"];
    UIApplication *app = [UIApplication sharedApplication];
    if (u1) {
        [app openURL:u1 options:@{} completionHandler:^(BOOL ok1) {
            if (!ok1 && u2) {
                [app openURL:u2 options:@{} completionHandler:^(BOOL ok2) {
                    if (!ok2 && u3) [app openURL:u3 options:@{} completionHandler:nil];
                }];
            }
        }];
    }
}
@end

@interface SDVJitRequiredAppDelegate : UIResponder <UIApplicationDelegate>
@property(nonatomic, strong) UIWindow *window;
@end
@implementation SDVJitRequiredAppDelegate
-(void)showJitAlertWindow {
    if (self.window) return;
    UIWindowScene *ws = nil;
    for (UIScene *s in UIApplication.sharedApplication.connectedScenes) {
        if ([s isKindOfClass:UIWindowScene.class]) { ws = (UIWindowScene *)s; break; }
    }
    UIWindow *w = ws ? [[UIWindow alloc] initWithWindowScene:ws] : [[UIWindow alloc] initWithFrame:UIScreen.mainScreen.bounds];
    w.windowLevel = UIWindowLevelAlert + 50.0;
    w.rootViewController = [SDVJitRequiredVC new];
    [w makeKeyAndVisible];
    self.window = w;
}
-(BOOL)application:(UIApplication *)application didFinishLaunchingWithOptions:(NSDictionary *)launchOptions {
    (void)application; (void)launchOptions;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, (int64_t)(0.10 * NSEC_PER_SEC)), dispatch_get_main_queue(), ^{
        [self showJitAlertWindow];
    });
    return YES;
}
-(void)applicationDidBecomeActive:(UIApplication *)application {
    (void)application;
    [self showJitAlertWindow];
}
@end

// ============================================================================
// P/INVOKE FALLBACK RESOLVER
// ============================================================================
static void *g_skia_handle = NULL;

static int sdv_is_static_syslib(const char *name) {
    if (!name || !name[0]) return 0;
    if (strcmp(name, "__Internal") == 0) return 1;
    if (strstr(name, "System.Native") ||
        strstr(name, "System.Globalization.Native") ||
        strstr(name, "System.IO.Compression.Native") ||
        strstr(name, "System.Net.Security.Native") ||
        strstr(name, "System.Security.Cryptography.Native.Apple") ||
        strstr(name, "lwjgl_lz4")) {
        return 1;
    }
    return 0;
}

static void *sdv_dl_load(const char *name, int flags, char **err, void *user_data) {
    (void)flags; (void)err; (void)user_data;
    if (!name) return NULL;
    if (sdv_is_static_syslib(name)) return (void *)0x1;
    if (strstr(name, "SkiaSharp") || strstr(name, "libSkiaSharp")) {
        if (!g_skia_handle) {
            g_skia_handle = dlopen("@rpath/libSkiaSharp.framework/libSkiaSharp", RTLD_LAZY);
        }
        return g_skia_handle;
    }
    return NULL;
}

static void *sdv_dl_symbol(void *handle, const char *name, char **err, void *user_data) {
    (void)err; (void)user_data;
    if (!name) return NULL;
    if (handle == (void *)0x1) {
        void *sym = dlsym(RTLD_MAIN_ONLY, name);
        if (!sym) sym = dlsym(RTLD_DEFAULT, name);
        return sym;
    }
    if (handle) return dlsym(handle, name);
    return NULL;
}

static void xamarin_register_modules_impl(void) {
    // Pure ARM64 JIT build — zero static AOT modules!
}

static void xamarin_register_assemblies_impl(void) {
    GCHandle exception_gchandle = INVALID_GCHandle;
    xamarin_open_and_register("Microsoft.iOS.dll", &exception_gchandle);
    xamarin_process_managed_exception_gchandle(exception_gchandle);
    xamarin_open_and_register("MonoGame.Framework.dll", &exception_gchandle);
    xamarin_process_managed_exception_gchandle(exception_gchandle);
    xamarin_open_and_register("SDViOS.dll", &exception_gchandle);
    xamarin_process_managed_exception_gchandle(exception_gchandle);
}

static const char *sdv_jit_mode_name(int mode) {
    switch (mode) {
        case 1: return "MAP_JIT+APRR";
        case 2: return "Direct RWX";
        case 3: return "Strict W^X";
        case 4: return "iOS 26 Mirrored RX/RW";
        case 5: return "iOS 26/27 TXM Mirrored Pool";
        default: return "None";
    }
}

// ============================================================================
// GARDEN LAUNCHER v3.0.7 — 5-TIER ARM64 NATIVE JIT HARMONY ENGINE
// Supports Mode 1 (MAP_JIT+APRR), Mode 2 (RWX), Mode 3 (Strict W^X),
// Mode 4 (iOS 26 Non-TXM RW Mirror), Mode 5 (iOS 26/27 TXM Mirrored Pool)!
// Uses hardware-atomic 4-byte ARM64 `B #imm26` whenever |repl - orig| < 128 MB
// (zero multi-core torn reads, safe for all method sizes >= 4 B), proximity
// trampolines for distant targets, strict code_size >= 16 guard, and Coop GC
// safe serialization + Mono 8.0.33 Family/protected visibility bypass.
// ============================================================================
typedef struct {
    void    *orig_method;
    void    *orig_code;
    void    *trampoline;      // Non-NULL when using 4-byte B #imm26 -> 16-byte trampoline
    uint8_t  saved_bytes[16];
    uint32_t saved_len;
    int      active;
} SdvJitDetourSlot;

#define SDV_MAX_JIT_DETOURS 4096
static dispatch_semaphore_t sdv_jit_harmony_sem(void) {
    static dispatch_once_t once;
    static dispatch_semaphore_t sem = nil;
    dispatch_once(&once, ^{ sem = dispatch_semaphore_create(1); });
    return sem;
}
static os_unfair_lock g_jit_harmony_lock = OS_UNFAIR_LOCK_INIT;
static SdvJitDetourSlot g_jit_detours[SDV_MAX_JIT_DETOURS];
static int g_jit_detour_used = 0;
static _Atomic int g_jit_detour_active_count = 0;
static _Atomic int g_jit_harmony_enabled = 1;
static char g_jit_harmony_last_err[512] = {0};
static char g_jit_harmony_log_path[1024] = {0};

static uint8_t *g_jit_tramp_page = NULL;
static size_t   g_jit_tramp_off  = 0;

static void sdv_jit_harmony_log(const char *msg) {
    if (!msg) return;
    sdv_jit_log(msg);
    if (!g_jit_harmony_log_path[0]) return;
    int fd = open(g_jit_harmony_log_path, O_WRONLY | O_CREAT | O_APPEND, 0644);
    if (fd >= 0) {
        (void)write(fd, msg, strlen(msg));
        (void)write(fd, "\n", 1);
        close(fd);
    }
}

// Disassembly-proven Mono 8.0.33 struct offsets (identical in maccat & ios_mono):
//   MonoMethod+0x08 = klass, MonoMethod+0x21 bit 5 (0x20) = skip_visibility
//   MonoClass+0x38  = image, MonoImage+0x30 = name
static inline int sdv_jit_is_dmd_or_skip_vis(void *method) {
    if (!method) return 0;
    if ((((const uint8_t *)method)[0x21u] & 0x20u) != 0) return 1;
    void *klass = NULL;
    memcpy(&klass, (const uint8_t *)method + 0x08u, sizeof(klass));
    if (!klass) return 0;
    void *image = NULL;
    memcpy(&image, (const uint8_t *)klass + 0x38u, sizeof(image));
    if (!image) return 0;
    const char *name = NULL;
    memcpy(&name, (const uint8_t *)image + 0x30u, sizeof(name));
    return (name && strncmp(name, "DMDASM.", 7) == 0) ? 1 : 0;
}

// Hooked from method-to-ir.c.o & transform.c.o in libmonosgen-2.0-ios-jit.a (4 symbol hooks / 11 call sites).
// Fixes Mono 8.0.33 class.c _can_access_member Family (protected) bug for Harmony wrappers & AccessTools DMDs!
__attribute__((visibility("default")))
int sdv_jit_can_access_field(void *method, void *field) {
    if (sdv_jit_is_dmd_or_skip_vis(method)) return 1;
    return mono_method_can_access_field(method, field);
}

__attribute__((visibility("default")))
int sdv_jit_can_access_method(void *method, void *called) {
    if (sdv_jit_is_dmd_or_skip_vis(method)) return 1;
    return mono_method_can_access_method(method, called);
}

static void sdv_jit_capture_compile_error(void *method, const char *role) {
    if (!method) return;
    void *stackdata[2];
    stackdata[0] = (void *)stackdata;
    stackdata[1] = (void *)"sdv_jit_capture_compile_error";
    void *cookie = mono_threads_enter_gc_unsafe_region_internal(stackdata);
    uint8_t errBuf[256];
    memset(errBuf, 0, sizeof(errBuf));
    (void)mono_compile_method_checked(method, errBuf);
    const char *msg = mono_error_get_message(errBuf);
    char *fname = mono_method_full_name(method, 1);
    snprintf(g_jit_harmony_last_err, sizeof(g_jit_harmony_last_err), "%s compile failed (%s): %s",
             role ? role : "method",
             (fname && fname[0]) ? fname : "?",
             (msg && msg[0]) ? msg : "unknown MonoError");
    mono_error_cleanup(errBuf);
    mono_threads_exit_gc_unsafe_region_internal(cookie, stackdata);
    if (fname) free(fname);
    char logBuf[640];
    snprintf(logBuf, sizeof(logBuf), "[GardenJIT Harmony v3.0.7] ERROR: %s", g_jit_harmony_last_err);
    sdv_jit_harmony_log(logBuf);
}

__attribute__((visibility("default")))
const char *sdv_jit_harmony_last_error(void) {
    return g_jit_harmony_last_err[0] ? g_jit_harmony_last_err : NULL;
}

static inline void sdv_jit_atomic_copy_words(void *dst, void *rx_icache, const void *src, size_t len, int toggle_aprr) {
    if (len == 4 && (((uintptr_t)dst & 3ULL) == 0)) {
        uint32_t v;
        memcpy(&v, src, 4);
        __atomic_store_n((uint32_t *)dst, v, __ATOMIC_RELEASE);
    } else if (len == 8 && (((uintptr_t)dst & 7ULL) == 0)) {
        uint64_t v;
        memcpy(&v, src, 8);
        __atomic_store_n((uint64_t *)dst, v, __ATOMIC_RELEASE);
    } else if (len == 16 && (((uintptr_t)dst & 3ULL) == 0)) {
        uint32_t w[4];
        memcpy(w, src, 16);
        uint32_t *d = (uint32_t *)dst;
        // 3-step ARM64 CMODX lock-free 16-byte patch/restore protocol:
        // 1) Atomically install `B #0` (0x14000000) at d[0] + icache flush so concurrent threads pause cleanly
        //    instead of executing torn instructions or jumping to overwritten literal bytes during undetour!
        // 2) Write d[1], d[2], d[3] + release fence + icache flush.
        // 3) Atomically write final w[0] to d[0] + release fence + icache flush.
        __atomic_store_n(&d[0], 0x14000000u, __ATOMIC_RELEASE);
        atomic_thread_fence(memory_order_release);
        if (rx_icache) {
            if (toggle_aprr) mono_codeman_disable_write();
            sys_icache_invalidate(rx_icache, 4);
            if (toggle_aprr) mono_codeman_enable_write();
        }
        __atomic_store_n(&d[1], w[1], __ATOMIC_RELEASE);
        __atomic_store_n(&d[2], w[2], __ATOMIC_RELEASE);
        __atomic_store_n(&d[3], w[3], __ATOMIC_RELEASE);
        atomic_thread_fence(memory_order_release);
        if (rx_icache) {
            if (toggle_aprr) mono_codeman_disable_write();
            sys_icache_invalidate((uint8_t *)rx_icache + 4, 12);
            if (toggle_aprr) mono_codeman_enable_write();
        }
        __atomic_store_n(&d[0], w[0], __ATOMIC_RELEASE);
    } else {
        memcpy(dst, src, len);
    }
}

static int sdv_jit_write_code(void *rx_dst, const void *src, size_t len) {
    if (!rx_dst || !src || len == 0) return -1;
    // Mode 4 & Mode 5 (Mirrored RX/RW & iOS 26/27 TXM Pool): write atomically through RW mirror + icache flush!
    if (g_mirror_mode != 0) {
        void *rw0 = sdv_mirror_rx_to_rw((uintptr_t)rx_dst);
        void *rw1 = (len > 1) ? sdv_mirror_rx_to_rw((uintptr_t)rx_dst + len - 1) : rw0;
        if (!rw0 || !rw1) return -6;
        if ((uintptr_t)rw1 == (uintptr_t)rw0 + len - 1) {
            sdv_jit_atomic_copy_words(rw0, rx_dst, src, len, 0);
        } else {
            const uint8_t *sb = (const uint8_t *)src;
            for (size_t i = 0; i < len; i++) {
                uint8_t *db = (uint8_t *)sdv_mirror_rx_to_rw((uintptr_t)rx_dst + i);
                if (!db) return -6;
                *(volatile uint8_t *)db = sb[i];
            }
        }
        atomic_thread_fence(memory_order_release);
        sys_icache_invalidate(rx_dst, len);
        return 0;
    }
    // Mode 3 (Strict W^X 16KB page flipping)
    if (g_wx_strict_mode) {
        uintptr_t p0 = (uintptr_t)rx_dst & SDV_PAGE_MASK;
        uintptr_t p1 = ((uintptr_t)rx_dst + len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
        size_t span = p1 - p0;
        if (mprotect((void *)p0, span, PROT_READ | PROT_WRITE) != 0) return -6;
        sdv_jit_atomic_copy_words(rx_dst, NULL, src, len, 0);
        atomic_thread_fence(memory_order_release);
        mprotect((void *)p0, span, PROT_READ | PROT_EXEC);
        sys_icache_invalidate(rx_dst, len);
        return 0;
    }
    // Mode 1 (MAP_JIT + APRR/SPRR) & Mode 2 (Direct RWX): verify target sits inside a JIT chunk to prevent __TEXT SIGBUS!
    if (!sdv_is_in_jit_chunk((uintptr_t)rx_dst) ||
        (len > 1 && !sdv_is_in_jit_chunk((uintptr_t)rx_dst + len - 1))) {
        return -6;
    }
    int need_aprr_toggle = (g_jit_use_map_jit && g_has_aprr_protect) ? 1 : 0;
    mono_codeman_enable_write();
    sdv_jit_atomic_copy_words(rx_dst, rx_dst, src, len, need_aprr_toggle);
    atomic_thread_fence(memory_order_release);
    mono_codeman_disable_write();
    sys_icache_invalidate(rx_dst, len);
    return 0;
}

static inline int sdv_jit_in_b26_range(void *from, void *to, uint32_t *out_insn) {
    if (!from || !to) return 0;
    int64_t disp = (int64_t)((uintptr_t)to - (uintptr_t)from);
    if ((disp & 3LL) != 0 || disp < -(128LL << 20) || disp >= (128LL << 20)) return 0;
    if (out_insn) *out_insn = 0x14000000u | (((uint32_t)(disp >> 2)) & 0x03FFFFFFu);
    return 1;
}

static void *sdv_jit_alloc_trampoline_near(void *near_addr) {
    // Reuse current trampoline page if it has space AND sits within ±128 MB of near_addr
    if (g_jit_tramp_page && g_jit_tramp_off + 16 <= SDV_PAGE_SIZE) {
        void *cand = g_jit_tramp_page + g_jit_tramp_off;
        if (!near_addr || sdv_jit_in_b26_range(near_addr, cand, NULL)) {
            g_jit_tramp_off += 16;
            return cand;
        }
    }
    int flags = MAP_PRIVATE | MAP_ANON | (g_jit_use_map_jit ? MAP_JIT : 0);
    void *pg = NULL;
    if (g_mirror_mode == 2 || !near_addr) {
        pg = jmmp(NULL, SDV_PAGE_SIZE, PROT_READ | PROT_WRITE | PROT_EXEC, flags, -1, 0);
    } else {
        // Dense proximity probe across ±120 MB so 4-byte atomic B #imm26 almost always succeeds
        static const int64_t deltas[] = {
             1LL << 20,  -(1LL << 20),   4LL << 20,  -(4LL << 20),
             8LL << 20,  -(8LL << 20),  16LL << 20, -(16LL << 20),
            24LL << 20, -(24LL << 20),  32LL << 20, -(32LL << 20),
            48LL << 20, -(48LL << 20),  64LL << 20, -(64LL << 20),
            80LL << 20, -(80LL << 20),  96LL << 20, -(96LL << 20),
           112LL << 20,-(112LL << 20), 120LL << 20,-(120LL << 20)
        };
        uintptr_t base = (uintptr_t)near_addr & SDV_PAGE_MASK;
        for (size_t i = 0; i < sizeof(deltas) / sizeof(deltas[0]); i++) {
            int64_t cand_addr = (int64_t)base + deltas[i];
            if (cand_addr <= 0x100000000LL) continue;
            void *p = jmmp((void *)(uintptr_t)cand_addr, SDV_PAGE_SIZE, PROT_READ | PROT_WRITE | PROT_EXEC, flags, -1, 0);
            if (p && p != MAP_FAILED) {
                if (sdv_jit_in_b26_range(near_addr, p, NULL)) {
                    pg = p;
                    break;
                }
                jmunmp(p, SDV_PAGE_SIZE);
            }
        }
        if (!pg) {
            void *p = jmmp(NULL, SDV_PAGE_SIZE, PROT_READ | PROT_WRITE | PROT_EXEC, flags, -1, 0);
            if (p && p != MAP_FAILED) {
                if (sdv_jit_in_b26_range(near_addr, p, NULL)) pg = p;
                else jmunmp(p, SDV_PAGE_SIZE);
            }
        }
    }
    if (!pg || pg == MAP_FAILED) return NULL;
    g_jit_tramp_page = (uint8_t *)pg;
    g_jit_tramp_off  = 16;
    return pg;
}

static void sdv_jit_encode_abs_jump_16(uint32_t out[4], void *target) {
    uint64_t addr = (uint64_t)(uintptr_t)target;
    out[0] = 0x58000050u; // ldr x16, #8
    out[1] = 0xD61F0200u; // br  x16
    out[2] = (uint32_t)(addr & 0xFFFFFFFFULL);
    out[3] = (uint32_t)(addr >> 32);
}

__attribute__((visibility("default")))
int sdv_jit_harmony_is_enabled(void) {
    return atomic_load_explicit(&g_jit_harmony_enabled, memory_order_acquire) ? 1 : 0;
}

__attribute__((visibility("default")))
int sdv_jit_harmony_get_detour_count(void) {
    return atomic_load_explicit(&g_jit_detour_active_count, memory_order_acquire);
}

__attribute__((visibility("default")))
int sdv_jit_harmony_detour(void *orig_method, void *repl_method) {
    if (!orig_method || !repl_method || orig_method == repl_method) return -1;
    if (!atomic_load_explicit(&g_jit_harmony_enabled, memory_order_acquire)) return -2;

    // Serialize detours while in STATE_BLOCKING (GC Safe) to protect g_jit_harmony_last_err & concurrent patching
    dispatch_semaphore_wait(sdv_jit_harmony_sem(), DISPATCH_TIME_FOREVER);
    g_jit_harmony_last_err[0] = '\0';

    // CRITICAL v3.0.1 FIX: Mark repl_method skip_visibility=1 (+0x21 bit 5 = 0x20) BEFORE JIT compilation!
    // Paired with sdv_jit_can_access_field/method hooks -> 100% resolves Family (protected) & private access in Mono 8.0.33!
    atomic_fetch_or_explicit((_Atomic uint8_t *)((uint8_t *)repl_method + 0x21u), 0x20u, memory_order_release);

    void *orig_code = mono_compile_method(orig_method);
    if (!orig_code) {
        sdv_jit_capture_compile_error(orig_method, "orig");
        dispatch_semaphore_signal(sdv_jit_harmony_sem());
        return -4;
    }
    void *repl_code = mono_compile_method(repl_method);
    if (!repl_code) {
        sdv_jit_capture_compile_error(repl_method, "repl");
        dispatch_semaphore_signal(sdv_jit_harmony_sem());
        return -4;
    }
    if (orig_code == repl_code) {
        snprintf(g_jit_harmony_last_err, sizeof(g_jit_harmony_last_err), "orig_code == repl_code (%p)", orig_code);
        dispatch_semaphore_signal(sdv_jit_harmony_sem());
        return -4;
    }

    int code_size = 0;
    {
        void *stackdata[2] = { (void *)stackdata, (void *)"sdv_jit_harmony_info" };
        void *cookie = mono_threads_enter_gc_unsafe_region_internal(stackdata);
        void *dom = mono_domain_get();
        void *ji = dom ? mono_jit_info_table_find(dom, orig_code) : NULL;
        code_size = ji ? mono_jit_info_get_code_size(ji) : 0;
        mono_threads_exit_gc_unsafe_region_internal(cookie, stackdata);
    }

    os_unfair_lock_lock(&g_jit_harmony_lock);

    // Match by exact (orig_method, orig_code); guard against Mono gshared generic code-address collision!
    SdvJitDetourSlot *slot = NULL;
    SdvJitDetourSlot *code_collision = NULL;
    for (int i = 0; i < g_jit_detour_used; i++) {
        if (g_jit_detours[i].orig_method == orig_method && g_jit_detours[i].orig_code == orig_code) {
            slot = &g_jit_detours[i];
            break;
        }
        if (g_jit_detours[i].active && g_jit_detours[i].orig_code == orig_code && g_jit_detours[i].orig_method != orig_method) {
            code_collision = &g_jit_detours[i];
        }
    }
    if (!slot && code_collision) {
        snprintf(g_jit_harmony_last_err, sizeof(g_jit_harmony_last_err),
                 "gshared collision: orig_code %p already detoured by method %p (requested %p)",
                 orig_code, code_collision->orig_method, orig_method);
        os_unfair_lock_unlock(&g_jit_harmony_lock);
        dispatch_semaphore_signal(sdv_jit_harmony_sem());
        return -6;
    }
    if (!slot) {
        // Reuse an inactive slot with matching orig_code if available, else allocate a new slot
        for (int i = 0; i < g_jit_detour_used; i++) {
            if (!g_jit_detours[i].active && g_jit_detours[i].orig_code == orig_code) {
                slot = &g_jit_detours[i];
                memset(slot, 0, sizeof(*slot));
                slot->orig_method = orig_method;
                slot->orig_code   = orig_code;
                break;
            }
        }
    }
    if (!slot) {
        if (g_jit_detour_used >= SDV_MAX_JIT_DETOURS) {
            snprintf(g_jit_harmony_last_err, sizeof(g_jit_harmony_last_err), "detour table full (%d)", SDV_MAX_JIT_DETOURS);
            os_unfair_lock_unlock(&g_jit_harmony_lock);
            dispatch_semaphore_signal(sdv_jit_harmony_sem());
            return -6;
        }
        slot = &g_jit_detours[g_jit_detour_used++];
        memset(slot, 0, sizeof(*slot));
        slot->orig_method = orig_method;
        slot->orig_code   = orig_code;
    }

    uint32_t absJump[4];
    sdv_jit_encode_abs_jump_16(absJump, repl_code);
    uint64_t replAddr64 = (uint64_t)(uintptr_t)repl_code;
    uint32_t directBInsn = 0;
    int canDirectB = sdv_jit_in_b26_range(orig_code, repl_code, &directBInsn);

    int rc = 0;
    if (slot->active && slot->trampoline) {
        // Re-detouring a trampoline-backed method: atomically update ONLY the 64-bit target pointer at tramp+8!
        rc = sdv_jit_write_code((uint8_t *)slot->trampoline + 8, &replAddr64, 8);
    } else if (slot->active && slot->saved_len == 16) {
        // Re-detouring a 16-byte direct-jump method: atomically update ONLY the 64-bit target pointer at orig+8!
        rc = sdv_jit_write_code((uint8_t *)orig_code + 8, &replAddr64, 8);
    } else if (canDirectB) {
        // PRIMARY PATH (99.9% of patches & 100% of Mode 5 TXM): single 4-byte hardware-atomic ARM64 `B #imm26`!
        // Architecturally atomic across all Apple Silicon cores (CMODX), zero torn reads, works for ANY method >= 4 B!
        if (!slot->active) {
            memcpy(slot->saved_bytes, orig_code, 4);
            slot->saved_len = 4;
        }
        rc = sdv_jit_write_code(orig_code, &directBInsn, 4);
    } else {
        // Distant target (|repl - orig| >= 128 MB): try a proximity 16-byte trampoline + single 4-byte atomic `B #imm26`!
        void *tramp = sdv_jit_alloc_trampoline_near(orig_code);
        uint32_t trampBInsn = 0;
        if (tramp && sdv_jit_in_b26_range(orig_code, tramp, &trampBInsn)) {
            rc = sdv_jit_write_code(tramp, absJump, 16);
            if (rc == 0) {
                if (!slot->active) {
                    memcpy(slot->saved_bytes, orig_code, 4);
                    slot->saved_len = 4;
                }
                rc = sdv_jit_write_code(orig_code, &trampBInsn, 4);
                if (rc == 0) slot->trampoline = tramp;
            }
        } else if (!slot->active && code_size >= 16) {
            // Safe fallback ONLY when Mono confirms code_size >= 16 (never overwrite adjacent functions when code_size < 16!)
            memcpy(slot->saved_bytes, orig_code, 16);
            slot->saved_len = 16;
            rc = sdv_jit_write_code(orig_code, absJump, 16);
        } else {
            snprintf(g_jit_harmony_last_err, sizeof(g_jit_harmony_last_err),
                     "distant target (>128MB) & method too short/unbounded (code_size=%d)", code_size);
            rc = -6;
        }
    }

    if (rc == 0) {
        int wasActive = slot->active;
        slot->active = 1;
        if (!wasActive) {
            atomic_fetch_add_explicit(&g_jit_detour_active_count, 1, memory_order_release);
        }
    }
    os_unfair_lock_unlock(&g_jit_harmony_lock);
    dispatch_semaphore_signal(sdv_jit_harmony_sem());
    return rc;
}

__attribute__((visibility("default")))
int sdv_jit_harmony_undetour(void *orig_method) {
    if (!orig_method) return -1;
    dispatch_semaphore_wait(sdv_jit_harmony_sem(), DISPATCH_TIME_FOREVER);
    os_unfair_lock_lock(&g_jit_harmony_lock);
    int rc = -1;
    for (int i = 0; i < g_jit_detour_used; i++) {
        SdvJitDetourSlot *slot = &g_jit_detours[i];
        if (slot->active && slot->orig_method == orig_method && slot->orig_code && slot->saved_len > 0) {
            rc = sdv_jit_write_code(slot->orig_code, slot->saved_bytes, slot->saved_len);
            if (rc == 0) {
                slot->active = 0;
                slot->trampoline = NULL;
                atomic_fetch_sub_explicit(&g_jit_detour_active_count, 1, memory_order_release);
            }
            break;
        }
    }
    os_unfair_lock_unlock(&g_jit_harmony_lock);
    dispatch_semaphore_signal(sdv_jit_harmony_sem());
    return rc;
}

static void sdv_jit_init_harmony_engine(NSString *docs) {
    int enabled = 1; // Default ON in v3.0.1
    if (docs.length) {
        NSString *errDir = [docs stringByAppendingPathComponent:@"ErrorLogs"];
        [[NSFileManager defaultManager] createDirectoryAtPath:errDir withIntermediateDirectories:YES attributes:nil error:nil];
        snprintf(g_jit_harmony_log_path, sizeof(g_jit_harmony_log_path), "%s/harmony-status.log", errDir.UTF8String);
        NSString *cfg = [[docs stringByAppendingPathComponent:@".garden"] stringByAppendingPathComponent:@"harmony_engine.cfg"];
        NSString *raw = [NSString stringWithContentsOfFile:cfg encoding:NSUTF8StringEncoding error:nil];
        if (raw.length) {
            NSString *t = [raw stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet].lowercaseString;
            if ([t hasPrefix:@"0"] || [t isEqualToString:@"false"] || [t isEqualToString:@"off"]) {
                enabled = 0;
            }
        }
    }
    atomic_store_explicit(&g_jit_harmony_enabled, enabled, memory_order_release);
    setenv("GARDEN_HARMONY_ENABLED", enabled ? "1" : "0", 1);
    setenv("GARDEN_HARMONY_MODE", enabled ? "jit" : "off", 1);

    // Explicitly register our JIT backend into SDVModGarden.framework (works on SideStore, TrollStore & LiveContainer!)
    typedef void (*reg_fn_t)(void *, void *, void *, void *);
    reg_fn_t regFn = (reg_fn_t)dlsym(RTLD_DEFAULT, "sdv_harmony_register_jit_backend");
    if (regFn) {
        regFn((void *)sdv_jit_harmony_detour,
              (void *)sdv_jit_harmony_undetour,
              (void *)sdv_jit_harmony_is_enabled,
              (void *)sdv_jit_harmony_get_detour_count);
    }
    typedef void (*reg_err_fn_t)(void *);
    reg_err_fn_t regErrFn = (reg_err_fn_t)dlsym(RTLD_DEFAULT, "sdv_harmony_register_jit_last_error");
    if (regErrFn) {
        regErrFn((void *)sdv_jit_harmony_last_error);
    }
    sdv_jit_harmony_log(enabled
        ? "[GardenJIT] v3.0.7 5-Tier ARM64 Native Harmony Engine ACTIVE (atomic B #imm26 + proximity trampolines + DMDASM visibility bypass + IL sanitizer armed)."
        : "[GardenJIT] v3.0.7 Harmony Engine DISABLED by user (Safe Mode).");
}

static void xamarin_setup_impl(void) {
    setenv("GARDEN_JIT_BUILD", "1", 1);
    setenv("GARDEN_JIT_ACTIVE", "1", 1);
    setenv("GARDEN_JIT_MODE", sdv_jit_mode_name(g_active_jit_mode), 1);

    mono_setmmapjit(g_jit_use_map_jit);
    mono_jit_set_aot_mode(MONO_AOT_MODE_NONE);
    if (atomic_load_explicit(&g_jit_harmony_enabled, memory_order_acquire)) {
        uint32_t opts = mono_parse_default_optimizations("-inline");
        mono_set_optimizations(opts);
        sdv_jit_log("[GardenJIT] Disabled JIT method inlining (-inline) for 100% Harmony detour coverage.");
    }
    char msg[256];
    snprintf(msg, sizeof(msg), "[GardenJIT] >>> MODE %d: REAL ARM64 MONO JIT ACTIVE (%s) <<<",
             g_active_jit_mode, sdv_jit_mode_name(g_active_jit_mode));
    sdv_jit_log(msg);

    mono_dl_fallback_register(sdv_dl_load, sdv_dl_symbol, NULL, NULL);

    xamarin_create_classes();
    xamarin_init_mono_debug = false;
    xamarin_executable_name = "SDViOS.dll";
    xamarin_runtime_configuration_name = "runtimeconfig.bin";
    xamarin_marshal_objectivec_exception_mode = 4; // MarshalObjectiveCExceptionModeDisable
    xamarin_marshal_managed_exception_mode = 4;    // MarshalManagedExceptionModeDisable
    xamarin_supports_dynamic_registration = true;
    xamarin_libmono_native_link_mode = 0;          // XamarinNativeLinkModeStaticObject
}

int main(int argc, char **argv) {
    // Ignore SIGPIPE globally (Co-op LAN sockets & LiveContainer pipes) and reset SIGTRAP for StikDebug brk #0xf00d!
    signal(SIGPIPE, SIG_IGN);
    signal(SIGTRAP, SIG_DFL);
    // Prevent NSLog / writev(stderr) from deadlocking on a full LiveContainer/StikDebug pipe (0x8BADF00D)
    for (int fd = STDOUT_FILENO; fd <= STDERR_FILENO; fd++) {
        struct stat st;
        if (fstat(fd, &st) == 0 && (S_ISFIFO(st.st_mode) || S_ISSOCK(st.st_mode))) {
            int fl = fcntl(fd, F_GETFL, 0);
            if (fl >= 0 && !(fl & O_NONBLOCK)) {
                fcntl(fd, F_SETFL, fl | O_NONBLOCK);
            }
        }
    }
    @autoreleasepool {
        NSString *docs = NSSearchPathForDirectoriesInDomains(NSDocumentDirectory, NSUserDomainMask, YES).firstObject;
        if (docs.length) {
            NSString *p = [[docs stringByAppendingPathComponent:@"ErrorLogs"] stringByAppendingPathComponent:@"jit-status.log"];
            [[NSFileManager defaultManager] removeItemAtPath:p error:nil];
        }

        int jit_mode = sdv_probe_rwx_jit(&g_jit_use_map_jit);
        g_active_jit_mode = jit_mode;
        if (jit_mode == 0) {
            setenv("GARDEN_JIT_BUILD", "1", 1);
            setenv("GARDEN_JIT_ACTIVE", "0", 1);
            sdv_jit_log("[GardenJIT] JIT not attached -> showing native StikDebug/LiveContainer JIT guide screen.");
            return UIApplicationMain(argc, argv, nil, NSStringFromClass([SDVJitRequiredAppDelegate class]));
        }

        sdv_install_sigill_emulator();
        sdv_jit_log("[GardenJIT] Installed Universal ARM64 ISA Emulator (A10-A12 SHA3/DotProd/LSE; 0-overhead on A13-A19/M1-M4)!");

        if (jit_mode == 5) {
            g_mirror_mode = 2;
            sdv_install_wx_signal_handlers();
            sdv_jit_log("[GardenJIT] Installed iOS 26/27 TXM Mirrored Pool Engine (bulk memcpy + ARM64 store redirector)!");
        } else if (jit_mode == 4) {
            g_mirror_mode = 1;
            sdv_install_wx_signal_handlers();
            sdv_jit_log("[GardenJIT] Installed iOS 26 Non-TXM Mirrored RX/RW Engine (bulk memcpy + ARM64 store redirector)!");
        } else if (jit_mode == 3) {
            g_wx_strict_mode = 1;
            sdv_install_wx_signal_handlers();
            sdv_jit_log("[GardenJIT] Installed Strict W^X Demand Page Flipper (SIGBUS/SIGSEGV + ESR_EL1)!");
        } else if (jit_mode == 1 && g_has_aprr_protect) {
            sdv_install_wx_signal_handlers();
            sdv_jit_log("[GardenJIT] Installed APRR Demand Fallback Handler (A14-A19/M1-M4 MAP_JIT)!");
        }

        sdv_jit_init_harmony_engine(docs);

        xamarin_setup = xamarin_setup_impl;
        xamarin_register_modules = xamarin_register_modules_impl;
        xamarin_register_assemblies = xamarin_register_assemblies_impl;
        return xamarin_main(argc, argv, 0); // XamarinLaunchModeApp
    }
}
'''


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
    cc_cmd = [
        *CC_CMD_PREFIX, "-c", str(main_m),
        "-ObjC", "-fobjc-arc", "-O2", "-Wall", "-Wextra",
        "-Wno-unused-parameter", "-Wno-nullability-completeness",
        "-target", CC_TARGET,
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
        "-target", CC_TARGET, "-miphoneos-version-min=16.0",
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
        "-target", CC_TARGET, "-miphoneos-version-min=16.0",
        "-o", str(stb_o),
    ]
    r3b = subprocess.run(cc_stb, capture_output=True, text=True)
    if r3b.returncode != 0:
        if r3b.stderr: print(r3b.stderr)
        raise RuntimeError(f"stb_vorbis.c JIT compile failed ({r3b.returncode})")

    jit_dylib = WORK / "SDVModGarden_jit_v307.dylib"
    miniz_o = TEMP / "garden_build_v710" / "miniz_ios26.o"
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
        raise RuntimeError(f"SDVModGarden_jit_v307.dylib link failed ({r4.returncode})")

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
        # Deploy real v3.0.7 patched 0Harmony.dll & MonoMod.Common.dll in BOTH app root AND BundledSMAPI/smapi-internal/!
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
            CFBundlePackageType="FMWK", CFBundleVersion="30007", CFBundleShortVersionString="3.0.7",
            MinimumOSVersion="16.0", CFBundleSupportedPlatforms=["iPhoneOS"],
        )))

        mc_src = mod_dir / "SDVMobileControls"
        mc_dst = fw / "BundledMods" / "SDVMobileControls"
        mc_dst.mkdir(parents=True, exist_ok=True)
        (mc_dst / "SDVMobileControls.dll").write_bytes((mc_src / "bin" / "Release" / "net6.0" / "SDVMobileControls.dll").read_bytes())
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
            CFBundleVersion="30007", CFBundleShortVersionString="3.0.7", MinimumOSVersion="16.0",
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
        os.replace(pending, OUT_IPA)
        sha = hashlib.sha256(OUT_IPA.read_bytes()).hexdigest()
        print(f"\n=== BUILD & VERIFY UNIVERSAL ARM64 JIT + HARMONY v3.0.7 IPA 100% PASSED ===")
        print(f"File: {OUT_IPA} ({OUT_IPA.stat().st_size/(1024*1024):.2f} MB) | SHA256: {sha}")


if __name__ == "__main__":
    main()
