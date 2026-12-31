#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <string>
#include <unordered_set>
#include <vector>
#include <ace/xcomponent/native_interface_xcomponent.h>
#include <napi/native_api.h>
#include <hilog/log.h>
#include <uv.h>

#if defined(__has_include) && __has_include(<arkui/ui_input_event.h>)
#include <arkui/ui_input_event.h>
#define AWAUI_OHOS_HAS_UI_INPUT_EVENT 1
#else
#define AWAUI_OHOS_HAS_UI_INPUT_EVENT 0
#endif

#if defined(__has_include) && __has_include(<arkui/native_interface_accessibility.h>)
#include <arkui/native_interface_accessibility.h>
#define AWAUI_OHOS_HAS_ACCESSIBILITY_PROVIDER 1
#else
#define AWAUI_OHOS_HAS_ACCESSIBILITY_PROVIDER 0
#endif

#if defined(__has_include) && __has_include(<inputmethod/inputmethod_controller_capi.h>)
#include <inputmethod/inputmethod_controller_capi.h>
#define AWAUI_OHOS_HAS_INPUTMETHOD_NDK 1
#else
#define AWAUI_OHOS_HAS_INPUTMETHOD_NDK 0
#endif

// 由 AwAUI.HarmonyOS NativeAOT (libAwAUIApp.so) 导出的 C ABI 契约
extern "C" {

struct OhosNativeViewSlotLayoutNative {
    int64_t handle;
    const char* tagUtf8;
    int32_t tagLen;
    float x;
    float y;
    float width;
    float height;
    float clipX;
    float clipY;
    float clipWidth;
    float clipHeight;
    float radiusTopLeft;
    float radiusTopRight;
    float radiusBottomRight;
    float radiusBottomLeft;
    int32_t zOrder;
    uint8_t isVisible;
    uint8_t _pad[7];
    double renderScale;
};

struct OhosNativeDisplayInfo {
    int32_t displayId;
    uint8_t isPrimary;
    int32_t pixelWidth;
    int32_t pixelHeight;
    double density;
    double refreshRate;
    float workAreaX;
    float workAreaY;
    float workAreaWidth;
    float workAreaHeight;
};

struct OhosHostCallbacks {
    void (*Wakeup)();
    void (*ShowSoftKeyboard)(int32_t keyboardType, int32_t enterKeyType, float cursorX, float cursorY, float cursorW, float cursorH);
    void (*HideSoftKeyboard)();
    void (*UpdateCursorRect)(float x, float y, float w, float h);
    void (*ShowTextEditMenu)(float x, float y, float w, float h, uint8_t canCut, uint8_t canCopy, uint8_t canPaste, uint8_t canSelectAll);
    void (*HideTextEditMenu)();
    void (*SetCursor)(int32_t cursorShape);
    void (*SetWindowTitle)(const char* utf8, int32_t len);
    void (*SetWindowDecorVisible)(uint8_t visible);
    void (*SetTransparentBackground)(uint8_t transparent);
    void (*SetWindowBackdrop)(int32_t backdrop);
    void (*BeginWindowDragMove)();
    void (*MinimizeWindow)();
    void (*MaximizeWindow)();
    void (*RecoverWindow)();
    void (*SetFullScreen)(uint8_t fullScreen);
    void (*SetWindowSize)(double widthDip, double heightDip);
    void (*SetWindowPosition)(double xDip, double yDip);
    void (*SetWindowTopmost)(uint8_t topmost);
    void (*ActivateWindow)();
    void (*ApplySystemBars)(int32_t statusStyle, int32_t navStyle, uint8_t statusVisible, uint8_t navVisible);
    void (*PerformHaptics)(int32_t kind);
    void (*SetClipboardText)(const char* utf8, int32_t len);
    void (*RequestClipboardText)();
    void (*LaunchUri)(const char* utf8, int32_t len);
    void (*ExitApplication)();
    uint8_t (*StartDragDrop)(
        const char* textUtf8, int32_t textLen,
        const char* htmlUtf8, int32_t htmlLen,
        const char* filesUtf8Newline, int32_t filesLen,
        int32_t allowedEffects);
    void (*OpenFiles)(
        const char* titleUtf8, int32_t titleLen,
        const char* filtersUtf8, int32_t filtersLen,
        uint8_t allowMultiple);
    void (*SaveFile)(
        const char* titleUtf8, int32_t titleLen,
        const char* suggestedNameUtf8, int32_t suggestedNameLen,
        const char* filtersUtf8, int32_t filtersLen);
    void (*OpenFolder)(const char* titleUtf8, int32_t titleLen);
    void (*Share)(
        const char* titleUtf8, int32_t titleLen,
        const char* textUtf8, int32_t textLen,
        const char* uriUtf8, int32_t uriLen,
        const char* filePathUtf8, int32_t filePathLen);
    void (*AttachNativeView)(int64_t handle, const char* tagUtf8, int32_t tagLen);
    void (*CommitNativeViewLayouts)(const OhosNativeViewSlotLayoutNative* items, int32_t count);
    void (*FocusNativeView)(int64_t handle, const char* tagUtf8, int32_t tagLen);
    void (*BlurNativeView)(int64_t handle, const char* tagUtf8, int32_t tagLen);
    void (*DetachNativeView)(int64_t handle, const char* tagUtf8, int32_t tagLen);
    void (*SetWindowMenuBar)(int32_t windowId, const char* menuJsonUtf8, int32_t menuJsonLen);
    void (*ShowTrayIcon)(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, const char* menuJsonUtf8, int32_t menuJsonLen);
    void (*UpdateTrayIcon)(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, uint8_t visible, const char* menuJsonUtf8, int32_t menuJsonLen);
    void (*HideTrayIcon)(int32_t trayId);
    // ---- 以下字段为追加（保持既有偏移不变）：托盘图标像素与系统通知 ----
    void (*SetTrayIconImage)(int32_t trayId, int32_t width, int32_t height, const uint8_t* rgba, int32_t rgbaLen);
    void (*QueryNotificationPermission)(int32_t requestId);
    void (*RequestNotificationPermission)(int32_t requestId);
    uint8_t (*PublishNotification)(
        const char* jsonUtf8, int32_t jsonLen,
        int32_t iconWidth, int32_t iconHeight, const uint8_t* iconRgba, int32_t iconRgbaLen);
    void (*CancelNotification)(int32_t nativeId);
    void (*CancelAllNotifications)();
    // ---- 以下字段为追加（保持既有偏移不变）：原生消息框 ----
    // json 见 OhosMessageBoxRequest.ToJson；宿主未实现 showMessageBox 时返回 0，C# 侧记为 Unsupported
    uint8_t (*ShowMessageBox)(const char* jsonUtf8, int32_t jsonLen);
    void (*DismissMessageBox)(int32_t requestId);
};

struct OhosAccessibilityNativeNodeInfo {
    int64_t elementId;
    int64_t parentElementId;
    int32_t leftPx;
    int32_t topPx;
    int32_t rightPx;
    int32_t bottomPx;
    int32_t childCount;
    uint32_t flags;
};

// 应用入口（由用户 NativeAOT 程序导出，通常为一行 OhosAppBuilder.Create()...Init(width, height, density, callbacks)）；
// 返回 0 表示成功，失败时下次创建 Surface 重试
int32_t awaui_ohos_app_init(int32_t width, int32_t height, double density, OhosHostCallbacks* callbacks);

// AwAUI.HarmonyOS 内置导出函数 (OhosNativeExports.cs)
void awaui_ohos_surface_created(void* ohNativeWindow, int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_changed(int32_t pixelWidth, int32_t pixelHeight, double density);
void awaui_ohos_surface_destroyed();
void awaui_ohos_vsync(int64_t timestampNs);
int32_t awaui_ohos_drain_dispatcher();
void awaui_ohos_touch(int32_t type, int32_t tool, int64_t pointerId, float x, float y, float pressure, int64_t tsNs, uint8_t isPredicted);
void awaui_ohos_mouse(int32_t action, int32_t changedButton, int32_t pressedButtons, float x, float y, int32_t modifiers, int64_t tsNs);
void awaui_ohos_mouse_hover(uint8_t isHover, float x, float y, int64_t tsNs);
void awaui_ohos_wheel(float x, float y, float deltaX, float deltaY, uint8_t precise, int32_t phase, int32_t momentumPhase, int32_t pressedButtons, int32_t modifiers, int64_t tsNs);
uint8_t awaui_ohos_key(int32_t action, int32_t keyCode, int32_t modifiers, uint8_t isRepeat, int64_t tsNs);
uint8_t awaui_ohos_key_ex(int32_t action, int32_t keyCode, int32_t modifiers, uint8_t capsLock, uint8_t isRepeat, int64_t tsNs);
void awaui_ohos_safe_area(double leftPx, double topPx, double rightPx, double bottomPx, double keyboardHeightPx);
void awaui_ohos_lifecycle(int32_t state);
void awaui_ohos_memory_pressure(int32_t level);
uint8_t awaui_ohos_back_pressed();
uint8_t awaui_ohos_ime_commit(const char* utf8, int32_t byteLength, int32_t newCursorPosition);
uint8_t awaui_ohos_ime_composing(const char* utf8, int32_t byteLength, int32_t newCursorPosition);
uint8_t awaui_ohos_ime_finish_composing();
uint8_t awaui_ohos_ime_delete_backward();
uint8_t awaui_ohos_ime_delete_forward();
uint8_t awaui_ohos_ime_editor_action(int32_t action);
uint8_t awaui_ohos_ime_text_menu_action(int32_t action);
int32_t awaui_ohos_ime_get_left_text(int32_t maxChars, char* outUtf8, int32_t capacity);
int32_t awaui_ohos_ime_get_right_text(int32_t maxChars, char* outUtf8, int32_t capacity);
int32_t awaui_ohos_ime_get_cursor_index();
uint8_t awaui_ohos_ime_move_cursor(int32_t direction);
uint8_t awaui_ohos_ime_set_selection(int32_t start, int32_t end);
uint8_t awaui_ohos_ime_extend_action(int32_t action);
void awaui_ohos_displays_changed(const OhosNativeDisplayInfo* displays, int32_t count);
void awaui_ohos_config_changed(uint8_t prefersDark, double fontScale, uint8_t prefersReducedMotion, uint8_t highContrast);
void awaui_ohos_device_type(int32_t deviceType);
void awaui_ohos_window_state(int32_t state);
void awaui_ohos_window_activated(uint8_t activated);
void awaui_ohos_focus_changed(uint8_t focused);
uint8_t awaui_ohos_close_requested();
void awaui_ohos_activation_uri(const char* utf8, int32_t byteLength);
void awaui_ohos_title_button_rect(double leftPx, double topPx, double widthPx, double heightPx);
int32_t awaui_ohos_accessibility_hit_test(float physicalX, float physicalY);
uint8_t awaui_ohos_accessibility_perform_action(int32_t nodeId, int32_t action);

// AwAUI.HarmonyOS 无障碍树查询与跨应用拖放导出 (OhosAccessibilityAndDragExports.cs)
uint8_t awaui_ohos_a11y_get_node_info(int64_t elementId, OhosAccessibilityNativeNodeInfo* outInfo);
int32_t awaui_ohos_a11y_get_children(int64_t elementId, int64_t* outChildIds, int32_t capacity);
int32_t awaui_ohos_a11y_get_text(int64_t elementId, int32_t fieldKind, char* outUtf8, int32_t capacity);
int32_t awaui_ohos_a11y_find_by_text(int64_t rootElementId, const char* utf8, int32_t byteLength, int64_t* outElementIds, int32_t capacity);
int64_t awaui_ohos_a11y_find_focused(uint8_t accessibilityFocus);
int64_t awaui_ohos_a11y_find_next_focus(int64_t elementId, int32_t direction);
void awaui_ohos_a11y_clear_focus();
void awaui_ohos_a11y_set_focus(int64_t elementId);

int32_t awaui_ohos_drag_enter(
    float physicalX, float physicalY,
    const char* textUtf8, int32_t textLen,
    const char* htmlUtf8, int32_t htmlLen,
    const char* filesUtf8Newline, int32_t filesLen,
    int32_t allowedEffects, int32_t modifiers);
int32_t awaui_ohos_drag_over(float physicalX, float physicalY, int32_t allowedEffects, int32_t modifiers);
void awaui_ohos_drag_leave();
int32_t awaui_ohos_drag_drop(
    float physicalX, float physicalY,
    const char* textUtf8, int32_t textLen,
    const char* htmlUtf8, int32_t htmlLen,
    const char* filesUtf8Newline, int32_t filesLen,
    int32_t allowedEffects, int32_t modifiers);
void awaui_ohos_drag_ended(uint8_t accepted);

// AwAUI.HarmonyOS PC / 2-in-1 原生菜单栏与系统托盘回调导出 (OhosMenuAndTrayExports.cs)
uint8_t awaui_ohos_menu_item_clicked(int32_t windowId, int32_t itemId);
uint8_t awaui_ohos_tray_clicked(int32_t trayId);
uint8_t awaui_ohos_tray_menu_item_clicked(int32_t trayId, int32_t itemId);
uint8_t awaui_ohos_notification_permission_result(int32_t requestId, int32_t status);
uint8_t awaui_ohos_notification_activated(
    int32_t nativeId,
    const char* notificationIdUtf8, int32_t notificationIdLen,
    const char* actionIdUtf8, int32_t actionIdLen,
    const char* payloadUtf8, int32_t payloadLen);
uint8_t awaui_ohos_notification_dismissed(int32_t nativeId, int32_t reason);

// AwAUI.HarmonyOS 原生消息框结果导出 (OhosDialogExports.cs)：buttonIndex 为按钮下标，-1 表示被关闭
uint8_t awaui_ohos_message_box_result(int32_t requestId, int32_t buttonIndex);

// 独立登记异步服务，原有回调表的布局不变。
using HostRequest = uint8_t (*)(int32_t, const char*, int32_t, const char*, int32_t);
void awaui_ohos_register_host_requests(const OhosHostCallbacks* table, HostRequest dispatch);
uint8_t awaui_ohos_host_request_result(int32_t id, const char* utf8, int32_t length, uint8_t success);

// 选择器沿用原有回调表，宿主同步领取请求号，异步返回路径数组和错误码。
int32_t awaui_ohos_begin_file_picker();
uint8_t awaui_ohos_file_picker_result(int32_t requestId, const char* json, int32_t length, int32_t errorCode);

// AwAUI.HarmonyOS 剪贴板读取结果导出 (OhosHostCallbacks.cs)：回应 RequestClipboardText，hasText 为 0 表示没有文本或读取失败
uint8_t awaui_ohos_clipboard_text_result(const char* utf8, int32_t byteLength, uint8_t hasText);
}

namespace {

// OhosKeyModifierFlags 位掩码（需与 Input/OhosInputMapping.cs 保持一致）
constexpr int32_t kModShift = 1 << 0;
constexpr int32_t kModCtrl = 1 << 1;
constexpr int32_t kModAlt = 1 << 2;
constexpr int32_t kModMeta = 1 << 3;

// OhosAccessibilityNativeNodeInfo 位掩码（需与 Interop/OhosAccessibilityAndDragExports.cs 保持一致）
constexpr uint32_t kA11yFlagEnabled = 1u << 0;
constexpr uint32_t kA11yFlagFocusable = 1u << 1;
constexpr uint32_t kA11yFlagFocused = 1u << 2;
constexpr uint32_t kA11yFlagAccessibilityFocused = 1u << 3;
constexpr uint32_t kA11yFlagCheckable = 1u << 4;
constexpr uint32_t kA11yFlagChecked = 1u << 5;
constexpr uint32_t kA11yFlagSelected = 1u << 6;
constexpr uint32_t kA11yFlagPassword = 1u << 7;
constexpr uint32_t kA11yFlagClickable = 1u << 8;
constexpr uint32_t kA11yFlagScrollable = 1u << 9;
constexpr uint32_t kA11yFlagEditable = 1u << 10;
[[maybe_unused]] constexpr uint32_t kA11yFlagHeading = 1u << 11;

double g_density = 3.0;
double g_surfaceOriginXPx = 0.0;
double g_surfaceOriginYPx = 0.0;
bool g_hasSurfaceScreenOrigin = false;
double g_xcomponentOffsetXPx = 0.0;
double g_xcomponentOffsetYPx = 0.0;
bool g_initialized = false;

struct OhosScreenCursorRectPx {
    double left;
    double top;
    double width;
    double height;
};

void ResolveSurfaceScreenOriginPx(double* outX, double* outY) {
    double ox = g_hasSurfaceScreenOrigin ? g_surfaceOriginXPx : g_xcomponentOffsetXPx;
    double oy = g_hasSurfaceScreenOrigin ? g_surfaceOriginYPx : g_xcomponentOffsetYPx;
    if (outX) *outX = std::isfinite(ox) ? ox : 0.0;
    if (outY) *outY = std::isfinite(oy) ? oy : 0.0;
}

OhosScreenCursorRectPx ComputeScreenCursorRectPx(
    float x,
    float y,
    float w,
    float h,
    double originXPx,
    double originYPx,
    double density) {
    double scale = (std::isfinite(density) && density > 0.0) ? density : 3.0;
    double ox = std::isfinite(originXPx) ? originXPx : 0.0;
    double oy = std::isfinite(originYPx) ? originYPx : 0.0;
    double lx = std::isfinite(x) ? static_cast<double>(x) : 0.0;
    double ly = std::isfinite(y) ? static_cast<double>(y) : 0.0;
    double lw = std::isfinite(w) ? static_cast<double>(w) : 0.0;
    double lh = std::isfinite(h) ? static_cast<double>(h) : 0.0;
    return {
        std::max(0.0, ox + lx * scale),
        std::max(0.0, oy + ly * scale),
        std::max(1.0, lw * scale),
        std::max(1.0, lh * scale),
    };
}
int32_t g_mouseButtons = 0;
float g_lastMouseX = 0.0f;
float g_lastMouseY = 0.0f;
int64_t g_lastMouseTimestamp = 0;

// 缓存初始化前到达的宿主状态，待 SurfaceCreated 初始化引擎后回放
double g_safeLeft = 0, g_safeTop = 0, g_safeRight = 0, g_safeBottom = 0, g_safeKeyboard = 0;
bool g_hasSafeArea = false;
int32_t g_deviceType = 0;
bool g_hasDeviceType = false;
uint8_t g_prefersDark = 0;
double g_fontScale = 1.0;
uint8_t g_prefersReducedMotion = 0;
uint8_t g_highContrast = 0;
bool g_hasConfig = false;
std::string g_pendingActivationUri;
std::vector<OhosNativeDisplayInfo> g_pendingDisplays;

uv_async_t g_wakeupAsync{};
bool g_wakeupReady = false;
napi_env g_mainEnv = nullptr;
napi_ref g_handlersRef = nullptr;

#if AWAUI_OHOS_HAS_INPUTMETHOD_NDK
// ---------- 纯 C NDK libohinputmethod.so 原生 IME 桥接 ----------

InputMethod_TextEditorProxy* g_textEditorProxy = nullptr;
InputMethod_InputMethodProxy* g_imeProxy = nullptr;
int32_t g_imeKeyboardType = 0;
int32_t g_imeEnterKeyType = 0;
float g_lastCursorX = 0.0f;
float g_lastCursorY = 0.0f;
float g_lastCursorW = 1.0f;
float g_lastCursorH = 1.0f;
bool g_hasLastCursorRect = false;

std::string Utf16ToUtf8(const char16_t* text, size_t length) {
    if (!text || length == 0) return {};
    std::string out;
    out.reserve(length * 2);
    for (size_t i = 0; i < length; ++i) {
        uint32_t cp = static_cast<uint32_t>(text[i]);
        if (cp >= 0xD800u && cp <= 0xDBFFu) {
            if (i + 1 < length) {
                uint32_t low = static_cast<uint32_t>(text[i + 1]);
                if (low >= 0xDC00u && low <= 0xDFFFu) {
                    cp = 0x10000u + (((cp - 0xD800u) << 10) | (low - 0xDC00u));
                    ++i;
                } else {
                    cp = 0xFFFDu;
                }
            } else {
                cp = 0xFFFDu;
            }
        } else if (cp >= 0xDC00u && cp <= 0xDFFFu) {
            cp = 0xFFFDu;
        }

        if (cp <= 0x7Fu) {
            out.push_back(static_cast<char>(cp));
        } else if (cp <= 0x7FFu) {
            out.push_back(static_cast<char>(0xC0u | (cp >> 6)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
        } else if (cp <= 0xFFFFu) {
            out.push_back(static_cast<char>(0xE0u | (cp >> 12)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
        } else {
            out.push_back(static_cast<char>(0xF0u | (cp >> 18)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 12) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | ((cp >> 6) & 0x3Fu)));
            out.push_back(static_cast<char>(0x80u | (cp & 0x3Fu)));
        }
    }
    return out;
}

size_t Utf8ToUtf16(const char* utf8, size_t byteLen, char16_t* outBuf, size_t maxUnits) {
    if (!utf8 || byteLen == 0 || !outBuf || maxUnits == 0) return 0;
    const auto* bytes = reinterpret_cast<const uint8_t*>(utf8);
    size_t i = 0;
    size_t outLen = 0;
    while (i < byteLen && outLen < maxUnits) {
        uint32_t cp = 0xFFFDu;
        uint8_t b0 = bytes[i];
        if ((b0 & 0x80u) == 0) {
            cp = b0;
            i += 1;
        } else if ((b0 & 0xE0u) == 0xC0u && i + 1 < byteLen && (bytes[i + 1] & 0xC0u) == 0x80u) {
            cp = ((b0 & 0x1Fu) << 6) | (bytes[i + 1] & 0x3Fu);
            i += 2;
        } else if ((b0 & 0xF0u) == 0xE0u && i + 2 < byteLen &&
                   (bytes[i + 1] & 0xC0u) == 0x80u && (bytes[i + 2] & 0xC0u) == 0x80u) {
            cp = ((b0 & 0x0Fu) << 12) | ((bytes[i + 1] & 0x3Fu) << 6) | (bytes[i + 2] & 0x3Fu);
            i += 3;
        } else if ((b0 & 0xF8u) == 0xF0u && i + 3 < byteLen &&
                   (bytes[i + 1] & 0xC0u) == 0x80u && (bytes[i + 2] & 0xC0u) == 0x80u &&
                   (bytes[i + 3] & 0xC0u) == 0x80u) {
            cp = ((b0 & 0x07u) << 18) | ((bytes[i + 1] & 0x3Fu) << 12) |
                 ((bytes[i + 2] & 0x3Fu) << 6) | (bytes[i + 3] & 0x3Fu);
            i += 4;
        } else {
            i += 1;
        }

        if (cp <= 0xFFFFu) {
            outBuf[outLen++] = static_cast<char16_t>(cp);
        } else if (cp <= 0x10FFFFu) {
            if (outLen + 2 > maxUnits) break;
            uint32_t v = cp - 0x10000u;
            outBuf[outLen++] = static_cast<char16_t>(0xD800u + (v >> 10));
            outBuf[outLen++] = static_cast<char16_t>(0xDC00u + (v & 0x3FFu));
        } else {
            outBuf[outLen++] = static_cast<char16_t>(0xFFFDu);
        }
    }
    return outLen;
}

InputMethod_TextInputType MapOhosInputType(int32_t keyboardType) {
    switch (keyboardType) {
        case -1: return IME_TEXT_INPUT_TYPE_NONE;
        case 0: return IME_TEXT_INPUT_TYPE_TEXT;
        case 1: return IME_TEXT_INPUT_TYPE_MULTILINE;
        case 2: return IME_TEXT_INPUT_TYPE_NUMBER;
        case 3: return IME_TEXT_INPUT_TYPE_PHONE;
        case 4: return IME_TEXT_INPUT_TYPE_DATETIME;
        case 5: return IME_TEXT_INPUT_TYPE_EMAIL_ADDRESS;
        case 6: return IME_TEXT_INPUT_TYPE_URL;
        case 7: return IME_TEXT_INPUT_TYPE_VISIBLE_PASSWORD;
        case 8: return IME_TEXT_INPUT_TYPE_NUMBER_PASSWORD;
        case 10: return IME_TEXT_INPUT_TYPE_NEW_PASSWORD;
        case 11: return IME_TEXT_INPUT_TYPE_ONE_TIME_CODE;
        default: return IME_TEXT_INPUT_TYPE_TEXT;
    }
}

InputMethod_EnterKeyType MapOhosEnterKeyType(int32_t enterKeyType) {
    if (enterKeyType >= static_cast<int32_t>(IME_ENTER_KEY_UNSPECIFIED) &&
        enterKeyType <= static_cast<int32_t>(IME_ENTER_KEY_NEWLINE)) {
        return static_cast<InputMethod_EnterKeyType>(enterKeyType);
    }
    return IME_ENTER_KEY_UNSPECIFIED;
}

void ImeOnGetTextConfig(InputMethod_TextEditorProxy*, InputMethod_TextConfig* config) {
    if (!config) return;
    OH_TextConfig_SetInputType(config, MapOhosInputType(g_imeKeyboardType));
    OH_TextConfig_SetEnterKeyType(config, MapOhosEnterKeyType(g_imeEnterKeyType));
    OH_TextConfig_SetPreviewTextSupport(config, true);
    int32_t cursorIndex = awaui_ohos_ime_get_cursor_index();
    if (cursorIndex >= 0) {
        OH_TextConfig_SetSelection(config, cursorIndex, cursorIndex);
    }
    if (g_hasLastCursorRect) {
        InputMethod_CursorInfo* cursorInfo = nullptr;
        if (OH_TextConfig_GetCursorInfo(config, &cursorInfo) == IME_ERR_OK && cursorInfo != nullptr) {
            double originX = 0.0;
            double originY = 0.0;
            ResolveSurfaceScreenOriginPx(&originX, &originY);
            OhosScreenCursorRectPx rect = ComputeScreenCursorRectPx(
                g_lastCursorX, g_lastCursorY, g_lastCursorW, g_lastCursorH,
                originX, originY, g_density);
            OH_CursorInfo_SetRect(cursorInfo, rect.left, rect.top, rect.width, rect.height);
        }
    }
}

void ImeOnInsertText(InputMethod_TextEditorProxy*, const char16_t* text, size_t length) {
    if (!text || length == 0) return;
    std::string utf8 = Utf16ToUtf8(text, length);
    awaui_ohos_ime_commit(utf8.c_str(), static_cast<int32_t>(utf8.size()), 1);
}

void ImeOnDeleteForward(InputMethod_TextEditorProxy*, int32_t length) {
    int32_t count = std::min(length, 4096);
    for (int32_t i = 0; i < count; ++i) {
        awaui_ohos_ime_delete_forward();
    }
}

void ImeOnDeleteBackward(InputMethod_TextEditorProxy*, int32_t length) {
    int32_t count = std::min(length, 4096);
    for (int32_t i = 0; i < count; ++i) {
        awaui_ohos_ime_delete_backward();
    }
}

void ImeOnSendKeyboardStatus(InputMethod_TextEditorProxy*, InputMethod_KeyboardStatus) {
}

void ImeOnSendEnterKey(InputMethod_TextEditorProxy*, InputMethod_EnterKeyType enterKeyType) {
    awaui_ohos_ime_editor_action(static_cast<int32_t>(enterKeyType));
}

void ImeOnMoveCursor(InputMethod_TextEditorProxy*, InputMethod_Direction direction) {
    awaui_ohos_ime_move_cursor(static_cast<int32_t>(direction));
}

void ImeOnHandleSetSelection(InputMethod_TextEditorProxy*, int32_t start, int32_t end) {
    awaui_ohos_ime_set_selection(start, end);
}

void ImeOnHandleExtendAction(InputMethod_TextEditorProxy*, InputMethod_ExtendAction action) {
    awaui_ohos_ime_extend_action(static_cast<int32_t>(action));
}

void ImeOnGetLeftTextOfCursor(InputMethod_TextEditorProxy*, int32_t number, char16_t text[], size_t* length) {
    if (!length) return;
    if (!text || *length == 0 || number <= 0) {
        *length = 0;
        return;
    }
    char utf8Buf[4096];
    int32_t bytes = awaui_ohos_ime_get_left_text(number, utf8Buf, static_cast<int32_t>(sizeof(utf8Buf)));
    if (bytes <= 0) {
        *length = 0;
        return;
    }
    size_t clampedBytes = std::min(static_cast<size_t>(bytes), sizeof(utf8Buf));
    *length = Utf8ToUtf16(utf8Buf, clampedBytes, text, *length);
}

void ImeOnGetRightTextOfCursor(InputMethod_TextEditorProxy*, int32_t number, char16_t text[], size_t* length) {
    if (!length) return;
    if (!text || *length == 0 || number <= 0) {
        *length = 0;
        return;
    }
    char utf8Buf[4096];
    int32_t bytes = awaui_ohos_ime_get_right_text(number, utf8Buf, static_cast<int32_t>(sizeof(utf8Buf)));
    if (bytes <= 0) {
        *length = 0;
        return;
    }
    size_t clampedBytes = std::min(static_cast<size_t>(bytes), sizeof(utf8Buf));
    *length = Utf8ToUtf16(utf8Buf, clampedBytes, text, *length);
}

int32_t ImeOnGetTextIndexAtCursor(InputMethod_TextEditorProxy*) {
    return awaui_ohos_ime_get_cursor_index();
}

int32_t ImeOnReceivePrivateCommand(InputMethod_TextEditorProxy*, InputMethod_PrivateCommand*[], size_t) {
    return IME_ERR_OK;
}

int32_t ImeOnSetPreviewText(InputMethod_TextEditorProxy*, const char16_t text[], size_t length, int32_t, int32_t) {
    std::string utf8 = Utf16ToUtf8(text, length);
    awaui_ohos_ime_composing(utf8.c_str(), static_cast<int32_t>(utf8.size()), 1);
    return IME_ERR_OK;
}

void ImeOnFinishTextPreview(InputMethod_TextEditorProxy*) {
    awaui_ohos_ime_finish_composing();
}

void DiscardDetachedNativeIme() {
    if (g_imeProxy != nullptr) {
        OH_InputMethodController_Detach(g_imeProxy);
        g_imeProxy = nullptr;
    }
    if (g_textEditorProxy != nullptr) {
        OH_TextEditorProxy_Destroy(g_textEditorProxy);
        g_textEditorProxy = nullptr;
    }
}

bool AttachNativeIme(int32_t keyboardType, int32_t enterKeyType) {
    g_imeKeyboardType = keyboardType;
    g_imeEnterKeyType = enterKeyType;

    if (g_imeProxy != nullptr) {
        InputMethod_ErrorCode cfgErr = OH_InputMethodProxy_NotifyConfigurationChange(
            g_imeProxy,
            MapOhosEnterKeyType(enterKeyType),
            MapOhosInputType(keyboardType));
        InputMethod_ErrorCode showErr = (cfgErr == IME_ERR_OK)
            ? OH_InputMethodProxy_ShowKeyboard(g_imeProxy)
            : cfgErr;
        if (cfgErr == IME_ERR_OK && showErr == IME_ERR_OK) {
            return true;
        }
        // 原生代理已解绑或失效（例如跨 ArkUI 控件切焦触发 IME_ERR_DETACHED = 12800009）：
        // 不调用 HideKeyboard 以免误收起新焦点控件键盘，直接清理陈旧代理并重新 Attach。
        DiscardDetachedNativeIme();
    }

    if (g_textEditorProxy == nullptr) {
        g_textEditorProxy = OH_TextEditorProxy_Create();
        if (g_textEditorProxy == nullptr) {
            return false;
        }
        OH_TextEditorProxy_SetGetTextConfigFunc(g_textEditorProxy, ImeOnGetTextConfig);
        OH_TextEditorProxy_SetInsertTextFunc(g_textEditorProxy, ImeOnInsertText);
        OH_TextEditorProxy_SetDeleteForwardFunc(g_textEditorProxy, ImeOnDeleteForward);
        OH_TextEditorProxy_SetDeleteBackwardFunc(g_textEditorProxy, ImeOnDeleteBackward);
        OH_TextEditorProxy_SetSendKeyboardStatusFunc(g_textEditorProxy, ImeOnSendKeyboardStatus);
        OH_TextEditorProxy_SetSendEnterKeyFunc(g_textEditorProxy, ImeOnSendEnterKey);
        OH_TextEditorProxy_SetMoveCursorFunc(g_textEditorProxy, ImeOnMoveCursor);
        OH_TextEditorProxy_SetHandleSetSelectionFunc(g_textEditorProxy, ImeOnHandleSetSelection);
        OH_TextEditorProxy_SetHandleExtendActionFunc(g_textEditorProxy, ImeOnHandleExtendAction);
        OH_TextEditorProxy_SetGetLeftTextOfCursorFunc(g_textEditorProxy, ImeOnGetLeftTextOfCursor);
        OH_TextEditorProxy_SetGetRightTextOfCursorFunc(g_textEditorProxy, ImeOnGetRightTextOfCursor);
        OH_TextEditorProxy_SetGetTextIndexAtCursorFunc(g_textEditorProxy, ImeOnGetTextIndexAtCursor);
        OH_TextEditorProxy_SetReceivePrivateCommandFunc(g_textEditorProxy, ImeOnReceivePrivateCommand);
        OH_TextEditorProxy_SetSetPreviewTextFunc(g_textEditorProxy, ImeOnSetPreviewText);
        OH_TextEditorProxy_SetFinishTextPreviewFunc(g_textEditorProxy, ImeOnFinishTextPreview);
    }

    InputMethod_AttachOptions* options = OH_AttachOptions_Create(true);
    if (!options) {
        OH_TextEditorProxy_Destroy(g_textEditorProxy);
        g_textEditorProxy = nullptr;
        return false;
    }

    InputMethod_ErrorCode err = OH_InputMethodController_Attach(g_textEditorProxy, options, &g_imeProxy);
    OH_AttachOptions_Destroy(options);
    if (err != IME_ERR_OK || g_imeProxy == nullptr) {
        g_imeProxy = nullptr;
        OH_TextEditorProxy_Destroy(g_textEditorProxy);
        g_textEditorProxy = nullptr;
        return false;
    }

    return true;
}

void DetachNativeIme() {
    g_hasLastCursorRect = false;
    if (g_imeProxy != nullptr) {
        OH_InputMethodProxy_HideKeyboard(g_imeProxy);
        OH_InputMethodController_Detach(g_imeProxy);
        g_imeProxy = nullptr;
    }
    if (g_textEditorProxy != nullptr) {
        OH_TextEditorProxy_Destroy(g_textEditorProxy);
        g_textEditorProxy = nullptr;
    }
}

void UpdateNativeImeCursor(float x, float y, float w, float h) {
    g_lastCursorX = x;
    g_lastCursorY = y;
    g_lastCursorW = w;
    g_lastCursorH = h;
    g_hasLastCursorRect = true;
    if (g_imeProxy == nullptr) return;
    double originX = 0.0;
    double originY = 0.0;
    ResolveSurfaceScreenOriginPx(&originX, &originY);
    OhosScreenCursorRectPx rect = ComputeScreenCursorRectPx(x, y, w, h, originX, originY, g_density);
    InputMethod_CursorInfo* cursorInfo = OH_CursorInfo_Create(rect.left, rect.top, rect.width, rect.height);
    if (cursorInfo != nullptr) {
        InputMethod_ErrorCode err = OH_InputMethodProxy_NotifyCursorUpdate(g_imeProxy, cursorInfo);
        OH_CursorInfo_Destroy(cursorInfo);
        if (err == IME_ERR_DETACHED) {
            DiscardDetachedNativeIme();
        }
    }
}
#endif

// OpenHarmony XComponent 修饰键位掩码（Ctrl=bit0, Shift=bit1, Alt=bit2, Fn/Meta=bit3）转 OhosKeyModifierFlags
int32_t ConvertOhosModifierKeys(uint64_t ohosKeys) {
    int32_t flags = 0;
    if ((ohosKeys & (1ULL << 0)) != 0) flags |= kModCtrl;
    if ((ohosKeys & (1ULL << 1)) != 0) flags |= kModShift;
    if ((ohosKeys & (1ULL << 2)) != 0) flags |= kModAlt;
    if ((ohosKeys & (1ULL << 3)) != 0) flags |= kModMeta;
    return flags;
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

bool HasJsHandler(napi_env env, napi_value handlers, const char* name) {
    if (!env || !handlers || !name) return false;
    napi_valuetype objType = napi_undefined;
    if (napi_typeof(env, handlers, &objType) != napi_ok || objType != napi_object) return false;
    napi_value fn = nullptr;
    bool has = false;
    if (napi_get_named_property(env, handlers, name, &fn) == napi_ok && fn) {
        napi_valuetype type = napi_undefined;
        has = napi_typeof(env, fn, &type) == napi_ok && type == napi_function;
    }
    bool pending = false;
    if (napi_is_exception_pending(env, &pending) == napi_ok && pending) {
        napi_value err = nullptr;
        napi_get_and_clear_last_exception(env, &err);
        return false;
    }
    return has;
}

bool CallJsHandler(const char* name, size_t argc, napi_value* argv) {
    if (!g_mainEnv || !g_handlersRef) return false;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return false;
    bool called = false;
    napi_value handlers = nullptr;
    if (napi_get_reference_value(g_mainEnv, g_handlersRef, &handlers) == napi_ok && handlers) {
        napi_value fn = nullptr;
        if (napi_get_named_property(g_mainEnv, handlers, name, &fn) == napi_ok && fn) {
            napi_valuetype type = napi_undefined;
            if (napi_typeof(g_mainEnv, fn, &type) == napi_ok && type == napi_function) {
                napi_value ignored = nullptr;
                called = napi_call_function(g_mainEnv, handlers, fn, argc, argv, &ignored) == napi_ok;
                bool pending = false;
                if (napi_is_exception_pending(g_mainEnv, &pending) == napi_ok && pending) {
                    called = false;
                    napi_value err = nullptr;
                    napi_get_and_clear_last_exception(g_mainEnv, &err);
                }
            }
        }
    }
    napi_close_handle_scope(g_mainEnv, scope);
    return called;
}

void CallJsInt1(const char* name, int32_t value) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_int32(g_mainEnv, value, &args[0]);
    CallJsHandler(name, 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void CallJsDouble2(const char* name, double a, double b) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_double(g_mainEnv, a, &args[0]);
    napi_create_double(g_mainEnv, b, &args[1]);
    CallJsHandler(name, 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void CallJsString1(const char* name, const char* utf8, int32_t len) {
    if (!g_mainEnv || !utf8 || len < 0) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    napi_create_string_utf8(g_mainEnv, utf8, static_cast<size_t>(len), &args[0]);
    CallJsHandler(name, 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

// ---------- C# -> ArkTS 双向宿主桥回调 ----------

void HostShowSoftKeyboard(int32_t keyboardType, int32_t enterKeyType, float x, float y, float w, float h) {
#if AWAUI_OHOS_HAS_INPUTMETHOD_NDK
    g_lastCursorX = x;
    g_lastCursorY = y;
    g_lastCursorW = w;
    g_lastCursorH = h;
    g_hasLastCursorRect = true;
    if (AttachNativeIme(keyboardType, enterKeyType)) {
        UpdateNativeImeCursor(x, y, w, h);
        return;
    }
#endif
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[6];
    napi_create_int32(g_mainEnv, keyboardType, &args[0]);
    napi_create_int32(g_mainEnv, enterKeyType, &args[1]);
    napi_create_double(g_mainEnv, x, &args[2]);
    napi_create_double(g_mainEnv, y, &args[3]);
    napi_create_double(g_mainEnv, w, &args[4]);
    napi_create_double(g_mainEnv, h, &args[5]);
    CallJsHandler("showKeyboard", 6, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostHideSoftKeyboard() {
#if AWAUI_OHOS_HAS_INPUTMETHOD_NDK
    DetachNativeIme();
#endif
    CallJsHandler("hideKeyboard", 0, nullptr);
}

void HostUpdateCursorRect(float x, float y, float w, float h) {
#if AWAUI_OHOS_HAS_INPUTMETHOD_NDK
    if (g_imeProxy != nullptr) {
        UpdateNativeImeCursor(x, y, w, h);
        return;
    }
#endif
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[4];
    napi_create_double(g_mainEnv, x, &args[0]);
    napi_create_double(g_mainEnv, y, &args[1]);
    napi_create_double(g_mainEnv, w, &args[2]);
    napi_create_double(g_mainEnv, h, &args[3]);
    CallJsHandler("updateCursorRect", 4, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostShowTextEditMenu(float x, float y, float w, float h, uint8_t canCut, uint8_t canCopy, uint8_t canPaste, uint8_t canSelectAll) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[8];
    napi_create_double(g_mainEnv, x, &args[0]);
    napi_create_double(g_mainEnv, y, &args[1]);
    napi_create_double(g_mainEnv, w, &args[2]);
    napi_create_double(g_mainEnv, h, &args[3]);
    napi_get_boolean(g_mainEnv, canCut != 0, &args[4]);
    napi_get_boolean(g_mainEnv, canCopy != 0, &args[5]);
    napi_get_boolean(g_mainEnv, canPaste != 0, &args[6]);
    napi_get_boolean(g_mainEnv, canSelectAll != 0, &args[7]);
    CallJsHandler("showTextEditMenu", 8, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostHideTextEditMenu() { CallJsHandler("hideTextEditMenu", 0, nullptr); }
void HostSetCursor(int32_t cursorShape) { CallJsInt1("setCursor", cursorShape); }
void HostSetWindowTitle(const char* utf8, int32_t len) { CallJsString1("setWindowTitle", utf8, len); }
void HostSetWindowDecorVisible(uint8_t visible) { CallJsInt1("setWindowDecorVisible", visible ? 1 : 0); }
void HostSetTransparentBackground(uint8_t transparent) { CallJsInt1("setTransparentBackground", transparent ? 1 : 0); }
void HostSetWindowBackdrop(int32_t backdrop) { CallJsInt1("setWindowBackdrop", backdrop); }
void HostBeginWindowDragMove() { CallJsHandler("beginWindowDragMove", 0, nullptr); }
void HostMinimizeWindow() { CallJsHandler("minimizeWindow", 0, nullptr); }
void HostMaximizeWindow() { CallJsHandler("maximizeWindow", 0, nullptr); }
void HostRecoverWindow() { CallJsHandler("recoverWindow", 0, nullptr); }
void HostSetFullScreen(uint8_t fullScreen) { CallJsInt1("setFullScreen", fullScreen ? 1 : 0); }
void HostSetWindowSize(double widthDip, double heightDip) { CallJsDouble2("setWindowSize", widthDip, heightDip); }
void HostSetWindowPosition(double xDip, double yDip) { CallJsDouble2("setWindowPosition", xDip, yDip); }
void HostSetWindowTopmost(uint8_t topmost) { CallJsInt1("setWindowTopmost", topmost ? 1 : 0); }
void HostActivateWindow() { CallJsHandler("activateWindow", 0, nullptr); }

void HostApplySystemBars(int32_t statusStyle, int32_t navStyle, uint8_t statusVisible, uint8_t navVisible) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[4];
    napi_create_int32(g_mainEnv, statusStyle, &args[0]);
    napi_create_int32(g_mainEnv, navStyle, &args[1]);
    napi_get_boolean(g_mainEnv, statusVisible != 0, &args[2]);
    napi_get_boolean(g_mainEnv, navVisible != 0, &args[3]);
    CallJsHandler("applySystemBars", 4, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostPerformHaptics(int32_t kind) { CallJsInt1("performHaptics", kind); }
void HostSetClipboardText(const char* utf8, int32_t len) { CallJsString1("setClipboard", utf8, len); }
void HostRequestClipboardText() { CallJsHandler("getClipboard", 0, nullptr); }
void HostLaunchUri(const char* utf8, int32_t len) { CallJsString1("launchUri", utf8, len); }
void HostExitApplication() { CallJsHandler("exitApplication", 0, nullptr); }

napi_value CreateOptionalJsString(napi_env env, const char* utf8, int32_t len) {
    napi_value val = nullptr;
    if (utf8 && len > 0) {
        napi_create_string_utf8(env, utf8, static_cast<size_t>(len), &val);
    } else {
        napi_create_string_utf8(env, "", 0, &val);
    }
    return val;
}

uint8_t HostStartDragDrop(
    const char* textUtf8, int32_t textLen,
    const char* htmlUtf8, int32_t htmlLen,
    const char* filesUtf8Newline, int32_t filesLen,
    int32_t allowedEffects) {
    if (!g_mainEnv || !g_handlersRef) return 0;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return 0;
    uint8_t started = 0;
    napi_value handlers = nullptr;
    if (napi_get_reference_value(g_mainEnv, g_handlersRef, &handlers) == napi_ok && handlers) {
        napi_value fn = nullptr;
        if (napi_get_named_property(g_mainEnv, handlers, "startDragDrop", &fn) == napi_ok && fn) {
            napi_valuetype type = napi_undefined;
            if (napi_typeof(g_mainEnv, fn, &type) == napi_ok && type == napi_function) {
                napi_value args[4];
                args[0] = CreateOptionalJsString(g_mainEnv, textUtf8, textLen);
                args[1] = CreateOptionalJsString(g_mainEnv, htmlUtf8, htmlLen);
                args[2] = CreateOptionalJsString(g_mainEnv, filesUtf8Newline, filesLen);
                napi_create_int32(g_mainEnv, allowedEffects, &args[3]);
                napi_value ret = nullptr;
                if (napi_call_function(g_mainEnv, handlers, fn, 4, args, &ret) == napi_ok && ret) {
                    bool ok = false;
                    if (napi_get_value_bool(g_mainEnv, ret, &ok) == napi_ok && ok) {
                        started = 1;
                    }
                }
            }
        }
    }
    napi_close_handle_scope(g_mainEnv, scope);
    return started;
}

void HostOpenFiles(
    const char* titleUtf8, int32_t titleLen,
    const char* filtersUtf8, int32_t filtersLen,
    uint8_t allowMultiple) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[3];
    args[0] = CreateOptionalJsString(g_mainEnv, titleUtf8, titleLen);
    args[1] = CreateOptionalJsString(g_mainEnv, filtersUtf8, filtersLen);
    napi_get_boolean(g_mainEnv, allowMultiple != 0, &args[2]);
    CallJsHandler("openFiles", 3, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSaveFile(
    const char* titleUtf8, int32_t titleLen,
    const char* suggestedNameUtf8, int32_t suggestedNameLen,
    const char* filtersUtf8, int32_t filtersLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[3];
    args[0] = CreateOptionalJsString(g_mainEnv, titleUtf8, titleLen);
    args[1] = CreateOptionalJsString(g_mainEnv, suggestedNameUtf8, suggestedNameLen);
    args[2] = CreateOptionalJsString(g_mainEnv, filtersUtf8, filtersLen);
    CallJsHandler("saveFile", 3, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostOpenFolder(const char* titleUtf8, int32_t titleLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[1];
    args[0] = CreateOptionalJsString(g_mainEnv, titleUtf8, titleLen);
    CallJsHandler("openFolder", 1, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostShare(
    const char* titleUtf8, int32_t titleLen,
    const char* textUtf8, int32_t textLen,
    const char* uriUtf8, int32_t uriLen,
    const char* filePathUtf8, int32_t filePathLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[4];
    args[0] = CreateOptionalJsString(g_mainEnv, titleUtf8, titleLen);
    args[1] = CreateOptionalJsString(g_mainEnv, textUtf8, textLen);
    args[2] = CreateOptionalJsString(g_mainEnv, uriUtf8, uriLen);
    args[3] = CreateOptionalJsString(g_mainEnv, filePathUtf8, filePathLen);
    CallJsHandler("share", 4, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void CallJsNativeViewHandle(const char* name, int64_t handle, const char* tagUtf8, int32_t tagLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_int64(g_mainEnv, handle, &args[0]);
    args[1] = CreateOptionalJsString(g_mainEnv, tagUtf8, tagLen);
    CallJsHandler(name, 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostAttachNativeView(int64_t handle, const char* tagUtf8, int32_t tagLen) {
    CallJsNativeViewHandle("attachNativeView", handle, tagUtf8, tagLen);
}

void HostFocusNativeView(int64_t handle, const char* tagUtf8, int32_t tagLen) {
    CallJsNativeViewHandle("focusNativeView", handle, tagUtf8, tagLen);
}

void HostBlurNativeView(int64_t handle, const char* tagUtf8, int32_t tagLen) {
    CallJsNativeViewHandle("blurNativeView", handle, tagUtf8, tagLen);
}

void HostDetachNativeView(int64_t handle, const char* tagUtf8, int32_t tagLen) {
    CallJsNativeViewHandle("detachNativeView", handle, tagUtf8, tagLen);
}

void HostCommitNativeViewLayouts(const OhosNativeViewSlotLayoutNative* items, int32_t count) {
    if (!g_mainEnv || !items || count <= 0) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;

    napi_value arrayVal = nullptr;
    if (napi_create_array_with_length(g_mainEnv, static_cast<size_t>(count), &arrayVal) == napi_ok && arrayVal) {
        auto setDoubleProp = [](napi_env env, napi_value obj, const char* key, double value) {
            napi_value v = nullptr;
            if (napi_create_double(env, value, &v) == napi_ok && v) {
                napi_set_named_property(env, obj, key, v);
            }
        };
        for (int32_t i = 0; i < count; ++i) {
            const auto& item = items[i];
            napi_value obj = nullptr;
            if (napi_create_object(g_mainEnv, &obj) != napi_ok || !obj) continue;

            napi_value handleVal = nullptr;
            if (napi_create_int64(g_mainEnv, item.handle, &handleVal) == napi_ok && handleVal) {
                napi_set_named_property(g_mainEnv, obj, "handle", handleVal);
            }
            napi_set_named_property(g_mainEnv, obj, "tag", CreateOptionalJsString(g_mainEnv, item.tagUtf8, item.tagLen));
            setDoubleProp(g_mainEnv, obj, "x", item.x);
            setDoubleProp(g_mainEnv, obj, "y", item.y);
            setDoubleProp(g_mainEnv, obj, "width", item.width);
            setDoubleProp(g_mainEnv, obj, "height", item.height);
            setDoubleProp(g_mainEnv, obj, "clipX", item.clipX);
            setDoubleProp(g_mainEnv, obj, "clipY", item.clipY);
            setDoubleProp(g_mainEnv, obj, "clipWidth", item.clipWidth);
            setDoubleProp(g_mainEnv, obj, "clipHeight", item.clipHeight);
            setDoubleProp(g_mainEnv, obj, "radiusTopLeft", item.radiusTopLeft);
            setDoubleProp(g_mainEnv, obj, "radiusTopRight", item.radiusTopRight);
            setDoubleProp(g_mainEnv, obj, "radiusBottomRight", item.radiusBottomRight);
            setDoubleProp(g_mainEnv, obj, "radiusBottomLeft", item.radiusBottomLeft);

            napi_value zOrderVal = nullptr;
            if (napi_create_int32(g_mainEnv, item.zOrder, &zOrderVal) == napi_ok && zOrderVal) {
                napi_set_named_property(g_mainEnv, obj, "zOrder", zOrderVal);
            }
            napi_value visibleVal = nullptr;
            if (napi_get_boolean(g_mainEnv, item.isVisible != 0, &visibleVal) == napi_ok && visibleVal) {
                napi_set_named_property(g_mainEnv, obj, "isVisible", visibleVal);
            }
            setDoubleProp(g_mainEnv, obj, "renderScale", item.renderScale);

            napi_set_element(g_mainEnv, arrayVal, static_cast<uint32_t>(i), obj);
        }

        napi_value args[1] = { arrayVal };
        CallJsHandler("commitNativeViewLayouts", 1, args);
    }

    napi_close_handle_scope(g_mainEnv, scope);
}

void HostSetWindowMenuBar(int32_t windowId, const char* menuJsonUtf8, int32_t menuJsonLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[2];
    napi_create_int32(g_mainEnv, windowId, &args[0]);
    args[1] = CreateOptionalJsString(g_mainEnv, menuJsonUtf8, menuJsonLen);
    CallJsHandler("setWindowMenuBar", 2, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostShowTrayIcon(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, const char* menuJsonUtf8, int32_t menuJsonLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[3];
    napi_create_int32(g_mainEnv, trayId, &args[0]);
    args[1] = CreateOptionalJsString(g_mainEnv, tooltipUtf8, tooltipLen);
    args[2] = CreateOptionalJsString(g_mainEnv, menuJsonUtf8, menuJsonLen);
    CallJsHandler("showTrayIcon", 3, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostUpdateTrayIcon(int32_t trayId, const char* tooltipUtf8, int32_t tooltipLen, uint8_t visible, const char* menuJsonUtf8, int32_t menuJsonLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[4];
    napi_create_int32(g_mainEnv, trayId, &args[0]);
    args[1] = CreateOptionalJsString(g_mainEnv, tooltipUtf8, tooltipLen);
    napi_get_boolean(g_mainEnv, visible != 0, &args[2]);
    args[3] = CreateOptionalJsString(g_mainEnv, menuJsonUtf8, menuJsonLen);
    CallJsHandler("updateTrayIcon", 4, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostHideTrayIcon(int32_t trayId) { CallJsInt1("hideTrayIcon", trayId); }

// 将 RGBA 像素复制为 JS ArrayBuffer；无像素时返回 undefined。
napi_value CreateRgbaArrayBuffer(napi_env env, const uint8_t* rgba, int32_t len) {
    napi_value result = nullptr;
    if (rgba == nullptr || len <= 0) {
        napi_get_undefined(env, &result);
        return result;
    }
    void* data = nullptr;
    if (napi_create_arraybuffer(env, static_cast<size_t>(len), &data, &result) != napi_ok || data == nullptr) {
        napi_get_undefined(env, &result);
        return result;
    }
    memcpy(data, rgba, static_cast<size_t>(len));
    return result;
}

void HostSetTrayIconImage(int32_t trayId, int32_t width, int32_t height, const uint8_t* rgba, int32_t rgbaLen) {
    if (!g_mainEnv) return;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return;
    napi_value args[4];
    napi_create_int32(g_mainEnv, trayId, &args[0]);
    napi_create_int32(g_mainEnv, width, &args[1]);
    napi_create_int32(g_mainEnv, height, &args[2]);
    args[3] = CreateRgbaArrayBuffer(g_mainEnv, rgba, rgbaLen);
    CallJsHandler("setTrayIconImage", 4, args);
    napi_close_handle_scope(g_mainEnv, scope);
}

void HostQueryNotificationPermission(int32_t requestId) { CallJsInt1("queryNotificationPermission", requestId); }
void HostRequestNotificationPermission(int32_t requestId) { CallJsInt1("requestNotificationPermission", requestId); }

uint8_t HostPublishNotification(
    const char* jsonUtf8, int32_t jsonLen,
    int32_t iconWidth, int32_t iconHeight, const uint8_t* iconRgba, int32_t iconRgbaLen) {
    if (!g_mainEnv || !g_handlersRef) return 0;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return 0;
    napi_value args[4];
    args[0] = CreateOptionalJsString(g_mainEnv, jsonUtf8, jsonLen);
    napi_create_int32(g_mainEnv, iconWidth, &args[1]);
    napi_create_int32(g_mainEnv, iconHeight, &args[2]);
    args[3] = CreateRgbaArrayBuffer(g_mainEnv, iconRgba, iconRgbaLen);
    CallJsHandler("publishNotification", 4, args);
    napi_close_handle_scope(g_mainEnv, scope);
    return 1;
}

void HostCancelNotification(int32_t nativeId) { CallJsInt1("cancelNotification", nativeId); }

void HostCancelAllNotifications() {
    if (!g_mainEnv) return;
    CallJsHandler("cancelAllNotifications", 0, nullptr);
}

// 调用 ArkTS showMessageBox(json): boolean；处理器缺失、抛异常或返回 false 时为 0
uint8_t HostShowMessageBox(const char* jsonUtf8, int32_t jsonLen) {
    if (!g_mainEnv || !g_handlersRef) return 0;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return 0;
    uint8_t started = 0;
    napi_value handlers = nullptr;
    if (napi_get_reference_value(g_mainEnv, g_handlersRef, &handlers) == napi_ok && handlers) {
        napi_value fn = nullptr;
        napi_valuetype type = napi_undefined;
        if (napi_get_named_property(g_mainEnv, handlers, "showMessageBox", &fn) == napi_ok && fn &&
            napi_typeof(g_mainEnv, fn, &type) == napi_ok && type == napi_function) {
            napi_value args[1];
            args[0] = CreateOptionalJsString(g_mainEnv, jsonUtf8, jsonLen);
            napi_value ret = nullptr;
            if (napi_call_function(g_mainEnv, handlers, fn, 1, args, &ret) == napi_ok && ret) {
                bool ok = false;
                if (napi_get_value_bool(g_mainEnv, ret, &ok) == napi_ok && ok) {
                    started = 1;
                }
            }
            bool pending = false;
            if (napi_is_exception_pending(g_mainEnv, &pending) == napi_ok && pending) {
                napi_value err = nullptr;
                napi_get_and_clear_last_exception(g_mainEnv, &err);
                started = 0;
            }
        }
    }
    napi_close_handle_scope(g_mainEnv, scope);
    return started;
}

void HostDismissMessageBox(int32_t requestId) { CallJsInt1("dismissMessageBox", requestId); }

OhosHostCallbacks g_callbacks = {
    .Wakeup = RequestMainLoopWakeup,
    .ShowSoftKeyboard = HostShowSoftKeyboard,
    .HideSoftKeyboard = HostHideSoftKeyboard,
    .UpdateCursorRect = HostUpdateCursorRect,
    .ShowTextEditMenu = HostShowTextEditMenu,
    .HideTextEditMenu = HostHideTextEditMenu,
    .SetCursor = HostSetCursor,
    .SetWindowTitle = HostSetWindowTitle,
    .SetWindowDecorVisible = HostSetWindowDecorVisible,
    .SetTransparentBackground = HostSetTransparentBackground,
    .SetWindowBackdrop = HostSetWindowBackdrop,
    .BeginWindowDragMove = HostBeginWindowDragMove,
    .MinimizeWindow = HostMinimizeWindow,
    .MaximizeWindow = HostMaximizeWindow,
    .RecoverWindow = HostRecoverWindow,
    .SetFullScreen = HostSetFullScreen,
    .SetWindowSize = HostSetWindowSize,
    .SetWindowPosition = HostSetWindowPosition,
    .SetWindowTopmost = HostSetWindowTopmost,
    .ActivateWindow = HostActivateWindow,
    .ApplySystemBars = HostApplySystemBars,
    .PerformHaptics = HostPerformHaptics,
    .SetClipboardText = HostSetClipboardText,
    .RequestClipboardText = HostRequestClipboardText,
    .LaunchUri = HostLaunchUri,
    .ExitApplication = HostExitApplication,
    .StartDragDrop = HostStartDragDrop,
    .OpenFiles = HostOpenFiles,
    .SaveFile = HostSaveFile,
    .OpenFolder = HostOpenFolder,
    .Share = HostShare,
    .AttachNativeView = HostAttachNativeView,
    .CommitNativeViewLayouts = HostCommitNativeViewLayouts,
    .FocusNativeView = HostFocusNativeView,
    .BlurNativeView = HostBlurNativeView,
    .DetachNativeView = HostDetachNativeView,
    .SetWindowMenuBar = HostSetWindowMenuBar,
    .ShowTrayIcon = HostShowTrayIcon,
    .UpdateTrayIcon = HostUpdateTrayIcon,
    .HideTrayIcon = HostHideTrayIcon,
    .SetTrayIconImage = HostSetTrayIconImage,
    .QueryNotificationPermission = HostQueryNotificationPermission,
    .RequestNotificationPermission = HostRequestNotificationPermission,
    .PublishNotification = HostPublishNotification,
    .CancelNotification = HostCancelNotification,
    .CancelAllNotifications = HostCancelAllNotifications,
    .ShowMessageBox = HostShowMessageBox,
    .DismissMessageBox = HostDismissMessageBox,
};

// ---------- XComponent 原生回调 ----------

void OnSurfaceCreatedCB(OH_NativeXComponent* component, void* window) {
    uint64_t width = 0;
    uint64_t height = 0;
    OH_NativeXComponent_GetXComponentSize(component, window, &width, &height);
    double offsetX = 0.0;
    double offsetY = 0.0;
    if (OH_NativeXComponent_GetXComponentOffset(component, window, &offsetX, &offsetY) == OH_NATIVEXCOMPONENT_RESULT_SUCCESS) {
        g_xcomponentOffsetXPx = std::isfinite(offsetX) ? offsetX : 0.0;
        g_xcomponentOffsetYPx = std::isfinite(offsetY) ? offsetY : 0.0;
    }
    if (!g_initialized &&
        awaui_ohos_app_init(static_cast<int32_t>(width), static_cast<int32_t>(height), g_density, &g_callbacks) == 0) {
        g_initialized = true;
        if (g_hasDeviceType) {
            awaui_ohos_device_type(g_deviceType);
        }
        if (g_hasConfig) {
            awaui_ohos_config_changed(g_prefersDark, g_fontScale, g_prefersReducedMotion, g_highContrast);
        }
        if (!g_pendingActivationUri.empty()) {
            awaui_ohos_activation_uri(g_pendingActivationUri.c_str(), static_cast<int32_t>(g_pendingActivationUri.size()));
            g_pendingActivationUri.clear();
        }
        if (!g_pendingDisplays.empty()) {
            awaui_ohos_displays_changed(g_pendingDisplays.data(), static_cast<int32_t>(g_pendingDisplays.size()));
        }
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
    double offsetX = 0.0;
    double offsetY = 0.0;
    if (OH_NativeXComponent_GetXComponentOffset(component, window, &offsetX, &offsetY) == OH_NATIVEXCOMPONENT_RESULT_SUCCESS) {
        g_xcomponentOffsetXPx = std::isfinite(offsetX) ? offsetX : 0.0;
        g_xcomponentOffsetYPx = std::isfinite(offsetY) ? offsetY : 0.0;
    }
    awaui_ohos_surface_changed(static_cast<int32_t>(width), static_cast<int32_t>(height), g_density);
#if AWAUI_OHOS_HAS_INPUTMETHOD_NDK
    if (!g_hasSurfaceScreenOrigin && g_imeProxy != nullptr && g_hasLastCursorRect) {
        UpdateNativeImeCursor(g_lastCursorX, g_lastCursorY, g_lastCursorW, g_lastCursorH);
    }
#endif
}

void OnSurfaceDestroyedCB(OH_NativeXComponent*, void*) {
    awaui_ohos_surface_destroyed();
}

void DispatchTouchEventCB(OH_NativeXComponent* component, void* window) {
    OH_NativeXComponent_TouchEvent touchEvent{};
    if (OH_NativeXComponent_GetTouchEvent(component, window, &touchEvent) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS) {
        return;
    }

    // 读取历史高采样率触摸点（手写笔/高刷屏丝滑轨迹）
    int32_t histSize = 0;
    OH_NativeXComponent_HistoricalPoint* histPoints = nullptr;
    if (OH_NativeXComponent_GetHistoricalPoints(component, window, &histSize, &histPoints) == OH_NATIVEXCOMPONENT_RESULT_SUCCESS &&
        histPoints != nullptr && histSize > 0) {
        for (int32_t h = 0; h < histSize; ++h) {
            const auto& hp = histPoints[h];
            OH_NativeXComponent_EventSourceType src = OH_NATIVEXCOMPONENT_SOURCE_TYPE_UNKNOWN;
            OH_NativeXComponent_GetTouchEventSourceType(component, hp.id, &src);
            if (src == OH_NATIVEXCOMPONENT_SOURCE_TYPE_MOUSE) {
                continue;
            }
            awaui_ohos_touch(
                static_cast<int32_t>(hp.type),
                static_cast<int32_t>(OH_NATIVEXCOMPONENT_TOOL_TYPE_FINGER),
                static_cast<int64_t>(hp.id),
                hp.x,
                hp.y,
                hp.force,
                static_cast<int64_t>(hp.timeStamp),
                0);
        }
    }

    for (uint32_t i = 0; i < touchEvent.numPoints; ++i) {
        const auto& pt = touchEvent.touchPoints[i];
        OH_NativeXComponent_EventSourceType sourceType = OH_NATIVEXCOMPONENT_SOURCE_TYPE_UNKNOWN;
        OH_NativeXComponent_GetTouchEventSourceType(component, pt.id, &sourceType);
        OH_NativeXComponent_TouchPointToolType tool = OH_NATIVEXCOMPONENT_TOOL_TYPE_FINGER;
        OH_NativeXComponent_GetTouchPointToolType(component, i, &tool);
        // HarmonyOS PC / 2-in-1 会同时为鼠标点击合成 TouchEvent，跳过鼠标来源避免双击/双触发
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

    uint64_t modifierKeys = 0;
    OH_NativeXComponent_ExtraMouseEventInfo* extraMouse = nullptr;
    if (OH_NativeXComponent_GetExtraMouseEventInfo(component, &extraMouse) == ARKUI_ERROR_CODE_NO_ERROR && extraMouse) {
        OH_NativeXComponent_GetMouseEventModifierKeyStates(extraMouse, &modifierKeys);
    }
    int32_t modifiers = ConvertOhosModifierKeys(modifierKeys);

    g_lastMouseX = mouseEvent.x;
    g_lastMouseY = mouseEvent.y;
    g_lastMouseTimestamp = static_cast<int64_t>(mouseEvent.timestamp);

    awaui_ohos_mouse(
        static_cast<int32_t>(mouseEvent.action),
        changedBtn,
        g_mouseButtons,
        mouseEvent.x,
        mouseEvent.y,
        modifiers,
        g_lastMouseTimestamp);
}

void DispatchHoverEventCB(OH_NativeXComponent*, bool isHover) {
    awaui_ohos_mouse_hover(isHover ? 1 : 0, g_lastMouseX, g_lastMouseY, g_lastMouseTimestamp);
}

#if AWAUI_OHOS_HAS_UI_INPUT_EVENT
void DispatchAxisEventCB(OH_NativeXComponent* component, ArkUI_UIInputEvent* event, ArkUI_UIInputEvent_Type type) {
    if (!event || type != ARKUI_UIINPUTEVENT_TYPE_AXIS) return;
    float x = OH_ArkUI_PointerEvent_GetX(event);
    float y = OH_ArkUI_PointerEvent_GetY(event);
    // OpenHarmony 垂直轴正值表示向下滚动，AwAUI CreateWheel 正值表示向上滚动
    double vy = OH_ArkUI_AxisEvent_GetVerticalAxisValue(event);
    double vx = OH_ArkUI_AxisEvent_GetHorizontalAxisValue(event);
    int64_t ts = OH_ArkUI_UIInputEvent_GetEventTime(event);
    float dx = static_cast<float>(-vx * 3.0);
    float dy = static_cast<float>(-vy * 3.0);
    if (dx == 0.0f && dy == 0.0f) return;

    uint64_t modifierKeys = 0;
    if (component) {
        OH_NativeXComponent_ExtraMouseEventInfo* extraMouse = nullptr;
        if (OH_NativeXComponent_GetExtraMouseEventInfo(component, &extraMouse) == ARKUI_ERROR_CODE_NO_ERROR && extraMouse) {
            OH_NativeXComponent_GetMouseEventModifierKeyStates(extraMouse, &modifierKeys);
        }
    }
    awaui_ohos_wheel(x, y, dx, dy, 1, 0, 0, g_mouseButtons, ConvertOhosModifierKeys(modifierKeys), ts);
}
#endif

void DispatchKeyEventCB(OH_NativeXComponent* component, void*) {
    OH_NativeXComponent_KeyEvent* keyEvent = nullptr;
    if (OH_NativeXComponent_GetKeyEvent(component, &keyEvent) != OH_NATIVEXCOMPONENT_RESULT_SUCCESS || !keyEvent) {
        return;
    }
    OH_NativeXComponent_KeyAction action = OH_NATIVEXCOMPONENT_KEY_ACTION_UNKNOWN;
    OH_NativeXComponent_KeyCode code = KEY_UNKNOWN;
    int64_t timestamp = 0;
    uint64_t modifierKeys = 0;
    bool isCapsLockOn = false;

    OH_NativeXComponent_GetKeyEventAction(keyEvent, &action);
    OH_NativeXComponent_GetKeyEventCode(keyEvent, &code);
    OH_NativeXComponent_GetKeyEventTimestamp(keyEvent, &timestamp);
    OH_NativeXComponent_GetKeyEventModifierKeyStates(keyEvent, &modifierKeys);
    OH_NativeXComponent_GetKeyEventCapsLockState(keyEvent, &isCapsLockOn);

    int32_t modifiers = ConvertOhosModifierKeys(modifierKeys);
    awaui_ohos_key_ex(
        static_cast<int32_t>(action),
        static_cast<int32_t>(code),
        modifiers,
        isCapsLockOn ? 1 : 0,
        0,
        timestamp);
}

#if AWAUI_OHOS_HAS_ACCESSIBILITY_PROVIDER
std::string ReadA11yText(int64_t elementId, int32_t fieldKind) {
    char buf[2048];
    int32_t len = awaui_ohos_a11y_get_text(elementId, fieldKind, buf, static_cast<int32_t>(sizeof(buf) - 1));
    if (len <= 0) return {};
    if (len >= static_cast<int32_t>(sizeof(buf))) {
        len = static_cast<int32_t>(sizeof(buf) - 1);
    }
    return std::string(buf, static_cast<size_t>(len));
}

bool PopulateElementInfo(
    ArkUI_AccessibilityElementInfo* info,
    int64_t elementId,
    OhosAccessibilityNativeNodeInfo* outNative = nullptr,
    std::vector<int64_t>* outChildren = nullptr) {
    if (!info) return false;
    OhosAccessibilityNativeNodeInfo native{};
    if (awaui_ohos_a11y_get_node_info(elementId, &native) == 0) {
        return false;
    }

    OH_ArkUI_AccessibilityElementInfoSetElementId(info, static_cast<int32_t>(native.elementId));
    if (native.parentElementId >= 0) {
        OH_ArkUI_AccessibilityElementInfoSetParentId(info, static_cast<int32_t>(native.parentElementId));
    }

    std::string componentType = ReadA11yText(elementId, 0);
    std::string name = ReadA11yText(elementId, 1);
    std::string value = ReadA11yText(elementId, 2);
    std::string description = ReadA11yText(elementId, 3);

    OH_ArkUI_AccessibilityElementInfoSetComponentType(
        info,
        componentType.empty() ? (elementId == 0 ? "XComponent" : "Component") : componentType.c_str());

    const std::string& contents = !value.empty() ? value : name;
    OH_ArkUI_AccessibilityElementInfoSetContents(info, contents.c_str());
    if (!name.empty()) {
        OH_ArkUI_AccessibilityElementInfoSetAccessibilityText(info, name.c_str());
    }
    if (!description.empty()) {
        OH_ArkUI_AccessibilityElementInfoSetAccessibilityDescription(info, description.c_str());
    }

    double originX = 0.0;
    double originY = 0.0;
    ResolveSurfaceScreenOriginPx(&originX, &originY);
    int32_t originXi = static_cast<int32_t>(std::llround(originX));
    int32_t originYi = static_cast<int32_t>(std::llround(originY));
    ArkUI_AccessibleRect rect{};
    rect.leftTopX = native.leftPx + originXi;
    rect.leftTopY = native.topPx + originYi;
    rect.rightBottomX = native.rightPx + originXi;
    rect.rightBottomY = native.bottomPx + originYi;
    OH_ArkUI_AccessibilityElementInfoSetScreenRect(info, &rect);

    std::vector<int64_t> childIds;
    if (native.childCount > 0) {
        childIds.resize(static_cast<size_t>(native.childCount));
        int32_t written = awaui_ohos_a11y_get_children(elementId, childIds.data(), native.childCount);
        if (written > 0) {
            childIds.resize(static_cast<size_t>(written));
            OH_ArkUI_AccessibilityElementInfoSetChildNodeIds(info, written, childIds.data());
        } else {
            childIds.clear();
        }
    }

    const uint32_t f = native.flags;
    OH_ArkUI_AccessibilityElementInfoSetEnabled(info, (f & kA11yFlagEnabled) != 0);
    OH_ArkUI_AccessibilityElementInfoSetVisible(info, true);
    OH_ArkUI_AccessibilityElementInfoSetFocusable(info, (f & kA11yFlagFocusable) != 0);
    OH_ArkUI_AccessibilityElementInfoSetFocused(info, (f & kA11yFlagFocused) != 0);
    OH_ArkUI_AccessibilityElementInfoSetAccessibilityFocused(info, (f & kA11yFlagAccessibilityFocused) != 0);
    OH_ArkUI_AccessibilityElementInfoSetCheckable(info, (f & kA11yFlagCheckable) != 0);
    OH_ArkUI_AccessibilityElementInfoSetChecked(info, (f & kA11yFlagChecked) != 0);
    OH_ArkUI_AccessibilityElementInfoSetSelected(info, (f & kA11yFlagSelected) != 0);
    OH_ArkUI_AccessibilityElementInfoSetIsPassword(info, (f & kA11yFlagPassword) != 0);
    OH_ArkUI_AccessibilityElementInfoSetClickable(info, (f & kA11yFlagClickable) != 0);
    OH_ArkUI_AccessibilityElementInfoSetScrollable(info, (f & kA11yFlagScrollable) != 0);
    OH_ArkUI_AccessibilityElementInfoSetEditable(info, (f & kA11yFlagEditable) != 0);
    OH_ArkUI_AccessibilityElementInfoSetAccessibilityLevel(info, "yes");

    std::vector<ArkUI_AccessibleAction> actions;
    if ((f & kA11yFlagClickable) != 0) {
        actions.push_back({ ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_CLICK, "click" });
    }
    if ((f & kA11yFlagFocusable) != 0) {
        actions.push_back({ ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_GAIN_ACCESSIBILITY_FOCUS, "focus" });
        actions.push_back({ ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_CLEAR_ACCESSIBILITY_FOCUS, "clear_focus" });
    }
    if ((f & kA11yFlagScrollable) != 0) {
        actions.push_back({ ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_SCROLL_FORWARD, "scroll_forward" });
        actions.push_back({ ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_SCROLL_BACKWARD, "scroll_backward" });
    }
    if (!actions.empty()) {
        OH_ArkUI_AccessibilityElementInfoSetOperationActions(info, static_cast<int32_t>(actions.size()), actions.data());
    }

    if (outNative) *outNative = native;
    if (outChildren) *outChildren = std::move(childIds);
    return true;
}

void AppendNodeWithPrefetch(
    int64_t elementId,
    ArkUI_AccessibilitySearchMode mode,
    ArkUI_AccessibilityElementInfoList* elementList,
    std::unordered_set<int64_t>& visited,
    int32_t depth) {
    if (depth > 32 || !visited.insert(elementId).second) return;

    ArkUI_AccessibilityElementInfo* info = OH_ArkUI_AddAndGetAccessibilityElementInfo(elementList);
    if (!info) return;

    OhosAccessibilityNativeNodeInfo native{};
    std::vector<int64_t> children;
    if (!PopulateElementInfo(info, elementId, &native, &children)) {
        return;
    }

    const int32_t modeBits = static_cast<int32_t>(mode);
    if ((modeBits & ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_PREDECESSORS) != 0 && native.parentElementId >= 0) {
        AppendNodeWithPrefetch(native.parentElementId, ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_CURRENT, elementList, visited, depth + 1);
    }
    if ((modeBits & ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_CHILDREN) != 0) {
        for (int64_t childId : children) {
            AppendNodeWithPrefetch(childId, ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_CURRENT, elementList, visited, depth + 1);
        }
    }
    if ((modeBits & ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_RECURSIVE_CHILDREN) != 0) {
        for (int64_t childId : children) {
            AppendNodeWithPrefetch(childId, ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_RECURSIVE_CHILDREN, elementList, visited, depth + 1);
        }
    }
    if ((modeBits & ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_SIBLINGS) != 0 && native.parentElementId >= 0) {
        OhosAccessibilityNativeNodeInfo parentNative{};
        if (awaui_ohos_a11y_get_node_info(native.parentElementId, &parentNative) != 0 && parentNative.childCount > 0) {
            std::vector<int64_t> siblings(static_cast<size_t>(parentNative.childCount));
            int32_t sibCount = awaui_ohos_a11y_get_children(native.parentElementId, siblings.data(), parentNative.childCount);
            for (int32_t i = 0; i < sibCount; ++i) {
                AppendNodeWithPrefetch(siblings[i], ARKUI_ACCESSIBILITY_NATIVE_SEARCH_MODE_PREFETCH_CURRENT, elementList, visited, depth + 1);
            }
        }
    }
}

int32_t A11yFindNodeInfosById(int64_t elementId, ArkUI_AccessibilitySearchMode mode, int32_t, ArkUI_AccessibilityElementInfoList* elementList) {
    if (!elementList) return ARKUI_ACCESSIBILITY_NATIVE_RESULT_BAD_PARAMETER;
    int64_t targetId = elementId < 0 ? 0 : elementId;
    std::unordered_set<int64_t> visited;
    AppendNodeWithPrefetch(targetId, mode, elementList, visited, 0);
    return ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL;
}

int32_t A11yFindNodeInfosByText(int64_t elementId, const char* text, int32_t, ArkUI_AccessibilityElementInfoList* elementList) {
    if (!elementList || !text) return ARKUI_ACCESSIBILITY_NATIVE_RESULT_BAD_PARAMETER;
    int32_t textLen = static_cast<int32_t>(std::strlen(text));
    if (textLen <= 0) return ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL;

    int64_t rootId = elementId < 0 ? 0 : elementId;
    constexpr int32_t kMaxMatches = 128;
    int64_t matchedIds[kMaxMatches];
    int32_t count = awaui_ohos_a11y_find_by_text(rootId, text, textLen, matchedIds, kMaxMatches);
    for (int32_t i = 0; i < count; ++i) {
        ArkUI_AccessibilityElementInfo* info = OH_ArkUI_AddAndGetAccessibilityElementInfo(elementList);
        if (info) {
            PopulateElementInfo(info, matchedIds[i]);
        }
    }
    return ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL;
}

int32_t A11yFindFocusedNode(int64_t, ArkUI_AccessibilityFocusType focusType, int32_t, ArkUI_AccessibilityElementInfo* elementInfo) {
    if (!elementInfo) return ARKUI_ACCESSIBILITY_NATIVE_RESULT_BAD_PARAMETER;
    uint8_t isA11yFocus = (focusType == ARKUI_ACCESSIBILITY_NATIVE_FOCUS_TYPE_ACCESSIBILITY) ? 1 : 0;
    int64_t focusedId = awaui_ohos_a11y_find_focused(isA11yFocus);
    if (focusedId < 0) return ARKUI_ACCESSIBILITY_NATIVE_RESULT_FAILED;
    return PopulateElementInfo(elementInfo, focusedId)
        ? ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL
        : ARKUI_ACCESSIBILITY_NATIVE_RESULT_FAILED;
}

int32_t A11yFindNextFocusNode(int64_t elementId, ArkUI_AccessibilityFocusMoveDirection direction, int32_t, ArkUI_AccessibilityElementInfo* elementInfo) {
    if (!elementInfo) return ARKUI_ACCESSIBILITY_NATIVE_RESULT_BAD_PARAMETER;
    int32_t mappedDirection = 0;
    switch (direction) {
        case ARKUI_ACCESSIBILITY_NATIVE_DIRECTION_FORWARD: mappedDirection = 1; break;
        case ARKUI_ACCESSIBILITY_NATIVE_DIRECTION_BACKWARD: mappedDirection = 2; break;
        case ARKUI_ACCESSIBILITY_NATIVE_DIRECTION_UP: mappedDirection = 3; break;
        case ARKUI_ACCESSIBILITY_NATIVE_DIRECTION_DOWN: mappedDirection = 4; break;
        case ARKUI_ACCESSIBILITY_NATIVE_DIRECTION_LEFT: mappedDirection = 5; break;
        case ARKUI_ACCESSIBILITY_NATIVE_DIRECTION_RIGHT: mappedDirection = 6; break;
        default: return ARKUI_ACCESSIBILITY_NATIVE_RESULT_BAD_PARAMETER;
    }

    int64_t nextId = awaui_ohos_a11y_find_next_focus(elementId < 0 ? 0 : elementId, mappedDirection);
    if (nextId < 0) return ARKUI_ACCESSIBILITY_NATIVE_RESULT_FAILED;
    return PopulateElementInfo(elementInfo, nextId)
        ? ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL
        : ARKUI_ACCESSIBILITY_NATIVE_RESULT_FAILED;
}

int32_t A11yExecuteAction(int64_t elementId, ArkUI_Accessibility_ActionType action, ArkUI_AccessibilityActionArguments*, int32_t) {
    if (action == ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_CLEAR_ACCESSIBILITY_FOCUS) {
        awaui_ohos_a11y_clear_focus();
        return ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL;
    }
    if (action == ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_GAIN_ACCESSIBILITY_FOCUS) {
        awaui_ohos_a11y_set_focus(elementId);
        awaui_ohos_accessibility_perform_action(static_cast<int32_t>(elementId), 1);
        return ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL;
    }

    // 映射到 AwAUI.Platform.AccessibilityActionKind
    int32_t mappedAction = 0; // Invoke
    switch (action) {
        case ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_CLICK:
            mappedAction = 0; // Invoke
            break;
        case ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_SCROLL_FORWARD:
        case ARKUI_ACCESSIBILITY_NATIVE_ACTION_TYPE_SCROLL_BACKWARD:
            mappedAction = 6; // ScrollIntoView
            break;
        default:
            mappedAction = 0;
            break;
    }
    uint8_t ok = awaui_ohos_accessibility_perform_action(static_cast<int32_t>(elementId), mappedAction);
    return ok ? ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL : ARKUI_ACCESSIBILITY_NATIVE_RESULT_FAILED;
}

int32_t A11yClearFocusedNode() {
    awaui_ohos_a11y_clear_focus();
    return ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL;
}

int32_t A11yGetCursorPosition(int64_t, int32_t, int32_t* index) {
    if (index) *index = 0;
    return ARKUI_ACCESSIBILITY_NATIVE_RESULT_SUCCESSFUL;
}

ArkUI_AccessibilityProviderCallbacks g_a11yCallbacks = {
    .findAccessibilityNodeInfosById = A11yFindNodeInfosById,
    .findAccessibilityNodeInfosByText = A11yFindNodeInfosByText,
    .findFocusedAccessibilityNode = A11yFindFocusedNode,
    .findNextFocusAccessibilityNode = A11yFindNextFocusNode,
    .executeAccessibilityAction = A11yExecuteAction,
    .clearFocusedFocusAccessibilityNode = A11yClearFocusedNode,
    .getAccessibilityNodeCursorPosition = A11yGetCursorPosition,
};
#endif

// ---------- ArkTS -> C++ NAPI 导出函数 ----------

std::string ReadUtf8(napi_env env, napi_value val) {
    napi_valuetype type = napi_undefined;
    if (napi_typeof(env, val, &type) != napi_ok || type != napi_string) {
        return {};
    }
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
    if (argc >= 1) {
        double nextDensity = g_density;
        if (napi_get_value_double(env, args[0], &nextDensity) == napi_ok && std::isfinite(nextDensity) && nextDensity > 0.0) {
            g_density = nextDensity;
#if AWAUI_OHOS_HAS_INPUTMETHOD_NDK
            if (g_imeProxy != nullptr && g_hasLastCursorRect) {
                UpdateNativeImeCursor(g_lastCursorX, g_lastCursorY, g_lastCursorW, g_lastCursorH);
            }
#endif
        }
    }
    return nullptr;
}

// 设置渲染区（XComponent）左上角在物理屏幕坐标系中的绝对原点（单位 px，供 IME 光标与无障碍屏幕矩形换算）
napi_value SetSurfaceScreenOrigin(napi_env env, napi_callback_info info) {
    EnsureWakeupInitialized(env);
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 2) {
        double x = 0.0;
        double y = 0.0;
        if (napi_get_value_double(env, args[0], &x) == napi_ok &&
            napi_get_value_double(env, args[1], &y) == napi_ok) {
            double nextX = std::isfinite(x) ? x : 0.0;
            double nextY = std::isfinite(y) ? y : 0.0;
            bool changed = !g_hasSurfaceScreenOrigin || nextX != g_surfaceOriginXPx || nextY != g_surfaceOriginYPx;
            g_surfaceOriginXPx = nextX;
            g_surfaceOriginYPx = nextY;
            g_hasSurfaceScreenOrigin = true;
#if AWAUI_OHOS_HAS_INPUTMETHOD_NDK
            if (changed && g_imeProxy != nullptr && g_hasLastCursorRect) {
                UpdateNativeImeCursor(g_lastCursorX, g_lastCursorY, g_lastCursorW, g_lastCursorH);
            }
#endif
        }
    }
    return nullptr;
}

uint8_t DispatchHostRequest(int32_t id, const char* op, int32_t opLen, const char* value, int32_t len) {
    if (!g_mainEnv) return 0;
    napi_handle_scope scope = nullptr;
    if (napi_open_handle_scope(g_mainEnv, &scope) != napi_ok) return 0;
    napi_value args[3] = {};
    napi_create_int32(g_mainEnv, id, &args[0]);
    args[1] = CreateOptionalJsString(g_mainEnv, op, opLen);
    args[2] = CreateOptionalJsString(g_mainEnv, value, len);
    bool started = args[0] && args[1] && args[2] && CallJsHandler("hostRequest", 3, args);
    napi_close_handle_scope(g_mainEnv, scope);
    return started ? 1 : 0;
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
        awaui_ohos_register_host_requests(&g_callbacks,
            HasJsHandler(env, args[0], "hostRequest") ? DispatchHostRequest : nullptr);
        g_callbacks.OpenFiles = HasJsHandler(env, args[0], "openFiles") ? HostOpenFiles : nullptr;
        g_callbacks.SaveFile = HasJsHandler(env, args[0], "saveFile") ? HostSaveFile : nullptr;
        g_callbacks.OpenFolder = HasJsHandler(env, args[0], "openFolder") ? HostOpenFolder : nullptr;
        // share 依赖 HMS @hms.collaboration.systemShare，纯 OpenHarmony 宿主可省略；
        // 未注册 share 时将回调指针置空，使 C# 侧 IShareService.IsSupported 与 ShareAsync 准确返回 false。
        g_callbacks.Share = HasJsHandler(env, args[0], "share") ? HostShare : nullptr;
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

napi_value DrainDispatcher(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_create_int32(env, awaui_ohos_drain_dispatcher(), &result);
    return result;
}

napi_value NotifyWheel(napi_env env, napi_callback_info info) {
    size_t argc = 10;
    napi_value args[10];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 4) {
        double x = 0, y = 0, dx = 0, dy = 0;
        bool precise = true;
        int32_t phase = 0, momentum = 0, buttons = 0, mods = 0;
        int64_t ts = 0;
        napi_get_value_double(env, args[0], &x);
        napi_get_value_double(env, args[1], &y);
        napi_get_value_double(env, args[2], &dx);
        napi_get_value_double(env, args[3], &dy);
        if (argc >= 5) napi_get_value_bool(env, args[4], &precise);
        if (argc >= 6) napi_get_value_int32(env, args[5], &phase);
        if (argc >= 7) napi_get_value_int32(env, args[6], &momentum);
        if (argc >= 8) napi_get_value_int32(env, args[7], &buttons);
        if (argc >= 9) napi_get_value_int32(env, args[8], &mods);
        if (argc >= 10) napi_get_value_int64(env, args[9], &ts);
        awaui_ohos_wheel(
            static_cast<float>(x), static_cast<float>(y),
            static_cast<float>(dx), static_cast<float>(dy),
            precise ? 1 : 0, phase, momentum, buttons, mods, ts);
    }
    return nullptr;
}

napi_value NotifyMouseHover(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value args[4];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 1) {
        bool isHover = false;
        double x = g_lastMouseX, y = g_lastMouseY;
        int64_t ts = g_lastMouseTimestamp;
        napi_get_value_bool(env, args[0], &isHover);
        if (argc >= 2) napi_get_value_double(env, args[1], &x);
        if (argc >= 3) napi_get_value_double(env, args[2], &y);
        if (argc >= 4) napi_get_value_int64(env, args[3], &ts);
        awaui_ohos_mouse_hover(isHover ? 1 : 0, static_cast<float>(x), static_cast<float>(y), ts);
    }
    return nullptr;
}

napi_value NotifyConfigChanged(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value args[4];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    bool dark = false, reducedMotion = false, highContrast = false;
    double fontScale = 1.0;
    if (argc >= 1) napi_get_value_bool(env, args[0], &dark);
    if (argc >= 2) napi_get_value_double(env, args[1], &fontScale);
    if (argc >= 3) napi_get_value_bool(env, args[2], &reducedMotion);
    if (argc >= 4) napi_get_value_bool(env, args[3], &highContrast);
    g_prefersDark = dark ? 1 : 0;
    g_fontScale = fontScale;
    g_prefersReducedMotion = reducedMotion ? 1 : 0;
    g_highContrast = highContrast ? 1 : 0;
    g_hasConfig = true;
    awaui_ohos_config_changed(g_prefersDark, g_fontScale, g_prefersReducedMotion, g_highContrast);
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
        awaui_ohos_device_type(deviceType);
    }
    return nullptr;
}

napi_value NotifyWindowState(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t state = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &state) == napi_ok) {
        awaui_ohos_window_state(state);
    }
    return nullptr;
}

napi_value NotifyWindowActivated(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    bool activated = true;
    if (argc >= 1 && napi_get_value_bool(env, args[0], &activated) == napi_ok) {
        awaui_ohos_window_activated(activated ? 1 : 0);
    }
    return nullptr;
}

napi_value NotifyFocusChanged(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    bool focused = false;
    if (argc >= 1 && napi_get_value_bool(env, args[0], &focused) == napi_ok) {
        awaui_ohos_focus_changed(focused ? 1 : 0);
    }
    return nullptr;
}

napi_value NotifyCloseRequested(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, awaui_ohos_close_requested() != 0, &result);
    return result;
}

napi_value NotifyActivationUri(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 1) {
        std::string uri = ReadUtf8(env, args[0]);
        if (!uri.empty()) {
            if (!g_initialized) {
                g_pendingActivationUri = uri;
            } else {
                awaui_ohos_activation_uri(uri.c_str(), static_cast<int32_t>(uri.size()));
            }
        }
    }
    return nullptr;
}

napi_value NotifyTitleButtonRect(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value args[4];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc >= 4) {
        double left = 0, top = 0, width = 0, height = 0;
        napi_get_value_double(env, args[0], &left);
        napi_get_value_double(env, args[1], &top);
        napi_get_value_double(env, args[2], &width);
        napi_get_value_double(env, args[3], &height);
        awaui_ohos_title_button_rect(left, top, width, height);
    }
    return nullptr;
}

napi_value ImeCommit(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    uint8_t ok = 0;
    if (argc >= 1) {
        std::string text = ReadUtf8(env, args[0]);
        int32_t cursorPos = 1;
        if (argc >= 2) napi_get_value_int32(env, args[1], &cursorPos);
        ok = awaui_ohos_ime_commit(text.c_str(), static_cast<int32_t>(text.size()), cursorPos);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, ok != 0, &result);
    return result;
}

napi_value ImeComposing(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    uint8_t ok = 0;
    if (argc >= 1) {
        std::string text = ReadUtf8(env, args[0]);
        int32_t cursorPos = 1;
        if (argc >= 2) napi_get_value_int32(env, args[1], &cursorPos);
        ok = awaui_ohos_ime_composing(text.c_str(), static_cast<int32_t>(text.size()), cursorPos);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, ok != 0, &result);
    return result;
}

napi_value ImeFinishComposing(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, awaui_ohos_ime_finish_composing() != 0, &result);
    return result;
}

napi_value ImeDeleteBackward(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, awaui_ohos_ime_delete_backward() != 0, &result);
    return result;
}

napi_value ImeDeleteForward(napi_env env, napi_callback_info) {
    napi_value result = nullptr;
    napi_get_boolean(env, awaui_ohos_ime_delete_forward() != 0, &result);
    return result;
}

napi_value ImeEditorAction(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t action = 0;
    uint8_t ok = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &action) == napi_ok) {
        ok = awaui_ohos_ime_editor_action(action);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, ok != 0, &result);
    return result;
}

napi_value ImeTextMenuAction(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t action = 0;
    uint8_t ok = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &action) == napi_ok) {
        ok = awaui_ohos_ime_text_menu_action(action);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, ok != 0, &result);
    return result;
}

napi_value AccessibilityHitTest(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    double x = 0, y = 0;
    int32_t nodeId = -1;
    if (argc >= 2) {
        napi_get_value_double(env, args[0], &x);
        napi_get_value_double(env, args[1], &y);
        nodeId = awaui_ohos_accessibility_hit_test(static_cast<float>(x), static_cast<float>(y));
    }
    napi_value result = nullptr;
    napi_create_int32(env, nodeId, &result);
    return result;
}

napi_value AccessibilityPerformAction(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t nodeId = -1, action = 0;
    uint8_t ok = 0;
    if (argc >= 2 &&
        napi_get_value_int32(env, args[0], &nodeId) == napi_ok &&
        napi_get_value_int32(env, args[1], &action) == napi_ok) {
        ok = awaui_ohos_accessibility_perform_action(nodeId, action);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, ok != 0, &result);
    return result;
}

napi_value NotifyDragEnter(napi_env env, napi_callback_info info) {
    size_t argc = 7;
    napi_value args[7];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t effect = 0;
    if (argc >= 2) {
        double x = 0, y = 0;
        napi_get_value_double(env, args[0], &x);
        napi_get_value_double(env, args[1], &y);
        std::string text = argc >= 3 ? ReadUtf8(env, args[2]) : std::string();
        std::string html = argc >= 4 ? ReadUtf8(env, args[3]) : std::string();
        std::string files = argc >= 5 ? ReadUtf8(env, args[4]) : std::string();
        int32_t allowed = 1; // Copy
        int32_t mods = 0;
        if (argc >= 6) napi_get_value_int32(env, args[5], &allowed);
        if (argc >= 7) napi_get_value_int32(env, args[6], &mods);
        effect = awaui_ohos_drag_enter(
            static_cast<float>(x), static_cast<float>(y),
            text.empty() ? nullptr : text.c_str(), static_cast<int32_t>(text.size()),
            html.empty() ? nullptr : html.c_str(), static_cast<int32_t>(html.size()),
            files.empty() ? nullptr : files.c_str(), static_cast<int32_t>(files.size()),
            allowed, mods);
    }
    napi_value result = nullptr;
    napi_create_int32(env, effect, &result);
    return result;
}

napi_value NotifyDragOver(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value args[4];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t effect = 0;
    if (argc >= 2) {
        double x = 0, y = 0;
        int32_t allowed = 1;
        int32_t mods = 0;
        napi_get_value_double(env, args[0], &x);
        napi_get_value_double(env, args[1], &y);
        if (argc >= 3) napi_get_value_int32(env, args[2], &allowed);
        if (argc >= 4) napi_get_value_int32(env, args[3], &mods);
        effect = awaui_ohos_drag_over(static_cast<float>(x), static_cast<float>(y), allowed, mods);
    }
    napi_value result = nullptr;
    napi_create_int32(env, effect, &result);
    return result;
}

napi_value NotifyDragLeave(napi_env, napi_callback_info) {
    awaui_ohos_drag_leave();
    return nullptr;
}

napi_value NotifyDragDrop(napi_env env, napi_callback_info info) {
    size_t argc = 7;
    napi_value args[7];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t effect = 0;
    if (argc >= 2) {
        double x = 0, y = 0;
        napi_get_value_double(env, args[0], &x);
        napi_get_value_double(env, args[1], &y);
        std::string text = argc >= 3 ? ReadUtf8(env, args[2]) : std::string();
        std::string html = argc >= 4 ? ReadUtf8(env, args[3]) : std::string();
        std::string files = argc >= 5 ? ReadUtf8(env, args[4]) : std::string();
        int32_t allowed = 1;
        int32_t mods = 0;
        if (argc >= 6) napi_get_value_int32(env, args[5], &allowed);
        if (argc >= 7) napi_get_value_int32(env, args[6], &mods);
        effect = awaui_ohos_drag_drop(
            static_cast<float>(x), static_cast<float>(y),
            text.empty() ? nullptr : text.c_str(), static_cast<int32_t>(text.size()),
            html.empty() ? nullptr : html.c_str(), static_cast<int32_t>(html.size()),
            files.empty() ? nullptr : files.c_str(), static_cast<int32_t>(files.size()),
            allowed, mods);
    }
    napi_value result = nullptr;
    napi_create_int32(env, effect, &result);
    return result;
}

napi_value NotifyDragEnded(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    bool accepted = false;
    if (argc >= 1) {
        napi_get_value_bool(env, args[0], &accepted);
    }
    awaui_ohos_drag_ended(accepted ? 1 : 0);
    return nullptr;
}

double ReadNumberProp(napi_env env, napi_value obj, const char* key, double defaultVal) {
    napi_value val = nullptr;
    if (napi_get_named_property(env, obj, key, &val) != napi_ok || !val) {
        return defaultVal;
    }
    double result = defaultVal;
    if (napi_get_value_double(env, val, &result) != napi_ok) {
        return defaultVal;
    }
    return result;
}

int32_t ReadInt32Prop(napi_env env, napi_value obj, const char* key, int32_t defaultVal) {
    napi_value val = nullptr;
    if (napi_get_named_property(env, obj, key, &val) != napi_ok || !val) {
        return defaultVal;
    }
    int32_t result = defaultVal;
    if (napi_get_value_int32(env, val, &result) != napi_ok) {
        return defaultVal;
    }
    return result;
}

bool ReadBoolProp(napi_env env, napi_value obj, const char* key, bool defaultVal) {
    napi_value val = nullptr;
    if (napi_get_named_property(env, obj, key, &val) != napi_ok || !val) {
        return defaultVal;
    }
    bool result = defaultVal;
    if (napi_get_value_bool(env, val, &result) != napi_ok) {
        int32_t intVal = 0;
        if (napi_get_value_int32(env, val, &intVal) == napi_ok) {
            return intVal != 0;
        }
        return defaultVal;
    }
    return result;
}

napi_value NotifyDisplaysChanged(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    if (argc < 1) return nullptr;

    bool isArray = false;
    if (napi_is_array(env, args[0], &isArray) != napi_ok || !isArray) {
        return nullptr;
    }

    uint32_t length = 0;
    if (napi_get_array_length(env, args[0], &length) != napi_ok || length == 0) {
        return nullptr;
    }

    std::vector<OhosNativeDisplayInfo> displays;
    displays.reserve(length);
    for (uint32_t i = 0; i < length; ++i) {
        napi_value elem = nullptr;
        if (napi_get_element(env, args[0], i, &elem) != napi_ok || !elem) {
            continue;
        }
        OhosNativeDisplayInfo d{};
        d.displayId = ReadInt32Prop(env, elem, "displayId", static_cast<int32_t>(i));
        d.isPrimary = ReadBoolProp(env, elem, "isPrimary", i == 0) ? 1 : 0;
        d.pixelWidth = ReadInt32Prop(env, elem, "pixelWidth", 0);
        d.pixelHeight = ReadInt32Prop(env, elem, "pixelHeight", 0);
        d.density = ReadNumberProp(env, elem, "density", g_density);
        d.refreshRate = ReadNumberProp(env, elem, "refreshRate", 60.0);
        d.workAreaX = static_cast<float>(ReadNumberProp(env, elem, "workAreaX", 0.0));
        d.workAreaY = static_cast<float>(ReadNumberProp(env, elem, "workAreaY", 0.0));
        d.workAreaWidth = static_cast<float>(ReadNumberProp(env, elem, "workAreaWidth", 0.0));
        d.workAreaHeight = static_cast<float>(ReadNumberProp(env, elem, "workAreaHeight", 0.0));
        displays.push_back(d);
    }

    if (!displays.empty()) {
        g_pendingDisplays = displays;
        awaui_ohos_displays_changed(displays.data(), static_cast<int32_t>(displays.size()));
    }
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
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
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
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
}

napi_value OnNotificationPermissionResult(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t requestId = 0, status = 0;
    uint8_t handled = 0;
    if (argc >= 2 &&
        napi_get_value_int32(env, args[0], &requestId) == napi_ok &&
        napi_get_value_int32(env, args[1], &status) == napi_ok) {
        handled = awaui_ohos_notification_permission_result(requestId, status);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
}

// onNotificationActivated(nativeId: number, notificationId?: string, actionId?: string, payload?: string)
napi_value OnNotificationActivated(napi_env env, napi_callback_info info) {
    size_t argc = 4;
    napi_value args[4];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t nativeId = 0;
    uint8_t handled = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &nativeId) == napi_ok) {
        std::string notificationId = argc >= 2 ? ReadUtf8(env, args[1]) : std::string();
        std::string actionId = argc >= 3 ? ReadUtf8(env, args[2]) : std::string();
        std::string payload = argc >= 4 ? ReadUtf8(env, args[3]) : std::string();
        handled = awaui_ohos_notification_activated(
            nativeId,
            notificationId.empty() ? nullptr : notificationId.c_str(), static_cast<int32_t>(notificationId.size()),
            actionId.empty() ? nullptr : actionId.c_str(), static_cast<int32_t>(actionId.size()),
            payload.empty() ? nullptr : payload.c_str(), static_cast<int32_t>(payload.size()));
    }
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
}

napi_value OnNotificationDismissed(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t nativeId = 0, reason = 0;
    uint8_t handled = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &nativeId) == napi_ok) {
        if (argc >= 2) napi_get_value_int32(env, args[1], &reason);
        handled = awaui_ohos_notification_dismissed(nativeId, reason);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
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
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
}

// null 表示读取失败或操作被拒绝。空字符串是有效的文本或成功回执。
napi_value OnHostRequestResult(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t id = 0;
    uint8_t handled = 0;
    if (argc == 2 && napi_get_value_int32(env, args[0], &id) == napi_ok) {
        size_t length = 0;
        // 与托管 Clipboard.MaxTextLength 保持一致，在分配跨语言缓冲区前检查上限。
        napi_valuetype type = napi_undefined;
        bool ok = napi_typeof(env, args[1], &type) == napi_ok && type == napi_string &&
            napi_get_value_string_utf8(env, args[1], nullptr, 0, &length) == napi_ok &&
            length <= 4u * (1u << 24);
        std::string text = ok ? ReadUtf8(env, args[1]) : std::string();
        handled = awaui_ohos_host_request_result(id, text.data(), static_cast<int32_t>(text.size()), ok ? 1 : 0);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
}

napi_value BeginFilePicker(napi_env env, napi_callback_info info) {
    napi_value result = nullptr;
    napi_create_int32(env, awaui_ohos_begin_file_picker(), &result);
    return result;
}

napi_value OnFilePickerResult(napi_env env, napi_callback_info info) {
    size_t argc = 3;
    napi_value args[3];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t requestId = 0, errorCode = 0;
    uint8_t handled = 0;
    if (argc == 3 && napi_get_value_int32(env, args[0], &requestId) == napi_ok &&
        napi_get_value_int32(env, args[2], &errorCode) == napi_ok) {
        std::string paths = ReadUtf8(env, args[1]);
        handled = awaui_ohos_file_picker_result(requestId, paths.data(), static_cast<int32_t>(paths.size()), errorCode);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
}

// onClipboardText(text: string | null): boolean —— 回应 getClipboard；非字符串（null / undefined）表示没有文本
napi_value OnClipboardText(napi_env env, napi_callback_info info) {
    size_t argc = 1;
    napi_value args[1];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    napi_valuetype type = napi_undefined;
    bool hasText = argc >= 1 && napi_typeof(env, args[0], &type) == napi_ok && type == napi_string;
    std::string text = hasText ? ReadUtf8(env, args[0]) : std::string();
    uint8_t handled = awaui_ohos_clipboard_text_result(
        text.empty() ? nullptr : text.c_str(), static_cast<int32_t>(text.size()), hasText ? 1 : 0);
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
    return result;
}

// onMessageBoxResult(requestId: number, buttonIndex: number): boolean
napi_value OnMessageBoxResult(napi_env env, napi_callback_info info) {
    size_t argc = 2;
    napi_value args[2];
    napi_get_cb_info(env, info, &argc, args, nullptr, nullptr);
    int32_t requestId = 0, buttonIndex = -1;
    uint8_t handled = 0;
    if (argc >= 1 && napi_get_value_int32(env, args[0], &requestId) == napi_ok) {
        if (argc >= 2) napi_get_value_int32(env, args[1], &buttonIndex);
        handled = awaui_ohos_message_box_result(requestId, buttonIndex);
    }
    napi_value result = nullptr;
    napi_get_boolean(env, handled != 0, &result);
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
#if AWAUI_OHOS_HAS_UI_INPUT_EVENT
            OH_NativeXComponent_RegisterUIInputEventCallback(nativeXComponent, DispatchAxisEventCB, ARKUI_UIINPUTEVENT_TYPE_AXIS);
#endif
#if AWAUI_OHOS_HAS_ACCESSIBILITY_PROVIDER
            ArkUI_AccessibilityProvider* provider = nullptr;
            if (OH_NativeXComponent_GetNativeAccessibilityProvider(nativeXComponent, &provider) == OH_NATIVEXCOMPONENT_RESULT_SUCCESS &&
                provider != nullptr) {
                OH_ArkUI_AccessibilityProviderRegisterCallback(provider, &g_a11yCallbacks);
            }
#endif
        }
    }

    napi_property_descriptor desc[] = {
        { "setDensity", nullptr, SetDensity, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "setSurfaceScreenOrigin", nullptr, SetSurfaceScreenOrigin, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "registerHostHandlers", nullptr, RegisterHostHandlers, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifySafeArea", nullptr, NotifySafeArea, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyLifecycle", nullptr, NotifyLifecycle, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyMemoryLevel", nullptr, NotifyMemoryLevel, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "handleBackPress", nullptr, HandleBackPress, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "drainDispatcher", nullptr, DrainDispatcher, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyWheel", nullptr, NotifyWheel, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyMouseHover", nullptr, NotifyMouseHover, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyConfigChanged", nullptr, NotifyConfigChanged, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDeviceType", nullptr, NotifyDeviceType, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyWindowState", nullptr, NotifyWindowState, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyWindowActivated", nullptr, NotifyWindowActivated, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyFocusChanged", nullptr, NotifyFocusChanged, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyCloseRequested", nullptr, NotifyCloseRequested, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyActivationUri", nullptr, NotifyActivationUri, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyTitleButtonRect", nullptr, NotifyTitleButtonRect, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeCommit", nullptr, ImeCommit, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeComposing", nullptr, ImeComposing, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeFinishComposing", nullptr, ImeFinishComposing, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeDeleteBackward", nullptr, ImeDeleteBackward, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeDeleteForward", nullptr, ImeDeleteForward, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeEditorAction", nullptr, ImeEditorAction, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "imeTextMenuAction", nullptr, ImeTextMenuAction, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "accessibilityHitTest", nullptr, AccessibilityHitTest, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "accessibilityPerformAction", nullptr, AccessibilityPerformAction, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDragEnter", nullptr, NotifyDragEnter, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDragOver", nullptr, NotifyDragOver, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDragLeave", nullptr, NotifyDragLeave, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDragDrop", nullptr, NotifyDragDrop, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDragEnded", nullptr, NotifyDragEnded, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "notifyDisplaysChanged", nullptr, NotifyDisplaysChanged, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onMenuItemClicked", nullptr, OnMenuItemClicked, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onTrayClicked", nullptr, OnTrayClicked, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onTrayMenuItemClicked", nullptr, OnTrayMenuItemClicked, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onNotificationPermissionResult", nullptr, OnNotificationPermissionResult, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onNotificationActivated", nullptr, OnNotificationActivated, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onNotificationDismissed", nullptr, OnNotificationDismissed, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onMessageBoxResult", nullptr, OnMessageBoxResult, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onHostRequestResult", nullptr, OnHostRequestResult, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "beginFilePicker", nullptr, BeginFilePicker, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onFilePickerResult", nullptr, OnFilePickerResult, nullptr, nullptr, nullptr, napi_default, nullptr },
        { "onClipboardText", nullptr, OnClipboardText, nullptr, nullptr, nullptr, napi_default, nullptr },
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
