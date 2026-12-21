// ============================================================================
// Garden Launcher iOS v3.0.15 — Universal Dual Harmony Engine
//   Mode 1 (0% JIT):     Mono 8.0.33 Interpreter Detour via MINT_TIER_ENTER_METHOD
//                        + Coop GC Unsafe P/Invoke transition
//                        + Boot-time INTERP_OPT_TIERING disable (0x1005fb248: 0x3f -> 0x2f)
//                          eliminating MINT_TIER_PATCHPOINT NULL SIGSEGV & tiering.c:102 SIGABRT!
//                        + optimized-flag vtable guard + pre-tiered imethod redirect
//                        + selective hot_reload no_inline + skip_visibility
//                        + Family method & field access fix (0% RX memory writes,
//                          works on stock iOS 14–27+ & LiveContainer without JIT!)
//   Mode 2 (ARM64 JIT):  Delegates to SDViOS_JIT 5-tier ARM64 native code patcher
//                        (atomic 4-byte B #imm26 + proximity trampolines + TXM!)
// ============================================================================
#import <Foundation/Foundation.h>
#import <os/lock.h>
#if __has_include(<pthread.h>)
#import <pthread.h>
#else
#import <sys/_pthread/_pthread_mutex_t.h>
extern int pthread_mutex_lock(pthread_mutex_t *);
extern int pthread_mutex_unlock(pthread_mutex_t *);
#endif
#import <dlfcn.h>
#import <stdint.h>
#import <string.h>
#import <stdio.h>
#import <fcntl.h>
#import <unistd.h>

// Minimal-SDK-safe Darwin ARM64 Mach-O & dyld declarations (standard Apple libSystem ABI)
#define SDV_MH_MAGIC_64    0xfeedfacfu
#define SDV_LC_SEGMENT_64  0x19u

typedef struct {
    uint32_t magic;
    int32_t  cputype;
    int32_t  cpusubtype;
    uint32_t filetype;
    uint32_t ncmds;
    uint32_t sizeofcmds;
    uint32_t flags;
    uint32_t reserved;
} sdv_mach_header_64;

typedef struct {
    uint32_t cmd;
    uint32_t cmdsize;
} sdv_load_command;

typedef struct {
    uint32_t cmd;
    uint32_t cmdsize;
    char     segname[16];
    uint64_t vmaddr;
    uint64_t vmsize;
    uint64_t fileoff;
    uint64_t filesize;
    int32_t  maxprot;
    int32_t  initprot;
    uint32_t nsects;
    uint32_t flags;
} sdv_segment_command_64;

extern uint32_t    _dyld_image_count(void);
extern const void *_dyld_get_image_header(uint32_t image_index);
extern intptr_t    _dyld_get_image_vmaddr_slide(uint32_t image_index);
extern const char *_dyld_get_image_name(uint32_t image_index);

// ---- Shared JIT Backend Registration Function Types ----
typedef int (*sdv_jit_detour_fn)(void *orig_method, void *repl_method);
typedef int (*sdv_jit_undetour_fn)(void *orig_method);
typedef int (*sdv_jit_int_fn)(void);
typedef const char *(*sdv_jit_str_fn)(void);

static sdv_jit_detour_fn   gHarmonyJitDetour   = NULL;
static sdv_jit_undetour_fn gHarmonyJitUndetour = NULL;
static sdv_jit_int_fn      gHarmonyJitEnabled  = NULL;
static sdv_jit_int_fn      gHarmonyJitCount    = NULL;
static sdv_jit_str_fn      gHarmonyJitLastErr  = NULL;

// Called directly by SDViOS_JIT at startup (works on SideStore, TrollStore & LiveContainer!)
__attribute__((visibility("default")))
void sdv_harmony_register_jit_backend(
    sdv_jit_detour_fn detour_fn,
    sdv_jit_undetour_fn undetour_fn,
    sdv_jit_int_fn enabled_fn,
    sdv_jit_int_fn count_fn
) {
    gHarmonyJitDetour   = detour_fn;
    gHarmonyJitUndetour = undetour_fn;
    gHarmonyJitEnabled  = enabled_fn;
    gHarmonyJitCount    = count_fn;
}

__attribute__((visibility("default")))
void sdv_harmony_register_jit_last_error(sdv_jit_str_fn last_err_fn) {
    gHarmonyJitLastErr = last_err_fn;
}

// ---- Exact Disassembly-Proven .NET 8.0.33 (da7a9beab) orig SDViOS Constants ----
#define SDV_ORIG_VA_GET_IMETHOD       0x1002dbdacULL
#define SDV_ORIG_VA_TRANSFORM_METHOD  0x1002f5970ULL
#define SDV_ORIG_VA_REG_PATCH_SITE    0x1003082ecULL
#define SDV_ORIG_VA_TIER_UP_ENTER     0x1003083d0ULL
#define SDV_ORIG_VA_ENTER_GC_UNSAFE   0x1001c7540ULL
#define SDV_ORIG_VA_EXIT_GC_UNSAFE    0x1001c7880ULL
#define SDV_ORIG_VA_ERROR_CLEANUP     0x1001be1d0ULL
#define SDV_ORIG_VA_ERROR_GET_MESSAGE 0x1001be2c4ULL
#define SDV_ORIG_VA_HR_FN_TABLE       0x1005f88b0ULL
#define SDV_ORIG_VA_HR_STUB_ENABLED   0x1001aab10ULL
#define SDV_ORIG_VA_HR_STUB_NOINLINE  0x1001aab20ULL
#define SDV_ORIG_VA_HR_DISABLED_CACHE 0x10062dfd0ULL
#define SDV_ORIG_VA_INTERP_OPT        0x1005fb248ULL // mono_interp_opt (__DATA, initial 0x3f; bit 4 = INTERP_OPT_TIERING)
#define SDV_INTERP_OPT_TIERING_BIT    0x10u
#define SDV_ORIG_VA_TIERING_ENABLED   0x10062e000ULL
#define SDV_ORIG_VA_TIERING_MUTEX     0x10062e010ULL

// Exact InterpMethod field offsets proven from ios_mono/libmonosgen-2.0.a & orig SDViOS
#define SDV_IM_OFF_METHOD       0x00u
#define SDV_IM_OFF_CODE         0x10u
#define SDV_IM_OFF_STACK_SIZE   0x90u
#define SDV_IM_OFF_ALLOCA_SIZE  0x94u
#define SDV_IM_OFF_TRANSFORMED  0x9cu
#define SDV_IM_OFF_PARAM_COUNT  0xa0u
#define SDV_IM_OFF_HASTHIS      0xa4u
#define SDV_IM_OFF_CODE_TYPE    0xacu
#define SDV_IM_OFF_ENTRY_COUNT  0xb4u
#define SDV_IM_OFF_OPTIMIZED    0xb8u
#define SDV_IM_OFF_FLAGS        0xc8u // bit 2 (0x04) = imethod->optimized (verified at 0x1002dbf98 & 0x100308304)
#define SDV_IM_FLAG_OPTIMIZED   0x04u

// Exact MonoMethod / MonoClassField / MonoType / MonoClass / MonoImage field offsets proven identical in BOTH ios_mono & maccat
#define SDV_MONO_METHOD_FLAGS_OFF     0x00u
#define SDV_MONO_METHOD_KLASS_OFF     0x08u
#define SDV_MONO_METHOD_BITFLD_OFF    0x21u // bit 4 (0x10) = is_inflated, bit 5 (0x20) = skip_visibility
#define SDV_MONO_INFLATED_DECL_OFF    0x40u // ((MonoMethodInflated*)m)->declaring
#define SDV_MONO_FIELD_TYPE_OFF       0x00u // ((MonoClassField*)f)->type (verified at 0x1002131d8)
#define SDV_MONO_TYPE_ATTRS_OFF       0x08u // ((MonoType*)t)->attrs (low 3 bits = FieldAccessMask, verified at 0x100213224)
#define SDV_MONO_CLASS_IMAGE_OFF      0x38u
#define SDV_MONO_IMAGE_NAME_OFF       0x30u

#define SDV_IM_CODE_INTERP   0
#define SDV_IM_CODE_COMPILED 1
#define SDV_IM_CODE_UNKNOWN  2

// Exact MINT opcodes proven from mintops.c.o:
//   0x0273 (627) = MINT_TIER_ENTER_METHOD (oplen = 1)
//   0x0297 (663) = MINT_NOP (oplen = 1)
//   0x0004 (  4) = MINT_RET_VOID (oplen = 1)
static const uint16_t kSdvInterpTierRedirectCode[4] = {
    0x0273u, 0x0297u, 0x0297u, 0x0004u
};

typedef void *(*sdv_mono_interp_get_imethod_fn)(void *mono_method);
typedef void  (*sdv_mono_interp_transform_method_fn)(void *imethod, void *context, void *mono_error);
typedef void *(*sdv_mono_enter_gc_unsafe_fn)(void *stackdata);
typedef void  (*sdv_mono_exit_gc_unsafe_fn)(void *cookie, void *stackdata);
typedef void  (*sdv_mono_error_cleanup_fn)(void *mono_error);
typedef const char *(*sdv_mono_error_get_message_fn)(void *mono_error);

#define SDV_MAX_SUPERSEDED_REPLS 64

typedef struct {
    void *orig_method;
    void *orig_im;
    void *pre_opt_im;         // Non-NULL if Mono already tiered up orig_im BEFORE Harmony detoured it!
    void *cur_repl_im;
    void *superseded_repls[SDV_MAX_SUPERSEDED_REPLS];
    const uint16_t *superseded_codes[SDV_MAX_SUPERSEDED_REPLS];
    int      superseded_count;
    const uint16_t *saved_code;
    const uint16_t *pre_opt_saved_code;
    uint32_t saved_stack_size;
    uint32_t saved_alloca_size;
    int32_t  saved_transformed;
    int32_t  saved_code_type;
    uint8_t  saved_optimized_flag;
    int      active;
} SdvInterpDetourSlot;

#define SDV_MAX_INTERP_DETOURS 4096

static dispatch_semaphore_t sdvHarmonyDetourSem(void) {
    static dispatch_once_t onceToken;
    static dispatch_semaphore_t sem = nil;
    dispatch_once(&onceToken, ^{
        sem = dispatch_semaphore_create(1);
    });
    return sem;
}
static inline void sdvHarmonyDetourLock(void) {
    dispatch_semaphore_wait(sdvHarmonyDetourSem(), DISPATCH_TIME_FOREVER);
}
static inline void sdvHarmonyDetourUnlock(void) {
    dispatch_semaphore_signal(sdvHarmonyDetourSem());
}

static os_unfair_lock gHarmonyLock = OS_UNFAIR_LOCK_INIT;
static SdvInterpDetourSlot gInterpDetours[SDV_MAX_INTERP_DETOURS];
static int gInterpDetourUsed = 0;
static volatile int32_t gInterpDetourActiveCount = 0;

static volatile int32_t gHarmonyConfigEnabled = 1; // Default ON (user can disable Safe Mode in Settings)
static volatile int32_t gHarmonyInterpReady   = 0;
static volatile int32_t gHarmonyMode          = 0; // 0=Off/Uninit, 1=0% JIT Interp, 2=ARM64 JIT
static char gHarmonyLogPath[1024] = {0};
static char gHarmonyLastErr[512]  = {0};

static sdv_mono_interp_get_imethod_fn      gFnGetImethod      = NULL;
static sdv_mono_interp_transform_method_fn gFnTransformMethod = NULL;
static sdv_mono_enter_gc_unsafe_fn         gFnEnterGcUnsafe   = NULL;
static sdv_mono_exit_gc_unsafe_fn          gFnExitGcUnsafe    = NULL;
static sdv_mono_error_cleanup_fn           gFnErrorCleanup    = NULL;
static sdv_mono_error_get_message_fn       gFnErrorGetMessage = NULL;
static volatile int32_t                   *gPtrHrDisabledFlag = NULL;
static volatile uint8_t                   *gPtrTieringEnabled = NULL;
static pthread_mutex_t                    *gPtrTieringMutex   = NULL;

static inline int sdvTieringLock(void) {
    if (gPtrTieringMutex && gPtrTieringEnabled &&
        __atomic_load_n(gPtrTieringEnabled, __ATOMIC_ACQUIRE) == 1u) {
        if (pthread_mutex_lock(gPtrTieringMutex) == 0) {
            return 1;
        }
    }
    return 0;
}
static inline void sdvTieringUnlock(int locked) {
    if (locked && gPtrTieringMutex) {
        pthread_mutex_unlock(gPtrTieringMutex);
    }
}

static inline void *sdvImReadPtr(void *im, uint32_t off) {
    void *v = NULL;
    memcpy(&v, (const uint8_t *)im + off, sizeof(v));
    return v;
}
static inline void sdvImWritePtr(void *im, uint32_t off, const void *v) {
    memcpy((uint8_t *)im + off, &v, sizeof(v));
}
static inline uint32_t sdvImReadU32(void *im, uint32_t off) {
    uint32_t v = 0;
    memcpy(&v, (const uint8_t *)im + off, sizeof(v));
    return v;
}
static inline void sdvImWriteU32(void *im, uint32_t off, uint32_t v) {
    memcpy((uint8_t *)im + off, &v, sizeof(v));
}
static inline int32_t sdvImReadI32(void *im, uint32_t off) {
    int32_t v = 0;
    memcpy(&v, (const uint8_t *)im + off, sizeof(v));
    return v;
}
static inline void sdvImWriteI32(void *im, uint32_t off, int32_t v) {
    memcpy((uint8_t *)im + off, &v, sizeof(v));
}

static void sdvHarmonyLogLine(const char *msg) {
    if (!msg || !gHarmonyLogPath[0]) return;
    int fd = open(gHarmonyLogPath, O_WRONLY | O_CREAT | O_APPEND, 0644);
    if (fd >= 0) {
        (void)write(fd, msg, strlen(msg));
        (void)write(fd, "\n", 1);
        close(fd);
    }
}

static const char *sdvGetMethodAssemblyName(void *mono_method) {
    if (!mono_method) return NULL;
    void *klass = sdvImReadPtr(mono_method, SDV_MONO_METHOD_KLASS_OFF);
    if (!klass) return NULL;
    void *image = sdvImReadPtr(klass, SDV_MONO_CLASS_IMAGE_OFF);
    if (!image) return NULL;
    return (const char *)sdvImReadPtr(image, SDV_MONO_IMAGE_NAME_OFF);
}

// Selective hot_reload hooks for 0% JIT Mono Interpreter:
// - Keeps 100% full-speed inlining for .NET BCL (System.*, Microsoft.*, mscorlib, netstandard, JSON/Cecil)
// - Forbids inlining for Stardew Valley, GameData, xTile, MonoGame, SMAPI, and ALL Mod DLLs!
static int sdv_hr_update_enabled(int *flags) {
    if (flags) *flags = 0;
    return (__atomic_load_n(&gHarmonyConfigEnabled, __ATOMIC_RELAXED) &&
            __atomic_load_n(&gHarmonyInterpReady, __ATOMIC_RELAXED)) ? 1 : 0;
}

static int sdv_hr_no_inline(void *caller, void *callee) {
    (void)caller;
    if (!__atomic_load_n(&gHarmonyConfigEnabled, __ATOMIC_RELAXED) || !callee) return 0;
    const char *name = sdvGetMethodAssemblyName(callee);
    if (!name || !name[0]) return 0;
    // Allow full-speed Interpreter inlining for .NET BCL & tooling assemblies (0% FPS loss on List/Dict/Math/String!)
    if (strncmp(name, "System.", 7) == 0 ||
        strncmp(name, "Microsoft.", 10) == 0 ||
        strcmp(name, "mscorlib") == 0 ||
        strcmp(name, "netstandard") == 0 ||
        strcmp(name, "0Harmony") == 0 ||
        strcmp(name, "MonoMod.Common") == 0 ||
        strcmp(name, "Mono.Cecil") == 0 ||
        strcmp(name, "Newtonsoft.Json") == 0) {
        return 0;
    }
    return 1; // Protect Stardew Valley, MonoGame.Framework, SMAPI & all Mods from being inlined away!
}

// Safely verifies that a loaded Mach-O image's __TEXT and __DATA cover our target VAs before dereferencing
static int sdvMachoCoversRange(const sdv_mach_header_64 *mh, uint64_t va_start, uint64_t va_len) {
    if (!mh || mh->magic != SDV_MH_MAGIC_64) return 0;
    const uint8_t *p = (const uint8_t *)mh + sizeof(sdv_mach_header_64);
    for (uint32_t i = 0; i < mh->ncmds; i++) {
        const sdv_load_command *lc = (const sdv_load_command *)p;
        if (lc->cmdsize == 0) break;
        if (lc->cmd == SDV_LC_SEGMENT_64) {
            const sdv_segment_command_64 *seg = (const sdv_segment_command_64 *)p;
            if (va_start >= seg->vmaddr && (va_start + va_len) <= (seg->vmaddr + seg->vmsize)) {
                return 1;
            }
        }
        p += lc->cmdsize;
    }
    return 0;
}

static int sdvVerifyCodeWords(uintptr_t addr, uint32_t w0, uint32_t w1, uint32_t w2, uint32_t w3) {
    const uint32_t *ins = (const uint32_t *)addr;
    return (ins[0] == w0 && ins[1] == w1 && ins[2] == w2 && ins[3] == w3);
}

static int sdvTryResolveJitBackend(void) {
    if (gHarmonyJitDetour) return 1;
    // Fallback dynamic lookup if SDViOS_JIT was loaded with global symbols
    sdv_jit_detour_fn d = (sdv_jit_detour_fn)dlsym(RTLD_DEFAULT, "sdv_jit_harmony_detour");
    if (d) {
        gHarmonyJitDetour   = d;
        gHarmonyJitUndetour = (sdv_jit_undetour_fn)dlsym(RTLD_DEFAULT, "sdv_jit_harmony_undetour");
        gHarmonyJitEnabled  = (sdv_jit_int_fn)dlsym(RTLD_DEFAULT, "sdv_jit_harmony_is_enabled");
        gHarmonyJitCount    = (sdv_jit_int_fn)dlsym(RTLD_DEFAULT, "sdv_jit_harmony_get_detour_count");
        gHarmonyJitLastErr  = (sdv_jit_str_fn)dlsym(RTLD_DEFAULT, "sdv_jit_harmony_last_error");
        return 1;
    }
    return 0;
}

static int sdvReadHarmonyConfigFlag(NSString *docsPath) {
    if (!docsPath.length) return 1;
    NSString *cfgPath = [[docsPath stringByAppendingPathComponent:@".garden"] stringByAppendingPathComponent:@"harmony_engine.cfg"];
    NSString *raw = [NSString stringWithContentsOfFile:cfgPath encoding:NSUTF8StringEncoding error:nil];
    if (!raw.length) return 1; // Default ON in v3.0.1!
    NSString *trimmed = [raw stringByTrimmingCharactersInSet:NSCharacterSet.whitespaceAndNewlineCharacterSet];
    if ([trimmed hasPrefix:@"0"] || [trimmed.lowercaseString isEqualToString:@"false"] || [trimmed.lowercaseString isEqualToString:@"off"]) {
        return 0;
    }
    return 1;
}

// Called from startGardenControls() in Embedded.m BEFORE main() / mono_jit_init()!
static void sdvInitHarmonyEngineOnBoot(NSString *docsPath) {
    if (docsPath.length) {
        NSString *errDir = [docsPath stringByAppendingPathComponent:@"ErrorLogs"];
        [[NSFileManager defaultManager] createDirectoryAtPath:errDir withIntermediateDirectories:YES attributes:nil error:nil];
        snprintf(gHarmonyLogPath, sizeof(gHarmonyLogPath), "%s/harmony-status.log", errDir.UTF8String);
        unlink(gHarmonyLogPath);
    }

    int cfgOn = sdvReadHarmonyConfigFlag(docsPath);
    __atomic_store_n(&gHarmonyConfigEnabled, cfgOn, __ATOMIC_RELEASE);

    // 1. Check if running inside SDViOS_JIT (ARM64 Native JIT build)
    if (sdvTryResolveJitBackend()) {
        __atomic_store_n(&gHarmonyMode, cfgOn ? 2 : 0, __ATOMIC_RELEASE);
        setenv("GARDEN_HARMONY_ENABLED", cfgOn ? "1" : "0", 1);
        setenv("GARDEN_HARMONY_MODE", cfgOn ? "jit" : "off", 1);
        sdvHarmonyLogLine(cfgOn
            ? "[GardenHarmony v3.0.15] Detected SDViOS_JIT -> ARM64 Native 5-Tier JIT Harmony Engine ACTIVE (atomic B + Family bypass)."
            : "[GardenHarmony v3.0.15] Detected SDViOS_JIT -> Harmony Engine DISABLED (Safe Mode).");
        return;
    }

    // 2. 0% JIT build: scan loaded dyld images to find orig SDViOS (works on SideStore, TrollStore & LiveContainer!)
    uint32_t imgCount = _dyld_image_count();
    intptr_t foundSlide = 0;
    int foundOrig = 0;
    int interpOptCovered = 0;
    for (uint32_t pass = 0; pass < 2 && !foundOrig; pass++) {
        for (uint32_t i = 0; i < imgCount; i++) {
            const char *iname = _dyld_get_image_name(i);
            if (!iname) continue;
            // Pass 0: prioritize SDViOS executable path or image 0; Pass 1: check any remaining image
            if (pass == 0) {
                if (i != 0 && !strstr(iname, "/SDViOS")) continue;
            }
            const sdv_mach_header_64 *mh = (const sdv_mach_header_64 *)_dyld_get_image_header(i);
            if (!mh || mh->magic != SDV_MH_MAGIC_64) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_GET_IMETHOD, 16)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_TRANSFORM_METHOD, 16)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_REG_PATCH_SITE, 16)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_TIER_UP_ENTER, 16)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_ENTER_GC_UNSAFE, 16)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_EXIT_GC_UNSAFE, 16)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_HR_FN_TABLE, 48)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_HR_DISABLED_CACHE, 4)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_TIERING_ENABLED, 8)) continue;
            if (!sdvMachoCoversRange(mh, SDV_ORIG_VA_TIERING_MUTEX, sizeof(pthread_mutex_t))) continue;

            intptr_t slide = _dyld_get_image_vmaddr_slide(i);
            if (!sdvVerifyCodeWords((uintptr_t)(SDV_ORIG_VA_GET_IMETHOD + slide),
                                    0xa9bc5ff8u, 0xa90157f6u, 0xa9024ff4u, 0xa9037bfdu)) continue;
            if (!sdvVerifyCodeWords((uintptr_t)(SDV_ORIG_VA_TRANSFORM_METHOD + slide),
                                    0xd10503ffu, 0xa90f67fau, 0xa9105ff8u, 0xa91157f6u)) continue;
            if (!sdvVerifyCodeWords((uintptr_t)(SDV_ORIG_VA_REG_PATCH_SITE + slide),
                                    0xa9bd57f6u, 0xa9014ff4u, 0xa9027bfdu, 0x910083fdu)) continue;
            if (!sdvVerifyCodeWords((uintptr_t)(SDV_ORIG_VA_TIER_UP_ENTER + slide),
                                    0xa9be4ff4u, 0xa9017bfdu, 0x910043fdu, 0xaa0103f4u)) continue;
            if (!sdvVerifyCodeWords((uintptr_t)(SDV_ORIG_VA_ENTER_GC_UNSAFE + slide),
                                    0xa9be4ff4u, 0xa9017bfdu, 0x910043fdu, 0xaa0003f3u)) continue;
            if (!sdvVerifyCodeWords((uintptr_t)(SDV_ORIG_VA_EXIT_GC_UNSAFE + slide),
                                    0xa9be4ff4u, 0xa9017bfdu, 0x910043fdu, 0xb0002368u)) continue;

            void **hrTable = (void **)(uintptr_t)(SDV_ORIG_VA_HR_FN_TABLE + slide);
            if ((uintptr_t)hrTable[0] != 1u) continue;
            if ((uintptr_t)hrTable[3] != (uintptr_t)(SDV_ORIG_VA_HR_STUB_ENABLED + slide)) continue;
            if ((uintptr_t)hrTable[4] != (uintptr_t)(SDV_ORIG_VA_HR_STUB_NOINLINE + slide)) continue;

            interpOptCovered = sdvMachoCoversRange(mh, SDV_ORIG_VA_INTERP_OPT, 4);
            foundSlide = slide;
            foundOrig = 1;
            break;
        }
    }

    if (!foundOrig) {
        __atomic_store_n(&gHarmonyInterpReady, 0, __ATOMIC_RELEASE);
        __atomic_store_n(&gHarmonyMode, 0, __ATOMIC_RELEASE);
        setenv("GARDEN_HARMONY_ENABLED", "0", 1);
        setenv("GARDEN_HARMONY_MODE", "unsupported", 1);
        sdvHarmonyLogLine("[GardenHarmony v3.0.15] Binary fingerprint did not match orig 0% JIT SDViOS (waiting for JIT registration or staying safe-disabled).");
        return;
    }

    gFnGetImethod      = (sdv_mono_interp_get_imethod_fn)(uintptr_t)(SDV_ORIG_VA_GET_IMETHOD + foundSlide);
    gFnTransformMethod = (sdv_mono_interp_transform_method_fn)(uintptr_t)(SDV_ORIG_VA_TRANSFORM_METHOD + foundSlide);
    gFnEnterGcUnsafe   = (sdv_mono_enter_gc_unsafe_fn)(uintptr_t)(SDV_ORIG_VA_ENTER_GC_UNSAFE + foundSlide);
    gFnExitGcUnsafe    = (sdv_mono_exit_gc_unsafe_fn)(uintptr_t)(SDV_ORIG_VA_EXIT_GC_UNSAFE + foundSlide);
    gFnErrorCleanup    = (sdv_mono_error_cleanup_fn)(uintptr_t)(SDV_ORIG_VA_ERROR_CLEANUP + foundSlide);
    if (sdvVerifyCodeWords((uintptr_t)(SDV_ORIG_VA_ERROR_GET_MESSAGE + foundSlide),
                           0xd10143ffu, 0xa90257f6u, 0xa9034ff4u, 0xa9047bfdu)) {
        gFnErrorGetMessage = (sdv_mono_error_get_message_fn)(uintptr_t)(SDV_ORIG_VA_ERROR_GET_MESSAGE + foundSlide);
    }
    gPtrHrDisabledFlag = (volatile int32_t *)(uintptr_t)(SDV_ORIG_VA_HR_DISABLED_CACHE + foundSlide);
    gPtrTieringEnabled = (volatile uint8_t *)(uintptr_t)(SDV_ORIG_VA_TIERING_ENABLED + foundSlide);
    gPtrTieringMutex   = (pthread_mutex_t *)(uintptr_t)(SDV_ORIG_VA_TIERING_MUTEX + foundSlide);

    if (!cfgOn) {
        __atomic_store_n(&gHarmonyInterpReady, 0, __ATOMIC_RELEASE);
        __atomic_store_n(&gHarmonyMode, 0, __ATOMIC_RELEASE);
        setenv("GARDEN_HARMONY_ENABLED", "0", 1);
        setenv("GARDEN_HARMONY_MODE", "off", 1);
        sdvHarmonyLogLine("[GardenHarmony v3.0.15] 0% JIT Harmony Engine DISABLED by user (Safe Mode).");
        return;
    }

    // CRITICAL v3.0.7 FIX: Clear INTERP_OPT_TIERING (bit 4 = 0x10) in writable __DATA mono_interp_opt (0x1005fb248)
    // BEFORE main()/mono_interp_init() runs! Disassembly-proven in SDViOS:
    //   - 0x1002dc40c tests bit 4 before calling mono_interp_tiering_init (0x1003080f0), leaving tiering_enabled=0.
    //   - Eliminates MINT_TIER_PATCHPOINT (0x1003086b4) NULL patchpoints SIGSEGV and tiering.c:102 g_assert SIGABRT!
    //   - MINT_TIER_ENTER_METHOD (0x1002e18a4 -> 0x1003083d0) still jumps straight to repl_im->code without checking tiering_enabled!
    //   - Keeps all 5 other interp opts (0x2f: super, simd, peephole, bblocks, cprop) 100% enabled and saves 30-80 MB RAM!
    uint32_t interpOptAfter = 0;
    if (interpOptCovered) {
        uint32_t *interpOptPtr = (uint32_t *)(uintptr_t)(SDV_ORIG_VA_INTERP_OPT + foundSlide);
        uint32_t curOpt = __atomic_load_n(interpOptPtr, __ATOMIC_ACQUIRE);
        if (curOpt == 0x3fu) {
            uint32_t nextOpt = curOpt & ~SDV_INTERP_OPT_TIERING_BIT;
            __atomic_store_n(interpOptPtr, nextOpt, __ATOMIC_RELEASE);
            interpOptAfter = nextOpt;
        } else {
            interpOptAfter = curOpt;
        }
    }

    // Arm selective no_inline in writable __DATA,__data BEFORE main()/mono_jit_init()!
    void **hrTable = (void **)(uintptr_t)(SDV_ORIG_VA_HR_FN_TABLE + foundSlide);
    hrTable[3] = (void *)sdv_hr_update_enabled;
    hrTable[4] = (void *)sdv_hr_no_inline;
    if (gPtrHrDisabledFlag) {
        __atomic_store_n(gPtrHrDisabledFlag, 0, __ATOMIC_RELEASE);
    }

    __atomic_store_n(&gHarmonyInterpReady, 1, __ATOMIC_RELEASE);
    __atomic_store_n(&gHarmonyMode, 1, __ATOMIC_RELEASE);
    setenv("GARDEN_HARMONY_ENABLED", "1", 1);
    setenv("GARDEN_HARMONY_MODE", "interp", 1);

    char buf[384];
    snprintf(buf, sizeof(buf),
             "[GardenHarmony v3.0.15] 0%% JIT Mono Interpreter Detour Engine ACTIVE (slide=0x%llx, interp_opt=0x%x tiering=%s, Coop GC Unsafe + Family method/field parity, 0%% RX writes).",
             (unsigned long long)(uintptr_t)foundSlide,
             (unsigned)interpOptAfter,
             (interpOptAfter && !(interpOptAfter & SDV_INTERP_OPT_TIERING_BIT)) ? "OFF" : "ON");
    sdvHarmonyLogLine(buf);
}

// ---- Public Exported P/Invoke API (called by v3-0Harmony.dll & SDVMobileControls.dll) ----

__attribute__((visibility("default")))
int sdv_harmony_is_enabled(void) {
    if (sdvTryResolveJitBackend() && gHarmonyJitEnabled) {
        return gHarmonyJitEnabled();
    }
    return (__atomic_load_n(&gHarmonyConfigEnabled, __ATOMIC_ACQUIRE) &&
            __atomic_load_n(&gHarmonyInterpReady, __ATOMIC_ACQUIRE)) ? 1 : 0;
}

__attribute__((visibility("default")))
int sdv_harmony_get_mode(void) {
    if (sdvTryResolveJitBackend()) {
        return (gHarmonyJitEnabled && gHarmonyJitEnabled()) ? 2 : 0;
    }
    return (__atomic_load_n(&gHarmonyConfigEnabled, __ATOMIC_ACQUIRE) &&
            __atomic_load_n(&gHarmonyInterpReady, __ATOMIC_ACQUIRE)) ? 1 : 0;
}

__attribute__((visibility("default")))
int sdv_harmony_get_detour_count(void) {
    if (sdvTryResolveJitBackend() && gHarmonyJitCount) {
        return gHarmonyJitCount();
    }
    return __atomic_load_n(&gInterpDetourActiveCount, __ATOMIC_ACQUIRE);
}

__attribute__((visibility("default")))
const char *sdv_harmony_last_error(void) {
    if (sdvTryResolveJitBackend() && gHarmonyJitLastErr) {
        const char *s = gHarmonyJitLastErr();
        if (s && s[0]) return s;
    }
    return gHarmonyLastErr[0] ? gHarmonyLastErr : NULL;
}

static void sdvWidenSingleMonoMethodFlags(void *m) {
    if (!m) return;
    uint16_t *flagsPtr = (uint16_t *)((uint8_t *)m + SDV_MONO_METHOD_FLAGS_OFF);
    uint16_t cur = __atomic_load_n(flagsPtr, __ATOMIC_RELAXED);
    for (;;) {
        uint16_t acc = cur & 0x7u;
        if (acc != 2u && acc != 4u) return; // FamANDAssem (2) or Family (4) only
        // NEVER promote to Public (6)! Promoting protected getters/setters to Public (6) can expose
        // non-[XmlIgnore] protected properties to XmlSerializer (BindingFlags.Public), breaking SpaceCore Load/Save.
        // Widening Family (4) -> FamORAssem (5, protected internal) and FamANDAssem (2) -> Assembly (3, internal)
        // stays IsPublic == false while passing can_access_member (0x1002132fc -> 0x100214dd0) via [IgnoresAccessChecksTo]
        // and preserving 100% ECMA-335 vtable override validity!
        uint16_t targetAcc = (acc == 4u) ? 5u : 3u;
        uint16_t next = (uint16_t)((cur & ~0x7u) | targetAcc);
        if (__atomic_compare_exchange_n(flagsPtr, &cur, next, 1, __ATOMIC_RELEASE, __ATOMIC_RELAXED)) {
            return;
        }
    }
}

// Widens protected (Family=4 / FamANDAssem=2) methods (including unwrapping MonoMethodInflated->declaring at +0x40)
// so DMD wrappers pass mono_method_can_access_method on 0% JIT even for sealed/generic/struct/unrelated targets!
__attribute__((visibility("default")))
void sdv_harmony_allow_method(void *mono_method) {
    // ARM64 JIT already handles DMDASM. visibility natively via sdv_jit_can_access_method — no struct mutation needed!
    if (sdvTryResolveJitBackend()) return;
    void *cur = mono_method;
    for (int depth = 0; cur && depth < 8; depth++) {
        sdvWidenSingleMonoMethodFlags(cur);
        uint8_t bitfld = *((const uint8_t *)cur + SDV_MONO_METHOD_BITFLD_OFF);
        if ((bitfld & 0x10u) == 0u) break; // not is_inflated
        void *decl = sdvImReadPtr(cur, SDV_MONO_INFLATED_DECL_OFF);
        if (!decl || decl == cur) break;
        cur = decl;
    }
}

// Widens protected (Family=4 / FamANDAssem=2) fields on 0% JIT (MonoClassField->type->attrs at +0x08 low 3 bits)
// so DMD wrappers accessing protected fields (ldfld/stfld/ldflda) pass mono_method_can_access_field (0x1002131b0)
// with 100% parity with ARM64 JIT's sdv_jit_can_access_field and 0% RX writes!
__attribute__((visibility("default")))
void sdv_harmony_allow_field(void *mono_field) {
    // ARM64 JIT already handles DMDASM. visibility natively via sdv_jit_can_access_field — no struct mutation needed!
    if (sdvTryResolveJitBackend()) return;
    if (!mono_field) return;
    void *ftype = sdvImReadPtr(mono_field, SDV_MONO_FIELD_TYPE_OFF);
    if (!ftype) return;
    uint16_t *attrsPtr = (uint16_t *)((uint8_t *)ftype + SDV_MONO_TYPE_ATTRS_OFF);
    uint16_t cur = __atomic_load_n(attrsPtr, __ATOMIC_RELAXED);
    for (;;) {
        uint16_t acc = cur & 0x7u;
        if (acc != 2u && acc != 4u) return; // FamANDAssem (2) or Family (4) only
        // CRITICAL FIX: NEVER promote protected fields to Public (6)!
        // Promoting StardewValley.NPC.extraDialogueMessageToAddThisMorning (type Dialogue, no default ctor, no [XmlIgnore])
        // to Public (6) exposes it to BindingFlags.Public and crashes SpaceCore's XmlSerializer with
        // XmlConstructorInaccessible on BOTH LoadGameMenu ("No Saved Games Found") and SaveGame ("Saving..." hang)!
        // Widening Family (4) -> FamORAssem (5) and FamANDAssem (2) -> Assembly (3) keeps IsPublic == false while
        // passing mono_method_can_access_field (0x1002131b0 -> 0x1002132fc -> 0x100214dd0) via [IgnoresAccessChecksTo]!
        uint16_t targetAcc = (acc == 4u) ? 5u : 3u;
        uint16_t next = (uint16_t)((cur & ~0x7u) | targetAcc);
        if (__atomic_compare_exchange_n(attrsPtr, &cur, next, 1, __ATOMIC_RELEASE, __ATOMIC_RELAXED)) {
            return;
        }
    }
}

static inline void sdvRedirectImethodToRepl(void *im, void *repl_im, uint32_t replStack, uint32_t replAlloca) {
    if (!im || !repl_im || im == repl_im) return;
    __atomic_fetch_or((uint8_t *)im + SDV_IM_OFF_FLAGS, SDV_IM_FLAG_OPTIMIZED, __ATOMIC_RELEASE);
    __atomic_thread_fence(__ATOMIC_SEQ_CST);
    if (replStack > sdvImReadU32(im, SDV_IM_OFF_STACK_SIZE))
        sdvImWriteU32(im, SDV_IM_OFF_STACK_SIZE, replStack);
    if (replAlloca > sdvImReadU32(im, SDV_IM_OFF_ALLOCA_SIZE))
        sdvImWriteU32(im, SDV_IM_OFF_ALLOCA_SIZE, replAlloca);
    sdvImWritePtr(im, SDV_IM_OFF_OPTIMIZED, repl_im);
    sdvImWriteI32(im, SDV_IM_OFF_ENTRY_COUNT, 100000);
    __atomic_thread_fence(__ATOMIC_RELEASE);
    sdvImWritePtr(im, SDV_IM_OFF_CODE, kSdvInterpTierRedirectCode);
    __atomic_thread_fence(__ATOMIC_RELEASE);
    sdvImWriteI32(im, SDV_IM_OFF_TRANSFORMED, 1);
}

__attribute__((visibility("default")))
void sdv_harmony_tick_maintenance(void) {
    if (sdvTryResolveJitBackend()) return; // Not needed for ARM64 native JIT
    if (!__atomic_load_n(&gHarmonyInterpReady, __ATOMIC_ACQUIRE)) return;

    os_unfair_lock_lock(&gHarmonyLock);
    for (int i = 0; i < gInterpDetourUsed; i++) {
        if (gInterpDetours[i].active) {
            // Keep entry_count safely above INTERP_TIER_ENTRY_LIMIT (1000) and far below INT32_MAX
            // so even 100+ hour sessions calling a hot patched method 60k/sec never wrap int32!
            if (gInterpDetours[i].orig_im) {
                sdvImWriteI32(gInterpDetours[i].orig_im, SDV_IM_OFF_ENTRY_COUNT, 100000);
            }
            if (gInterpDetours[i].pre_opt_im) {
                sdvImWriteI32(gInterpDetours[i].pre_opt_im, SDV_IM_OFF_ENTRY_COUNT, 100000);
            }
            for (int k = 0; k < gInterpDetours[i].superseded_count; k++) {
                if (gInterpDetours[i].superseded_repls[k]) {
                    sdvImWriteI32(gInterpDetours[i].superseded_repls[k], SDV_IM_OFF_ENTRY_COUNT, 100000);
                }
            }
        }
    }
    os_unfair_lock_unlock(&gHarmonyLock);
}

// MUST only be called while the current thread is inside gFnEnterGcUnsafe (STATE_RUNNING)!
static int sdvEnsureImethodTransformed(void *im, const char *role) {
    if (!im || !gFnTransformMethod) return -4;
    if (sdvImReadI32(im, SDV_IM_OFF_TRANSFORMED) != 0 && sdvImReadPtr(im, SDV_IM_OFF_CODE) != NULL) {
        return 0;
    }
    uint8_t errBuf[256];
    memset(errBuf, 0, sizeof(errBuf));
    gFnTransformMethod(im, NULL, errBuf);
    uint16_t errCode = 0;
    memcpy(&errCode, errBuf, sizeof(errCode));
    if (errCode != 0) {
        const char *msg = gFnErrorGetMessage ? gFnErrorGetMessage(errBuf) : NULL;
        snprintf(gHarmonyLastErr, sizeof(gHarmonyLastErr), "%s transform MonoError(%u): %s",
                 role ? role : "imethod", (unsigned)errCode, (msg && msg[0]) ? msg : "unknown");
        char logBuf[640];
        snprintf(logBuf, sizeof(logBuf), "[GardenHarmony v3.0.15] ERROR: %s", gHarmonyLastErr);
        sdvHarmonyLogLine(logBuf);
        if (gFnErrorCleanup) gFnErrorCleanup(errBuf);
        return -4;
    }
    if (sdvImReadI32(im, SDV_IM_OFF_TRANSFORMED) == 0 || sdvImReadPtr(im, SDV_IM_OFF_CODE) == NULL) {
        snprintf(gHarmonyLastErr, sizeof(gHarmonyLastErr), "%s transform returned empty code", role ? role : "imethod");
        return -4;
    }
    return 0;
}

__attribute__((visibility("default")))
int sdv_harmony_detour(void *orig_method, void *repl_method) {
    if (!orig_method || !repl_method || orig_method == repl_method) return -1;

    // ARM64 JIT path (delegates to SDViOS_JIT 5-tier native ARM64 patcher)
    if (sdvTryResolveJitBackend()) {
        return gHarmonyJitDetour(orig_method, repl_method);
    }

    // 0% JIT Mono Interpreter path
    if (!__atomic_load_n(&gHarmonyConfigEnabled, __ATOMIC_ACQUIRE)) return -2;
    if (!__atomic_load_n(&gHarmonyInterpReady, __ATOMIC_ACQUIRE) ||
        !gFnGetImethod || !gFnTransformMethod || !gFnEnterGcUnsafe || !gFnExitGcUnsafe) return -2;

    if (gPtrHrDisabledFlag && __atomic_load_n(gPtrHrDisabledFlag, __ATOMIC_RELAXED) != 0) {
        __atomic_store_n(gPtrHrDisabledFlag, 0, __ATOMIC_RELEASE);
    }

    // Set MonoMethod->skip_visibility (+0x21 bit 5 = 0x20) on repl_method BEFORE transform!
    __atomic_fetch_or((uint8_t *)repl_method + SDV_MONO_METHOD_BITFLD_OFF, 0x20u, __ATOMIC_RELEASE);

    // Serialize detours while in STATE_BLOCKING (GC Safe) so waiting never blocks Mono SGen Coop GC,
    // and NEVER hold os_unfair_lock (&gHarmonyLock) across Mono runtime calls!
    sdvHarmonyDetourLock();
    gHarmonyLastErr[0] = '\0';

    int alreadyActive = 0;
    os_unfair_lock_lock(&gHarmonyLock);
    for (int i = 0; i < gInterpDetourUsed; i++) {
        if (gInterpDetours[i].orig_method == orig_method && gInterpDetours[i].active) {
            alreadyActive = 1;
            break;
        }
    }
    os_unfair_lock_unlock(&gHarmonyLock);

    // CRITICAL v3.0.3 FIX: P/Invoke enters native C in STATE_BLOCKING (GC Safe).
    // mono_interp_get_imethod & mono_interp_transform_method require STATE_RUNNING (GC Unsafe);
    // calling them in STATE_BLOCKING caused Mono Coop GC to abort (`Cannot transition thread from STATE_BLOCKING with DO_BLOCKING`)
    // whenever transform initialized a class or acquired a MonoCoopMutex!
    void *stackdata[2];
    stackdata[0] = (void *)stackdata;
    stackdata[1] = (void *)"sdv_harmony_detour";
    void *gcCookie = gFnEnterGcUnsafe(stackdata);

    void *orig_im = gFnGetImethod(orig_method);
    void *repl_im = gFnGetImethod(repl_method);
    int preErr = 0;

    if (!orig_im || !repl_im || orig_im == repl_im) {
        preErr = -1;
    } else if (sdvImReadPtr(orig_im, SDV_IM_OFF_METHOD) != orig_method ||
               sdvImReadPtr(repl_im, SDV_IM_OFF_METHOD) != repl_method) {
        snprintf(gHarmonyLastErr, sizeof(gHarmonyLastErr), "InterpMethod ABI self-check failed");
        sdvHarmonyLogLine("[GardenHarmony v3.0.15] ERROR: InterpMethod ABI self-check failed!");
        preErr = -5;
    } else if (sdvImReadI32(orig_im, SDV_IM_OFF_CODE_TYPE) == SDV_IM_CODE_COMPILED) {
        // Reject AOT-compiled methods (System.Private.CoreLib.aotdata.arm64) safely
        preErr = -3;
    } else {
        uint32_t origParams = sdvImReadU32(orig_im, SDV_IM_OFF_PARAM_COUNT);
        uint32_t origThis   = sdvImReadU32(orig_im, SDV_IM_OFF_HASTHIS);
        uint32_t replParams = sdvImReadU32(repl_im, SDV_IM_OFF_PARAM_COUNT);
        uint32_t replThis   = sdvImReadU32(repl_im, SDV_IM_OFF_HASTHIS);
        int sigOk = 0;
        if (origThis && !replThis) {
            sigOk = (replParams == origParams + 1u);
        } else if (origThis == replThis) {
            sigOk = (replParams == origParams);
        }
        if (!sigOk) {
            preErr = -5;
        } else if (sdvEnsureImethodTransformed(repl_im, "repl") != 0) {
            preErr = -4;
        } else if (!alreadyActive && sdvEnsureImethodTransformed(orig_im, "orig") != 0) {
            preErr = -4;
        }
    }

    gFnExitGcUnsafe(gcCookie, stackdata);

    if (preErr != 0) {
        sdvHarmonyDetourUnlock();
        return preErr;
    }

    // CRITICAL v3.0.4/v3.0.5 FIX for upstream .NET 8.0.33 tiering.c:145/152 inverted-tag SIGSEGV on MINT_CALLVIRT_FAST!
    // Setting imethod->optimized (+0xc8 bit 2 = 0x04) BEFORE publishing optimized_imethod (under tiering_mutex):
    //   1) Makes mono_interp_register_imethod_patch_site return immediately -> ZERO +1 misaligned vtable/pair->value SIGSEGV!
    //   2) Makes transform.c:1201 skip registering orig_im in td->imethod_items -> preserves 100% virtual polymorphism & unboxing!
    //   3) MINT_TIER_ENTER_METHOD -> mono_interp_tier_up_frame_enter (0x1003083d0) jumps straight to repl_im!
    //   4) v3.0.5: If Mono already tiered up orig_im BEFORE this detour (orig_im->optimized_imethod == pre_opt_im != NULL),
    //      redirect pre_opt_im as well so callers whose vtable/data_items already point at pre_opt_im also hit repl_im!
    int tierLocked = sdvTieringLock();
    os_unfair_lock_lock(&gHarmonyLock);

    SdvInterpDetourSlot *slot = NULL;
    for (int i = 0; i < gInterpDetourUsed; i++) {
        if (gInterpDetours[i].orig_im == orig_im) {
            slot = &gInterpDetours[i];
            break;
        }
    }
    if (!slot) {
        if (gInterpDetourUsed >= SDV_MAX_INTERP_DETOURS) {
            os_unfair_lock_unlock(&gHarmonyLock);
            sdvTieringUnlock(tierLocked);
            sdvHarmonyDetourUnlock();
            return -6;
        }
        slot = &gInterpDetours[gInterpDetourUsed++];
        memset(slot, 0, sizeof(*slot));
        slot->orig_method = orig_method;
        slot->orig_im     = orig_im;
    }

    // If repl_im was previously superseded on this slot, restore its original code pointer BEFORE clearing optimized_imethod!
    for (int k = 0; k < slot->superseded_count; k++) {
        if (slot->superseded_repls[k] == repl_im) {
            if (slot->superseded_codes[k]) {
                sdvImWritePtr(repl_im, SDV_IM_OFF_CODE, slot->superseded_codes[k]);
                __atomic_thread_fence(__ATOMIC_SEQ_CST);
            }
            for (int m = k + 1; m < slot->superseded_count; m++) {
                slot->superseded_repls[m - 1] = slot->superseded_repls[m];
                slot->superseded_codes[m - 1] = slot->superseded_codes[m];
            }
            slot->superseded_count--;
            break;
        }
    }

    // Ensure repl_im itself is marked optimized and never triggers recursive tiering or patch-site registration
    __atomic_fetch_or((uint8_t *)repl_im + SDV_IM_OFF_FLAGS, SDV_IM_FLAG_OPTIMIZED, __ATOMIC_RELEASE);
    sdvImWritePtr(repl_im, SDV_IM_OFF_OPTIMIZED, NULL);
    sdvImWriteI32(repl_im, SDV_IM_OFF_ENTRY_COUNT, 0);

    uint32_t replStack  = sdvImReadU32(repl_im, SDV_IM_OFF_STACK_SIZE);
    uint32_t replAlloca = sdvImReadU32(repl_im, SDV_IM_OFF_ALLOCA_SIZE);

    if (!slot->active) {
        slot->saved_code           = (const uint16_t *)sdvImReadPtr(orig_im, SDV_IM_OFF_CODE);
        slot->saved_stack_size     = sdvImReadU32(orig_im, SDV_IM_OFF_STACK_SIZE);
        slot->saved_alloca_size    = sdvImReadU32(orig_im, SDV_IM_OFF_ALLOCA_SIZE);
        slot->saved_transformed    = sdvImReadI32(orig_im, SDV_IM_OFF_TRANSFORMED);
        slot->saved_code_type      = sdvImReadI32(orig_im, SDV_IM_OFF_CODE_TYPE);
        slot->saved_optimized_flag = (uint8_t)(__atomic_load_n((const uint8_t *)orig_im + SDV_IM_OFF_FLAGS, __ATOMIC_ACQUIRE) & SDV_IM_FLAG_OPTIMIZED);
        slot->superseded_count     = 0;
        void *existingOpt = sdvImReadPtr(orig_im, SDV_IM_OFF_OPTIMIZED);
        if (existingOpt && existingOpt != orig_im && existingOpt != repl_im) {
            slot->pre_opt_im         = existingOpt;
            slot->pre_opt_saved_code = (const uint16_t *)sdvImReadPtr(existingOpt, SDV_IM_OFF_CODE);
        } else {
            slot->pre_opt_im         = NULL;
            slot->pre_opt_saved_code = NULL;
        }
    } else if (slot->cur_repl_im && slot->cur_repl_im != repl_im) {
        // Multi-mod stacking: preserve superseded replacement's original code before redirecting it
        const uint16_t *prevCode = (const uint16_t *)sdvImReadPtr(slot->cur_repl_im, SDV_IM_OFF_CODE);
        int alreadyTracked = 0;
        for (int k = 0; k < slot->superseded_count; k++) {
            if (slot->superseded_repls[k] == slot->cur_repl_im) { alreadyTracked = 1; break; }
        }
        if (!alreadyTracked && slot->superseded_count < SDV_MAX_SUPERSEDED_REPLS && prevCode && prevCode != kSdvInterpTierRedirectCode) {
            slot->superseded_repls[slot->superseded_count] = slot->cur_repl_im;
            slot->superseded_codes[slot->superseded_count] = prevCode;
            slot->superseded_count++;
        }
        // Forward any cached delegate pointing at previously superseded replacements as well as cur_repl_im
        for (int k = 0; k < slot->superseded_count; k++) {
            if (slot->superseded_repls[k] && slot->superseded_repls[k] != repl_im) {
                sdvRedirectImethodToRepl(slot->superseded_repls[k], repl_im, replStack, replAlloca);
            }
        }
        sdvRedirectImethodToRepl(slot->cur_repl_im, repl_im, replStack, replAlloca);
    }

    // If Mono had already tiered up orig_im before Harmony patched it, redirect that pre-optimized InterpMethod too!
    if (slot->pre_opt_im && slot->pre_opt_im != repl_im) {
        sdvRedirectImethodToRepl(slot->pre_opt_im, repl_im, replStack, replAlloca);
    }

    // Publish orig_im redirect (mark optimized = 1 + barrier BEFORE optimized_imethod, and code = redirect LAST!)
    const char *origAsm = sdvGetMethodAssemblyName(orig_method);
    if (!origAsm || strcmp(origAsm, "System.Private.CoreLib") != 0) {
        sdvImWriteI32(orig_im, SDV_IM_OFF_CODE_TYPE, SDV_IM_CODE_INTERP);
    }
    sdvRedirectImethodToRepl(orig_im, repl_im, replStack, replAlloca);

    int wasActive = slot->active;
    slot->cur_repl_im = repl_im;
    slot->active = 1;
    if (!wasActive) {
        __atomic_fetch_add(&gInterpDetourActiveCount, 1, __ATOMIC_RELEASE);
    }

    os_unfair_lock_unlock(&gHarmonyLock);
    sdvTieringUnlock(tierLocked);
    sdvHarmonyDetourUnlock();
    return 0;
}

__attribute__((visibility("default")))
int sdv_harmony_undetour(void *orig_method) {
    if (!orig_method) return -1;

    if (sdvTryResolveJitBackend() && gHarmonyJitUndetour) {
        return gHarmonyJitUndetour(orig_method);
    }

    if (!__atomic_load_n(&gHarmonyInterpReady, __ATOMIC_ACQUIRE)) return -2;

    sdvHarmonyDetourLock();
    int tierLocked = sdvTieringLock();
    os_unfair_lock_lock(&gHarmonyLock);
    int restored = 0;
    for (int i = 0; i < gInterpDetourUsed; i++) {
        SdvInterpDetourSlot *slot = &gInterpDetours[i];
        if (slot->active && slot->orig_method == orig_method && slot->orig_im && slot->saved_code) {
            void *orig_im = slot->orig_im;
            for (int k = 0; k < slot->superseded_count; k++) {
                void *supIm = slot->superseded_repls[k];
                const uint16_t *supCode = slot->superseded_codes[k];
                if (supIm && supCode) {
                    sdvImWritePtr(supIm, SDV_IM_OFF_CODE, supCode);
                    __atomic_thread_fence(__ATOMIC_SEQ_CST);
                    sdvImWritePtr(supIm, SDV_IM_OFF_OPTIMIZED, NULL);
                    sdvImWriteI32(supIm, SDV_IM_OFF_ENTRY_COUNT, 0);
                }
            }
            slot->superseded_count = 0;
            if (slot->pre_opt_im && slot->pre_opt_saved_code) {
                sdvImWritePtr(slot->pre_opt_im, SDV_IM_OFF_CODE, slot->pre_opt_saved_code);
                __atomic_thread_fence(__ATOMIC_SEQ_CST);
                sdvImWritePtr(slot->pre_opt_im, SDV_IM_OFF_OPTIMIZED, NULL);
                sdvImWriteI32(slot->pre_opt_im, SDV_IM_OFF_ENTRY_COUNT, 0);
            }
            sdvImWritePtr(orig_im, SDV_IM_OFF_CODE, slot->saved_code);
            __atomic_thread_fence(__ATOMIC_SEQ_CST);
            sdvImWritePtr(orig_im, SDV_IM_OFF_OPTIMIZED, slot->pre_opt_im);
            sdvImWriteI32(orig_im, SDV_IM_OFF_ENTRY_COUNT, 0);
            __atomic_thread_fence(__ATOMIC_SEQ_CST);
            // Restore original optimized bit AFTER clearing optimized_imethod while still holding tiering_mutex,
            // so neither register_imethod_patch_site nor register_patch_site_for_item can hit g_assert(!imethod->optimized)!
            if (!slot->pre_opt_im && (slot->saved_optimized_flag & SDV_IM_FLAG_OPTIMIZED) == 0u) {
                __atomic_fetch_and((uint8_t *)orig_im + SDV_IM_OFF_FLAGS, (uint8_t)(~SDV_IM_FLAG_OPTIMIZED), __ATOMIC_RELEASE);
            }
            slot->cur_repl_im = NULL;
            slot->pre_opt_im = NULL;
            slot->pre_opt_saved_code = NULL;
            slot->active = 0;
            __atomic_fetch_sub(&gInterpDetourActiveCount, 1, __ATOMIC_RELEASE);
            restored = 1;
            break;
        }
    }
    os_unfair_lock_unlock(&gHarmonyLock);
    sdvTieringUnlock(tierLocked);
    sdvHarmonyDetourUnlock();
    return restored ? 0 : -1;
}
