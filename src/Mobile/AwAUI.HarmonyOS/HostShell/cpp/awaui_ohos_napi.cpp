#include <cstdint>
#include <cstring>
#include <ace/xcomponent/native_interface_xcomponent.h>
#include <napi/native_api.h>
#include <hilog/log.h>

// 由 AwAUI.HarmonyOS NativeAOT (libAwAUIApp.so) 导出的 C ABI 函数
extern "C" {
void awaui_ohos_app_init(int32_t width, int32_t height, double density);
void awaui_ohos_surface_created(void* ohNativeWindow, int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_changed(int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_destroyed();
void awaui_ohos_vsync(int64_t timestampNs);
int32_t awaui_ohos_drain_dispatcher();
void awaui_ohos_touch(int32_t type, int32_t tool, int64_t pointerId, float x, float y, float pressure, int64_t tsNs, uint8_t isPredicted);
void awaui_ohos_mouse(int32_t action, int32_t changedButton, int32_t pressedButtons, float x, float y, int32_t modifiers, int64_t tsNs);
uint8_t awaui_ohos_key(int32_t action, int32_t keyCode, int32_t modifiers, uint8_t isRepeat, int64_t tsNs);
void awaui_ohos_safe_area(double leftPx, double topPx, double rightPx, double bottomPx, double keyboardHeightPx);
void awaui_ohos_lifecycle(int32_t state);
void awaui_ohos_memory_pressure(int32_t level);
uint8_t awaui_ohos_back_pressed();
uint8_t awaui_ohos_ime_commit(const char* utf8, int32_t byteLength, int32_t newCursorPosition);
uint8_t awaui_ohos_ime_delete_backward();
}

namespace {

double g_density = 3.0;
bool g_initialized = false;
int32_t g_mouseButtons = 0;

void OnSurfaceCreatedCB(OH_NativeXComponent* component, void* window) {
    uint64_t width = 0;
    uint64_t height = 0;
    OH_NativeXComponent_GetXComponentSize(component, window, &width, &height);
    if (!g_initialized) {
        g_initialized = true;
        awaui_ohos_app_init(static_cast<int32_t>(width), static_cast<int32_t>(height), g_density);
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
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 1) {
        napi_get_value_double(env, args[0], &g_density);
    }
    return nullptr;
}

napi_value NotifySafeArea(napi_env env, napi_callback_info info) {
    size_t argc = 5;
    napi_value args[5];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    double left = 0, top = 0, right = 0, bottom = 0, keyboard = 0;
    if (argc >= 4) {
        napi_get_value_double(env, args[0], &left);
        napi_get_value_double(env, args[1], &top);
        napi_get_value_double(env, args[2], &right);
        napi_get_value_double(env, args[3], &bottom);
        if (argc >= 5) napi_get_value_double(env, args[4], &keyboard);
        awaui_ohos_safe_area(left, top, right, bottom, keyboard);
    }
    return nullptr;
}

napi_value NotifyLifecycle(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t state = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &state) == napi_ok) {
        awaui_ohos_lifecycle(state);
    }
    return nullptr;
}

napi_value NotifyMemoryLevel(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t level = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &level) == napi_ok) {
        awaui_ohos_memory_pressure(level);
    }
    return nullptr;
}

napi_value HandleBackPress(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, awaui_ohos_back_pressed() != 0, &result);
    return result;
}

napi_value DrainDispatcher(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_create_int32(env, awaui_ohos_drain_dispatcher(), &result);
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
