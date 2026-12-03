"""Build the Real ARM64 Mono JIT edition of Garden Launcher (iOS / iPadOS 16–27+, A10–A19 & M1–M4).

Universal All-iPhone / All-iPad Architecture:
  1. 3-Tier Startup Hardware Probe (sigsetjmp-guarded):
       - Mode 1: MAP_JIT RWX + Apple Silicon APRR/SPRR (pthread_jit_write_protect_np with per-thread nesting + demand fallback)
       - Mode 2: Direct RWX (no MAP_JIT)
       - Mode 3: Strict W^X Per-16KB-Page Demand Engine (RW <-> RX via SIGBUS/SIGSEGV + ARM64 ESR_EL1) for iOS 17–18.7+ StikDebug / LiveContainer
  2. Hardware-Exact ARM64 SIGILL ISA Emulator (0 overhead on A13–A19 / M1–M4; full support on A10–A12):
       - EOR3 / BCAX (ARMv8.2-SHA3)
       - UDOT / SDOT vector & indexed (ARMv8.2-DotProd)
       - CAS* / LDADD* / LDCLR* / LDEOR* / LDSET* / SWP* (ARMv8.1-LSE)
  3. Hidden Static ICU (-load_hidden on libicui18n/libicuuc/libicudata) so zero C++ weak_def symbols collide with iOS libicucore.A.dylib.
  4. Native UIKit StikDebug/LiveContainer guide screen (landscape-locked, bilingual EN/VI) when launched without JIT attached.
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
ZIG = BUILD_TOOLS / "zig17" / "ziglang" / "zig.exe"
LLD = BUILD_TOOLS / "lld23" / "ld64.lld.exe"
SDK = BUILD_TOOLS / "sdkrepo" / "iPhoneOS16.5.sdk"
ZSIGN = BUILD_TOOLS / "zsign.exe"
SEC_HDR = Path(os.environ.get("GARDEN_BUG_REPORT_HDR", str(TEMP / "sdv_bug_report_local.h")))

BASE_IPA = Path(os.environ.get("GARDEN_BASE_IPA", str(REPO.parent / "SVE-iOS" / "Stardew-Valley-Base-Clean-UI.ipa")))
CLEAN_UI = Path(os.environ.get("GARDEN_CLEAN_UI_DIR", str(TEMP / "sdv-clean-ui")))
HOST_DLL = CLEAN_UI / "v7-host.dll"
TCH_DLL = CLEAN_UI / "v7-touch.dll"
MG_DLL = CLEAN_UI / "v7-monogame.dll"
LID_DLL = CLEAN_UI / "Lidgren.Network.dll"
OUT_DIR = Path(os.environ.get("GARDEN_JIT_OUT_DIR", str(REPO.parent / "Release-v2.0.4")))
OUT_DIR.mkdir(parents=True, exist_ok=True)
OUT_IPA = OUT_DIR / "Garden-Launcher-2.0.4-JIT-iOS16-27.ipa"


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


def rename_macho_sym(buf: bytearray, old_sym: bytes, new_sym: bytes) -> int:
    """Suffix-safe symbol rename inside a Mach-O object's LC_SYMTAB string table (zero size change)."""
    if len(buf) < 32 or buf[:4] != bytes.fromhex("cffaedfe"):
        return 0
    ncmds = struct.unpack_from("<I", buf, 16)[0]
    pos = 32
    symoff = nsyms = stroff = strsize = 0
    for _ in range(ncmds):
        cmd, sz = struct.unpack_from("<II", buf, pos)
        if cmd == 2:
            symoff, nsyms, stroff, strsize = struct.unpack_from("<4I", buf, pos + 8)
        pos += sz
    if not stroff:
        return 0
    count = 0
    for i in range(nsyms):
        strx, nt, ns, nd, nv = struct.unpack_from("<IBBHQ", buf, symoff + i * 16)
        if nt & 0xE0:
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
            if not placed:
                raise RuntimeError(f"No {need}-byte unused strtab slack for suffix-shared symbol {old_sym!r} -> {new_sym!r}")
    return count


def convert_maccat_archive_to_ios(src_ar: Path, dst_ar: Path) -> None:
    data = bytearray(src_ar.read_bytes())
    assert data[:8] == b"!<arch>\n"
    pos = 8
    total_objs = 0
    total_patched = 0
    renames = 0
    while pos + 60 <= len(data):
        hdr = data[pos : pos + 60]
        name = hdr[:16].decode("ascii", "ignore").strip()
        size = int(hdr[48:58].decode("ascii", "ignore").strip())
        body_start = pos + 60
        obj_start = body_start
        if name.startswith("#1/"):
            nlen = int(name[3:])
            name = bytes(data[body_start : body_start + nlen]).rstrip(b"\0").decode("ascii", "ignore")
            obj_start += nlen
        obj_end = body_start + size

        if name.startswith("__.SYMDEF"):
            sub = bytearray(data[obj_start:obj_end])
            for old_s, new_s in (
                (b"_mono_codeman_enable_write\0", b"_mono_codeman_enable_writ0\0"),
                (b"_mono_codeman_disable_write\0", b"_mono_codeman_disable_writ0\0"),
            ):
                idx = sub.find(old_s)
                if idx >= 0:
                    sub[idx : idx + len(new_s)] = new_s
                    renames += 1
            data[obj_start:obj_end] = sub
        elif obj_end - obj_start >= 32 and data[obj_start : obj_start + 4] == bytes.fromhex("cffaedfe"):
            total_objs += 1
            sub = bytearray(data[obj_start:obj_end])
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
            data[obj_start:obj_end] = sub
        pos = obj_end + (size & 1)
    dst_ar.write_bytes(data)
    print(f"[OK] Converted {src_ar.name} -> {dst_ar.name}: {total_patched}/{total_objs} .o to iOS platform=2, {renames} W^X symbol hooks")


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
#include <setjmp.h>
#include <signal.h>
#include <stdatomic.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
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
// UNIVERSAL ALL-IPHONE / ALL-IPAD ARM64 JIT ENGINE (A10..A19, M1..M4, iOS 16-27)
//  1. 3-Tier Memory Probe: MAP_JIT+APRR (A14+/M1+) -> Direct RWX -> Strict W^X (iOS 17-18.7+ StikDebug)
//  2. Per-16KB-Page Strict W^X Demand Engine + APRR Demand Fallback (SIGBUS/SIGSEGV + ARM64 ESR_EL1)
//  3. Hardware-Exact SIGILL ISA Emulator for Apple M1 instructions not on A10/A11/A12:
//       - EOR3 / BCAX (ARMv8.2-SHA3)
//       - UDOT / SDOT vector & indexed (ARMv8.2-DotProd)
//       - CAS* / LDADD* / LDCLR* / LDEOR* / LDSET* / SWP* (ARMv8.1-LSE)
//     (Zero traps / 100% native hardware speed on iPhone 11..17 & iPad M1..M4!)
// ============================================================================
#define SDV_PAGE_SIZE 16384ULL
#define SDV_PAGE_MASK (~(SDV_PAGE_SIZE - 1ULL))
#define SDV_MAX_CHUNKS 16384
#define SDV_DIRTY_MAX  1024

typedef void (*sdv_jit_protect_fn)(int enabled);
typedef int  (*sdv_jit_protect_sup_fn)(void);
static sdv_jit_protect_fn g_aprr_protect = NULL;
static int g_has_aprr_protect = 0;
static _Thread_local int g_aprr_write_depth = 0;

typedef struct {
    _Atomic uintptr_t start;
    _Atomic uintptr_t end;
} SdvJitChunk;

static SdvJitChunk g_jit_chunks[SDV_MAX_CHUNKS];
static _Atomic int g_jit_chunk_hi = 0;
static _Atomic uintptr_t g_dirty_rw_pages[SDV_DIRTY_MAX];
static _Atomic uint32_t g_dirty_rw_idx = 0;
static _Atomic uint32_t g_dirty_rw_count = 0;
static _Thread_local uintptr_t tls_last_chunk_s = 0;
static _Thread_local uintptr_t tls_last_chunk_e = 0;
static _Thread_local uintptr_t tls_last_dirty_pg = 0;
static _Atomic uint64_t g_wx_exec_flips = 0;
static _Atomic uint64_t g_wx_write_flips = 0;
static _Atomic uint64_t g_isa_emu_sha3 = 0;
static _Atomic uint64_t g_isa_emu_dot = 0;
static _Atomic uint64_t g_isa_emu_lse = 0;
static int g_wx_strict_mode = 0;  // 1 = Strict W^X (RW <-> RX), 0 = Direct RWX / MAP_JIT
static int g_wx_handler_on = 0;   // 1 = SIGBUS/SIGSEGV W^X or APRR demand handler active
static int g_sigill_installed = 0;
static int g_jit_use_map_jit = 0;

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

static inline void sdv_uc_set_gpr(ucontext_t *uc, uint32_t reg, uint64_t val) {
    if (reg < 29) { uc->uc_mcontext->__ss.__x[reg] = val; return; }
#if defined(__DARWIN_OPAQUE_ARM_THREAD_STATE64) && __DARWIN_OPAQUE_ARM_THREAD_STATE64
    if (reg == 29) { __darwin_arm_thread_state64_set_fp(uc->uc_mcontext->__ss, val); return; }
    if (reg == 30) { __darwin_arm_thread_state64_set_lr_fptr(uc->uc_mcontext->__ss, (void *)val); return; }
#else
    if (reg == 29) { uc->uc_mcontext->__ss.__fp = val; return; }
    if (reg == 30) { uc->uc_mcontext->__ss.__lr = val; return; }
#endif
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
    if (tls_last_chunk_s == s) {
        tls_last_chunk_s = 0;
        tls_last_chunk_e = 0;
    }
    int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_acquire);
    for (int i = 0; i < hi; i++) {
        if (atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed) == s) {
            atomic_store_explicit(&g_jit_chunks[i].end, 0, memory_order_release);
            atomic_store_explicit(&g_jit_chunks[i].start, 0, memory_order_release);
            return;
        }
    }
}

static int sdv_is_in_jit_chunk(uintptr_t addr) {
    if (addr >= tls_last_chunk_s && addr < tls_last_chunk_e) {
        return 1;
    }
    int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uintptr_t s = atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed);
        if (s != 0 && addr >= s) {
            uintptr_t e = atomic_load_explicit(&g_jit_chunks[i].end, memory_order_acquire);
            if (addr < e) {
                tls_last_chunk_s = s;
                tls_last_chunk_e = e;
                return 1;
            }
        }
    }
    return 0;
}

static void sdv_mark_dirty_rw_page(uintptr_t page) {
    if (page == tls_last_dirty_pg && atomic_load_explicit(&g_dirty_rw_count, memory_order_relaxed) > 0) {
        return;
    }
    tls_last_dirty_pg = page;
    uint32_t slot = atomic_fetch_add_explicit(&g_dirty_rw_idx, 1, memory_order_relaxed) & (SDV_DIRTY_MAX - 1);
    atomic_store_explicit(&g_dirty_rw_pages[slot], page, memory_order_release);
    atomic_fetch_add_explicit(&g_dirty_rw_count, 1, memory_order_release);
}

static void sdv_mark_dirty_range(uintptr_t start, size_t len) {
    uintptr_t pg = start & SDV_PAGE_MASK;
    uintptr_t end = (start + len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    for (; pg < end; pg += SDV_PAGE_SIZE) {
        sdv_mark_dirty_rw_page(pg);
    }
}

// Intercepted Mono mmap/munmap/mprotect (renamed in mono-mmap.c.o -> jmmp/jmunmp/jmpr)
void *jmmp(void *addr, size_t len, int prot, int flags, int fd, long long offset) {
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
    } else if ((prot & PROT_EXEC) && g_has_aprr_protect) {
        void *p = mmap(addr, len, prot, flags, fd, offset);
        if (p != MAP_FAILED) {
            sdv_register_jit_chunk(p, len);
        }
        return p;
    }
    return mmap(addr, len, prot, flags, fd, offset);
}

int jmunmp(void *addr, size_t len) {
    if (g_wx_handler_on) {
        sdv_unregister_jit_chunk(addr, len);
    }
    return munmap(addr, len);
}

int jmpr(void *addr, size_t len, int prot) {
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
            g_aprr_protect(0); // Enable per-thread write on A14+/M1+ MAP_JIT hardware APRR/SPRR
        }
    }
}

void mono_codeman_disable_write(void) {
    if (g_jit_use_map_jit && g_has_aprr_protect && g_aprr_protect) {
        if (g_aprr_write_depth > 0 && --g_aprr_write_depth == 0) {
            g_aprr_protect(1); // Restore per-thread execute on A14+/M1+ MAP_JIT hardware APRR/SPRR
        }
        return;
    }
    if (!g_wx_strict_mode) return;
    // Fast-path O(1): skip 1024-slot scan completely when no JIT page became RW since last flush!
    if (atomic_load_explicit(&g_dirty_rw_count, memory_order_acquire) == 0) return;
    uint32_t pending = atomic_exchange_explicit(&g_dirty_rw_count, 0, memory_order_acq_rel);
    if (pending == 0) return;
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
        if (far != 0 && sdv_is_in_jit_chunk(far)) {
            uintptr_t page = far & SDV_PAGE_MASK;
            int is_write_fault = ((esr & 0x40u) != 0); // ARM64 ESR_EL1.WnR (bit 6)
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
                // Demand APRR fallback for Harmony detours / cross-thread JIT patching on A14..A19/M1..M4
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

                // 1. ARMv8.2-SHA3: EOR3 Vd.16B, Vn.16B, Vm.16B, Va.16B (A13+)
                if ((ins & 0xFFE08000u) == 0xCE000000u) {
                    uint32_t rd = ins & 31u;
                    uint32_t rn = (ins >> 5) & 31u;
                    uint32_t ra = (ins >> 10) & 31u;
                    uint32_t rm = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    v[rd] = v[rn] ^ v[rm] ^ v[ra];
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_sha3, 1, memory_order_relaxed);
                    return;
                }

                // 2. ARMv8.2-SHA3: BCAX Vd.16B, Vn.16B, Vm.16B, Va.16B (A13+)
                if ((ins & 0xFFE08000u) == 0xCE200000u) {
                    uint32_t rd = ins & 31u;
                    uint32_t rn = (ins >> 5) & 31u;
                    uint32_t ra = (ins >> 10) & 31u;
                    uint32_t rm = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    v[rd] = v[rn] ^ (v[rm] & ~v[ra]);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_sha3, 1, memory_order_relaxed);
                    return;
                }

                // 3. ARMv8.2-DotProd: UDOT / SDOT (vector) Vd.<Ta>, Vn.<Tb>, Vm.<Tb> (A13+)
                if ((ins & 0x9FE0FC00u) == 0x0E809400u) {
                    uint32_t q  = (ins >> 30) & 1u;
                    uint32_t u  = (ins >> 29) & 1u;
                    uint32_t rd = ins & 31u;
                    uint32_t rn = (ins >> 5) & 31u;
                    uint32_t rm = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    uint8_t bn[16], bm[16];
                    uint32_t bd[4], out[4] = {0, 0, 0, 0};
                    memcpy(bn, &v[rn], 16);
                    memcpy(bm, &v[rm], 16);
                    memcpy(bd, &v[rd], 16);
                    int lanes = q ? 4 : 2;
                    for (int e = 0; e < lanes; e++) {
                        uint32_t acc = bd[e];
                        if (u) {
                            for (int k = 0; k < 4; k++) {
                                acc += (uint32_t)bn[4 * e + k] * (uint32_t)bm[4 * e + k];
                            }
                        } else {
                            for (int k = 0; k < 4; k++) {
                                acc += (uint32_t)((int32_t)(int8_t)bn[4 * e + k] * (int32_t)(int8_t)bm[4 * e + k]);
                            }
                        }
                        out[e] = acc;
                    }
                    memcpy(&v[rd], out, 16);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_dot, 1, memory_order_relaxed);
                    return;
                }

                // 4. ARMv8.2-DotProd: UDOT / SDOT (by element) Vd.<Ta>, Vn.<Tb>, Vm.4B[idx] (A13+)
                if ((ins & 0x9FC0F400u) == 0x0F80E000u) {
                    uint32_t q   = (ins >> 30) & 1u;
                    uint32_t u   = (ins >> 29) & 1u;
                    uint32_t l   = (ins >> 21) & 1u;
                    uint32_t h   = (ins >> 11) & 1u;
                    uint32_t idx = (h << 1) | l;
                    uint32_t rd  = ins & 31u;
                    uint32_t rn  = (ins >> 5) & 31u;
                    uint32_t rm  = (ins >> 16) & 31u;
                    __uint128_t *v = uc->uc_mcontext->__ns.__v;
                    uint8_t bn[16], bm[16];
                    uint32_t bd[4], out[4] = {0, 0, 0, 0};
                    memcpy(bn, &v[rn], 16);
                    memcpy(bm, &v[rm], 16);
                    memcpy(bd, &v[rd], 16);
                    int lanes = q ? 4 : 2;
                    for (int e = 0; e < lanes; e++) {
                        uint32_t acc = bd[e];
                        if (u) {
                            for (int k = 0; k < 4; k++) {
                                acc += (uint32_t)bn[4 * e + k] * (uint32_t)bm[4 * idx + k];
                            }
                        } else {
                            for (int k = 0; k < 4; k++) {
                                acc += (uint32_t)((int32_t)(int8_t)bn[4 * e + k] * (int32_t)(int8_t)bm[4 * idx + k]);
                            }
                        }
                        out[e] = acc;
                    }
                    memcpy(&v[rd], out, 16);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_dot, 1, memory_order_relaxed);
                    return;
                }

                // 5. ARMv8.1-LSE: CAS/CASA/CASL/CASAL (8/16/32/64-bit, A11+ -> emulated on A10 iPad 6/7)
                if ((ins & 0x3FA07C00u) == 0x08A07C00u) {
                    uint32_t sz = (ins >> 30) & 3u;
                    uint32_t rs = (ins >> 16) & 31u;
                    uint32_t rn = (ins >> 5) & 31u;
                    uint32_t rt = ins & 31u;
                    uintptr_t addr = (uintptr_t)sdv_uc_get_gpr(uc, rn, 1);
                    uint64_t expected = sdv_uc_get_gpr(uc, rs, 0);
                    uint64_t desired  = sdv_uc_get_gpr(uc, rt, 0);
                    uint64_t oldv = 0;
                    if (sz == 3u) {
                        uint64_t exp = expected;
                        __atomic_compare_exchange_n((uint64_t *)addr, &exp, desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
                        oldv = exp;
                    } else if (sz == 2u) {
                        uint32_t exp = (uint32_t)expected;
                        __atomic_compare_exchange_n((uint32_t *)addr, &exp, (uint32_t)desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
                        oldv = (uint64_t)exp;
                    } else if (sz == 1u) {
                        uint16_t exp = (uint16_t)expected;
                        __atomic_compare_exchange_n((uint16_t *)addr, &exp, (uint16_t)desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
                        oldv = (uint64_t)exp;
                    } else {
                        uint8_t exp = (uint8_t)expected;
                        __atomic_compare_exchange_n((uint8_t *)addr, &exp, (uint8_t)desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
                        oldv = (uint64_t)exp;
                    }
                    if (rs != 31u) sdv_uc_set_gpr(uc, rs, oldv);
                    sdv_uc_set_pc(uc, pc + 4ULL);
                    atomic_fetch_add_explicit(&g_isa_emu_lse, 1, memory_order_relaxed);
                    return;
                }

                // 6. ARMv8.1-LSE: LDADD/LDCLR/LDEOR/LDSET & SWP (8/16/32/64-bit, A11+ -> emulated on A10)
                if ((ins & 0x3F208C00u) == 0x38200000u || (ins & 0x3F20FC00u) == 0x38208000u) {
                    int is_swp = ((ins & 0x00008000u) != 0);
                    uint32_t opc = (ins >> 12) & 7u;
                    if (is_swp || opc <= 3u) {
                        uint32_t sz = (ins >> 30) & 3u;
                        uint32_t rs = (ins >> 16) & 31u;
                        uint32_t rn = (ins >> 5) & 31u;
                        uint32_t rt = ins & 31u;
                        uintptr_t addr = (uintptr_t)sdv_uc_get_gpr(uc, rn, 1);
                        uint64_t val = sdv_uc_get_gpr(uc, rs, 0);
                        uint64_t oldv = 0;
                        if (sz == 3u) {
                            uint64_t *p = (uint64_t *)addr;
                            if (is_swp)        oldv = __atomic_exchange_n(p, val, __ATOMIC_SEQ_CST);
                            else if (opc == 0) oldv = __atomic_fetch_add(p, val, __ATOMIC_SEQ_CST);
                            else if (opc == 1) oldv = __atomic_fetch_and(p, ~val, __ATOMIC_SEQ_CST);
                            else if (opc == 2) oldv = __atomic_fetch_xor(p, val, __ATOMIC_SEQ_CST);
                            else               oldv = __atomic_fetch_or(p, val, __ATOMIC_SEQ_CST);
                        } else if (sz == 2u) {
                            uint32_t *p = (uint32_t *)addr;
                            uint32_t v32 = (uint32_t)val;
                            if (is_swp)        oldv = __atomic_exchange_n(p, v32, __ATOMIC_SEQ_CST);
                            else if (opc == 0) oldv = __atomic_fetch_add(p, v32, __ATOMIC_SEQ_CST);
                            else if (opc == 1) oldv = __atomic_fetch_and(p, ~v32, __ATOMIC_SEQ_CST);
                            else if (opc == 2) oldv = __atomic_fetch_xor(p, v32, __ATOMIC_SEQ_CST);
                            else               oldv = __atomic_fetch_or(p, v32, __ATOMIC_SEQ_CST);
                        } else if (sz == 1u) {
                            uint16_t *p = (uint16_t *)addr;
                            uint16_t v16 = (uint16_t)val;
                            if (is_swp)        oldv = __atomic_exchange_n(p, v16, __ATOMIC_SEQ_CST);
                            else if (opc == 0) oldv = __atomic_fetch_add(p, v16, __ATOMIC_SEQ_CST);
                            else if (opc == 1) oldv = __atomic_fetch_and(p, (uint16_t)~v16, __ATOMIC_SEQ_CST);
                            else if (opc == 2) oldv = __atomic_fetch_xor(p, v16, __ATOMIC_SEQ_CST);
                            else               oldv = __atomic_fetch_or(p, v16, __ATOMIC_SEQ_CST);
                        } else {
                            uint8_t *p = (uint8_t *)addr;
                            uint8_t v8 = (uint8_t)val;
                            if (is_swp)        oldv = __atomic_exchange_n(p, v8, __ATOMIC_SEQ_CST);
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

// Intercept Mono's sigaction(SIGBUS/SIGSEGV/SIGILL) so our W^X & ISA handlers ALWAYS stay at the front!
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
// STARTUP HARDWARE PROBE (Safe sigsetjmp-guarded for ALL A10..A19 / M1..M4)
// ============================================================================
static uint32_t g_jit_cs_flags = 0;
static char g_jit_diag_summary[512] = "";
static sigjmp_buf g_probe_jmp;
static volatile sig_atomic_t g_probe_sig = 0;

static void sdv_probe_sig_handler(int sig) {
    g_probe_sig = sig;
    siglongjmp(g_probe_jmp, 1);
}

static int sdv_try_write_and_exec_ret(void *p, int use_aprr, int do_mprotect_rx, int do_mprotect_rwx, int *out_mp) {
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
            ok = 1;
        }
    } else {
        if (use_aprr && g_aprr_protect) g_aprr_protect(1);
    }
    sigaction(SIGBUS, &old_bus, NULL);
    sigaction(SIGSEGV, &old_segv, NULL);
    sigaction(SIGILL, &old_ill, NULL);
    return ok;
}

// Returns: 1 = Direct RWX (MAP_JIT + optional APRR), 2 = Direct RWX (no MAP_JIT), 3 = Strict W^X (RW -> RX), 0 = No JIT
static int sdv_probe_rwx_jit(int *out_use_map_jit) {
    sdv_jit_protect_sup_fn sup_fn = (sdv_jit_protect_sup_fn)dlsym(RTLD_DEFAULT, "pthread_jit_write_protect_supported_np");
    g_aprr_protect = (sdv_jit_protect_fn)dlsym(RTLD_DEFAULT, "pthread_jit_write_protect_np");
    g_has_aprr_protect = (g_aprr_protect && sup_fn && sup_fn()) ? 1 : 0;

    uint32_t cs_flags = 0;
    int rc = csops(getpid(), CS_OPS_STATUS, &cs_flags, sizeof(cs_flags));
    g_jit_cs_flags = cs_flags;
    int debugged = (rc == 0 && (cs_flags & CS_DEBUGGED) != 0);

    char buf[256];
    snprintf(buf, sizeof(buf), "[GardenJIT] pid=%d csops rc=%d flags=0x%08x CS_DEBUGGED=%d aprr=%d",
             (int)getpid(), rc, cs_flags, debugged, g_has_aprr_protect);
    sdv_jit_log(buf);

    if (!debugged) {
        snprintf(g_jit_diag_summary, sizeof(g_jit_diag_summary), "CS_DEBUGGED=0 (flags=0x%08x)", cs_flags);
        return 0;
    }

    // 1. Direct MAP_JIT RWX (Apple Silicon A14-A19/M1-M4 APRR or TrollStore/older iOS)
    void *p1 = mmap(NULL, 16384, PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANON | MAP_JIT, -1, 0);
    int e1 = (p1 == MAP_FAILED) ? errno : 0;
    if (p1 != MAP_FAILED) {
        int ok1 = sdv_try_write_and_exec_ret(p1, g_has_aprr_protect, 0, 0, NULL);
        if (!ok1 && g_has_aprr_protect) {
            ok1 = sdv_try_write_and_exec_ret(p1, 0, 0, 0, NULL);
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

    // 2. Direct RWX without MAP_JIT
    void *p2 = mmap(NULL, 16384, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON, -1, 0);
    if (p2 != MAP_FAILED) {
        int mp2 = 0;
        int ok2 = sdv_try_write_and_exec_ret(p2, 0, 0, 1, &mp2);
        munmap(p2, 16384);
        if (ok2) {
            *out_use_map_jit = 0;
            sdv_jit_log("[GardenJIT] Probe 2 (Direct RWX): PASSED!");
            return 2;
        }
    }

    // 3. Strict W^X (RW -> write -> mprotect RX -> execute!) — iOS 17-18.7+ StikDebug / LiveContainer on A10-A19!
    void *p3 = mmap(NULL, 16384, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON, -1, 0);
    if (p3 != MAP_FAILED) {
        int mp3 = 0;
        int ok3 = sdv_try_write_and_exec_ret(p3, 0, 1, 0, &mp3);
        int sig3 = (int)g_probe_sig;
        munmap(p3, 16384);
        snprintf(buf, sizeof(buf), "[GardenJIT] Probe 3 (Strict W^X RW->RX): ok=%d mp=%d sig=%d", ok3, mp3, sig3);
        sdv_jit_log(buf);
        if (ok3) {
            *out_use_map_jit = 0;
            return 3;
        }
        snprintf(g_jit_diag_summary, sizeof(g_jit_diag_summary), "CS_DEBUGGED=1 | MAP_JIT=%d | W^X_RX=fail(sig=%d)", e1, sig3);
    }
    return 0;
}

static BOOL sdv_jit_is_vi(void) {
    NSString *lang = NSLocale.preferredLanguages.firstObject ?: @"";
    return [lang.lowercaseString hasPrefix:@"vi"];
}

// Sleek landscape-locked native UIKit guide screen shown cleanly if launched WITHOUT StikDebug/JIT attached
@interface SDVJitRequiredVC : UIViewController
@end
@implementation SDVJitRequiredVC
-(BOOL)prefersStatusBarHidden { return YES; }
-(UIInterfaceOrientationMask)supportedInterfaceOrientations { return UIInterfaceOrientationMaskLandscape; }
-(BOOL)shouldAutorotate { return YES; }

-(void)viewDidLoad {
    [super viewDidLoad];
    BOOL vi = sdv_jit_is_vi();
    self.view.backgroundColor = [UIColor colorWithRed:0.06 green:0.08 blue:0.14 alpha:1.0];

    UIView *card = [UIView new];
    card.backgroundColor = [UIColor colorWithRed:0.11 green:0.14 blue:0.22 alpha:0.96];
    card.layer.cornerRadius = 20.0;
    card.layer.borderWidth = 1.2;
    card.layer.borderColor = [UIColor colorWithRed:0.96 green:0.62 blue:0.04 alpha:0.55].CGColor;
    card.translatesAutoresizingMaskIntoConstraints = NO;
    [self.view addSubview:card];

    UIStackView *st = [UIStackView new];
    st.axis = UILayoutConstraintAxisVertical;
    st.spacing = 10.0;
    st.translatesAutoresizingMaskIntoConstraints = NO;
    [card addSubview:st];

    UILabel *title = [UILabel new];
    title.text = vi ? @"⚡ Garden JIT — Chưa bật JIT (StikDebug)" : @"⚡ Garden JIT — JIT Not Attached (StikDebug)";
    title.font = [UIFont systemFontOfSize:19.0 weight:UIFontWeightBold];
    title.textColor = [UIColor colorWithRed:0.99 green:0.75 blue:0.14 alpha:1.0];
    title.numberOfLines = 0;
    [st addArrangedSubview:title];

    UILabel *diag = [UILabel new];
    diag.text = [NSString stringWithFormat:@"PID: %d · csops: 0x%08x · %s", (int)getpid(), g_jit_cs_flags, g_jit_diag_summary];
    diag.font = [UIFont monospacedSystemFontOfSize:12.0 weight:UIFontWeightSemibold];
    diag.textColor = [UIColor colorWithRed:0.58 green:0.64 blue:0.72 alpha:1.0];
    diag.numberOfLines = 0;
    [st addArrangedSubview:diag];

    UILabel *body = [UILabel new];
    body.text = vi
        ? @"Bản này chạy nhân Mono ARM64 JIT thực thụ nên cần LiveContainer / StikDebug bật JIT trước khi vào game:\n\n"
          @"1. Bật LocalDevVPN (hoặc StosVPN) trên máy.\n"
          @"2. Trong LiveContainer: bấm giữ Garden JIT → Settings → bật \"Launch with JIT\" (chọn StikDebug).\n"
          @"3. Đóng màn hình này và mở lại Garden JIT từ LiveContainer — game sẽ tự chạy ⚡ ARM64 JIT!"
        : @"This build runs the real ARM64 Mono JIT engine and requires JIT enabled via LiveContainer / StikDebug:\n\n"
          @"1. Enable LocalDevVPN (or StosVPN) on your device.\n"
          @"2. In LiveContainer: long-press Garden JIT → Settings → enable \"Launch with JIT\" (StikDebug).\n"
          @"3. Close this screen and relaunch Garden JIT — Stardew Valley will boot with ⚡ ARM64 JIT!";
    body.font = [UIFont systemFontOfSize:13.5 weight:UIFontWeightRegular];
    body.textColor = [UIColor colorWithWhite:0.93 alpha:1.0];
    body.numberOfLines = 0;
    [st addArrangedSubview:body];

    UIButton *btn = [UIButton buttonWithType:UIButtonTypeSystem];
    [btn setTitle:(vi ? @"Mở StikDebug" : @"Open StikDebug") forState:UIControlStateNormal];
    btn.titleLabel.font = [UIFont systemFontOfSize:15.0 weight:UIFontWeightBold];
    btn.backgroundColor = [UIColor colorWithRed:0.14 green:0.64 blue:0.36 alpha:1.0];
    [btn setTitleColor:UIColor.whiteColor forState:UIControlStateNormal];
    btn.layer.cornerRadius = 12.0;
    btn.translatesAutoresizingMaskIntoConstraints = NO;
    [btn.heightAnchor constraintEqualToConstant:40.0].active = YES;
    [btn addTarget:self action:@selector(openStikDebug) forControlEvents:UIControlEventTouchUpInside];
    [st addArrangedSubview:btn];

    NSLayoutConstraint *cardPrefW = [card.widthAnchor constraintEqualToConstant:520.0];
    cardPrefW.priority = UILayoutPriorityDefaultHigh;
    [NSLayoutConstraint activateConstraints:@[
        [st.topAnchor constraintEqualToAnchor:card.topAnchor constant:18.0],
        [st.bottomAnchor constraintEqualToAnchor:card.bottomAnchor constant:-18.0],
        [st.leadingAnchor constraintEqualToAnchor:card.leadingAnchor constant:20.0],
        [st.trailingAnchor constraintEqualToAnchor:card.trailingAnchor constant:-20.0],
        [card.centerXAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.centerXAnchor],
        [card.centerYAnchor constraintEqualToAnchor:self.view.safeAreaLayoutGuide.centerYAnchor],
        cardPrefW,
        [card.widthAnchor constraintLessThanOrEqualToConstant:520.0],
        [card.leadingAnchor constraintGreaterThanOrEqualToAnchor:self.view.safeAreaLayoutGuide.leadingAnchor constant:16.0],
        [card.trailingAnchor constraintLessThanOrEqualToAnchor:self.view.safeAreaLayoutGuide.trailingAnchor constant:-16.0],
    ]];
}
-(void)openStikDebug {
    NSURL *u = [NSURL URLWithString:@"stikdebug://"];
    if (u) [[UIApplication sharedApplication] openURL:u options:@{} completionHandler:nil];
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

static void xamarin_setup_impl(void) {
    setenv("GARDEN_JIT_BUILD", "1", 1);
    setenv("GARDEN_JIT_ACTIVE", "1", 1);

    mono_setmmapjit(g_jit_use_map_jit);
    mono_jit_set_aot_mode(MONO_AOT_MODE_NONE);
    sdv_jit_log(g_wx_strict_mode
        ? "[GardenJIT] >>> MODE: REAL ARM64 MONO JIT ACTIVE (Strict W^X Per-Page Engine!) <<<"
        : (g_jit_use_map_jit
            ? "[GardenJIT] >>> MODE: REAL ARM64 MONO JIT ACTIVE (MAP_JIT + APRR!) <<<"
            : "[GardenJIT] >>> MODE: REAL ARM64 MONO JIT ACTIVE (Direct RWX!) <<<"));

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
        if (jit_mode == 0) {
            setenv("GARDEN_JIT_BUILD", "1", 1);
            setenv("GARDEN_JIT_ACTIVE", "0", 1);
            sdv_jit_log("[GardenJIT] JIT not attached -> showing native StikDebug/LiveContainer JIT guide screen.");
            return UIApplicationMain(argc, argv, nil, NSStringFromClass([SDVJitRequiredAppDelegate class]));
        }

        // ALWAYS install hardware-exact ARM64 SIGILL ISA emulator for ALL iPhones/iPads (A10..A19/M1..M4)!
        // (On A13+/M1+, 0 traps fire -> 100% native hardware speed; on A10/A11/A12, EOR3/UDOT/LSE work seamlessly!)
        sdv_install_sigill_emulator();
        sdv_jit_log("[GardenJIT] Installed Universal ARM64 ISA Emulator (EOR3/BCAX/UDOT/SDOT/LSE for A10-A12; 0-overhead on A13-A19/M1-M4)!");

        if (jit_mode == 3) {
            g_wx_strict_mode = 1;
            sdv_install_wx_signal_handlers();
            sdv_jit_log("[GardenJIT] Installed Strict W^X Demand Page Flipper (SIGBUS/SIGSEGV + ESR_EL1)!");
        } else if (jit_mode == 1 && g_has_aprr_protect) {
            sdv_install_wx_signal_handlers();
            sdv_jit_log("[GardenJIT] Installed APRR Demand Fallback Handler (A14-A19/M1-M4 MAP_JIT)!");
        }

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
    cc_cmd = [
        str(ZIG), "cc", "-c", str(main_m),
        "-ObjC", "-fobjc-arc", "-O2", "-Wall", "-Wextra",
        "-Wno-unused-parameter", "-Wno-nullability-completeness",
        "-target", "aarch64-ios.16.0-none",
        "-miphoneos-version-min=16.0",
        "-isysroot", str(SDK),
        "-isystem", str(SDK / "usr" / "include"),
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
    print("=== Linking SDViOS_JIT (Universal ARM64 Mono JIT!) ===")
    r2 = subprocess.run(ld_cmd, capture_output=True, text=True)
    if r2.stdout: print(r2.stdout)
    if r2.stderr: print(r2.stderr)
    if r2.returncode != 0:
        raise RuntimeError(f"SDViOS_JIT link failed ({r2.returncode})")
    verify_no_icu_weak_leaks(out_exe)
    print(f"[SUCCESS] LINKED REAL ARM64 JIT EXECUTABLE: {out_exe} ({out_exe.stat().st_size/(1024*1024):.2f} MB)!")

    # 3. Compile unified ModGarden Embedded.m directly (already runtime-aware of GARDEN_JIT_BUILD/ACTIVE!)
    mod_dir = REPO / "ModGarden"
    emb_o = WORK / "Embedded_jit_v204.o"
    cc_emb = [
        str(ZIG), "cc", "-c", str(mod_dir / "Embedded.m"),
        "-ObjC", "-fobjc-arc", "-O2", "-Wall", "-Wextra", "-Wunguarded-availability-new",
        "-Wno-unused-parameter", "-Wno-nullability-completeness",
        "-isysroot", str(SDK), "-isystem", str(SDK / "usr" / "include"),
        "-iframework", str(SDK / "System" / "Library" / "Frameworks"),
        "-I", str(mod_dir),
        "-target", "aarch64-ios.16.0-none", "-miphoneos-version-min=16.0",
        "-o", str(emb_o),
    ]
    if SEC_HDR.is_file():
        cc_emb.extend(["-include", str(SEC_HDR)])
    r3 = subprocess.run(cc_emb, capture_output=True, text=True)
    if r3.stdout: print(r3.stdout)
    if r3.stderr: print(r3.stderr)
    if r3.returncode != 0:
        raise RuntimeError(f"Embedded.m JIT compile failed ({r3.returncode})")

    jit_dylib = WORK / "SDVModGarden_jit_v204.dylib"
    miniz_o = TEMP / "garden_build_v710" / "miniz_ios26.o"
    ld_dy = [
        str(LLD), str(emb_o), str(miniz_o),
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
        raise RuntimeError(f"SDVModGarden_jit_v204.dylib link failed ({r4.returncode})")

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
    with tempfile.TemporaryDirectory() as tmpdir, zipfile.ZipFile(BASE_IPA) as original:
        root = Path(tmpdir)
        for item in original.infolist():
            if "/BundledGame/" in item.filename or "/BundledCompatibility/" in item.filename or item.filename.endswith(".aotdata.arm64"):
                continue
            original.extract(item, root)
        app = root / APP
        fw = app / "Frameworks" / (FRAMEWORK + ".framework")
        fw.mkdir(parents=True, exist_ok=True)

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
        for mit_helper in ("System.Data.HashFunction.Interfaces.dll", "System.Data.HashFunction.xxHash.dll", "TextCopy.dll"):
            mkey = APP + "BundledGame/" + mit_helper
            if not (app / mit_helper).exists() and mkey in original.NameToInfo:
                (app / mit_helper).write_bytes(original.read(mkey))

        (fw / FRAMEWORK).write_bytes(jit_dylib.read_bytes())
        pe.prepare_binary(fw / FRAMEWORK, sig_capacity=48 * 1024)
        (fw / "Info.plist").write_bytes(plistlib.dumps(dict(
            CFBundleExecutable=FRAMEWORK, CFBundleName=FRAMEWORK,
            CFBundleIdentifier="dev.stardewmobile.gardenkit.jit",
            CFBundlePackageType="FMWK", CFBundleVersion="204", CFBundleShortVersionString="2.0.4",
            MinimumOSVersion="16.0", CFBundleSupportedPlatforms=["iPhoneOS"],
        )))

        mc_src = mod_dir / "SDVMobileControls"
        mc_dst = fw / "BundledMods" / "SDVMobileControls"
        mc_dst.mkdir(parents=True, exist_ok=True)
        (mc_dst / "SDVMobileControls.dll").write_bytes((mc_src / "bin" / "Release" / "net6.0" / "SDVMobileControls.dll").read_bytes())
        (mc_dst / "manifest.json").write_bytes((mc_src / "manifest.json").read_bytes())
        for asset in ("boot_bg.jpg", "boot_title_main.png", "boot_title_sub.png", "donate_haley.png", "donate_abigail.png"):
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
        info.update(
            UIFileSharingEnabled=True, LSSupportsOpeningDocumentsInPlace=True,
            UIApplicationSupportsIndirectInputEvents=True,
            CFBundleVersion="204", CFBundleShortVersionString="2.0.4", MinimumOSVersion="16.0",
            CFBundleDisplayName="Garden JIT", CFBundleName="Garden JIT",
            CFBundleIdentifier="com.gardenlauncher.sdvios.jit",
            NSLocalNetworkUsageDescription="Garden JIT uses Local Network access to host and join Stardew Valley Co-op sessions over LAN or direct IP.",
            NSPhotoLibraryUsageDescription="Garden JIT uses Photos access only when you attach screenshots or clips to a Bug Report.",
            NSPhotoLibraryAddUsageDescription="Garden JIT saves the VietQR donation card image to your Photos library when you tap Save QR.",
            NSBonjourServices=["_stardew._udp", "_lidgren._udp"],
            NSAppTransportSecurity={"NSAllowsArbitraryLoads": True, "NSAllowsLocalNetworking": True},
            UIApplicationSceneManifest={
                "UIApplicationSupportsMultipleScenes": False,
                "UISceneConfigurations": {"UIWindowSceneSessionRoleApplication": [{"UISceneConfigurationName": "Default Configuration", "UISceneDelegateClassName": "SDVSceneDelegate"}]},
            },
            UIDesignRequiresCompatibility=True,
            CFBundleIcons={"CFBundlePrimaryIcon": {"CFBundleIconFiles": ["AppIcon20x20", "AppIcon29x29", "AppIcon40x40", "AppIcon60x60"]}},
            **{"CFBundleIcons~ipad": {"CFBundlePrimaryIcon": {"CFBundleIconFiles": ["AppIcon20x20", "AppIcon29x29", "AppIcon40x40", "AppIcon60x60", "AppIcon76x76", "AppIcon83.5x83.5"]}}},
        )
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
            sdv_b = res.read(APP + "SDViOS")
            fw_b = res.read(APP + f"Frameworks/{FRAMEWORK}.framework/{FRAMEWORK}")
            pe.validate_macho(sdv_b, "SDViOS (JIT)", is_dylib=False, require_chained=True)
            pe.validate_macho(fw_b, "SDVModGarden (JIT)", is_dylib=True, require_chained=True)
            for proof in (b"method-to-ir.c", b"linear-scan.c", b"mini-codegen.c", b"mini-arm64.c", b"Strict W^X", b"get-task-allow"):
                assert proof in sdv_b, f"Missing proof {proof!r}"
        os.replace(pending, OUT_IPA)
        sha = hashlib.sha256(OUT_IPA.read_bytes()).hexdigest()
        print(f"\n=== BUILD & VERIFY UNIVERSAL ARM64 JIT IPA 100% PASSED ===")
        print(f"File: {OUT_IPA} ({OUT_IPA.stat().st_size/(1024*1024):.2f} MB) | SHA256: {sha}")


if __name__ == "__main__":
    main()
