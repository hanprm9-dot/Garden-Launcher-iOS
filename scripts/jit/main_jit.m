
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
extern void *mono_compile_method_checked(void *method, void *error);
extern const char *mono_error_get_message(void *error);
extern void mono_error_cleanup(void *error);
extern char *mono_method_full_name(void *method, int signature);
extern void *mono_threads_enter_gc_unsafe_region_internal(void *stackdata);
extern void mono_threads_exit_gc_unsafe_region_internal(void *cookie, void *stackdata);
extern int mono_method_can_access_field(void *method, void *field);
extern int mono_method_can_access_method(void *method, void *called);
extern void mono_assembly_load_friends(void *assembly);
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
#define SDV_TXM_MAX_SLABS 4
#define SDV_PAGEZERO_GUARD_LIMIT 0x100000ULL

typedef void (*sdv_jit_protect_fn)(int enabled);
typedef int  (*sdv_jit_protect_sup_fn)(void);
static sdv_jit_protect_fn g_aprr_protect = NULL;
static int g_has_aprr_protect = 0;
static _Thread_local int g_aprr_write_depth = 0;

typedef struct {
    _Atomic uint32_t  seq; // odd = write in progress, even = stable (prevents ABA torn reads!)
    _Atomic uintptr_t start;
    _Atomic uintptr_t end;
} SdvJitChunk;

typedef struct {
    _Atomic uint32_t  seq; // odd = write in progress, even = stable (prevents ABA torn reads!)
    _Atomic uintptr_t rx_start;
    _Atomic uintptr_t rx_end;
    _Atomic intptr_t  rw_delta; // rw_addr = rx_addr + rw_delta
} SdvMirrorChunk;

typedef struct {
    uintptr_t rx_base;
    uintptr_t rw_base;
    size_t    size;
    size_t    bump;
} sdv_txm_slab_t;

typedef struct {
    uintptr_t rx_addr;
    size_t    len;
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

// TXM Pre-Allocated Dual-Mapped Multi-Slab Pool state (Mode 5)
static os_unfair_lock g_txm_pool_lock = OS_UNFAIR_LOCK_INIT;
static sdv_txm_slab_t g_txm_slabs[SDV_TXM_MAX_SLABS];
static _Atomic int    g_txm_slab_count = 0;
static uintptr_t      g_txm_rx_base = 0;    // Slab 0 RX base (compat/logging)
static uintptr_t      g_txm_rw_base = 0;    // Slab 0 RW base (compat/logging)
static size_t         g_txm_pool_size = 0;  // Total bytes across all slabs
static SdvTxmFreeSpan g_txm_free[SDV_TXM_FREE_MAX];
static int            g_txm_free_count = 0;
static _Atomic uint32_t g_txm_exhausted_logs = 0;
static _Atomic uint32_t g_low_ptr_guard_logged = 0;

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
        uint32_t seq = atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_relaxed);
        if (seq & 1u) continue;
        if (atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed) != 0) continue;
        if (atomic_compare_exchange_strong_explicit(&g_jit_chunks[i].seq, &seq, seq + 1u, memory_order_acq_rel, memory_order_relaxed)) {
            if (atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed) == 0) {
                atomic_store_explicit(&g_jit_chunks[i].start, s, memory_order_relaxed);
                atomic_store_explicit(&g_jit_chunks[i].end, e, memory_order_relaxed);
                atomic_store_explicit(&g_jit_chunks[i].seq, seq + 2u, memory_order_release);
                int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_relaxed);
                while (i + 1 > hi && !atomic_compare_exchange_weak_explicit(&g_jit_chunk_hi, &hi, i + 1, memory_order_release, memory_order_relaxed)) {}
                return;
            }
            atomic_store_explicit(&g_jit_chunks[i].seq, seq + 2u, memory_order_release);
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
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uint32_t seq = atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_acquire);
        if (seq & 1u) continue;
        if (atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed) != s) continue;
        if (atomic_compare_exchange_strong_explicit(&g_jit_chunks[i].seq, &seq, seq + 1u, memory_order_acq_rel, memory_order_relaxed)) {
            if (atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed) == s) {
                atomic_store_explicit(&g_jit_chunks[i].end, 0, memory_order_relaxed);
                atomic_store_explicit(&g_jit_chunks[i].start, 0, memory_order_relaxed);
                atomic_fetch_add_explicit(&g_jit_chunk_gen, 1, memory_order_release);
                atomic_store_explicit(&g_jit_chunks[i].seq, seq + 2u, memory_order_release);
                return;
            }
            atomic_store_explicit(&g_jit_chunks[i].seq, seq + 2u, memory_order_release);
        }
    }
}

static int sdv_is_in_jit_chunk_notls(uintptr_t addr) {
    int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uint32_t s1 = atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_acquire);
        if (s1 & 1u) continue;
        uintptr_t s = atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed);
        uintptr_t e = atomic_load_explicit(&g_jit_chunks[i].end, memory_order_relaxed);
        atomic_thread_fence(memory_order_acquire);
        uint32_t s2 = atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_relaxed);
        if (s1 == s2 && s != 0 && addr >= s && addr < e) {
            return 1;
        }
    }
    return 0;
}

// Cached by SDVModGarden at normal init; callable from its crash handler.
// Bounded snapshots only: never wait for a writer interrupted by this signal,
// and never use the normal JIT lookup's thread-local caches (TLVP_LOAD).
__attribute__((visibility("default")))
int sdv_jit_crash_find_rx_region(uintptr_t addr, uintptr_t *base, uintptr_t *end) {
    int slabs = atomic_load_explicit(&g_txm_slab_count, memory_order_acquire);
    if (slabs > SDV_TXM_MAX_SLABS) slabs = SDV_TXM_MAX_SLABS;
    for (int i = 0; i < slabs; i++) {
        uintptr_t s = g_txm_slabs[i].rx_base;
        size_t len = g_txm_slabs[i].size; // Bounds immutable after slab publication.
        if (s && addr >= s && addr - s < len) {
            *base = s;
            *end = s + len;
            return 1;
        }
    }
    int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uint32_t seq = atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_acquire);
        if (seq & 1u) continue;
        uintptr_t s = atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed);
        uintptr_t e = atomic_load_explicit(&g_jit_chunks[i].end, memory_order_relaxed);
        atomic_thread_fence(memory_order_acquire);
        if (seq == atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_relaxed) &&
            s && addr >= s && addr < e) {
            *base = s;
            *end = e;
            return 1;
        }
    }
    return 0;
}

static int sdv_is_in_jit_chunk(uintptr_t addr) {
    uint64_t gen = atomic_load_explicit(&g_jit_chunk_gen, memory_order_acquire);
    if (tls_last_chunk_gen == gen && addr >= tls_last_chunk_s && addr < tls_last_chunk_e) return 1;
    int hi = atomic_load_explicit(&g_jit_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uint32_t s1 = atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_acquire);
        if (s1 & 1u) continue;
        uintptr_t s = atomic_load_explicit(&g_jit_chunks[i].start, memory_order_relaxed);
        uintptr_t e = atomic_load_explicit(&g_jit_chunks[i].end, memory_order_relaxed);
        atomic_thread_fence(memory_order_acquire);
        uint32_t s2 = atomic_load_explicit(&g_jit_chunks[i].seq, memory_order_relaxed);
        if (s1 == s2 && s != 0 && addr >= s && addr < e) {
            tls_last_chunk_s = s;
            tls_last_chunk_e = e;
            tls_last_chunk_gen = gen;
            return 1;
        }
    }
    return 0;
}

static void sdv_register_mirror_chunk(uintptr_t rx, size_t len, uintptr_t rw) {
    uintptr_t e = (rx + len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    intptr_t delta = (intptr_t)(rw - rx);
    for (int i = 0; i < SDV_MAX_CHUNKS; i++) {
        uint32_t seq = atomic_load_explicit(&g_mirror_chunks[i].seq, memory_order_relaxed);
        if (seq & 1u) continue;
        if (atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed) != 0) continue;
        if (atomic_compare_exchange_strong_explicit(&g_mirror_chunks[i].seq, &seq, seq + 1u, memory_order_acq_rel, memory_order_relaxed)) {
            if (atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed) == 0) {
                atomic_store_explicit(&g_mirror_chunks[i].rx_start, rx, memory_order_relaxed);
                atomic_store_explicit(&g_mirror_chunks[i].rw_delta, delta, memory_order_relaxed);
                atomic_store_explicit(&g_mirror_chunks[i].rx_end, e, memory_order_relaxed);
                atomic_store_explicit(&g_mirror_chunks[i].seq, seq + 2u, memory_order_release);
                int hi = atomic_load_explicit(&g_mirror_chunk_hi, memory_order_relaxed);
                while (i + 1 > hi && !atomic_compare_exchange_weak_explicit(&g_mirror_chunk_hi, &hi, i + 1, memory_order_release, memory_order_relaxed)) {}
                return;
            }
            atomic_store_explicit(&g_mirror_chunks[i].seq, seq + 2u, memory_order_release);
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
        uint32_t seq = atomic_load_explicit(&g_mirror_chunks[i].seq, memory_order_acquire);
        if (seq & 1u) continue;
        if (atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed) != rx) continue;
        if (atomic_compare_exchange_strong_explicit(&g_mirror_chunks[i].seq, &seq, seq + 1u, memory_order_acq_rel, memory_order_relaxed)) {
            if (atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed) == rx) {
                uintptr_t e = atomic_load_explicit(&g_mirror_chunks[i].rx_end, memory_order_relaxed);
                intptr_t d = atomic_load_explicit(&g_mirror_chunks[i].rw_delta, memory_order_relaxed);
                atomic_store_explicit(&g_mirror_chunks[i].rx_end, 0, memory_order_relaxed);
                atomic_store_explicit(&g_mirror_chunks[i].rx_start, 0, memory_order_relaxed);
                atomic_store_explicit(&g_mirror_chunks[i].rw_delta, 0, memory_order_relaxed);
                atomic_fetch_add_explicit(&g_mirror_chunk_gen, 1, memory_order_release);
                atomic_store_explicit(&g_mirror_chunks[i].seq, seq + 2u, memory_order_release);
                if (out_rw) *out_rw = (uintptr_t)((intptr_t)rx + d);
                if (out_len) *out_len = (e > rx) ? (size_t)(e - rx) : 0;
                return 1;
            }
            atomic_store_explicit(&g_mirror_chunks[i].seq, seq + 2u, memory_order_release);
        }
    }
    return 0;
}

static inline void *sdv_txm_rx_to_rw_inline(uintptr_t addr) {
    // Strictly async-signal-safe: pure C loop over <=4 static slabs, ZERO TLS, ZERO locks, ZERO ObjC
    int n = g_txm_slab_count;
    if (n > SDV_TXM_MAX_SLABS) n = SDV_TXM_MAX_SLABS;
    for (int s = 0; s < n; s++) {
        uintptr_t base = g_txm_slabs[s].rx_base;
        size_t sz = g_txm_slabs[s].size;
        if (sz != 0 && addr >= base && (addr - base) < sz) {
            return (void *)(g_txm_slabs[s].rw_base + (addr - base));
        }
    }
    return NULL;
}

static inline void *sdv_mirror_rx_to_rw_notls(uintptr_t addr) {
    if (g_mirror_mode == 2) {
        return sdv_txm_rx_to_rw_inline(addr);
    }
    int hi = atomic_load_explicit(&g_mirror_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uint32_t s1 = atomic_load_explicit(&g_mirror_chunks[i].seq, memory_order_acquire);
        if (s1 & 1u) continue;
        uintptr_t s = atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed);
        uintptr_t e = atomic_load_explicit(&g_mirror_chunks[i].rx_end, memory_order_relaxed);
        intptr_t  d = atomic_load_explicit(&g_mirror_chunks[i].rw_delta, memory_order_relaxed);
        atomic_thread_fence(memory_order_acquire);
        uint32_t s2 = atomic_load_explicit(&g_mirror_chunks[i].seq, memory_order_relaxed);
        if (s1 == s2 && s != 0 && addr >= s && addr < e) {
            return (void *)((intptr_t)addr + d);
        }
    }
    return NULL;
}

static inline void *sdv_mirror_rx_to_rw(uintptr_t addr) {
    if (g_mirror_mode == 2) {
        return sdv_txm_rx_to_rw_inline(addr);
    }
    uint64_t gen = atomic_load_explicit(&g_mirror_chunk_gen, memory_order_acquire);
    if (tls_mir_gen == gen && addr >= tls_mir_s && addr < tls_mir_e) {
        return (void *)((intptr_t)addr + tls_mir_delta);
    }
    int hi = atomic_load_explicit(&g_mirror_chunk_hi, memory_order_acquire);
    if (hi > SDV_MAX_CHUNKS) hi = SDV_MAX_CHUNKS;
    for (int i = 0; i < hi; i++) {
        uint32_t s1 = atomic_load_explicit(&g_mirror_chunks[i].seq, memory_order_acquire);
        if (s1 & 1u) continue;
        uintptr_t s = atomic_load_explicit(&g_mirror_chunks[i].rx_start, memory_order_relaxed);
        uintptr_t e = atomic_load_explicit(&g_mirror_chunks[i].rx_end, memory_order_relaxed);
        intptr_t  d = atomic_load_explicit(&g_mirror_chunks[i].rw_delta, memory_order_relaxed);
        atomic_thread_fence(memory_order_acquire);
        uint32_t s2 = atomic_load_explicit(&g_mirror_chunks[i].seq, memory_order_relaxed);
        if (s1 == s2 && s != 0 && addr >= s && addr < e) {
            tls_mir_s = s;
            tls_mir_e = e;
            tls_mir_delta = d;
            tls_mir_gen = gen;
            return (void *)((intptr_t)addr + d);
        }
    }
    return NULL;
}

static inline int sdv_mirror_copy_range(uintptr_t rx_dst, const void *src, size_t n, int use_move) {
    void *rw0 = sdv_mirror_rx_to_rw(rx_dst);
    if (!rw0) return 0;
    uintptr_t src_addr = (uintptr_t)src;
    void *rw1 = (n > 1) ? sdv_mirror_rx_to_rw(rx_dst + n - 1) : rw0;
    if (rw1 && (uintptr_t)rw1 == (uintptr_t)rw0 + n - 1) {
        const void *eff_src = src;
        if (use_move) {
            // Translate src to its RW alias when both lie in the same contiguous mirror so memmove detects overlap!
            void *rw_src0 = sdv_mirror_rx_to_rw(src_addr);
            void *rw_src1 = (rw_src0 && n > 1) ? sdv_mirror_rx_to_rw(src_addr + n - 1) : rw_src0;
            if (rw_src0 && rw_src1 && (uintptr_t)rw_src1 == (uintptr_t)rw_src0 + n - 1) {
                eff_src = rw_src0;
            }
            memmove(rw0, eff_src, n);
        } else {
            memcpy(rw0, eff_src, n);
        }
        sys_icache_invalidate((void *)rx_dst, n);
        return 1;
    }
    // Cross-chunk Mode 4 fallback: handle backward-copy when overlapping rx_dst > src_addr!
    const uint8_t *sp = (const uint8_t *)src;
    if (use_move && rx_dst > src_addr && rx_dst < src_addr + n) {
        size_t rem = n;
        while (rem > 0) {
            uintptr_t last = rx_dst + rem - 1;
            size_t page_off = (size_t)(last & (SDV_PAGE_SIZE - 1ULL)) + 1;
            size_t chunk = (page_off < rem) ? page_off : rem;
            size_t off = rem - chunk;
            void *rwp = sdv_mirror_rx_to_rw(rx_dst + off);
            if (!rwp) return 0;
            const void *sptr = sdv_mirror_rx_to_rw(src_addr + off);
            memmove(rwp, sptr ? sptr : (const void *)(sp + off), chunk);
            rem -= chunk;
        }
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
        const void *sptr = use_move ? sdv_mirror_rx_to_rw(src_addr + off) : NULL;
        if (use_move) memmove(rwp, sptr ? sptr : (const void *)(sp + off), chunk);
        else memcpy(rwp, sp + off, chunk);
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
    int slab_count = g_txm_slab_count;
    if (slab_count <= 0 || g_txm_pool_size == 0 || len == 0 || len > SIZE_MAX - SDV_PAGE_SIZE) {
        errno = ENOMEM;
        return MAP_FAILED;
    }
    if (slab_count > SDV_TXM_MAX_SLABS) slab_count = SDV_TXM_MAX_SLABS;
    size_t aligned = (len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    os_unfair_lock_lock(&g_txm_pool_lock);
    uintptr_t rx_addr = 0;
    uintptr_t rw_addr = 0;
    // 1. Best-fit scan of recycled free spans across all slabs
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
        rx_addr = g_txm_free[best_i].rx_addr;
        if (g_txm_free[best_i].len == aligned) {
            g_txm_free[best_i] = g_txm_free[--g_txm_free_count];
        } else {
            g_txm_free[best_i].rx_addr += aligned;
            g_txm_free[best_i].len -= aligned;
        }
        rw_addr = (uintptr_t)sdv_txm_rx_to_rw_inline(rx_addr);
    } else {
        // 2. Bump-allocate from the first slab with sufficient headroom
        for (int s = 0; s < slab_count; s++) {
            size_t bump = g_txm_slabs[s].bump;
            size_t sz = g_txm_slabs[s].size;
            if (bump <= sz && aligned <= (sz - bump)) {
                rx_addr = g_txm_slabs[s].rx_base + bump;
                rw_addr = g_txm_slabs[s].rw_base + bump;
                g_txm_slabs[s].bump = bump + aligned;
                break;
            }
        }
    }
    os_unfair_lock_unlock(&g_txm_pool_lock);
    if (rx_addr == 0 || rw_addr == 0) {
        uint32_t cnt = atomic_fetch_add_explicit(&g_txm_exhausted_logs, 1, memory_order_relaxed) + 1;
        if (cnt <= 5 || (cnt & 63u) == 0) {
            char buf[192];
            snprintf(buf, sizeof(buf),
                     "[GardenJIT] TXM Mode 5 pool EXHAUSTED (req=%zu total=%zu MB slabs=%d)",
                     aligned, g_txm_pool_size / (1024 * 1024), slab_count);
            sdv_jit_log(buf);
        }
        errno = ENOMEM;
        return MAP_FAILED;
    }
    // Zero through RW mirror (also wipes 0x69 TXM debugserver preparation marker bytes!)
    memset((void *)rw_addr, 0, aligned);
    sys_icache_invalidate((void *)rx_addr, aligned);
    return (void *)rx_addr;
}

static int sdv_txm_pool_free(void *addr, size_t len) {
    uintptr_t a = (uintptr_t)addr;
    int slab_count = g_txm_slab_count;
    if (slab_count <= 0) return 0;
    if (slab_count > SDV_TXM_MAX_SLABS) slab_count = SDV_TXM_MAX_SLABS;
    int slab_idx = -1;
    for (int s = 0; s < slab_count; s++) {
        uintptr_t base = g_txm_slabs[s].rx_base;
        size_t sz = g_txm_slabs[s].size;
        if (sz != 0 && a >= base && (a - base) < sz) {
            slab_idx = s;
            break;
        }
    }
    if (slab_idx < 0) return 0;

    sdv_txm_slab_t *slab = &g_txm_slabs[slab_idx];
    uintptr_t slab_start = slab->rx_base;
    uintptr_t slab_end = slab->rx_base + slab->size;
    size_t max_rem = (size_t)(slab_end - a);
    size_t aligned;
    if (len == 0) return 1;
    if (len > SIZE_MAX - SDV_PAGE_SIZE) {
        aligned = max_rem;
    } else {
        aligned = (len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
        if (aligned == 0) return 1;
        if (aligned > max_rem) aligned = max_rem;
    }

    os_unfair_lock_lock(&g_txm_pool_lock);
    // 1. Full 2-sided / 3-way bridge coalescing strictly within the owning slab
    //    (NEVER coalesce across distinct slabs even if RX ranges happen to be VA-adjacent!)
    int left_i = -1, right_i = -1;
    for (int i = 0; i < g_txm_free_count; i++) {
        uintptr_t f_addr = g_txm_free[i].rx_addr;
        if (f_addr < slab_start || f_addr >= slab_end) continue;
        if (f_addr + g_txm_free[i].len == a) left_i = i;
        else if (a + aligned == f_addr) right_i = i;
    }
    int merged_idx = -1;
    uintptr_t bump_addr = slab_start + slab->bump;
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
        g_txm_free[right_i].rx_addr = a;
        g_txm_free[right_i].len += aligned;
        merged_idx = right_i;
    } else if (a + aligned == bump_addr) {
        slab->bump = (size_t)(a - slab_start);
    } else if (g_txm_free_count < SDV_TXM_FREE_MAX) {
        merged_idx = g_txm_free_count++;
        g_txm_free[merged_idx].rx_addr = a;
        g_txm_free[merged_idx].len = aligned;
    } else {
        // Table full fallback: replace smallest span if newly freed span is larger
        int min_i = 0;
        for (int i = 1; i < g_txm_free_count; i++) {
            if (g_txm_free[i].len < g_txm_free[min_i].len) min_i = i;
        }
        if (aligned > g_txm_free[min_i].len) {
            g_txm_free[min_i].rx_addr = a;
            g_txm_free[min_i].len = aligned;
            merged_idx = min_i;
        }
    }
    // 2. Cascade shrink this slab's bump across any free spans now touching its bump tail
    if (merged_idx >= 0 && g_txm_free[merged_idx].rx_addr + g_txm_free[merged_idx].len == (slab_start + slab->bump)) {
        slab->bump = (size_t)(g_txm_free[merged_idx].rx_addr - slab_start);
        g_txm_free[merged_idx] = g_txm_free[--g_txm_free_count];
    }
    int shrunk = 1;
    while (shrunk) {
        shrunk = 0;
        uintptr_t cur_bump_addr = slab_start + slab->bump;
        for (int i = 0; i < g_txm_free_count; i++) {
            uintptr_t f_addr = g_txm_free[i].rx_addr;
            if (f_addr < slab_start || f_addr >= slab_end) continue;
            if (f_addr + g_txm_free[i].len == cur_bump_addr) {
                slab->bump = (size_t)(f_addr - slab_start);
                g_txm_free[i] = g_txm_free[--g_txm_free_count];
                shrunk = 1;
                break;
            }
        }
    }
    os_unfair_lock_unlock(&g_txm_pool_lock);
    return 1;
}

static void sdv_mark_dirty_rw_page_notls(uintptr_t page) {
    uint32_t slot = atomic_fetch_add_explicit(&g_dirty_rw_idx, 1, memory_order_relaxed) & (SDV_DIRTY_MAX - 1);
    atomic_store_explicit(&g_dirty_rw_pages[slot], page, memory_order_release);
    atomic_fetch_add_explicit(&g_dirty_rw_count, 1, memory_order_release);
}

static void sdv_mark_dirty_rw_page(uintptr_t page) {
    uint64_t fgen = atomic_load_explicit(&g_dirty_flush_gen, memory_order_acquire);
    if (page == tls_last_dirty_pg && tls_last_dirty_gen == fgen &&
        atomic_load_explicit(&g_dirty_rw_count, memory_order_relaxed) > 0) return;
    tls_last_dirty_pg = page;
    tls_last_dirty_gen = fgen;
    sdv_mark_dirty_rw_page_notls(page);
}

static void sdv_mark_dirty_range(uintptr_t start, size_t len) {
    uintptr_t pg = start & SDV_PAGE_MASK;
    uintptr_t end = (start + len + SDV_PAGE_SIZE - 1ULL) & SDV_PAGE_MASK;
    for (; pg < end; pg += SDV_PAGE_SIZE) sdv_mark_dirty_rw_page(pg);
}

static inline void sdv_log_low_ptr_guard_once(const char *fn, const void *dst, const void *src, size_t n) {
    if (atomic_exchange_explicit(&g_low_ptr_guard_logged, 1, memory_order_relaxed) == 0) {
        char buf[256];
        snprintf(buf, sizeof(buf),
                 "[GardenJIT] GUARD: blocked %s low-page __PAGEZERO ptr dst=%p src=%p len=%zu (likely JIT pool OOM / NULL+offset)",
                 fn, dst, src, n);
        sdv_jit_log(buf);
    }
}

// Fast-path bulk write wrappers for Mono JIT codegen objects in Dual-Mapped Mirror Modes (Modes 4 & 5)
void *jmcpy0(void *dst, const void *src, size_t n) {
    if (__builtin_expect(n == 0, 0)) return dst;
    if (__builtin_expect((uintptr_t)dst < SDV_PAGEZERO_GUARD_LIMIT || (uintptr_t)src < SDV_PAGEZERO_GUARD_LIMIT, 0)) {
        sdv_log_low_ptr_guard_once("jmcpy0", dst, src, n);
        return dst;
    }
    if (__builtin_expect(g_mirror_mode != 0, 0)) {
        if (__builtin_expect(sdv_mirror_copy_range((uintptr_t)dst, src, n, 0), 0)) {
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return dst;
        }
    }
    return memcpy(dst, src, n);
}

void *jmmov00(void *dst, const void *src, size_t n) {
    if (__builtin_expect(n == 0, 0)) return dst;
    if (__builtin_expect((uintptr_t)dst < SDV_PAGEZERO_GUARD_LIMIT || (uintptr_t)src < SDV_PAGEZERO_GUARD_LIMIT, 0)) {
        sdv_log_low_ptr_guard_once("jmmov00", dst, src, n);
        return dst;
    }
    if (__builtin_expect(g_mirror_mode != 0, 0)) {
        if (__builtin_expect(sdv_mirror_copy_range((uintptr_t)dst, src, n, 1), 0)) {
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return dst;
        }
    }
    return memmove(dst, src, n);
}

void *jmset0(void *dst, int c, size_t n) {
    if (__builtin_expect(n == 0, 0)) return dst;
    if (__builtin_expect((uintptr_t)dst < SDV_PAGEZERO_GUARD_LIMIT, 0)) {
        sdv_log_low_ptr_guard_once("jmset0", dst, NULL, n);
        return dst;
    }
    if (__builtin_expect(g_mirror_mode != 0, 0)) {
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
    if (__builtin_expect(n == 0, 0)) return;
    if (__builtin_expect((uintptr_t)dst < SDV_PAGEZERO_GUARD_LIMIT, 0)) {
        sdv_log_low_ptr_guard_once("jbzer0", dst, NULL, n);
        return;
    }
    if (__builtin_expect(g_mirror_mode != 0, 0)) {
        if (__builtin_expect(sdv_mirror_set_range((uintptr_t)dst, 0, n), 0)) {
            atomic_fetch_add_explicit(&g_mirror_bulk_writes, 1, memory_order_relaxed);
            return;
        }
    }
    memset(dst, 0, n);
}

extern void memset_pattern16(void *b, const void *pattern16, size_t len);
void jmset_pattern160(void *dst, const void *pattern16, size_t n) {
    if (__builtin_expect(n == 0, 0)) return;
    if (__builtin_expect((uintptr_t)dst < SDV_PAGEZERO_GUARD_LIMIT || (uintptr_t)pattern16 < SDV_PAGEZERO_GUARD_LIMIT, 0)) {
        sdv_log_low_ptr_guard_once("jmset_pattern160", dst, pattern16, n);
        return;
    }
    if (__builtin_expect(g_mirror_mode != 0, 0)) {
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
        void *rw_end = sdv_mirror_rx_to_rw_notls(rx_dst + n - 1);
        if (!rw_end || (uintptr_t)rw_end != (uintptr_t)rw_dst + n - 1) {
            const uint8_t *sb = (const uint8_t *)src;
            for (size_t i = 0; i < n; i++) {
                uint8_t *db = (uint8_t *)sdv_mirror_rx_to_rw_notls(rx_dst + i);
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
        void *line_rw = sdv_mirror_rx_to_rw_notls(line_rx);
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
        void *rw1 = sdv_mirror_rx_to_rw_notls(base_rx);
        void *rw2 = sdv_mirror_rx_to_rw_notls(base_rx + esz);
        if (!rw1 || !rw2 || !sdv_mirror_rx_to_rw_notls(base_rx + esz - 1) || !sdv_mirror_rx_to_rw_notls(base_rx + 2 * esz - 1)) return 0;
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
        if (nbytes > 1 && !sdv_mirror_rx_to_rw_notls(far + nbytes - 1)) return 0;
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
        if (nbytes > 1 && !sdv_mirror_rx_to_rw_notls(far + nbytes - 1)) return 0;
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
        if (nbytes > 1 && !sdv_mirror_rx_to_rw_notls(far + nbytes - 1)) return 0;
        if ((ins >> 15) & 1u) __atomic_thread_fence(__ATOMIC_RELEASE); // STLXR release semantics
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
        void *rw2 = sdv_mirror_rx_to_rw_notls(far + esz);
        if (!rw2 || !sdv_mirror_rx_to_rw_notls(far + esz - 1) || !sdv_mirror_rx_to_rw_notls(far + 2 * esz - 1)) return 0;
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
        if (nbytes > 1 && !sdv_mirror_rx_to_rw_notls(far + nbytes - 1)) return 0;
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
            if (nbytes > 1 && !sdv_mirror_rx_to_rw_notls(far + nbytes - 1)) return 0;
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
    // Strictly async-signal-safe: ZERO _Thread_local accesses (avoids _tlv_get_addr -> calloc deadlock!)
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
            void *rw_far = sdv_mirror_rx_to_rw_notls(far);
            if (rw_far != NULL && sdv_emulate_mirror_store(uc, far, rw_far)) {
                atomic_fetch_add_explicit(&g_mirror_store_traps, 1, memory_order_relaxed);
                atomic_fetch_add_explicit(&g_wx_write_flips, 1, memory_order_relaxed);
                return;
            }
        }

        if ((g_wx_strict_mode || (g_jit_use_map_jit && g_has_aprr_protect && g_aprr_protect))
            && far != 0 && sdv_is_in_jit_chunk_notls(far)) {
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
                        sdv_mark_dirty_rw_page_notls(page);
                        atomic_fetch_add_explicit(&g_wx_write_flips, 1, memory_order_relaxed);
                        return;
                    }
                }
            } else if (g_jit_use_map_jit && g_has_aprr_protect && g_aprr_protect) {
                if (ec == 0x20 || ec == 0x21) {
                    g_aprr_protect(1);
                    sys_icache_invalidate((void *)page, SDV_PAGE_SIZE);
                    atomic_fetch_add_explicit(&g_wx_exec_flips, 1, memory_order_relaxed);
                    return;
                }
                if ((ec == 0x24 || ec == 0x25) && is_write_fault) {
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
                    size_t nbytes = (size_t)(1u << sz);
                    if (addr >= 0x10000ULL && (addr & (nbytes - 1u)) == 0) {
                        uintptr_t op_addr = addr;
                        int is_mir = 0;
                        int mir_ok = 1;
                        if (g_mirror_mode != 0) {
                            void *rw = sdv_mirror_rx_to_rw_notls(addr);
                            if (rw != NULL) {
                                if (nbytes > 1 && !sdv_mirror_rx_to_rw_notls(addr + nbytes - 1)) mir_ok = 0;
                                else { op_addr = (uintptr_t)rw; is_mir = 1; }
                            }
                        }
                        if (mir_ok) {
                            uint64_t expected = sdv_uc_get_gpr(uc, rs, 0), desired = sdv_uc_get_gpr(uc, rt, 0), oldv = 0;
                            if (sz == 3u)      { uint64_t exp = expected;           __atomic_compare_exchange_n((uint64_t *)op_addr, &exp, desired,           0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = exp; }
                            else if (sz == 2u) { uint32_t exp = (uint32_t)expected; __atomic_compare_exchange_n((uint32_t *)op_addr, &exp, (uint32_t)desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = (uint64_t)exp; }
                            else if (sz == 1u) { uint16_t exp = (uint16_t)expected; __atomic_compare_exchange_n((uint16_t *)op_addr, &exp, (uint16_t)desired, 0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = (uint64_t)exp; }
                            else               { uint8_t  exp = (uint8_t)expected;  __atomic_compare_exchange_n((uint8_t *)op_addr,  &exp, (uint8_t)desired,  0, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST); oldv = (uint64_t)exp; }
                            if (is_mir) sys_icache_invalidate((void *)addr, nbytes);
                            if (rs != 31u) sdv_uc_set_gpr(uc, rs, oldv);
                            sdv_uc_set_pc(uc, pc + 4ULL);
                            atomic_fetch_add_explicit(&g_isa_emu_lse, 1, memory_order_relaxed);
                            return;
                        }
                    }
                }
                // 6. ARMv8.1-LSE: LDADD/LDCLR/LDEOR/LDSET & SWP
                if ((ins & 0x3F208C00u) == 0x38200000u || (ins & 0x3F20FC00u) == 0x38208000u) {
                    int is_swp = ((ins & 0x00008000u) != 0);
                    uint32_t opc = (ins >> 12) & 7u;
                    if (is_swp || opc <= 3u) {
                        uint32_t sz = (ins >> 30) & 3u, rs = (ins >> 16) & 31u, rn = (ins >> 5) & 31u, rt = ins & 31u;
                        uintptr_t addr = (uintptr_t)sdv_uc_get_gpr(uc, rn, 1);
                        size_t nbytes = (size_t)(1u << sz);
                        if (addr >= 0x10000ULL && (addr & (nbytes - 1u)) == 0) {
                            uintptr_t op_addr = addr;
                            int is_mir = 0;
                            int mir_ok = 1;
                            if (g_mirror_mode != 0) {
                                void *rw = sdv_mirror_rx_to_rw_notls(addr);
                                if (rw != NULL) {
                                    if (nbytes > 1 && !sdv_mirror_rx_to_rw_notls(addr + nbytes - 1)) mir_ok = 0;
                                    else { op_addr = (uintptr_t)rw; is_mir = 1; }
                                }
                            }
                            if (mir_ok) {
                                uint64_t val = sdv_uc_get_gpr(uc, rs, 0), oldv = 0;
                                if (sz == 3u) {
                                    uint64_t *p = (uint64_t *)op_addr;
                                    if (is_swp) oldv = __atomic_exchange_n(p, val, __ATOMIC_SEQ_CST);
                                    else if (opc == 0) oldv = __atomic_fetch_add(p, val, __ATOMIC_SEQ_CST);
                                    else if (opc == 1) oldv = __atomic_fetch_and(p, ~val, __ATOMIC_SEQ_CST);
                                    else if (opc == 2) oldv = __atomic_fetch_xor(p, val, __ATOMIC_SEQ_CST);
                                    else               oldv = __atomic_fetch_or(p, val, __ATOMIC_SEQ_CST);
                                } else if (sz == 2u) {
                                    uint32_t *p = (uint32_t *)op_addr, v32 = (uint32_t)val;
                                    if (is_swp) oldv = __atomic_exchange_n(p, v32, __ATOMIC_SEQ_CST);
                                    else if (opc == 0) oldv = __atomic_fetch_add(p, v32, __ATOMIC_SEQ_CST);
                                    else if (opc == 1) oldv = __atomic_fetch_and(p, ~v32, __ATOMIC_SEQ_CST);
                                    else if (opc == 2) oldv = __atomic_fetch_xor(p, v32, __ATOMIC_SEQ_CST);
                                    else               oldv = __atomic_fetch_or(p, v32, __ATOMIC_SEQ_CST);
                                } else if (sz == 1u) {
                                    uint16_t *p = (uint16_t *)op_addr, v16 = (uint16_t)val;
                                    if (is_swp) oldv = __atomic_exchange_n(p, v16, __ATOMIC_SEQ_CST);
                                    else if (opc == 0) oldv = __atomic_fetch_add(p, v16, __ATOMIC_SEQ_CST);
                                    else if (opc == 1) oldv = __atomic_fetch_and(p, (uint16_t)~v16, __ATOMIC_SEQ_CST);
                                    else if (opc == 2) oldv = __atomic_fetch_xor(p, v16, __ATOMIC_SEQ_CST);
                                    else               oldv = __atomic_fetch_or(p, v16, __ATOMIC_SEQ_CST);
                                } else {
                                    uint8_t *p = (uint8_t *)op_addr, v8 = (uint8_t)val;
                                    if (is_swp) oldv = __atomic_exchange_n(p, v8, __ATOMIC_SEQ_CST);
                                    else if (opc == 0) oldv = __atomic_fetch_add(p, v8, __ATOMIC_SEQ_CST);
                                    else if (opc == 1) oldv = __atomic_fetch_and(p, (uint8_t)~v8, __ATOMIC_SEQ_CST);
                                    else if (opc == 2) oldv = __atomic_fetch_xor(p, v8, __ATOMIC_SEQ_CST);
                                    else               oldv = __atomic_fetch_or(p, v8, __ATOMIC_SEQ_CST);
                                }
                                if (is_mir) sys_icache_invalidate((void *)addr, nbytes);
                                if (rt != 31u) sdv_uc_set_gpr(uc, rt, oldv);
                                sdv_uc_set_pc(uc, pc + 4ULL);
                                atomic_fetch_add_explicit(&g_isa_emu_lse, 1, memory_order_relaxed);
                                return;
                            }
                        }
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
static int g_jit_txm_pre = -2;
static int g_jit_txm_iok = -2;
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
    CFStringRef keys[3] = { CFSTR("TXM"), CFSTR("TXMCode"), CFSTR("TXMData") };
    for (int i = 0; i < 3; i++) {
        CFTypeRef prop = pCreateProp(entry, keys[i], kCFAllocatorDefault, 0);
        if (prop) {
            CFRelease(prop);
            pRelease(entry);
            return 1;
        }
    }
    pRelease(entry);
    // Sandbox or redacted device-tree may hide TXM entries; return inconclusive (-1) so hw.machine fallback runs
    return -1;
}

static int sdv_detect_txm_preboot(void) {
    @autoreleasepool {
        NSFileManager *fm = [NSFileManager defaultManager];
        NSString *activeRaw = [NSString stringWithContentsOfFile:@"/private/preboot/active" encoding:NSUTF8StringEncoding error:nil];
        if (activeRaw.length > 0) {
            NSString *activeUuid = [activeRaw stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
            if (activeUuid.length > 0) {
                NSString *activeDir = [@"/private/preboot" stringByAppendingPathComponent:activeUuid];
                BOOL isDir = NO;
                if ([fm fileExistsAtPath:activeDir isDirectory:&isDir] && isDir) {
                    NSString *fudDir = [activeDir stringByAppendingPathComponent:@"usr/standalone/firmware/FUD"];
                    NSString *txmPath = [fudDir stringByAppendingPathComponent:@"Ap,TrustedExecutionMonitor.img4"];
                    struct stat st;
                    if (stat(txmPath.fileSystemRepresentation, &st) == 0) return 1;
                    if (errno == ENOENT && stat(fudDir.fileSystemRepresentation, &st) == 0) return 0;
                }
            }
        }
        NSArray<NSString *> *entries = [fm contentsOfDirectoryAtPath:@"/private/preboot" error:nil];
        if (!entries) return -1;
        int sawConfirmedNonTxm = 0;
        for (NSString *name in entries) {
            if (name.length == 96) {
                NSString *fudDir = [NSString stringWithFormat:@"/private/preboot/%@/usr/standalone/firmware/FUD", name];
                NSString *txmPath = [fudDir stringByAppendingPathComponent:@"Ap,TrustedExecutionMonitor.img4"];
                struct stat st;
                if (stat(txmPath.fileSystemRepresentation, &st) == 0) return 1;
                if (errno == ENOENT && stat(fudDir.fileSystemRepresentation, &st) == 0) {
                    sawConfirmedNonTxm = 1;
                }
            }
        }
        return sawConfirmedNonTxm ? 0 : -1;
    }
}

static int sdv_detect_ios_txm(void) {
    g_jit_txm_pre = -2;
    g_jit_txm_iok = -2;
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

    g_jit_txm_pre = sdv_detect_txm_preboot();
    if (g_jit_txm_pre >= 0) return g_jit_txm_pre;

    g_jit_txm_iok = sdv_detect_txm_iokit();
    if (g_jit_txm_iok >= 0) return g_jit_txm_iok;

    // Both probes were sandbox-redacted. OS version alone cannot imply TXM:
    // iPhone12,* (A13) and iPhone13,* (A14) remain non-TXM on iOS 27.
    // iPhone14,2/3/4/5 are A15 iPhone 13 models and DO have TXM.
    int maj = 0, min = 0;
    char trailing;
    if (sscanf(g_jit_hw_model, "iPhone%d,%d%c", &maj, &min, &trailing) == 2 && maj > 0 && min > 0) {
        return (maj >= 14) ? 1 : 0;
    }
    if (sscanf(g_jit_hw_model, "iPad%d,%d%c", &maj, &min, &trailing) == 2 && maj > 0 && min > 0) {
        // iPad13,* = A14/M1 (non-TXM); ALL iPad14,* = iPad mini 6 (A15) & iPad Pro M2+ (TXM on iOS 26+)
        return (maj >= 14) ? 1 : 0;
    }
    return 1; // Unknown/future hardware: retain TXM guide and guarded Mode 5 fallback.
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

static void *sdv_safe_jit26_prepare_region(void *addr, size_t len, int *out_trapped) {
    if (out_trapped) *out_trapped = 0;
    struct sigaction sa, old_trap, old_ill, old_bus, old_segv;
    memset(&sa, 0, sizeof(sa));
    sa.sa_handler = sdv_probe_sig_handler;
    sigemptyset(&sa.sa_mask);
    sigaction(SIGTRAP, &sa, &old_trap);
    sigaction(SIGILL,  &sa, &old_ill);
    sigaction(SIGBUS,  &sa, &old_bus);
    sigaction(SIGSEGV, &sa, &old_segv);
    g_probe_sig = 0;
    void *res = NULL;
    if (sigsetjmp(g_probe_jmp, 1) == 0) {
        res = JIT26PrepareRegion(addr, len);
    } else {
        if (out_trapped) *out_trapped = (int)g_probe_sig;
        res = NULL;
    }
    sigaction(SIGTRAP, &old_trap, NULL);
    sigaction(SIGILL,  &old_ill,  NULL);
    sigaction(SIGBUS,  &old_bus,  NULL);
    sigaction(SIGSEGV, &old_segv, NULL);
    return res;
}

static int sdv_safe_jit26_detach(void) {
    struct sigaction sa, old_trap, old_ill;
    memset(&sa, 0, sizeof(sa));
    sa.sa_handler = sdv_probe_sig_handler;
    sigemptyset(&sa.sa_mask);
    sigaction(SIGTRAP, &sa, &old_trap);
    sigaction(SIGILL,  &sa, &old_ill);
    g_probe_sig = 0;
    int ok = 0;
    if (sigsetjmp(g_probe_jmp, 1) == 0) {
        JIT26Detach();
        ok = 1;
    }
    sigaction(SIGTRAP, &old_trap, NULL);
    sigaction(SIGILL,  &old_ill,  NULL);
    return ok;
}

static int sdv_txm_prepare_one_slab(size_t sz, uintptr_t *out_rx, uintptr_t *out_rw, int *out_trapped) {
    if (out_rx) *out_rx = 0;
    if (out_rw) *out_rw = 0;
    if (out_trapped) *out_trapped = 0;
    char buf[256];
    snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: requesting %zu MB RX slab via JIT26PrepareRegion (brk #0xf00d)...", sz / (1024 * 1024));
    sdv_jit_log(buf);
    int trapped = 0;
    void *rx = sdv_safe_jit26_prepare_region(NULL, sz, &trapped);
    if (trapped) {
        if (out_trapped) *out_trapped = trapped;
        snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: brk #0xf00d trapped sig=%d (universal.js not active)", trapped);
        sdv_jit_log(buf);
        return 0;
    }
    if (!rx || rx == MAP_FAILED || (uintptr_t)rx == 0xE0000069ULL || (uintptr_t)rx < 0x100000ULL) {
        // Fallback: allocate local RX mapping and ask universal.js to prepare it directly
        void *local_rx = mmap(NULL, sz, PROT_READ | PROT_EXEC, MAP_PRIVATE | MAP_ANON, -1, 0);
        if (local_rx != MAP_FAILED) {
            trapped = 0;
            void *prep = sdv_safe_jit26_prepare_region(local_rx, sz, &trapped);
            if (trapped) {
                munmap(local_rx, sz);
                if (out_trapped) *out_trapped = trapped;
                snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: fallback brk #0xf00d trapped sig=%d", trapped);
                sdv_jit_log(buf);
                return 0;
            }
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
        return 0;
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
        snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: vm_remap(%zu MB) failed kr=%d", sz / (1024 * 1024), (int)kr);
        sdv_jit_log(buf);
        munmap(rx, sz);
        return 0;
    }
    kern_return_t kp = vm_protect(mach_task_self(), rw, (vm_size_t)sz, FALSE, VM_PROT_READ | VM_PROT_WRITE);
    if (kp != KERN_SUCCESS) {
        snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: vm_protect(RW, %zu MB) failed kp=%d", sz / (1024 * 1024), (int)kp);
        sdv_jit_log(buf);
        vm_deallocate(mach_task_self(), rw, (vm_size_t)sz);
        munmap(rx, sz);
        return 0;
    }
    if (out_rx) *out_rx = (uintptr_t)rx;
    if (out_rw) *out_rw = (uintptr_t)rw;
    return 1;
}

static int sdv_try_txm_mode5(void) {
    // TXM virtual pools are demand-paged: physical RAM is only committed when JIT pages are touched.
    // Reserve 128 MB on >=5.5 GB devices and 96 MB on <5.5 GB devices (across up to SDV_TXM_MAX_SLABS slabs).
    uint64_t physRam = NSProcessInfo.processInfo.physicalMemory;
    size_t candidates[5];
    size_t target_sz;
    if (physRam >= 5500ULL * 1024 * 1024) {
        target_sz     = 128ULL * 1024 * 1024;
        candidates[0] = 128ULL * 1024 * 1024;
        candidates[1] =  96ULL * 1024 * 1024;
        candidates[2] =  64ULL * 1024 * 1024;
        candidates[3] =  48ULL * 1024 * 1024;
        candidates[4] =  32ULL * 1024 * 1024;
    } else {
        target_sz     =  96ULL * 1024 * 1024;
        candidates[0] =  96ULL * 1024 * 1024;
        candidates[1] =  64ULL * 1024 * 1024;
        candidates[2] =  48ULL * 1024 * 1024;
        candidates[3] =  32ULL * 1024 * 1024;
        candidates[4] =  24ULL * 1024 * 1024;
    }

    char buf[256];
    sdv_txm_slab_t pending[SDV_TXM_MAX_SLABS];
    memset(pending, 0, sizeof(pending));
    int pending_count = 0;
    size_t total_sz = 0;
    size_t first_slab_sz = 0;
    int trapped = 0;

    // 1. Acquire initial slab
    for (int i = 0; i < 5; i++) {
        uintptr_t rx = 0, rw = 0;
        if (sdv_txm_prepare_one_slab(candidates[i], &rx, &rw, &trapped)) {
            pending[0].rx_base = rx;
            pending[0].rw_base = rw;
            pending[0].size    = candidates[i];
            pending[0].bump    = 0;
            pending_count = 1;
            total_sz = candidates[i];
            first_slab_sz = candidates[i];
            break;
        }
        if (trapped) {
            sdv_jit_log("[GardenJIT] TXM Mode 5: aborting Mode 5 after brk #0xf00d trap");
            return 0;
        }
    }

    if (pending_count == 0) {
        if (!trapped && sdv_is_p_traced()) sdv_safe_jit26_detach();
        return 0;
    }

    // 2. If TXM/StikDebug capped the first slab below target_sz, acquire additional slabs BEFORE detach!
    static const size_t extra_ladder[] = {
        64ULL * 1024 * 1024,
        48ULL * 1024 * 1024,
        32ULL * 1024 * 1024,
        24ULL * 1024 * 1024,
        16ULL * 1024 * 1024
    };
    size_t max_slab_sz = first_slab_sz;
    while (total_sz < target_sz && pending_count < SDV_TXM_MAX_SLABS) {
        size_t rem = target_sz - total_sz;
        size_t cap = (max_slab_sz < rem) ? max_slab_sz : rem;
        if (cap < 16ULL * 1024 * 1024) break;
        int acquired = 0;
        size_t last_tried = 0;
        for (int k = -1; k < (int)(sizeof(extra_ladder) / sizeof(extra_ladder[0])); k++) {
            size_t try_sz = (k < 0) ? cap : extra_ladder[k];
            if (try_sz > cap || try_sz < 16ULL * 1024 * 1024 || try_sz == last_tried) continue;
            last_tried = try_sz;
            uintptr_t rx = 0, rw = 0;
            int sub_trapped = 0;
            if (sdv_txm_prepare_one_slab(try_sz, &rx, &rw, &sub_trapped)) {
                pending[pending_count].rx_base = rx;
                pending[pending_count].rw_base = rw;
                pending[pending_count].size    = try_sz;
                pending[pending_count].bump    = 0;
                pending_count++;
                total_sz += try_sz;
                if (try_sz < max_slab_sz) max_slab_sz = try_sz;
                acquired = 1;
                break;
            }
            if (sub_trapped) {
                trapped = sub_trapped;
                break;
            }
        }
        if (!acquired || trapped) break;
    }

    // 3. Detach StikDebug cleanly ONCE BEFORE executing & booting Mono!
    sdv_safe_jit26_detach();

    // 4. Verify exec-through-RX/write-through-RW on every acquired slab
    int valid_count = 0;
    size_t valid_total = 0;
    for (int s = 0; s < pending_count; s++) {
        int ok = sdv_try_exec_mirrored_ret((void *)pending[s].rx_base, (void *)pending[s].rw_base);
        snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5: slab[%d] rx=0x%lx rw=0x%lx size=%zu MB exec_test=%d sig=%d",
                 s, (unsigned long)pending[s].rx_base, (unsigned long)pending[s].rw_base,
                 pending[s].size / (1024 * 1024), ok, (int)g_probe_sig);
        sdv_jit_log(buf);
        if (ok) {
            g_txm_slabs[valid_count++] = pending[s];
            valid_total += pending[s].size;
        } else {
            vm_deallocate(mach_task_self(), (vm_address_t)pending[s].rw_base, (vm_size_t)pending[s].size);
            munmap((void *)pending[s].rx_base, pending[s].size);
            if (s == 0) {
                // Slab 0 failed exec verification -> release remaining pending slabs and abort Mode 5 cleanly
                for (int r = s + 1; r < pending_count; r++) {
                    vm_deallocate(mach_task_self(), (vm_address_t)pending[r].rw_base, (vm_size_t)pending[r].size);
                    munmap((void *)pending[r].rx_base, pending[r].size);
                }
                valid_count = 0;
                valid_total = 0;
                break;
            }
        }
    }

    if (valid_count > 0) {
        g_txm_rx_base = g_txm_slabs[0].rx_base;
        g_txm_rw_base = g_txm_slabs[0].rw_base;
        g_txm_pool_size = valid_total;
        g_txm_free_count = 0;
        atomic_thread_fence(memory_order_release);
        g_txm_slab_count = valid_count;
        snprintf(buf, sizeof(buf), "[GardenJIT] TXM Mode 5 READY: %d slab(s), total=%zu MB (physRam=%llu MB, target=%zu MB)",
                 valid_count, valid_total / (1024 * 1024),
                 (unsigned long long)(physRam / (1024 * 1024)), target_sz / (1024 * 1024));
        sdv_jit_log(buf);
        return 5;
    }

    g_txm_rx_base = 0;
    g_txm_rw_base = 0;
    g_txm_pool_size = 0;
    g_txm_slab_count = 0;
    g_txm_free_count = 0;
    return 0;
}

// Returns: 1=MAP_JIT+APRR, 2=Direct RWX, 3=Strict W^X, 4=iOS26 Non-TXM Mirror, 5=iOS26/27 TXM Mirror Pool, 0=No JIT
static int sdv_probe_rwx_jit(int *out_use_map_jit) {
    sdv_jit_protect_sup_fn sup_fn = (sdv_jit_protect_sup_fn)dlsym(RTLD_DEFAULT, "pthread_jit_write_protect_supported_np");
    g_aprr_protect = (sdv_jit_protect_fn)dlsym(RTLD_DEFAULT, "pthread_jit_write_protect_np");
    g_has_aprr_protect = (g_aprr_protect && sup_fn && sup_fn()) ? 1 : 0;
    g_jit_has_txm = sdv_detect_ios_txm();
    if (g_jit_has_txm) {
        // Export universal.js & patch LiveContainer LCAppInfo.plist BEFORE Mode 5 probe
        sdv_ensure_universal_js_configured();
    }

    uint32_t cs_flags = 0;
    int rc = csops(getpid(), CS_OPS_STATUS, &cs_flags, sizeof(cs_flags));
    int debugged = (rc == 0 && (cs_flags & CS_DEBUGGED) != 0);

    // Grace wait (up to 1000ms) for LiveContainer / StikDebug async debugger attach right at launch
    if (!debugged) {
        for (int w = 0; w < 20 && !debugged; w++) {
            usleep(50000);
            rc = csops(getpid(), CS_OPS_STATUS, &cs_flags, sizeof(cs_flags));
            debugged = (rc == 0 && (cs_flags & CS_DEBUGGED) != 0);
        }
    }
    g_jit_cs_flags = cs_flags;
    g_jit_p_traced = sdv_is_p_traced();
    if (debugged && g_jit_has_txm && !g_jit_p_traced) {
        // Settle check (up to 500ms) in case debugserver is finishing attach
        for (int w = 0; w < 10 && !g_jit_p_traced; w++) {
            usleep(50000);
            g_jit_p_traced = sdv_is_p_traced();
        }
    }

    NSOperatingSystemVersion ov = NSProcessInfo.processInfo.operatingSystemVersion;
    char buf[320];
    snprintf(buf, sizeof(buf), "[GardenJIT] pid=%d iOS=%ld.%ld hw=%s txm=%d pre=%d iok=%d csops=0x%08x CS_DEBUGGED=%d P_TRACED=%d ppid=%d aprr=%d",
             (int)getpid(), (long)ov.majorVersion, (long)ov.minorVersion, g_jit_hw_model,
             g_jit_has_txm, g_jit_txm_pre, g_jit_txm_iok, cs_flags, debugged, g_jit_p_traced, (int)getppid(), g_has_aprr_protect);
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

    // 5. Fallback TXM attempt if P_TRACED or TXM flag is set (sdv_safe_jit26_prepare_region handles SIGTRAP if script absent)
    if (g_jit_p_traced || g_jit_has_txm) {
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
            sdv_safe_jit26_detach();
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
    // Xamarin invokes this after VM initialization on its attached RUNNING
    // thread, never as a STATE_BLOCKING P/Invoke callback.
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
// GARDEN LAUNCHER v3.0.15 — 5-TIER ARM64 NATIVE JIT HARMONY ENGINE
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

#define SDV_MAX_JIT_TRAMP_PAGES 8
typedef struct {
    uint8_t *base;
    size_t   off;
} SdvJitTrampPage;
static SdvJitTrampPage g_jit_tramp_pages[SDV_MAX_JIT_TRAMP_PAGES];
static int g_jit_tramp_page_count = 0;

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
//   MonoMethod+0x08 = klass, MonoMethod+0x21 bit 4 (0x10) = is_inflated (+0x40 = declaring),
//   MonoMethod+0x21 bit 5 (0x20) = skip_visibility, MonoClassField+0x10 = parent,
//   MonoClass+0x38 = image, MonoImage+0x30 = name, MonoImage+0x4b8 = assembly,
//   MonoAssembly+0x10 = aname.name, MonoAssembly+0x78 = ignores_access_checks_to (GSList<MonoAssemblyName*>)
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

static inline void *sdv_jit_unwrap_inflated_method(void *method) {
    int guard = 0;
    while (method && guard++ < 8 && ((((const uint8_t *)method)[0x21u] & 0x10u) != 0)) {
        void *decl = NULL;
        memcpy(&decl, (const uint8_t *)method + 0x40u, sizeof(decl));
        if (!decl || decl == method) break;
        method = decl;
    }
    return method;
}

// Generic .NET Core IgnoresAccessChecksTo check for Family/FamANDAssem/NestedFamily members
// (fixes Mono 8.0.33 class.c _can_access_member missing ignores_access_checks_to on Family/FamANDAssem
// for ANY assembly including SMAPI Pintail, StardewUI, HarmonyDTF, and dynamic mod proxies!).
static int sdv_jit_ignores_access_checks_to(void *caller_method, void *target_klass) {
    if (!caller_method || !target_klass) return 0;
    caller_method = sdv_jit_unwrap_inflated_method(caller_method);
    void *caller_klass = NULL;
    memcpy(&caller_klass, (const uint8_t *)caller_method + 0x08u, sizeof(caller_klass));
    if (!caller_klass) return 0;
    void *caller_image = NULL;
    memcpy(&caller_image, (const uint8_t *)caller_klass + 0x38u, sizeof(caller_image));
    void *target_image = NULL;
    memcpy(&target_image, (const uint8_t *)target_klass + 0x38u, sizeof(target_image));
    if (!caller_image || !target_image) return 0;
    void *caller_asm = NULL;
    memcpy(&caller_asm, (const uint8_t *)caller_image + 0x4b8u, sizeof(caller_asm));
    void *target_asm = NULL;
    memcpy(&target_asm, (const uint8_t *)target_image + 0x4b8u, sizeof(target_asm));
    if (!caller_asm || !target_asm) return 0;
    const char *target_name = NULL;
    memcpy(&target_name, (const uint8_t *)target_asm + 0x10u, sizeof(target_name));
    if (!target_name || !target_name[0]) return 0;

    mono_assembly_load_friends(caller_asm);
    typedef struct SdvJitGSList { void *data; struct SdvJitGSList *next; } SdvJitGSList;
    SdvJitGSList *node = NULL;
    memcpy(&node, (const uint8_t *)caller_asm + 0x78u, sizeof(node));
    while (node) {
        if (node->data) {
            const char *ignored_name = NULL;
            memcpy(&ignored_name, (const uint8_t *)node->data, sizeof(ignored_name));
            if (ignored_name && strcasecmp(ignored_name, target_name) == 0) {
                return 1;
            }
        }
        node = node->next;
    }
    return 0;
}

// Hooked from method-to-ir.c.o & transform.c.o in libmonosgen-2.0-ios-jit.a (4 symbol hooks / 11 call sites).
// Fixes Mono 8.0.33 class.c _can_access_member Family (protected) bug for Harmony wrappers, AccessTools DMDs,
// and ANY assembly declaring [assembly: IgnoresAccessChecksTo(...)] (Pintail, StardewUI, etc.)!
// These runtime-internal hooks inherit STATE_RUNNING from JIT/transform; they
// are not P/Invoke entry points. Keep their access/friend-loading calls unsafe.
__attribute__((visibility("default")))
int sdv_jit_can_access_field(void *method, void *field) {
    if (sdv_jit_is_dmd_or_skip_vis(method)) return 1;
    if (mono_method_can_access_field(method, field)) return 1;
    if (method && field) {
        void *parent = NULL;
        memcpy(&parent, (const uint8_t *)field + 0x10u, sizeof(parent));
        if (sdv_jit_ignores_access_checks_to(method, parent)) return 1;
    }
    return 0;
}

__attribute__((visibility("default")))
int sdv_jit_can_access_method(void *method, void *called) {
    if (sdv_jit_is_dmd_or_skip_vis(method)) return 1;
    if (mono_method_can_access_method(method, called)) return 1;
    if (method && called) {
        void *decl_called = sdv_jit_unwrap_inflated_method(called);
        void *target_klass = NULL;
        if (decl_called) memcpy(&target_klass, (const uint8_t *)decl_called + 0x08u, sizeof(target_klass));
        if (sdv_jit_ignores_access_checks_to(method, target_klass)) return 1;
    }
    return 0;
}

// Caller must be GC Unsafe and hold no patch semaphore/native mutex. Collect
// errors locally so even concurrent failed compiles need no lock around Mono.
static void *sdv_jit_compile_for_detour(void *method, const char *role, char *error, size_t error_len) {
    _Alignas(8) uint8_t errBuf[256] = {0};
    void *code = mono_compile_method_checked(method, errBuf);
    if (!code) {
        const char *msg = mono_error_get_message(errBuf);
        char *fname = mono_method_full_name(method, 1);
        snprintf(error, error_len, "%s compile failed (%s): %s", role,
                 (fname && fname[0]) ? fname : "?",
                 (msg && msg[0]) ? msg : "unknown MonoError");
        if (fname) free(fname);
    }
    mono_error_cleanup(errBuf);
    return code;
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
        if (!sdv_is_in_jit_chunk((uintptr_t)rx_dst) ||
            (len > 1 && !sdv_is_in_jit_chunk((uintptr_t)rx_dst + len - 1))) {
            return -6;
        }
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
    // Reuse ANY existing trampoline page that still has space AND sits within ±128 MB of near_addr
    for (int i = 0; i < g_jit_tramp_page_count; i++) {
        if (g_jit_tramp_pages[i].base && g_jit_tramp_pages[i].off + 16 <= SDV_PAGE_SIZE) {
            void *cand = g_jit_tramp_pages[i].base + g_jit_tramp_pages[i].off;
            if (!near_addr || sdv_jit_in_b26_range(near_addr, cand, NULL)) {
                g_jit_tramp_pages[i].off += 16;
                return cand;
            }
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
    int idx = g_jit_tramp_page_count;
    if (idx < SDV_MAX_JIT_TRAMP_PAGES) {
        g_jit_tramp_page_count++;
    } else {
        // Evict the fullest page from tracking (already-allocated slots stay valid forever)
        idx = 0;
        for (int i = 1; i < SDV_MAX_JIT_TRAMP_PAGES; i++) {
            if (g_jit_tramp_pages[i].off > g_jit_tramp_pages[idx].off) idx = i;
        }
    }
    g_jit_tramp_pages[idx].base = (uint8_t *)pg;
    g_jit_tramp_pages[idx].off  = 16;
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

    // P/Invoke arrives in STATE_BLOCKING. The checked compiler and JIT metadata
    // APIs require STATE_RUNNING (GC Unsafe), including class initialization /
    // MonoCoopMutex paths. NEVER hold our semaphore or unfair lock across this
    // scope: another compiler can be at a GC safepoint waiting for that lock.
    char compile_error[sizeof(g_jit_harmony_last_err)] = {0};
    void *stackdata[2] = { (void *)stackdata, (void *)"sdv_jit_harmony_detour" };
    void *cookie = mono_threads_enter_gc_unsafe_region_internal(stackdata);
    // CRITICAL v3.0.1 FIX: Mark repl_method skip_visibility=1 (+0x21 bit 5 = 0x20) BEFORE JIT compilation!
    // Paired with sdv_jit_can_access_field/method hooks -> 100% resolves Family (protected) & private access in Mono 8.0.33!
    atomic_fetch_or_explicit((_Atomic uint8_t *)((uint8_t *)repl_method + 0x21u), 0x20u, memory_order_release);

    void *orig_code = sdv_jit_compile_for_detour(orig_method, "orig", compile_error, sizeof(compile_error));
    void *repl_code = orig_code
        ? sdv_jit_compile_for_detour(repl_method, "repl", compile_error, sizeof(compile_error)) : NULL;
    int code_size = 0;
    if (orig_code && repl_code && orig_code != repl_code) {
        void *dom = mono_domain_get();
        void *ji = dom ? mono_jit_info_table_find(dom, orig_code) : NULL;
        code_size = ji ? mono_jit_info_get_code_size(ji) : 0;
    }
    mono_threads_exit_gc_unsafe_region_internal(cookie, stackdata);

    // Wait and patch only after restoring STATE_BLOCKING. No Mono runtime calls
    // occur while either native serialization primitive is held.
    dispatch_semaphore_wait(sdv_jit_harmony_sem(), DISPATCH_TIME_FOREVER);
    g_jit_harmony_last_err[0] = '\0';
    if (!orig_code || !repl_code) {
        memcpy(g_jit_harmony_last_err, compile_error, sizeof(g_jit_harmony_last_err));
        char logBuf[640];
        snprintf(logBuf, sizeof(logBuf), "[GardenJIT Harmony v3.0.15] ERROR: %s", g_jit_harmony_last_err);
        sdv_jit_harmony_log(logBuf);
        dispatch_semaphore_signal(sdv_jit_harmony_sem());
        return -4;
    }
    if (orig_code == repl_code) {
        snprintf(g_jit_harmony_last_err, sizeof(g_jit_harmony_last_err), "orig_code == repl_code (%p)", orig_code);
        dispatch_semaphore_signal(sdv_jit_harmony_sem());
        return -4;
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
        // Reuse an inactive slot with matching orig_code (preserving any proximity trampoline already allocated near orig_code!)
        for (int i = 0; i < g_jit_detour_used; i++) {
            if (!g_jit_detours[i].active && g_jit_detours[i].orig_code == orig_code) {
                slot = &g_jit_detours[i];
                void *savedTramp = slot->trampoline;
                memset(slot, 0, sizeof(*slot));
                slot->orig_method = orig_method;
                slot->orig_code   = orig_code;
                slot->trampoline  = savedTramp;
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
        // Distant target (|repl - orig| >= 128 MB): reuse slot's proximity trampoline or allocate one near orig_code!
        void *tramp = (slot->trampoline && sdv_jit_in_b26_range(orig_code, slot->trampoline, NULL))
            ? slot->trampoline
            : sdv_jit_alloc_trampoline_near(orig_code);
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
                // Keep slot->trampoline cached on the inactive slot so a later re-detour of orig_code reuses it without leaking!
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
        ? "[GardenJIT] v3.0.15 5-Tier ARM64 Native Harmony Engine ACTIVE (atomic B #imm26 + proximity trampolines + DMDASM visibility bypass + IL sanitizer armed)."
        : "[GardenJIT] v3.0.15 Harmony Engine DISABLED by user (Safe Mode).");
}

static void xamarin_setup_impl(void) {
    setenv("GARDEN_JIT_BUILD", "1", 1);
    setenv("GARDEN_JIT_ACTIVE", "1", 1);
    setenv("GARDEN_JIT_MODE", sdv_jit_mode_name(g_active_jit_mode), 1);

    // Xamarin calls setup before VM initialization / thread attachment. These
    // are startup configuration APIs; GC transition APIs are not valid yet.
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
    // maccat Mono otherwise defaults to HYBRID Mach suspension, which can abort
    // under iOS / LiveContainer. All P/Invoke -> Mono boundaries above have been
    // audited for coop and enter GC Unsafe before touching the runtime.
    setenv("MONO_THREADS_SUSPEND", "coop", 1);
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

        const char *suspend_policy = getenv("MONO_THREADS_SUSPEND");
        char gc_log[128];
        snprintf(gc_log, sizeof(gc_log), "[GardenJIT] MONO_THREADS_SUSPEND=%s", suspend_policy ? suspend_policy : "unset");
        sdv_jit_log(gc_log);
        if (!suspend_policy || strcmp(suspend_policy, "coop") != 0) return 1;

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
