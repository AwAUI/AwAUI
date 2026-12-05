/*
 * OpenHarmony / HarmonyOS NEXT ICU loader hook for .NET 10 NativeAOT.
 *
 * .NET's System.Globalization.Native (FindICULibs) only probes SONAME-versioned
 * filenames (libicuuc.so.102 .. libicuuc.so.60), whereas HarmonyOS HAP bundles
 * only package unversioned *.so libraries (libs/<abi>/libicuuc.so & libicui18n.so).
 *
 * Compiled and linked into the NativeAOT shared library with
 * -Wl,--wrap=GlobalizationNative_LoadICU when AwAUIHarmonyOSIcuMode=system.
 * Opens unversioned libicuuc.so + libicui18n.so (the 23 KB OpenHarmony NDK
 * libicu.so shim) and delegates directly to .NET's GlobalizationNative_InitICUFunctions,
 * avoiding 400+ failed dlopen probes and bridging onto HarmonyOS's system libicu.so.
 */

#include <dlfcn.h>
#include <pthread.h>
#include <stddef.h>
#include <stdint.h>

extern void GlobalizationNative_InitICUFunctions(
    void* icuuc,
    void* icui18n,
    const char* version,
    const char* suffix);

extern int32_t __real_GlobalizationNative_LoadICU(void);

static pthread_once_t g_icu_init_once = PTHREAD_ONCE_INIT;
static int32_t g_icu_init_result = 0;

static void ohos_load_icu_once(void)
{
    void* uc = dlopen("libicuuc.so", RTLD_LAZY | RTLD_LOCAL);
    void* i18n = dlopen("libicui18n.so", RTLD_LAZY | RTLD_LOCAL);
    if (uc != NULL && i18n != NULL)
    {
        GlobalizationNative_InitICUFunctions(uc, i18n, "72.1", NULL);
        g_icu_init_result = 1;
        return;
    }

    if (uc != NULL)
        dlclose(uc);
    if (i18n != NULL)
        dlclose(i18n);

    g_icu_init_result = __real_GlobalizationNative_LoadICU();
}

int32_t __wrap_GlobalizationNative_LoadICU(void)
{
    pthread_once(&g_icu_init_once, ohos_load_icu_once);
    return g_icu_init_result;
}
