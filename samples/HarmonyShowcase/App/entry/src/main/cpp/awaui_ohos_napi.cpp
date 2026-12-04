#include <cstdint>
#include <cstring>
#include <string>
#include <ace/xcomponent/native_interface_xcomponent.h>
#include <arkui/ui_input_event.h>
#include <napi/native_api.h>
#include <hilog/log.h>
#include <uv.h>

extern "C" {
struct OhosHostCallbacks {
    void (*Wakeup)();
    void (*ShowSoftKeyboard)(int32_t keyboardType, int32_t enterKeyType);
    void (*HideSoftKeyboard)();
    void (*PerformHaptics)(int32_t kind);
    void (*ApplySystemBars)(int32_t statusLight, int32_t navLight, int32_t visible);
    void (*SetFullScreen)(int32_t fullScreen);
    void (*SetClipboardText)(const char* utf8, int32_t len);
    void (*RequestClipboardText)();
    void (*LaunchUri)(const char* utf8, int32_t len);
};

int32_t awaui_ohos_showcase_init(int32_t width, int32_t height, double density, OhosHostCallbacks* callbacks);
void awaui_ohos_surface_created(void* ohNativeWindow, int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_changed(int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_destroyed();
int32_t awaui_ohos_drain_dispatcher();
void awaui_ohos_touch(int32_t type, int32_t tool, int64_t pointerId, float x, float y, float pressure, int64_t tsNs, uint8_t isPredicted);
void awaui_ohos_mouse(int32_t action, int32_t changedButton, int32_t pressedButtons, float x, float y, int32_t modifiers, int64_t tsNs);
void awaui_ohos_wheel(float x, float y, float deltaX, float deltaY, uint8_t precise, int32_t phase, int32_t momentumPhase, int32_t pressedButtons, int32_t modifiers, int64_t tsNs);
uint8_t awaui_ohos_key(int32_t action, int32_t keyCode, int32_t modifiers, uint8_t isRepeat, int64_t tsNs);
void awaui_ohos_safe_area(double leftPx, double topPx, double rightPx, double bottomPx, double keyboardHeightPx);
void awaui_ohos_lifecycle(int32_t state);
void awaui_ohos_memory_pressure(int32_t level);
uint8_t awaui_ohos_back_pressed();
uint8_t awaui_ohos_ime_commit(const char* utf8, int32_t byteLength, int32_t newCursorPosition);
uint8_t awaui_ohos_ime_delete_backward();
void awaui_ohos_clipboard_result(const char* utf8, int32_t byteLength);
void awaui_ohos_select_tab(int32_t tabIndex);
}

namespace {

double g_density = 3.5;
bool g_initialized = false;
int32_t g_mouseButtons = 0;
double g_safeLeft = 0, g_safeTop = 0, g_safeRight = 0, g_safeBottom = 0, g_safeKeyboard = 0;
bool g_hasSafeArea = false;
uv_async_t g_wakeupAsync{};
bool g_wakeupReady = false;
napi_env g_mainEnv = nullptr;
napi_ref g_handlersRef = nullptr;

void OnMainLoopWakeup(uv_async_t*) {
    awaui_ohos_drain_dispatcher();
}

void RequestMainLoopWakeup() {
    if (g_wakeupReady) {
        uv_async_send(&g_wakeupAsync);
    }
}

void EnsureWakeupInitialized(napi_env env) {
    g_mainEnv = env;
    if (g_wakeupReady) return;
    uv_loop_s* loop = nullptr;
    if (napi_get_uv_event_loop(env, &loop) == napi_ok && loop != nullptr) {
        if (uv_async_init(loop, &g_wakeupAsync, OnMainLoopWakeup) == 0) {
            g_wakeupReady = true;
        }
    }
}

void CallJsHandler(const char* name, size_t argc, napi_value* argv) {
    if (!g_mainEnv || !g_handlersRef) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value handlers = nullptr;
    if (napi_get_reference_value(g_mainEnv, g_handlersRef, &handlers) == napi_ok && handlers) {
        napi_value fn = nullptr;
        if (napi_get_named_property(g_mainEnv, handlers, name, &fn) == napi_ok && fn) {
            napi_valuetype type = napi_undefined;
            if (napi_typeof(g_mainEnv, fn, &type) == napi_ok && type == napi_function) {
                napi_value ignored = nullptr;
                napi_call_function(g_mainEnv, handlers, fn, argc, argv, &ignored);
            }
        }
    }
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostShowSoftKeyboard(int32_t keyboardType, int32_t enterKeyType) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_int32(g_mainEnv, keyboardType, &args[0]);
    napi_create_int32(g_mainEnv, enterKeyType, &args[1]);
    CallJsHandler("showKeyboard", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostHideSoftKeyboard() {
    CallJsHandler("hideKeyboard", 0, nullptr);
}

void HostPerformHaptics(int32_t kind) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, kind, &args[0]);
    CallJsHandler("performHaptics", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostApplySystemBars(int32_t statusLight, int32_t navLight, int32_t visible) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[3];
    napi_create_int32(g_mainEnv, statusLight, &args[0]);
    napi_create_int32(g_mainEnv, navLight, &args[1]);
    napi_create_int32(g_mainEnv, visible, &args[2]);
    CallJsHandler("applySystemBars", 3, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetFullScreen(int32_t fullScreen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, fullScreen, &args[0]);
    CallJsHandler("setFullScreen", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetClipboardText(const char* utf8, int32_t len) {
    if (!g_mainEnv || !utf8 || len < 0) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_string_utf8(g_mainEnv, utf8, static_cast<size_t>(len), &args[0]);
    CallJsHandler("setClipboard", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostRequestClipboardText() {
    CallJsHandler("getClipboard", 0, nullptr);
}

void HostLaunchUri(const char* utf8, int32_t len) {
    if (!g_mainEnv || !utf8 || len <= 0) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_string_utf8(g_mainEnv, utf8, static_cast<size_t>(len), &args[0]);
    CallJsHandler("launchUri", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

OhosHostCallbacks g_callbacks = {
    .Wakeup = RequestMainLoopWakeup,
    .ShowSoftKeyboard = HostShowSoftKeyboard,
    .HideSoftKeyboard = HostHideSoftKeyboard,
    .PerformHaptics = HostPerformHaptics,
    .ApplySystemBars = HostApplySystemBars,
    .SetFullScreen = HostSetFullScreen,
    .SetClipboardText = HostSetClipboardText,
    .RequestClipboardText = HostRequestClipboardText,
    .LaunchUri = HostLaunchUri,
};

void OnSurfaceCreatedCB(OH_NativeXComponent* component, void* window) {
    uint64_t width = 0;
    uint64_t height = 0;
    OH_NativeXComponent_GetXComponentSize(component, window, &width, &height);
    if (!g_initialized) {
        g_initialized = true;
        awaui_ohos_showcase_init(static_cast<int32_t>(width), static_cast<int32_t>(height), g_density, &g_callbacks);
    }
    awaui_ohos_surface_created(window, static_cast<int32_t>(width), static_cast<int32_t>(height), g_density);
    if (g_hasSafeArea) {
        awaui_ohos_safe_area(g_safeLeft, g_safeTop, g_safeRight, g_safeBottom, g_safeKeyboard);
    }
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
        // HarmonyOS PC/2-in-1 synthesizes TouchEvent for mouse clicks alongside MouseEvent;
        // skip mouse-sourced touch events to prevent double-click / double-toggle.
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

void DispatchAxisEventCB(OH_NativeXComponent*, ArkUI_UIInputEvent* event, ArkUI_UIInputEvent_Type type) {
    if (!event || type != ARKUI_UIINPUTEVENT_TYPE_AXIS) return;
    float x = OH_ArkUI_PointerEvent_GetX(event);
    float y = OH_ArkUI_PointerEvent_GetY(event);
    // OpenHarmony vertical axis positive = scroll down; AwAUI CreateWheel positive = scroll up
    double vy = OH_ArkUI_AxisEvent_GetVerticalAxisValue(event);
    double vx = OH_ArkUI_AxisEvent_GetHorizontalAxisValue(event);
    int64_t ts = OH_ArkUI_UIInputEvent_GetEventTime(event);
    float dx = static_cast<float>(-vx * 3.0);
    float dy = static_cast<float>(-vy * 3.0);
    if (dx == 0.0f && dy == 0.0f) return;
    awaui_ohos_wheel(x, y, dx, dy, 1, 0, 0, 0, 0, ts);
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

std::string ReadUtf8(napi_env env, napi_value val) {
    size_t len = 0;
    napi_get_value_string_utf8(env, val, nullptr, 0, &len);
    std::string out(len, '\0');
    size_t written = 0;
    napi_get_value_string_utf8(env, val, out.data(), len + 1, &written);
    out.resize(written);
    return out;
}

napi_value SetDensity(napi_env env, napi_callback_info info) {
    EnsureWakeupInitialized(env);
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 1) napi_get_value_double(env, args[0], &g_density);
    return nullptr;
}

napi_value RegisterHostHandlers(napi_env env, napi_callback_info info) {
    EnsureWakeupInitialized(env);
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 1) {
        if (g_handlersRef) {
            napi_delete_reference(env, g_handlersRef);
            g_handlersRef = nullptr;
        }
        napi_create_reference(env, args[0], 1, &g_handlersRef);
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
        g_safeLeft = left; g_safeTop = top; g_safeRight = right; g_safeBottom = bottom; g_safeKeyboard = keyboard;
        g_hasSafeArea = true;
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

napi_value ImeCommit(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    uint8_t ok = 0;
    if (argc >= 1) {
        std::string text = ReadUtf8(env, args[0]);
        ok = awaui_ohos_ime_commit(text.c_str(), static_cast<int32_t>(text.size()), 1);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, ok != 0, &result);
    return result;
}

napi_value ImeDeleteBackward(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, awaui_ohos_ime_delete_backward() != 0, &result);
    return result;
}

napi_value OnClipboardResult(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 1) {
        std::string text = ReadUtf8(env, args[0]);
        awaui_ohos_clipboard_result(text.c_str(), static_cast<int32_t>(text.size()));
    } else {
        awaui_ohos_clipboard_result("", 0);
    }
    return nullptr;
}

napi_value SelectTab(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t tab = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &tab) == napi_ok) {
        awaui_ohos_select_tab(tab);
    }
    return nullptr;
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
            OH_NativeXComponent_RegisterUIInputEventCallback(nativeXComponent, DispatchAxisEventCB, ARKUI_UIINPUTEVENT_TYPE_AXIS);
        }
    }

    napi_property_descriptor desc[] = {
        { "setDensity", nullptr, SetDensity, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "registerHostHandlers", nullptr, RegisterHostHandlers, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifySafeArea", nullptr, NotifySafeArea, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyLifecycle", nullptr, NotifyLifecycle, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyMemoryLevel", nullptr, NotifyMemoryLevel, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "handleBackPress", nullptr, HandleBackPress, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeCommit", nullptr, ImeCommit, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeDeleteBackward", nullptr, ImeDeleteBackward, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onClipboardResult", nullptr, OnClipboardResult, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "selectTab", nullptr, SelectTab, nullptr, nullptr, nullptr, napi_default, nullptr },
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
