#!/usr/bin/env python3
"""Run actual JIT detour bookkeeping/write functions on a host with mocked iOS/Mono calls.

This tests C logic and emitted branch words, not ARM64 execution or iOS W^X.
Pass --source to compare an older main_jit.m without changing the test.
"""
import argparse
from pathlib import Path
import re
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--source', type=Path, default=Path(__file__).resolve().parents[1] / 'scripts/jit/main_jit.m')
args = parser.parse_args()
source = args.source.read_text()


def function(name):
    match = re.search(r'^[^\n;]*\b' + re.escape(name) + r'\([^;]*?\)\s*\{', source, re.M)
    if not match:
        raise ValueError('Missing function ' + name)
    start = source.index('{', match.start())
    depth = 1
    pos = start + 1
    while depth:
        depth += (source[pos] == '{') - (source[pos] == '}')
        pos += 1
    return source[match.start():pos]


slot = re.search(r'typedef struct \{\s*void\s+\*orig_method;.*?\} SdvJitDetourSlot;', source, re.S).group()
prefix = r'''
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdatomic.h>
#include <sys/mman.h>
#define SDV_MAX_JIT_DETOURS 4096
#define SDV_PAGE_SIZE 16384ULL
#define SDV_PAGE_MASK (~(SDV_PAGE_SIZE-1ULL))
#define DISPATCH_TIME_FOREVER 0
static int g_jit_harmony_lock;
static _Atomic int g_jit_harmony_enabled=1, g_jit_detour_active_count;
static int g_jit_detour_used;
static char g_jit_harmony_last_err[512];
static int g_mirror_mode, g_wx_strict_mode, g_jit_use_map_jit, g_has_aprr_protect;
static int fail_rx;
static int fake_mprotect(void *p, size_t n, int prot) { (void)p;(void)n;return (fail_rx && (prot & PROT_EXEC)) ? -1 : 0; }
#define mprotect fake_mprotect
static void mono_codeman_enable_write(void) {}
static void mono_codeman_disable_write(void) {}
static void sys_icache_invalidate(void *p,size_t n) { (void)p;(void)n; }
static void *sdv_mirror_rx_to_rw(uintptr_t p) { return (void *)p; }
static int sdv_is_in_jit_chunk(uintptr_t p) { (void)p;return 1; }
static int sdv_jit_harmony_sem(void) { return 0; }
static void dispatch_semaphore_wait(int a,int b) { (void)a;(void)b; }
static void dispatch_semaphore_signal(int a) { (void)a; }
static void os_unfair_lock_lock(int *p) { (void)p; }
static void os_unfair_lock_unlock(int *p) { (void)p; }
typedef struct { void *code; uint8_t pad[56]; } FakeMethod;
static void *mono_compile_method(void *p) { return ((FakeMethod *)p)->code; }
static void sdv_jit_capture_compile_error(void *p,const char *s) { (void)p;(void)s; }
static void *mono_threads_enter_gc_unsafe_region_internal(void *p) { return p; }
static void mono_threads_exit_gc_unsafe_region_internal(void *p,void *s) { (void)p;(void)s; }
static void *mono_domain_get(void) { return (void *)1; }
static void *mono_jit_info_table_find(void *d,void *p) { (void)d;return p; }
static int mono_jit_info_get_code_size(void *p) { (void)p;return 64; }
static _Alignas(16) uint32_t code[32], trampoline[4];
static void *sdv_jit_alloc_trampoline_near(void *p) { (void)p;return trampoline; }
static void sdv_jit_encode_abs_jump_16(uint32_t out[4],void *to) {
    out[0]=0x58000050u;out[1]=0xd61f0200u;memcpy(out+2,&to,8);
}
'''
body = '\n'.join(function(name) for name in [
    'sdv_jit_atomic_copy_words', 'sdv_jit_write_code', 'sdv_jit_in_b26_range',
    'sdv_jit_harmony_detour', 'sdv_jit_harmony_undetour'])
tests = r'''
static int failures;
#define CHECK(c,name) do { if (!(c)) { printf("FAIL %s\n",name);failures++; } else printf("PASS %s\n",name); } while(0)
static void reset(void) {
    memset(g_jit_detours,0,sizeof(g_jit_detours));g_jit_detour_used=0;atomic_store(&g_jit_detour_active_count,0);
    memset(code,0,sizeof(code));memset(trampoline,0,sizeof(trampoline));g_wx_strict_mode=0;fail_rx=0;
}
int main(void) {
    reset();
    FakeMethod original={code,{0}}, far={(void *)((uintptr_t)code+(256ULL<<20)),{0}};
    FakeMethod near1={(void *)((uintptr_t)code+64),{0}},near2={(void *)((uintptr_t)code+96),{0}};
    CHECK(sdv_jit_harmony_detour(&original,&far)==0,"initial far detour");
    CHECK(sdv_jit_harmony_undetour(&original)==0,"undetour");
    CHECK(sdv_jit_harmony_detour(&original,&near1)==0,"reattach to direct branch");
    uint32_t expected=0;sdv_jit_in_b26_range(code,near2.code,&expected);
    CHECK(sdv_jit_harmony_detour(&original,&near2)==0 && code[0]==expected,
          "re-detour after cached trampoline updates actual active branch");

    reset();
    FakeMethod other={code,{0}};
    g_jit_detour_used=2;
    g_jit_detours[0].orig_method=&original;g_jit_detours[0].orig_code=code;
    g_jit_detours[1].orig_method=&other;g_jit_detours[1].orig_code=code;g_jit_detours[1].active=1;
    code[0]=0xabcdef01;
    CHECK(sdv_jit_harmony_detour(&original,&near1)==-6 && code[0]==0xabcdef01,
          "inactive exact slot cannot bypass active generic code collision");

    reset();g_wx_strict_mode=1;fail_rx=1;
    uint32_t insn=0x14000010;
    CHECK(sdv_jit_write_code(code,&insn,4)!=0,"RX permission restore failure is reported");
    printf("%d failure(s)\n",failures);return failures ? 1 : 0;
}
'''
with tempfile.TemporaryDirectory(prefix='garden-jit-regression-') as temp:
    c = Path(temp) / 'jit.c'
    exe = Path(temp) / 'jit'
    c.write_text(prefix + '\n' + slot + '\nstatic SdvJitDetourSlot g_jit_detours[SDV_MAX_JIT_DETOURS];\n' + body + tests)
    subprocess.run(['cc', '-std=c11', '-O0', '-Wall', '-Wextra', '-Werror', str(c), '-o', str(exe)], check=True)
    raise SystemExit(subprocess.run([str(exe)]).returncode)
