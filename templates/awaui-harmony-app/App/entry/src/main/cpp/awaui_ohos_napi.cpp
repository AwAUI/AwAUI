#include <cstdint>
#include <ace/xcomponent/native_interface_xcomponent.h>
#include <napi/native_api.h>
#include <hilog/log.h>
#include <uv.h>

extern "C" {

typedef void (*AwAUIWakeupFn)();

// 应用入口（由 Native/AppEntry.cs 导出）
int32_t awaui_ohos_app_init(
    int32_t width,
    int32_t height,
    double density,
    AwAUIWakeupFn wakeupCallback);

// AwAUI.HarmonyOS 内置 C ABI 导出函数 (OhosNativeExports.cs)
void awaui_ohos_surface_created(void* ohNativeWindow, int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_changed(int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_destroyed();
int32_t awaui_ohos_drain_dispatcher();
void awaui_ohos_touch(int32_t type, int32_t tool, int64_t pointerId, float x, float y, float pressure, int64_t tsNs, uint8_t isPredicted);
void awaui_ohos_mouse(int32_t action, int32_t changedButton, int32_t pressedButtons, float x, float y, int32_t modifiers, int64_t tsNs);
uint8_t awaui_ohos_key(int32_t action, int32_t keyCode, int32_t modifiers, uint8_t isRepeat, int64_t tsNs);
void awaui_ohos_safe_area(double leftPx, double topPx, double rightPx, double bottomPx, double keyboardHeightPx);
void awaui_ohos_lifecycle(int32_t state);
void awaui_ohos_memory_pressure(int32_t level);
void awaui_ohos_device_type(int32_t deviceType);
void awaui_ohos_config_changed(uint8_t prefersDark, double fontScale, uint8_t prefersReducedMotion, uint8_t highContrast);
uint8_t awaui_ohos_back_pressed();

} // extern "C"

namespace {

double g_density = 3.0;
int32_t g_mouseButtons = 0;
bool g_initialized = false;

double g_safeLeft = 0, g_safeTop = 0, g_safeRight = 0, g_safeBottom = 0, g_safeKeyboard = 0;
bool g_hasSafeArea = false;
int32_t g_deviceType = 0;
bool g_hasDeviceType = false;
uint8_t g_prefersDark = 0;
double g_fontScale = 1.0;
bool g_hasConfig = false;

uv_async_t g_wakeupAsync{};
bool g_wakeupReady = false;

void OnMainLoopWakeup(uv_async_t*) {
    awaui_ohos_drain_dispatcher();
}

void RequestMainLoopWakeup() {
    if (g_wakeupReady) {
        uv_async_send(&g_wakeupAsync);
    }
}

void EnsureWakeupInitialized(napi_env env) {
    if (g_wakeupReady) return;
    uv_loop_s* loop = nullptr;
    if (napi_get_uv_event_loop(env, &loop) == napi_ok && loop != nullptr) {
        if (uv_async_init(loop, &g_wakeupAsync, OnMainLoopWakeup) == 0) {
            g_wakeupReady = true;
        }
    }
}

void ReplayPendingHostState() {
    if (g_hasDeviceType) {
        awaui_ohos_device_type(g_deviceType);
    }
    if (g_hasConfig) {
        awaui_ohos_config_changed(g_prefersDark, g_fontScale, 0, 0);
    }
    if (g_hasSafeArea) {
        awaui_ohos_safe_area(g_safeLeft, g_safeTop, g_safeRight, g_safeBottom, g_safeKeyboard);
    }
}

void OnSurfaceCreatedCB(OH_NativeXComponent* component, void* window) {
    uint64_t width = 0;
    uint64_t height = 0;
    OH_NativeXComponent_GetXComponentSize(component, window, &width, &height);
    OH_LOG_Print(LOG_APP, LOG_INFO, 0xD00A001, "AwAUIHarmonyApp",
        "OnSurfaceCreated %{public}llu x %{public}llu density=%{public}.2f",
        static_cast<unsigned long long>(width),
        static_cast<unsigned long long>(height),
        g_density);

    if (!g_initialized) {
        if (awaui_ohos_app_init(
                static_cast<int32_t>(width),
                static_cast<int32_t>(height),
                g_density,
                RequestMainLoopWakeup) == 0) {
            g_initialized = true;
            ReplayPendingHostState();
        }
    }
    awaui_ohos_surface_created(window, static_cast<int32_t>(width), static_cast<int32_t>(height), g_density);
}

void OnSurfaceChangedCB(OH_NativeXComponent* component, void* window) {
    uint64_t width = 0;
    uint64_t height = 0;
    OH_NativeXComponent_GetXComponentSize(component, window, &width, &height);
    awaui_ohos_surface_changed(static_cast<int32_t>(width), static_cast<int32_t>(height), g_density);
}

void OnSurfaceDestroyedCB(OH_NativeXComponent*, void*) {
    awaui_ohos_surface_destroyed();
}

void DispatchTouchEventCB(OH_NativeXComponent* component, void* window) {
    OH_NativeXComponent_TouchEvent touchEvent{};
    if (OH_NativeXComponent_GetTouchEvent(component, window, &touchEvent) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS) {
        return;
    }

    for (uint32_t i = 0; i < touchEvent.numPoints; ++i) {
        const auto& pt = touchEvent.touchPoints[i];
        OH_NativeXComponent_EventSourceType sourceType = OH_NATIVEXCOMPONENT_SOURCE_TYPE_UNKNOWN;
        OH_NativeXComponent_GetTouchEventSourceType(component, pt.id, &sourceType);
        OH_NativeXComponent_TouchPointToolType tool = OH_NATIVEXCOMPONENT_TOOL_TYPE_FINGER;
        OH_NativeXComponent_GetTouchPointToolType(component, i, &tool);
        if (sourceType == OH_NATIVEXCOMPONENT_SOURCE_TYPE_MOUSE || tool == OH_NATIVEXCOMPONENT_TOOL_TYPE_MOUSE) {
            continue;
        }
        awaui_ohos_touch(
            static_cast<int32_t>(pt.type),
            static_cast<int32_t>(tool),
            static_cast<int64_t>(pt.id),
            pt.x,
            pt.y,
            pt.force,
            static_cast<int64_t>(pt.timeStamp),
            0);
    }
}

void DispatchMouseEventCB(OH_NativeXComponent* component, void* window) {
    OH_NativeXComponent_MouseEvent mouseEvent{};
    if (OH_NativeXComponent_GetMouseEvent(component, window, &mouseEvent) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS) {
        return;
    }
    int32_t btn = static_cast<int32_t>(mouseEvent.button);
    int32_t changedBtn = 0;
    if (mouseEvent.action == OH_NATIVEXCOMPONENT_MOUSE_PRESS) {
        g_mouseButtons |= btn;
        changedBtn = btn;
    } else if (mouseEvent.action == OH_NATIVEXCOMPONENT_MOUSE_RELEASE) {
        g_mouseButtons &= ~btn;
        changedBtn = btn;
    } else if (mouseEvent.action == OH_NATIVEXCOMPONENT_MOUSE_CANCEL) {
        g_mouseButtons = 0;
    }
    awaui_ohos_mouse(
        static_cast<int32_t>(mouseEvent.action),
        changedBtn,
        g_mouseButtons,
        mouseEvent.x,
        mouseEvent.y,
        0,
        static_cast<int64_t>(mouseEvent.timestamp));
}

void DispatchKeyEventCB(OH_NativeXComponent* component, void*) {
    OH_NativeXComponent_KeyEvent* keyEvent = nullptr;
    if (OH_NativeXComponent_GetKeyEvent(component, &keyEvent) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS || !keyEvent) {
        return;
    }
    OH_NativeXComponent_KeyAction action = OH_NATIVEXCOMPONENT_KEY_ACTION_UNKNOWN;
    OH_NativeXComponent_KeyCode code = KEY_UNKNOWN;
    int64_t timestamp = 0;
    OH_NativeXComponent_GetKeyEventAction(keyEvent, &action);
    OH_NativeXComponent_GetKeyEventCode(keyEvent, &code);
    OH_NativeXComponent_GetKeyEventTimestamp(keyEvent, &timestamp);
    awaui_ohos_key(static_cast<int32_t>(action), static_cast<int32_t>(code), 0, 0, timestamp);
}

napi_value SetDensity(napi_env env, napi_callback_info info) {
    EnsureWakeupInitialized(env);
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    double density = 3.0;
    if (argc >= 1 && napi_get_value_double(env, args[0], &density) == napi_ok && density > 0.0) {
        g_density = density;
    }
    return nullptr;
}

napi_value NotifyDeviceType(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t deviceType = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &deviceType) == napi_ok) {
        g_deviceType = deviceType;
        g_hasDeviceType = true;
        if (g_initialized) {
            awaui_ohos_device_type(deviceType);
        }
    }
    return nullptr;
}

napi_value NotifyConfigChanged(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    bool prefersDark = false;
    double fontScale = 1.0;
    if (argc >= 1) napi_get_value_bool(env, args[0], &prefersDark);
    if (argc >= 2) napi_get_value_double(env, args[1], &fontScale);
    g_prefersDark = prefersDark ? 1 : 0;
    g_fontScale = fontScale > 0.0 ? fontScale : 1.0;
    g_hasConfig = true;
    if (g_initialized) {
        awaui_ohos_config_changed(g_prefersDark, g_fontScale, 0, 0);
    }
    return nullptr;
}

napi_value NotifySafeArea(napi_env env, napi_callback_info info) {
    size_t argc = 5;
    napi_value args[5];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 4) {
        napi_get_value_double(env, args[0], &g_safeLeft);
        napi_get_value_double(env, args[1], &g_safeTop);
        napi_get_value_double(env, args[2], &g_safeRight);
        napi_get_value_double(env, args[3], &g_safeBottom);
        if (argc >= 5) napi_get_value_double(env, args[4], &g_safeKeyboard);
        g_hasSafeArea = true;
        if (g_initialized) {
            awaui_ohos_safe_area(g_safeLeft, g_safeTop, g_safeRight, g_safeBottom, g_safeKeyboard);
        }
    }
    return nullptr;
}

napi_value NotifyLifecycle(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t state = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &state) == napi_ok && g_initialized) {
        awaui_ohos_lifecycle(state);
    }
    return nullptr;
}

napi_value NotifyMemoryLevel(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t level = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &level) == napi_ok && g_initialized) {
        awaui_ohos_memory_pressure(level);
    }
    return nullptr;
}

napi_value HandleBackPress(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, g_initialized && awaui_ohos_back_pressed() != 0, &result);
    return result;
}

napi_value DrainDispatcher(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_create_int32(env, g_initialized ? awaui_ohos_drain_dispatcher() : 0, &result);
    return result;
}

OH_NativeXComponent_Callback g_xcomponentCallback = {
    .OnSurfaceCreated = OnSurfaceCreatedCB,
    .OnSurfaceChanged = OnSurfaceChangedCB,
    .OnSurfaceDestroyed = OnSurfaceDestroyedCB,
    .DispatchTouchEvent = DispatchTouchEventCB,
};

OH_NativeXComponent_MouseEvent_Callback g_mouseCallback = {
    .DispatchMouseEvent = DispatchMouseEventCB,
    .DispatchHoverEvent = nullptr,
};

napi_value Init(napi_env env, napi_value exports) {
    EnsureWakeupInitialized(env);

    napi_value exportInstance = nullptr;
    if (napi_get_named_property(env, exports, OH_NATIVE_XCOMPONENT_OBJ, &exportInstance) == napi_ok) {
        OH_NativeXComponent* nativeXComponent = nullptr;
        if (napi_unwrap(env, exportInstance, reinterpret_cast<void**>(&nativeXComponent)) == napi_ok && nativeXComponent) {
            OH_NativeXComponent_RegisterCallback(nativeXComponent, &g_xcomponentCallback);
            OH_NativeXComponent_RegisterMouseEventCallback(nativeXComponent, &g_mouseCallback);
            OH_NativeXComponent_RegisterKeyEventCallback(nativeXComponent, DispatchKeyEventCB);
        }
    }

    napi_property_descriptor desc[] = {
        { "setDensity", nullptr, SetDensity, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDeviceType", nullptr, NotifyDeviceType, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyConfigChanged", nullptr, NotifyConfigChanged, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifySafeArea", nullptr, NotifySafeArea, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyLifecycle", nullptr, NotifyLifecycle, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyMemoryLevel", nullptr, NotifyMemoryLevel, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "handleBackPress", nullptr, HandleBackPress, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "drainDispatcher", nullptr, DrainDispatcher, nullptr, nullptr, nullptr, napi_default, nullptr },
    };
    napi_define_properties(env, exports, sizeof(desc) / sizeof(desc[0]), desc);
    return exports;
}

napi_module g_module = {
    .nm_version = 1,
    .nm_flags = 0,
    .nm_filename = nullptr,
    .nm_register_func = Init,
    .nm_modname = "awaui_ohos",
    .nm_priv = nullptr,
    .reserved = { 0 },
};

} // namespace

extern "C" __attribute__((constructor)) void RegisterAwAUIOhosModule(void) {
    napi_module_register(&g_module);
}
