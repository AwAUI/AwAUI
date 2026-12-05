#include <cstdint>
#include <cstdlib>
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
    void (*SetWindowDecorVisible)(int32_t visible);
    void (*BeginWindowDragMove)(int32_t windowId);
    void (*MinimizeWindow)();
    void (*MaximizeWindow)();
    void (*RecoverWindow)();
    void (*CloseWindow)();
    void (*SetWindowBackdrop)(int32_t windowId, int32_t mode);
    void (*SetCursor)(int32_t cursorShape);
    void (*CreateSubWindow)(int32_t windowId, double widthDip, double heightDip, int32_t backdropMode, double cornerRadiusDip, double shadowRadiusPx);
    void (*DestroySubWindow)(int32_t windowId);
    void (*SetWindowCornerRadius)(int32_t windowId, double radiusDip);
    void (*SetWindowShadowRadius)(int32_t windowId, double radiusPx);
    void (*OpenFiles)(int32_t requestId);
    void (*ShareText)(int32_t requestId, const char* titleUtf8, int32_t titleLen, const char* textUtf8, int32_t textLen);
    void (*CreateWebView)(const char* tagUtf8, int32_t tagLen, const char* urlUtf8, int32_t urlLen);
    void (*DestroyWebView)(const char* tagUtf8, int32_t tagLen);
    void (*WebViewLoadUrl)(const char* tagUtf8, int32_t tagLen, const char* urlUtf8, int32_t urlLen);
    void (*WebViewLoadHtml)(const char* tagUtf8, int32_t tagLen, const char* htmlUtf8, int32_t htmlLen);
    void (*WebViewGoBack)(const char* tagUtf8, int32_t tagLen);
    void (*WebViewGoForward)(const char* tagUtf8, int32_t tagLen);
    void (*CreateVideoSurface)(const char* tagUtf8, int32_t tagLen, int32_t stretch);
    void (*UpdateVideoStretch)(const char* tagUtf8, int32_t tagLen, int32_t stretch);
    void (*DestroyVideoSurface)(const char* tagUtf8, int32_t tagLen);
    void (*SetWindowMenuBar)(int32_t windowId, const char* menuJsonUtf8, int32_t menuJsonLen);
    void (*ShowTrayIcon)(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, const char* menuJsonUtf8, int32_t menuJsonLen);
    void (*UpdateTrayIcon)(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, int32_t visible, const char* menuJsonUtf8, int32_t menuJsonLen);
    void (*HideTrayIcon)(int32_t trayId);
    void (*SetPcOverlayVisible)(int32_t visible);
};

int32_t awaui_ohos_showcase_init(int32_t width, int32_t height, double density, OhosHostCallbacks* callbacks);
void awaui_ohos_win_surface_created(int32_t windowId, void* ohNativeWindow, int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_win_surface_changed(int32_t windowId, int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_win_surface_destroyed(int32_t windowId);
void awaui_ohos_win_touch(int32_t windowId, int32_t type, int32_t tool, int64_t pointerId, float x, float y, float pressure, int64_t tsNs, uint8_t isPredicted);
void awaui_ohos_win_mouse(int32_t windowId, int32_t action, int32_t changedButton, int32_t pressedButtons, float x, float y, int32_t modifiers, int64_t tsNs);
void awaui_ohos_win_mouse_hover(int32_t windowId, uint8_t isHover, float x, float y, int64_t tsNs);
void awaui_ohos_win_wheel(int32_t windowId, float x, float y, float deltaX, float deltaY, uint8_t precise, int32_t phase, int32_t momentumPhase, int32_t pressedButtons, int32_t modifiers, int64_t tsNs);
uint8_t awaui_ohos_win_key_ex(int32_t windowId, int32_t action, int32_t keyCode, int32_t modifiers, uint8_t capsLock, uint8_t isRepeat, int64_t tsNs);
void awaui_ohos_win_closed(int32_t windowId);
int32_t awaui_ohos_drain_dispatcher();
void awaui_ohos_safe_area(double leftPx, double topPx, double rightPx, double bottomPx, double keyboardHeightPx);
void awaui_ohos_lifecycle(int32_t state);
void awaui_ohos_memory_pressure(int32_t level);
uint8_t awaui_ohos_back_pressed();
uint8_t awaui_ohos_ime_commit(const char* utf8, int32_t byteLength, int32_t newCursorPosition);
uint8_t awaui_ohos_ime_delete_backward();
void awaui_ohos_device_type(int32_t deviceType);
void awaui_ohos_config_changed(uint8_t prefersDark, double fontScale, uint8_t prefersReducedMotion, uint8_t highContrast);
void awaui_ohos_clipboard_result(const char* utf8, int32_t byteLength);
void awaui_ohos_select_tab(int32_t tabIndex);
void awaui_ohos_showcase_file_picker_result(int32_t requestId, const char* utf8Paths, int32_t byteLength);
void awaui_ohos_showcase_share_result(int32_t requestId, uint8_t succeeded);
void awaui_ohos_webview_attached(const char* tagUtf8, int32_t tagLen);
void awaui_ohos_webview_title(const char* tagUtf8, int32_t tagLen, const char* titleUtf8, int32_t titleLen);
void awaui_ohos_webview_nav_done(const char* tagUtf8, int32_t tagLen, const char* urlUtf8, int32_t urlLen, uint8_t isSuccess, uint8_t canGoBack, uint8_t canGoForward);
void awaui_ohos_webview_message(const char* tagUtf8, int32_t tagLen, const char* msgUtf8, int32_t msgLen);
void awaui_ohos_webview_closed_from_host();
void awaui_ohos_media_surface_ready(const char* tagUtf8, int32_t tagLen, void* nativeWindow);
void awaui_ohos_media_closed_from_host();
uint8_t awaui_ohos_menu_item_clicked(int32_t windowId, int32_t itemId);
uint8_t awaui_ohos_tray_clicked(int32_t trayId);
uint8_t awaui_ohos_tray_menu_item_clicked(int32_t trayId, int32_t itemId);
}

namespace {

double g_density = 3.5;
int32_t g_deviceType = 0;
bool g_initialized = false;
int32_t g_mouseButtons = 0;
double g_safeLeft = 0, g_safeTop = 0, g_safeRight = 0, g_safeBottom = 0, g_safeKeyboard = 0;
bool g_hasSafeArea = false;
uv_async_t g_wakeupAsync{};
bool g_wakeupReady = false;
napi_env g_mainEnv = nullptr;
napi_ref g_handlersRef = nullptr;

bool TryGetMediaSlotTag(OH_NativeXComponent* component, std::string& outTag) {
    if (!component) return false;
    char idBuf[OH_XCOMPONENT_ID_LEN_MAX + 1] = {};
    uint64_t idSize = OH_XCOMPONENT_ID_LEN_MAX;
    if (OH_NativeXComponent_GetXComponentId(component, idBuf, &idSize) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS) {
        return false;
    }
    const char* mediaPrefix = "awaui_media_";
    const size_t mediaPrefixLen = 12;
    if (std::strncmp(idBuf, mediaPrefix, mediaPrefixLen) == 0) {
        outTag.assign(idBuf, std::strlen(idBuf));
        return true;
    }
    return false;
}

int32_t ResolveWindowId(OH_NativeXComponent* component) {
    if (!component) return 0;
    char idBuf[OH_XCOMPONENT_ID_LEN_MAX + 1] = {};
    uint64_t idSize = OH_XCOMPONENT_ID_LEN_MAX;
    if (OH_NativeXComponent_GetXComponentId(component, idBuf, &idSize) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS) {
        return 0;
    }
    const char* prefix = "awaui_win_";
    const size_t prefixLen = 10;
    if (std::strncmp(idBuf, prefix, prefixLen) == 0) {
        int32_t id = static_cast<int32_t>(std::atoi(idBuf + prefixLen));
        return id > 0 ? id : 0;
    }
    return 0;
}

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

void HostHideSoftKeyboard() { CallJsHandler("hideKeyboard", 0, nullptr); }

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

void HostRequestClipboardText() { CallJsHandler("getClipboard", 0, nullptr); }

void HostLaunchUri(const char* utf8, int32_t len) {
    if (!g_mainEnv || !utf8 || len <= 0) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_string_utf8(g_mainEnv, utf8, static_cast<size_t>(len), &args[0]);
    CallJsHandler("launchUri", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetWindowDecorVisible(int32_t visible) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, visible, &args[0]);
    CallJsHandler("setWindowDecorVisible", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostBeginWindowDragMove(int32_t windowId) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    CallJsHandler("beginWindowDragMoveFor", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostMinimizeWindow() { CallJsHandler("minimizeWindow", 0, nullptr); }
void HostMaximizeWindow() { CallJsHandler("maximizeWindow", 0, nullptr); }
void HostRecoverWindow() { CallJsHandler("recoverWindow", 0, nullptr); }
void HostCloseWindow() { CallJsHandler("closeWindow", 0, nullptr); }

void HostSetWindowBackdrop(int32_t windowId, int32_t mode) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    napi_create_int32(g_mainEnv, mode, &args[1]);
    CallJsHandler("setWindowBackdrop", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetCursor(int32_t cursorShape) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, cursorShape, &args[0]);
    CallJsHandler("setCursor", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostCreateSubWindow(int32_t windowId, double widthDip, double heightDip, int32_t backdropMode, double cornerRadiusDip, double shadowRadiusPx) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[6];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    napi_create_double(g_mainEnv, widthDip, &args[1]);
    napi_create_double(g_mainEnv, heightDip, &args[2]);
    napi_create_int32(g_mainEnv, backdropMode, &args[3]);
    napi_create_double(g_mainEnv, cornerRadiusDip, &args[4]);
    napi_create_double(g_mainEnv, shadowRadiusPx, &args[5]);
    CallJsHandler("createSubWindow", 6, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostDestroySubWindow(int32_t windowId) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    CallJsHandler("destroySubWindow", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetWindowCornerRadius(int32_t windowId, double radiusDip) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    napi_create_double(g_mainEnv, radiusDip, &args[1]);
    CallJsHandler("setWindowCornerRadius", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetWindowShadowRadius(int32_t windowId, double radiusPx) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    napi_create_double(g_mainEnv, radiusPx, &args[1]);
    CallJsHandler("setWindowShadowRadius", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostOpenFiles(int32_t requestId) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, requestId, &args[0]);
    CallJsHandler("openFiles", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostShareText(int32_t requestId, const char* titleUtf8, int32_t titleLen, const char* textUtf8, int32_t textLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[3];
    napi_create_int32(g_mainEnv, requestId, &args[0]);
    napi_create_string_utf8(g_mainEnv, titleUtf8 ? titleUtf8 : "", titleLen > 0 ? static_cast<size_t>(titleLen) : 0, &args[1]);
    napi_create_string_utf8(g_mainEnv, textUtf8 ? textUtf8 : "", textLen > 0 ? static_cast<size_t>(textLen) : 0, &args[2]);
    CallJsHandler("shareText", 3, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

napi_value CreateOptUtf8(napi_env env, const char* utf8, int32_t len) {
    napi_value v = nullptr;
    if (utf8 && len > 0) napi_create_string_utf8(env, utf8, static_cast<size_t>(len), &v);
    else napi_create_string_utf8(env, "", 0, &v);
    return v;
}

void HostCreateWebView(const char* tagUtf8, int32_t tagLen, const char* urlUtf8, int32_t urlLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2] = { CreateOptUtf8(g_mainEnv, tagUtf8, tagLen), CreateOptUtf8(g_mainEnv, urlUtf8, urlLen) };
    CallJsHandler("createWebView", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostDestroyWebView(const char* tagUtf8, int32_t tagLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1] = { CreateOptUtf8(g_mainEnv, tagUtf8, tagLen) };
    CallJsHandler("destroyWebView", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostWebViewLoadUrl(const char* tagUtf8, int32_t tagLen, const char* urlUtf8, int32_t urlLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2] = { CreateOptUtf8(g_mainEnv, tagUtf8, tagLen), CreateOptUtf8(g_mainEnv, urlUtf8, urlLen) };
    CallJsHandler("webViewLoadUrl", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostWebViewLoadHtml(const char* tagUtf8, int32_t tagLen, const char* htmlUtf8, int32_t htmlLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2] = { CreateOptUtf8(g_mainEnv, tagUtf8, tagLen), CreateOptUtf8(g_mainEnv, htmlUtf8, htmlLen) };
    CallJsHandler("webViewLoadHtml", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostWebViewGoBack(const char* tagUtf8, int32_t tagLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1] = { CreateOptUtf8(g_mainEnv, tagUtf8, tagLen) };
    CallJsHandler("webViewGoBack", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostWebViewGoForward(const char* tagUtf8, int32_t tagLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1] = { CreateOptUtf8(g_mainEnv, tagUtf8, tagLen) };
    CallJsHandler("webViewGoForward", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostCreateVideoSurface(const char* tagUtf8, int32_t tagLen, int32_t stretch) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    args[0] = CreateOptUtf8(g_mainEnv, tagUtf8, tagLen);
    napi_create_int32(g_mainEnv, stretch, &args[1]);
    CallJsHandler("createVideoSurface", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostUpdateVideoStretch(const char* tagUtf8, int32_t tagLen, int32_t stretch) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    args[0] = CreateOptUtf8(g_mainEnv, tagUtf8, tagLen);
    napi_create_int32(g_mainEnv, stretch, &args[1]);
    CallJsHandler("updateVideoStretch", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostDestroyVideoSurface(const char* tagUtf8, int32_t tagLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1] = { CreateOptUtf8(g_mainEnv, tagUtf8, tagLen) };
    CallJsHandler("destroyVideoSurface", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetWindowMenuBar(int32_t windowId, const char* menuJsonUtf8, int32_t menuJsonLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    args[1] = CreateOptUtf8(g_mainEnv, menuJsonUtf8, menuJsonLen);
    CallJsHandler("setWindowMenuBar", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostShowTrayIcon(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, const char* menuJsonUtf8, int32_t menuJsonLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[3];
    napi_create_int32(g_mainEnv, trayId, &args[0]);
    args[1] = CreateOptUtf8(g_mainEnv, tooltipUtf8, tooltipLen);
    args[2] = CreateOptUtf8(g_mainEnv, menuJsonUtf8, menuJsonLen);
    CallJsHandler("showTrayIcon", 3, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostUpdateTrayIcon(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, int32_t visible, const char* menuJsonUtf8, int32_t menuJsonLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[4];
    napi_create_int32(g_mainEnv, trayId, &args[0]);
    args[1] = CreateOptUtf8(g_mainEnv, tooltipUtf8, tooltipLen);
    napi_get_boolean(g_mainEnv, visible != 0, &args[2]);
    args[3] = CreateOptUtf8(g_mainEnv, menuJsonUtf8, menuJsonLen);
    CallJsHandler("updateTrayIcon", 4, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostHideTrayIcon(int32_t trayId) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, trayId, &args[0]);
    CallJsHandler("hideTrayIcon", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetPcOverlayVisible(int32_t visible) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_get_boolean(g_mainEnv, visible != 0, &args[0]);
    CallJsHandler("setPcOverlayVisible", 1, args);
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
    .SetWindowDecorVisible = HostSetWindowDecorVisible,
    .BeginWindowDragMove = HostBeginWindowDragMove,
    .MinimizeWindow = HostMinimizeWindow,
    .MaximizeWindow = HostMaximizeWindow,
    .RecoverWindow = HostRecoverWindow,
    .CloseWindow = HostCloseWindow,
    .SetWindowBackdrop = HostSetWindowBackdrop,
    .SetCursor = HostSetCursor,
    .CreateSubWindow = HostCreateSubWindow,
    .DestroySubWindow = HostDestroySubWindow,
    .SetWindowCornerRadius = HostSetWindowCornerRadius,
    .SetWindowShadowRadius = HostSetWindowShadowRadius,
    .OpenFiles = HostOpenFiles,
    .ShareText = HostShareText,
    .CreateWebView = HostCreateWebView,
    .DestroyWebView = HostDestroyWebView,
    .WebViewLoadUrl = HostWebViewLoadUrl,
    .WebViewLoadHtml = HostWebViewLoadHtml,
    .WebViewGoBack = HostWebViewGoBack,
    .WebViewGoForward = HostWebViewGoForward,
    .CreateVideoSurface = HostCreateVideoSurface,
    .UpdateVideoStretch = HostUpdateVideoStretch,
    .DestroyVideoSurface = HostDestroyVideoSurface,
    .SetWindowMenuBar = HostSetWindowMenuBar,
    .ShowTrayIcon = HostShowTrayIcon,
    .UpdateTrayIcon = HostUpdateTrayIcon,
    .HideTrayIcon = HostHideTrayIcon,
    .SetPcOverlayVisible = HostSetPcOverlayVisible,
};

void OnSurfaceCreatedCB(OH_NativeXComponent* component, void* window) {
    std::string mediaTag;
    if (TryGetMediaSlotTag(component, mediaTag)) {
        awaui_ohos_media_surface_ready(mediaTag.c_str(), static_cast<int32_t>(mediaTag.size()), window);
        return;
    }
    int32_t windowId = ResolveWindowId(component);
    uint64_t width = 0;
    uint64_t height = 0;
    OH_NativeXComponent_GetXComponentSize(component, window, &width, &height);
    if (!g_initialized && windowId == 0) {
        g_initialized = true;
        awaui_ohos_showcase_init(static_cast<int32_t>(width), static_cast<int32_t>(height), g_density, &g_callbacks);
        awaui_ohos_device_type(g_deviceType);
    }
    awaui_ohos_win_surface_created(windowId, window, static_cast<int32_t>(width), static_cast<int32_t>(height), g_density);
    if (windowId == 0 && g_hasSafeArea) {
        awaui_ohos_safe_area(g_safeLeft, g_safeTop, g_safeRight, g_safeBottom, g_safeKeyboard);
    }
}

void OnSurfaceChangedCB(OH_NativeXComponent* component, void* window) {
    std::string mediaTag;
    if (TryGetMediaSlotTag(component, mediaTag)) return;
    int32_t windowId = ResolveWindowId(component);
    uint64_t width = 0;
    uint64_t height = 0;
    OH_NativeXComponent_GetXComponentSize(component, window, &width, &height);
    awaui_ohos_win_surface_changed(windowId, static_cast<int32_t>(width), static_cast<int32_t>(height), g_density);
}

void OnSurfaceDestroyedCB(OH_NativeXComponent* component, void*) {
    std::string mediaTag;
    if (TryGetMediaSlotTag(component, mediaTag)) return;
    int32_t windowId = ResolveWindowId(component);
    awaui_ohos_win_surface_destroyed(windowId);
}

void DispatchTouchEventCB(OH_NativeXComponent* component, void* window) {
    int32_t windowId = ResolveWindowId(component);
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
        awaui_ohos_win_touch(
            windowId,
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
    int32_t windowId = ResolveWindowId(component);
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
    uint64_t modKeys = 0;
    OH_NativeXComponent_ExtraMouseEventInfo* extraMouse = nullptr;
    if (OH_NativeXComponent_GetExtraMouseEventInfo(component, &extraMouse) == ARKUI_ERROR_CODE_NO_ERROR && extraMouse) {
        OH_NativeXComponent_GetMouseEventModifierKeyStates(extraMouse, &modKeys);
    }
    int32_t modifiers = 0;
    if (modKeys & ARKUI_MODIFIER_KEY_SHIFT) modifiers |= 1;
    if (modKeys & ARKUI_MODIFIER_KEY_CTRL) modifiers |= 2;
    if (modKeys & ARKUI_MODIFIER_KEY_ALT) modifiers |= 4;
    awaui_ohos_win_mouse(
        windowId,
        static_cast<int32_t>(mouseEvent.action),
        changedBtn,
        g_mouseButtons,
        mouseEvent.x,
        mouseEvent.y,
        modifiers,
        static_cast<int64_t>(mouseEvent.timestamp));
}

void DispatchHoverEventCB(OH_NativeXComponent* component, bool isHover) {
    int32_t windowId = ResolveWindowId(component);
    awaui_ohos_win_mouse_hover(windowId, isHover ? 1 : 0, 0.0f, 0.0f, 0);
}

void DispatchAxisEventCB(OH_NativeXComponent* component, ArkUI_UIInputEvent* event, ArkUI_UIInputEvent_Type type) {
    if (!event || type != ARKUI_UIINPUTEVENT_TYPE_AXIS) return;
    int32_t windowId = ResolveWindowId(component);
    float x = OH_ArkUI_PointerEvent_GetX(event);
    float y = OH_ArkUI_PointerEvent_GetY(event);
    double vy = OH_ArkUI_AxisEvent_GetVerticalAxisValue(event);
    double vx = OH_ArkUI_AxisEvent_GetHorizontalAxisValue(event);
    int64_t ts = OH_ArkUI_UIInputEvent_GetEventTime(event);
    float dx = static_cast<float>(-vx * 3.0);
    float dy = static_cast<float>(-vy * 3.0);
    if (dx == 0.0f && dy == 0.0f) return;
    awaui_ohos_win_wheel(windowId, x, y, dx, dy, 1, 0, 0, 0, 0, ts);
}

void DispatchKeyEventCB(OH_NativeXComponent* component, void*) {
    int32_t windowId = ResolveWindowId(component);
    OH_NativeXComponent_KeyEvent* keyEvent = nullptr;
    if (OH_NativeXComponent_GetKeyEvent(component, &keyEvent) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS || !keyEvent) {
        return;
    }
    OH_NativeXComponent_KeyAction action = OH_NATIVEXCOMPONENT_KEY_ACTION_UNKNOWN;
    OH_NativeXComponent_KeyCode code = KEY_UNKNOWN;
    int64_t timestamp = 0;
    uint64_t modKeys = 0;
    bool capsLock = false;
    OH_NativeXComponent_GetKeyEventAction(keyEvent, &action);
    OH_NativeXComponent_GetKeyEventCode(keyEvent, &code);
    OH_NativeXComponent_GetKeyEventTimestamp(keyEvent, &timestamp);
    OH_NativeXComponent_GetKeyEventModifierKeyStates(keyEvent, &modKeys);
    OH_NativeXComponent_GetKeyEventCapsLockState(keyEvent, &capsLock);
    int32_t modifiers = 0;
    if (modKeys & ARKUI_MODIFIER_KEY_SHIFT) modifiers |= 1;
    if (modKeys & ARKUI_MODIFIER_KEY_CTRL) modifiers |= 2;
    if (modKeys & ARKUI_MODIFIER_KEY_ALT) modifiers |= 4;
    awaui_ohos_win_key_ex(windowId, static_cast<int32_t>(action), static_cast<int32_t>(code), modifiers, capsLock ? 1 : 0, 0, timestamp);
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

napi_value SetDeviceType(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t deviceType = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &deviceType) == napi_ok) {
        g_deviceType = deviceType;
        if (g_initialized) awaui_ohos_device_type(deviceType);
    }
    return nullptr;
}

napi_value NotifyConfigChanged(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value args[4];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t prefersDark = 1, reducedMotion = 0, highContrast = 0;
    double fontScale = 1.0;
    if (argc >= 2) {
        napi_get_value_int32(env, args[0], &prefersDark);
        napi_get_value_double(env, args[1], &fontScale);
        if (argc >= 3) napi_get_value_int32(env, args[2], &reducedMotion);
        if (argc >= 4) napi_get_value_int32(env, args[3], &highContrast);
        awaui_ohos_config_changed(prefersDark != 0 ? 1 : 0, fontScale, reducedMotion != 0 ? 1 : 0, highContrast != 0 ? 1 : 0);
    }
    return nullptr;
}

napi_value NotifyWindowClosed(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t winId = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &winId) == napi_ok) {
        awaui_ohos_win_closed(winId);
    }
    return nullptr;
}

napi_value OnFilePickerResult(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t reqId = 0;
    if (argc >= 2 && napi_get_value_int32(env, args[0], &reqId) == napi_ok) {
        std::string paths = ReadUtf8(env, args[1]);
        awaui_ohos_showcase_file_picker_result(reqId, paths.c_str(), static_cast<int32_t>(paths.size()));
    }
    return nullptr;
}

napi_value OnShareResult(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t reqId = 0;
    bool ok = false;
    if (argc >= 2 && napi_get_value_int32(env, args[0], &reqId) == napi_ok) {
        napi_get_value_bool(env, args[1], &ok);
        awaui_ohos_showcase_share_result(reqId, ok ? 1 : 0);
    }
    return nullptr;
}

napi_value OnWebViewAttached(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 1) {
        std::string tag = ReadUtf8(env, args[0]);
        awaui_ohos_webview_attached(tag.c_str(), static_cast<int32_t>(tag.size()));
    }
    return nullptr;
}

napi_value OnWebViewTitle(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 2) {
        std::string tag = ReadUtf8(env, args[0]);
        std::string title = ReadUtf8(env, args[1]);
        awaui_ohos_webview_title(tag.c_str(), static_cast<int32_t>(tag.size()), title.c_str(), static_cast<int32_t>(title.size()));
    }
    return nullptr;
}

napi_value OnWebViewNavDone(napi_env env, napi_callback_info info) {
    size_t argc = 5;
    napi_value args[5];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 2) {
        std::string tag = ReadUtf8(env, args[0]);
        std::string url = ReadUtf8(env, args[1]);
        bool ok = true, canBack = false, canForward = false;
        if (argc >= 3) napi_get_value_bool(env, args[2], &ok);
        if (argc >= 4) napi_get_value_bool(env, args[3], &canBack);
        if (argc >= 5) napi_get_value_bool(env, args[4], &canForward);
        awaui_ohos_webview_nav_done(
            tag.c_str(), static_cast<int32_t>(tag.size()),
            url.c_str(), static_cast<int32_t>(url.size()),
            ok ? 1 : 0, canBack ? 1 : 0, canForward ? 1 : 0);
    }
    return nullptr;
}

napi_value OnWebViewMessage(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 2) {
        std::string tag = ReadUtf8(env, args[0]);
        std::string msg = ReadUtf8(env, args[1]);
        awaui_ohos_webview_message(tag.c_str(), static_cast<int32_t>(tag.size()), msg.c_str(), static_cast<int32_t>(msg.size()));
    }
    return nullptr;
}

napi_value OnWebViewClosedFromHost(napi_env, napi_callback_info) {
    awaui_ohos_webview_closed_from_host();
    return nullptr;
}

napi_value OnMediaClosedFromHost(napi_env, napi_callback_info) {
    awaui_ohos_media_closed_from_host();
    return nullptr;
}

napi_value OnMenuItemClicked(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t windowId = 0, itemId = 0;
    uint8_t handled = 0;
    if (argc >= 2 &&
        napi_get_value_int32(env, args[0], &windowId) == napi_ok &&
        napi_get_value_int32(env, args[1], &itemId) == napi_ok) {
        handled = awaui_ohos_menu_item_clicked(windowId, itemId);
    }
    napi_value res = nullptr;
    napi_get_boolean(env, handled != 0, &res);
    return res;
}

napi_value OnTrayClicked(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t trayId = 0;
    uint8_t handled = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &trayId) == napi_ok) {
        handled = awaui_ohos_tray_clicked(trayId);
    }
    napi_value res = nullptr;
    napi_get_boolean(env, handled != 0, &res);
    return res;
}

napi_value OnTrayMenuItemClicked(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t trayId = 0, itemId = 0;
    uint8_t handled = 0;
    if (argc >= 2 &&
        napi_get_value_int32(env, args[0], &trayId) == napi_ok &&
        napi_get_value_int32(env, args[1], &itemId) == napi_ok) {
        handled = awaui_ohos_tray_menu_item_clicked(trayId, itemId);
    }
    napi_value res = nullptr;
    napi_get_boolean(env, handled != 0, &res);
    return res;
}

OH_NativeXComponent_Callback g_xcomponentCallback = {
    .OnSurfaceCreated = OnSurfaceCreatedCB,
    .OnSurfaceChanged = OnSurfaceChangedCB,
    .OnSurfaceDestroyed = OnSurfaceDestroyedCB,
    .DispatchTouchEvent = DispatchTouchEventCB,
};

OH_NativeXComponent_MouseEvent_Callback g_mouseCallback = {
    .DispatchMouseEvent = DispatchMouseEventCB,
    .DispatchHoverEvent = DispatchHoverEventCB,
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
        { "setDeviceType", nullptr, SetDeviceType, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyConfigChanged", nullptr, NotifyConfigChanged, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyWindowClosed", nullptr, NotifyWindowClosed, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onFilePickerResult", nullptr, OnFilePickerResult, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onShareResult", nullptr, OnShareResult, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onWebViewAttached", nullptr, OnWebViewAttached, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onWebViewTitle", nullptr, OnWebViewTitle, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onWebViewNavDone", nullptr, OnWebViewNavDone, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onWebViewMessage", nullptr, OnWebViewMessage, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onWebViewClosedFromHost", nullptr, OnWebViewClosedFromHost, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onMediaClosedFromHost", nullptr, OnMediaClosedFromHost, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onMenuItemClicked", nullptr, OnMenuItemClicked, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onTrayClicked", nullptr, OnTrayClicked, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onTrayMenuItemClicked", nullptr, OnTrayMenuItemClicked, nullptr, nullptr, nullptr, napi_default, nullptr },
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
